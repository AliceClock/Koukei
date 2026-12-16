using Koukei.Video;
using System.Diagnostics;

namespace Koukei.Application.Playback;

public sealed partial class PlaybackCoordinator
{
    private readonly IVideoPreferences? _videoPreferences;

    private void RememberVideo(Guid sessionId, Func<VideoPreferences, VideoPreferences> change)
    {
        PlaybackQueueEntry? item;
        lock (_queueLock) item = _activeVideoSessionId == sessionId ? _queue.Current : null;
        if (item is not { RequestId: null } || _videoPreferences is null) return;
        _videoPreferences.Save(item.FilePath, change(_videoPreferences.Read(item.FilePath)));
    }

    public async Task ChooseTrackAsync(Guid sessionId, VideoTrackType type, VideoTrackInfo? track, string? external,
        CancellationToken token = default)
    {
        await _playbackGate.WaitAsync(token);
        try
        {
            if (sessionId == Guid.Empty || sessionId != _activeVideoSessionId || sessionId != _videoPlaybackService.SessionId) return;
            var path = external ?? track?.ExternalPath;
            if (type == VideoTrackType.Audio)
            {
                if (external is not null) await _videoPlaybackService.AddAudioTrackAsync(external, token);
                else if (track is not null) await _videoPlaybackService.SelectAudioTrackAsync(track.Id, token);
                else return;
                RememberVideo(sessionId, prefs => prefs with { AudioIndex = path is null ? track?.FfIndex : null, AudioPath = path });
            }
            else
            {
                if (external is not null) await _videoPlaybackService.AddSubtitleTrackAsync(external, select: true, token);
                else await _videoPlaybackService.SelectSubtitleTrackAsync(track?.Id, token);
                RememberVideo(sessionId, prefs => prefs with
                {
                    SubtitleIndex = path is null ? track?.FfIndex : null, SubtitlePath = path,
                    SubtitlesOff = track is null && external is null
                });
            }
        }
        finally { _playbackGate.Release(); }
    }

    private async Task<bool> TryLoadLinkedSubtitleAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken)
    {
        var automaticSubtitlePaths = Options.AutoSubtitles ? VideoSubtitleSidecar.FindMatches(item.FilePath) : [];
        var preferredLoaded = false;
        var availableSubtitlePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var subtitlePath in automaticSubtitlePaths)
        {
            if (!string.IsNullOrWhiteSpace(subtitlePath) && File.Exists(subtitlePath))
            {
                availableSubtitlePaths.Add(Path.GetFullPath(subtitlePath));
            }
        }

        foreach (var subtitlePath in item.AvailableSubtitlePaths ?? [])
        {
            if (!string.IsNullOrWhiteSpace(subtitlePath) && File.Exists(subtitlePath))
            {
                availableSubtitlePaths.Add(Path.GetFullPath(subtitlePath));
            }
        }

        string? preferredSubtitlePath = null;
        if (!string.IsNullOrWhiteSpace(item.PreferredAttachmentPath) &&
            File.Exists(item.PreferredAttachmentPath))
        {
            preferredSubtitlePath = Path.GetFullPath(item.PreferredAttachmentPath);
            availableSubtitlePaths.Add(preferredSubtitlePath);
        }

        // Load the explicitly requested subtitle last. External mpv tracks do
        // not expose a stable source path in track-list, so the selection code
        // can reliably identify the requested entry as the final external track.
        var orderedSubtitlePaths = availableSubtitlePaths
            .Where(path => !string.Equals(
                path,
                preferredSubtitlePath,
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (preferredSubtitlePath is not null)
        {
            orderedSubtitlePaths.Add(preferredSubtitlePath);
        }

        foreach (var subtitlePath in orderedSubtitlePaths)
        {
            try
            {
                await _videoPlaybackService.AddSubtitleTrackAsync(
                    subtitlePath,
                    select: false,
                    cancellationToken);
                if (subtitlePath == preferredSubtitlePath) preferredLoaded = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"Failed to load linked subtitle '{subtitlePath}': {ex.Message}");
            }
        }
        return preferredLoaded;
    }

    /// <summary>
    /// Maps a persisted ffprobe stream index to mpv's runtime track id. A
    /// remux can invalidate that mapping; in that case the player keeps its
    /// default selection and playback remains uninterrupted.
    /// </summary>
    private async Task ApplyRequestedTrackSelectionAsync(
        PlaybackQueueEntry item, bool attached, string? audioPath, CancellationToken cancellationToken)
    {
        var options = Options;
        var explicitSubtitle = item.PreferredSubtitleFfIndex is not null || !string.IsNullOrEmpty(item.PreferredAttachmentPath);
        var off = item.DisableSubtitles || (!explicitSubtitle && options.SubtitleMode == 2);
        if (!explicitSubtitle && !off && item.PreferredAudioFfIndex is null && audioPath is null &&
            string.IsNullOrEmpty(options.AudioLanguage) && options.SubtitleMode != 1) return;

        try
        {
            var tracks = await _videoPlaybackService.GetTracksAsync(cancellationToken);
            if (audioPath is not null)
            {
                if (File.Exists(audioPath)) await _videoPlaybackService.AddAudioTrackAsync(audioPath, cancellationToken);
                else RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Audio);
            }
            else
            {
                var audio = item.PreferredAudioFfIndex is { } ai
                    ? tracks.FirstOrDefault(t => t.Type == VideoTrackType.Audio && t.FfIndex == ai)
                    : TrackLanguage.Find(tracks, VideoTrackType.Audio, options.AudioLanguage);
                if (audio is not null) await _videoPlaybackService.SelectAudioTrackAsync(audio.Id, cancellationToken);
                else if (item.PreferredAudioFfIndex is not null) RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Audio);
            }

            if (off)
            {
                await _videoPlaybackService.SelectSubtitleTrackAsync(null, cancellationToken);
                return;
            }
            var subtitles = tracks.Where(t => t.Type == VideoTrackType.Subtitle).ToArray();
            // Only allow the last external track fallback after that exact file loaded successfully.
            var subtitle = item.PreferredSubtitleFfIndex is { } si
                ? subtitles.FirstOrDefault(t => t.FfIndex == si)
                : explicitSubtitle
                    ? subtitles.FirstOrDefault(t => t.ExternalPath is { } path && IsSameMediaPath(path, item.PreferredAttachmentPath!))
                        ?? (attached ? subtitles.LastOrDefault(t => t.ExternalPath is null && t.FfIndex is null) : null)
                    : options.SubtitleMode == 1 ? TrackLanguage.Find(subtitles, VideoTrackType.Subtitle, options.SubtitleLanguage) : null;
            if (subtitle is not null) await _videoPlaybackService.SelectSubtitleTrackAsync(subtitle.Id, cancellationToken);
            else if (explicitSubtitle) RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Subtitle);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Track selection could not be applied; using mpv default: {ex.Message}");
            RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Generic);
        }
    }

    private void RaiseTrackSelectionFallback(
        PlaybackQueueEntry item,
        TrackSelectionFallbackKind kind)
    {
        TrackSelectionFallback?.Invoke(this, new TrackSelectionFallbackEventArgs(item.MediaId, kind));
    }

}
