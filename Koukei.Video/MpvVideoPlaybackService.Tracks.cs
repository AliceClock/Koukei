using LibMpv.Managed.Interop;
using System.Globalization;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    public async Task<IReadOnlyList<VideoTrackInfo>> GetTracksAsync(CancellationToken cancellationToken = default)
    {
        Task? pendingLoad = null;
        lock (_fileLoadLock)
        {
            if (!_isCurrentFileLoaded && _fileLoadedCompletion is not null)
            {
                pendingLoad = _fileLoadedCompletion.Task;
            }
        }

        if (pendingLoad is not null)
        {
            await pendingLoad.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        }

        return await ExecuteAsync<IReadOnlyList<VideoTrackInfo>>(
            ReadTracksCore,
            cancellationToken).ConfigureAwait(false);
    }

    public Task SelectAudioTrackAsync(long trackId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(trackId);
        return SetTrackPropertyAsync("aid", trackId.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    public Task SelectSubtitleTrackAsync(long? trackId, CancellationToken cancellationToken = default)
    {
        if (trackId is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(trackId));
        }

        var value = trackId?.ToString(CultureInfo.InvariantCulture) ?? "no";
        return SetTrackPropertyAsync("sid", value, cancellationToken);
    }

    public Task AddAudioTrackAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return AddExternalTrackAsync("audio-add", filePath, cancellationToken);
    }

    public Task AddSubtitleTrackAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return AddSubtitleTrackAsync(filePath, select: true, cancellationToken);
    }

    public Task AddSubtitleTrackAsync(
        string filePath,
        bool select,
        CancellationToken cancellationToken = default)
    {
        return AddExternalTrackAsync("sub-add", filePath, select, cancellationToken);
    }

    public Task CycleAudioTrackAsync(CancellationToken cancellationToken = default)
    {
        return InvokeCommandAsync("mpv cycle audio track failed", cancellationToken, "cycle", "audio");
    }

    public Task CycleSubtitleTrackAsync(CancellationToken cancellationToken = default)
    {
        return InvokeCommandAsync("mpv cycle subtitle track failed", cancellationToken, "cycle", "sub");
    }

    private Task SetTrackPropertyAsync(string propertyName, string value, CancellationToken cancellationToken)
    {
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown)
            {
                return;
            }

            ThrowIfError(
                $"mpv set {propertyName} failed",
                MpvNative.MpvSetPropertyString(_handle, propertyName, value));
        }, cancellationToken);
    }

    private async Task AddExternalTrackAsync(
        string command,
        string filePath,
        CancellationToken cancellationToken)
    {
        await AddExternalTrackAsync(
            command,
            filePath,
            select: true,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task AddExternalTrackAsync(
        string command,
        string filePath,
        bool select,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("The external track file does not exist.", filePath);
        }

        await WaitForCurrentFileLoadedAsync(cancellationToken).ConfigureAwait(false);
        await InvokeCommandAsync(
            $"mpv {command} failed",
            cancellationToken,
            command,
            filePath,
            select ? "select" : "auto").ConfigureAwait(false);
    }

    private IReadOnlyList<VideoTrackInfo> ReadTracksCore()
    {
        if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown ||
            !TryGetPropertyInt64(_handle, "track-list/count", out var trackCount) ||
            trackCount <= 0)
        {
            return Array.Empty<VideoTrackInfo>();
        }

        var boundedTrackCount = Math.Min(trackCount, 1024);
        var tracks = new List<VideoTrackInfo>((int)Math.Min(boundedTrackCount, 128));
        for (var index = 0L; index < boundedTrackCount; index++)
        {
            var propertyPrefix = $"track-list/{index}";
            if (!TryGetPropertyString(_handle, $"{propertyPrefix}/type", out var typeName) ||
                !TryGetPropertyInt64(_handle, $"{propertyPrefix}/id", out var id))
            {
                continue;
            }

            var type = typeName switch
            {
                "audio" => VideoTrackType.Audio,
                "sub" => VideoTrackType.Subtitle,
                _ => (VideoTrackType?)null
            };
            if (type is null)
            {
                continue;
            }

            _ = TryGetPropertyString(_handle, $"{propertyPrefix}/title", out var title);
            _ = TryGetPropertyString(_handle, $"{propertyPrefix}/lang", out var language);
            _ = TryGetPropertyString(_handle, $"{propertyPrefix}/codec", out var codec);
            var isSelected = TryGetPropertyFlag(_handle, $"{propertyPrefix}/selected", out var selected) && selected;

            var ffIndex = TryGetPropertyInt64(_handle, $"{propertyPrefix}/ff-index", out var ffIndexValue) &&
                          ffIndexValue is >= 0 and <= int.MaxValue
                ? (int?)ffIndexValue
                : null;
            _ = TryGetPropertyString(
                _handle,
                $"{propertyPrefix}/external-filename",
                out var externalPath);
            tracks.Add(new VideoTrackInfo(
                id,
                type.Value,
                title,
                language,
                codec,
                isSelected,
                ffIndex,
                externalPath));
        }

        return tracks;
    }

    private IReadOnlyList<VideoChapterInfo> ReadChapters(MpvHandle handle)
    {
        if (handle.Handle == IntPtr.Zero ||
            handle.Handle != _handle.Handle ||
            !TryGetPropertyInt64(handle, "chapter-list/count", out var rawChapterCount) ||
            rawChapterCount <= 0)
        {
            return Array.Empty<VideoChapterInfo>();
        }

        var chapterCount = Math.Min(rawChapterCount, 2048);
        var chapters = new List<VideoChapterInfo>((int)Math.Min(chapterCount, 128));
        for (var index = 0L; index < chapterCount; index++)
        {
            if (!TryGetPropertyDouble(handle, $"chapter-list/{index}/time", out var startTime) ||
                !double.IsFinite(startTime) ||
                startTime < 0)
            {
                continue;
            }

            _ = TryGetPropertyString(handle, $"chapter-list/{index}/title", out var title);
            chapters.Add(new VideoChapterInfo((int)index, title, startTime));
        }

        return chapters;
    }

    private void UpdateChapters(IReadOnlyList<VideoChapterInfo> chapters)
    {
        var snapshot = chapters.ToArray();
        lock (_chapterLock)
        {
            _chapters = snapshot;
        }

        RaiseEventSafely(ChaptersChanged, new VideoChaptersChangedEventArgs(snapshot) { SessionId = _sessionId });
    }
}
