using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    internal async Task VerifyPreviewAsync()
    {
        var file = Environment.GetEnvironmentVariable("KOUKEI_TEST_PREVIEW_VIDEO") ??
            Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "seek-resume.mkv");
        await PlayLocalAsync(new[] { file });
        try
        {
            await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, Duration: > 21 }, "preview ready", 10000);
            var view = _videoView!;
            await view.VerifyPreviewAsync(this);
            var poster = PlayerArtworkCache.GetPath(file, _posterMapping.CacheKey);
            Check(Directory.EnumerateFiles(Path.GetDirectoryName(poster)!, "*.jpg").All(path => path == poster),
                "no seek JPEG files in the isolated thumbnail cache");
            var next = Environment.GetEnvironmentVariable("KOUKEI_SMOKE_SECOND_VIDEO")!;
            await PlayLocalAsync(new[] { next });
            await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { IsSeekable: true, Duration: < 10 },
                "replacement clip", 10000);
            await _videoView!.VerifyReplacementPreviewAsync();
        }
        finally { await VideoPlayerView.CloseCurrentAsync(); }
    }
}

public sealed partial class VideoPlayerView
{
    internal async Task VerifyPreviewAsync(MainWindow window)
    {
        await UntilAsync(() => _currentVideoPixelWidth > 0 && _swapChainReference != null &&
            PlaybackSeekBar.ActualWidth > 0 && CanSeekCurrentMedia(), "video dimensions");
        await UntilAsync(() => _playbackState.Position > .1 && !_playbackState.IsPaused, "main timeline advancing");
        using var lease = _swapChainReference!.AcquireLease();
        var trace = Environment.GetEnvironmentVariable("KOUKEI_FRAME_TRACE") == "Watch"
            ? VideoFrameTrace.RunAsync(window, (MpvVideoPlaybackService)_player, lease) : Task.CompletedTask;
        try { await ExercisePreviewAsync(window); }
        finally { await trace; }

        await UntilAsync(() => !_isPlayerChromeVisible && !ControlBar.IsHitTestVisible, "auto-hide during playback", 4500);
        Check(!_playbackState.IsPaused, "idle video continues playing with controls hidden");
        SetPlayerChromeVisible(true);
        await _player.SetPausedAsync(true);
        var paused = await _player.GetPlaybackStateAsync();
        ResetSeekPreviewSession();
        WarmSeekPreview(new(PlaybackSeekBar.ActualWidth / 2, -5));
        Check(_previewWarmup != null && SeekPreviewPopup.Visibility == Visibility.Collapsed, "prewarm without opening popup");
        await _previewWarmup!;
        var mid = _playbackState.Duration / 2;
        PlaybackSeekBar_PreviewRequested(PlaybackSeekBar, new(mid, PlaybackSeekBar.ActualWidth / 2));
        await UntilAsync(() => _displayedPreview?.Matches(mid) == true, "paused preview");
        var still = await _player.GetPlaybackStateAsync();
        Check(still.IsPaused && Math.Abs(still.Position - paused.Position) < .001, "paused video does not advance");

        PlaybackSeekBar_SeekStarted(PlaybackSeekBar, EventArgs.Empty);
        await CommitSeekBarValueAsync(8.250);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 8.250) < .1, "release commits seek");
        Check(_playbackState.IsPaused, "release preserves paused state");
        if (Environment.GetEnvironmentVariable("KOUKEI_TEST_PREVIEW_VIDEO") == null)
        {
            HideSeekPreview();
            await CheckVideoToolsAsync(window);
        }

        PlaybackSeekBar.PreviewAtFraction(.9);
        Check(Math.Abs(_previewTarget - .9 * _playbackState.Duration) < .001, "real timeline mapping");
        await EnterMiniModeAsync();
        await Task.Delay(250);
        Check(_isMiniMode && SeekPreviewPopup.Visibility == Visibility.Collapsed && _displayedPreview == null,
            "mini mode discards pending preview");
        if (_loopB.HasValue)
        {
            var bracket = FindChild<Border>(MiniSeekBar, "LoopBracket")!;
            Check(bracket.Visibility == Visibility.Visible && bracket.ActualWidth >= 8 &&
                MiniLoopCancelItem.Visibility == Visibility.Visible &&
                AutomationProperties.GetItemStatus(MiniSeekBar) == AutomationProperties.GetItemStatus(PlaybackSeekBar),
                "mini player keeps loop, accessible status and cancel action");
            await window.CaptureShellAsync("loop-mini", MiniBottomChrome);
            Loop_Click(MiniLoopCancelItem, null!);
            await UntilAsync(() => _loopA == null && bracket.Visibility == Visibility.Collapsed, "mini cancels range");
            await SetLoopAsync(1.25, 3.75);
        }
        AttachToHost();
        await Task.Delay(200);
        PlaybackSeekBar.PreviewAtFraction(.2);
    }

    private async Task CheckVideoToolsAsync(MainWindow window)
    {
        var session = _player.SessionId;
        var tools = (IVideoTools)_player;
        var track = (await _player.GetTracksAsync()).Single(t => t.Type == VideoTrackType.Subtitle);
        await _playbackCoordinator.ChooseTrackAsync(session, VideoTrackType.Subtitle, track, null);
        var sidecar = Path.Combine(Path.GetDirectoryName(_currentMediaPath)!, "captions.srt");
        await _playbackCoordinator.ConfigureSubtitlesAsync(session, new(track.Id, null, 0, .15, 5), sidecar);
        await JumpAsync(1.0);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 1) < .06, "seek with dual subtitles");
        var prefs = new Services.VideoPreferenceStore().Read(_currentMediaPath!);
        Check(prefs.SecondaryPath == sidecar && prefs.SecondaryDelay == .15 && prefs.SecondaryPosition == 5,
            "per-video subtitle pair persisted on disk");
        var output = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!;
        await tools.SavePictureAsync(session, false, Path.Combine(output, "frame-clean.png"));
        await tools.SavePictureAsync(session, true, Path.Combine(output, "frame-dual.png"));
        PrepareVideoTools();
        Check(UndoJumpItem.IsEnabled, "undo enabled after manual seek");
        UndoJump_Click(UndoJumpItem, null!);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 8.25) < .1, "undo returns to the pre-seek position");

        await window.SetTestSizeAsync(1280, 800);
        SetPlayerChromeVisible(true);
        Transcript_Click(PlayerMoreButton, null!);
        await UntilAsync(() => TranscriptFlyout.IsOpen && _activeLine >= 0, "transcript follows playhead");
        Check(TranscriptCopy.IsEnabled && TranscriptRepeat.IsEnabled && _lines[_activeLine].Text == "Cue 3",
            "transcript shows current subtitle");
        Check(!string.IsNullOrWhiteSpace(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(TranscriptRepeat)),
            "transcript loop has an accessible name");
        await Task.Delay(320);
        await window.CaptureShellAsync("transcript", TranscriptPanel);
        TranscriptSearch.Text = "Cue 2";
        await UntilAsync(() => _filteredLines.Length == 1 && _filteredLines[0].Text == "Cue 2", "transcript search");
        Check(_activeLine == -1 && !TranscriptRepeat.IsEnabled && !TranscriptCopy.IsEnabled, "filtered out line has no stale actions");
        TranscriptSearch.Text = "";
        await UntilAsync(() => _filteredLines.Length == _lines.Length && _activeLine == 2, "reset transcript search");
        TranscriptAction_Click(TranscriptPrevious, null!);
        await UntilAsync(() => _activeLine == 1, "previous subtitle");
        TranscriptAction_Click(TranscriptNext, null!);
        await UntilAsync(() => _activeLine == 2, "next subtitle");
        TranscriptAction_Click(TranscriptRepeat, null!);
        await UntilAsync(() => RepeatingLine, "single line A-B loop");
        Check(_loopA == 6 && _loopB > _loopA && FindChild<Border>(PlaybackSeekBar, "LoopBracket")?.Visibility == Visibility.Visible,
            "single line loop marks current cue bounds");
        TranscriptAction_Click(TranscriptRepeat, null!);
        await UntilAsync(() => _loopA == null && _loopB == null, "cancel single line loop");
        TranscriptTrack.SelectedIndex = 1;
        await UntilAsync(() => _lines.Length == 1 && _lines[0].Text == "Synthetic caption", "secondary transcript");
        Check(FormatSrt(_lines).Contains("00:00:00,150 --> 00:00:01,650"), "export uses adjusted timestamps");
        TranscriptFlyout.Hide();
        await UntilAsync(() => _transcriptSession == Guid.Empty, "close transcript");
        await window.SetTestSizeAsync(480, 520);
        SetPlayerChromeVisible(true);
        Transcript_Click(PlayerMoreButton, null!);
        await UntilAsync(() => _lines.Length > 0 && TranscriptList.ActualHeight > 0, "compact transcript");
        await Task.Delay(320);
        await window.CaptureShellAsync("compact-transcript", TranscriptPanel);
        Check(TranscriptPanel.ActualWidth <= RootPanel.ActualWidth && TranscriptPanel.ActualHeight <= RootPanel.ActualHeight,
            "transcript fits compact viewport");
        TranscriptFlyout.Hide();
        await UntilAsync(() => _transcriptSession == Guid.Empty, "dismiss compact transcript");
        await window.SetTestSizeAsync(1280, 800);
        await CheckLoopToolsAsync(window);
        var picture = await tools.CapturePictureAsync(session, true);
        var codecs = PictureEncoders();
        App.WriteStartupDiagnostic("Screenshot formats " + string.Join(", ", codecs.Keys));
        foreach (var codec in codecs)
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await EncodePictureAsync(picture, codec.Value, stream);
            var decoded = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            Check(decoded.PixelWidth == picture.Width && decoded.PixelHeight == picture.Height,
                "screenshot bitmap round trip " + codec.Key);
        }
        Check(_playbackState.IsPaused && _player.SessionId == session, "video tools preserve paused session");
    }

    private async Task CheckLoopToolsAsync(MainWindow window)
    {
        await JumpAsync(2.25);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 2.25) < .05, "loop start seek");
        await ExecuteShortcutAsync(ShortcutAction.LoopStart);
        var bracket = FindChild<Border>(PlaybackSeekBar, "LoopBracket")!;
        PrepareVideoTools();
        Check(_loopA != null && _loopB == null && !LoopEndItem.IsEnabled && LoopCancelItem.IsEnabled &&
            bracket.Visibility == Visibility.Visible && bracket.BorderThickness.Right == 0 && !bracket.IsHitTestVisible,
            "A only shows a noninteractive start marker");
        await ExecuteShortcutAsync(ShortcutAction.LoopEnd);
        Check(_loopB == null, "B must be later than A");
        await JumpAsync(15.75);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 15.75) < .05, "loop end seek");
        await ExecuteShortcutAsync(ShortcutAction.LoopEnd);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 2.25) < .05, "marking B seeks to A");
        PrepareVideoTools();
        var status = AutomationProperties.GetItemStatus(PlaybackSeekBar);
        Check(_playbackState.IsPaused && _loopB > _loopA && bracket.BorderThickness.Right > 0 &&
            status.Contains(PreciseTime(_loopA!.Value)) && status.Contains(PreciseTime(_loopB!.Value)),
            "shortcut loop preserves pause and describes both endpoints");
        SetPlayerChromeVisible(true);
        await Task.Delay(250);
        var wide = bracket.ActualWidth;
        Check(wide > 100, "wide loop range visible");
        await window.CaptureShellAsync("loop-wide", ControlBar);
        await window.SetTestSizeAsync(480, 520);
        await UntilAsync(() => bracket.ActualWidth > 0 && bracket.ActualWidth < wide, "loop range resizes");
        await window.CaptureShellAsync("loop-compact", ControlBar);

        var start = new TextBox { Text = "0:03.125" };
        var end = new TextBox();
        var dialog = CreateTimeDialog(start, end, true, _playbackState.Duration);
        var opened = dialog.ShowAsync();
        try
        {
            await UntilAsync(() => end.IsLoaded && end.ActualWidth > 0, "range editor opens");
            end.Text = "0:03.125";
            await UntilAsync(() => !dialog.IsPrimaryButtonEnabled, "equal endpoints blocked");
            end.Text = "0:03.875";
            await UntilAsync(() => dialog.IsPrimaryButtonEnabled, "fractional range allowed");
            await Task.Delay(300);
            await window.CaptureShellAsync("loop-editor", (FrameworkElement)dialog.Content);
        }
        finally { dialog.Hide(); }
        await opened;
        await SetLoopAsync(3.125, 3.875);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 3.125) < .05, "fractional A seek");
        Check(bracket.Width >= 8, "subsecond loop remains visible");
        await JumpAsync(3.5);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 3.5) < .05, "seek inside loop");
        Check(_loopB == 3.875, "jump inside range preserves loop");
        await JumpAsync(9.25);
        await UntilAsync(() => Math.Abs(_playbackState.Position - 9.25) < .05, "seek outside loop");
        Check(_loopA == null && bracket.Visibility == Visibility.Collapsed, "jump outside range clears loop");
        await SetLoopAsync(2.25, 15.75);
        await ExecuteShortcutAsync(ShortcutAction.LoopCancel);
        Check(bracket.Visibility == Visibility.Collapsed && string.IsNullOrEmpty(AutomationProperties.GetItemStatus(PlaybackSeekBar)) &&
            MiniLoopCancelItem.Visibility == Visibility.Collapsed, "Ctrl+L clears both timelines");
        await window.SetTestSizeAsync(1280, 800);
        await SetLoopAsync(2.25, 15.75);
    }

    internal async Task VerifyReplacementPreviewAsync()
    {
        await UntilAsync(() => _currentVideoPixelWidth > 0 && PlaybackSeekBar.ActualWidth > 0 && CanSeekCurrentMedia(),
            "replacement timeline ready");
        Check(_loopA == null && _loopB == null && FindChild<Border>(PlaybackSeekBar, "LoopBracket")?.Visibility == Visibility.Collapsed,
            "new video has no previous loop marker");
        Check(_displayedPreview == null && SeekPreviewImage.Source == null, "new video has no previous thumbnail");
        PlaybackSeekBar.PreviewAtFraction(0);
        await UntilAsync(() => _displayedPreview?.Matches(0) == true, "replacement preview");
        Check(_displayedPreview!.Pixels.Span[0] > 240, "white opening frame replaces previous video");
    }

    private async Task ExercisePreviewAsync(MainWindow window)
    {
        var session = _player.SessionId;
        var tracks = (await _player.GetTracksAsync()).Where(t => t.IsSelected).ToArray();
        var initial = await _player.GetPlaybackStateAsync();
        var vfr = Path.GetFileName(_currentMediaPath) == "vfr.mkv";
        var requestTimes = new List<double>();
        void Request(double target)
        {
            NotifyPlayerInteraction();
            var start = Stopwatch.GetTimestamp();
            PlaybackSeekBar_PreviewRequested(PlaybackSeekBar, new(target, PlaybackSeekBar.ActualWidth * target / _playbackState.Duration));
            requestTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            var approx = _displayedPreview != null && !_displayedPreview.Matches(target);
            if (SeekPreviewTimeText.Text != (approx ? "≈ " : "") + FormatTime(target))
                throw new InvalidOperationException("Target time or approximate marker lags the pointer.");
        }
        var clock = Stopwatch.StartNew();
        async Task<double> Measure(double t, bool dismiss)
        {
            if (dismiss) HideSeekPreview();
            var watch = Stopwatch.StartNew();
            Request(t);
            var first = -1d;
            while (watch.ElapsedMilliseconds < 4000)
            {
                if (SeekPreviewImage.Source != null && first < 0) first = watch.Elapsed.TotalMilliseconds;
                if (_displayedPreview?.Matches(t) == true) break;
                await Task.Delay(1);
            }
            var elapsed = watch.Elapsed.TotalMilliseconds;
            var frame = _displayedPreview;
            App.WriteStartupDiagnostic($"Preview t={t:F3} first={first:F1} exact={elapsed:F1} actual={frame?.Position:F3}");
            if (frame == null || !frame.Matches(t) || SeekPreviewImage.Source == null ||
                Math.Abs(t - frame.Position) > (vfr && t < 5 ? .102 : .036) || SeekPreviewTimeText.Text != FormatTime(t))
                throw new InvalidOperationException($"No matching frame at {t:F3}");
            return elapsed;
        }
        var targets = new[] { 1.355, 11.511, 7.244, 15.655, 3.600, 17.155, 9.833, 5.500, 13.544, 19.215, 17.155 };
        foreach (var t in targets) await Measure(t, true);
        var hits = new List<double>();
        foreach (var t in targets) hits.Add(await Measure(t, false));

        ResetSeekPreviewSession();
        PlaybackSeekBar_SeekStarted(PlaybackSeekBar, EventArgs.Empty);
        Check(!_playerChromeTimer.IsRunning, "scrubbing stops the hide timer");
        VideoPreviewFrame? previous = null;
        int count = 0, rough = 0;
        var sweep = Stopwatch.StartNew();
        var sweepFirst = -1d;
        for (var i = 0; i < 60; i++)
        {
            Request(_playbackState.Duration > 3600 ? 5 + i * 42 : .5 + i * .33);
            await Task.Delay(16);
            if (_displayedPreview != null && !ReferenceEquals(previous, _displayedPreview))
            {
                previous = _displayedPreview;
                if (count++ == 0) sweepFirst = sweep.Elapsed.TotalMilliseconds;
                if (SeekPreviewTimeText.Text.StartsWith('≈')) rough++;
            }
        }
        var landing = await Measure(6.244, false);
        PlaybackSeekBar_SeekCanceled(PlaybackSeekBar, EventArgs.Empty);
        Check(_playerChromeTimer.IsRunning, "canceled scrub restarts the hide timer");
        Check(count > 2 && rough > 0, "new approximate pictures during continuous sweep");
        App.WriteStartupDiagnostic($"Sweep frames={count} approximate={rough} reverse={landing:F1} cacheMax={hits.Max():F1}");
        if (_playbackState.Duration > 3600) await Measure(3602.25, false);
        var settled = new List<double>();
        for (int i = 0; i < 20; ++i)
            settled.Add(await Measure(6.285 + i * .543, false));

        static double P95(List<double> samples) => samples.Order().ElementAt((int)Math.Ceiling(samples.Count * .95) - 1);
        App.WriteStartupDiagnostic($"Preview summary sweepFirst={sweepFirst:F1}ms timeP95={P95(requestTimes):F2}ms " +
            $"cacheP95={P95(hits):F2}ms settledP95={P95(settled):F1}ms");
        await window.CaptureShellAsync("preview-exact", SeekPreviewPopup);
        Request(16.645);
        Check(SeekPreviewTimeText.Text.StartsWith('≈'), "nearby image explicitly marked");
        await window.CaptureShellAsync("preview-nearby", SeekPreviewPopup);
        await Measure(16.645, false);
        Request(20.4);
        HideSeekPreview();
        await Task.Delay(200);
        Check(SeekPreviewPopup.Visibility == Visibility.Collapsed && SeekPreviewImage.Source == null, "no late result after dismiss");
        Check(_player.SessionId == session && tracks.SequenceEqual((await _player.GetTracksAsync()).Where(t => t.IsSelected)),
            "hovering and canceled drag preserve playback session and tracks");
        var final = await _player.GetPlaybackStateAsync();
        Check(initial.IsPaused == final.IsPaused && Math.Abs(final.Position - initial.Position - clock.Elapsed.TotalSeconds) < .25,
            "main timeline advances independently of previews");
    }
}
