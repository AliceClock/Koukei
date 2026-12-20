using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI.Helpers
{
internal sealed partial class DesktopLyricWindow
{
    internal string FirstLine => _primary;
    internal string SecondLine => _secondary;
    internal int Highlighted => _progress.End;
    internal bool OnScreen => Visible && IsWindowVisible(Handle);

    internal void VerifyStyle(bool locked, bool topmost)
    {
        var flags = GetWindowLongW(Handle, ExStyle);
        var hit = SendMessageW(Handle, 0x84, 0, 0);
        Check(OnScreen && (flags & (ToolWindow | Layered | NoActivate)) == (ToolWindow | Layered | NoActivate) &&
            ((flags & Transparent) != 0) == locked && (hit == -1) == locked && ((flags & 8) != 0) == topmost &&
            GetForegroundWindow() != Handle, $"desktop HWND is nonactivating, locked={locked}, topmost={topmost}");
        if (topmost)
        {
            var surface = _surface!;
            int pixel = 0;
            while (pixel < surface.Width * surface.Height && Marshal.ReadByte(surface.Pixels, pixel * 4 + 3) < 240) pixel++;
            var atText = WindowFromPoint(new Point(Bounds.X + pixel % surface.Width, Bounds.Y + pixel / surface.Width));
            Check(pixel < surface.Width * surface.Height && (atText == Handle) != locked,
                $"Windows hit testing on an opaque glyph respects lock={locked}");
            Check(WindowFromPoint(new Point(Bounds.X + 1, Bounds.Y + 1)) != Handle,
                "empty overlay margins never intercept desktop clicks");
        }
    }

    internal void DragBy(int x, int y)
    {
        static nint At(int x, int y) => ((y & 0xffff) << 16) | (x & 0xffff);
        SendMessageW(Handle, 0x201, 1, At(40, 40));
        SendMessageW(Handle, 0x200, 1, At(40 + x, 40 + y));
        SendMessageW(Handle, 0x202, 0, At(40, 40));
    }

    // Read the actual top-down DIB submitted to UpdateLayeredWindow. No other window is captured.
    internal async Task<int> CaptureOverlayAsync(string name)
    {
        var surface = _surface!;
        var bytes = new byte[surface.Width * surface.Height * 4];
        Marshal.Copy(surface.Pixels, bytes, 0, bytes.Length);
        var opaque = 0;
        var clear = 0;
        var tinted = 0;
        for (var i = 0; i < bytes.Length; i += 4)
        {
            if (bytes[i + 3] <= 1) clear++;
            if (bytes[i + 3] < 220) continue;
            opaque++;
            if (bytes[i + 2] > bytes[i + 1] + 30) tinted++;
        }
        Check(clear > bytes.Length / 8 && opaque > 100 && bytes[3] == 0,
            $"{name} text coverage {opaque}, clear background {clear}, tinted {tinted}");
        if (!_accessibility.HighContrast && Highlighted > 0 && _style!.Color == "#FFFFFF")
            Check(tinted > 10, "partial word highlight reaches the layered bitmap");
        using var memory = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, memory);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)surface.Width, (uint)surface.Height, 96, 96, bytes);
        await encoder.FlushAsync();
        using var reader = new DataReader(memory.GetInputStreamAt(0));
        var png = new byte[await reader.LoadAsync((uint)memory.Size)];
        reader.ReadBytes(png);
        await File.WriteAllBytesAsync(Path.Combine(DataLocationHelper.UserDataLocation, name + ".png"), png);
        return tinted;
    }

    [DllImport("user32.dll")] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd, uint message, nuint wp, nint lp);
}
}

