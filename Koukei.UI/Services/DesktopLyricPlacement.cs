using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Koukei.UI.Services;

// The monitor work area and the overlay bounds use physical desktop coordinates.
internal readonly record struct LyricMonitor(string Id, int Left, int Top, int Width, int Height, int Dpi);
internal readonly record struct LyricBounds(int X, int Y, int Width, int Height);

internal sealed class DesktopLyricPlacement
{
    // The most recently dragged screen comes first. A temporary fallback never replaces it.
    private sealed record Anchor(string Id, [property: JsonRequired] double X, [property: JsonRequired] double Y);
    private readonly string _file;
    private Anchor[] _anchors;

    public DesktopLyricPlacement(string directory)
    {
        _file = Path.Combine(directory, "desktop-lyrics-placement.json");
        try
        {
            var saved = File.Exists(_file) ? JsonSerializer.Deserialize<Anchor[]>(File.ReadAllBytes(_file)) : null;
            _anchors = saved?.Where(a => a is { X: >= 0 and <= 1, Y: >= 0 and <= 1 } &&
                !string.IsNullOrWhiteSpace(a.Id)).ToArray() ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _anchors = [];
        }
    }

    private static bool Matches(Anchor anchor, LyricMonitor screen) =>
        string.Equals(anchor.Id, screen.Id, StringComparison.OrdinalIgnoreCase);

    public LyricMonitor Select(IReadOnlyList<LyricMonitor> screens, LyricMonitor fallback)
    {
        if (_anchors.Length > 0)
            foreach (var screen in screens)
                if (Matches(_anchors[0], screen)) return screen;
        return fallback;
    }

    public LyricBounds Resolve(LyricMonitor screen, int widthDip, int heightDip)
    {
        var scale = screen.Dpi > 0 ? screen.Dpi / 96d : 1;
        int Pixels(int dip) => (int)Math.Round(dip * scale, MidpointRounding.AwayFromZero);
        var width = Math.Clamp(Pixels(widthDip), 1, screen.Width);
        var height = Math.Clamp(Pixels(heightDip), 1, screen.Height);
        var saved = Array.Find(_anchors, a => Matches(a, screen));
        var left = (int)Math.Round((saved?.X ?? .5) * screen.Width - width / 2d);
        var top = saved is null ? screen.Height - height - Pixels(80)
            : (int)Math.Round(saved.Y * screen.Height - height / 2d);
        return new(screen.Left + Math.Clamp(left, 0, screen.Width - width),
            screen.Top + Math.Clamp(top, 0, screen.Height - height), width, height);
    }

    public void Remember(LyricMonitor screen, LyricBounds bounds)
    {
        // Store the centre relative to the work area, independent of DPI and font size.
        var anchor = new Anchor(screen.Id,
            Math.Clamp((bounds.X - screen.Left + bounds.Width / 2d) / screen.Width, 0, 1),
            Math.Clamp((bounds.Y - screen.Top + bounds.Height / 2d) / screen.Height, 0, 1));
        Anchor[] next = [anchor, .. _anchors.Where(a => !Matches(a, screen))];
        var directory = Path.GetDirectoryName(_file)!;
        Directory.CreateDirectory(directory);
        var staging = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(staging, JsonSerializer.SerializeToUtf8Bytes(next));
            File.Move(staging, _file, overwrite: true);
            _anchors = next;
        }
        finally { File.Delete(staging); }
    }

    public void Reset()
    {
        if (File.Exists(_file)) File.Delete(_file);
        _anchors = [];
    }
}
