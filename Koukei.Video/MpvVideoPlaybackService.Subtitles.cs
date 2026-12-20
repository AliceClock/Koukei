using System.Globalization;
using Koukei.Mpv;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;

namespace Koukei.Video;

// Optional: keeps the transport and the host playback protocol independent of the editor.
public interface ISubtitlePresentation
{
    VideoDisplayOptions CurrentDisplay { get; }
    Task SetSubtitleStyleAsync(Guid session, VideoDisplayOptions display, CancellationToken token = default);
    Task<SubtitleEncodingPreview> PreviewEncodingAsync(Guid session, string path, int? code, CancellationToken token = default);
    Task SetEncodingAsync(Guid session, string path, int code, CancellationToken token = default);
}

public sealed partial class MpvVideoPlaybackService : ISubtitlePresentation
{
    public VideoDisplayOptions CurrentDisplay => _display;

    internal Task<(VideoTrackInfo? Primary, VideoTrackInfo? Secondary, string? Text, string? SecondText)>
        ReadSubtitlePlacementAsync(Guid session) => ExecuteAsync(() =>
    {
        RequireVideoSession(session);
        var tracks = ReadTracksCore().Where(t => t.Type == VideoTrackType.Subtitle && t.IsSelected).ToArray();
        TryGetPropertyString(_handle, "sub-text", out var text);
        TryGetPropertyString(_handle, "secondary-sub-text", out var secondText);
        VideoTrackInfo? Placed(bool second, CaptionLayer layer) =>
            tracks.FirstOrDefault(t => t.IsSecondary == second) is { } track
                ? track with { CaptionBounds = layer.Bounds } : null;
        return (Placed(false, _primaryLayer), Placed(true, _secondaryLayer), text, secondText);
    }, CancellationToken.None);

    // libass positions both tracks by their lower edge. It clips the first line
    // to the top until the anchor clears one line on the 720-unit script canvas.
    // Use the remaining travel so the first downward step is visible too.
    internal static double SubtitleTravel(int size) => (720d - 34 - size) / 720;

    internal static double SubtitleAnchor(int percent, int size) =>
        percent == 0 ? 0 : 100 - (100 - percent) * SubtitleTravel(size) * 720 / (720 - 34);

    internal static int SubtitlePercent(double anchor, int size) =>
        Math.Clamp((int)Math.Round(100 - (100 - anchor) * (720 - 34) / (720 * SubtitleTravel(size))), 0, 100);

    private int ReadPosition(string name) =>
        TryGetPropertyDouble(_handle, name, out var anchor) ? SubtitlePercent(anchor, _display.Size) : 0;

