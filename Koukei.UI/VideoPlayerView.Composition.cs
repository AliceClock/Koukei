using Koukei.Video;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private const string D3D11CompositionVideoOutput = "d3d11-composition";
    private const string LegacyWidVideoOutput = "wid";
    private const string VideoOutputEnvironmentVariable = "KOUKEI_MPV_VIDEO_OUTPUT";
    private static readonly TimeSpan CompositionResizeThrottle = TimeSpan.FromMilliseconds(16);

    private readonly bool _usesD3D11Composition;
    private readonly object _compositionResizeLock = new();
    private bool _shouldApplyInitialVideoSize;
    private bool _hasPendingCompositionResize;
    private bool _isCompositionResizeWorkerRunning;
    private CancellationTokenSource? _compositionResizeCancellation;
    private SizeInt32 _lastCompositionPixelSize;
    private SizeInt32 _pendingCompositionPixelSize;
    private SwapChainReference? _swapChainReference;
    private (Guid SessionId, long Generation) _boundVideoOutput;
    private int _currentVideoPixelHeight;
    private int _currentVideoPixelWidth;

    /// <summary>Width / height of the current picture, or 0 while it is not known yet.</summary>
    internal double VideoAspectRatio => _currentVideoPixelWidth > 0 && _currentVideoPixelHeight > 0
        ? (double)_currentVideoPixelWidth / _currentVideoPixelHeight
        : 0;

    private static bool UseD3D11CompositionVideoOutput()
    {
        var configuredOutput = Environment.GetEnvironmentVariable(VideoOutputEnvironmentVariable);
        return string.IsNullOrWhiteSpace(configuredOutput) ||
            string.Equals(configuredOutput, D3D11CompositionVideoOutput, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(configuredOutput, LegacyWidVideoOutput, StringComparison.OrdinalIgnoreCase);
    }

    private void ResizePlayerSurface()
    {
        if (_usesD3D11Composition)
        {
            ScheduleCompositionSizeUpdate();
            return;
        }

        if (_videoHwnd != IntPtr.Zero)
        {
            NativeMpvHostWindow.ResizeToParent(_hwnd, _videoHwnd);
        }
    }

    private void PlayerWindow_VideoPanelSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_usesD3D11Composition && !_isClosed && !_isClosing)
        {
            ScheduleCompositionSizeUpdate();
        }
    }

    private void PlayerWindow_VideoPanelCompositionScaleChanged(SwapChainPanel sender, object args)
    {
        if (_usesD3D11Composition && !_isClosed && !_isClosing)
        {
            ScheduleDisplayUpdate();
            _ = RebindVideoSurfaceAsync();

            ScheduleCompositionSizeUpdate();
        }
    }

    private void PlayerWindow_SwapChainChanged(object? sender, VideoSwapChainChangedEventArgs args)
    {
        if (_isClosed || _isClosing || !_usesD3D11Composition)
        {
            return;
        }

        var lease = args.AcquireReference();
        var output = (args.SessionId, args.OutputGeneration);
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsCurrentVideoOutput(output))
            {
                lease.Dispose();
                return;
            }
            try
            {
                SetVideoPanelSwapChain(lease);
            }
            catch (Exception ex)
            {
                lease.Dispose();
                _ = HandleSurfaceBindingFailureAsync(output, ex);
                return;
            }

            var previous = _swapChainReference;
            _swapChainReference = lease;
            _boundVideoOutput = output;
            previous?.Dispose();
            AudioFallbackPanel.Visibility = Visibility.Collapsed;
        })) lease.Dispose();
    }

    private bool IsCurrentVideoOutput((Guid SessionId, long Generation) output) =>
        !_isClosed && !_isClosing && output.SessionId == _player.SessionId &&
        output.Generation == _player.OutputGeneration;

    private Task RebindVideoSurfaceAsync(bool enteringMini = false)
    {
        // The renderer may already have replaced the lease while its UI event is queued.
        var output = _boundVideoOutput;
        if (_swapChainReference is null || !IsCurrentVideoOutput(output)) return Task.CompletedTask;
        try
        {
            SetVideoPanelSwapChain(_swapChainReference);
            return Task.CompletedTask;
        }
        catch (Exception error)
        {
            return HandleSurfaceBindingFailureAsync(output, error, enteringMini);
        }
    }

    private async Task HandleSurfaceBindingFailureAsync(
        (Guid SessionId, long Generation) output, Exception error, bool enteringMini = false)
    {
        if (!IsCurrentVideoOutput(output)) return;
        // WinRT can project a rejected surface as E_INVALIDARG or an unsupported operation.
        // Keep unrelated layout and visual-tree errors on the usual reporting path.
        if (error is COMException or ArgumentException or NotSupportedException &&
            _player is IVideoColorOutput { ColorStatus.Hdr10: true } color)
        {
            try
            {
                if (await color.RejectHdrSurfaceAsync(output.SessionId, output.Generation)) return;
            }
            catch (Exception fallbackError)
            {
                Debug.WriteLine($"Cannot switch the rejected HDR surface to SDR: {fallbackError.Message}");
            }
            if (!IsCurrentVideoOutput(output)) return;
        }

        if (enteringMini)
        {
            if (!_isMiniMode) return;
            ExitMiniMode();
            ReportPlaybackError(error);
        }
        else ShowPlaybackFailure(error.Message);
    }

    private void SetVideoPanelSwapChain(SwapChainReference? reference)
    {
        // Leases are bound, replaced and released on the UI thread.
        var swapChain = reference?.DangerousGetHandle() ?? IntPtr.Zero;
        if (_isMiniMode && swapChain != IntPtr.Zero)
        {
            SwapChainPanelHost.SetSwapChain(VideoPanel, IntPtr.Zero);
            _miniVideoSurfaceRenderer ??= new RoundedVideoSurface(MiniVideoSurface);
            _miniVideoSurfaceRenderer.SetSwapChain(swapChain, GetVideoCompositionScaleX(), GetVideoCompositionScaleY());
            UpdateRoundedMiniSurface();
            return;
        }
        _miniVideoSurfaceRenderer?.Clear();
        SwapChainPanelHost.SetSwapChain(
            VideoPanel,
            swapChain,
            GetVideoCompositionScaleX(),
            GetVideoCompositionScaleY());
    }

    private SizeInt32 GetCompositionPixelSize()
    {
        // WinUI's extended title bar can leave the XAML root one physical row
        // short at 150% DPI. In full screen the client is the video viewport.
        if (_isFullScreen && !_isMiniMode && _desktopVideo is null &&
            AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen &&
            AppWindow.ClientSize is { Width: > 0, Height: > 0 } client)
            return client;

        var pixelWidth = VideoPanel.ActualWidth > 0
            ? (int)Math.Round(VideoPanel.ActualWidth * GetVideoCompositionScaleX())
            : AppWindow.Size.Width;
        var pixelHeight = VideoPanel.ActualHeight > 0
            ? (int)Math.Round(VideoPanel.ActualHeight * GetVideoCompositionScaleY())
            : AppWindow.Size.Height;

        return new SizeInt32(Math.Max(1, pixelWidth), Math.Max(1, pixelHeight));
    }

    private double GetVideoCompositionScaleX()
    {
        return VideoPanel.CompositionScaleX is > 0 and var scale
            ? scale
            : RootPanel.XamlRoot?.RasterizationScale is > 0 and var fallbackScale
                ? fallbackScale
                : 1;
    }

    private double GetVideoCompositionScaleY()
    {
        return VideoPanel.CompositionScaleY is > 0 and var scale
            ? scale
            : RootPanel.XamlRoot?.RasterizationScale is > 0 and var fallbackScale
                ? fallbackScale
                : 1;
    }

    private void ScheduleCompositionSizeUpdate()
    {
        if (!_usesD3D11Composition || _isClosed || _isClosing)
        {
            return;
        }

        var size = GetCompositionPixelSize();
        CancellationToken cancellationToken = default;
        var shouldStartWorker = false;

        lock (_compositionResizeLock)
        {
            _pendingCompositionPixelSize = size;
            _hasPendingCompositionResize = true;

            if (!_isCompositionResizeWorkerRunning)
            {
                if (_compositionResizeCancellation is null || _compositionResizeCancellation.IsCancellationRequested)
                {
                    _compositionResizeCancellation?.Dispose();
                    _compositionResizeCancellation = new CancellationTokenSource();
                }

                cancellationToken = _compositionResizeCancellation.Token;
                _isCompositionResizeWorkerRunning = true;
                shouldStartWorker = true;
            }
        }

        if (shouldStartWorker)
        {
            _ = ProcessCompositionSizeUpdatesAsync(cancellationToken);
        }
    }

    private async Task ProcessCompositionSizeUpdatesAsync(CancellationToken cancellationToken)
    {
        var completedNormally = false;

        try
        {
            while (true)
            {
                SizeInt32 size;
                lock (_compositionResizeLock)
                {
                    if (!_hasPendingCompositionResize)
                    {
                        _isCompositionResizeWorkerRunning = false;
                        completedNormally = true;
                        return;
                    }

                    size = _pendingCompositionPixelSize;
                    _hasPendingCompositionResize = false;
                }

                if (_isClosed || _isClosing || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (!IsSamePixelSize(size, _lastCompositionPixelSize))
                {
                    await _player.SetD3D11CompositionSizeAsync(size.Width, size.Height, cancellationToken);
                    _lastCompositionPixelSize = size;
                }

                await Task.Delay(CompositionResizeThrottle, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            if (!completedNormally)
            {
                ResetCompositionResizeWorker(cancellationToken);
            }
        }
    }

    private void ResetCompositionResizeWorker(CancellationToken cancellationToken)
    {
        CancellationToken restartToken = default;
        var shouldRestartWorker = false;

        lock (_compositionResizeLock)
        {
            _isCompositionResizeWorkerRunning = false;

            if (_hasPendingCompositionResize &&
                !_isClosed &&
                !_isClosing &&
                !cancellationToken.IsCancellationRequested &&
                _compositionResizeCancellation is { IsCancellationRequested: false } cancellation)
            {
                restartToken = cancellation.Token;
                _isCompositionResizeWorkerRunning = true;
                shouldRestartWorker = true;
            }
        }

        if (shouldRestartWorker)
        {
            _ = ProcessCompositionSizeUpdatesAsync(restartToken);
        }
    }

    private static bool IsSamePixelSize(SizeInt32 left, SizeInt32 right)
    {
        return left.Width == right.Width && left.Height == right.Height;
    }

    private void PlayerWindow_VideoSizeChanged(object? sender, VideoSizeChangedEventArgs args)
    {
        if (_isClosed ||
            !string.Equals(args.FilePath, _currentMediaPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (args.SessionId != _player.SessionId) return;
            if (_isClosed ||
                !string.Equals(args.FilePath, _currentMediaPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _currentVideoPixelWidth = Math.Max(0, args.PixelWidth);
            _currentVideoPixelHeight = Math.Max(0, args.PixelHeight);
            // The 小窗 tile takes the picture's shape, so it never shows bars.
            if (_isMiniMode) Host.UpdateVideoTileLayout();
            if (!_shouldApplyInitialVideoSize)
            {
                return;
            }

            _shouldApplyInitialVideoSize = false;
            if (_swapChainReference is not null)
            {
                AudioFallbackPanel.Visibility = Visibility.Collapsed;
            }
        });
    }

    private void ReleaseSwapChain()
    {
        if (_swapChainReference is null) return;
        SetVideoPanelSwapChain(null);
        _swapChainReference.Dispose();
        _swapChainReference = null;
        _boundVideoOutput = default;
    }
}
