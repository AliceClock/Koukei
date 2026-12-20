using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Koukei.Mpv;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;

namespace Koukei.Video;

internal readonly record struct CaptionBounds(double Left, double Top, double Right, double Bottom)
{
    internal double AnchorX { get; init; }
}

public sealed partial class MpvVideoPlaybackService
{
    // Keep both original tracks selected. mpv still resolves cue timing, seeking,
    // encoding and delay. Only a horizontally displaced slot needs an ASS event.
    private sealed class CaptionLayer(int id, bool second)
    {
        internal int Id => id;
        internal string Prefix => second ? "secondary-" : "";
        internal string Track => second ? "current-tracks/sub2/" : "current-tracks/sub/";
        internal bool Active;
        internal string? Measured;
        internal int Width;
        internal CaptionBounds Extent;
        internal CaptionBounds? Bounds;
        internal string? Event;

        internal void Reset()
        {
            Active = false;
            Measured = Event = null;
            Bounds = null;
        }
    }

    private readonly CaptionLayer _primaryLayer = new(41, false);
    private readonly CaptionLayer _secondaryLayer = new(42, true);
    private int _captionQueued;
    private bool HasCaptionLayers => _primaryLayer.Active || _secondaryLayer.Active;

    private void QueueCaptionRefresh()
    {
        if (_display is { PrimaryHorizontal: 50, SecondaryHorizontal: 50 } ||
            Interlocked.Exchange(ref _captionQueued, 1) != 0) return;
        _ = UpdateCaptionsAsync();
    }

    private async Task UpdateCaptionsAsync()
    {
        try
        {
            await ExecuteAsync(() =>
            {
                Interlocked.Exchange(ref _captionQueued, 0);
                RefreshCaptionLayers();
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _captionQueued, 0);
            if (!_isShutdown && !_isDisposed) Trace.TraceWarning("Subtitle placement: {0}", ex.Message);
        }
    }

    private void RefreshCaptionLayers()
    {
        if (!_isInitialized || _isShutdown || !_isCurrentFileLoaded) return;
        if (!HasCaptionLayers && _display is { PrimaryHorizontal: 50, SecondaryHorizontal: 50 }) return;
        TryGetPropertyInt64(_handle, "osd-dimensions/w", out var w);
        TryGetPropertyInt64(_handle, "osd-dimensions/h", out var h);
        if (w <= 0 || h <= 0) return;
        int width = Math.Clamp((int)Math.Round(720d * w / h), 1, 32768);
        DrawCaption(_primaryLayer, _display.PrimaryHorizontal, width);
        DrawCaption(_secondaryLayer, _display.SecondaryHorizontal, width);
    }

    private void ClearCaptionLayers()
    {
        RemoveCaption(_primaryLayer);
        RemoveCaption(_secondaryLayer);
    }

    private void RemoveCaption(CaptionLayer layer)
    {
        if (!layer.Active) return;
        Property(layer.Prefix + "sub-visibility", "yes");
        Overlay(layer.Id, "", 0);
        layer.Reset();
    }

    private void Overlay(int id, string data, int width)
    {
        ThrowIfError("mpv subtitle overlay", MpvCommandInvoker.Invoke(_handle, "osd-overlay",
            id.ToString(CultureInfo.InvariantCulture), data.Length == 0 ? "none" : "ass-events",
            data, width.ToString(CultureInfo.InvariantCulture), "720"));
    }

    private void DrawCaption(CaptionLayer layer, int x, int width)
    {
        var style = _display.Appearance;
        if (x == 50 || !TryGetPropertyString(_handle, layer.Track + "codec", out var codec) ||
            !MovableCaption(codec, style.UniformAss))
        {
            RemoveCaption(layer);
            return;
        }

        TryGetPropertyString(_handle, layer.Prefix + "sub-text", out var text);
        var data = "";
        CaptionBounds? bounds = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            var color = style.Color;
            if (layer == _secondaryLayer && style.SecondaryColor != null &&
                TryGetPropertyString(_handle, layer.Track + "external-filename", out var path) &&
                !string.IsNullOrEmpty(path) && _subtitleFiles.Resolve(path).Original.EndsWith(".srt", StringComparison.OrdinalIgnoreCase))
                color = style.SecondaryColor;

            var body = CaptionText(text, SubtitleColor(color, _target.SubtitleWhite), _display);
            if (layer.Measured != body || layer.Width != width)
            {
                layer.Extent = MeasureCaption(body, width);
                layer.Measured = body;
                layer.Width = width;
                layer.Event = null;
            }

            var size = layer.Extent;
            var halfW = (size.Right - size.Left) / 2;
            var halfH = (size.Bottom - size.Top) / 2;
            var inset = _display.Background > 0 ? 7 : 2;
            // Match mpv's bottom-center text anchor. Re-centering the ink bounds
            // would move the baseline and punctuation every time X crosses 50%.
            var offsetX = (size.Left + size.Right) / 2;
            var offsetY = (size.Top + size.Bottom) / 2;
            var cx = LimitCenter(width * x / 100d + offsetX, width, halfW + inset);
            var y = ReadPosition(layer.Prefix + "sub-pos");
            var anchorY = _display.Size + y * SubtitleTravel(_display.Size) * 7.2;
            // Measured on the 720-unit ASS canvas against native SubRip playback.
            // Keep the baseline steady when entering or leaving center snap.
            const double baselineCorrection = 1.5;
            var cy = LimitCenter(anchorY + offsetY + baselineCorrection, 720, halfH + inset);
            var originX = cx - offsetX;
            var originY = cy - offsetY;
            bounds = new((cx - halfW) / width, (cy - halfH) / 720, (cx + halfW) / width, (cy + halfH) / 720)
                { AnchorX = originX / width };
            data = At(originX, originY) + body;
            if (_display.Background > 0)
                data = CaptionBox(cx - halfW - 5, cy - halfH - 4, halfW * 2 + 10, halfH * 2 + 8, _display.Background)
                    + "\n" + data;
        }

        if (layer.Event != data) Overlay(layer.Id, data, width);
        if (!layer.Active)
        {
            try { Property(layer.Prefix + "sub-visibility", "no"); }
            catch { Overlay(layer.Id, "", 0); throw; }
        }
        layer.Active = true;
        layer.Bounds = bounds;
        layer.Event = data;
    }

