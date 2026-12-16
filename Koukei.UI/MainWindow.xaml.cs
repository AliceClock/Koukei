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
    private readonly PlaybackCoordinator _player;
    private readonly PlaybackExchange _exchange;
    private readonly PlayerHistory _history;
    private readonly AudioPlayerSession _audio;
    private readonly IVideoThumbnailService _thumbnails;
    private readonly IAudioMetadataService _audioMetadata;
    private readonly SystemMediaSession _systemMedia;
    private readonly PlaybackPowerSession _power;
    internal readonly PlayerOptionStore _options = App.Services.GetRequiredService<PlayerOptionStore>();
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
        _systemMedia = new SystemMediaSession(WindowNative.GetWindowHandle(this), DispatcherQueue, _player, _audio);
        _power = new PlaybackPowerSession(DispatcherQueue, _player, _audio);
        RestoreWindowBounds();
        _options.Changed += PreferencesChanged;
        _options.SaveFailed += error => DispatcherQueue.TryEnqueue(() => ReportError(error));
        _player.TrackSelectionFallback += OnMissingTrack;
        _player.PlaybackQueueChanged += QueueChanged;
        _player.SnapshotChanged += PlaybackSnapshotChanged;
        AppWindow.Closing += WindowClosing;
        Activated += (_, args) => TitleBarBrand.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.6 : 1;
        _layoutReady = true;
        RefreshDashboard();
        UpdateLayoutMode();
    }

    internal void ReturnFromAudioPlayer()
    {
        CloseSettingsPage();
        ShowView(ShellView.Home);
        RefreshDashboard();
    }

    internal void ShowAudio()
    {
        if (_view == ShellView.Audio || _closing || _closed) return;
        if (AudioFrame.Content is null) AudioFrame.Navigate(typeof(AudioPlayerPage));
        CloseSettingsPage();
        ShowView(ShellView.Audio);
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

    private void ShowView(ShellView view)
    {
        var previous = _view;
        _view = view;
        Dashboard.Visibility = ToVisibility(view == ShellView.Home);
        AudioFrame.Visibility = ToVisibility(view == ShellView.Audio);
        SettingsFrame.Visibility = ToVisibility(view == ShellView.Settings);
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
        if (previous == ShellView.Video) RestoreMainTitleBar();
        if (view == ShellView.Video) return; // the player fades itself in
        UIElement entering = view switch
        {
            ShellView.Audio => AudioFrame,
            ShellView.Settings => SettingsFrame,
            _ => Dashboard
        };
        _ = MotionHelper.ShowAsync(entering, MotionPreset.Page, MotionDirection.Down);
    }

    internal bool IsShowingVideo(VideoPlayerView view) =>
        ReferenceEquals(_videoView, view) && (_view == ShellView.Video || _videoMini);

    /// <summary>
    /// Video plays in this window: the player view covers it, title bar included, and returns to
    /// the previous view (home, music or settings) when playback closes.
    /// </summary>
    internal void ShowVideoView(VideoPlayerView view)
    {
        CaptureVideoReturnFocus();
        if (!ReferenceEquals(_videoView, view))
        {
            VideoFrame.Child = view;
            _videoView = view;
        }

        _videoMini = false;
        ResetVideoHostMotion();
        if (_view == ShellView.Video)
        {
            ApplyVideoHostLayout();
            return;
        }

        _viewBeforeVideo = _view;
        ShowView(ShellView.Video);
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

    internal void HideVideoView(VideoPlayerView view)
    {
        if (!ReferenceEquals(_videoView, view)) return;
        var restoreFocus = _view == ShellView.Video || HasVideoHostFocus();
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
        _closing = true;
        SaveWindowBounds();
        SaveLocalQueue();
        _options.Changed -= PreferencesChanged;
        _artworkLifetime.Cancel();
        await _requests.WaitAsync();
        try
        {
            _player.TrackSelectionFallback -= OnMissingTrack;
            _player.PlaybackQueueChanged -= QueueChanged;
            _player.SnapshotChanged -= PlaybackSnapshotChanged;
            _options.Dispose();
            await PlayerShutdown.RunAsync(VideoPlayerView.CloseCurrentAsync, _systemMedia, _power, _audio,
                () => _player.StopAllAsync(), () => _player.FlushPlaybackProgressAsync(), App.CloseAsync);
        }
        catch (Exception ex) { App.WriteStartupDiagnostic("Player shutdown failed.", ex); }
        finally
        {
            _requests.Release();
            _closed = _readyToClose = true;
            DispatcherQueue.TryEnqueue(Close);
        }
    }
}
