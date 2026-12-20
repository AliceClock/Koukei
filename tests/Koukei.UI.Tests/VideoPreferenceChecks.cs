using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.Video;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Windows.Foundation;
using Windows.System;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI
{
    public sealed partial class MainWindow
    {
        internal async Task VerifyVideoPreferencesAsync()
        {
            await UntilAsync(() => Root.ActualWidth > 0, "root ready");
            await SetTestSizeAsync(1280, 800);
            ShowSettings();
            await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings ready");
            await ((Pages.SettingsPage)SettingsFrame.Content).CheckVideoPreferencesAsync(this);
            ReturnFromSettings();
            await SetTestSizeAsync(1280, 800);
            var file = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "hdr-recovery.mkv");
            await PlayLocalAsync(new[] { file });
            try
            {
                await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, IsPaused: true }, "open paused");
                await _player.SeekAbsoluteAsync(12, _player.Snapshot.SessionId);
                await UntilAsync(() => _player.Snapshot.Video is { IsPaused: true, Position: > 11.9 and < 12.1 }, "create local bookmark");
                for (int pass = 1; pass <= 2; pass++)
                {
                    await VideoPlayerView.CloseCurrentAsync();
                    await _player.FlushPlaybackProgressAsync();
                    var saved = TimeSpan.FromTicks(_history.ReadRecent().Single(r => r.Path == file).PositionTicks ?? 0);
                    Check(Math.Abs(saved.TotalSeconds - 12) < .1, $"paused reopen {pass} keeps 12s bookmark, saved={saved.TotalSeconds:0.000}");
                    await PlayLocalAsync(new[] { file });
                    await UntilAsync(() => _videoView != null && _player.Snapshot.Video is
                        { IsPaused: true, Position: > 8.9 and < 9.1 }, "reopen on 9s frame");
                }
                await _videoView!.CheckVideoInteractionAsync();
                await UntilAsync(() => _videoMini && _view == ShellView.Home, "return home at end of final video", 8000);
                Check(_videoMini, "end action returns to home with the video in its tile");
                await VideoPlayerView.CloseCurrentAsync();
                await _options.UpdateAsync(o => o with { VideoBehavior = new() { EndAction = VideoEndAction.Close } });
                await PlayLocalAsync(new[] { file });
                await UntilAsync(() => _videoView != null && _player.Snapshot.Video is
                    { IsSeekable: true, Status: VideoPlaybackStatus.Playing, Duration: > 1 }, "auto play on open");
                await _videoView!.SeekNearEndAsync();
                await UntilAsync(() => _videoView == null && !_videoMini, "close video at end", 8000);
                Check(_view == ShellView.Home, "close final video without keeping a tile");
            }
            finally { await VideoPlayerView.CloseCurrentAsync(); }
        }
    }

    public sealed partial class VideoPlayerView
    {
        internal Task SeekNearEndAsync() => JumpAsync(_playbackState.Duration - .8, expected: _player.SessionId);

        internal async Task CheckVideoInteractionAsync()
        {
            await UntilAsync(() => _playbackState.IsPaused && CanSeekCurrentMedia(), "paused controls attached");
            Check(GetPreviewSession() == null && _previewSession == null, "disabled thumbnails skip decoder creation");
            var session = _player.SessionId;
            void Click(NativeMpvMouseInputKind down, NativeMpvMouseInputKind up)
            {
                SurfaceButtonDown(new(down, 120, 130, 0));
                SurfaceButtonUp(new(up, 120, 130, 0));
            }
            bool Playing() => _playbackState.Status == VideoPlaybackStatus.Playing;
            var mute = _playbackState.IsMuted;
            Click(NativeMpvMouseInputKind.LeftDown, NativeMpvMouseInputKind.LeftUp);
            await UntilAsync(() => _playbackState.IsMuted != mute, "custom click toggles mute");
            Click(NativeMpvMouseInputKind.MiddleDown, NativeMpvMouseInputKind.MiddleUp);
            await UntilAsync(() => _playbackState.IsMuted == mute, "middle click restores mute");
            SurfaceWheel(120, VirtualKeyModifiers.Control);
            await UntilAsync(() => ((MpvVideoPlaybackService)_player).Transform.Zoom == .1, "control wheel zoom");
            SurfaceWheel(-120, VirtualKeyModifiers.Control);
            var volume = _playbackState.Volume;
            SurfaceWheel(-60, VirtualKeyModifiers.None);
            Check(_pendingVideoVolume == null, "partial wheel detent waits");
            SurfaceWheel(-60, VirtualKeyModifiers.None);
            await UntilAsync(() => Math.Abs(_playbackState.Volume - (volume - 2)) < .1, "wheel volume step");
            VolumeFlyout.Hide();
            Check(!CanAutoHidePlayerChrome && Interaction.HideDelayMs == 0, "never hide preference");
            var seekTarget = _playbackState.Position + GetAdaptiveSeekSeconds(_playbackState.Duration);
            SurfaceWheel(120, VirtualKeyModifiers.Shift);
            await UntilAsync(() => _playbackState.Position >= seekTarget - .1,
                "shift wheel seek");
            var presenter = (OverlappedPresenter)AppWindow.Presenter;
            presenter.Minimize();
            await UntilAsync(() => _wasMinimized, "minimize paused video");
            presenter.Restore(false);
            await UntilAsync(() => !_wasMinimized, "restore paused video");
            await Task.Delay(400);
            Check(_playbackState.IsPaused, "manual pause stays paused after restore");
            await _playbackCoordinator.SetPausedAsync(false, session);
            await UntilAsync(Playing, "resume for drag");
            PlaybackSeekBar_SeekStarted(PlaybackSeekBar, EventArgs.Empty);
            await UntilAsync(() => _playbackState.IsPaused, "drag pauses");
            await CommitSeekBarValueAsync(8.25);
            await UntilAsync(() => Playing() && _playbackState.Position >= 8.2, "commit resumes from seek target");
            PlaybackSeekBar_SeekStarted(PlaybackSeekBar, EventArgs.Empty);
            await UntilAsync(() => _playbackState.IsPaused, "second drag pauses");
            PlaybackSeekBar_SeekCanceled(PlaybackSeekBar, EventArgs.Empty);
            await UntilAsync(Playing, "cancel resumes");
            presenter.Minimize();
            await UntilAsync(() => _wasMinimized && _playbackState.IsPaused, "minimize auto pause");
            presenter.Restore(false);
            await UntilAsync(Playing, "restore resumes only automatic pause");
            Check(Playing(), "only a window pause resumes on restore");
            PlaybackSeekBar_SeekStarted(PlaybackSeekBar, EventArgs.Empty);
            await UntilAsync(() => _playbackState.IsPaused, "drag before lock");
            SessionLocked(session);
            PlaybackSeekBar_SeekCanceled(PlaybackSeekBar, EventArgs.Empty);
            await Task.Delay(300);
            Check(_playbackState.IsPaused, "simulated lock cancels pending drag resume");
            await _playbackCoordinator.SetPausedAsync(false, session);
            await UntilAsync(Playing, "play after simulated lock");
            await Host._options.UpdateAsync(o => o with { VideoBehavior = o.VideoBehavior with { PauseOnLock = false, PauseOnDeviceLoss = false },
                VideoInteraction = o.VideoInteraction with { Click = VideoClickAction.Mute, DoubleClick = VideoClickAction.PlayPause } });
            SessionLocked(session);
            var video = (MpvVideoPlaybackService)_player;
            _activeEndpoint = "test-headphones";
            await ApplyVideoEndpointsAsync(video, session, new[] { new AudioOutputDevice("test-speakers", "Speakers", true) });
            await Task.Delay(250);
            Check(Playing() && _activeEndpoint == "test-speakers", "simulated device change follows default and lock pause opt-out");
            await Host._options.UpdateAsync(o => o with { VideoBehavior = o.VideoBehavior with { PauseOnDeviceLoss = true } });
            await ApplyVideoEndpointsAsync(video, session, new[] { new AudioOutputDevice("test-headphones", "Headphones", true) });
            await UntilAsync(() => _playbackState.IsPaused, "simulated endpoint loss pauses");
            var before = _playbackState.IsMuted;
            Click(NativeMpvMouseInputKind.LeftDown, NativeMpvMouseInputKind.LeftUp);
            Click(NativeMpvMouseInputKind.LeftDown, NativeMpvMouseInputKind.LeftUp);
            await UntilAsync(Playing, "custom double click resumes");
            await Task.Delay((int)GetDoubleClickTime() + 80);
            Check(Playing() && _playbackState.IsMuted == before, "double click suppresses pending single click");
            Check(_player.SessionId == session, "same playback session throughout");
            await SeekNearEndAsync();
        }
    }
}

