using System.Security.Cryptography;
using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record PreparedArtworkAsset(
    string ContentHash, string RelativePath, string ContentType, long FileSize, int? Width, int? Height) : IDisposable
{
    public string? AbsolutePath { get; init; }
    internal FileStream? ReadLease { get; init; }
    public void Dispose() => ReadLease?.Dispose();
}

internal sealed class ArtworkPreparationScope : IDisposable
{
    private readonly List<IDisposable> _leases = [];
    public T Add<T>(T lease) where T : IDisposable { _leases.Add(lease); return lease; }
    public void Dispose() { foreach (var lease in _leases) lease.Dispose(); _leases.Clear(); }
}

/// <summary>Prepares physical facts outside transactions; registers assets in the caller's unit of work.</summary>
internal sealed class ArtworkAssetStore(KoukeiDbContext context)
{
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;
    internal string Root => context.AssetsDirectory ?? (context.Database.GetDbConnection().DataSource is "" or ":memory:"
        ? Path.Combine(AppContext.BaseDirectory, "Assets")
        : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(context.Database.GetDbConnection().DataSource))!, "Assets"));

    public string ResolvePath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var segments = relativePath.Split('/');
        if (Path.IsPathRooted(relativePath) || relativePath.Contains('\\') || relativePath.Contains(':') ||
            segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
                segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Artwork requires a canonical relative asset path.", nameof(relativePath));
        return Path.Combine(Root, Path.Combine(segments));
    }

    public async Task<PreparedArtworkAsset> PrepareAsync(
        string path, string contentType, int? width, int? height, CancellationToken token = default)
    {
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Artwork must be prepared before opening the write transaction.");
        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(Root, fullPath).Replace(Path.DirectorySeparatorChar, '/');
        _ = ResolvePath(relative);
        if (!contentType.StartsWith("image/", StringComparison.Ordinal) || contentType.Length <= 6 ||
            width is <= 0 || height is <= 0)
            throw new ArgumentException("Artwork format and dimensions are invalid.");
        var current = Root;
        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The asset directory cannot be a filesystem link.");
        foreach (var segment in relative.Split('/'))
        {
            current = Path.Combine(current, segment);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Artwork paths cannot traverse filesystem links.");
        }
        var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (stream.Length <= 0) throw new InvalidDataException("Artwork is empty.");
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).ToLowerInvariant();
            // Keep the file protected until the caller has committed or abandoned the prepared reference.
            return new(hash, relative, contentType, stream.Length, width, height) { AbsolutePath = fullPath, ReadLease = stream };
        }
        catch { await stream.DisposeAsync(); throw; }
    }

    public async Task<ArtworkAsset> ResolveAsync(PreparedArtworkAsset prepared, CancellationToken token = default)
    {
        _ = ResolvePath(prepared.RelativePath);
        var existing = context.ChangeTracker.Entries<ArtworkAsset>()
            .Where(entry => entry.State != EntityState.Deleted)
            .Select(entry => entry.Entity).FirstOrDefault(asset => asset.ContentHash == prepared.ContentHash)
            ?? await context.ArtworkAssets.SingleOrDefaultAsync(asset => asset.ContentHash == prepared.ContentHash, token);
        if (existing is not null)
        {
            if (existing.FileSize != prepared.FileSize)
                throw new InvalidDataException("Stored artwork facts do not match its content identity.");
            return existing;
        }
        var asset = new ArtworkAsset
        {
            ContentHash = prepared.ContentHash, RelativePath = prepared.RelativePath,
            ContentType = prepared.ContentType, FileSize = prepared.FileSize,
            Width = prepared.Width, Height = prepared.Height, UnreferencedSince = DateTimeOffset.UtcNow
        };
        asset.Path = ResolvePath(asset.RelativePath);
        context.ArtworkAssets.Add(asset);
        return asset;
    }

    public Task<ArtworkAsset> ResolveAsync(ArtworkAsset candidate, CancellationToken token = default) =>
        ResolveAsync(new PreparedArtworkAsset(candidate.ContentHash, candidate.RelativePath, candidate.ContentType,
            candidate.FileSize, candidate.Width, candidate.Height), token);
}
