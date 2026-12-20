using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Services;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using static Koukei.UI.WinUIRegression;
using static Koukei.UI.Services.ShortcutModifiers;
using static Koukei.UI.Services.ShortcutAction;

namespace Koukei.UI
{
public sealed partial class MainWindow
{
    internal async Task VerifyMiniFocusAsync(VideoPlayerView view)
    {
        ShowSettings();
        await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings over mini");
        await ((Pages.SettingsPage)SettingsFrame.Content).FocusShortcutSearchAsync();
        Check(!view.HasShortcutFocusForTest(), "search focus isolates the mini player");
        ReturnFromSettings();
        Check(!view.HasShortcutFocusForTest(), "home retains keyboard ownership");
    }

    private async Task VerifyMusicKeysAsync(string[] files)
    {
        Check(!DispatchMusicShortcut(new(0x20)), "music keys require a current audio session");
        var outer = new ScrollViewer();
        var lyricKey = new ShortcutGesture('1', Ctrl);
        Check(CanRouteMusicKey(lyricKey, outer, Root) && !CanRouteMusicKey(lyricKey, outer, null) &&
            !CanRouteMusicKey(lyricKey, outer, new Grid()) && !CanRouteMusicKey(lyricKey, new TextBox(), Root),
            "window scroller focus needs an in-tree routed source and preserves input fields");
        Check(!CanRouteMusicKey(new(0x20), outer, SettingsButton) && !CanRouteMusicKey(new(0x20), SettingsButton, Root) &&
            !CanRouteMusicKey(new(0x28), outer, Queue) && !CanRouteMusicKey(new(0x28), Queue, Root),
            "activation fallback preserves native button and queue keys");
        await PlayLocalAsync(files.Take(3));
        await UntilAsync(() => _view == ShellView.Audio && AudioFrame.Content is Pages.AudioPlayerPage { IsLoaded: true } &&
            _audio.CanSeek && _audio.State.Status == AudioPlaybackStatus.Playing, "music shortcut session", 10000);
        var page = (Pages.AudioPlayerPage)AudioFrame.Content;
        await Task.Delay(230);
        var focus = FocusManager.GetFocusedElement(Root.XamlRoot) as FrameworkElement;
        Check(!DispatchMusicShortcut(new(0x20), true) && DispatchMusicShortcut(new(0x20)),
            $"Space pauses on music entry, focus {focus?.GetType().Name}/{focus?.Name}");
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Paused, "music key paused");
        // Exercise the complete dispatch and preference write with a real WinUI
        // root scroller on hosts that expose one above the window content.
        for (var ancestor = VisualTreeHelper.GetParent(Root); ancestor != null; ancestor = VisualTreeHelper.GetParent(ancestor))
        {
            if (ancestor is not ScrollViewer scroller) continue;
            await UntilAsync(() => page.SavedLyricOffset == 0, "lyrics ready after activation");
            Check(scroller.Focus(FocusState.Programmatic) &&
                ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), scroller), "WinUI outer scroller takes focus");
            _musicKeys.Assign(LyricsEarlier, lyricKey);
            Check(!DispatchMusicShortcut(lyricKey) && DispatchMusicShortcut(lyricKey, source: Root),
                "only the key routed to the app is accepted after activation");
            await UntilAsync(() => page.SavedLyricOffset == -100, "outer scroller lyric edit applied");
            Check(DispatchMusicShortcut(new(0x08, Ctrl), source: Root), "outer scroller lyric reset");
            await UntilAsync(() => page.SavedLyricOffset == 0, "outer scroller lyric reset applied");
            _musicKeys.Reset();
            FocusPlaybackSurface(page);
            break;
        }
        Check(DispatchMusicShortcut(new(0x27)), "music forward handled");
        await UntilAsync(() => _audio.State.Position >= _options.MusicSeekSeconds, "music seek uses configured step");
        Check(DispatchMusicShortcut(new(0x25), true), "music rewind repeats");
        await UntilAsync(() => _audio.State.Position < 3, "music rewind");
        var volume = _audio.State.Volume;
        var direction = volume > 50 ? -1 : 1;
        Check(DispatchMusicShortcut(new(direction < 0 ? 0x28 : 0x26), true), "music volume repeats");
        await UntilAsync(() => Math.Abs(_audio.State.Volume - volume - direction * 5) < .1, "music volume step");
        Check(DispatchMusicShortcut(new(direction < 0 ? 0x26 : 0x28)), "music volume restore");
        await UntilAsync(() => Math.Abs(_audio.State.Volume - volume) < .1, "volume restored");
        var muted = _audio.State.IsMuted;
        Check(DispatchMusicShortcut(new('M')), "music mute");
        await UntilAsync(() => _audio.State.IsMuted != muted, "music mute applied");
        Check(DispatchMusicShortcut(new('M')), "music unmute");
        await UntilAsync(() => _audio.State.IsMuted == muted, "music mute restored");
        var shuffle = _audio.Shuffle;
        var repeat = _audio.Repeat;
        Check(DispatchMusicShortcut(new('S')) && _audio.Shuffle != shuffle && DispatchMusicShortcut(new('S')) &&
            _audio.Shuffle == shuffle, "S toggles music shuffle independently of video capture");
        Check(DispatchMusicShortcut(new('R')) && _audio.Repeat != repeat && DispatchMusicShortcut(new('R')) &&
            DispatchMusicShortcut(new('R')) && _audio.Repeat == repeat, "R cycles music repeat modes");
        await page.CheckPanelSwitchAsync(this, key => DispatchMusicShortcut(key));
        await page.VerifyMusicKeyFocusAsync(key => DispatchMusicShortcut(key));
        ReturnFromAudioPlayer();
        await Task.Delay(200);
        Check(!DispatchMusicShortcut(new(0xDB, Ctrl)) && !DispatchMusicShortcut(new('F', Ctrl)) && DispatchMusicShortcut(new(0x20)),
            "home resumes music but does not edit lyrics");
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Playing, "music resumed at home");
        _musicKeys.Assign(PlayPause, new('V'));
        Check(AutomationProperties.GetAcceleratorKey(ContinueButton) == "V" && page.TestPlayKey == "V" &&
            !DispatchMusicShortcut(new(0x20)) && DispatchMusicShortcut(new('V')), "new music key updates home and player immediately");
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Paused, "remapped pause on home");
        _musicKeys.Assign(PlayPause, null);
        Check(!DispatchMusicShortcut(new('V')) && string.IsNullOrEmpty(page.TestPlayKey) &&
            string.IsNullOrEmpty(AutomationProperties.GetAcceleratorKey(ContinueButton)), "cleared music key removes hints");
        _musicKeys.Reset();
        ShowSettings();
        await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings over music");
        await ((Pages.SettingsPage)SettingsFrame.Content).FocusShortcutSearchAsync();
        Check(!DispatchMusicShortcut(new('M')), "settings input cannot affect music");
        ReturnFromSettings();
        var initial = _audio.State.SessionId;
        Check(!DispatchMusicShortcut(new(0x20)) && !DispatchMusicShortcut(new(0x27, Ctrl), true) &&
            DispatchMusicShortcut(new(0x27, Ctrl)), "home button keeps Space and track changes ignore repeats");
        await UntilAsync(() => _audio.CanControl && _audio.State.SessionId != initial &&
            _player.Snapshot.CurrentItem?.FilePath == files[1], "next track from home");
        Check(_view == ShellView.Home && DispatchMusicShortcut(new(0x25, Ctrl)), "home next stays home");
        await UntilAsync(() => _audio.CanControl && _player.Snapshot.CurrentItem?.FilePath == files[0] &&
            _audio.State.SessionId == _player.Snapshot.SessionId, "previous track from home");
        Check(_view == ShellView.Home && DispatchMusicShortcut(new('Q', Ctrl)), "home previous stays home until queue shortcut");
        await page.CheckQueueFocusAsync();
        Check(!DispatchMusicShortcut(new(0x20)) && !DispatchMusicShortcut(new(0x27, Ctrl)) &&
            !DispatchMusicShortcut(new(0x28)) && DispatchMusicShortcut(new('L', Ctrl)) && page.TestLyricsVisible,
            "queue owns navigation and Ctrl+L returns to current lyrics");
        ReturnFromAudioPlayer();
        Check(DispatchMusicShortcut(new('L', Ctrl)) && _view == ShellView.Audio && page.TestLyricsVisible,
            "home lyric shortcut opens music page");
        await CheckRapidMusicNavigationAsync(page);
    }

    private async Task CheckRapidMusicNavigationAsync(Pages.AudioPlayerPage page)
    {
        var settle = MotionHelper.GetDuration(MotionPreset.Page) + TimeSpan.FromMilliseconds(150);
        await Task.Delay(settle);
        var session = _audio.State.SessionId;
        Check(DispatchMusicShortcut(MusicBackKey, true) && _view == ShellView.Audio, "held Back does not navigate again");
        Check(DispatchMusicShortcut(MusicBackKey) && _view == ShellView.Home && !DispatchMusicShortcut(MusicBackKey),
            "Alt+Left leaves music once and does not take over Home");
        await Task.Delay(50);
        Check(DispatchMusicShortcut(new('L', Ctrl)), "open lyrics during Home entry");
        await Task.Delay(settle);
        await CaptureShellAsync("lyrics-return");
        bool lyricsAlone = AudioFrame.Visibility == Visibility.Visible && AudioFrame.IsHitTestVisible &&
            Dashboard.Visibility == Visibility.Collapsed && !Dashboard.IsHitTestVisible;
        App.WriteStartupDiagnostic($"MUSIC SHELL landing={_view} dashboard={Dashboard.Visibility} audio={AudioFrame.Visibility}");
        ReturnFromAudioPlayer();
        await Task.Delay(settle);
        Check(DispatchMusicShortcut(new('Q', Ctrl)), "open queue before quick return");
        await Task.Delay(50);
        Check(DispatchMusicShortcut(MusicBackKey), "Alt+Left leaves the queue during entry");
        await Task.Delay(settle);
        await CaptureShellAsync("home-return");
        App.WriteStartupDiagnostic($"MUSIC SHELL landing={_view} dashboard={Dashboard.Visibility} audio={AudioFrame.Visibility}");
        Check(lyricsAlone && Dashboard.Visibility == Visibility.Visible && Dashboard.IsHitTestVisible &&
            AudioFrame.Visibility == Visibility.Collapsed && !AudioFrame.IsHitTestVisible &&
            _audio.State.SessionId == session, "fast return between Home and music keeps exactly one page visible");

        // Alternate both landing tabs while the previous page animation is still in flight.
        var frames = 0;
        var overlaps = 0;
        void CheckFrame(object? sender, object args)
        {
            frames++;
            if (MusicViewsOverlap(page)) overlaps++;
        }
        CompositionTarget.Rendering += CheckFrame;
        try
        {
            _musicKeys.Assign(ShowLyrics, new('L', Alt));
            _musicKeys.Assign(ShowQueue, new('Q', Alt));
            for (int cycle = 0; cycle < 8; cycle++)
            {
                foreach (var symbol in "LQ←QL←")
                {
                    var key = symbol == '←' ? MusicBackKey : new ShortcutGesture(symbol, Alt);
                    if (!DispatchMusicShortcut(key) || MusicViewsOverlap(page) ||
                        (symbol == '←' ? _view != ShellView.Home : _view != ShellView.Audio || !page.SwitchPanelReady(symbol == 'Q')))
                        throw new InvalidOperationException($"Rapid switch {cycle + 1} {key} failed, view={_view}.");
                    await Task.Delay(30);
                }
            }
            await Task.Delay(settle);
            Check(frames > 0 && overlaps == 0 && _view == ShellView.Home && Dashboard.IsHitTestVisible &&
                AudioFrame.Visibility == Visibility.Collapsed && _audio.State.SessionId == session,
                $"48 rapid music shortcuts, frames={frames}, overlaps={overlaps}");
        }
        finally
        {
            CompositionTarget.Rendering -= CheckFrame;
            _musicKeys.Reset();
        }
    }

    internal async Task VerifyShortcutsAsync(string[] files)
    {
        await UntilAsync(() => Root.ActualWidth > 0, "window ready");
        await SetTestSizeAsync(1280, 800);
        ShowSettings();
        await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings ready");
        await ((Pages.SettingsPage)SettingsFrame.Content).CheckShortcutsAsync(this);
        ReturnFromSettings();
        await VerifyMusicKeysAsync(files);
        var file = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "seek-resume.mkv");
        await PlayLocalAsync(new[] { file });
        try
        {
            await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, Duration: > 20 }, "video ready", 10000);
            Check(!DispatchMusicShortcut(new('S')), "video never responds to music bindings");
            await _videoView!.CheckShortcutRoutingAsync();
        }
        finally
        {
            if (_videoView != null) await VideoPlayerView.CloseCurrentAsync();
        }
    }
}

