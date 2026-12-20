using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI
{
    public sealed partial class MainWindow
    {
        private readonly List<WeakReference> _closedHdrProbes = new();

        internal async Task VerifyHdrAsync()
        {
            var boostMode = Environment.GetEnvironmentVariable("KOUKEI_TEST_GPU_BOOST");
            if (boostMode == "Off") AppContext.SetSwitch("Koukei.Video.DisableGpuBoost", true);
            App.WriteStartupDiagnostic($"GPU boost test mode {boostMode}");
            await UntilAsync(() => Root.ActualWidth > 0, "root ready");
            await SetTestSizeAsync(1280, 800);
            ShowSettings();
            await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "HDR settings ready");
            var settings = (Pages.SettingsPage)SettingsFrame.Content;
            await settings.VisitAsync("VideoPage");
            var control = FindChild<Controls.VideoPlaybackOptionsControl>(settings)!;
            await control.VerifyContextAsync(active: false);
            await control.CheckIdleCalibrationAsync(this);
            ReturnFromSettings();
            await Task.Delay(300);
            var file = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "hdr-pq-1080p.mkv");
            await PlayLocalAsync(new[] { file });
            try
            {
                await UntilAsync(() => _videoView is not null && _player.Snapshot.Video is { IsSeekable: true, Position: > .4 }, "PQ clip ready");
                Check(_videoView!.GpuRequest is { Active: false, Result: null }, "no GPU request for 1080p");
                await _player.SetPausedAsync(true, _player.Snapshot.SessionId);
                await _videoView!.VerifyHdrOutputAsync();
            }
            finally { await VideoPlayerView.CloseCurrentAsync(); }
            var rounds = int.TryParse(Environment.GetEnvironmentVariable("KOUKEI_HDR_BURSTS"), out var count) ? count : 1;
            if (rounds > 1) await _options.UpdateAsync(o => o with { ResumeVideo = false });
            var failures = 0;
            for (var round = 1; round <= rounds; round++)
            {
                App.WriteStartupDiagnostic($"HDR run {round}/{rounds} PID={Environment.ProcessId}");
                if (!await CheckHdrSequenceAsync(file, round, rounds)) failures++;
                App.WriteStartupDiagnostic($"HDR closed probe views still alive: {_closedHdrProbes.Count(v => v.IsAlive)}/{_closedHdrProbes.Count}");
            }
            Check(failures == 0, $"HDR transition or playback failures: {failures}/{rounds}");
        }

        private async Task<bool> CheckHdrSequenceAsync(string file, int round, int rounds)
        {
            if (rounds > 1 || Environment.GetEnvironmentVariable("KOUKEI_HDR_ADVANCED") == "1")
            {
                foreach (var probe in new[] { "hdr-plus.mp4", "hdr-dv-config.mp4" })
                {
                    await PlayLocalAsync(new[] { Path.Combine(Path.GetDirectoryName(file)!, probe) });
                    try
                    {
                        await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { Position: > .1 }, "HDR metadata sample");
                        await _player.SetPausedAsync(true, _player.Snapshot.SessionId);
                        await _videoView!.CheckFormatLabelAsync(probe);
                        _closedHdrProbes.Add(new(_videoView));
                    }
                    finally { await VideoPlayerView.CloseCurrentAsync(); }
                }
            }
            if (Environment.GetEnvironmentVariable("KOUKEI_HDR_STRESS") is { Length: > 0 } clip)
            {
                await SetTestSizeAsync(1280, 800);
                await PlayLocalAsync(new[] { clip });
                NvidiaVideoBoost? request = null;
                try
                {
                    await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { Position: > .3 }, "4K clip ready");
                    Check(_player.Snapshot.Video!.Position < 1, "fullscreen requested in first second of playback");
                    request = _videoView!.GpuRequest;
                    return await _videoView.CheckHdrStressAsync(round, round == rounds);
                }
                finally
                {
                    await VideoPlayerView.CloseCurrentAsync();
                    if (request != null)
                    {
                        App.WriteStartupDiagnostic($"GPU closed boost={request.Active} result={request.Result}");
                        Check(!request.Active, "no GPU request after closing the session");
                    }
                }
            }
            return true;
        }
    }

    public sealed partial class VideoPlayerView
    {
        internal NvidiaVideoBoost GpuRequest => ((MpvVideoPlaybackService)_player).TestBoost;

        private Controls.VideoPlaybackOptionsControl VideoOptions => (Controls.VideoPlaybackOptionsControl)VideoOptionsScroll.Content;
        private static double ParseCounter(string value) => double.Parse(value, CultureInfo.InvariantCulture);

        internal async Task CheckFormatLabelAsync(string file)
        {
            await UntilAsync(() => _playbackState.IsPaused && IsCurrentVideoOutput(_boundVideoOutput), "paused metadata probe");
            ShowVideoOptions();
            await UntilAsync(() => _openPlayerFlyouts.Contains(VideoOptionsFlyout) && VideoOptions.IsLoaded, "metadata panel");
            var label = ((Microsoft.UI.Xaml.Controls.TextBlock)VideoOptions.FindName("SourceDetails")).Text;
            var color = ((IVideoColorOutput)_player).ColorStatus;
            var format = ReadOutputDescription().Format;
            App.WriteStartupDiagnostic($"HDR format {file} {label} output={color} DXGI={format}");
            Check(label.Contains(file == "hdr-plus.mp4" ? "HDR10+" : "Dolby Vision · Profile 8") &&
                format == (color.Hdr10 ? 24 : 87), "dynamic metadata and actual output reported separately");
            VideoOptionsCloseButton_Click(VideoOptionsCloseButton, null!);
            await UntilAsync(() => !HasOpenPlayerFlyout, "metadata panel closed");
        }

        internal async Task<bool> CheckHdrStressAsync(int round, bool lastRound)
        {
            var service = (MpvVideoPlaybackService)_player;
            Check(await service.TestOptionAsync("hdr-compute-peak") == "no", "native HDR honors default peak detection setting");
            if (Environment.GetEnvironmentVariable("KOUKEI_HDR_TRACE") == "1")
                await service.StartFrameLogAsync(Path.Combine(Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!,
                    round == 1 ? "mpv.log" : $"mpv-{round}.log"));
            var pauseTime = GC.GetTotalPauseDuration();
            string GcStats() => $"GC={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} paused={(GC.GetTotalPauseDuration() - pauseTime).TotalMilliseconds:F1}ms";
            var startup = await service.ReadTestFrameCountersAsync();
            App.WriteStartupDiagnostic($"Before fullscreen {startup} {GcStats()} {service.TestBoostStatus}");
            var boostMode = Environment.GetEnvironmentVariable("KOUKEI_TEST_GPU_BOOST");
            if (boostMode == "Off") Check(GpuRequest.Result == null, "control has no GPU request");
            if (boostMode == "Verify") Check(GpuRequest is { Active: true, Result: 0 }, "GPU request active before fullscreen");
            return await VideoFrameTrace.TraceHdrAsync(service, round,
                () => (_isPlayerChromeVisible, _playerChromeMotionCancellation != null),
                () => MeasureHdrFullscreenAsync(service, startup, GcStats, lastRound));
        }

        private async Task<bool> MeasureHdrFullscreenAsync(MpvVideoPlaybackService service, string startup, Func<string> gcStats, bool lastRound)
        {
            await SetFullScreenAsync(true);
            try
            {
                App.WriteStartupDiagnostic($"Presenter changed {await service.ReadTestFrameCountersAsync()}");
                await UntilAsync(() => _isFullScreen && IsCurrentVideoOutput(_boundVideoOutput) &&
                    ReadOutputDescription().Width == AppWindow.ClientSize.Width, "full-screen width resized");
                App.WriteStartupDiagnostic($"Output resized {await service.ReadTestFrameCountersAsync()}");
                var transition = Stopwatch.StartNew();
                var lastCount = service.TestPresentCount;
                var drops = "0";
                while (transition.ElapsedMilliseconds < 1600)
                {
                    await Task.Delay(60);
                    var counters = await service.ReadTestFrameCountersAsync();
                    var count = service.TestPresentCount;
                    var currentDrops = counters.Split(',')[3];
                    if (drops != currentDrops || count == lastCount)
                        App.WriteStartupDiagnostic($"HDR transition +{transition.ElapsedMilliseconds}ms " +
                            $"presents={count - lastCount} resizing={_isCompositionResizeWorkerRunning} counters={counters} {gcStats()}");
                    drops = currentDrops;
                    lastCount = count;
                }
                await UntilAsync(() => _isFullScreen && _playbackState.Position > 2 && _currentVideoPixelWidth == 3840 &&
                    _currentVideoPixelHeight == 2160 && IsCurrentVideoOutput(_boundVideoOutput), "4K fullscreen ready");
                var desc = ReadOutputDescription();
                var requested = GetCompositionPixelSize();
                App.WriteStartupDiagnostic($"HDR size requested={requested.Width}x{requested.Height} " +
                    $"last={_lastCompositionPixelSize.Width}x{_lastCompositionPixelSize.Height} actual={desc.Width}x{desc.Height} presenter={AppWindow.Presenter.Kind}");
                App.WriteStartupDiagnostic($"HDR geometry screen={WindowArea.OuterBounds.Width}x{WindowArea.OuterBounds.Height} " +
                    $"app={AppWindow.Size.Width}x{AppWindow.Size.Height} client={AppWindow.ClientSize.Width}x{AppWindow.ClientSize.Height} " +
                    $"root={RootPanel.XamlRoot.Size} video={VideoPanel.ActualWidth}x{VideoPanel.ActualHeight} " +
                    $"scale={VideoPanel.CompositionScaleX},{VideoPanel.CompositionScaleY}");
                var initial = await service.ReadTestFrameCountersAsync();
                var first = initial.Split(',');
                var frames = service.TestPresentCount;
                var timer = Stopwatch.StartNew();
                double maxDrift = 0;
                string[] last = first;
                for (int i = 0; i < 40; ++i)
                {
                    await Task.Delay(200);
                    last = (await service.ReadTestFrameCountersAsync()).Split(',');
                    if (last[3] != drops)
                        App.WriteStartupDiagnostic($"HDR steady +{timer.ElapsedMilliseconds}ms drops={last[3]} {gcStats()}");
                    drops = last[3];
                    maxDrift = Math.Max(maxDrift, Math.Abs(ParseCounter(last[1])));
                }
                var elapsed = timer.Elapsed.TotalSeconds;
                var rate = (service.TestPresentCount - frames) / elapsed;
                App.WriteStartupDiagnostic($"HDR renderer {await service.ReadTestRenderAsync()} {service.TestBoostStatus}");
                App.WriteStartupDiagnostic($"HDR-STRESS {service.ColorStatus} decoder={_playbackState.ActiveHardwareDecoder} " +
                    $"surface={desc.Width}x{desc.Height} DXGI={desc.Format} elapsed={elapsed:F3} presents/s={rate:F2} " +
                    $"max-avsync={maxDrift:F5} counters={initial} -> {string.Join(",", last)}");
                Check(service.ColorStatus is { Hdr10: true, SourceDepth: 10, Source: VideoTransfer.Pq } && desc.Format == 24 &&
                    _playbackState.ActiveHardwareDecoder is not (null or "" or "no"), "physical HDR10 Main10 hardware decoding");
                Check(AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen &&
                    desc.Width == AppWindow.ClientSize.Width && desc.Height == AppWindow.ClientSize.Height,
                    "fullscreen chain matches the physical client at current DPI");
                var cleanStart = startup.Split(',') is [_, _, "0", "0", ..] && first[2] == "0" && first[3] == "0";
                var cleanPlayback = rate >= 58 && Math.Abs(ParseCounter(last[0]) - ParseCounter(first[0]) - elapsed) < .15 &&
                    maxDrift < .1 && first[2].Length > 0 && first[3].Length > 0 && first[2] == last[2] && first[3] == last[3];
                App.WriteStartupDiagnostic($"HDR 4K60 transition={cleanStart} playback={cleanPlayback} {gcStats()}");
                var boostMode = Environment.GetEnvironmentVariable("KOUKEI_TEST_GPU_BOOST");
                if (boostMode == "Off") Check(GpuRequest.Result == null, "control stayed off");
                if (boostMode == "Verify")
                {
                    Check(GpuRequest is { Active: true, Result: 0 }, "GPU request active throughout stress sample");
                    if (lastRound) await CheckBoostChangesAsync(service);
                }
                // Keep export and SDR work out of the HDR pause-duration measurement.
                if (lastRound && Environment.GetEnvironmentVariable("KOUKEI_HDR_ADVANCED") == "1")
                    await CheckDynamicPeakAsync(service);
                return cleanStart && cleanPlayback;
            }
            finally { await SetFullScreenAsync(false); }
        }

        private async Task CheckBoostChangesAsync(MpvVideoPlaybackService service)
        {
            async Task ExpectAsync(bool enabled, string stage)
            {
                await UntilAsync(() => GpuRequest.Active == enabled && GpuRequest.Result == 0, stage);
                App.WriteStartupDiagnostic($"GPU {stage} {service.TestBoostStatus}");
            }
            await service.SetPausedAsync(true);
            await ExpectAsync(false, "paused");
            await Task.Delay(10000); // Leave a window for external clock/power sampling.
            Check(!GpuRequest.Active && _playbackState.IsPaused, "paused GPU request stayed off");
            await service.SeekAbsoluteAsync(1);
            await service.SetPausedAsync(false);
            await ExpectAsync(true, "resumed");
            await Task.Delay(1500);
            await service.SetSpeedAsync(.5);
            await ExpectAsync(false, "half speed");
            await service.SetSpeedAsync(1);
            await ExpectAsync(true, "normal speed");
            await service.SetRenderingAsync(new() { Preset = RenderPreset.PowerSaving });
            await ExpectAsync(false, "power saving");
            await service.SetRenderingAsync(new());
            await ExpectAsync(true, "balanced");
        }

        private async Task CheckDynamicPeakAsync(MpvVideoPlaybackService service)
        {
            using var process = Process.GetCurrentProcess();
            var session = service.SessionId;
            var folder = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!;
            PrepareVideoTools();
            Check(SaveHdrItem.Visibility == Microsoft.UI.Xaml.Visibility.Visible, "HDR PNG available on Main 10 source");
            var before = (await service.ReadTestFrameCountersAsync()).Split(',');
            var image = await service.SaveHdrPictureAsync(session, Path.Combine(folder, "4k.hdr.png"));
            await Task.Delay(500);
            var after = (await service.ReadTestFrameCountersAsync()).Split(',');
            App.WriteStartupDiagnostic($"4K export counters {string.Join(',', before)} -> {string.Join(',', after)}");
            Check(before[2] == after[2] && before[3] == after[3] && ParseCounter(after[0]) > ParseCounter(before[0]),
                "playing export has no decoder or output drops");
            Check(File.Exists(image) && service.ColorStatus.Hdr10 && ReadOutputDescription().Format == 24,
                "hardware HDR export keeps the HDR surface");
            await service.SetPausedAsync(true);
            await UntilAsync(() => _playbackState.IsPaused, "paused for SDR replay");
            foreach (var detect in new[] { "no", "yes" })
            {
                await service.SetColorOptionsAsync(new(true, "balanced") { PeakDetection = detect });
                await UntilAsync(() => IsCurrentVideoOutput(_boundVideoOutput) && ReadOutputDescription().Format == 87,
                    "SDR surface ready");
                await service.SeekAbsoluteAsync(1);
                await UntilAsync(() => Math.Abs(_playbackState.Position - 1) < .1, "same start for SDR runs");
                await service.SetPausedAsync(false);
                await UntilAsync(() => !_playbackState.IsPaused && _playbackState.Position >= 2, "SDR warmed");
                var applied = await service.TestOptionAsync("hdr-compute-peak");
                var start = (await service.ReadTestFrameCountersAsync()).Split(',');
                var frames = service.TestPresentCount;
                var cpu = process.TotalProcessorTime;
                var timer = Stopwatch.StartNew();
                await Task.Delay(5500);
                var rate = (service.TestPresentCount - frames) / timer.Elapsed.TotalSeconds;
                var cost = (process.TotalProcessorTime - cpu).TotalMilliseconds / timer.Elapsed.TotalSeconds;
                var end = (await service.ReadTestFrameCountersAsync()).Split(',');
                App.WriteStartupDiagnostic($"HDR-DYNAMIC requested={detect} applied={applied} CPU-ms/s={cost:F2} presents/s={rate:F2} " +
                    $"start={string.Join(',', start)} end={string.Join(',', end)}");
                Check(applied == detect && session == service.SessionId && rate >= 58 &&
                    start[2] == end[2] && start[3] == end[3], "4K60 HDR to SDR sustained output");
                await service.SetPausedAsync(true);
            }
            await service.SetColorOptionsAsync(new());
        }

        internal async Task VerifyHdrOutputAsync()
        {
            var output = (IVideoColorOutput)_player;
            var session = _player.SessionId;
            await UntilAsync(() => _playbackState.IsPaused && _reportedDisplay != null &&
                output.ColorStatus.Source == VideoTransfer.Pq && _boundVideoOutput.Generation == _player.OutputGeneration,
                "paused PQ source on current monitor");
            var actual = _reportedDisplay!;
            App.WriteStartupDiagnostic($"Windows {actual}, detected {_videoDisplay != null}, decoder {_playbackState.ActiveHardwareDecoder}, actual output {output.ColorStatus}");
            Check(output.ColorStatus.SourceDepth == 10 && output.ColorStatus.Primaries == "bt.2020", "HEVC Main 10 BT.2020");
            Check(!output.ColorStatus.Hdr10 || actual.HdrEnabled, "current Windows mode respected");
            if (output.ColorStatus.Hdr10)
            {
                Check(await output.RejectHdrSurfaceAsync(session, _player.OutputGeneration), "simulate rejected HDR surface");
                await UntilAsync(() => output.ColorStatus.Fallback == HdrFallback.Unsupported &&
                    IsCurrentVideoOutput(_boundVideoOutput), "fallback surface bound");
                VideoDisplay_Destroyed(_videoDisplay!, null!);
                await UntilAsync(() => _reportedDisplay is { } next && next.DisplayGeneration != actual.DisplayGeneration &&
                    output.ColorStatus.Hdr10 && IsCurrentVideoOutput(_boundVideoOutput), "same-capability display renegotiated HDR");
                actual = _reportedDisplay!;
                Check(_player.SessionId == session && _playbackState.IsPaused, "recreated display retained paused session");
            }
            ShowVideoOptions();
            await UntilAsync(() => _openPlayerFlyouts.Contains(VideoOptionsFlyout) && VideoOptions.IsLoaded, "HDR panel opens");
            await VideoOptions.VerifyContextAsync(active: true);
            await Task.Delay(350);
            VideoOptionsScroll.ChangeView(null, VideoOptionsScroll.ScrollableHeight, null, true);
            await Task.Delay(160);
            await Host.CaptureShellAsync("hdr-status", VideoOptionsContent);
            await VideoOptions.CheckHdrPreferencesAsync(output);
            await VideoOptions.CheckProfileAsync(output);
            await Task.Delay(400);
            VideoOptionsScroll.ChangeView(null, VideoOptionsScroll.ScrollableHeight, null, true);
            await Task.Delay(200);
            await Host.CaptureShellAsync("hdr-calibration", VideoOptionsContent);
            await VideoOptions.FinishProfileAsync(output);
            Check(_player.SessionId == session && _playbackState.IsPaused, "calibration keeps original paused session");
            await Task.Delay(360);
            VideoOptionsScroll.ChangeView(null, VideoOptionsScroll.ScrollableHeight, null, true);
            await Task.Delay(200);
            await Host.CaptureShellAsync("hdr-options", VideoOptionsContent);
            VideoOptionsScroll.ChangeView(null, Math.Max(0, VideoOptionsScroll.ScrollableHeight - 229), null, true);
            await Task.Delay(200);
            await Host.CaptureShellAsync("hdr-diagnostics", VideoOptionsContent);
            var originalOutput = output.ColorStatus;
            await VideoOptions.BeginPreviewForCloseAsync(output);
            VideoOptionsCloseButton_Click(VideoOptionsCloseButton, null!);
            await UntilAsync(() => !HasOpenPlayerFlyout && !output.ColorStatus.Comparing &&
                output.ColorStatus.Hdr10 == originalOutput.Hdr10, "closed HDR panel restores output");
            foreach (var (width, height) in new[] { (1920, 1080), (1280, 620), (760, 620), (480, 520) })
            {
                await Host.SetTestSizeAsync(width, height);
                Check(!PlaybackErrorBar.IsOpen && _player.SessionId == session, "HDR resize keeps source and session");
            }
            await output.SetDisplayAsync(new(false));
            await UntilAsync(() => output.ColorStatus.Fallback == HdrFallback.SystemSdr &&
                _boundVideoOutput.Generation == _player.OutputGeneration, "SDR output after simulated monitor switch");
            App.WriteStartupDiagnostic($"Simulated SDR monitor {output.ColorStatus}");
            await Task.Delay(300);
            // Return to the physical display when HDR is enabled. Otherwise
            // simulate just the capabilities, without changing Windows HDR.
            await output.SetDisplayAsync(actual.HdrEnabled ? actual : new(true, 1000, 160));
            await UntilAsync(() => _boundVideoOutput.Generation == _player.OutputGeneration, "test surface rebound");
            await Task.Delay(300);
            App.WriteStartupDiagnostic($"HDR monitor simulated={!actual.HdrEnabled}, main {output.ColorStatus}");
            Check(output.ColorStatus.Hdr10 || output.ColorStatus.Fallback == HdrFallback.Unsupported, "HDR mode or explicit rejection");
            await EnterMiniModeAsync();
            await Task.Delay(450);
            Check(_isMiniMode && ElementCompositionPreview.GetElementChildVisual(MiniVideoSurface) is
                SpriteVisual { Clip: RectangleClip, Brush: CompositionSurfaceBrush { Surface: not null } } &&
                !PlaybackErrorBar.IsOpen, $"rounded mini HDR test {output.ColorStatus}");
            AttachToHost();
            await Task.Delay(300);
            await output.SetDisplayAsync(actual);
            await UntilAsync(() => _boundVideoOutput.Generation == _player.OutputGeneration &&
                !PlaybackErrorBar.IsOpen && !_isMiniMode, "main surface restored");
            Check(_player.SessionId == session && _playbackState.IsPaused, "same paused session after display changes");
            await _player.SetAlwaysOnTopAsync(true);
            await UntilAsync(() => _desktopVideo?.AppWindow.IsVisible == true && IsLoaded && IsCurrentVideoOutput(_boundVideoOutput),
                "HDR desktop picture in picture");
            await VerifyPhysicalOutputAsync(session, true);
            var original = _reportedDisplay!;
            var simulated = new VideoDisplayCapabilities(false) { MonitorKey = "test-secondary" };
            var profiles = new VideoColorOptions().WithProfile(original.MonitorKey, new(PeakNits: 850))
                .WithProfile(simulated.MonitorKey, new(ToneMapping: "mobius"));
            await output.SetColorOptionsAsync(profiles);
            await output.SetDisplayAsync(simulated);
            await UntilAsync(() => output.ColorStatus is { Hdr10: false, ToneMapping: "mobius" } &&
                IsCurrentVideoOutput(_boundVideoOutput) && ReadOutputDescription().Format == 87, "simulated secondary PiP output");
            await output.SetDisplayAsync(original);
            await UntilAsync(() => output.ColorStatus.ManualPeak && IsCurrentVideoOutput(_boundVideoOutput) &&
                (!original.HdrEnabled || output.ColorStatus.PeakNits == 850 && ReadOutputDescription().Format == 24),
                "original PiP profile restored");
            Check(_player.SessionId == session && _playbackState.IsPaused, "simulated PiP profile change retained playback");
            await output.SetColorOptionsAsync(new());
            await _player.SetAlwaysOnTopAsync(false);
            await UntilAsync(() => _desktopVideo == null && IsLoaded && Host.IsShowingVideo(this), "HDR window returned");
            await VerifyPhysicalOutputAsync(session, true);
            ShowVideoOptions();
            await UntilAsync(() => _openPlayerFlyouts.Contains(VideoOptionsFlyout) && VideoOptions.IsLoaded, "narrow HDR panel");
            await Task.Delay(350);
            VideoOptionsScroll.ChangeView(null, VideoOptionsScroll.ScrollableHeight, null, true);
            await Task.Delay(200);
            await Host.CaptureShellAsync("hdr-narrow", VideoOptionsContent);
            VideoOptionsFlyout.Hide();
            var pausedAt = _playbackState.Position;
            await _player.SetPausedAsync(false);
            await UntilAsync(() => _playbackState.Position > pausedAt + .3, "continued HDR playback");
            await output.SetDisplayAsync(new(false));
            await UntilAsync(() => _playbackState.Position > pausedAt + .6 && !output.ColorStatus.Hdr10, "playing in SDR");
            await output.SetDisplayAsync(actual);
            await UntilAsync(() => _playbackState.Position > pausedAt + 1 && _boundVideoOutput.Generation == _player.OutputGeneration,
                "playing on original monitor");
            Check(_player.SessionId == session && !_playbackState.IsPaused && !PlaybackErrorBar.IsOpen,
                "playing transition preserves session and playback");
        }
    }
}