    // Position changes only invalidate the subtitle overlay. Do not reload tracks or seek.
    internal Task SetSubtitlePositionAsync(Guid session, VideoTrackInfo track, int position, int? horizontal = null) =>
        ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            if (SelectedSubtitle(track.IsSecondary ? "secondary-sid" : "sid") != track.Id)
                throw new OperationCanceledException();
            position = Math.Clamp(position, 0, 100);
            var x = Math.Clamp(horizontal ?? track.SubtitleHorizontal, 0, 100);
            if (track.IsSecondary)
            {
                Property("secondary-sub-pos", FormatDouble(SubtitleAnchor(position, _display.Size)));
                _display = _display with { SecondaryHorizontal = x };
                RefreshCaptionLayers();
            }
            else
                ApplyDisplay(_display with { Position = position, PrimaryHorizontal = x }, live: true);
        }, CancellationToken.None);

    public Task SetSubtitleStyleAsync(Guid session, VideoDisplayOptions display, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            ApplyDisplay(_display.WithSubtitles(display) with
            {
                PrimaryHorizontal = _display.PrimaryHorizontal, SecondaryHorizontal = _display.SecondaryHorizontal
            }, live: true);
        }, token);

    public Task<SubtitleEncodingPreview> PreviewEncodingAsync(Guid session, string path, int? code,
        CancellationToken token = default) => ExecuteAsync(() =>
    {
        RequireVideoSession(session);
        VerifySelectedTextTrack(path);
        return _subtitleFiles.Preview(path, code);
    }, token);

    public Task SetEncodingAsync(Guid session, string path, int code, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            VerifySelectedTextTrack(path);
            UpdateSubtitles(ReadSubtitlePair(), _display.Appearance, path, code);
        }, token);

    internal Task<SubtitleTiming?> ReadTimingAsync(Guid session, string path) => ExecuteAsync(() =>
    {
        RequireVideoSession(session);
        VerifySelectedTextTrack(path);
        return _subtitleFiles.TimingFor(path);
    }, default);

    internal Task SetTimingAsync(Guid session, string path, SubtitleTiming timing) => ExecuteAsync(() =>
    {
        RequireVideoSession(session);
        VerifySelectedTextTrack(path);
        UpdateSubtitles(ReadSubtitlePair(), _display.Appearance, path, timing: timing);
    }, default);

    private void VerifySelectedTextTrack(string path)
    {
        if (!SubtitleText.Supports(path) || !ReadTracksCore().Any(t => t.IsSelected &&
            t.Type == VideoTrackType.Subtitle && string.Equals(t.ExternalPath, path, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The selected subtitle changed.");
    }

    private async Task AddSidecarAsync(string path, bool select, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path)) throw new FileNotFoundException("The external track file does not exist.", path);
        var session = SessionId;
        path = Path.GetFullPath(path);
        await WaitForCurrentFileLoadedAsync(token).ConfigureAwait(false);
        await ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            var existing = ReadTracksCore().FirstOrDefault(t => t.Type == VideoTrackType.Subtitle &&
                string.Equals(t.ExternalPath, path, StringComparison.OrdinalIgnoreCase));
            var id = existing?.Id ?? LoadSidecar(_subtitleFiles.Prepare(path, null));
            if (!select) return;
            var pair = ReadSubtitlePair();
            UpdateSubtitles(pair with { Primary = id, Secondary = pair.Secondary == id ? null : pair.Secondary },
                _display.Appearance);
        }, token).ConfigureAwait(false);
    }

    private long LoadSidecar(SubtitleFiles.Source source)
    {
        try
        {
            // Pass the actual name to mpv for a generated file. Paths and titles
            // exposed to the coordinator must never depend on the cache filename.
            var result = source.Loaded == source.Original
                ? MpvCommandInvoker.Invoke(_handle, "sub-add", source.Loaded, "auto")
                : MpvCommandInvoker.Invoke(_handle, "sub-add", source.Loaded, "auto", Path.GetFileName(source.Original));
            ThrowIfError("mpv sub-add failed", result);
            return ReadTracksCore(rawPaths: true).Single(t => t.Type == VideoTrackType.Subtitle &&
                string.Equals(t.ExternalPath, source.Loaded, StringComparison.OrdinalIgnoreCase)).Id;
        }
        catch
        {
            _subtitleFiles.Release(source.Loaded);
            throw;
        }
    }

    private void RemoveSidecar(long id, string path)
    {
        var error = MpvCommandInvoker.Invoke(_handle, "sub-remove", id.ToString(CultureInfo.InvariantCulture));
        if (error == MpvError.Success) _subtitleFiles.Release(path);
        else System.Diagnostics.Debug.WriteLine($"Could not retire subtitle track {id}: {error}");
    }

    private void SetAssPolicy(SubtitlePair pair, SubtitleAppearance style, IReadOnlyList<VideoTrackInfo> tracks)
    {
        string Mode(long? id) => style.UniformAss && tracks.Any(t => t.Type == VideoTrackType.Subtitle &&
            t.Id == id && t.Codec?.ToLowerInvariant() is "ass" or "ssa") ? "strip" : "no";
        Property("sub-ass-override", Mode(pair.Primary));
        Property("secondary-sub-ass-override", Mode(pair.Secondary));
    }

    // Runs inside the native command gate. sub-reload can steal the primary slot
    // from a secondary subtitle. Stage the replacement and switch both slots once.
    private void UpdateSubtitles(SubtitlePair requested, SubtitleAppearance style, string? editPath = null,
        int? code = null, SubtitleTiming? timing = null)
    {
        var before = ReadSubtitlePair();
        var tracks = ReadTracksCore(rawPaths: true);
        var changes = new List<(long Old, string OldPath, long New, string NewPath)>();
        var pair = requested;
        var edited = editPath == null ? null : new FileInfo(editPath);
        try
        {
            foreach (var track in tracks)
            {
                if (track.Type != VideoTrackType.Subtitle || string.IsNullOrEmpty(track.ExternalPath)) continue;
                var source = _subtitleFiles.Resolve(track.ExternalPath);
                var tint = track.Id == requested.Secondary &&
                    Path.GetExtension(source.Original).Equals(".srt", StringComparison.OrdinalIgnoreCase)
                    ? style.SecondaryColor : null;
                var recode = string.Equals(source.Original, editPath, StringComparison.OrdinalIgnoreCase);
                if (source.Tint == tint && !recode) continue;
                var replacement = _subtitleFiles.Prepare(source.Original, tint, recode ? code : null, recode ? timing : null);
                var id = LoadSidecar(replacement);
                changes.Add((track.Id, source.Loaded, id, replacement.Loaded));
                if (track.Id == requested.Primary) pair = pair with { Primary = id };
                if (track.Id == requested.Secondary) pair = pair with { Secondary = id };
            }
            SetAssPolicy(requested, style, tracks);
            if (pair.Primary != before.Primary || pair.Secondary != before.Secondary)
                ResetSeek(trackChanged: true);
            if (pair != before) ApplySubtitlePair(pair);
            if (edited != null) _subtitleFiles.Save(edited, code, timing);
        }
        catch
        {
            try
            {
                SetAssPolicy(before, _display.Appearance, tracks);
                if (ReadSubtitlePair() != before) ApplySubtitlePair(before);
            }
            finally { foreach (var change in changes) RemoveSidecar(change.New, change.NewPath); }
            throw;
        }
        foreach (var change in changes) RemoveSidecar(change.Old, change.OldPath);
        QueueCaptionRefresh();
    }
}