public sealed partial class VideoPlayerView
{
    internal bool HasShortcutFocusForTest() => HasShortcutFocus(new('Q'));

    private async Task CheckPointerCommandsAsync()
    {
        var position = _playbackState.Position;
        var oldVolume = _playbackState.Volume;
        await _player.SendMouseKeyPressAsync(80, 80, oldVolume > 50 ? "WHEEL_DOWN" : "WHEEL_UP");
        await UntilAsync(() => Math.Abs(_playbackState.Volume - oldVolume) > .1, "mpv wheel changes volume");
        await _player.SetVolumeAsync(oldVolume);
        await UntilAsync(() => Math.Abs(_playbackState.Volume - oldVolume) < .1, "restore volume after wheel");
        await _player.SendMouseButtonAsync(80, 80, "MBTN_LEFT", true);
        await _player.SendMouseButtonAsync(80, 80, "MBTN_LEFT", false);
        await Task.Delay(220);
        Check(_playbackState.IsPaused && Math.Abs(_playbackState.Position - position) < .05,
            "mouse command replay keeps paused frame on single click");
        await _player.SendMouseKeyPressAsync(80, 80, "MBTN_LEFT_DBL");
        await UntilAsync(() => _isFullScreen, "double click enters full screen");
        Check(_isFullScreen, "mouse command replay preserves wheel and double click");
        await SetFullScreenAsync(false);
        await _player.SetPausedAsync(true);
        await _player.SeekAbsoluteAsync(position);
        await UntilAsync(() => _playbackState.IsPaused && Math.Abs(_playbackState.Position - position) < .05 && !_isFullScreen, "restore after mouse commands");
    }