namespace Koukei.UI.Controls
{
    public sealed partial class VideoPlaybackOptionsControl
    {
        internal async Task CheckPhysicalProfilesAsync(MainWindow host)
        {
            var screens = Microsoft.UI.Windowing.DisplayArea.FindAll();
            var primary = screens[0].IsPrimary ? screens[0] : screens[1];
            var secondary = screens[0].IsPrimary ? screens[1] : screens[0];
            async Task MoveAsync(Microsoft.UI.Windowing.DisplayArea area)
            {
                var bounds = area.WorkArea;
                host.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.X + 80, bounds.Y + 70, 1080, 720));
                await UntilAsync(() => _settingsScreen == area.DisplayId.Value && !_screen.QueryFailed &&
                    _chartReady && _chart?.ColorStatus.Source == VideoTransfer.Pq &&
                    _chart.ColorStatus.Display.MonitorKey == _screen.MonitorKey &&
                    _chart.ColorStatus.Hdr10 == _screen.HdrEnabled, "calibration adapted to monitor");
                await Task.Delay(350);
                App.WriteStartupDiagnostic($"Settings monitor {DisplaySummary.Text} | {CalibrationState.Text}");
            }

            ColorDetails.IsExpanded = true;
            Calibration.IsExpanded = true;
            await MoveAsync(primary);
            var key = _screen.MonitorKey;
            UseDisplayProfile.IsOn = true;
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor.HasProfile(key), "primary preference saved");
            HdrPeak.SelectedIndex = PeakValues.Length - 1;
            CustomPeak.Value = 850;
            await UntilAsync(() => !_savingColor && _chart!.ColorStatus.ManualPeak, "primary panel custom peak");
            await MoveAsync(secondary);
            Check(key != _screen.MonitorKey && !UseDisplayProfile.IsOn && HdrPeak.SelectedIndex == 0 &&
                !_chart!.ColorStatus.ManualPeak, "moving settings restores shared values for secondary");
            await MoveAsync(primary);
            Check(_screen.MonitorKey == key && UseDisplayProfile.IsOn && CustomPeak.Value == 850 &&
                _chart!.ColorStatus.ManualPeak, "moving settings restores independent primary calibration");
            Calibration.IsExpanded = false;
            ResetProfile_Click(ResetProfile, null!);
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor.Displays == null, "profile cleared");
        }

        internal async Task CheckIdleCalibrationAsync(MainWindow host)
        {
            Check(_screen.MonitorKey.Length > 0 && !UseDisplayProfile.IsOn, "settings detects screen without playback");
            ColorDetails.IsExpanded = true;
            UseDisplayProfile.IsOn = true;
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor.HasProfile(_screen.MonitorKey), "settings profile");
            HdrPeak.SelectedIndex = PeakValues.Length - 1;
            CustomPeak.Value = 850;
            await UntilAsync(() => !_savingColor && CustomPeak.Value == 850 &&
                _options.Current.VideoColor.ForDisplay(_screen.MonitorKey).PeakNits == 850, "settings custom target");
            Calibration.IsExpanded = true;
            await UntilAsync(() => _chartReady && _chartLease != null && _chart?.ColorStatus.Source == VideoTransfer.Pq &&
                _chart.ColorStatus.Hdr10 == _screen.HdrEnabled, "idle calibration rendered");
            await Task.Delay(500);
            Calibration.StartBringIntoView(new Microsoft.UI.Xaml.BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = .8 });
            await Task.Delay(400);
            App.WriteStartupDiagnostic($"HDR CHART READY {DisplaySummary.Text} {CalibrationState.Text} " +
                $"size={ChartPanel.ActualWidth}x{ChartPanel.ActualHeight} presents={_chart?.TestPresentCount}");
            Check(_chart?.TestPresentCount > 0 && ChartPanel.ActualWidth > 0, "paused calibration presented");
            if (Environment.GetEnvironmentVariable("KOUKEI_HDR_INSPECT") == "1") await Task.Delay(25000);
            await host.CaptureShellAsync("hdr-settings");
            Calibration.IsExpanded = false;
            ResetProfile_Click(ResetProfile, null!);
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor.Displays == null, "settings profile reset");
        }

        internal async Task CheckProfileAsync(IVideoColorOutput output)
        {
            string key = _screen.MonitorKey;
            App.WriteStartupDiagnostic($"Display profile {DisplaySummary.Text} | {SourceDetails.Text} | {OutputDetails.Text} | {FrameDrops.Text}");
            Check(key.Length > 0 && UseDisplayProfile.IsEnabled && SourceDetails.Text.Contains("MaxCLL") &&
                FrameDrops.Text.Length > 0, "monitor identified and HDR diagnostics loaded");
            UseDisplayProfile.IsOn = true;
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor.HasProfile(key), "profile created");
            HdrPeak.SelectedIndex = PeakValues.Length - 1;
            CustomPeak.Value = 850;
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor.ForDisplay(key).PeakNits == 850 &&
                (!output.ColorStatus.Hdr10 || output.ColorStatus.PeakNits == 850), "custom peak applied");
            Check(_options.Current.VideoColor.PeakNits == 0, "custom peak doesn't change global preference");
            UseDisplayProfile.IsOn = false;
            await UntilAsync(() => !_savingColor && !_options.Current.VideoColor.HasProfile(key) &&
                !output.ColorStatus.ManualPeak, "profile disabled");
            UseDisplayProfile.IsOn = true;
            await UntilAsync(() => !_savingColor && CustomPeak.Value == 850 && output.ColorStatus.ManualPeak, "profile restored");
            Calibration.IsExpanded = true;
            await UntilAsync(() => _chartReady && _chartLease != null && _chart?.ColorStatus.Source == VideoTransfer.Pq &&
                _chart.ColorStatus.Hdr10 == output.ColorStatus.Hdr10, "independent calibration output");
            var chartCount = _chart!.TestPresentCount;
            CustomPeak.Value = 700;
            await UntilAsync(() => !_savingColor && _chart!.ColorStatus.PeakNits == output.ColorStatus.PeakNits &&
                (!output.ColorStatus.Hdr10 || output.ColorStatus.PeakNits == 700), "live calibration follows target");
            if (output.ColorStatus.Hdr10)
                await UntilAsync(() => _chart!.TestPresentCount > chartCount, "paused chart redraw on target change");
            Check(_chart!.ColorStatus.Metadata.MaxCll == 4000 && !Failure.IsOpen, "PQ calibration metadata");
        }

        internal async Task FinishProfileAsync(IVideoColorOutput output)
        {
            Calibration.IsExpanded = false;
            ResetProfile_Click(ResetProfile, null!);
            await UntilAsync(() => !_savingColor && _chart == null && _chartLease == null &&
                _options.Current.VideoColor == new VideoColorOptions() && !output.ColorStatus.ManualPeak, "profile and chart reset");
        }

        internal async Task BeginPreviewForCloseAsync(IVideoColorOutput output)
        {
            var initial = output.ColorStatus;
            Compare_Click(CompareButton, null!);
            await UntilAsync(() => output.ColorStatus.Comparing && !output.ColorStatus.Hdr10, "SDR preview before dismissal");
            Check(!_options.Current.VideoColor.ForceSdr && _paused && initial.Source == output.ColorStatus.Source,
                "preview of same paused HDR frame is transient");
        }

        internal async Task CheckHdrPreferencesAsync(IVideoColorOutput output)
        {
            ColorDetails.IsExpanded = true;
            HdrMode.SelectedIndex = 1;
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor.ForceSdr &&
                output.ColorStatus.Fallback == HdrFallback.ForcedSdr, "stored force SDR");
            Check(!HdrPeak.IsEnabled && !SubtitleWhite.IsEnabled && !output.ColorStatus.Hdr10, "peak and subtitle white disabled for SDR");
            for (var i = 1; i <= 3; i++)
            {
                TonePreset.SelectedIndex = i;
                await UntilAsync(() => !_savingColor && output.ColorStatus.ToneMapping == PresetValues[i], "live SDR preset");
            }
            TonePreset.SelectedIndex = 4;
            await UntilAsync(() => !_savingColor && output.ColorStatus.ToneMapping == "mobius", "custom SDR mapping");
            ToneMapping.SelectedIndex = 2;
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor.ToneMapping == "reinhard", "live SDR curve");
            CurveAmount.Value = 43;
            DynamicPeak.IsOn = true;
            await UntilAsync(() => !_savingColor && output.ColorStatus.Mapping is { Parameter: "0.43", PeakDetection: "yes" },
                "custom SDR mapping and dynamic peak");
            Check(CompareButton.IsEnabled && CompareRow.Visibility == Microsoft.UI.Xaml.Visibility.Visible, "paused comparison available");
            var original = output.ColorStatus;
            Compare_Click(CompareButton, null!);
            await UntilAsync(() => output.ColorStatus.Comparing, "preview started");
            Check(!original.Display.HdrEnabled || output.ColorStatus.Hdr10, "temporary HDR preview with forced SDR");
            if (output is MpvVideoPlaybackService video && output.ColorStatus.Hdr10)
                Check(await video.TestOptionAsync("hdr-compute-peak") == "yes", "native HDR honors dynamic peak opt-in");
            Compare_Click(CompareButton, null!);
            await UntilAsync(() => output.ColorStatus == original, "comparison restored");
            Check(_options.Current.VideoColor is { ForceSdr: true, CurvePercent: 43 }, "comparison keeps settings");
            DynamicPeak.IsOn = false;
            TonePreset.SelectedIndex = 0;
            HdrMode.SelectedIndex = 0;
            HdrPeak.SelectedIndex = 2;
            SubtitleWhite.SelectedIndex = 2;
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor == new VideoColorOptions(PeakNits: 600, SubtitleWhiteNits: 120),
                "rapid setting changes keep last selection");
            SubtitleWhite.SelectedIndex = 0;
            HdrPeak.SelectedIndex = 0;
            await UntilAsync(() => !_savingColor && _options.Current.VideoColor == new VideoColorOptions(), "automatic HDR restored");
            Check(!Failure.IsOpen && ColorStatusText.Text.Contains("10"), "HDR signal label visible");
        }
    }
}
