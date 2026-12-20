using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;
using static Koukei.UI.Services.ShortcutAction;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI.Pages
{
public sealed partial class AudioPlayerPage
{
    internal bool SwitchOverlap => LyricsBody.Visibility == Visibility.Visible &&
        (QueueList.Visibility == Visibility.Visible || QueueEmpty.Visibility == Visibility.Visible) ||
        LyricDetails.Visibility == Visibility.Visible && QueueModeText.Visibility == Visibility.Visible ||
        LyricSearchBar.Visibility == Visibility.Visible && LyricsTools.Visibility == Visibility.Visible;

    internal bool SwitchPanelReady(bool queue) => !SwitchOverlap && (queue
        ? SideTabs.SelectedItem == QueueTab && QueueList.Visibility == Visibility.Visible
        : TestLyricsVisible && LyricsBody.Visibility == Visibility.Visible && LyricsList.Visibility == Visibility.Visible);
}
}

namespace Koukei.UI
{
public sealed partial class MainWindow
{
    private bool MusicViewsOverlap(Pages.AudioPlayerPage page) =>
        Dashboard.Visibility == Visibility.Visible && AudioFrame.Visibility == Visibility.Visible || page.SwitchOverlap;

    // Attended check: observe the production route. Never send keys or navigate
    // on behalf of the operator once the initial Home view is ready.
    internal async Task VerifyMusicSwitchKeysAsync(string[] files)
    {
        await UntilAsync(() => Root.ActualWidth > 0, "test window");
        await SetTestSizeAsync(1120, 760);
        var hwnd = WindowNative.GetWindowHandle(this);
        await PlayLocalAsync(files.Take(3));
        await UntilAsync(() => _view == ShellView.Audio && _audio.CanSeek &&
            AudioFrame.Content is Pages.AudioPlayerPage { SavedLyricOffset: 0 }, "music and lyrics ready", 10000);
        var page = (Pages.AudioPlayerPage)AudioFrame.Content;
        var session = _audio.State.SessionId;
        await _player.SetPausedAsync(true);
        await _player.SeekAbsoluteAsync(9);
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Paused && Math.Abs(_audio.State.Position - 9) < .1,
            "paused on the second lyric");
        ReturnFromAudioPlayer();