    internal async Task CheckShortcutRoutingAsync()
    {
        var session = _player.SessionId;
        await _player.SetPausedAsync(true);
        await _player.SeekAbsoluteAsync(3);
        await UntilAsync(() => _playbackState.IsPaused && Math.Abs(_playbackState.Position - 3) < .05, "video paused");
        Check(!DispatchShortcut(new('P'), false) && !DispatchShortcut(new(0x20), true) &&
            !DispatchShortcut(new('O', Ctrl), false), "unlisted, reserved and repeat keys do not execute");
        Check(ControlOwnsKey(PlaybackSeekBar, new(0x25)) && !ControlOwnsKey(PlaybackSeekBar, new(0xDB, Ctrl)) &&
            ControlOwnsKey(PlayPauseButton, new(0x20)) && ControlOwnsKey(TranscriptSearch, new('Q')),
            "native timeline, button, and transcript input are protected");
        await CheckPointerCommandsAsync();
        var oldVolume = _playbackState.Volume;
        var direction = oldVolume >= 5 ? -1 : 1;
        Check(DispatchShortcut(new(direction > 0 ? 0x26 : 0x28), false), "volume key handled");
        await UntilAsync(() => Math.Abs(_playbackState.Volume - oldVolume - 5 * direction) < .1, "5 percent volume change");
        Check(DispatchShortcut(new(direction > 0 ? 0x28 : 0x26), true), "repeat volume key handled");
        await UntilAsync(() => Math.Abs(_playbackState.Volume - oldVolume) < .1, "volume restored");
        Check(!DispatchShortcut(new('M'), true), "mute ignores auto-repeat");
        _shortcuts.Assign(LoopStart, new('J', Ctrl));
        _shortcuts.Assign(LoopEnd, new('K', Ctrl));
        _shortcuts.Assign(LoopCancel, new('Y', Ctrl));
        Check(LoopStartItem.KeyboardAcceleratorTextOverride == "Ctrl+J" &&
            MiniLoopCancelItem.KeyboardAcceleratorTextOverride == "Ctrl+Y", "both menus reflect reassignment");
        Check(!DispatchShortcut(new(0xDB, Ctrl), false) && DispatchShortcut(new('J', Ctrl), false), "only remapped key sets A");
        await UntilAsync(() => _loopA.HasValue, "A set");
        Check(AutomationProperties.GetItemStatus(PlaybackSeekBar).Contains("Ctrl+K"), "next key in loop status");
        _shortcuts.Assign(LoopEnd, null);
        Check(!AutomationProperties.GetItemStatus(PlaybackSeekBar).Contains("Ctrl+") &&
            string.IsNullOrEmpty(LoopEndItem.KeyboardAcceleratorTextOverride) && !DispatchShortcut(new('K', Ctrl), false),
            "unbound B disappears from active loop and menu");
        _shortcuts.Assign(LoopEnd, new('K', Ctrl));
        await JumpAsync(7);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 7) < .05, "next position ready");
        Check(DispatchShortcut(new('K', Ctrl), false), "remapped B handled");
        await UntilAsync(() => _loopB.HasValue && Math.Abs(_playbackState.Position - 3) < .05, "actual B to A jump");
        await EnterMiniModeAsync();
        await UntilAsync(() => _isMiniMode && MiniSeekBar.ActualWidth > 0, "mini visible");
        await Host.VerifyMiniFocusAsync(this);
        Check(MiniChrome.Focus(FocusState.Pointer) && HasShortcutFocusForTest(), "mini accepts pointer focus");
        Check(MiniChrome.Focus(FocusState.Keyboard) && HasShortcutFocusForTest(), "mini accepts keyboard focus");
        foreach (var action in new[] { Subtitles, AudioTracks })
        {
            await ExecuteShortcutAsync(action);
            await UntilAsync(() => _miniOpenFlyouts.Count > 0, $"mini {action} opens");
            Check(!CanRouteKeyboard(), "mini track selection suspends shortcuts");
            _miniOpenFlyouts.Single().Hide();
            await UntilAsync(() => _miniOpenFlyouts.Count == 0, "mini menu closed");
        }
        Check(!DispatchShortcut(new('F'), false) && !DispatchShortcut(new('T', Ctrl), false), "main-only shortcuts ignored");
        Check(AutomationProperties.GetItemStatus(MiniSeekBar).Contains("Ctrl+Y") &&
            DispatchShortcut(new('Y', Ctrl), false), "mini clears remapped loop");
        await UntilAsync(() => _loopA == null, "mini cleared markers");
        _shortcuts.Assign(PlayPause, new('R'));
        Check(!DispatchShortcut(new(0x20), false) && DispatchShortcut(new('R'), false), "only new play key works");
        await UntilAsync(() => !_playbackState.IsPaused, "remapped play resumed");
        Check(AutomationProperties.GetAcceleratorKey(MiniPlayPauseButton) == "R" &&
            ToolTipService.GetToolTip(MiniPlayPauseButton)?.ToString()?.Contains("R") == true, "mini tooltip survives progress updates");
        _shortcuts.Reset();
        Check(DispatchShortcut(new(0x0D), false) && !_isMiniMode && _player.SessionId == session &&
            LoopStartItem.KeyboardAcceleratorTextOverride == "Ctrl+[", "expand and reset preserve the video session");
    }
}
}

