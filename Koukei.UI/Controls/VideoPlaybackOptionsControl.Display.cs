using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public sealed partial class VideoPlaybackOptionsControl
{
    private VideoDisplayCapabilities _screen = new();
    private AppWindow? _settingsWindow;
    private DisplayAreaWatcher? _screens;
    private CancellationTokenSource? _counters;
    private bool _paused;

    private void StartDisplayTracking()
    {
        // The player flyout follows the bound video surface. Settings follows its own window
        // even while a detached picture-in-picture is playing on a different screen.
        if (!ShowSynchronization)
        {
            _settingsWindow = AppWindow.GetFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
            _settingsWindow.Changed += SettingsWindow_Changed;
            try
            {
                _screens = DisplayArea.CreateWatcher();
                _screens.Updated += Screens_Changed;
                _screens.Added += Screens_Changed;
                _screens.Removed += Screens_Changed;
                _screens.Start();
            }
            catch (Exception ex) { Debug.WriteLine(ex.Message); }
        }
        RefreshScreen(force: true);
    }

    private void StopDisplayTracking()
    {
        EndComparison();
        StopCounters();
        Calibration.IsExpanded = false;
        StopCalibration();
        if (_settingsWindow != null) _settingsWindow.Changed -= SettingsWindow_Changed;
        _settingsWindow = null;
        if (_screens is not { } screens) return;
        _screens = null;
        screens.Updated -= Screens_Changed;
        screens.Added -= Screens_Changed;
        screens.Removed -= Screens_Changed;
        if (screens.Status is DisplayAreaWatcherStatus.Started or DisplayAreaWatcherStatus.EnumerationCompleted)
            screens.Stop();
    }

    private void SettingsWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if ((args.DidPositionChange || args.DidSizeChange) &&
            sender.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            RefreshScreen(moving: true);
    }

    private ulong _settingsScreen;

    private void Screens_Changed(DisplayAreaWatcher sender, DisplayArea area) =>
        DispatcherQueue.TryEnqueue(() => { if (_screens == sender) RefreshScreen(); });

    private void RefreshScreen(bool force = false, bool moving = false)
    {
        if (_lifetime is null || _player is not IVideoColorOutput output) return;
        var next = output.ColorStatus.Display;
        if (_settingsWindow != null)
            next = VideoPlayerView.ReadSettingsDisplay(_settingsWindow.Id, ref _settingsScreen, moving ? _screen : null);
        if (!force && next == _screen) return;
        _screen = next;
        DisplaySummary.Text = ScreenInfo(next);
        RefreshColorOptions();
        if (next.MonitorKey.Length != 0) ShowModelAsync(next);
    }

    private async void ShowModelAsync(VideoDisplayCapabilities screen)
    {
        var model = await VideoPlayerView.MonitorModelAsync(XamlRoot.ContentIslandEnvironment.AppWindowId, screen.MonitorKey);
        if (screen != _screen || _lifetime == null || string.IsNullOrWhiteSpace(model)) return;
        DisplaySummary.Text = ScreenInfo(screen with { MonitorName = model });
    }

    private string Unknown => _text.GetString("VideoOptions_Missing");
    private string Nits(double? value) => value is > 0 ? FormatNits((int)Math.Round(value.Value)) : Unknown;
    private string Message(string key, params object[] values) => string.Format(_text.GetString("VideoOptions_" + key), values);
    private string ScreenInfo(VideoDisplayCapabilities screen)
    {
        if (screen.QueryFailed) return Message("QueryFailed");
        var name = screen.MonitorName.Length == 0 ? Unknown : screen.MonitorName;
        var mode = screen.HdrEnabled ? Message("On") : Message("Off");
        var text = Message("ScreenInfo", name, mode, Nits(screen.PeakNits), Nits(screen.SdrWhiteNits));
        return screen.MonitorKey.Length == 0 ? text + "\n" + Message("NoIdentity") : text;
    }

    private void RenderDiagnostics(VideoColorStatus status, string source)
    {
        var meta = status.Metadata;
        SourceDetails.Text = status.Source is VideoTransfer.Pq or VideoTransfer.Hlg
            ? Message("Metadata", source, Nits(meta.MasteringPeak), Nits(meta.MaxCll), Nits(meta.MaxFall))
            : source;
        if (meta.DolbyVisionProfile is { } profile)
            SourceDetails.Text += "\n" + Message(profile == 5 ? "Dv5" : "Dv", profile);
        if (meta.Hdr10Plus) SourceDetails.Text += "\n" + Message("HdrPlus");
        var mapping = status.Hdr10 ? "auto" : status.ToneMapping;
        var preset = Array.IndexOf(PresetValues, mapping);
        var label = preset >= 0 ? (string)TonePreset.Items[preset] : (string)ToneMapping.Items[Array.IndexOf(ToneValues, mapping)];
        if (preset < 0 && status.Mapping.Parameter != "default") label += " · " + status.Mapping.Parameter;
        if (status.Mapping.PeakDetection == "yes") label += " · " + Message("DynamicCard/Header");
        var origin = status.ManualPeak ? "Manual" : status.Display.HasPeak ? "Reported" : "Fallback";
        var details = status.Hdr10
            ? Message("Native", Nits(status.PeakNits), Message(origin), Nits(status.SubtitleWhiteNits), label)
            : status.Source is VideoTransfer.Pq or VideoTransfer.Hlg ? Message("Mapped", label) : "SDR · BGRA8";
        OutputDetails.Text = (status.Display.MonitorKey != _screen.MonitorKey ? ScreenInfo(status.Display) + "\n" : "") + details;
    }

    private void RenderComparison(VideoColorStatus status)
    {
        if (!ShowSynchronization) return;
        CompareRow.Visibility = status.Source is VideoTransfer.Pq or VideoTransfer.Hlg ? Visibility.Visible : Visibility.Collapsed;
        CompareButton.IsEnabled = _paused || status.Comparing;
        CompareButton.Content = Message(status.Comparing ? "CompareEnd" :
            status.Hdr10 ? "CompareSdr" : status.Display.HdrEnabled && status.Fallback == HdrFallback.ForcedSdr
                ? "CompareHdr" : "CompareAuto");
        CompareHint.Text = Message(status.Comparing ? "CompareActive" : "CompareHint");
    }

    private async void Compare_Click(object sender, RoutedEventArgs args)
    {
        if (_player is MpvVideoPlaybackService service)
            await RunAsync(_ => service.CompareAsync(_sessionId, !service.ColorStatus.Comparing), "VideoOptions_ColorFailed");
    }

    private async void EndComparison()
    {
        if (!ShowSynchronization || _player is not MpvVideoPlaybackService service || _sessionId == Guid.Empty) return;
        try { await service.CompareAsync(_sessionId, false); }
        catch (Exception error) { Debug.WriteLine(error.Message); }
    }

    private void Details_Expanding(Expander sender, ExpanderExpandingEventArgs args) => StartCounters();
    private void Details_Collapsed(Expander sender, ExpanderCollapsedEventArgs args)
    {
        EndComparison();
        StopCounters();
        Calibration.IsExpanded = false;
    }

    private void StopCounters()
    {
        _counters?.Cancel();
        _counters?.Dispose();
        _counters = null;
    }

    private async void StartCounters()
    {
        if (_player is not MpvVideoPlaybackService service || _lifetime is null || _counters != null) return;
        _counters = new();
        var token = _counters.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var session = service.SessionId;
                if (session != Guid.Empty)
                {
                    var drops = await service.ReadVideoDropsAsync(session, token);
                    if (token.IsCancellationRequested) return;
                    if (session == service.SessionId)
                        FrameDrops.Text = Message("Drops", drops.Decoder?.ToString() ?? Unknown, drops.Output?.ToString() ?? Unknown);
                }
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (InvalidOperationException ex) { Debug.WriteLine(ex.Message); }
    }
}
