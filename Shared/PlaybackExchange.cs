using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KoukeiSonar.Exchange;

internal enum MediaKind { Video = 1, Audio = 2 }
internal enum UpdateKind { Started = 1, Position = 2, Completed = 3 }

internal sealed record LibraryPart(Guid MediaId, Guid VersionId, Guid PartId, Guid FileId);
internal sealed class NetworkInput
{
    public string? UserAgent { get; init; }
    public string? Referer { get; init; }
    public string? Headers { get; init; }
    public string? Subtitle { get; init; }
    public bool Live { get; init; }
    public bool AutoDetect { get; init; }
    public Guid? ReplaceRequestId { get; init; }
}

internal sealed record QueueItem(Guid EntryId, string Path, MediaKind Kind, string Title, string? Artist,
    string? Album, string? Artwork, long? PositionTicks, string? Attachment, string[] Subtitles,
    int? AudioTrack, int? SubtitleTrack, bool DisableSubtitles, Guid? SequenceId, LibraryPart? Part)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NetworkInput? Network { get; init; }
}
internal sealed record PlayRequest(int Version, Guid Id, Guid LibraryId, int StartIndex, bool Append, QueueItem[] Items);
internal sealed record PlaybackUpdate(int Version, Guid RequestId, Guid EntryId, Guid SessionId,
    long Sequence, DateTimeOffset StartedAt, UpdateKind Kind, long? PositionTicks);

internal sealed class PlaybackExchange(string root)
{
    public const int Version = 1;
    public const string Scheme = "koukei-playback";
    public const string PlayerPackageName = "AliceClock.Koukei.Player";
    private const long MaximumBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 16 };

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".koukei-sonar", "exchange", "v1");

    public string Requests => Path.Combine(root, "requests");
    public string Updates => Path.Combine(root, "updates");
    public string RequestPath(Guid id) => Path.Combine(Requests, id.ToString("N") + ".json");
    public string UpdatePath(PlaybackUpdate update) =>
        Path.Combine(Updates, $"{update.SessionId:N}-{update.Sequence:D16}.json");

    public static Uri ActivationUri(Guid requestId) => new($"{Scheme}://play/{requestId:N}");

    public static bool TryReadActivation(Uri uri, out Guid requestId)
    {
        requestId = Guid.Empty;
        return uri.IsAbsoluteUri && uri.Scheme == Scheme && uri.Host == "play" && uri.Query.Length == 0 &&
            uri.Fragment.Length == 0 && uri.UserInfo.Length == 0 &&
            Guid.TryParseExact(uri.AbsolutePath.TrimStart('/'), "N", out requestId) && requestId != Guid.Empty;
    }

    public async Task<PlayRequest> ReadRequestAsync(Guid id, CancellationToken token = default)
    {
        var request = await ReadAsync<PlayRequest>(RequestPath(id), token);
        if (request.Id != id || request.Version != Version || request.LibraryId == Guid.Empty ||
            request.Items is not { Length: > 0 } || request.StartIndex < 0 ||
            request.StartIndex >= request.Items.Length || request.Items.Any(item => item is null ||
                item.EntryId == Guid.Empty || string.IsNullOrWhiteSpace(item.Title) ||
                !(item.Network == null ? IsMediaPath(item.Path) : IsNetworkPath(item.Path) &&
                    (item.Network.Subtitle == null || IsNetworkPath(item.Network.Subtitle)) &&
                    (item.Network.ReplaceRequestId == null || item.Network.ReplaceRequestId != Guid.Empty && !request.Append && request.Items.Length == 1)) || !Enum.IsDefined(item.Kind) || item.PositionTicks < 0 ||
                item.Subtitles is null || item.Subtitles.Any(path => !IsMediaPath(path))) ||
            request.Items.Select(item => item.EntryId).Distinct().Count() != request.Items.Length)
            throw new InvalidDataException("The playback request is invalid or uses an incompatible version.");
        return request;
    }

    private static bool IsNetworkPath(string? path) =>
        path is { Length: > 0 and <= 16384 } && !path.Any(char.IsControl) && !path.Contains('\\') &&
        Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.UserInfo.Length == 0 && uri.Host.Length > 0;

    // The sender still needs the original request and library IDs to import
    // progress. Remove one-use credentials before any connection is made.
    public async Task<PlayRequest> ConsumeRequestAsync(Guid id, CancellationToken token = default)
    {
        var request = await ReadRequestAsync(id, token);
        if (request.Items.Any(i => i.Network != null))
        {
            var retained = request.Items.Select(i => i.Network == null ? i : i with
            {
                Network = null, Path = Path.Combine(Path.GetFullPath(root), "consumed", i.EntryId.ToString("N"))
            }).ToArray();
            await WriteRequestAsync(request with { Items = retained }, token);
        }
        return request;
    }

    public async Task<PlaybackUpdate> ReadUpdateAsync(string path, CancellationToken token = default)
    {
        var update = await ReadAsync<PlaybackUpdate>(path, token);
        if (update.Version != Version || update.RequestId == Guid.Empty || update.EntryId == Guid.Empty ||
            update.SessionId == Guid.Empty || update.Sequence < 1 || update.StartedAt == default ||
            !Enum.IsDefined(update.Kind) || update.PositionTicks < 0 ||
            !string.Equals(Path.GetFileName(path), Path.GetFileName(UpdatePath(update)), StringComparison.Ordinal))
            throw new InvalidDataException("The playback update is invalid or uses an incompatible version.");
        return update;
    }

    public Task WriteRequestAsync(PlayRequest request, CancellationToken token = default) =>
        WriteAsync(RequestPath(request.Id), request, token);

    public Task WriteUpdateAsync(PlaybackUpdate update, CancellationToken token = default) =>
        WriteAsync(UpdatePath(update), update, token);

    public static bool IsMediaPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal);

    private static async Task<T> ReadAsync<T>(string path, CancellationToken token)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The exchange message must be a regular file.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaximumBytes) throw new InvalidDataException("The playback message exceeds 16 MiB.");
        return await JsonSerializer.DeserializeAsync<T>(stream, Json, token)
            ?? throw new InvalidDataException("The playback message is empty.");
    }

    internal static async Task WriteAsync<T>(string path, T value, CancellationToken token = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, value, Json, token);
                if (stream.Length > MaximumBytes) throw new InvalidDataException("The playback message exceeds 16 MiB.");
                stream.Flush(flushToDisk: true);
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
