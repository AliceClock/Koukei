using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Infrastructure;

public sealed record StoredMetadataImage(
    string Path,
    string ContentHash,
    string ContentType,
    long FileSize,
    int? Width,
    int? Height);

public interface IMetadataImageStore
{
    ValueTask<StoredMetadataImage> StoreAsync(
        MetadataImageCandidate candidate,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Copies trusted local images or downloads HTTPS images into a content-addressed
/// persistent asset directory. Remote hosts are resolved before every request and local,
/// private, loopback and link-local addresses are rejected.
/// </summary>
public sealed class MetadataImageStore : IMetadataImageStore
{
    // Bounded stripes coordinate publication across store instances without retaining every asset key.
    private static readonly SemaphoreSlim[] PublicationLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;
    private readonly long _maximumBytes;

    public MetadataImageStore(
        HttpClient httpClient,
        string cacheDirectory,
        long maximumBytes = 30 * 1024 * 1024)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _cacheDirectory = Path.GetFullPath(cacheDirectory);
        _maximumBytes = maximumBytes > 0
            ? maximumBytes
            : throw new ArgumentOutOfRangeException(nameof(maximumBytes));
    }

    public async ValueTask<StoredMetadataImage> StoreAsync(
        MetadataImageCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Directory.CreateDirectory(_cacheDirectory);
        var temporaryPath = Path.Combine(_cacheDirectory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            string? declaredContentType = null;
            if (candidate.IsLocal || candidate.Uri.IsFile)
            {
                var sourcePath = Path.GetFullPath(candidate.Uri.LocalPath);
                var source = new FileInfo(sourcePath);
                if (!source.Exists || source.Length <= 0 || source.Length > _maximumBytes)
                {
                    throw new InvalidDataException("Local metadata image is missing or exceeds the configured size limit.");
                }

                await using var sourceStream = new FileStream(
                    sourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await CopyBoundedAsync(sourceStream, temporaryPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await ValidateRemoteUriAsync(candidate.Uri, cancellationToken).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Get, candidate.Uri);
                request.Headers.Accept.ParseAdd("image/avif,image/webp,image/png,image/jpeg;q=0.9");
                using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                declaredContentType = response.Content.Headers.ContentType?.MediaType;
                if (response.Content.Headers.ContentLength is > 0 and var length && length > _maximumBytes)
                {
                    throw new InvalidDataException("Remote metadata image exceeds the configured size limit.");
                }

                await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken)
                    .ConfigureAwait(false);
                await CopyBoundedAsync(responseStream, temporaryPath, cancellationToken).ConfigureAwait(false);
            }

            var signature = await ReadSignatureAsync(temporaryPath, cancellationToken).ConfigureAwait(false);
            var (contentType, extension) = DetectImageType(signature);
            if (!string.IsNullOrWhiteSpace(declaredContentType) &&
                !string.Equals(declaredContentType, contentType, StringComparison.OrdinalIgnoreCase) &&
                !IsCompatibleJpegType(declaredContentType, contentType))
            {
                throw new InvalidDataException("Remote metadata image content type did not match its file signature.");
            }

            var hash = await ComputeHashAsync(temporaryPath, cancellationToken).ConfigureAwait(false);
            var finalPath = Path.Combine(_cacheDirectory, $"{hash}{extension}");
            await PublishAsync(temporaryPath, finalPath, hash, cancellationToken).ConfigureAwait(false);

            var finalInfo = new FileInfo(finalPath);
            return new StoredMetadataImage(
                finalPath,
                hash,
                contentType,
                finalInfo.Length,
                candidate.Width,
                candidate.Height);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch
                {
                    // Asset maintenance will remove abandoned temporary files after its grace period.
                }
            }
        }
    }

    private static async Task PublishAsync(
        string temporaryPath, string finalPath, string hash, CancellationToken cancellationToken)
    {
        var stripe = PublicationLocks[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(finalPath)
            % (uint)PublicationLocks.Length];
        await stripe.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await HasContentAsync(finalPath, hash, cancellationToken).ConfigureAwait(false))
                return;

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Same-directory rename publishes complete bytes and repairs corrupt assets atomically.
                File.Move(temporaryPath, finalPath, overwrite: true);
            }
            catch (IOException)
            {
                // Another process may have published this content while we were staging it.
                if (!await HasContentAsync(finalPath, hash, cancellationToken).ConfigureAwait(false))
                    throw;
            }
        }
        finally
        {
            stripe.Release();
        }
    }

    private static async Task<bool> HasContentAsync(
        string path, string hash, CancellationToken cancellationToken)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return false;
            return string.Equals(await ComputeHashAsync(path, cancellationToken).ConfigureAwait(false),
                hash, StringComparison.Ordinal);
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private async Task CopyBoundedAsync(
        Stream source,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > _maximumBytes)
            {
                throw new InvalidDataException("Metadata image exceeds the configured size limit.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (total == 0)
        {
            throw new InvalidDataException("Metadata image was empty.");
        }
    }

    private static async Task ValidateRemoteUriAsync(Uri uri, CancellationToken cancellationToken)
    {
        if (!uri.IsAbsoluteUri || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Remote metadata images must use HTTPS.");
        }

        if (string.IsNullOrWhiteSpace(uri.DnsSafeHost) || uri.IsLoopback)
        {
            throw new InvalidDataException("Remote metadata image host is not allowed.");
        }

        var addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(IsPrivateOrLocal))
        {
            throw new InvalidDataException("Remote metadata image resolved to a private or local address.");
        }
    }

    private static bool IsPrivateOrLocal(IPAddress address)
    {
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            {
                return true;
            }

            var bytes = address.GetAddressBytes();
            return (bytes[0] & 0xFE) == 0xFC;
        }

        var octets = address.GetAddressBytes();
        return octets[0] == 10 ||
               octets[0] == 127 ||
               octets[0] == 0 ||
               (octets[0] == 169 && octets[1] == 254) ||
               (octets[0] == 172 && octets[1] is >= 16 and <= 31) ||
               (octets[0] == 192 && octets[1] == 168) ||
               (octets[0] == 100 && octets[1] is >= 64 and <= 127) ||
               octets[0] >= 224;
    }

    private static async Task<byte[]> ReadSignatureAsync(string path, CancellationToken cancellationToken)
    {
        var buffer = new byte[16];
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            buffer.Length,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer[..count];
    }

    private static (string ContentType, string Extension) DetectImageType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ("image/jpeg", ".jpg");
        }

        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            return ("image/png", ".png");
        }

        if (bytes.Length >= 12 &&
            bytes[..4].SequenceEqual("RIFF"u8) &&
            bytes[8..12].SequenceEqual("WEBP"u8))
        {
            return ("image/webp", ".webp");
        }

        if (bytes.Length >= 12 && bytes[4..8].SequenceEqual("ftyp"u8) &&
            (bytes[8..12].SequenceEqual("avif"u8) || bytes[8..12].SequenceEqual("avis"u8)))
        {
            return ("image/avif", ".avif");
        }

        throw new InvalidDataException("Metadata image format is not supported or its signature is invalid.");
    }

    private static bool IsCompatibleJpegType(string declared, string detected) =>
        detected == "image/jpeg" && declared.Equals("image/jpg", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
