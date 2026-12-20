using System;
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
using static Koukei.UI.WinUIRegression;
using static Koukei.UI.Services.ShortcutAction;

namespace Koukei.UI.Pages
{
public sealed partial class AudioPlayerPage
{
    internal int? SavedLyricOffset => !_model.IsLoading && !_model.IsSaving && _model.Lyrics.IsSynchronized
        ? _model.Preferences.OffsetMilliseconds : null;
}
}

namespace Koukei.UI
{
public sealed partial class MainWindow
{
    // Attended only. The production PreviewKeyDown handler runs first. Observe only
    // the requested key in this foreground window, then verify the playback result.
    internal async Task VerifyPhysicalMusicKeysAsync(string[] files)
    {
        await UntilAsync(() => Root.ActualWidth > 0, "window ready");
        await SetTestSizeAsync(1080, 760);
        var hwnd = WindowNative.GetWindowHandle(this);
        var palette = ThemeHelper.Palette(ElementTheme.Dark);
        var title = new TextBlock
        {
            FontSize = 15, TextAlignment = TextAlignment.Center,
            Foreground = (Brush)palette["KoukeiAccentBrush"]
        };
        var prompt = new TextBlock
        {
            FontSize = 24, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)palette["KoukeiTextPrimaryBrush"]
        };
        var panel = new Border
        {
            Child = new StackPanel { Spacing = 6, Children = { title, prompt } },
            Background = (Brush)palette["KoukeiSurfaceRaisedBrush"], CornerRadius = new CornerRadius(12),
            Padding = new Thickness(24, 14, 24, 14), Margin = new Thickness(16, 82, 16, 0),
            IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, MinWidth = 490
        };
        Grid.SetRowSpan(panel, Math.Max(1, Root.RowDefinitions.Count));
        Root.Children.Add(panel);
        var stage = "";
        var resume = Environment.GetEnvironmentVariable("KOUKEI_MUSIC_KEYS_FROM");
        var skipped = resume switch { "CustomLyrics" => 24, "Home" => 31, "HomeCustom" => 43, _ => 0 };
        var presses = 0;
        App.WriteStartupDiagnostic($"MUSIC START from={resume} skipped={skipped}");
        ShortcutGesture? expected = null;
        bool handled = false;
        string FocusInfo() => FocusManager.GetFocusedElement(Root.XamlRoot) is FrameworkElement focus
            ? $"{focus.GetType().Name}/{focus.Name}" : "none";

        string Context(ShortcutGesture key, DependencyObject? source = null)
        {
            var focused = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
            var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Select(p => p.Child?.GetType().Name);
            return $"view={_view} state={_audio.State.Status} synced={_audio.State.SessionId == _player.Snapshot.SessionId} " +
                $"focus={FocusInfo()} inRoot={IsWithin(focused, Root)} routed={IsWithin(source, Root)} accepts={HasMusicShortcutFocus(key, source)} popups={string.Join(',', popups)}";
        }

        void Observe(object sender, KeyRoutedEventArgs e)
        {
            if (expected is not { } key || e.KeyStatus.WasKeyDown || (int)e.Key != key.Key ||
                !NativeWindowEffects.IsForegroundWindow(hwnd) || ShortcutKeyboard.Read((int)e.Key) != key) return;
            handled = e.Handled;
            App.WriteStartupDiagnostic($"MUSIC KEY {stage} {key} scan={e.KeyStatus.ScanCode} handled={handled} source={e.OriginalSource?.GetType().Name}/{(e.OriginalSource as FrameworkElement)?.Name} {Context(key, e.OriginalSource as DependencyObject)}");
            expected = null;
        }

