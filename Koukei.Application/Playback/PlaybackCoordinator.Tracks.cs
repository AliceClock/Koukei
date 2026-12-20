using Koukei.Video;
using System.Diagnostics;

namespace Koukei.Application.Playback;

public sealed partial class PlaybackCoordinator
{
    private readonly IVideoPreferences? _videoPreferences;

    private VideoPreferences ReadSeries(PlaybackQueueEntry item) =>
        item.RequestId is null && Options.TrackSelection.RememberSeries && _videoPreferences != null &&
        LocalMediaFiles.SeriesKey(item.FilePath) is { } key ? _videoPreferences.Read(key) : new();

    private void RememberSeries(Guid session, VideoTrackType type, VideoTrackInfo? track, VideoTrackInfo? secondary = null)
    {
        if (!Options.TrackSelection.RememberSeries || _videoPreferences == null) return;
        PlaybackQueueEntry? item;
        lock (_queueLock) item = _activeVideoSessionId == session ? _queue.Current : null;
        if (item is not { RequestId: null, Network: null } || LocalMediaFiles.SeriesKey(item.FilePath) is not { } key) return;
        var previous = _videoPreferences.Read(key);
        var hint = track == null ? null : TrackLanguage.Identity(track, item.FilePath);
        _videoPreferences.Save(key, type == VideoTrackType.Audio
            ? previous with { SeriesAudio = hint }
            : previous with { SeriesSubtitle = hint, SubtitlesOff = track == null,
                SeriesSecondary = secondary == null ? null : TrackLanguage.Identity(secondary, item.FilePath) });
    }

    private string? CurrentVideoKey(Guid session)
    {
        lock (_queueLock)
            return session != Guid.Empty && session == _activeVideoSessionId ? _queue.Current?.FilePath : null;
    }

    internal VideoPreferences SubtitlePositions(Guid session) =>
        CurrentVideoKey(session) is { } file ? _videoPreferences?.Read(file) ?? new() : new();

    internal void RememberSubtitlePosition(Guid session, bool secondary, int? position, int? horizontal = null, bool keepVertical = false)
    {
        if (_videoPreferences == null || CurrentVideoKey(session) is not { } file) return;
        var previous = _videoPreferences.Read(file);
        var next = secondary
            ? previous with { SecondaryPosition = position ?? 0, SecondaryHorizontal = horizontal ?? previous.SecondaryHorizontal }
            : previous with { PrimaryPosition = keepVertical ? previous.PrimaryPosition : position,
                PrimaryHorizontal = horizontal ?? previous.PrimaryHorizontal };
        if (previous != next) _videoPreferences.Save(file, next);
    }

