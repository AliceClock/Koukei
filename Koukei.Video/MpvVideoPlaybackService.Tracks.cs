using Koukei.Mpv.Interop;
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
            () => ReadTracksCore(),
            cancellationToken).ConfigureAwait(false);
    }

    internal sealed record PictureStream(long Id, string Description, bool Selected);

    internal Task<PictureStream[]> PictureStreamsAsync(Guid session, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            var streams = new List<PictureStream>();
            TryGetPropertyInt64(_handle, "track-list/count", out var count);
            for (int index = 0; index < Math.Min(1024, count); index++)
            {
                var prefix = $"track-list/{index}";
                if (!TryGetPropertyString(_handle, $"{prefix}/type", out var type) || type != "video" ||
                    !TryGetPropertyInt64(_handle, $"{prefix}/id", out var id) ||
                    TryGetPropertyFlag(_handle, $"{prefix}/albumart", out var art) && art ||
                    TryGetPropertyFlag(_handle, $"{prefix}/image", out var image) && image) continue;
                TryGetPropertyString(_handle, $"{prefix}/title", out var title);
                TryGetPropertyString(_handle, $"{prefix}/codec", out var codec);
                TryGetPropertyInt64(_handle, $"{prefix}/demux-w", out var width);
                TryGetPropertyInt64(_handle, $"{prefix}/demux-h", out var height);
                var dimensions = width > 0 && height > 0 ? $"{width}×{height}" : "";
                var label = string.Join(" · ", new[] { $"#{id}", title, dimensions, codec }.Where(x => !string.IsNullOrWhiteSpace(x)));
                streams.Add(new(id, label, TryGetPropertyFlag(_handle, $"{prefix}/selected", out var selected) && selected));
            }
            return streams.ToArray();
        }, token);

    internal Task SelectPictureStreamAsync(Guid session, long id, CancellationToken token = default) =>
        ChangeTrackAsync("vid", () =>
        {
            RequireVideoSession(session);
            return MpvNative.MpvSetPropertyString(_handle, "vid", id.ToString(CultureInfo.InvariantCulture));
        }, token);

    public Task SelectAudioTrackAsync(long trackId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(trackId);
        return ChangeTrackAsync("aid", () => MpvNative.MpvSetPropertyString(_handle, "aid",
            trackId.ToString(CultureInfo.InvariantCulture)), cancellationToken);
    }

    public Task SelectSubtitleTrackAsync(long? trackId, CancellationToken cancellationToken = default)
    {
        if (trackId is < 0) throw new ArgumentOutOfRangeException(nameof(trackId));
        return ExecuteAsync(() =>
        {
            if (!_isInitialized || _isShutdown) return;
            var pair = ReadSubtitlePair();
            UpdateSubtitles(pair with
            {
                Primary = trackId,
                Secondary = trackId == null || trackId == pair.Secondary ? null : pair.Secondary
            }, _display.Appearance);
        }, cancellationToken);
    }

    public async Task AddAudioTrackAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath)) throw new FileNotFoundException("The external track file does not exist.", filePath);
        await WaitForCurrentFileLoadedAsync(cancellationToken).ConfigureAwait(false);
        await ChangeTrackAsync("aid", () => MpvCommandInvoker.Invoke(_handle, "audio-add", filePath, "select"),
            cancellationToken).ConfigureAwait(false);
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
        return AddSidecarAsync(filePath, select, cancellationToken);
    }

    public Task CycleAudioTrackAsync(CancellationToken cancellationToken = default)
    {
        return ChangeTrackAsync("aid", () => MpvCommandInvoker.Invoke(_handle, "cycle", "audio"), cancellationToken);
    }

    public Task CycleSubtitleTrackAsync(CancellationToken cancellationToken = default)
    {
        return ChangeTrackAsync("sid", () => MpvCommandInvoker.Invoke(_handle, "cycle", "sub"), cancellationToken);
    }

    private Task ChangeTrackAsync(string property, Func<MpvError> change, CancellationToken token) =>
        ExecuteAsync(() =>
        {
            if (!_isInitialized || _handle.Handle == IntPtr.Zero || _isShutdown) return;
            TryGetPropertyInt64(_handle, property, out var before);
            ThrowIfError($"mpv change {property} failed", change());
            TryGetPropertyInt64(_handle, property, out var after);
            if (before != after) ResetSeek(trackChanged: true);
        }, token);

    private IReadOnlyList<VideoTrackInfo> ReadTracksCore(bool rawPaths = false)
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
            if (_network?.IsDash == true && externalPath?.StartsWith("memory://", StringComparison.Ordinal) == true)
            {
                externalPath = null;
                title = null;
            }
            if (!rawPaths && type == VideoTrackType.Subtitle && !string.IsNullOrEmpty(externalPath))
                externalPath = _subtitleFiles.Resolve(externalPath).Original;
            var secondary = false;
            double delay = 0;
            int position = 0;
            if (isSelected && type == VideoTrackType.Subtitle)
            {
                secondary = TryGetPropertyInt64(_handle, $"{propertyPrefix}/main-selection", out var slot) && slot == 1;
                var prefix = secondary ? "secondary-" : "";
                TryGetPropertyDouble(_handle, prefix + "sub-delay", out delay);
                position = ReadPosition(prefix + "sub-pos");
            }
            bool Flag(string name) => TryGetPropertyFlag(_handle, $"{propertyPrefix}/{name}", out var flag) && flag;
            tracks.Add(new VideoTrackInfo(
                id,
                type.Value,
                title,
                language,
                codec,
                isSelected,
                ffIndex,
                externalPath)
            {
                IsSecondary = secondary,
                SourceId = TryGetPropertyInt64(_handle, $"{propertyPrefix}/src-id", out var sourceId) &&
                    sourceId is > 0 and <= int.MaxValue ? (int)sourceId : null,
                IsDefault = Flag("default"),
                IsForced = Flag("forced"),
                IsOriginal = type == VideoTrackType.Audio && Flag("original"),
                IsCommentary = type == VideoTrackType.Audio && Flag("commentary"),
                SubtitleDelay = delay,
                SubtitleHorizontal = isSelected && type == VideoTrackType.Subtitle
                    ? secondary ? _display.SecondaryHorizontal : _display.PrimaryHorizontal : 50,
                SubtitlePosition = position
            });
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
