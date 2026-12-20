using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.Graphics.Display;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

// Opt-in hardware tests. The operator controls the cables and Windows HDR.
public sealed partial class MainWindow
{
    internal async Task VerifyPhysicalDisplaysAsync(string part)
    {
        await UntilAsync(() => Root.ActualWidth > 0, "shell ready");
        var file = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "hdr-recovery.mkv");
        await PlayLocalAsync(new[] { file });
        try
        {
            await UntilAsync(() => _videoView != null && _player.Snapshot.Video is { Position: > .5, IsSeekable: true },
                "PQ clip ready");
            await _videoView!.CheckScreenTransitionsAsync(part == "HdrHotplug");
        }
        finally { await VideoPlayerView.CloseCurrentAsync(); }
        if (part == "HdrDisplays")
        {
            ShowSettings();
            await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "display settings ready");
            var settings = (Pages.SettingsPage)SettingsFrame.Content;
            await settings.VisitAsync("VideoPage");
            await FindChild<Controls.VideoPlaybackOptionsControl>(settings)!.CheckPhysicalProfilesAsync(this);
            ReturnFromSettings();
        }
    }
}

public sealed partial class VideoPlayerView
{
    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDescription
    {
        internal uint Width, Height, Format, Stereo, SampleCount, Quality, Usage, Count, Scaling, Effect, Alpha, Flags;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadDescription(nint chain, out OutputDescription description);

    private OutputDescription ReadOutputDescription()
    {
        using var reference = _swapChainReference!.AcquireLease();
        var chain = reference.DangerousGetHandle();
        // IDXGISwapChain1::GetDesc1 on the actual lease currently bound by WinUI.
        var address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(chain), 18 * IntPtr.Size);
        Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<ReadDescription>(address)(chain, out var description));
        return description;
    }

    private DisplayArea WindowArea => DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);

    // Requires an actual mouse move and a routed click on the transport. Focus
    // alone doesn't tell us whether XAML receives input after a DPI transition.
    private async Task VerifyTransferredPointerAsync()
    {
        var moved = false;
        var pressed = false;
        var clicks = 0;
        void TraceInput(string stage)
        {
            var root = RootPanel.XamlRoot;
            var center = PlayPauseButton.TransformToVisual(root.Content).TransformPoint(
                new Windows.Foundation.Point(PlayPauseButton.ActualWidth / 2, PlayPauseButton.ActualHeight / 2));
            var hit = VisualTreeHelper.FindElementsInHostCoordinates(center, root.Content).Contains(PlayPauseButton);
            App.WriteStartupDiagnostic($"Mouse {stage} {ForegroundState()} host={root.IsHostVisible} dpi={root.RasterizationScale} " +
                $"hit={hit} enabled={PlayPauseButton.IsEnabled} barHit={ControlBar.IsHitTestVisible} window={AppWindow.Size.Width}x{AppWindow.Size.Height}");
        }
        void Moved(object sender, PointerRoutedEventArgs args)
        {
            if (moved || args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
            moved = true;
            TraceInput("moved");
        }
        void Pressed(object sender, PointerRoutedEventArgs args)
        {
            pressed = args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
            TraceInput("pressed");
        }
        void Clicked(object sender, RoutedEventArgs args)
        {
            if (pressed) clicks++;
            pressed = false;
            TraceInput("clicked");
        }

        var move = new PointerEventHandler(Moved);
        var press = new PointerEventHandler(Pressed);
        RootPanel.AddHandler(UIElement.PointerMovedEvent, move, true);
        PlayPauseButton.AddHandler(UIElement.PointerPressedEvent, press, true);
        PlayPauseButton.Click += Clicked;
        try
        {
            TraceInput("ready");
            var wait = Stopwatch.StartNew();
            var start = _playbackState.Position;
            var advanced = false;
            while (clicks < 2 || !_playbackState.IsPaused)
            {
                if (clicks >= 1 && !_playbackState.IsPaused && _playbackState.Position > start + .25) advanced = true;
                await Task.Delay(250);
                if (wait.Elapsed.TotalSeconds >= 120 || DisplayArea.FindAll().Count > 1)
                {
                    TraceInput("timeout or reconnect");
                    throw new InvalidOperationException($"Mouse playback check incomplete: moved={moved} clicks={clicks}");
                }
            }
            Check(moved && advanced, "real mouse hover, resume and manual pause");
        }
        finally
        {
            RootPanel.RemoveHandler(UIElement.PointerMovedEvent, move);
            PlayPauseButton.RemoveHandler(UIElement.PointerPressedEvent, press);
            PlayPauseButton.Click -= Clicked;
        }
    }

    internal async Task VerifyPhysicalOutputAsync(Guid session, bool paused)
    {
        var area = WindowArea;
        // Use a fresh query independent of the player's cached display observer.
        using var probe = DisplayInformation.CreateForDisplayId(area.DisplayId);
        var info = probe.GetAdvancedColorInfo();
        var hdr = info.CurrentAdvancedColorKind == DisplayAdvancedColorKind.HighDynamicRange;
        var service = (MpvVideoPlaybackService)_player;
        App.WriteStartupDiagnostic($"Display {area.DisplayId.Value} {info.CurrentAdvancedColorKind} peak={info.MaxLuminanceInNits} " +
            $"paused={paused} mini={_isMiniMode} current={service.ColorStatus}");
        var timer = Stopwatch.StartNew();
        await UntilAsync(() => _reportedDisplay?.HdrEnabled == hdr &&
            _videoDisplayId?.Value == area.DisplayId.Value &&
            service.ColorStatus is { Source: VideoTransfer.Pq, SourceDepth: 10 } color && color.Hdr10 == hdr &&
            color.Fallback == (hdr ? HdrFallback.None : HdrFallback.SystemSdr) &&
            _playbackState.IsPaused == paused && IsCurrentVideoOutput(_boundVideoOutput) && _swapChainReference != null,
            $"physical output matches display {area.DisplayId.Value} HDR={hdr}", 9000);
        var at = timer.ElapsedMilliseconds;
        var position = _playbackState.Position;
        var frames = service.TestPresentCount;
        await Task.Delay(650);
        var desc = ReadOutputDescription();
        var counters = await service.ReadTestFrameCountersAsync();
        App.WriteStartupDiagnostic($"Output {service.ColorStatus} DXGI={desc.Format} {desc.Width}x{desc.Height} " +
            $"wait={at}ms generation={_boundVideoOutput.Generation} session={service.SessionId} decoder={_playbackState.ActiveHardwareDecoder} " +
            $"position={position:F3}->{_playbackState.Position:F3} presents={frames}->{service.TestPresentCount} mpv={counters}");
        Check(desc.Format == (hdr ? 24u : 87u) && IsCurrentVideoOutput(_boundVideoOutput) &&
            service.SessionId == session && !PlaybackErrorBar.IsOpen && _playbackState.IsPaused == paused &&
            (paused ? Math.Abs(position - _playbackState.Position) < .05 :
                service.TestPresentCount > frames && _playbackState.Position > position),
            "DXGI output, session, transport and frame submission match current screen");
    }

    internal Task CheckScreenTransitionsAsync(bool hotplug) =>
        Environment.GetEnvironmentVariable("KOUKEI_FRAME_TRACE") == "Watch"
            ? VideoFrameTrace.TraceDisplaysAsync(Host, (MpvVideoPlaybackService)_player, () => CheckScreensAsync(hotplug, true))
            : CheckScreensAsync(hotplug, false);

    private async Task CheckScreensAsync(bool hotplug, bool trace)
    {
        var session = _player.SessionId;
        static (DisplayArea Primary, DisplayArea Secondary) Screens()
        {
            var screens = DisplayArea.FindAll();
            Check(screens.Count == 2, "two extended displays");
            return screens[0].IsPrimary ? (screens[0], screens[1]) : (screens[1], screens[0]);
        }
        var (primary, secondary) = Screens();
        async Task MoveAsync(DisplayArea area, bool paused)
        {
            var bounds = area.WorkArea;
            AppWindow.MoveAndResize(new RectInt32(bounds.X + (bounds.Width - 960) / 2,
                bounds.Y + (bounds.Height - 640) / 2, 960, 640));
            await UntilAsync(() => WindowArea.DisplayId.Value == area.DisplayId.Value, "window on target monitor");
            await VerifyPhysicalOutputAsync(session, paused);
        }

        await MoveAsync(primary, false);
        await MoveAsync(secondary, false);
        Check(_monitorProbe is { } probe && probe.LostFrom(new[] { primary }) &&
            !probe.LostFrom(new[] { secondary }), "monitor identity distinguishes current and unrelated disconnects");
        if (hotplug)
        {
            var service = (MpvVideoPlaybackService)_player;
            var initial = (await service.ReadTestFrameCountersAsync()).Split(',');
            App.WriteStartupDiagnostic("HOTPLUG READY - unplug secondary");
            var deadline = Stopwatch.StartNew();
            while (DisplayArea.FindAll().Count != 1)
            {
                if (deadline.Elapsed.TotalMinutes > 5) throw new TimeoutException("unplug secondary");
                if (_playbackState.Position > 50)
                {
                    App.WriteStartupDiagnostic("Restarting short test clip");
                    await _player.SeekAbsoluteAsync(5);
                }
                await Task.Delay(250);
            }
            App.WriteStartupDiagnostic("Secondary disconnected");
            var presenter = (OverlappedPresenter)AppWindow.Presenter;
            await UntilAsync(() => _minimizedForDisplayLoss && _transferringOutput == 0 && _playbackState.IsPaused &&
                presenter.State == OverlappedPresenterState.Minimized, "paused and minimized by screen removal", 10000);
            var lostAt = _playbackState.Position;
            App.WriteStartupDiagnostic($"HOTPLUG MINIMIZED paused at {lostAt:F3}");
            var manual = Environment.GetEnvironmentVariable("KOUKEI_HOTPLUG_POINTER") == "True";
            if (manual)
                await UntilAsync(() => presenter.State != OverlappedPresenterState.Minimized, "manual restore", 120000);
            else presenter.Restore(false);
            await UntilAsync(() => WindowArea.IsPrimary, "restored to remaining screen");
            Check(_playbackState.IsPaused && Math.Abs(_playbackState.Position - lostAt) < .05,
                "restoring the window alone keeps video paused");
            if (manual) await VerifyTransferredPointerAsync();
            await VerifyPhysicalOutputAsync(session, true);
            var unplugPosition = _playbackState.Position;
            App.WriteStartupDiagnostic("HOTPLUG REMOVED - reconnect secondary");
            deadline.Restart();
            while (DisplayArea.FindAll().Count != 2)
            {
                if (deadline.Elapsed.TotalMinutes > 5) throw new TimeoutException("reconnect secondary");
                await Task.Delay(250);
            }
            await Task.Delay(1500);
            var connected = Screens();
            await MoveAsync(connected.Secondary, true);
            Check(Math.Abs(_playbackState.Position - unplugPosition) < .05, "reconnect preserves paused position");
            await _player.SetPausedAsync(false);
            await MoveAsync(connected.Primary, false);
            var final = (await service.ReadTestFrameCountersAsync()).Split(',');
            Check(initial[2] != "" && initial[3] != "" && initial[2] == final[2] && initial[3] == final[3],
                $"no decoder/output drops across unplug and reconnect ({initial[2]}/{initial[3]} -> {final[2]}/{final[3]})");
            return;
        }

        if (trace)
        {
            // Control for the seeks used while waiting for a physical disconnect.
            for (int i = 0; i < 2; i++)
            {
                await _player.SeekAbsoluteAsync(49);
                await UntilAsync(() => _playbackState.Position > 50, "test clip at restart boundary");
                await _player.SeekAbsoluteAsync(5);
                await UntilAsync(() => _playbackState.Position is > 5 and < 10, "test clip restarted");
                await VerifyPhysicalOutputAsync(session, false);
            }
        }
        await MoveAsync(primary, false);
        await _player.SetPausedAsync(true);
        await UntilAsync(() => _playbackState.IsPaused, "paused for cross-screen test");
        var pausedAt = _playbackState.Position;
        await MoveAsync(secondary, true);
        await MoveAsync(primary, true);
        Check(Math.Abs(pausedAt - _playbackState.Position) < .05, "paused position across both displays");
        await EnterMiniModeAsync();
        await _player.SetPausedAsync(false);
        await MoveAsync(secondary, false);
        await MoveAsync(primary, false);
        Check(_isMiniMode, "mini preserved across screens");
        AttachToHost();
        await VerifyPhysicalOutputAsync(session, false);
        await _player.SetPausedAsync(true);
        await UntilAsync(() => _playbackState.IsPaused, "paused for desktop handoff");
        var desktopPosition = _playbackState.Position;
        var renderer = (MpvVideoPlaybackService)_player;
        var primaryKey = renderer.ColorStatus.Display.MonitorKey;
        var profiles = new VideoColorOptions().WithProfile(primaryKey, new(PeakNits: 850, SubtitleWhiteNits: 120));
        await renderer.SetColorOptionsAsync(profiles);
        var primaryHdr = renderer.ColorStatus.Hdr10;
        var primaryColor = await renderer.TestOptionAsync("sub-color");
        await _player.SetAlwaysOnTopAsync(true);
        await UntilAsync(() => _desktopVideo?.AppWindow.IsVisible == true && IsLoaded, "separate desktop PiP ready");
        await MoveAsync(secondary, true);
        var secondaryKey = renderer.ColorStatus.Display.MonitorKey;
        Check(primaryKey.Length > 0 && secondaryKey.Length > 0 && primaryKey != secondaryKey &&
            !renderer.ColorStatus.ManualPeak &&
            DisplayArea.GetFromWindowId(Host.AppWindow.Id, DisplayAreaFallback.Nearest).IsPrimary,
            "desktop PiP follows its own monitor while the host stays on primary");
        var secondaryColor = await renderer.TestOptionAsync("sub-color");
        await renderer.SetColorOptionsAsync(profiles.WithProfile(secondaryKey,
            new(ToneMapping: "mobius") { CurvePercent = 32, PeakDetection = "yes" }));
        await MoveAsync(primary, true);
        Check(await renderer.TestOptionAsync("sub-color") == primaryColor, "restored native subtitle color on primary");
        Check(renderer.ColorStatus is { ManualPeak: true, SubtitleWhiteNits: 120 } &&
            (!renderer.ColorStatus.Hdr10 || renderer.ColorStatus.PeakNits == 850), "primary profile restored on PiP");
        await MoveAsync(secondary, true);
        var restored = await renderer.TestOptionAsync("sub-color");
        App.WriteStartupDiagnostic($"HDR subtitles primary={primaryColor} secondary={secondaryColor} restored={restored}");
        Check(restored == secondaryColor && (!primaryHdr || renderer.ColorStatus.Hdr10 || primaryColor != secondaryColor),
            "native subtitle white follows actual monitor");
        Check(renderer.ColorStatus is { ToneMapping: "mobius", Mapping.Parameter: "0.32", Mapping.PeakDetection: "yes" } &&
            (renderer.ColorStatus.Hdr10 || await renderer.TestOptionAsync("hdr-compute-peak") == "yes"),
            "secondary profile restored on PiP");
        Check(Math.Abs(desktopPosition - _playbackState.Position) < .05, "paused PiP preserves time across both monitors");
        await _player.SetPausedAsync(false);
        await MoveAsync(primary, false);
        await MoveAsync(secondary, false);
        Check(renderer.ColorStatus.ToneMapping == "mobius" && _playbackState.Position > desktopPosition,
            "playing desktop PiP changes output without restarting");
        await _player.SetPausedAsync(true);
        await UntilAsync(() => _playbackState.IsPaused, "paused before returning to host");
        desktopPosition = _playbackState.Position;
        await _player.SetAlwaysOnTopAsync(false);
        await UntilAsync(() => _desktopVideo == null && Host.IsShowingVideo(this), "reattached from secondary");
        await VerifyPhysicalOutputAsync(session, true);
        Check(renderer.ColorStatus.Display.MonitorKey == primaryKey && renderer.ColorStatus.ManualPeak &&
            Math.Abs(desktopPosition - _playbackState.Position) < .05, "host profile and paused position restored");
        await renderer.SetColorOptionsAsync(new());
    }
}