    private void RememberVideo(Guid sessionId, Func<VideoPreferences, VideoPreferences> change)
    {
        PlaybackQueueEntry? item;
        lock (_queueLock) item = _activeVideoSessionId == sessionId ? _queue.Current : null;
        if (item is not { RequestId: null, Network: null } || _videoPreferences is null) return;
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
                if (track is null && external is null && _videoPlaybackService is IVideoTools tools)
                {
                    var state = await _videoPlaybackService.GetPlaybackStateAsync(token);
                    await tools.SetSubtitlesAsync(sessionId, new(null, null, state.SubtitleDelay, 0, 0), token);
                }
                else if (external is not null) await _videoPlaybackService.AddSubtitleTrackAsync(external, select: true, token);
                else await _videoPlaybackService.SelectSubtitleTrackAsync(track?.Id, token);
                RememberVideo(sessionId, prefs => prefs with
                {
                    SubtitleIndex = path is null ? track?.FfIndex : null, SubtitlePath = path,
                    SubtitlesOff = track is null && external is null,
                    SecondaryIndex = track is null && external is null ? null : prefs.SecondaryIndex,
                    SecondaryPath = track is null && external is null ? null : prefs.SecondaryPath
                });
            }
            if (external != null && Options.TrackSelection.RememberSeries)
                track = (await _videoPlaybackService.GetTracksAsync(token)).FirstOrDefault(t =>
                    t.Type == type && t.ExternalPath is { } path && IsSameMediaPath(path, external))
                    ?? new(0, type, null, null, null, true, ExternalPath: external);
            RememberSeries(sessionId, type, track);
        }
        finally { _playbackGate.Release(); }
    }

    public Task ConfigureSubtitlesAsync(Guid session, SubtitlePair pair, string? external = null,
        CancellationToken token = default) => ControlCurrentAsync(session, async snapshot =>
    {
        if (snapshot.Video == null || _videoPlaybackService is not IVideoTools tools) return;
        var tracks = await _videoPlaybackService.GetTracksAsync(token);
        if (external != null)
        {
            var added = FindSubtitle(tracks, null, external);
            if (added == null)
            {
                await _videoPlaybackService.AddSubtitleTrackAsync(external, select: false, token);
                tracks = await _videoPlaybackService.GetTracksAsync(token);
                added = FindSubtitle(tracks, null, external);
            }
            if (added == null || added.Id == pair.Primary) throw new InvalidOperationException("Invalid secondary subtitle.");
            pair = pair with { Secondary = added.Id };
        }
        var primary = tracks.Single(t => t.Type == VideoTrackType.Subtitle && t.Id == pair.Primary);
        var secondary = tracks.SingleOrDefault(t => t.Type == VideoTrackType.Subtitle && t.Id == pair.Secondary);
        if (pair.Secondary != null && secondary == null) throw new InvalidOperationException("Subtitle no longer available.");
        await tools.SetSubtitlesAsync(session, pair, token);
        RememberVideo(session, prefs => prefs with
        {
            SubtitlesOff = false, SubtitleIndex = primary.ExternalPath == null ? primary.FfIndex : null,
            SubtitlePath = primary.ExternalPath, SubtitleDelay = pair.PrimaryDelay,
            SecondaryIndex = secondary?.ExternalPath == null ? secondary?.FfIndex : null,
            SecondaryPath = secondary?.ExternalPath, SecondaryDelay = pair.SecondaryDelay,
            SecondaryPosition = pair.SecondaryPosition
        });
        RememberSeries(session, VideoTrackType.Subtitle, primary, secondary);
    }, token);

    private static VideoTrackInfo? FindSubtitle(IReadOnlyList<VideoTrackInfo> tracks, int? index, string? path) =>
        tracks.FirstOrDefault(t => t.Type == VideoTrackType.Subtitle && (path != null
            ? t.ExternalPath != null && IsSameMediaPath(t.ExternalPath, path)
            : index.HasValue && t.ExternalPath == null && t.FfIndex == index));

    private async Task RestoreSecondaryAsync(PlaybackQueueEntry item, VideoPreferences prefs, RecoverySnapshot? recovery,
        CancellationToken token)
    {
        if (_videoPlaybackService is not IVideoTools tools) return;
        var saved = recovery?.Tracks.FirstOrDefault(t => t.IsSecondary);
        if (recovery != null && saved == null) return;
        var path = saved == null ? prefs.SecondaryPath : saved.ExternalPath;
        var index = saved == null ? prefs.SecondaryIndex : saved.FfIndex;
        if (path == null && index == null && prefs.SeriesSecondary == null) return;
        try
        {
            var tracks = await _videoPlaybackService.GetTracksAsync(token);
            var primary = tracks.FirstOrDefault(t => t.Type == VideoTrackType.Subtitle && t.IsSelected && !t.IsSecondary);
            if (primary == null) return;
            var secondary = FindSubtitle(tracks, index, path);
            if (path == null && index == null && prefs.SeriesSecondary != null)
            {
                secondary = TrackLanguage.Select(tracks.Where(t => t.Id != primary.Id), VideoTrackType.Subtitle,
                    Options, item.FilePath, prefs.SeriesSecondary, matchOnly: true);
                if (secondary == null) return;
            }
            if (secondary == null && path != null && File.Exists(path))
            {
                await _videoPlaybackService.AddSubtitleTrackAsync(path, select: false, token);
                secondary = FindSubtitle(await _videoPlaybackService.GetTracksAsync(token), null, path);
            }
            if (secondary != null && secondary.Id != primary.Id)
            {
                await tools.SetSubtitlesAsync(_videoPlaybackService.SessionId, new(primary.Id, secondary.Id,
                    primary.SubtitleDelay, saved?.SubtitleDelay ?? prefs.SecondaryDelay,
                    saved?.SubtitlePosition ?? prefs.SecondaryPosition), token);
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Secondary subtitle unavailable: {ex.Message}");
        }
        RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Subtitle);
    }

    private async Task<bool> TryLoadLinkedSubtitleAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken)
    {
        var automaticSubtitlePaths = item.Network == null && Options.AutoSubtitles
            ? VideoSubtitleSidecar.FindMatches(item.FilePath, Options.TrackSelection.ScanFolders) : [];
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
        PlaybackQueueEntry item, bool attached, VideoPreferences prefs, CancellationToken cancellationToken)
    {
        var options = Options;
        var audioPath = prefs.AudioPath;
        var explicitSubtitle = item.PreferredSubtitleFfIndex is not null || !string.IsNullOrEmpty(item.PreferredAttachmentPath);
        var off = item.DisableSubtitles || (!explicitSubtitle && options.SubtitleMode == 2 && prefs.SeriesSubtitle == null);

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
                    ? tracks.FirstOrDefault(t => t.Type == VideoTrackType.Audio && t.ExternalPath == null && t.FfIndex == ai)
                    : TrackLanguage.Select(tracks, VideoTrackType.Audio, options, item.FilePath, prefs.SeriesAudio);
                if (audio is not null)
                {
                    if (!audio.IsSelected) await _videoPlaybackService.SelectAudioTrackAsync(audio.Id, cancellationToken);
                }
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
                ? FindSubtitle(subtitles, si, null)
                : explicitSubtitle
                    ? subtitles.FirstOrDefault(t => t.ExternalPath is { } path && IsSameMediaPath(path, item.PreferredAttachmentPath!))
                        ?? (attached ? subtitles.LastOrDefault(t => t.ExternalPath is null && t.FfIndex is null) : null)
                    : TrackLanguage.Select(subtitles, VideoTrackType.Subtitle, options, item.FilePath, prefs.SeriesSubtitle,
                        matchOnly: options.SubtitleMode == 2);
            if (subtitle is not null)
            {
                if (!subtitle.IsSelected || subtitle.IsSecondary)
                    await _videoPlaybackService.SelectSubtitleTrackAsync(subtitle.Id, cancellationToken);
            }
            else if (explicitSubtitle) RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Subtitle);
            else if ((options.SubtitleMode == 2 || !options.TrackSelection.ForcedFallback) && subtitles.Any(t => t.IsSelected))
                await _videoPlaybackService.SelectSubtitleTrackAsync(null, cancellationToken);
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