        async Task PressAsync(ShortcutAction action, Func<bool> applied, bool obsolete = false)
        {
            var key = obsolete ? new ShortcutGesture(0x20) : _musicKeys[action]!.Value;
            var label = obsolete ? "验证旧键已失效" : _resources.GetString("Shortcut" + action);
            title.Text = $"{stage}    ·    {skipped + presses + 1} / 56";
            var prefix = key.Key is >= '0' and <= '9' ? "主键盘数字行" : "按";
            prompt.Text = $"{prefix}  {key}     {label}";
            if (!NativeWindowEffects.IsForegroundWindow(hwnd)) NativeWindowEffects.FlashTaskbar(hwnd);
            App.WriteStartupDiagnostic($"PROMPT {title.Text} {prompt.Text} {Context(key)}");
            expected = key;
            await UntilAsync(() => expected is null, $"waiting for {stage} {key}", 150000);
            prompt.Text = "正在检查，请稍等…";
            if (obsolete) await Task.Delay(400);
            await UntilAsync(applied, $"{stage} {key} did not apply ({action}, old={obsolete})", 4500);
            var state = _audio.State;
            Check(handled != obsolete, $"MUSIC RESULT {skipped + ++presses} {stage} {key} action={action} old={obsolete} " +
                $"view={_view} state={state.Status} t={state.Position:F2} volume={state.Volume:F0} mute={state.IsMuted} " +
                $"shuffle={_audio.Shuffle} repeat={_audio.Repeat} track={Array.IndexOf(files, _player.Snapshot.CurrentItem?.FilePath)} " +
                $"lyrics={(AudioFrame.Content as Pages.AudioPlayerPage)?.SavedLyricOffset}");
        }

        async Task PauseAsync()
        {
            await _player.SetPausedAsync(true);
            await UntilAsync(() => _audio.CanSeek && _audio.State.Status == AudioPlaybackStatus.Paused, "paused for next key");
        }

        bool Track(int n) => _audio.CanSeek && _player.Snapshot.CurrentItem?.FilePath == files[n] &&
            _audio.State.SessionId == _player.Snapshot.SessionId;

