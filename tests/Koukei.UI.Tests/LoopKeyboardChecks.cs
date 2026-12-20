using System;
using System.IO;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

// Opt-in, attended check. Observe the three loop keys routed to this isolated
// XAML tree. No desktop hooks, injected input or calls to the shortcut commands.
public sealed partial class MainWindow
{
    internal async Task VerifyLoopKeysAsync()
    {
        await UntilAsync(() => Root.ActualWidth > 0, "window ready");
        await SetTestSizeAsync(1080, 720);
        var palette = ThemeHelper.Palette(ElementTheme.Dark);
        var prompt = new TextBlock
        {
            FontSize = 20, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)palette["KoukeiTextPrimaryBrush"]
        };
        var panel = new Border
        {
            Child = prompt, Background = (Brush)palette["KoukeiSurfaceRaisedBrush"],
            CornerRadius = new CornerRadius(12), Padding = new Thickness(24, 16, 24, 16),
            Margin = new Thickness(16, 90, 16, 0), IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetRowSpan(panel, Math.Max(1, Root.RowDefinitions.Count));
        Root.Children.Add(panel);
        try
        {
            var file = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "seek-resume.mkv");
            await PlayLocalAsync(new[] { file });
            await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, Duration: > 20 },
                "video ready", 10000);
            await _videoView!.VerifyLoopKeysAsync(Root, prompt);
        }
        finally
        {
            Root.Children.Remove(panel);
            if (_videoView != null) await VideoPlayerView.CloseCurrentAsync();
        }
    }
}

