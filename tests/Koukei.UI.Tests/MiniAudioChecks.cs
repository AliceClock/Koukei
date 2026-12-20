using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Windows.Media;
using Windows.Media.Control;
using static Koukei.UI.WinUIRegression;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    internal async Task VerifyMiniAudioAsync(string[] files)
    {
        await SetTestSizeAsync(1280, 800);
        var first = "Koukei · 海岸 " + Guid.NewGuid().ToString("N")[..8];
        var path = Path.Combine(Path.GetDirectoryName(files[0])!, first + ".wav");
        File.Copy(files[0], path);
        await PlayLocalAsync(new[] { path, files[1] });
        await UntilAsync(() => _view == ShellView.Audio && _audio.CanSeek && _audio.CanNext, "audio ready");
        var entry = _player.Snapshot.SessionId;
        var more = FindChild<Button>(AudioFrame, "MoreButton")!;
        var menu = (MenuFlyout)more.Flyout;
        menu.ShowAt(more);
        await UntilAsync(() => menu.IsOpen && menu.Items.Count > 0, "music menu opened");
        var open = menu.Items.OfType<MenuFlyoutItem>().Single(x => x.Text == _resources.GetString("AudioPage_MiniPlayer"));
        ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();
        await UntilAsync(() => _miniAudio?.Content is FrameworkElement { IsLoaded: true, ActualWidth: > 0 }, "mini window opened");
        var mini = _miniAudio!;
        ShowMiniAudio();
        Check(ReferenceEquals(mini, _miniAudio) && _player.Snapshot.SessionId == entry, "one mini player uses the current session");
        var root = (FrameworkElement)mini.Content;
        T Element<T>(string name) where T : FrameworkElement => FindChild<T>(root, name) ?? throw new InvalidOperationException(name);
        void Click(string name) => ((IInvokeProvider)new ButtonAutomationPeer(Element<Button>(name)).GetPattern(PatternInterface.Invoke)).Invoke();
        void Toggle(string name) => ((IToggleProvider)new ToggleButtonAutomationPeer(Element<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>(name))
            .GetPattern(PatternInterface.Toggle)).Toggle();
        var timeline = Element<PlayerSeekBar>("Timeline");
        var track = Element<TextBlock>("Track");
        var presenter = (OverlappedPresenter)mini.AppWindow.Presenter;
        await UntilAsync(() => timeline.IsEnabled && track.Text == first && root.ActualHeight >= 150, "mini title and timeline");
        bool WindowFits() => Math.Abs(Element<Grid>("Body").ActualHeight - root.ActualHeight) <= 1;
        await UntilAsync(WindowFits, "mini content fills client after native resize");
        App.WriteStartupDiagnostic($"Mini body {Element<Grid>("Body").ActualHeight} client {root.ActualHeight}, pixels {mini.AppWindow.ClientSize.Height}");
        Check(!Element<Button>("Previous").IsEnabled && Element<Button>("Next").IsEnabled, "queue boundaries");
        Toggle("Pin");
        await UntilAsync(() => presenter.IsAlwaysOnTop, "pin window");
        await CaptureShellAsync("mini-audio", root);
        Toggle("Pin");
        await UntilAsync(() => !presenter.IsAlwaysOnTop, "unpin window");
        Toggle("Lyrics");
        await UntilAsync(() => _options.Current.DesktopLyrics.Enabled, "desktop lyrics on");
        Toggle("Lyrics");
        await UntilAsync(() => !_options.Current.DesktopLyrics.Enabled, "desktop lyrics off");
        var original = ThemeHelper.RootTheme;
        ThemeHelper.RootTheme = root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        await UntilAsync(() => root.ActualTheme == Root.ActualTheme, "mini follows main theme");
        track.FontSize *= 1.5;
        var artist = Element<TextBlock>("Artist");
        artist.FontSize *= 1.5;
        root.UpdateLayout();
        await UntilAsync(WindowFits, "mini content fits after text scale change");
        Check(timeline.ActualWidth > 100, "150% local text leaves a usable timeline");
        await CaptureShellAsync("mini-audio-150", root);
        track.ClearValue(TextBlock.FontSizeProperty);
        artist.ClearValue(TextBlock.FontSizeProperty);
        ThemeHelper.RootTheme = original;
        ReturnFromAudioPlayer();
        var main = (OverlappedPresenter)AppWindow.Presenter;
        Check(_desktopShell.ButtonsRegistered, "Explorer accepted taskbar transport controls");
        Check(mini.BuildQuickMenu().Items.Count == 4, "mini queue, shuffle, repeat, speed");
        await _options.UpdateAsync(o => o with { MinimizeToTray = true });
        main.Minimize();
        await UntilAsync(() => _desktopShell.Hidden && !AppWindow.IsVisible, "notification icon registered before hiding");
        DispatchShell(1);
        await UntilAsync(() => !_desktopShell.Hidden && AppWindow.IsVisible && main.State != OverlappedPresenterState.Minimized, "restore from tray");
        await _options.UpdateAsync(o => o with { MinimizeToTray = false });
        main.Minimize();
        await UntilAsync(() => main.State == OverlappedPresenterState.Minimized && mini.AppWindow.IsVisible, "independent window after minimize");
        Click("Play");
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Paused, "mini paused");
        var volumeFlyout = (Flyout)Element<Button>("Volume").Flyout;
        Click("Volume");
        await UntilAsync(() => volumeFlyout.IsOpen, "mini volume flyout");
        var mute = FindChild<Button>(volumeFlyout.Content, "Mute")!;
        var toggleMute = (IInvokeProvider)new ButtonAutomationPeer(mute).GetPattern(PatternInterface.Invoke);
        toggleMute.Invoke();
        await UntilAsync(() => _audio.State.IsMuted, "mini mutes");
        toggleMute.Invoke();
        await UntilAsync(() => !_audio.State.IsMuted, "mini unmutes");
        FindChild<Slider>(volumeFlyout.Content, "VolumeSlider")!.Value = 43;
        await UntilAsync(() => Math.Abs(_audio.State.Volume - 43) < .01, "mini volume reaches audio session");
        volumeFlyout.Hide();
        Check(_audio.State.Status == AudioPlaybackStatus.Paused, "mini adjusts volume and mute while paused");
        timeline.SetValueFromAutomation(6);
        await UntilAsync(() => Math.Abs(_player.Snapshot.Audio!.Position - 6) < .02, "mini seek commits on same session");
        Check(_player.Snapshot.SessionId == entry && mini.AppWindow.IsVisible && main.State == OverlappedPresenterState.Minimized,
            "mini pause and seek while main is minimized");
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var session = await FindTestSessionAsync(manager, first);
        await _options.UpdateAsync(o => o with { HideSystemMediaDetails = true });
        await FindTestSessionAsync(manager, "Koukei");
        Check(track.Text == first, "system privacy keeps local identity");
        await _options.UpdateAsync(o => o with { HideSystemMediaDetails = false });
        session = await FindTestSessionAsync(manager, first);
        await UntilAsync(() => session.GetPlaybackInfo().PlaybackStatus == Status.Paused &&
            Math.Abs(session.GetTimelineProperties().Position.TotalSeconds - 6) < .02, "Windows observed pause and seek");
        var controls = session.GetPlaybackInfo().Controls;
        Check(controls.IsNextEnabled && !controls.IsPreviousEnabled && session.GetTimelineProperties().EndTime == TimeSpan.FromSeconds(24),
            "system queue boundaries and 24-second duration");
        Check(await session.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(6.25).Ticks), "Windows requested short seek");
        await UntilAsync(() => Math.Abs(timeline.Value - 6.25) < .02 &&
            Math.Abs(session.GetTimelineProperties().Position.TotalSeconds - 6.25) < .02, "short paused seek echoed to Windows and mini");
        Check(await session.TryChangePlaybackRateAsync(1.25), "Windows requested rate");
        await UntilAsync(() => _audio.State.Speed == 1.25 && session.GetPlaybackInfo().PlaybackRate == 1.25, "system speed sync");
        Check(await session.TryChangeShuffleActiveAsync(true), "Windows requested shuffle");
        await UntilAsync(() => _audio.Shuffle && session.GetPlaybackInfo().IsShuffleActive == true, "shuffle sync");
        Check(await session.TryChangeShuffleActiveAsync(false), "Windows restored sequential play");
        await UntilAsync(() => !_audio.Shuffle, "shuffle disabled");
        Check(await session.TryChangeAutoRepeatModeAsync(MediaPlaybackAutoRepeatMode.Track), "Windows requested repeat track");
        await UntilAsync(() => _audio.Repeat == AudioRepeatMode.One && session.GetPlaybackInfo().AutoRepeatMode == MediaPlaybackAutoRepeatMode.Track, "repeat sync");
        Check(await session.TryChangeAutoRepeatModeAsync(MediaPlaybackAutoRepeatMode.None), "Windows restored repeat off");
        await UntilAsync(() => _audio.Repeat == AudioRepeatMode.Off, "repeat disabled");
        Check(await session.TryPlayAsync(), "Windows requested play");
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Playing && timeline.Value > 6.5, "mini follows system play");
        Check(await session.TryPauseAsync(), "Windows requested pause");
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Paused, "mini follows system pause");
        Check(await session.TrySkipNextAsync(), "Windows requested next");
        var second = Path.GetFileNameWithoutExtension(files[1]);
        await UntilAsync(() => track.Text == second && _audio.CanPrevious && Element<Button>("Previous").IsEnabled, "system next updates mini");
        await FindTestSessionAsync(manager, second);
        Check(main.State == OverlappedPresenterState.Minimized && _view == ShellView.Home, "Windows next did not activate main window or leave home");
        Click("Previous");
        await UntilAsync(() => track.Text == first && _audio.CanSeek, "mini previous");
        await FindTestSessionAsync(manager, first);
        Check(main.State == OverlappedPresenterState.Minimized && _view == ShellView.Home, "mini previous leaves home minimized");
        var resumed = _player.Snapshot.SessionId;
        Click("Expand");
        await UntilAsync(() => _miniAudio == null && main.State != OverlappedPresenterState.Minimized, "expand restores main");
        Check(_view == ShellView.Audio && _player.Snapshot.SessionId == resumed, "expand preserves playback");
        ShowMiniAudio();
        await UntilAsync(() => _miniAudio?.Content is FrameworkElement { IsLoaded: true }, "reopen");
        root = (FrameworkElement)_miniAudio!.Content;
        Click("Dismiss");
        await UntilAsync(() => _miniAudio == null, "dismiss");
        Check(_player.Snapshot.SessionId == resumed && _audio.State.Status == AudioPlaybackStatus.Playing, "dismiss leaves playback active");
        ShowMiniAudio();
        session = await FindTestSessionAsync(manager, first);
        Check(await session.TryStopAsync(), "Windows requested stop");
        await UntilAsync(() => _player.Snapshot.CurrentItem == null && _miniAudio == null, "stop retires mini window");
        Check(!SystemMediaTransportControlsInterop.GetForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)).IsEnabled,
            "system controls disabled after stop");

        var video = Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO")!;
        var tagged = Path.Combine(Path.GetDirectoryName(video)!, "tagged-16.flac");
        await PlayLocalAsync(new[] { tagged, path });
        await _player.SetPausedAsync(true);
        await UntilAsync(() => _audio.Metadata?.AlbumArt?.Length > 0 && _audio.State.Status == AudioPlaybackStatus.Paused, "FLAC embedded artwork");
        ShowMiniAudio();
        root = (FrameworkElement)_miniAudio!.Content;
        await UntilAsync(() => root.IsLoaded && Element<ArtworkPlaceholder>("Cover").Source != null, "embedded artwork in mini");
        const string title = "Koukei fixture title";
        await UntilAsync(() => _player.Snapshot.CurrentItem?.Title == title && Element<TextBlock>("Track").Text == title,
            "embedded title replaces the filename");
        Check(LocalPlaylist.Matches(_player.PlaybackQueue[0], "fixture album") &&
              LocalPlaylist.Matches(_player.PlaybackQueue[0], "fixture artist"), "local queue can find artist and album");
        session = await FindTestSessionAsync(manager, title);
        var properties = await session.TryGetMediaPropertiesAsync();
        for (var i = 0; properties.Thumbnail == null && i < 30; i++)
        {
            await Task.Delay(100);
            properties = await session.TryGetMediaPropertiesAsync();
        }
        Check(properties.Artist == "Koukei fixture artist" && Element<TextBlock>("Artist").Text == properties.Artist,
            $"Windows and mini artist {properties.Artist} / {Element<TextBlock>("Artist").Text}");
        Check(properties.AlbumTitle == "Koukei fixture album", $"Windows album {properties.AlbumTitle}");
        Check(properties.Thumbnail != null, "Windows exposes FLAC artwork");
        using (var art = await properties.Thumbnail!.OpenReadAsync()) Check(art.Size > 0, "Windows can read album art");
        await CaptureShellAsync("mini-audio-art", root);
        Click("Next");
        await UntilAsync(() => Element<TextBlock>("Track").Text == first && Element<ArtworkPlaceholder>("Cover").Source == null,
            "switch clears previous art");
        session = await FindTestSessionAsync(manager, first);
        Check((await session.TryGetMediaPropertiesAsync()).Thumbnail == null, "Windows clears previous art");
        await PlayLocalAsync(new[] { video });
        await UntilAsync(() => _miniAudio == null && _player.Snapshot.Video != null, "video retires music mini");
        session = await FindTestSessionAsync(manager, _player.Snapshot.CurrentItem!.Title);
        Check((await session.TryGetMediaPropertiesAsync()).PlaybackType == MediaPlaybackType.Video, "same system controls now present video");
        await VideoPlayerView.CloseCurrentAsync();
        await PlayLocalAsync(new[] { path });
        await UntilAsync(() => _audio.CanSeek, "audio reopened after video");
        ShowMiniAudio();
        await UntilAsync(() => _miniAudio?.Content is FrameworkElement { IsLoaded: true }, "leave mini open to check process shutdown");
    }

    private static async Task<Session> FindTestSessionAsync(GlobalSystemMediaTransportControlsSessionManager manager, string title)
    {
        for (int i = 0; i < 50; i++)
        {
            var sessions = manager.GetSessions().Where(x => x.SourceAppUserModelId.Contains("Koukei", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (sessions.Length == 1 && (await sessions[0].TryGetMediaPropertiesAsync())?.Title == title)
            {
                Check(true, "one Windows media session for " + title);
                return sessions[0];
            }
            await Task.Delay(100);
        }
        throw new TimeoutException("Windows did not publish the expected Koukei session for " + title);
    }
}