namespace Koukei.UI.Pages
{
public sealed partial class AudioPlayerPage
{
    internal async Task ToggleTestDesktopAsync()
    {
        LyricsMenu.ShowAt(LyricsMenuButton);
        await UntilAsync(() => LyricsMenu.IsOpen && LyricsMenu.Items.Count > 0, "music menu ready");
        var item = LyricsMenu.Items.OfType<ToggleMenuFlyoutItem>().Single(i => i.Text == T("DesktopLyrics"));
        Check(!item.IsChecked, "desktop lyrics are opt-in");
        var peer = new Microsoft.UI.Xaml.Automation.Peers.ToggleMenuFlyoutItemAutomationPeer(item);
        ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle)).Toggle();
        LyricsMenu.Hide();
        await UntilAsync(() => _options.Current.DesktopLyrics.Enabled, "desktop lyrics menu enabled");
    }

    internal bool UsesDocument(AudioPlayerPageModel? document) => ReferenceEquals(_model, document);
}
}

namespace Koukei.UI
{
public sealed partial class MainWindow
{
    internal async Task VerifyDesktopLyricsAsync(string[] files)
    {
        await UntilAsync(() => Root.ActualWidth > 0, "shell ready");
        await SetTestSizeAsync(1280, 800);
        var text = Path.ChangeExtension(files[0], ".lrc");
        File.WriteAllText(text, "[00:00.00]<00:00.00>晚风<00:02.50>轻轻吹过<00:04.50>\n[00:05.00]城市的灯火慢慢亮起\n[00:12.00]Night falls softly 雨后的傍晚漫步在海边的小径，远处是风吹过的声音。");
        File.WriteAllText(Path.ChangeExtension(text, ".zh.lrc"), "[00:00.00]A gentle evening breeze");
        File.WriteAllText(Path.ChangeExtension(text, ".romaji.lrc"), "[00:05.00]cheng shi de deng huo man man liang qi");
        await PlayLocalAsync(new[] { files[0], files[1] });
        await UntilAsync(() => _view == ShellView.Audio && _audio.State.Status == AudioPlaybackStatus.Playing &&
            AudioFrame.Content is Pages.AudioPlayerPage { IsLoaded: true }, "music ready");
        await _player.SetPausedAsync(true);
        await _player.SeekAbsoluteAsync(1);
        var session = _audio.State.SessionId;
        var page = (Pages.AudioPlayerPage)AudioFrame.Content;
        Check(_desktopLyrics == null, "no native lyric window when disabled");
        await page.ToggleTestDesktopAsync();
        await UntilAsync(() => _desktopLyrics is { OnScreen: true, Highlighted: 2 }, "real layered window with enhanced lyrics");
        var window = _desktopLyrics!;
        window.VerifyStyle(false, true);
        Check(page.UsesDocument(_desktopDocument) && window.FirstLine == "晚风轻轻吹过" && window.SecondLine == "城市的灯火慢慢亮起",
            "two lines share the music page source");
        await window.CaptureOverlayAsync("desktop-double");
        var initial = window.Bounds;
        window.DragBy(0, -48);
        var moved = window.Bounds;
        Check(moved.Y == initial.Y - 48, "drag messages move the independent overlay");
        await _options.UpdateAsync(o => o with { DesktopLyrics = o.DesktopLyrics with { Locked = true, Mode = 2 } });
        window.VerifyStyle(true, true);
        window.DragBy(0, -40);
        Check(window.Bounds == moved && window.SecondLine == "A gentle evening breeze", "locked position and bilingual text");
        var first = await window.CaptureOverlayAsync("desktop-bilingual");
        await _player.SeekAbsoluteAsync(2.15);
        await UntilAsync(() => Math.Abs(_audio.Position - 2.15) < .05, "seek within the same timed word");
        var later = await window.CaptureOverlayAsync("desktop-sweep");
        if (Helpers.MotionHelper.AnimationsEnabled && first > 0)
            Check(later > first * 1.3, $"desktop sweep advances within a two-character word ({first} to {later} pixels)");
        await _player.SeekAbsoluteAsync(5.2);
        await UntilAsync(() => window.SecondLine.StartsWith("cheng", StringComparison.Ordinal), "romanization fallback");
        await _desktopDocument!.SetTimingAsync(500, 1);
        await UntilAsync(() => window.FirstLine == "晚风轻轻吹过", "calibration updates paused desktop");
        await _desktopDocument.SetTimingAsync(0, 1);
        await UntilAsync(() => window.FirstLine == "城市的灯火慢慢亮起", "reset restores current line");
        Check(_audio.State.SessionId == session && _audio.State.Status == AudioPlaybackStatus.Paused &&
            Math.Abs(_audio.State.Position - 5.2) < .05, "overlay and timing changes preserve session, position and pause");
        await _options.UpdateAsync(o => o with { DesktopLyrics = o.DesktopLyrics with
            { Locked = false, Topmost = false, Mode = 0, Outline = false, FontSize = 36, Color = "#FFCC66" } });
        window.VerifyStyle(false, false);
        Check(window.SecondLine.Length == 0 && window.Bounds.Height < initial.Height, "single line has a smaller window");
        await window.CaptureOverlayAsync("desktop-single");
        await _options.UpdateAsync(o => o with { DesktopLyrics = o.DesktopLyrics with
            { FontSize = 48, FontFamily = "Arial", Width = 560, Outline = true, Color = "#FFFFFF" } });
        await _player.SeekAbsoluteAsync(13);
        await UntilAsync(() => window.FirstLine.StartsWith("Night", StringComparison.Ordinal), "long bilingual line");
        await window.CaptureOverlayAsync("desktop-long");
        var handle = window.Handle;
        await _options.UpdateAsync(o => o with { DesktopLyrics = o.DesktopLyrics with { Enabled = false } });
        Check(_desktopLyrics == null && !DesktopLyricWindow.IsWindow(handle), "disabling destroys HWND");
        await _options.UpdateAsync(o => o with { DesktopLyrics = new() { Enabled = true } });
        window = _desktopLyrics!;
        Check(window.OnScreen && window.Bounds == moved, "reopening restores position");
        ResetDesktopLyricsPosition();
        Check(window.Bounds == initial, "reset returns to the current work area");
        ReturnFromAudioPlayer();
        await _player.SeekAbsoluteAsync(4.4);
        await UntilAsync(() => window.FirstLine == "晚风轻轻吹过", "home retains desktop lyrics");
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.Minimize();
        await UntilAsync(() => presenter.State == OverlappedPresenterState.Minimized && window.OnScreen, "window independent while minimized");
        await _player.SetPausedAsync(false);
        await UntilAsync(() => window.OnScreen && window.FirstLine == "城市的灯火慢慢亮起", "live lyric advance while player minimized");
        await _player.SetPausedAsync(true);
        presenter.Restore();
        await UntilAsync(() => presenter.State != OverlappedPresenterState.Minimized, "main window restored");
        Check(_view == ShellView.Home && _audio.State.SessionId == session, "minimized playback keeps home and session");
        await _audio.NextAsync(PlayerActivationIntent.BackgroundContinuation);
        await UntilAsync(() => _audio.State.SessionId != session && !window.OnScreen, "no stale lyrics after switching to a song without lyrics");
        await _audio.PreviousAsync(PlayerActivationIntent.BackgroundContinuation);
        await UntilAsync(() => window.OnScreen && _audio.State.Status == AudioPlaybackStatus.Playing, "lyrics reappear on the next synchronized song");
        await _player.SeekAbsoluteAsync(1);
        await UntilAsync(() => window.FirstLine == "晚风轻轻吹过" && window.Highlighted == 2, "word clock after background return");
        Check(_view == ShellView.Home,
            "switching songs updates the desktop overlay without leaving home");
        await PlayLocalAsync(new[] { Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO")! });
        await UntilAsync(() => _view == ShellView.Video && !window.OnScreen, "video hides desktop lyrics");
        Check(_options.Current.DesktopLyrics.Enabled, "switching to video retains the opt-in preference");
        await VideoPlayerView.CloseCurrentAsync();
    }
}
}