namespace Koukei.UI.Pages
{
    public sealed partial class SettingsPage
    {
        internal async Task CheckVideoPreferencesAsync(MainWindow host)
        {
            await VisitAsync("InputPage");
            Check(!PrefResumeOnRestore.IsEnabled && PrefResumeRewind.SelectedIndex == 2, "history and minimize defaults");
            VideoMouseSection.IsExpanded = true;
            await Task.Delay(320);
            VideoMouseSection.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            await Task.Delay(400);
            Check(PrefClick.Items.Count == 4 && PrefWheel.Items.Count == 4 &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(PrefClick)), "localized mouse commands");
            await host.CaptureShellAsync("video-mouse", VideoMouseSection);
            PrefClick.SelectedIndex = 2;
            await VisitAsync("PlaybackPage");
            PrefResumeVideo.IsOn = false;
            await UntilAsync(() => !PrefResumeRewind.IsEnabled, "rewind disabled with video resume");
            PrefResumeVideo.IsOn = true;
            await UntilAsync(() => PrefResumeRewind.IsEnabled, "rewind enabled again");
            await VisitAsync("VideoPage");
            VideoTransportSection.IsExpanded = true;
            PrefPreview.SelectedIndex = 0;
            await UntilAsync(() => _store.Current.VideoInteraction is { Click: VideoClickAction.Mute, Preview: false }, "persist input preferences");
            await VisitAsync("InputPage");
            await ResetGroupAsync("Mouse");
            Check(_store.Current.VideoInteraction is { Click: VideoClickAction.PlayPause, Preview: false },
                "reset mouse leaves timeline options intact");
            await VisitAsync("VideoPage");
            await ResetGroupAsync("Video");
            Check(_store.Current.VideoBehavior == new VideoBehaviorOptions() &&
                _store.Current.VideoInteraction == new VideoInteractionOptions(), "reset video preferences");
            await VisitAsync("InputPage");
            PrefClick.SelectedIndex = 2;
            PrefDoubleClick.SelectedIndex = 3;
            PrefVolumeStep.SelectedIndex = 1;
            VideoMouseSection.IsExpanded = false;
            await VisitAsync("VideoPage");
            VideoOpeningSection.IsExpanded = true;
            PrefStartPaused.SelectedIndex = 1;
            PrefEndAction.SelectedIndex = 1;
            VideoOpeningSection.IsExpanded = false;
            PrefPauseWhileSeeking.SelectedIndex = 1;
            PrefPreview.SelectedIndex = 0;
            PrefHideDelayMs.SelectedIndex = 5;
            VideoWindowSection.IsExpanded = true;
            await UntilAsync(() => PrefPauseOnMinimize.IsLoaded && PrefPauseOnMinimize.ActualWidth > 0,
                "pause setting visible");
            var file = Path.Combine(DataLocationHelper.UserDataLocation, "player-preferences.json");
            using (File.OpenRead(file))
            {
                PrefPauseOnMinimize.SelectedIndex = 1;
                await Task.Delay(45);
                Check(!Notice.IsOpen && !_store.Current.VideoBehavior.PauseOnMinimize,
                    "busy preference file leaves UI responsive and value uncommitted");
            }
            await UntilAsync(() => PrefResumeOnRestore.IsEnabled || Notice.IsOpen, "resume is available after enabling pause");
            Check(PrefResumeOnRestore.IsEnabled && !Notice.IsOpen, "minimize preference saved after lock release");
            using (File.OpenRead(file))
            {
                PrefResumeOnRestore.SelectedIndex = 1;
                await UntilAsync(() => Notice.IsOpen, "persistent file lock reports a save error");
                Check(PrefResumeOnRestore.SelectedIndex == 0 && !_store.Current.VideoBehavior.ResumeOnRestore &&
                    NoticeErrorText.Text.Length > 0 && !File.Exists(file + ".tmp"), "failed save rolls back control and cleans staging file");
            }
            NoticeRetry_Click(NoticeRetryButton, null!);
            await UntilAsync(() => !Notice.IsOpen && PrefResumeOnRestore.SelectedIndex == 1, "retry commits original selection");
            using (var reopened = new Services.PlayerOptionStore(DataLocationHelper.UserDataLocation))
                Check(reopened.Current.VideoBehavior is { PauseOnMinimize: true, ResumeOnRestore: true },
                    "both changes survive reload after file contention");
            await UntilAsync(() => _store.Current.VideoBehavior is { StartPaused: true, EndAction: VideoEndAction.Home,
                    PauseOnMinimize: true, ResumeOnRestore: true } &&
                _store.Current.VideoInteraction is { VolumeStep: 2, PauseWhileSeeking: true, HideDelayMs: 0,
                    Preview: false, Click: VideoClickAction.Mute, DoubleClick: VideoClickAction.None }, "apply behavior and input");
            VideoWindowSection.IsExpanded = false;
            await Task.Delay(340);
            foreach (var (width, height) in new[] { (1920, 1080), (1280, 620), (760, 620) })
            {
                await host.SetTestSizeAsync(width, height);
                VideoTransportSection.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
                await Task.Delay(320);
                Check(PrefPauseWhileSeeking.ActualWidth > 0 &&
                    PrefPauseWhileSeeking.TransformToVisual(this).TransformPoint(new Point(PrefPauseWhileSeeking.ActualWidth, 0)).X <= ActualWidth,
                    $"timeline preferences fit {width} x {height}");
            }
            await host.CaptureShellAsync("video-transport-options", VideoTransportSection);
            VideoTransportSection.IsExpanded = false;
            VideoWindowSection.IsExpanded = true;
            await host.SetTestSizeAsync(480, 520);
            VideoWindowSection.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            await Task.Delay(420);
            foreach (var control in new[] { PrefPauseOnMinimize, PrefResumeOnRestore, PrefPauseOnLock, PrefMinimizeOnDisplayLoss, PrefPauseOnDeviceLoss })
                Check(control.ActualWidth > 0 && control.TransformToVisual(this).TransformPoint(new Point(control.ActualWidth, 0)).X <= ActualWidth,
                    "narrow settings fit " + control.Name);
            await host.CaptureShellAsync("video-window-narrow", VideoWindowSection);
            VideoWindowSection.IsExpanded = false;
            VideoOpeningSection.IsExpanded = true;
            await Task.Delay(350);
            var choices = new[] { PrefStartPaused, PrefResumeRewind, PrefEndAction };
            foreach (var box in choices) box.FontSize *= 1.5;
            VideoOpeningSection.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            await Task.Delay(300);
            foreach (var box in choices)
                Check(box.ActualWidth > 0 && box.TransformToVisual(this).TransformPoint(new Point(box.ActualWidth, 0)).X <= ActualWidth,
                    "local 150% narrow selection fits " + box.Name);
            await host.CaptureShellAsync("video-opening-150", VideoOpeningSection);
            foreach (var box in choices) box.ClearValue(Microsoft.UI.Xaml.Controls.Control.FontSizeProperty);
        }
    }
}
