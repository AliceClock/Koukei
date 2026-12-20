using Koukei.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Koukei.UI.Helpers;

// The overlay owns a top-down, premultiplied BGRA DIB. Wrapping its pixels in a
// GDI+ image keeps antialiased strokes transparent, including over a dark desktop.
internal static class DesktopLyricRenderer
{
    private const int PixelFormat32bppPArgb = 0x000E200B;
    private const int UnitPixel = 2, Bold = 1, NoWrap = 0x1000;
    private static nint _token;

    internal static int HeightDip(DesktopLyricsOptions options) =>
        (int)Math.Ceiling((options.Mode == 0 ? 1.6 : 3) * options.FontSize) + 12;

    internal static void Shutdown()
    {
        if (_token == 0) return;
        GdiplusShutdown(_token);
        _token = 0;
    }

    internal static void Draw(nint bits, int width, int height, float scale, DesktopLyricsOptions options,
        string primary, string secondary, LyricProgress progress, bool highContrast)
    {
        if (_token == 0)
            Check(GdiplusStartup(out _token, new StartupInput(1, 0, 0, 1), 0));

        nint bitmap = 0, graphics = 0, family = 0, format = 0, ink = 0, edge = 0;
        try
        {
            Check(GdipCreateBitmapFromScan0(width, height, width * 4, PixelFormat32bppPArgb, bits, out bitmap));
            Check(GdipGetImageGraphicsContext(bitmap, out graphics));
            Check(GdipGraphicsClear(graphics, 0));
            Check(GdipSetSmoothingMode(graphics, 5)); // AntiAlias8x8
            Check(GdipSetTextRenderingHint(graphics, 4)); // Grayscale, no subpixel colour fringes.
            if (GdipCreateFontFamilyFromName(options.FontFamily, 0, out family) != 0 &&
                GdipCreateFontFamilyFromName("Microsoft YaHei UI", 0, out family) != 0)
                Check(GdipGetGenericFontFamilySansSerif(out family));
            Check(GdipIsStyleAvailable(family, Bold, out var boldAvailable));
            Check(GdipCreateStringFormat(NoWrap, 0, out format));
            Check(GdipSetStringFormatAlign(format, 1)); // Center
            Check(GdipSetStringFormatLineAlign(format, 1));
            Check(GdipSetStringFormatTrimming(format, 3)); // EllipsisCharacter

            var size = options.FontSize * scale;
            uint color = highContrast ? SystemColor(8) : 0xFF000000 |
                uint.Parse(options.Color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Check(GdipCreateSolidFill(color, out ink));
            if (options.Outline && !highContrast)
            {
                Check(GdipCreatePen1(OutlineColor(color), Math.Max(2 * scale, size * .095f), UnitPixel, out edge));
                Check(GdipSetPenLineJoin(edge, 2)); // Round
            }

            var inset = 12 * scale;
            var lineWidth = Math.Max(1, width - inset * 2);
            var split = options.Mode == 0 ? height : height * .54f;
            // Draw the second line first so the final highlight clip cannot affect it.
            if (options.Mode != 0 && !string.IsNullOrWhiteSpace(secondary))
                DrawLine(secondary, new Rect(inset, split, lineWidth, height - split), size * .78f, 0, default);
            DrawLine(primary, new Rect(inset, 0, lineWidth, split), size, boldAvailable != 0 ? Bold : 0,
                !highContrast && color == 0xFFFFFFFF ? progress : default);

            void DrawLine(string text, Rect rect, float em, int style, LyricProgress sung)
            {
                // Bound shaping even when an entire file was saved as one line.
                if (text.Length > 2048) text = text[..(char.IsHighSurrogate(text[2047]) ? 2047 : 2048)] + "…";
                text = text.ReplaceLineEndings(" ");
                nint path = 0, background = 0;
                try
                {
                    Check(GdipCreatePath(1, out path)); // Winding preserves overlapping glyphs.
                    Check(GdipAddPathString(path, text, text.Length, family, style, em, rect, format));
                    if (highContrast || !options.Locked)
                    {
                        // Give the gaps between letters a drag target. The empty
                        // margins of a wide overlay still pass clicks through.
                        Check(GdipGetPathWorldBounds(path, out var bounds, 0, 0));
                        Check(GdipCreateSolidFill(highContrast ? SystemColor(5) : 0x01000000u, out background));
                        Check(GdipFillRectangle(graphics, background, bounds.X - inset / 2, rect.Y,
                            bounds.Width + inset, rect.Height));
                    }
                    if (edge != 0) Check(GdipDrawPath(graphics, edge, path));
                    Check(GdipFillPath(graphics, ink, path));
                    if (sung.End > 0)
                        Highlight(graphics, path, family, format, text, rect, em, style, sung);
                }
                finally
                {
                    if (background != 0) GdipDeleteBrush(background);
                    if (path != 0) GdipDeletePath(path);
                }
            }
        }
        finally
        {
            if (edge != 0) GdipDeletePen(edge);
            if (ink != 0) GdipDeleteBrush(ink);
            if (format != 0) GdipDeleteStringFormat(format);
            if (family != 0) GdipDeleteFontFamily(family);
            if (graphics != 0) GdipDeleteGraphics(graphics);
            if (bitmap != 0) GdipDisposeImage(bitmap);
        }
    }

    private static void Highlight(nint graphics, nint path, nint family, nint format,
        string text, Rect rect, float size, int style, LyricProgress sung)
    {
        nint font = 0, region = 0, brush = 0;
        try
        {
            if (sung.End < text.Length || sung.Fraction < 1 && sung.Start < text.Length)
            {
                // Measure the UTF-16 prefix within the entire shaped line. Splitting
                // the string before shaping would shift centred and kerned text.
                Check(GdipCreateFont(family, size, style, UnitPixel, out font));
                Check(GdipCreateRegion(out region));
                void Measure(int start, int end)
                {
                    Check(GdipSetStringFormatMeasurableCharacterRanges(format, 1, new CharacterRange(start, end - start)));
                    Check(GdipMeasureCharacterRanges(graphics, text, text.Length, font, rect, format, 1, region));
                }

                if (sung.End < text.Length)
                {
                    Measure(0, sung.End);
                    Check(GdipSetClipRegion(graphics, region, 0));
                }
                if (sung.Fraction < 1 && sung.Start < text.Length)
                {
                    Measure(sung.Start, Math.Min(sung.End, text.Length));
                    Check(GdipGetRegionBounds(region, graphics, out var word));
                    if (word.Width > 0)
                    {
                        var x = word.X + word.Width * (float)sung.Fraction;
                        Check(GdipSetClipRect(graphics, 0, rect.Y, x, rect.Height, 1)); // Intersect
                    }
                }
            }
            var accent = ((SolidColorBrush)ThemeHelper.Palette(ElementTheme.Dark)["KoukeiAccentBrush"]).Color;
            Check(GdipCreateSolidFill(0xFF000000 | (uint)accent.R << 16 | (uint)accent.G << 8 | accent.B, out brush));
            Check(GdipFillPath(graphics, brush, path));
        }
        finally
        {
            if (brush != 0) GdipDeleteBrush(brush);
            if (region != 0) GdipDeleteRegion(region);
            if (font != 0) GdipDeleteFont(font);
        }
    }

    private static uint OutlineColor(uint argb)
    {
        static double Linear(uint channel)
        {
            var c = (channel & 255) / 255d;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        var luminance = .2126 * Linear(argb >> 16) + .7152 * Linear(argb >> 8) + .0722 * Linear(argb);
        return luminance > .179 ? 0xFF000000 : 0xFFFFFFFF;
    }

    private static uint SystemColor(int index)
    {
        var rgb = GetSysColor(index);
        return 0xFF000000 | (rgb & 255) << 16 | (rgb & 0xFF00) | rgb >> 16;
    }

    private static void Check(int status)
    {
        if (status != 0) throw new ExternalException($"GDI+ desktop lyrics status {status}.");
    }

    private readonly record struct StartupInput(uint Version, nint Callback, int NoThread, int NoCodecs);
    private readonly record struct Rect(float X, float Y, float Width, float Height);
    private readonly record struct CharacterRange(int First, int Length);
    private const string Gdi = "gdiplus.dll";

    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);
    [DllImport(Gdi)] private static extern int GdiplusStartup(out nint token, in StartupInput input, nint output);
    [DllImport(Gdi)] private static extern void GdiplusShutdown(nint token);
    [DllImport(Gdi)] private static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint bits, out nint bitmap);
    [DllImport(Gdi)] private static extern int GdipDisposeImage(nint image);
    [DllImport(Gdi)] private static extern int GdipGetImageGraphicsContext(nint image, out nint graphics);
    [DllImport(Gdi)] private static extern int GdipDeleteGraphics(nint graphics);
    [DllImport(Gdi)] private static extern int GdipGraphicsClear(nint graphics, uint color);
    [DllImport(Gdi)] private static extern int GdipSetSmoothingMode(nint graphics, int mode);
    [DllImport(Gdi)] private static extern int GdipSetTextRenderingHint(nint graphics, int hint);
    [DllImport(Gdi, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GdipCreateFontFamilyFromName(string name, nint collection, out nint family);
    [DllImport(Gdi)] private static extern int GdipGetGenericFontFamilySansSerif(out nint family);
    [DllImport(Gdi)] private static extern int GdipDeleteFontFamily(nint family);
    [DllImport(Gdi)] private static extern int GdipIsStyleAvailable(nint family, int style, out int available);
    [DllImport(Gdi)] private static extern int GdipCreateStringFormat(int flags, ushort language, out nint format);
    [DllImport(Gdi)] private static extern int GdipSetStringFormatAlign(nint format, int alignment);
    [DllImport(Gdi)] private static extern int GdipSetStringFormatLineAlign(nint format, int alignment);
    [DllImport(Gdi)] private static extern int GdipSetStringFormatTrimming(nint format, int trimming);
    [DllImport(Gdi)] private static extern int GdipDeleteStringFormat(nint format);
    [DllImport(Gdi)] private static extern int GdipCreateSolidFill(uint color, out nint brush);
    [DllImport(Gdi)] private static extern int GdipDeleteBrush(nint brush);
    [DllImport(Gdi)] private static extern int GdipFillRectangle(nint graphics, nint brush, float x, float y, float width, float height);
    [DllImport(Gdi)] private static extern int GdipCreatePen1(uint color, float width, int unit, out nint pen);
    [DllImport(Gdi)] private static extern int GdipSetPenLineJoin(nint pen, int join);
    [DllImport(Gdi)] private static extern int GdipDeletePen(nint pen);
    [DllImport(Gdi)] private static extern int GdipCreatePath(int mode, out nint path);
    [DllImport(Gdi, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GdipAddPathString(nint path, string text, int length, nint family, int style, float size, in Rect rect, nint format);
    [DllImport(Gdi)] private static extern int GdipGetPathWorldBounds(nint path, out Rect bounds, nint matrix, nint pen);
    [DllImport(Gdi)] private static extern int GdipDrawPath(nint graphics, nint pen, nint path);
    [DllImport(Gdi)] private static extern int GdipFillPath(nint graphics, nint brush, nint path);
    [DllImport(Gdi)] private static extern int GdipDeletePath(nint path);
    [DllImport(Gdi)] private static extern int GdipCreateFont(nint family, float size, int style, int unit, out nint font);
    [DllImport(Gdi)] private static extern int GdipDeleteFont(nint font);
    [DllImport(Gdi)] private static extern int GdipCreateRegion(out nint region);
    [DllImport(Gdi)] private static extern int GdipDeleteRegion(nint region);
    [DllImport(Gdi)] private static extern int GdipSetClipRegion(nint graphics, nint region, int mode);
    [DllImport(Gdi)] private static extern int GdipGetRegionBounds(nint region, nint graphics, out Rect bounds);
    [DllImport(Gdi)] private static extern int GdipSetClipRect(nint graphics, float x, float y, float width, float height, int mode);
    [DllImport(Gdi)] private static extern int GdipSetStringFormatMeasurableCharacterRanges(nint format, int count, in CharacterRange range);
    [DllImport(Gdi, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GdipMeasureCharacterRanges(nint graphics, string text, int length, nint font, in Rect rect, nint format, int count, in nint region);
}
