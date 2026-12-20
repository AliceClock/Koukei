using System.Globalization;
using System.Runtime.InteropServices;
using Koukei.Mpv;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;

namespace Koukei.Video;

public sealed record SubtitleCue(string Text, double Start, double End);
public sealed record SubtitlePair(long? Primary, long? Secondary, double PrimaryDelay,
    double SecondaryDelay, int SecondaryPosition);
public sealed record CapturedPicture(int Width, int Height, byte[] Pixels);

public interface IVideoTools
{
    bool CanUndoSeek(Guid session);
    Task UserSeekAsync(Guid session, double seconds, bool relative = false, CancellationToken token = default);
    Task UndoSeekAsync(Guid session, CancellationToken token = default);
    Task SetSubtitlesAsync(Guid session, SubtitlePair pair, CancellationToken token = default);
    Task<IReadOnlyList<SubtitleCue>> GetSubtitleLinesAsync(Guid session, bool secondary, CancellationToken token = default);
    Task<string> SavePictureAsync(Guid session, bool subtitles, string? path = null, CancellationToken token = default);
    Task<CapturedPicture> CapturePictureAsync(Guid session, bool subtitles, CancellationToken token = default);
}

public sealed partial class MpvVideoPlaybackService : IVideoTools
{
    private void RequireVideoSession(Guid session)
    {
        if (!_isInitialized || _isShutdown || session == Guid.Empty || session != SessionId)
            throw new OperationCanceledException();
    }

    private long? SelectedSubtitle(string property) =>
        TryGetPropertyInt64(_handle, property, out var id) && id > 0 ? id : null;

    private SubtitlePair ReadSubtitlePair()
    {
        TryGetPropertyDouble(_handle, "sub-delay", out var primaryDelay);
        TryGetPropertyDouble(_handle, "secondary-sub-delay", out var secondaryDelay);
        return new(SelectedSubtitle("sid"), SelectedSubtitle("secondary-sid"),
            primaryDelay, secondaryDelay, ReadPosition("secondary-sub-pos"));
    }

    private void ApplySubtitlePair(SubtitlePair pair)
    {
        // mpv can silently ignore a request for a track already in the opposite slot.
        if (SelectedSubtitle("secondary-sid") != pair.Secondary)
            Property("secondary-sid", "no");
        if (SelectedSubtitle("sid") != pair.Primary)
            Property("sid", pair.Primary?.ToString(CultureInfo.InvariantCulture) ?? "no");
        if (pair.Secondary is long secondary && SelectedSubtitle("secondary-sid") != secondary)
            Property("secondary-sid", secondary.ToString(CultureInfo.InvariantCulture));
        if (SelectedSubtitle("sid") != pair.Primary || SelectedSubtitle("secondary-sid") != pair.Secondary)
            throw new InvalidOperationException("mpv did not select the requested subtitles.");
        Property("sub-delay", FormatDouble(pair.PrimaryDelay));
        Property("secondary-sub-delay", FormatDouble(pair.SecondaryDelay));
        Property("secondary-sub-pos", FormatDouble(SubtitleAnchor(pair.SecondaryPosition, _display.Size)));
    }

    public Task SetSubtitlesAsync(Guid session, SubtitlePair pair, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            if (pair.Secondary != null && (pair.Primary == null || pair.Primary == pair.Secondary) ||
                !double.IsFinite(pair.PrimaryDelay) || !double.IsFinite(pair.SecondaryDelay) ||
                pair.SecondaryPosition is < 0 or > 100)
                throw new ArgumentException("Invalid subtitle selection.", nameof(pair));
            UpdateSubtitles(pair, _display.Appearance);
        }, token);

    public Task<IReadOnlyList<SubtitleCue>> GetSubtitleLinesAsync(Guid session, bool secondary, CancellationToken token = default) =>
        ExecuteAsync<IReadOnlyList<SubtitleCue>>(() =>
        {
            RequireVideoSession(session);
            var name = secondary ? "secondary-sub-lines" : "sub-lines";
            if (MpvNative.MpvGetProperty(_handle, name, MpvFormat.Node, out var node) < 0) return [];
            try
            {
                if (node.Format != MpvFormat.NodeArray || node.List == 0) return [];
                var list = Marshal.PtrToStructure<MpvNodeList>(node.List);
                var size = Marshal.SizeOf<MpvNode>();
                var cues = new List<SubtitleCue>();
                for (var i = 0; i < list.Num; ++i)
                {
                    token.ThrowIfCancellationRequested();
                    var line = Marshal.PtrToStructure<MpvNode>(list.Value + checked(i * size));
                    var text = MpvNodeReader.ReadMapValue(line, "text");
                    var start = MpvNodeReader.ReadMapValue(line, "start");
                    var end = MpvNodeReader.ReadMapValue(line, "end");
                    if (text.Format != MpvFormat.String || start.Format != MpvFormat.Double || end.Format != MpvFormat.Double ||
                        !double.IsFinite(start.Double) || !double.IsFinite(end.Double) || end.Double <= start.Double) continue;
                    var value = Marshal.PtrToStringUTF8(text.String)?.Trim();
                    if (!string.IsNullOrEmpty(value)) cues.Add(new(value, start.Double, end.Double));
                }
                return cues.OrderBy(c => c.Start).ToArray();
            }
            finally { MpvNative.MpvFreeNodeContents(ref node); }
        }, token);

    public Task<string> SavePictureAsync(Guid session, bool subtitles, string? path = null, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            if (subtitles) RefreshCaptionLayers();
            var file = path ?? CreateScreenshotPath();
            ThrowIfError($"mpv screenshot {Path.GetExtension(file)} failed", CaptureSdr(() =>
                MpvCommandInvoker.Invoke(_handle, "screenshot-to-file", file, subtitles && HasCaptionLayers ? "window" : subtitles ? "subtitles" : "video")));
            return file;
        }, token);

    public Task<CapturedPicture> CapturePictureAsync(Guid session, bool subtitles, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            if (subtitles) RefreshCaptionLayers();
            return CaptureSdr(() => MpvRawFrame.Read(_handle, 16384, (data, w, h, stride) =>
                new CapturedPicture(w, h, MpvRawFrame.CopyRows(data, w, h, stride)), subtitles, window: subtitles && HasCaptionLayers));
        }, token);
}
