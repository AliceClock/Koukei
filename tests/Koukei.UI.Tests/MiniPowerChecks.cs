using System;
using System.IO;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.Video;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    // Exercise the real view teardown and reattachment without suspending Windows.
    internal async Task VerifyMiniPowerRecoveryAsync()
    {
        await UntilAsync(() => Root.XamlRoot != null && Root.ActualWidth > 0, "shell ready");
        await SetTestSizeAsync(1280, 800);
        var file = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!,
            "hdr-recovery.mkv");
        try
        {
            await PlayLocalAsync(new[] { file });
            await UntilAsync(() => _videoView is { VideoAspectRatio: > 0 } &&
                _player.Snapshot.Video is { IsSeekable: true, Position: > .3 }, "playing PQ video");
            var entry = _player.Snapshot.QueueEntryId!.Value;
            await _videoView!.MinimizeForPowerTestAsync();
            SetMiniVideoCorner(MiniVideoCorner.BottomLeft);
            SetMiniVideoSize(416);
            await UntilAsync(() => _videoMini && _view == ShellView.Home && _videoView is { MiniPowerReady: true },
                "live mini on home");
            Check(SettingsButton.Focus(FocusState.Keyboard), "home keyboard focus");
            await RecoverTileAsync(ShellView.Home, SettingsButton, paused: false);

            await _player.SetPausedAsync(true, _player.Snapshot.SessionId);
            await UntilAsync(() => _player.Snapshot.Video?.IsPaused == true, "paused tile");
            ShowSettings();
            await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings open");
            var page = (Pages.SettingsPage)SettingsFrame.Content;
            await page.VisitAsync("InputPage");
            var back = FindChild<Button>(page, "BackButton")!;
            var scroll = FindChild<ScrollViewer>(page, "SettingsScroll")!;
            await UntilAsync(() => scroll.ScrollableHeight > 160, "settings can scroll");
            Check(back.Focus(FocusState.Keyboard), "settings keyboard focus");
            scroll.ChangeView(null, 160, null, true);
            await UntilAsync(() => scroll.VerticalOffset > 100, "settings scrolled");
            var offset = scroll.VerticalOffset;
            SetMiniVideoCorner(MiniVideoCorner.TopRight);
            await RecoverTileAsync(ShellView.Settings, back, paused: true);
            Check(ReferenceEquals(page, SettingsFrame.Content) && Math.Abs(offset - scroll.VerticalOffset) < 1,
                "settings page and scroll position retained under the restored tile");
            await CaptureShellAsync("hdr-mini-recovered");

            // A real user activation of the same queue entry wins over pending recovery.
            ReturnFromSettings();
            await _player.SuspendAsync();
            await _player.PlayQueueItemAsync(entry);
            await _player.ResumeAsync();
            Check(_view == ShellView.Video && !_videoMini && _videoView is not null && _suspendedMini is null,
                "explicit open supersedes the pending tile");
            await _videoView!.MinimizeForPowerTestAsync();
            await VideoPlayerView.CloseCurrentAsync();
            Check(_view == ShellView.Home && _videoView is null && !_videoMini && _suspendedMini is null,
                "ordinary close leaves no suspended tile");
        }
        finally { await _player.StopAllAsync(); }
    }

    private async Task RecoverTileAsync(ShellView page, Control focus, bool paused)
    {
        var before = _player.Snapshot;
        var position = before.Video!.Position;
        var bounds = _miniVideoBounds;
        var corner = _miniVideoCorner;
        App.WriteStartupDiagnostic($"Before suspend {page} {corner} {bounds} focus={(FocusManager.GetFocusedElement(Root.XamlRoot) as FrameworkElement)?.Name}");
        await _player.SuspendAsync();
        Check(_player.HasPendingVideoRecovery && _videoView is null && !_videoMini &&
            _suspendedMini?.EntryId == before.QueueEntryId && _view == page, "suspend releases only the video surface");
        await _player.ResumeAsync();
        await UntilAsync(() => _videoMini && _videoView is { MiniPowerReady: true } &&
            _player.Snapshot.Video?.IsPaused == paused, "PQ mini surface rebound after recovery");
        if (!paused) await UntilAsync(() => _player.Snapshot.Video?.Position > position + .2, "mini resumes playback");
        await Task.Delay(300);
        var after = _player.Snapshot;
        Check(after.QueueEntryId == before.QueueEntryId && after.SessionId != before.SessionId &&
            after.Video is { } video && video.IsPaused == paused &&
            Math.Abs(video.Position - position) < (paused ? .12 : 2), "tile position and pause state restored");
        App.WriteStartupDiagnostic($"After resume {_view} {_miniVideoCorner} {_miniVideoBounds} title={AppTitleBar.Visibility} notice={Notice.IsOpen} focus={(FocusManager.GetFocusedElement(Root.XamlRoot) as FrameworkElement)?.Name}");
        Check(_view == page && AppTitleBar.Visibility == Visibility.Visible &&
            ReferenceEquals(focus, FocusManager.GetFocusedElement(Root.XamlRoot)) &&
            _miniVideoCorner == corner && _miniVideoBounds == bounds && !Notice.IsOpen,
            $"recovered {page} retains keyboard focus, corner and bounds {bounds}");
        await _videoView!.VerifyPhysicalOutputAsync(after.SessionId, paused);
    }
}

public sealed partial class VideoPlayerView
{
    internal Task MinimizeForPowerTestAsync() => EnterMiniModeAsync();

    internal bool MiniPowerReady => _isMiniMode && _isAttached && _foregroundActivationCancellation is null &&
        !PlaybackErrorBar.IsOpen && _reportedDisplay is { } display &&
        _player is IVideoColorOutput { ColorStatus: { Source: VideoTransfer.Pq } status } &&
        (!status.Hdr10 || display.HdrEnabled) && IsCurrentVideoOutput(_boundVideoOutput) &&
        ElementCompositionPreview.GetElementChildVisual(MiniVideoSurface) is
            SpriteVisual { Clip: RectangleClip, Brush: CompositionSurfaceBrush { Surface: not null } };
}
