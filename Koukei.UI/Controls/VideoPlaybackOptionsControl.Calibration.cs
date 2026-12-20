using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public sealed partial class VideoPlaybackOptionsControl
{
    // A paused video-only chart uses the same mpv target and swap chain as playback.
    // It never enters the user's queue, audio session, history or media controls.
    private MpvVideoPlaybackService? _chart;
    private CancellationTokenSource? _chartLifetime;
    private SwapChainReference? _chartLease;
    private bool _chartReady;

    private async void Calibration_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (_lifetime is null || _chart != null) return;
        var chart = _chart = new(HardwareDecodingMode.Software);
        _chartLifetime = new();
        var token = _chartLifetime.Token;
        CalibrationState.Text = Message("ChartLoading");
        chart.SwapChainChanged += Chart_Changed;
        chart.ColorStatusChanged += Chart_StatusChanged;
        try
        {
            await chart.PrepareLoadAsync(true, token);
            await chart.SetDisplayAsync(_screen, token);
            await chart.SetColorOptionsAsync(_options.Current.VideoColor, token);
            await chart.PlayWithD3D11CompositionAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "HdrCalibration.mkv"),
                640, 320, token);
            await chart.GetTracksAsync(token);
            if (token.IsCancellationRequested) return;
            _chartReady = true;
            UpdateCalibration();
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) ChartFailed(ex);
        }
    }

    private void Chart_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Width > 0) ((SwapChainPanel)sender).Height = args.NewSize.Width / 2;
    }

    private async void UpdateCalibration()
    {
        if (!_chartReady || _chart is not { } chart || _chartLifetime == null) return;
        var token = _chartLifetime.Token;
        try
        {
            await chart.SetDisplayAsync(_screen, token);
            await chart.SetColorOptionsAsync(_options.Current.VideoColor, token);
            if (!token.IsCancellationRequested) RenderChartStatus();
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) ChartFailed(ex);
        }
    }

    private void Chart_StatusChanged(object? sender, EventArgs args) =>
        DispatcherQueue.TryEnqueue(() => { if (sender == _chart) RenderChartStatus(); });

    private void RenderChartStatus()
    {
        if (_chart?.ColorStatus is not { Source: VideoTransfer.Pq } status) return;
        CalibrationState.Text = status.Hdr10 ? Message("ChartHdr", Nits(status.PeakNits)) : Message("ChartSdr");
    }

    private void Chart_Changed(object? sender, VideoSwapChainChangedEventArgs args)
    {
        var lease = args.AcquireReference();
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            if (_chart == null || sender != _chart || args.OutputGeneration != _chart.OutputGeneration)
            {
                lease.Dispose();
                return;
            }
            try
            {
                SwapChainPanelHost.SetSwapChain(ChartPanel, lease.DangerousGetHandle());
                _chartLease?.Dispose();
                _chartLease = lease;
            }
            catch (Exception ex)
            {
                lease.Dispose();
                ChartFailed(ex);
            }
        })) lease.Dispose();
    }

    private void ChartFailed(Exception error)
    {
        App.WriteStartupDiagnostic("HDR calibration unavailable.", error);
        CalibrationState.Text = Message("ChartError");
        StopCalibration();
    }

    private void Calibration_Collapsed(Expander sender, ExpanderCollapsedEventArgs args) => StopCalibration();

    private async void StopCalibration()
    {
        if (_chart is not { } chart) return;
        _chart = null;
        _chartReady = false;
        chart.SwapChainChanged -= Chart_Changed;
        chart.ColorStatusChanged -= Chart_StatusChanged;
        _chartLifetime?.Cancel();
        _chartLifetime?.Dispose();
        _chartLifetime = null;
        try
        {
            SwapChainPanelHost.SetSwapChain(ChartPanel, IntPtr.Zero);
        }
        finally
        {
            _chartLease?.Dispose();
            _chartLease = null;
            await chart.DisposeAsync();
        }
    }
}