public sealed partial class VideoPlayerView
{
    internal async Task VerifyLoopKeysAsync(Grid root, TextBlock prompt)
    {
        var session = _player.SessionId;
        void Show(string message)
        {
            prompt.Text = (_isMiniMode ? "视频小窗" : "主播放器") + "   ·   " + message;
            App.WriteStartupDiagnostic("PROMPT " + prompt.Text);
        }
        int expected = 0;
        var startKey = 0xDB;
        var endKey = 0xDD;
        var cancelKey = (int)'L';
        bool received = false;
        int cancelCount = 0;
        void Observe(object sender, KeyRoutedEventArgs e)
        {
            int key = (int)e.Key;
            if ((key != startKey && key != endKey && key != cancelKey) || e.KeyStatus.WasKeyDown ||
                ShortcutKeyboard.Read(key).Modifiers != ShortcutModifiers.Ctrl || !NativeWindowEffects.IsForegroundWindow(_hwnd)) return;
            var focus = FocusManager.GetFocusedElement(root.XamlRoot) as FrameworkElement;
            App.WriteStartupDiagnostic($"LOOP KEY mini={_isMiniMode} Ctrl+{key:X2} scan={e.KeyStatus.ScanCode} focus={focus?.GetType().Name}/{focus?.Name} source={e.OriginalSource?.GetType().Name} handled={e.Handled} t={_playbackState.Position:F3}");
            if (key == cancelKey) cancelCount++;
            if (key == expected) received = true;
        }
        async Task PressAsync(int key, string message, Func<bool> applied)
        {
            received = false;
            expected = key;
            Show(message);
            await UntilAsync(() => received, $"waiting for Ctrl+{key:X2}", 90000);
            expected = 0;
            await UntilAsync(applied, $"Ctrl+{key:X2} reached window but did not apply", 2500);
            Check(session == _player.SessionId, $"LOOP APPLIED mini={_isMiniMode} Ctrl+{key:X2} A={_loopA:F3} B={_loopB:F3}");
        }

        KeyEventHandler observer = Observe;
        root.AddHandler(KeyDownEvent, observer, true);
        try
        {
            await _player.SetPausedAsync(true);
            await _player.SeekAbsoluteAsync(3);
            await UntilAsync(() => _playbackState.IsPaused && Math.Abs(_playbackState.Position - 3) < .05, "paused fixture ready");
            Show("请在任务栏选中 Koukei，然后按窗口提示操作");
            if (!NativeWindowEffects.IsForegroundWindow(_hwnd))
            {
                NativeWindowEffects.FlashTaskbar(_hwnd);
                await UntilAsync(() => NativeWindowEffects.IsForegroundWindow(_hwnd), "waiting for foreground", 150000);
                NativeWindowEffects.StopTaskbarFlash(_hwnd);
            }
            SetPlayerChromeVisible(true);
            Check(PlaybackSeekBar.Focus(FocusState.Keyboard), "main timeline accepts focus");

            var wraps = 0;
            foreach (var (mini, custom) in new[] { (false, false), (false, true), (true, false), (true, true) })
            {
                if (custom)
                {
                    _shortcuts.Assign(ShortcutAction.LoopStart, new('J', ShortcutModifiers.Ctrl));
                    _shortcuts.Assign(ShortcutAction.LoopEnd, new('K', ShortcutModifiers.Ctrl));
                    _shortcuts.Assign(ShortcutAction.LoopCancel, new('Y', ShortcutModifiers.Ctrl));
                }
                else _shortcuts.Reset();
                var startGesture = _shortcuts[ShortcutAction.LoopStart]!.Value;
                var endGesture = _shortcuts[ShortcutAction.LoopEnd]!.Value;
                var cancelGesture = _shortcuts[ShortcutAction.LoopCancel]!.Value;
                (startKey, endKey, cancelKey) = (startGesture.Key, endGesture.Key, cancelGesture.Key);
                if (mini && !_isMiniMode)
                {
                    await _player.SetPausedAsync(true);
                    await EnterMiniModeAsync();
                    await UntilAsync(() => _isMiniMode && MiniSeekBar.ActualWidth > 0, "mini mode ready");
                    Show("请单击右下角小窗的画面中央");
                    await UntilAsync(() => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject target &&
                        IsWithin(target, this), "waiting for mini player focus", 90000);
                    await Task.Delay(200);
                    var focused = FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement;
                    App.WriteStartupDiagnostic($"MINI FOCUS {focused?.GetType().Name}/{focused?.Name}");
                }
                await _player.SetPausedAsync(true);
                await _player.SeekAbsoluteAsync(3);
                await UntilAsync(() => _playbackState.IsPaused && Math.Abs(_playbackState.Position - 3) < .05, "reset before key sequence");
                var bar = mini ? MiniSeekBar : PlaybackSeekBar;
                var bracket = FindChild<Border>(bar, "LoopBracket")!;
                var stage = mini ? "小窗" : "主窗口";
                var initial = _playbackState.Position;
                var cancellations = cancelCount;
                await PressAsync(startKey, $"按 {startGesture}   设置 A 点", () => _loopA.HasValue && _loopB == null);
                Check(Math.Abs(_loopA!.Value - initial) < .06 && bracket.Visibility == Visibility.Visible &&
                    bracket.BorderThickness.Right == 0, stage + " A at paused position");
                var a = _loopA.Value;
                Show("正在向前播放，请稍等…");
                await _player.SetPausedAsync(false);
                await UntilAsync(() => _playbackState.Position >= a + .8, "moving to B");
                await _player.SetPausedAsync(true);
                await UntilAsync(() => _playbackState.IsPaused, "paused at B");
                var end = _playbackState.Position;
                await PressAsync(endKey, $"按 {endGesture}   设置 B 点", () => _loopB > a);
                var b = _loopB!.Value;
                await UntilAsync(() => Math.Abs(_playbackState.Position - a) < .06, "B returns to A");
                Check(_playbackState.IsPaused && Math.Abs(b - end) < .1 && bracket.BorderThickness.Right > 0,
                    stage + " B at paused position and returned to A");
                Show("正在验证回跳，请稍等…");
                await Task.Delay(60);
                await Host.CaptureShellAsync((mini ? "keys-mini" : "keys-main") + (custom ? "-custom" : ""), mini ? MiniBottomChrome : ControlBar);
                await _player.SetPausedAsync(false);
                // The operator can cancel at any time. Report early cancellation
                // separately and still exercise the other presentation mode.
                await UntilAsync(() => cancelCount != cancellations || _playbackState.Position > b - .2, "approach B");
                await UntilAsync(() => cancelCount != cancellations || _playbackState.Position < a + .2, "native loop wrap");
                if (cancelCount == cancellations)
                {
                    Check(!_playbackState.IsPaused, $"LOOP WRAP mini={mini} A={a:F3} B={b:F3} t={_playbackState.Position:F3}");
                    wraps++;
                    await PressAsync(cancelKey, $"按 {cancelGesture}   取消循环", () => _loopA == null && _loopB == null);
                }
                else
                {
                    App.WriteStartupDiagnostic($"EARLY CANCEL mini={mini} before first observed wrap");
                    await UntilAsync(() => _loopA == null && _loopB == null, "early cancellation must clear the range");
                }
                Show("正在验证播放越过 B 点，请稍等…");
                await UntilAsync(() => _playbackState.Position > b + .25, "play past B");
                Check(bracket.Visibility == Visibility.Collapsed && !_playbackState.IsPaused && _player.SessionId == session,
                    $"LOOP CLEAR mini={mini} t={_playbackState.Position:F3}");
            }
            Check(wraps == 4, $"Observed {wraps}/4 native wraps before cancellation");
            Show("四组测试通过，窗口即将自动关闭");
            await Task.Delay(900);
        }
        finally
        {
            root.RemoveHandler(KeyDownEvent, observer);
        }
    }
}
