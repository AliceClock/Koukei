using System;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Pages;
using Koukei.UI.Services;
using Koukei.Video;
using KoukeiSonar.Exchange;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class MainWindow : Window
{
    internal SettingsPage.NavigationState SettingsLocation { get; } = new();
    private readonly PlaybackCoordinator _player;
    private readonly PlaybackExchange _exchange;
    private readonly PlayerHistory _history;
    private readonly AudioPlayerSession _audio;
    private readonly IVideoThumbnailService _thumbnails;
    private readonly IAudioMetadataService _audioMetadata;
    private readonly PlaybackShell _desktopShell;

    private void DispatchShell(int command) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_closing || _closed) return;
        switch (command)
        {
            case 1:
                _desktopShell.RemoveIcon();
                NativeWindowEffects.BringToFront(WindowNative.GetWindowHandle(this));
                break;
            case 5:
                _ = ShutDownPlayerAsync();
                break;
            case 6:
                if (_desktopShell.HideIfAvailable()) AppWindow.Hide();
                break;
            default:
                _systemMedia.ShellTransport(command);
                break;
        }
    });

    private readonly SystemMediaSession _systemMedia;
    private readonly PlaybackPowerSession _power;
    internal readonly PlayerOptionStore _options = App.Services.GetRequiredService<PlayerOptionStore>();
    private WeakReference<Control>? _keyboardFocusOnLeave;
    private bool _closing;
    private bool _closed;
    private bool _readyToClose;
    private readonly ResourceLoader _resources = new();
    // The window shows one view at a time; settings remembers where it was opened from.
    private enum ShellView { Home, Audio, Settings, Video }
    private ShellView _view = ShellView.Home;
    private ShellView _viewBeforeSettings = ShellView.Home;
    private ShellView _viewBeforeVideo = ShellView.Home;
    private VideoPlayerView? _videoView;
    private bool _videoMini;
    private (Guid EntryId, int Width, int Height)? _suspendedMini;
    private ThemeShadow? _videoMiniShadow;
    // The player shows the media title in the taskbar; this is what returns afterwards.
    private string _appTitle = "Koukei";

    internal MainWindow(PlaybackCoordinator player, PlaybackExchange exchange, PlayerHistory history,
        AudioPlayerSession audio, IVideoThumbnailService thumbnails, IAudioMetadataService audioMetadata)
    {
        _player = player;
        _exchange = exchange;
        _history = history;
        _audio = audio;
        _musicDispatcher = new(_musicKeys);
        _thumbnails = thumbnails;
        _audioMetadata = audioMetadata;
        InitializeComponent();
        if (!Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            CanvasFallback.Visibility = Visibility.Visible;

        // The native caption occupies the same backdrop as the rest of the window.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        _appTitle = AppWindow.Title;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Koukei.ico"));
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        ApplyCaptionButtonTheme();
        _audio.Start(DispatcherQueue);
        _systemMedia = new SystemMediaSession(WindowNative.GetWindowHandle(this), DispatcherQueue, _player, _audio, _options.Current.HideSystemMediaDetails);
        _desktopShell = new PlaybackShell(WindowNative.GetWindowHandle(this), T, DispatchShell)
            { MinimizeToTray = _options.Current.MinimizeToTray };
        _systemMedia.TransportChanged += _desktopShell.Update;
        _power = new PlaybackPowerSession(DispatcherQueue, _player, _audio);
        RestoreWindowBounds();
        ApplyDesktopLyrics();
        _options.Changed += PreferencesChanged;
        _musicKeys.Changed += MusicKeysChanged;
        _options.SaveFailed += error => DispatcherQueue.TryEnqueue(() => ReportError(error));
        _player.TrackSelectionFallback += OnMissingTrack;
        _player.PlaybackQueueChanged += QueueChanged;
        _player.LocalFilesUnavailable += OnLocalFilesUnavailable;
        _player.SnapshotChanged += PlaybackSnapshotChanged;
        AppWindow.Closing += WindowClosing;
        Closed += (_, _) => _miniAudio?.Close();
        Activated += MainWindow_Activated;
        _layoutReady = true;
        RefreshPosterMapping(initial: true);
        AppWindow.Changed += ArtworkWindowChanged;
        RefreshDashboard();
        UpdateLayoutMode();
    }

    internal bool IsRestoringKeyboardFocus => _keyboardFocusOnLeave is not null;

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        var state = args.WindowActivationState;
        TitleBarBrand.Opacity = state == WindowActivationState.Deactivated ? 0.6 : 1;
        UpdateKeyboardFocusOnActivation(state);
    }

    private void UpdateKeyboardFocusOnActivation(WindowActivationState state)
    {
        if (state == WindowActivationState.Deactivated)
        {
            var focused = Root.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
            _keyboardFocusOnLeave = focused is Button or PlayerSeekBar && focused.FocusState == FocusState.Keyboard
                ? new(focused) : null;
            return;
        }

        // WinUI may reclassify the element as Pointer or Programmatic after CodeActivated.
        // Restore the input mode only. A mouse activation or a new target wins.
        var saved = _keyboardFocusOnLeave;
        if (state != WindowActivationState.CodeActivated || saved == null)
        {
            _keyboardFocusOnLeave = null;
            return;
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_keyboardFocusOnLeave != saved) return;
            _keyboardFocusOnLeave = null;
            if (!_closing && !_closed && saved.TryGetTarget(out var control) &&
                control.FocusState is FocusState.Pointer or FocusState.Programmatic && Root.XamlRoot is { } root &&
                ReferenceEquals(FocusManager.GetFocusedElement(root), control))
                control.Focus(FocusState.Keyboard);
        });
    }

    internal void ReturnFromAudioPlayer()
    {
        CloseSettingsPage();
        ShowView(ShellView.Home);
        RefreshDashboard();
        if (_audio.CanControl) FocusPlaybackSurface(Dashboard);
    }

    internal void ShowAudio()
    {
        if (_view == ShellView.Audio || _closing || _closed) return;
        if (AudioFrame.Content is null) AudioFrame.Navigate(typeof(AudioPlayerPage));
        CloseSettingsPage();
        ShowView(ShellView.Audio);
        if (AudioFrame.Content is AudioPlayerPage { IsLoaded: true } page) FocusPlaybackSurface(page);
    }

    private void ShowSettings()
    {
        if (_view == ShellView.Settings) return;
        _viewBeforeSettings = _view;
        SettingsFrame.Navigate(typeof(SettingsPage));
        ShowView(ShellView.Settings);
    }

    internal void ReturnFromSettings()
    {
        if (_view != ShellView.Settings) return;
        var target = _viewBeforeSettings;
        ShowView(target);
        CloseSettingsPage();
        if (target == ShellView.Home) RefreshDashboard();
        SettingsButton.Focus(FocusState.Programmatic);
    }

    // Releasing the page unloads its controls, which detach from the audio and video services.
    private void CloseSettingsPage()
    {
        SettingsFrame.Content = null;
        SettingsFrame.BackStack.Clear();
    }

    private UIElement? PageFor(ShellView view) => view switch
    {
        ShellView.Home => Dashboard,
        ShellView.Audio => AudioFrame,
        ShellView.Settings => SettingsFrame,
        _ => null // Video manages its own transitions, including the mini player.
    };

    private void ShowView(ShellView view)
    {
        var previous = _view;
        _view = view;
        // An unfinished entry motion would otherwise restore Visible after we leave.
        if (previous != view && PageFor(previous) is { } leaving)
            MotionHelper.SetVisibleInstant(leaving, false);
        // A 小窗 tile stays over whichever page is showing.
        VideoHost.Visibility = ToVisibility(view == ShellView.Video || _videoMini);
        UpdateHeroVisibility();
        ApplyVideoHostLayout();
        // The player brings its own title bar; the app's returns when it leaves.
        AppTitleBar.Visibility = ToVisibility(view != ShellView.Video);
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var noticeMargin = (Thickness)resources["KoukeiShellNoticeMargin"];
        if (view == ShellView.Video) noticeMargin.Top = (double)resources["KoukeiVideoTitleBarHeight"];
        Notice.Margin = noticeMargin;
        UpdateNowPlayingButton();
        if (previous == view) return;
        RefreshDesktopLyrics();
        if (previous == ShellView.Audio && AudioFrame.Content is AudioPlayerPage page) page.LeaveLyricPanel();
        if (previous == ShellView.Video) RestoreMainTitleBar();
        if (PageFor(view) is { } entering)
            _ = MotionHelper.ShowAsync(entering, MotionPreset.Page, MotionDirection.Down);
    }

    internal bool IsShowingVideo(VideoPlayerView view) =>
        ReferenceEquals(_videoView, view) && (_view == ShellView.Video || _videoMini);

    // Recovery creates a fresh view and session. Only the same queue entry may
    // reclaim the tile, and an explicit open always consumes and ignores it.
    internal (int Width, int Height)? TakeSuspendedMini(PlayerActivationIntent intent)
    {
        var saved = _suspendedMini;
        _suspendedMini = null;
        return saved is { } tile && intent == PlayerActivationIntent.BackgroundContinuation &&
               tile.EntryId == _player.Snapshot.QueueEntryId
            ? (tile.Width, tile.Height) : null;
    }

    internal void ReleaseVideoToDesktop(VideoPlayerView view)
    {
        if (VideoFrame.Child != view || _videoMini || _view != ShellView.Video)
            throw new InvalidOperationException("The full player is no longer attached.");
        ReturnFromVideo();
        VideoFrame.Child = null;
    }

    internal void ShowVideoView(VideoPlayerView view, bool restoreMini)
    {
        if (!restoreMini) CaptureVideoReturnFocus();
        if (!ReferenceEquals(VideoFrame.Child, view))
        {
            VideoFrame.Child = view;
            _videoView = view;
        }

        _videoMini = restoreMini;
        ResetVideoHostMotion();
        if (restoreMini)
        {
            // Leave the current page, its scroll position and its keyboard focus alone.
            AppWindow.Title = _appTitle;
            VideoHost.Visibility = Visibility.Visible;
            ApplyVideoHostLayout();
            VideoHost.UpdateLayout(); // Resolve the tile monitor before choosing HDR output.
            return;
        }
        if (_view == ShellView.Video)
        {
            ApplyVideoHostLayout();
            return;
        }

        _viewBeforeVideo = _view;
        ShowView(ShellView.Video);
    }

    internal void ReturnHomeOnVideoEnd(VideoPlayerView view)
    {
        if (ReferenceEquals(view, _videoView) && _view == ShellView.Video) _viewBeforeVideo = ShellView.Home;
    }

    /// <summary>
    /// Back from the player: return to the page it was opened from and keep the video playing as a
    /// 小窗 tile in the corner. The tile expands again from its own controls or from 当前播放.
    /// </summary>
    internal void MinimizeVideoView(VideoPlayerView view)
    {
        if (!ReferenceEquals(_videoView, view)) return;
        _videoMini = true;
        ReturnFromVideo();
        // The restored title bar moves the tile to the content row. Resolve its
        // new bounds before a resize or monitor check can use full-window height.
        VideoHost.UpdateLayout();
        RestoreVideoReturnFocus();

        _ = MotionHelper.ShowAsync(VideoHost, MotionPreset.Page, MotionDirection.Down);
    }

    private void ReturnFromVideo()
    {
        ShowView(_viewBeforeVideo);
        if (_viewBeforeVideo == ShellView.Home) RefreshDashboard();
    }

    /// <summary>The picture changed shape (or its size arrived late): refit the 小窗 tile.</summary>
    internal void UpdateVideoTileLayout()
    {
        if (_videoMini) ApplyVideoHostLayout();
    }

    /// <summary>
    /// Closing: the whole video layer fades as one piece (the 小窗 tile's shadow, picture and frame
    /// together) while the picture is still attached; the player releases its swap chain afterwards.
    /// </summary>
    internal Task FadeOutVideoAsync(VideoPlayerView view) => ReferenceEquals(_videoView, view)
        ? MotionHelper.HideAsync(VideoHost, MotionPreset.Fast, MotionDirection.None, distance: 0, collapse: false)
        : Task.CompletedTask;

    // The close fade leaves the layer transparent, and the tile's slide-in may still be running when it
    // expands: the next video, or the full player, starts from a settled, fully visible layer.
    private void ResetVideoHostMotion()
    {
        MotionHelper.CancelMotion(VideoHost);
        MotionHelper.SetInstant(VideoHost, 1, System.Numerics.Vector3.Zero);
        VideoHost.IsHitTestVisible = true;
    }

    internal void HideVideoView(VideoPlayerView view, int pixelWidth, int pixelHeight)
    {
        if (!ReferenceEquals(_videoView, view)) return;
        _suspendedMini = _videoMini && _player.HasPendingVideoRecovery && _player.Snapshot.QueueEntryId is Guid entry
            ? (entry, pixelWidth, pixelHeight) : null;
        var restoreFocus = _suspendedMini is null && (_view == ShellView.Video || HasVideoHostFocus());
        VideoFrame.Child = null;
        _videoView = null;
        _videoMini = false;
        ResetVideoHostMotion();
        if (_view == ShellView.Video)
        {
            ReturnFromVideo();
        }
        else
        {
            VideoHost.Visibility = Visibility.Collapsed;
            ApplyVideoHostLayout();
            RestoreMainTitleBar();
        }

        if (restoreFocus) RestoreVideoReturnFocus();
    }

    /// <summary>Gives the caption (drag) area to an element: the app's title bar or the player's.</summary>
    internal void UseTitleBar(UIElement dragRegion)
    {
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        SetTitleBar(dragRegion);
    }

    // Undo what the player set on the shared window: drag region, caption colours, title.
    private void RestoreMainTitleBar()
    {
        UseTitleBar(TitleBarDragRegion);
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonInactiveForegroundColor = null;
        titleBar.ButtonPressedForegroundColor = null;
        titleBar.ButtonPressedBackgroundColor = null;
        AppWindow.Title = _appTitle;
        ApplyCaptionButtonTheme();
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings();

    private string T(string key) => _resources.GetString("PlayerHome_" + key);
    private static Visibility ToVisibility(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    internal void ReportError(Exception error)
    {
        if (error is Koukei.Mpv.StreamException stream)
            error = new InvalidOperationException(T("Network" + stream.Reason));
        // The music page already presents this failure with its own recovery action.
        if (_view == ShellView.Audio && _player.Snapshot.Audio is { Status: AudioPlaybackStatus.Failed } audio &&
            audio.ErrorMessage == error.Message) return;
        var offerOpen = error is FileNotFoundException or InvalidDataException;
        if (!offerOpen && _view == ShellView.Video && VideoPlayerView.ReportPlaybackError(error)) return;
        ShowNotice(error.Message, InfoBarSeverity.Error, offerOpen);
    }

    private void OnMissingTrack(object? sender, TrackSelectionFallbackEventArgs args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closing) ShowNotice(T("TrackUnavailable"), InfoBarSeverity.Warning, false);
        });

    private void ShowNotice(string message, InfoBarSeverity severity, bool offerOpen)
    {
        Notice.ActionButton = offerOpen ? NoticeOpenButton : null;
        using var operation = InfoBarFeedback.Begin(Notice);
        InfoBarFeedback.Show(Notice, null, message, severity);
    }

    private async void WindowClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (_readyToClose) return;
        e.Cancel = true;
        if (_closing) return;
        if (_options.Current.MinimizeOnClose &&
            sender.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Minimized } presenter &&
            !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            presenter.Minimize();
            return;
        }
        await ShutDownPlayerAsync();
    }

    private async Task ShutDownPlayerAsync()
    {
        if (_closing) return;
        _closing = true;
        _networkLifetime.Cancel();
        _systemMedia.TransportChanged -= _desktopShell.Update;
        _desktopShell.Dispose();
        _miniAudio?.Close();
        StopDesktopLyrics();
        SaveWindowBounds();
        SaveLocalQueue();
        _options.Changed -= PreferencesChanged;
        AppWindow.Changed -= ArtworkWindowChanged;
        _musicKeys.Changed -= MusicKeysChanged;
        _artworkLifetime.Cancel();
        await _requests.WaitAsync();
        try
        {
            _player.TrackSelectionFallback -= OnMissingTrack;
            _player.PlaybackQueueChanged -= QueueChanged;
            _player.LocalFilesUnavailable -= OnLocalFilesUnavailable;
            _player.SnapshotChanged -= PlaybackSnapshotChanged;
            _options.Dispose();
            await PlayerShutdown.RunAsync(VideoPlayerView.CloseCurrentAsync, _systemMedia, _power, _audio,
                () => _player.StopAllAsync(), () => _player.FlushPlaybackProgressAsync(), App.CloseAsync);
        }
        catch (Exception ex) { App.WriteStartupDiagnostic("Player shutdown failed.", ex); }
        finally
        {
            _player.ClearStreamSubtitles();
            _requests.Release();
            _closed = _readyToClose = true;
            DispatcherQueue.TryEnqueue(Close);
        }
    }
}
