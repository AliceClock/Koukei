using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using static Koukei.UI.Services.ShortcutModifiers;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI
{
public sealed partial class MainWindow
{
    internal async Task VerifySubtitleEditingAsync()
    {
        await UntilAsync(() => Root.ActualWidth > 0, "root ready");
        ShowSettings();
        await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings ready");
        await ((Pages.SettingsPage)SettingsFrame.Content).CheckSubtitleSettingsAsync(this);
        ReturnFromSettings();
        var file = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "seek-resume.mkv");
        await SetTestSizeAsync(1280, 800);
        await PlayLocalAsync(new[] { file });
        try
        {
            await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, Duration: > 21 },
                "subtitle test video", 10000);
            await _videoView!.CheckSubtitlePanelAsync(this);
            await VideoPlayerView.CloseCurrentAsync();
            await PlayLocalAsync(new[] { file });
            await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, Duration: > 21 },
                "subtitle test reopened", 10000);
            await _videoView!.CheckReopenedPlacementAsync(this);
        }
        finally { await VideoPlayerView.CloseCurrentAsync(); }
    }
}

public sealed partial class VideoPlayerView
{
    internal async Task CheckSubtitlePanelAsync(MainWindow host)
    {
        await UntilAsync(() => _swapChainReference != null && _playbackState.Position > .1, "video playing");
        await _player.SetPausedAsync(true);
        var session = _player.SessionId;
        var display = (ISubtitlePresentation)_player;
        var tools = (IVideoTools)_player;
        var primary = (await _player.GetTracksAsync()).Single(t => t.Type == VideoTrackType.Subtitle);
        var folder = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!;
        var file = Path.Combine(folder, "demo.chs.srt");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllBytes(file, Encoding.GetEncoding(54936).GetBytes("1\n00:00:00,000 --> 00:00:18,000\n简体中文测试，明天再见。\n"));
        await _playbackCoordinator.ConfigureSubtitlesAsync(session, new(primary.Id, null, 0, .1, 6), file);
        await JumpAsync(1.5);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 1.5) < .08, "paused with captions");
        OpenSubtitleStyle(session, display);
        await UntilAsync(() => _subtitlePanel?.IsOpen == true && !_isPlayerChromeVisible, "style panel with clear canvas");
        var root = (Grid)_subtitlePanel!.Content;
        var panel = (StackPanel)((ScrollViewer)root.Children[2]).Content;
        var editor = panel.Children.OfType<SubtitleStyleEditor>().Single();
        editor.Change(editor.Value with { Size = 62, Appearance = editor.Value.Appearance with { SecondaryColor = "#FFE080" } });
        await UntilAsync(() => display.CurrentDisplay.Size == 62, "session style");
        await Task.Delay(300);
        Check(host._options.Current.SubtitleSize == 55 && _playbackState.IsPaused, "preview isolated from settings");
        await host.CaptureShellAsync("subtitle-side", root);
        await tools.SavePictureAsync(session, true, Path.Combine(folder, "captioned-frame.png"));
        _subtitlePanel.Hide();
        await UntilAsync(() => _subtitlePanel == null, "panel closes");
        Check(display.CurrentDisplay.Size == 62, "preview survives dismissal");
        await EnterMiniModeAsync();
        await UntilAsync(() => _isMiniMode, "mini view");
        Check(display.CurrentDisplay.Size == 62 && display.CurrentDisplay.Appearance.SecondaryColor == "#FFE080",
            "mini keeps trial subtitle appearance");
        AttachToHost();
        await Task.Delay(220);
        await host.SetTestSizeAsync(480, 520);
        OpenSubtitleEncoding(session, display, file, "SubCodeSecondary");
        await UntilAsync(() => _subtitlePanel?.IsOpen == true, "encoding panel");
        root = (Grid)_subtitlePanel!.Content;
        panel = (StackPanel)((ScrollViewer)root.Children[2]).Content;
        var choices = panel.Children.OfType<ComboBox>().Single();
        var apply = panel.Children.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "SubApply");
        await UntilAsync(() => apply.IsEnabled && choices.SelectedIndex == 0, "automatic decoding");
        choices.SelectedIndex = 1;
        await UntilAsync(() => panel.Children.OfType<TextBlock>().Any(b => b.Text == SubLabel("SubCodeInvalid")), "invalid UTF-8");
        Check(!apply.IsEnabled, "invalid preview cannot replace subtitles");
        choices.SelectedIndex = 4;
        await UntilAsync(() => apply.IsEnabled && panel.Children.OfType<TextBlock>().Any(b => b.Text.Contains("简体中文")), "GB18030 preview");
        await Task.Delay(260);
        await host.CaptureShellAsync("subtitle-encoding", root);
        ((IInvokeProvider)new ButtonAutomationPeer(apply).GetPattern(PatternInterface.Invoke)).Invoke();
        await UntilAsync(() => _subtitlePanel == null, "encoding saved");
        Check((await display.PreviewEncodingAsync(session, file, null)).Selection == 54936 &&
            (await _player.GetTracksAsync()).Single(t => t.IsSecondary).ExternalPath == file &&
            _playbackState.IsPaused && Math.Abs(_playbackState.Position - 1.5) < .08, "corrected track keeps source and time");
        OpenSubtitleStyle(session, display);
        await UntilAsync(() => _subtitlePanel?.IsOpen == true, "reopen style");
        root = (Grid)_subtitlePanel!.Content;
        panel = (StackPanel)((ScrollViewer)root.Children[2]).Content;
        var save = panel.Children.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "SubMakeDefault");
        ((IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke)).Invoke();
        await UntilAsync(() => host._options.Current.SubtitleSize == 62, "set default");
        await host.CaptureShellAsync("subtitle-side-small", root);
        _subtitlePanel.Hide();
        await UntilAsync(() => _subtitlePanel == null, "style closed before dragging");
        await CheckPlacementAsync(host, folder);
        await CheckHorizontalPlacementAsync(host, folder);
    }

    private static bool PixelChanged(CapturedPicture first, CapturedPicture second, int i) =>
        Math.Abs(first.Pixels[i] - second.Pixels[i]) + Math.Abs(first.Pixels[i + 1] - second.Pixels[i + 1]) +
        Math.Abs(first.Pixels[i + 2] - second.Pixels[i + 2]) >= 75;

    private async Task CheckPlacementAsync(MainWindow host, string folder)
    {
        var native = (MpvVideoPlaybackService)_player;
        var session = native.SessionId;
        var before = await native.ReadSubtitlePlacementAsync(session);
        Check(before.Primary != null && before.Secondary != null && !string.IsNullOrEmpty(before.Text)
            && !string.IsNullOrEmpty(before.SecondText), $"live subtitle cues {before.Primary?.Codec}/{before.Secondary?.Codec}");
        var raw = await native.CapturePictureAsync(session, false);
        async Task<(double Upper, double Lower)> Locations(string name)
        {
            await Task.Delay(150);
            var frame = await native.CapturePictureAsync(session, true);
            await native.SavePictureAsync(session, true, Path.Combine(folder, "position-" + name + ".png"));
            double Center(int from, int to)
            {
                long count = 0, sum = 0;
                for (var y = from; y < to; y++)
                    for (var x = 0; x < raw.Width; x++)
                    {
                        int i = (y * raw.Width + x) * 4;
                        if (!PixelChanged(raw, frame, i)) continue;
                        count++;
                        sum += y;
                    }
                Check(count > 10, name + " rendered caption pixels");
                return (double)sum / count / raw.Height;
            }
            var result = (Center(0, raw.Height / 2), Center(raw.Height / 2, raw.Height));
            App.WriteStartupDiagnostic($"PLACEMENT {name} upper={result.Item1:F3} lower={result.Item2:F3}");
            return result;
        }
        async Task Drag(double start, int delta, bool cancel = false, double horizontal = .5)
        {
            var x = (int)Math.Round(VideoPanel.ActualWidth * GetVideoCompositionScaleX() * horizontal);
            var height = VideoPanel.ActualHeight * GetVideoCompositionScaleY();
            var y = (int)Math.Round(start * height);
            var travel = _positionMode ? (SubtitlePlacementLayer.ActualHeight - PrimaryHandle.ActualHeight) * GetVideoCompositionScaleY()
                : height * MpvVideoPlaybackService.SubtitleTravel(native.CurrentDisplay.Size);
            var end = y + (int)Math.Round(delta * travel / 100);
            SurfaceButtonDown(new(NativeMpvMouseInputKind.LeftDown, x, y, 0));
            for (int i = 1; i <= 12; i++)
                MoveVideoPointer(new(NativeMpvMouseInputKind.Move, x, y + (end-y) * i / 12, 0));
            if (cancel)
            {
                await UntilAsync(() => native.CurrentDisplay.Position == 68, "live drag preview");
                Check(_playbackCoordinator.SubtitlePositions(session).PrimaryPosition == 78, "no save until release");
                Check(DispatchShortcut(new(0x1B), false), "escape consumes drag");
            }
            SurfaceButtonUp(new(NativeMpvMouseInputKind.LeftUp, x, end, 0));
            await UntilAsync(() => _subtitleDrag == null, "position gesture complete");
        }

        var original = await Locations("original");
        await Drag(original.Lower, -22);
        var changed = await Locations("primary");
        Check(changed.Lower < original.Lower - .14 && Math.Abs(changed.Upper - original.Upper) < .01,
            "primary drag only moves lower pixels");
        await Drag(changed.Lower, -10, true);
        Check(native.CurrentDisplay.Position == 78, "escape rolled back");
        await Drag(original.Upper, 19);
        var dual = await Locations("both");
        Check(dual.Upper > original.Upper + .12 && Math.Abs(dual.Lower - changed.Lower) < .01,
            "secondary drag only moves upper pixels");
        await Drag(dual.Upper, 3);
        Check(_playbackCoordinator.SubtitlePositions(session).SecondaryPosition == 28, "drag secondary again by visible text");
        await Drag((await Locations("second-move")).Upper, -3);
        var after = await native.ReadSubtitlePlacementAsync(session);
        BeginPlacement(native, after.Primary, after.Secondary);
        await UntilAsync(() => PrimaryHandle.ActualHeight > 0 && SecondaryHandle.ActualHeight > 0, "position handles");
        await host.CaptureShellAsync("subtitle-placement", SubtitlePlacementLayer);
        await Drag(.76, -2, horizontal: .07);
        FinishPlacementClicked(FinishPlacement, null!);
        Check(native.CurrentDisplay.Position == 76 && !_positionMode, "edge handle drag");
        Check(DispatchShortcut(new(0x28, Ctrl), false) && DispatchShortcut(new(0x28, Ctrl), true), "primary repeat");
        Check(DispatchShortcut(new(0x26, Ctrl | Shift), false), "secondary shortcut");
        await UntilAsync(() => _playbackCoordinator.SubtitlePositions(session) is
            { PrimaryPosition: 78, SecondaryPosition: 24 }, "independent positions committed");
        Check(host._options.Current.SubtitlePosition == 100 && _playbackState.IsPaused &&
            Math.Abs(_playbackState.Position - 1.5) < .08, "position changes preserve defaults and playback");
    }

    private async Task CheckHorizontalPlacementAsync(MainWindow host, string folder)
    {
        var native = (MpvVideoPlaybackService)_player;
        var session = native.SessionId;
        await host.SetTestSizeAsync(1280, 800);
        var width = VideoPanel.ActualWidth * GetVideoCompositionScaleX();
        var height = VideoPanel.ActualHeight * GetVideoCompositionScaleY();
        async Task Drag(double start, double y, double to, bool snap = false, int vertical = 0, bool cancel = false)
        {
            var x = (int)Math.Round(width * start);
            var end = (int)Math.Round(width * to);
            var row = (int)Math.Round(height * y);
            var dy = (int)Math.Round(height * MpvVideoPlaybackService.SubtitleTravel(native.CurrentDisplay.Size) * vertical / 100);
            SurfaceButtonDown(new(NativeMpvMouseInputKind.LeftDown, x, row, 0));
            for (int i = 1; i <= 8; i++)
                MoveVideoPointer(new(NativeMpvMouseInputKind.Move, x + (end - x) * i / 8, row + dy * i / 8, 0));
            if (snap) await UntilAsync(() => SubtitleCenterGuide.Visibility == Visibility.Visible, "center guide");
            if (cancel)
            {
                await UntilAsync(() => native.CurrentDisplay is { PrimaryHorizontal: 65, Position: 68 }, "two-axis preview");
                Check(DispatchShortcut(new(0x1B), false), "cancel diagonal drag");
            }
            SurfaceButtonUp(new(NativeMpvMouseInputKind.LeftUp, end, row + dy, 0));
            await UntilAsync(() => _subtitleDrag == null, "horizontal gesture complete");
        }

        var centered = await native.TestNativeSubtitleFrameAsync(false);
        var clean = await native.TestNativeSubtitleFrameAsync(true);
        await Drag(.5, .72, .32);
        var moved = await native.ReadSubtitlePlacementAsync(session);
        Check(moved.Primary is { SubtitleHorizontal: 32, SubtitlePosition: 78, CaptionBounds: not null } &&
            moved.Secondary is { SubtitleHorizontal: 50, SubtitlePosition: 24, CaptionBounds: null },
            $"horizontal primary {moved.Primary?.SubtitleHorizontal}/{moved.Primary?.CaptionBounds}, OSD {await native.TestOptionAsync("osd-dimensions")}");
        await Drag(.32, .72, .65, vertical: -10, cancel: true);
        Check(native.CurrentDisplay is { PrimaryHorizontal: 32, Position: 78 } &&
            _playbackCoordinator.SubtitlePositions(session) is { PrimaryHorizontal: 32, PrimaryPosition: 78 },
            "escape restores both coordinates and leaves file unchanged");
        await Drag(.32, .72, .505, true);
        Check(native.CurrentDisplay.PrimaryHorizontal == 50 && await native.TestOptionAsync("sub-visibility") == "yes",
            "snapped to original native track");
        await Drag(.5, .72, .32);
        await Drag(.5, .25, .61);
        Check(DispatchShortcut(new(0xBC, Ctrl), false) && DispatchShortcut(new(0xBE, Ctrl | Shift), false),
            "independent horizontal keys");
        await UntilAsync(() => _playbackCoordinator.SubtitlePositions(session) is
            { PrimaryHorizontal: 31, SecondaryHorizontal: 62, PrimaryPosition: 78, SecondaryPosition: 24 }, "two axes saved");
        var pair = await native.ReadSubtitlePlacementAsync(session);
        Check(pair.Primary?.CaptionBounds is { Right: < .49 } && pair.Secondary?.CaptionBounds is { Right: <= 1 },
            $"two displaced tracks {pair.Primary?.CaptionBounds} {pair.Secondary?.CaptionBounds}");
        await Task.Delay(180);
        await native.SavePictureAsync(session, true, Path.Combine(folder, "position-xy.png"));
        var xy = await native.CapturePictureAsync(session, true);
        App.WriteStartupDiagnostic($"XY capture {xy.Width} x {xy.Height}");
        double MidY(CapturedPicture frame, int start, int end)
        {
            int min = end, max = start;
            for (int row = start; row < end; row++)
                for (int x = 0; x < frame.Width; ++x)
                {
                    int i = (row * frame.Width + x) * 4;
                    if (!PixelChanged(clean, frame, i)) continue;
                    min = Math.Min(min, row);
                    max = Math.Max(max, row);
                    break;
                }
            Check(max > min, "visible caption in viewport");
            return (max + min) / 2d;
        }
        var topDelta = MidY(xy, 0, xy.Height / 2) - MidY(centered, 0, xy.Height / 2);
        var bottomDelta = MidY(xy, xy.Height / 2, xy.Height) - MidY(centered, xy.Height / 2, xy.Height);
        Check(Math.Abs(topDelta) <= 3 && Math.Abs(bottomDelta) <= 3,
            $"horizontal-only pixel drift upper={topDelta} lower={bottomDelta}");
        Check(_playbackState.IsPaused && Math.Abs(_playbackState.Position - 1.5) < .08, "XY drag keeps pause and time");
        // Compare two paused viewport captures. Separate vertical bands isolate
        // the old and new glyphs from the unchanged video without a golden image.
        await Drag(.31, .72, .68, vertical: 18);
        await Drag(.62, .25, .36, vertical: -18);
        await Task.Delay(150);
        var shifted = await native.CapturePictureAsync(session, true);
        Check(xy.Width == shifted.Width && xy.Height == shifted.Height, "same viewport for diagonal drag");
        void CheckPixels(double center, double row)
        {
            int left = xy.Width, right = 0, count = 0;
            for (var y = (int)((row - .065) * xy.Height); y < (row + .065) * xy.Height; y++)
                for (var x = 0; x < xy.Width; x++)
                {
                    int i = (y * xy.Width + x) * 4;
                    if (!PixelChanged(xy, shifted, i)) continue;
                    count++;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            var actual = (left + right) / (2d * xy.Width);
            Check(count > 100 && Math.Abs(actual - center) < .02,
                $"diagonal pixels Y={row:F2} X={actual:F3} expected={center:F2}");
        }
        CheckPixels(.31, .72);
        CheckPixels(.68, .88);
        CheckPixels(.62, .25);
        CheckPixels(.36, .09);
        await Drag(.68, .88, .31, vertical: -18);
        await Drag(.36, .09, .62, vertical: 18);
        Check(_playbackCoordinator.SubtitlePositions(session) is
            { PrimaryHorizontal: 31, SecondaryHorizontal: 62, PrimaryPosition: 78, SecondaryPosition: 24 },
            "both diagonal drags reversible");
        await Drag(.31, .72, -.06);
        var edge = (await native.ReadSubtitlePlacementAsync(session)).Primary?.CaptionBounds;
        Check(edge is { Left: >= 0 and < .02 }, "left clamp keeps the entire line visible");
        var clamped = await native.CapturePictureAsync(session, true);
        int firstPixel = clamped.Width;
        for (int row = clamped.Height / 2; row < clamped.Height; row++)
            for (int x = 0; x < firstPixel; x++)
            {
                int i = (row * clamped.Width + x) * 4;
                if (PixelChanged(clean, clamped, i)) firstPixel = x;
            }
        Check(firstPixel > 0 && firstPixel < clamped.Width * .02, $"leftmost visible caption pixel {firstPixel}");
        await Drag(.05, .72, .05 + .31 - edge!.Value.AnchorX);
        Check(native.CurrentDisplay.PrimaryHorizontal == 31, "drag back from clamped edge");
        await JumpAsync(2.45);
        await _player.SetPausedAsync(false);
        await UntilAsync(() => _playbackState.Position > 3.2, "cross first cue");
        await UntilAsync(() => native.TestPrimaryEvent?.Contains("Cue 2") == true, "live ASS layer follows playback");
        Check(native.TestSecondaryEvent?.Contains("简体中文") == true, "secondary stays while primary changes");
        await _player.SetPausedAsync(true);
        await JumpAsync(19.5);
        await UntilAsync(() => native.TestSecondaryEvent == "" && native.TestPrimaryEvent?.Contains("Cue 7") == true,
            "no stale text in secondary cue gap");
        await JumpAsync(1.5);
        await UntilAsync(() => native.TestSecondaryEvent?.Contains("简体中文") == true &&
            native.TestPrimaryEvent?.Contains("Cue 1") == true, "backward seek restores both overlays");
        Check((await native.ReadSubtitlePlacementAsync(session)).Primary?.SubtitleHorizontal == 31, "keep X across seek");
        App.WriteStartupDiagnostic("XY OK playback, gap, seek and edge clamp");
    }

    internal async Task CheckReopenedPlacementAsync(MainWindow host)
    {
        var native = (MpvVideoPlaybackService)_player;
        var session = native.SessionId;
        await UntilAsync(() => _swapChainReference != null && _playbackState.Position > .1, "reopened video playing");
        var state = await native.ReadSubtitlePlacementAsync(session);
        Check(state.Primary?.SubtitlePosition == 78 && state.Secondary?.SubtitlePosition == 24,
            $"reopen both positions {state.Primary?.SubtitlePosition}/{state.Secondary?.SubtitlePosition}");
        Check(state.Primary?.SubtitleHorizontal == 31 && state.Secondary?.SubtitleHorizontal == 62,
            "reopened both horizontal positions");
        Check(DispatchShortcut(new(8, Ctrl), false), "reset primary");
        await UntilAsync(() => _playbackCoordinator.SubtitlePositions(session).PrimaryPosition == null, "primary reset stored");
        state = await native.ReadSubtitlePlacementAsync(session);
        Check(state.Primary?.SubtitlePosition == host._options.Current.SubtitlePosition && state.Secondary?.SubtitlePosition == 24 &&
            state.Primary?.SubtitleHorizontal == 50 && state.Secondary.SubtitleHorizontal == 62,
            "primary reset follows global and preserves secondary");
        await EnterMiniModeAsync();
        await UntilAsync(() => _isMiniMode, "mini position");
        Check(DispatchShortcut(new(0xBC, Ctrl | Shift), false), "secondary left in mini");
        await UntilAsync(() => _playbackCoordinator.SubtitlePositions(session).SecondaryHorizontal == 61, "mini horizontal nudge");
        Check(DispatchShortcut(new(8, Ctrl | Shift), false), "secondary reset in mini");
        await UntilAsync(() => _playbackCoordinator.SubtitlePositions(session).SecondaryPosition == 0, "secondary reset stored");
        state = await native.ReadSubtitlePlacementAsync(session);
        Check(state.Secondary?.SubtitlePosition == 0 && state.Secondary.SubtitleHorizontal == 50 && state.Secondary.SubtitleDelay == .1, "secondary reset retains delay");
        AttachToHost();
        if (Environment.GetEnvironmentVariable("KOUKEI_SUBTITLE_POINTER") != "True") return;
        await _player.SetPausedAsync(true);
        await JumpAsync(1.5);
        await host.SetTestSizeAsync(760, 620);
        FocusPlayerSurface();
        App.WriteStartupDiagnostic("POINTER READY Ctrl+Up, Ctrl+Shift+Down, then Ctrl+comma, Ctrl+Shift+period");
        VideoPreferences Saved() => _playbackCoordinator.SubtitlePositions(session);
        await UntilAsync(() => Saved() is { PrimaryPosition: 99, SecondaryPosition: 1 }, "both nudge keys", 120000);
        state = await native.ReadSubtitlePlacementAsync(session);
        await native.SetSubtitlePositionAsync(session, state.Secondary!, 20);
        _playbackCoordinator.RememberSubtitlePosition(session, true, 20);
        await native.SetSubtitlePositionAsync(session, state.Primary!, 72);
        _playbackCoordinator.RememberSubtitlePosition(session, false, 72);
        App.WriteStartupDiagnostic("POINTER OK nudged both, press Ctrl+, and Ctrl+Shift+.");
        await UntilAsync(() => Saved() is { PrimaryHorizontal: 49, SecondaryHorizontal: 51 }, "horizontal keys", 90000);
        App.WriteStartupDiagnostic("POINTER OK both X keys, drag lower text left, then back to center");
        await UntilAsync(() => Saved().PrimaryHorizontal < 40, "drag left", 90000);
        await UntilAsync(() => Saved().PrimaryHorizontal == 50, "snap to center", 60000);
        App.WriteStartupDiagnostic("POINTER OK snapped, drag upper text right and down twice");
        await UntilAsync(() => Saved().SecondaryPosition >= 28, "drag secondary", 90000);
        var moved = Saved().SecondaryPosition;
        await UntilAsync(() => Saved().SecondaryPosition > moved + 3, "grab moved secondary", 60000);
        state = await native.ReadSubtitlePlacementAsync(session);
        BeginPlacement(native, state.Primary, state.Secondary);
        App.WriteStartupDiagnostic("POINTER OK direct, drag primary handle up");
        await UntilAsync(() => Saved().PrimaryPosition < 65 && Saved().PrimaryHorizontal > 55, "drag primary handle", 90000);
        App.WriteStartupDiagnostic("POINTER OK handle, reset both");
        await UntilAsync(() => Saved() is { PrimaryPosition: null, SecondaryPosition: 0, PrimaryHorizontal: 50, SecondaryHorizontal: 50 }, "reset both", 90000);
        Check(_playbackState.IsPaused && Math.Abs(_playbackState.Position - 1.5) < .08, "pointer input preserves playback");
    }
}
}

