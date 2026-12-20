using LibMpv.Managed.Interop;
using Koukei.Mpv.Interop;

namespace Koukei.Video;

public sealed record SubtitleAppearance(string Font = "sans-serif", string Color = "#FFFFFF",
    string OutlineColor = "#000000", string? SecondaryColor = null, bool UniformAss = false);

public sealed record VideoDisplayOptions(int Aspect = 0, int Size = 55, int Position = 100,
    int Outline = 3, int Background = 0, string Device = "auto")
{
    public SubtitleAppearance Appearance { get; init; } = new();
    internal int PrimaryHorizontal { get; init; } = 50;
    internal int SecondaryHorizontal { get; init; } = 50;

    public VideoDisplayOptions WithSubtitles(VideoDisplayOptions from) => this with
    {
        PrimaryHorizontal = from.PrimaryHorizontal, SecondaryHorizontal = from.SecondaryHorizontal,
        Appearance = from.Appearance, Size = from.Size, Position = from.Position,
        Outline = from.Outline, Background = from.Background
    };
}
public sealed record PictureControls(int Brightness = 0, int Contrast = 0, int Saturation = 0, int Hue = 0);

public interface IVideoAdjustments
{
    Task ConfigureAsync(VideoDisplayOptions options, CancellationToken token = default);
    Task SetPictureAsync(Guid session, PictureControls controls);
    Task StepAsync(Guid session, bool forward);
    Task LoopAsync(Guid session, double? start, double? end);
}

public sealed partial class MpvVideoPlaybackService : IVideoAdjustments
{
    private volatile VideoDisplayOptions _display = new();
    private PictureControls _picture = new();

    private IEnumerable<(string Name, string Value)> DisplayProperties(VideoDisplayOptions o)
    {
        yield return ("video-aspect-override", o.Aspect switch { 3 => "16:9", 4 => "4:3", _ => "-1" });
        yield return ("video-unscaled", o.Aspect == 1 ? "downscale-big" : "no");
        yield return ("panscan", o.Aspect == 2 ? "1" : "0");
        yield return ("sub-font", o.Appearance.Font);
        yield return ("sub-color", SubtitleColor(o.Appearance.Color, _target.SubtitleWhite));
        yield return ("sub-outline-color", o.Appearance.OutlineColor);
        yield return ("sub-border-style", o.Background > 0 ? "background-box" : "outline-and-shadow");
        yield return ("sub-font-size", FormatDouble(o.Size));
        yield return ("sub-pos", FormatDouble(SubtitleAnchor(o.Position, o.Size)));
        yield return ("sub-outline-size", FormatDouble(o.Outline));
        yield return ("sub-back-color", $"#{Math.Clamp(o.Background, 0, 100) * 255 / 100:X2}000000");
        yield return ("audio-device", o.Device);
    }

    private void Property(string name, string value) =>
        ThrowIfError($"mpv {name}", MpvNative.MpvSetPropertyString(_handle, name, value));

    public Task ConfigureAsync(VideoDisplayOptions options, CancellationToken token = default) =>
        ExecuteAsync(() => ApplyDisplay(options, live: false), token);

    private void ApplyDisplay(VideoDisplayOptions options, bool live)
    {
        lock (_colorGate) ApplyDisplayCore(options, live);
    }

    private void ApplyDisplayCore(VideoDisplayOptions options, bool live)
    {
        if (_isInitialized && !_isShutdown)
        {
            var previous = DisplayProperties(_display).ToDictionary(p => p.Name, p => p.Value);
            var changed = new List<string>();
            var resizeSecond = live && options.Size != _display.Size && SelectedSubtitle("secondary-sid") != null;
            var second = resizeSecond ? ReadPosition("secondary-sub-pos") : 0;
            try
            {
                foreach (var (name, value) in DisplayProperties(options))
                {
                    if (previous[name] == value) continue;
                    Property(name, value);
                    changed.Add(name);
                }
                if (live && (_display.Appearance.SecondaryColor != options.Appearance.SecondaryColor ||
                             _display.Appearance.UniformAss != options.Appearance.UniformAss))
                    UpdateSubtitles(ReadSubtitlePair(), options.Appearance);
                if (resizeSecond)
                    Property("secondary-sub-pos", FormatDouble(SubtitleAnchor(second, options.Size)));
            }
            catch
            {
                foreach (var key in changed) Property(key, previous[key]);
                throw;
            }
        }
        _display = options;
        if (live) RefreshCaptionLayers();
    }

    private void ChangePicture(PictureControls controls)
    {
        Property("brightness", FormatDouble(controls.Brightness));
        Property("contrast", FormatDouble(controls.Contrast));
        Property("saturation", FormatDouble(controls.Saturation));
        Property("hue", FormatDouble(controls.Hue));
        _picture = controls;
    }

    public Task SetPictureAsync(Guid session, PictureControls controls) => ExecuteAsync(() =>
    {
        if (session == SessionId && _isInitialized && !_isShutdown) ChangePicture(controls);
    }, CancellationToken.None);

    public Task StepAsync(Guid session, bool forward) => ExecuteAsync(() =>
    {
        if (session != SessionId || !_isInitialized || _isShutdown ||
            !TryGetPropertyFlag(_handle, "pause", out var paused) || !paused) return;
        ThrowIfError("mpv frame step", MpvCommandInvoker.Invoke(_handle, forward ? "frame-step" : "frame-back-step"));
    }, CancellationToken.None);

    public Task LoopAsync(Guid session, double? start, double? end) => ExecuteAsync(() =>
    {
        if (session != SessionId || !_isInitialized || _isShutdown) return;
        if (start is not null && (!(start >= 0) || !(end > start))) throw new ArgumentOutOfRangeException(nameof(end));
        Property("ab-loop-b", "no");
        Property("ab-loop-a", start is null ? "no" : FormatDouble(start.Value));
        if (end is { } point) Property("ab-loop-b", FormatDouble(point));
    }, CancellationToken.None);
}