        KeyEventHandler observer = Observe;
        Root.AddHandler(UIElement.PreviewKeyDownEvent, observer, true);
        try
        {
            title.Text = "Koukei  ·  音乐快捷键实测";
            prompt.Text = "请选中任务栏的 Koukei，等待按键提示";
            await PlayLocalAsync(files.Take(3));
            await UntilAsync(() => Track(0) && AudioFrame.Content is Pages.AudioPlayerPage { IsLoaded: true }, "first song ready", 10000);
            await PauseAsync();
            var page = (Pages.AudioPlayerPage)AudioFrame.Content;
            if (!NativeWindowEffects.IsForegroundWindow(hwnd))
            {
                App.WriteStartupDiagnostic("MUSIC READY waiting for foreground");
                NativeWindowEffects.FlashTaskbar(hwnd);
                await UntilAsync(() => NativeWindowEffects.IsForegroundWindow(hwnd), "waiting for foreground", 210000);
                NativeWindowEffects.StopTaskbarFlash(hwnd);
            }

            foreach (var (home, custom) in new[] { (false, false), (false, true), (true, false), (true, true) })
            {
                if (!home && skipped >= 31 || !custom && skipped >= (home ? 43 : 15)) continue;
                stage = (home ? "首页" : "音乐页") + (custom ? " · 自定义" : " · 默认");
                title.Text = stage;
                prompt.Text = "正在准备，请稍等…";
                _musicKeys.Reset();
                if (custom)
                {
                    foreach (var (action, key) in new (ShortcutAction, int)[]
                    {
                        (PlayPause, 'P'), (Mute, 'M'), (VolumeDown, 0x28), (VolumeUp, 0x26),
                        (Forward, 'K'), (Rewind, 'J'), (NextTrack, 'N'), (PreviousTrack, 'B'),
                        (Shuffle, 'S'), (RepeatMode, 'R'), (ShowQueue, 'U'), (ShowLyrics, 'Y'),
                        (LyricsEarlier, '1'), (LyricsLater, '2'), (LyricsReset, '3')
                    }) _musicKeys.Assign(action, new(key, ShortcutModifiers.Ctrl));
                }
                if (home) ReturnFromAudioPlayer();
                var origin = home ? ShellView.Home : ShellView.Audio;
                await _player.SeekAbsoluteAsync(3);
                await UntilAsync(() => _view == origin && Track(0) && Math.Abs(_audio.Position - 3) < .1, "round ready");
                await Task.Delay(250);
                if (home || resume != "CustomLyrics")
                {
                    if (custom) await PressAsync(PlayPause, () => _audio.State.Status == AudioPlaybackStatus.Paused && _view == origin, obsolete: true);
                    await PressAsync(PlayPause, () => _audio.State.Status == AudioPlaybackStatus.Playing && _audio.Position > 3.15);
                    await PauseAsync();
                    var start = _audio.State.Position;
                    await PressAsync(Forward, () => Math.Abs(_audio.State.Position - start - _options.MusicSeekSeconds) < .2);
                    await PressAsync(Rewind, () => Math.Abs(_audio.State.Position - start) < .2);
                    var volume = _audio.State.Volume;
                    await PressAsync(VolumeDown, () => Math.Abs(_audio.State.Volume - volume + 5) < .1);
                    await PressAsync(VolumeUp, () => Math.Abs(_audio.State.Volume - volume) < .1);
                    var muted = _audio.State.IsMuted;
                    await PressAsync(Mute, () => _audio.State.IsMuted != muted);
                    var shuffle = _audio.Shuffle;
                    await PressAsync(Shuffle, () => _audio.Shuffle != shuffle);
                    _audio.ToggleShuffle();
                    var repeat = _audio.Repeat;
                    await PressAsync(RepeatMode, () => _audio.Repeat != repeat);
                    _player.RepeatMode = repeat;
                }

                if (!home)
                {
                    await UntilAsync(() => page.SavedLyricOffset.HasValue, "synchronized lyrics loaded");
                    var offset = page.SavedLyricOffset!.Value;
                    var delta = offset > 0 ? 100 : -100;
                    await PressAsync(delta > 0 ? LyricsLater : LyricsEarlier, () => page.SavedLyricOffset == offset + delta);
                    await PressAsync(LyricsReset, () => page.SavedLyricOffset == 0);
                    await PressAsync(delta > 0 ? LyricsEarlier : LyricsLater, () => page.SavedLyricOffset == -delta);
                }
                await PressAsync(NextTrack, () => Track(1) && _view == origin);
                await PauseAsync();
                await PressAsync(PreviousTrack, () => Track(0) && _view == origin);
                await PauseAsync();
                await PressAsync(ShowQueue, () => _view == ShellView.Audio && !page.TestLyricsVisible);
                await page.CheckQueueFocusAsync();
                if (home) ReturnFromAudioPlayer();
                await PressAsync(ShowLyrics, () => _view == ShellView.Audio && page.TestLyricsVisible);
                Check(Track(0) && _audio.State.Status == AudioPlaybackStatus.Paused, $"MUSIC ROUND {stage} complete");
            }
            Check(presses == 56 - skipped, $"physical music key checks passed={presses} skipped={skipped}");
            title.Text = "音乐快捷键";
            prompt.Text = "本轮测试通过，窗口即将自动关闭";
            await Task.Delay(1000);
        }
        catch (Exception ex)
        {
            App.WriteStartupDiagnostic($"MUSIC STOP {stage} {Context(expected ?? default)} {ex.Message}");
            title.Text = "测试中断，已记录诊断信息";
            prompt.Text = $"第 {skipped + presses + 1} 步未通过，窗口即将关闭";
            await CaptureShellAsync("music-key-failure");
            await Task.Delay(2200);
            throw;
        }
        finally
        {
            Root.RemoveHandler(UIElement.PreviewKeyDownEvent, observer);
            NativeWindowEffects.StopTaskbarFlash(hwnd);
            Root.Children.Remove(panel);
        }
    }
}
}