        var palette = ThemeHelper.Palette(ElementTheme.Dark);
        var prompt = new TextBlock
        {
            FontSize = 19, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)palette["KoukeiTextPrimaryBrush"], Text = "请在任务栏选中 Koukei，再按提示操作"
        };
        var panel = new Border
        {
            Child = prompt, IsHitTestVisible = false, CornerRadius = new CornerRadius(10),
            Background = (Brush)palette["KoukeiSurfaceRaisedBrush"], Padding = new Thickness(14, 6, 14, 6),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 58, 0, 0), MaxWidth = 600
        };
        Grid.SetRowSpan(panel, Math.Max(1, Root.RowDefinitions.Count));
        Root.Children.Add(panel);

        var burst = Environment.GetEnvironmentVariable("KOUKEI_MUSIC_SWITCH_BURST") == "True";
        var duration = MotionHelper.GetDuration(MotionPreset.Page);
        var settle = duration + TimeSpan.FromMilliseconds(160);
        int frames = 0, overlaps = 0, total = 0, fast = 0, interrupted = 0;
        string? error = null;
        long previous = 0;
        void Frame(object? sender, object args)
        {
            frames++;
            if (MusicViewsOverlap(page)) overlaps++;
        }

        async Task SequenceAsync(string name, ShortcutModifiers modifier, string keys)
        {
            int index = 0;
            previous = 0;
            var label = modifier == ShortcutModifiers.Ctrl ? "Ctrl" : "Alt";
            var help = name + "    按住 " + label + " 快按   " + string.Join("   ", keys.ToCharArray());
            void Observe(object sender, KeyRoutedEventArgs args)
            {
                if (index >= keys.Length || args.KeyStatus.WasKeyDown || !NativeWindowEffects.IsForegroundWindow(hwnd)) return;
                var key = ShortcutKeyboard.Read((int)args.Key);
                if (key.Modifiers != modifier || key.Key is not ('Q' or 'A' or 'L' or 0x25)) return;
                var symbol = key.Key == 0x25 ? '←' : (char)key.Key;
                if (!keys.Contains(symbol)) return;
                var now = Stopwatch.GetTimestamp();
                var gap = previous == 0 ? TimeSpan.MaxValue : Stopwatch.GetElapsedTime(previous, now);
                var pageChange = symbol == '←' || index > 0 && keys[index - 1] == '←';
                previous = now;
                var home = symbol == '←';
                var visible = home ? _view == ShellView.Home && Dashboard.Visibility == Visibility.Visible :
                    _view == ShellView.Audio && AudioFrame.Visibility == Visibility.Visible && page.SwitchPanelReady(symbol == 'Q');
                var focus = FocusManager.GetFocusedElement(Root.XamlRoot) as FrameworkElement;
                var ms = gap == TimeSpan.MaxValue ? -1 : gap.TotalMilliseconds;
                App.WriteStartupDiagnostic($"SWITCH {name} {key} scan={args.KeyStatus.ScanCode} handled={args.Handled} " +
                    $"source={(args.OriginalSource as FrameworkElement)?.Name} focus={focus?.GetType().Name}/{focus?.Name} " +
                    $"gapMs={ms:F1} pageChange={pageChange} view={_view} correct={visible} overlap={MusicViewsOverlap(page)}");
                if (!args.Handled || !visible || MusicViewsOverlap(page))
                {
                    error = $"{key} handled={args.Handled} visible={visible} view={_view}";
                    return;
                }
                if (symbol != keys[index]) return;
                if (gap < duration)
                {
                    fast++;
                    if (pageChange) interrupted++;
                }
                total++;
                index++;
                prompt.Text = index == keys.Length ? "请松开按键，正在检查画面…" : help + $"    {index}/{keys.Length}";
            }

            KeyEventHandler observer = Observe;
            Root.AddHandler(UIElement.PreviewKeyDownEvent, observer, true);
            try
            {
                prompt.Text = help;
                App.WriteStartupDiagnostic("PROMPT " + help);
                await UntilAsync(() => error != null || index == keys.Length, "waiting for " + help, total == 0 ? 360000 : 100000);
                if (error != null) throw new InvalidOperationException(error);
            }
            finally { Root.RemoveHandler(UIElement.PreviewKeyDownEvent, observer); }

            await Task.Delay(settle);
            var home = keys[^1] == '←';
            var queue = keys[^1] == 'Q';
            Check(!MusicViewsOverlap(page) && _audio.State.SessionId == session &&
                _audio.State.Status == AudioPlaybackStatus.Paused && Math.Abs(_audio.State.Position - 9) < .1 &&
                (home ? _view == ShellView.Home && Dashboard.IsHitTestVisible && AudioFrame.Visibility == Visibility.Collapsed :
                _view == ShellView.Audio && AudioFrame.IsHitTestVisible && Dashboard.Visibility == Visibility.Collapsed &&
                page.SwitchPanelReady(queue)), "SWITCH settled " + name);
            if (queue) await page.CheckQueueFocusAsync();
            panel.Visibility = Visibility.Collapsed;
            await CaptureShellAsync(home ? "switch-home" : queue ? "switch-queue" : "switch-lyrics");
            panel.Visibility = Visibility.Visible;
        }

        try
        {
            if (!NativeWindowEffects.IsForegroundWindow(hwnd))
            {
                App.WriteStartupDiagnostic("SWITCH READY waiting for foreground");
                NativeWindowEffects.FlashTaskbar(hwnd);
                await UntilAsync(() => NativeWindowEffects.IsForegroundWindow(hwnd), "test activation", 360000);
                NativeWindowEffects.StopTaskbarFlash(hwnd);
            }
            await Task.Delay(settle);
            CompositionTarget.Rendering += Frame;
            if (burst)
            {
                _musicKeys.Assign(ShowLyrics, new('A', ShortcutModifiers.Alt));
                _musicKeys.Assign(ShowQueue, new('Q', ShortcutModifiers.Alt));
                await SequenceAsync("双手交替", ShortcutModifiers.Alt, "A←A←Q←Q←");
                _musicKeys.Reset();
            }
            else
            {
                await SequenceAsync("1/3", ShortcutModifiers.Ctrl, "LQLQ");
                _musicKeys.Assign(ShowLyrics, new('L', ShortcutModifiers.Alt));
                _musicKeys.Assign(ShowQueue, new('Q', ShortcutModifiers.Alt));
                await SequenceAsync("2/3", ShortcutModifiers.Alt, "←LQ←QL←");
                _musicKeys.Reset();
                await SequenceAsync("3/3", ShortcutModifiers.Ctrl, "QLQL");
            }
            Check(total == (burst ? 8 : 15) && frames > 0 && overlaps == 0,
                $"SWITCH SUMMARY keys={total} frames={frames} overlaps={overlaps} fast={fast} rapidPageChanges={interrupted}");
            prompt.Text = burst && interrupted == 0 ? "按键通过，本轮未打断动画" : "本轮测试通过，窗口即将自动关闭";
            await Task.Delay(1000);
        }
        catch (Exception ex)
        {
            App.WriteStartupDiagnostic("SWITCH STOP " + ex.Message);
            prompt.Text = "检测到异常，已记录，窗口即将关闭";
            await CaptureShellAsync("switch-failure");
            await Task.Delay(1600);
            throw;
        }
        finally
        {
            CompositionTarget.Rendering -= Frame;
            NativeWindowEffects.StopTaskbarFlash(hwnd);
            Root.Children.Remove(panel);
        }
    }
}
}