namespace Koukei.UI.Pages
{
public sealed partial class SettingsPage
{
    internal async Task CheckSubtitleSettingsAsync(MainWindow host)
    {
        await VisitAsync("TracksPage");
        SubtitleStyleSection.IsExpanded = true;
        await UntilAsync(() => SubtitleEditor.IsLoaded && SubtitleEditor.ActualWidth > 0, "subtitle editor loaded");
        var defaults = _store.Current.DisplayOptions();
        var edited = defaults with { Size = 62, Background = 60, Appearance = new("Arial", "#FFE080", "#000000", "#8DEAFF", true) };
        SubtitleEditor.Change(edited);
        await UntilAsync(() => _store.Current.DisplayOptions() == edited, "settings committed");
        foreach (var (w, h) in new[] { (1280,800), (760,620), (1280,620), (1920,1080), (480,520) })
        {
            await host.SetTestSizeAsync(w, h);
            SubtitleStyleSection.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await Task.Delay(320);
            Check(SubtitleEditor.TransformToVisual(this).TransformPoint(new Point(SubtitleEditor.ActualWidth, 0)).X <= ActualWidth,
                $"style controls fit {w} x {h}");
            if (w == 1280 && h == 800 || w == 480) await host.CaptureShellAsync("subtitle-settings-" + w);
        }
        var label = (TextBlock)SubtitleEditor.FindName("PositionLabel");
        try
        {
            label.FontSize *= 1.5;
            label.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .6, AnimationDesired = false });
            await Task.Delay(300);
            Check(!label.IsTextTrimmed && label.Text.Length > 0, "simulated 150 percent position label fits");
            await host.CaptureShellAsync("subtitle-150");
        }
        finally { label.ClearValue(TextBlock.FontSizeProperty); }
        if (ThemeHelper.RootTheme == ElementTheme.Default)
        {
            var dictionaries = Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries[1].ThemeDictionaries;
            var contrast = new ResourceDictionary();
            foreach (var entry in (ResourceDictionary)dictionaries["HighContrast"]) contrast[entry.Key] = entry.Value;
            var windowResources = ((FrameworkElement)host.Content).Resources.MergedDictionaries;
            windowResources.Add(contrast);
            try
            {
                ThemeHelper.RootTheme = ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
                await Task.Delay(300);
                var foreground = ((SolidColorBrush)contrast["KoukeiTextPrimaryBrush"]).Color;
                Check(label.Foreground is SolidColorBrush brush && brush.Color == foreground,
                    "position label uses the high contrast window text color");
                await host.CaptureShellAsync("subtitle-contrast");
            }
            finally
            {
                windowResources.Remove(contrast);
                ThemeHelper.RootTheme = ElementTheme.Default;
            }
        }
        var color = (Button)SubtitleEditor.FindName("TextColorButton");
        color.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .35, AnimationDesired = false });
        await Task.Delay(200);
        ((IInvokeProvider)new ButtonAutomationPeer(color).GetPattern(PatternInterface.Invoke)).Invoke();
        ColorPicker? picker = null;
        await UntilAsync(() => (picker = VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot)
            .Select(p => FindChild<ColorPicker>(p.Child)).FirstOrDefault(c => c != null))?.ActualWidth > 0,
            "native color picker visible");
        picker!.Color = Microsoft.UI.Colors.Lime;
        await Task.Delay(300);
        var panel = (StackPanel)picker.Parent;
        await host.CaptureShellAsync("subtitle-color", panel);
        var commit = panel.Children.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "SubtitleColorApply");
        ((IInvokeProvider)new ButtonAutomationPeer(commit).GetPattern(PatternInterface.Invoke)).Invoke();
        await UntilAsync(() => _store.Current.SubtitleAppearance.Color == "#00FF00", "custom color committed");
        var fonts = (AutoSuggestBox)SubtitleEditor.FindName("Fonts");
        Check(fonts.Text == "Arial" && !((InfoBar)SubtitleEditor.FindName("FontWarning")).IsOpen, "installed font loaded");
        SubtitleEditor.Change(edited with { Appearance = new("Missing Koukei Font") });
        await UntilAsync(() => ((InfoBar)SubtitleEditor.FindName("FontWarning")).IsOpen, "missing font fallback");
        ResetSubtitles_Click(SubtitleEditor, null!);
        await UntilAsync(() => _store.Current.DisplayOptions() == defaults, "style restored");
    }
}
}