namespace Koukei.UI.Pages
{
public sealed partial class AudioPlayerPage
{
    internal string TestPlayKey => AutomationProperties.GetAcceleratorKey(PlayButton);
    internal bool TestLyricsVisible => SideTabs.SelectedItem == LyricsTab && _following;
    internal async Task CheckQueueFocusAsync()
    {
        await UntilAsync(() => SideTabs.SelectedItem == QueueTab && QueueList.ContainerFromIndex(0) is ListViewItem,
            "current music queue row realized");
        await Task.Delay(240);
        var row = (ListViewItem)QueueList.ContainerFromIndex(0);
        var target = FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement;
        Check(row.FocusState == FocusState.Keyboard && ((AudioQueueRow)row.Content).IsCurrent,
            $"music queue focuses current item, focus {target?.GetType().Name}/{target?.Name}, state {row.FocusState}");
    }

    internal async Task CheckPanelSwitchAsync(MainWindow host, Func<ShortcutGesture, bool> dispatch)
    {
        await UntilAsync(() => SavedLyricOffset == 0 && LyricsList.ContainerFromIndex(0) != null, "lyrics switch fixture");
        var overlap = 0;
        void Observe(DependencyObject target, DependencyProperty property)
        {
            if (LyricsBody.Visibility == Visibility.Visible &&
                (QueueList.Visibility == Visibility.Visible || QueueEmpty.Visibility == Visibility.Visible))
            {
                ++overlap;
                App.WriteStartupDiagnostic($"PANEL OVERLAP on {((FrameworkElement)target).Name} tab={SideTabs.SelectedItem.Name}");
            }
        }
        var controls = new FrameworkElement[] { QueueList, QueueEmpty, LyricsBody };
        var tokens = controls.Select(element => element.RegisterPropertyChangedCallback(VisibilityProperty, Observe)).ToArray();
        try
        {
            await host.CaptureShellAsync("lyrics-first", LyricsPanel);
            Check(dispatch(new('Q', Ctrl)), "switch lyrics to queue");
            await host.CaptureShellAsync("queue-entry", LyricsPanel);
            await Task.Delay(60);
            await host.CaptureShellAsync("queue-moving", LyricsPanel);
            await CheckQueueFocusAsync();
            await host.CaptureShellAsync("queue-settled", LyricsPanel);
            Check(dispatch(new('L', Ctrl)), "switch queue to lyrics");
            await host.CaptureShellAsync("lyrics-entry", LyricsPanel);
            await Task.Delay(60);
            await host.CaptureShellAsync("lyrics-moving", LyricsPanel);
            await Task.Delay(300);
            await host.CaptureShellAsync("lyrics-settled", LyricsPanel);
            for (var i = 0; i < 6; i++)
            {
                SideTabs.SelectedItem = QueueTab;
                await Task.Delay(30);
                SideTabs.SelectedItem = LyricsTab;
                await Task.Delay(30);
            }
            await host.CaptureShellAsync("lyrics-fast", LyricsPanel);
            Check(overlap == 0 && TestLyricsVisible && LyricsBody.Visibility == Visibility.Visible &&
                QueueList.Visibility == Visibility.Collapsed, $"lyrics and queue switches overlap={overlap}");
        }
        finally
        {
            for (int i = 0; i < controls.Length; i++)
                controls[i].UnregisterPropertyChangedCallback(VisibilityProperty, tokens[i]);
        }
    }