    internal static bool MovableCaption(string? codec, bool uniformAss) => codec?.ToLowerInvariant() switch
    {
        "ass" or "ssa" => uniformAss,
        "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "pgs" or "vobsub" or "xsub" => false,
        _ => true
    };

    private static double LimitCenter(double value, double total, double margin) =>
        margin * 2 >= total ? total / 2 : Math.Clamp(value, margin, total - margin);

    private static string At(double x, double y) =>
        @"{\an2\pos(" + FormatDouble(x) + "," + FormatDouble(y) + ")}";

    private static string CaptionBox(double x, double y, double width, double height, int opacity)
    {
        var alpha = 255 - Math.Clamp(opacity, 0, 100) * 255 / 100;
        var w = FormatDouble(width);
        var h = FormatDouble(height);
        return @"{\an7\pos(" + FormatDouble(x) + "," + FormatDouble(y) +
            @")\bord0\shad0\1c&H000000&\1a&H" + alpha.ToString("X2", CultureInfo.InvariantCulture) +
            @"&\p1}m 0 0 l " + w + " 0 " + w + " " + h + " 0 " + h;
    }

    internal static string CaptionText(string text, string color, VideoDisplayOptions options)
    {
        static string Bgr(string rgb) => rgb.Length == 7 && rgb[0] == '#' &&
            int.TryParse(rgb.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)
            ? rgb.Substring(5, 2) + rgb.Substring(3, 2) + rgb.Substring(1, 2) : "FFFFFF";
        var font = options.Appearance.Font;
        if (font.IndexOfAny(['\\', '{', '}', '\n', '\r']) >= 0) font = "sans-serif";
        // Treat the decoded text as literal content, including ASS-looking strings.
        var literal = text.Replace("\\", "\\\u200B").Replace("{", @"\{").Replace("}", @"\}")
            .ReplaceLineEndings(@"\N");
        return @"{\fn" + font + @"\fs" + options.Size + @"\bord" + options.Outline +
            @"\shad0\1c&H" + Bgr(color) + @"&\3c&H" + Bgr(options.Appearance.OutlineColor) + "&}" + literal;
    }

    // Measure with the same libass instance as playback. The hidden measurement
    // never flashes on screen and is reused while dragging a cue.
    private CaptionBounds MeasureCaption(string text, int width)
    {
        string[] args = ["osd-overlay", "43", "ass-events", At(width / 2d, 360) + text,
            width.ToString(CultureInfo.InvariantCulture), "720", "0", "yes", "yes"];
        var pointers = new nint[args.Length + 1];
        var argv = Marshal.AllocCoTaskMem(pointers.Length * IntPtr.Size);
        var result = default(MpvNode);
        try
        {
            for (var i = 0; i < args.Length; ++i) pointers[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            Marshal.Copy(pointers, 0, argv, pointers.Length);
            ThrowIfError("mpv subtitle bounds", MpvNative.MpvCommandRet(_handle, argv, out result));
            double Edge(string name) => MpvNodeReader.ReadMapValue(result, name).Double;
            return new(Edge("x0") - width / 2d, Edge("y0") - 360, Edge("x1") - width / 2d, Edge("y1") - 360);
        }
        finally
        {
            if (result.Format != MpvFormat.None) MpvNative.MpvFreeNodeContents(ref result);
            Marshal.FreeCoTaskMem(argv);
            foreach (var pointer in pointers) Marshal.FreeCoTaskMem(pointer);
        }
    }
}