    internal async Task VerifyMusicKeyFocusAsync(Func<ShortcutGesture, bool> dispatch)
    {
        await UntilAsync(() => !_model.IsLoading && _model.Lyrics.IsSynchronized, "music synchronized lyrics");
        Check(dispatch(new('F', Ctrl)), "Ctrl+F opens lyric search");
        await UntilAsync(() => LyricSearchBox.FocusState != FocusState.Unfocused, "lyric search receives keyboard focus");
        Check(!dispatch(new(0x20)) && !dispatch(new('S')) && !dispatch(new(0x27)), "typing and arrows cannot control playback during search");
        CloseSearch(true);
        Check(!_searching && LyricsMenuButton.FocusState == FocusState.Unfocused, "shortcut restores playback focus");
        foreach (var (key, value) in new[] { (0xDB, -100), (0xDD, 0), (0xDD, 100), (0x08, 0) })
        {
            Check(dispatch(new(key, Ctrl)), $"lyric shortcut targets {value} ms");
            await UntilAsync(() => !_model.IsSaving, $"lyric offset write finished for {value} ms");
            Check(_model.Preferences.OffsetMilliseconds == value && _model.ErrorKey == null,
                $"lyric offset saved {value} ms, actual {_model.Preferences.OffsetMilliseconds} ms {_model.ErrorKey} {_model.ErrorDetail}".TrimEnd());
        }
        _keys.Assign(VolumeUp, new('P'));
        Check(AutomationProperties.GetHelpText(VolumeButton).Contains("P") &&
            !AutomationProperties.GetHelpText(VolumeButton).Contains("↑"), "music volume help tracks changes");
        _keys.Reset();
        Check(PlayButton.Focus(FocusState.Keyboard) && !dispatch(new(0x20)), "music button owns Space");
        Check(SeekBar.Focus(FocusState.Keyboard) && !dispatch(new(0x27)), "music timeline owns plain arrows");
        MoreMenu.ShowAt(MoreButton);
        await UntilAsync(() => MoreMenu.IsOpen, "music menu");
        Check(!dispatch(MainWindow.MusicBackKey), "a menu prevents Back from navigating away");
        Check(!dispatch(new('S')) && MoreMenu.Items.OfType<MenuFlyoutItem>().Any(i => i.KeyboardAcceleratorTextOverride == "→"),
            "open music menu protects keys and shows live gesture");
        MoreMenu.Hide();
        await UntilAsync(() => !MoreMenu.IsOpen, "music menu dismissed");
    }
}

public sealed partial class SettingsPage
{
    internal async Task FocusShortcutSearchAsync()
    {
        await VisitAsync("InputPage");
        await UntilAsync(() => ShortcutSearch.IsLoaded && ShortcutSearch.ActualWidth > 0, "mini search visible");
        Check(ShortcutSearch.Focus(FocusState.Keyboard), "settings accepts focus");
    }

    private async Task CheckKeyLayoutAsync(MainWindow host, string name)
    {
        foreach (var (w,h) in new[] { (1280,800), (760,620), (1280,620), (1920,1080), (480,520) })
        {
            await host.SetTestSizeAsync(w, h);
            ShortcutExpander.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await Task.Delay(320);
            Check(_shortcutRows.All(r => r.Record.ActualHeight >= 40 && r.Record.ActualWidth > 0 &&
                r.Record.TransformToVisual(this).TransformPoint(new Point(r.Record.ActualWidth,0)).X <= ActualWidth &&
                !r.Label.IsTextTrimmed && !r.Gesture.IsTextTrimmed), $"{name} targets fit {w} x {h}");
            if (w == 1280 && h == 800 || w == 480) await host.CaptureShellAsync(name + "-" + w);
        }
        if (ThemeHelper.RootTheme != ElementTheme.Default) return;
        var record = _shortcutRows[0].Record;
        var dictionaries = Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries[1].ThemeDictionaries;
        var preview = new ResourceDictionary();
        foreach (var entry in (ResourceDictionary)dictionaries["HighContrast"]) preview[entry.Key] = entry.Value;
        LayoutRoot.Resources.MergedDictionaries.Add(preview);
        try
        {
            ThemeHelper.RootTheme = ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
            await Task.Delay(260);
            Check(record.Background is SolidColorBrush { Color.A: 255 } &&
                record.FocusVisualPrimaryBrush is SolidColorBrush { Color.A: 255 }, $"simulated high contrast uses solid {name} button and focus");
            await host.CaptureShellAsync(name + "-contrast");
        }
        finally
        {
            LayoutRoot.Resources.MergedDictionaries.Remove(preview);
            ThemeHelper.RootTheme = ElementTheme.Default;
        }
    }

    internal async Task CheckShortcutsAsync(MainWindow host)
    {
        await VisitAsync("InputPage");
        await UntilAsync(() => _shortcutRows.Count == ShortcutCatalog.Video.Count && _shortcutRows[0].Root.ActualWidth > 0, "shortcut rows loaded");
        Check(_shortcutRows.All(row => row.Label.Text.Length > 0 && !string.IsNullOrEmpty(AutomationProperties.GetName(row.Record))),
            "shortcut labels and recording names");
        var loop = _shortcutRows.Single(r => r.Shortcut.Action == LoopStart);
        await CheckKeyLayoutAsync(host, "shortcuts");
        ShortcutSearch.Text = "ctrl + [";
        await UntilAsync(() => _shortcutRows.Count(r => r.Root.Visibility == Visibility.Visible) == 1, "shortcut search");
        Check(loop.Root.Visibility == Visibility.Visible, "gesture search ignores whitespace");
        ShortcutSearch.Text = loop.Label.Text;
        await Task.Delay(100);
        Check(loop.Root.Visibility == Visibility.Visible, "localized action search");
        await SaveShortcutAsync(LoopStart, new('J', Ctrl | Shift));
        Check(loop.Gesture.Text == "Ctrl+Shift+J" && loop.Reset.IsEnabled, "editing updates label and reset");
        try
        {
            loop.Label.FontSize *= 1.5;
            loop.Gesture.FontSize *= 1.5;
            loop.Root.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .5 });
            await Task.Delay(450);
            Check(!loop.Label.IsTextTrimmed && !loop.Gesture.IsTextTrimmed, "simulated 150% labels");
            await host.CaptureShellAsync("shortcuts-150");
        }
        finally
        {
            loop.Label.ClearValue(TextBlock.FontSizeProperty);
            loop.Gesture.ClearValue(TextBlock.FontSizeProperty);
        }

        var recording = RecordShortcutAsync(LoopStart, loop.Record);
        await UntilAsync(() => EditingShortcut && FindDialog() != null, "recording dialog");
        await Task.Delay(320);
        var dialog = FindDialog()!;
        var focus = FocusManager.GetFocusedElement(XamlRoot) as FrameworkElement;
        Check(focus != null && AutomationProperties.GetAutomationId(focus) == "ShortcutCapture",
            $"recording field has focus, got {focus?.Name}/{focus?.GetType().Name}");
        Check(!dialog.IsPrimaryButtonEnabled && dialog.DefaultButton == ContentDialogButton.Close, "recording starts unconfirmed");
        await host.CaptureShellAsync("shortcut-record", (FrameworkElement)dialog.Content);
        dialog.Hide();
        await recording;
        await Task.Delay(160);
        var conflict = SaveShortcutAsync(LoopStart, new('G', Ctrl));
        await UntilAsync(() => FindDialog() != null, "conflict dialog");
        await Task.Delay(320);
        dialog = FindDialog()!;
        Check(dialog.DefaultButton == ContentDialogButton.Close && dialog.Content.ToString()!.Contains("Ctrl+G"),
            "conflict has cancel as default and identifies the key");
        dialog.Hide();
        await conflict;
        Check(_shortcuts[LoopStart] == new ShortcutGesture('J', Ctrl | Shift) &&
            _shortcuts[JumpToTime] == new ShortcutGesture('G', Ctrl), "cancel preserves both actions");
        await SaveShortcutAsync(LoopStart, null);
        Check(!loop.Clear.IsEnabled && loop.Gesture.Text == T("ShortcutUnbound"), "clearing updates settings");
        _shortcuts.Reset();
        ShortcutSearch.Text = "";
        await host.SetTestSizeAsync(1280, 800);
        Check(loop.Gesture.Text == "Ctrl+[" && !loop.Reset.IsEnabled && !loop.Label.IsTextTrimmed,
            "wide layout after reset and simulated scaling");

        ShortcutTabs.SelectedItem = ShortcutMusicTab;
        await UntilAsync(() => _shortcutRows.Count == ShortcutCatalog.Music.Count && _shortcutRows[0].Root.ActualWidth > 0, "music shortcuts loaded");
        Check(_shortcutRows.All(r => r.Label.Text.Length > 0 && r.Gesture.Text.Length > 0), "localized music actions and keys");
        await CheckKeyLayoutAsync(host, "music-shortcuts");
        var lyric = _shortcutRows.Single(r => r.Shortcut.Action == LyricsReset);
        try
        {
            lyric.Label.FontSize *= 1.5;
            lyric.Gesture.FontSize *= 1.5;
            lyric.Root.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = .5, AnimationDesired = false });
            await Task.Delay(320);
            Check(!lyric.Label.IsTextTrimmed && !lyric.Gesture.IsTextTrimmed, "music simulated 150% labels");
            await host.CaptureShellAsync("music-shortcuts-150");
        }
        finally
        {
            lyric.Label.ClearValue(TextBlock.FontSizeProperty);
            lyric.Gesture.ClearValue(TextBlock.FontSizeProperty);
        }
        ShortcutSearch.Text = "ctrl + l";
        await UntilAsync(() => _shortcutRows.Count(r => r.Root.Visibility == Visibility.Visible) == 1, "music key search");
        Check(_shortcutRows.Single(r => r.Root.Visibility == Visibility.Visible).Shortcut.Action == ShowLyrics,
            "Ctrl+L resolves to lyrics in music settings");
        await SaveShortcutAsync(PlayPause, new('V'));
        Check(_profiles.Video[Subtitles] == new ShortcutGesture('V') && _profiles.Music[PlayPause] == new ShortcutGesture('V'),
            "editor permits reuse across profiles");
        ShortcutTabs.SelectedItem = ShortcutVideoTab;
        await UntilAsync(() => _shortcutRows.Count == ShortcutCatalog.Video.Count, "return to video shortcuts");
        Check(_shortcutRows.Single(r => r.Root.Visibility == Visibility.Visible).Shortcut.Action == LoopCancel,
            "switching profiles reapplies search to video bindings");
        _profiles.Music.Reset();
        ShortcutSearch.Text = "";
        await host.SetTestSizeAsync(1280, 800);
    }

    private ContentDialog? FindDialog() =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Select(p => p.Child is ContentDialog dialog
            ? dialog : FindChild<ContentDialog>(p.Child)).FirstOrDefault(d => d != null);
}
}
