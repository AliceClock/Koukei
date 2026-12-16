using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using WinRT;

namespace Koukei.UI.Helpers;

/// <summary>
/// Presents an existing composition swap chain with a rounded clip on its own visual. All members run on the
/// host's UI thread. The caller detaches the native SwapChainPanel before binding this surface.
/// Playback and the renderer keep their existing device, render thread and swap chain.
/// </summary>
internal sealed class RoundedVideoSurface : IDisposable
{
    private readonly FrameworkElement _host;
    private readonly Compositor _compositor;
    private readonly CompositionSurfaceBrush _brush;
    private readonly RectangleClip _clip;
    private readonly SpriteVisual _visual;
    private ICompositionSurface? _surface;
    private IntPtr _swapChain;
    private bool _disposed;

    public RoundedVideoSurface(FrameworkElement host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        VerifyAccess();
        _compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        try
        {
            _brush = _compositor.CreateSurfaceBrush();
            // The visual/clip are in DIPs. The swap chain still needs its inverse-DPI matrix
            // to map physical pixels into this surface; Stretch does not replace that mapping.
            _brush.Stretch = CompositionStretch.Fill;
            _clip = _compositor.CreateRectangleClip();
            _visual = _compositor.CreateSpriteVisual();
            _visual.Clip = _clip;
        }
        catch
        {
            _visual?.Dispose();
            _clip?.Dispose();
            _brush?.Dispose();
            throw;
        }
    }

    public void SetSwapChain(IntPtr swapChain, double compositionScaleX = 1, double compositionScaleY = 1)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (swapChain == IntPtr.Zero)
        {
            Clear();
            return;
        }

        SwapChainPanelHost.TrySetSwapChainScaleTransform(swapChain, compositionScaleX, compositionScaleY);
        if (_swapChain == swapChain) return;
        if (ElementCompositionPreview.GetElementChildVisual(_host) is { } child && !ReferenceEquals(child, _visual))
            throw new InvalidOperationException("The rounded video host already contains a composition visual.");

        // A separate owned reference keeps this helper valid even if the caller replaces its lease.
        // The projected surface and the native brush also manage their own COM references.
        Marshal.AddRef(swapChain);
        IntPtr surfacePointer = IntPtr.Zero;
        try
        {
            _compositor.As<ICompositorSwapChainInterop>()
                .CreateCompositionSurfaceForSwapChain(swapChain, out surfacePointer);
            if (surfacePointer == IntPtr.Zero)
                throw new InvalidOperationException("The compositor did not create a video surface.");
            var surface = MarshalInterface<ICompositionSurface>.FromAbi(surfacePointer);
            _brush.Surface = surface;
            _visual.Brush = _brush;
            ElementCompositionPreview.SetElementChildVisual(_host, _visual);
            var previous = _swapChain;
            _swapChain = swapChain;
            _surface = surface;
            swapChain = IntPtr.Zero; // ownership transferred to the field
            if (previous != IntPtr.Zero) Marshal.Release(previous);
        }
        finally
        {
            // FromAbi takes its own reference. Never ReleaseComObject a CsWinRT projection.
            if (surfacePointer != IntPtr.Zero) Marshal.Release(surfacePointer);
            if (swapChain != IntPtr.Zero) Marshal.Release(swapChain);
        }
    }

    public void Update(double width, double height, double radius)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        var size = new Vector2(ToDimension(width), ToDimension(height));
        var rounded = Math.Clamp(ToDimension(radius), 0, Math.Min(size.X, size.Y) / 2);
        _visual.Size = size;
        _clip.Left = _clip.Top = 0;
        _clip.Right = size.X;
        _clip.Bottom = size.Y;
        _clip.TopLeftRadius = _clip.TopRightRadius = _clip.BottomLeftRadius = _clip.BottomRightRadius = new Vector2(rounded);
    }

    public void Clear()
    {
        VerifyAccess();
        if (!_disposed) DetachSurface();
    }

    private void DetachSurface()
    {
        if (ReferenceEquals(ElementCompositionPreview.GetElementChildVisual(_host), _visual))
            ElementCompositionPreview.SetElementChildVisual(_host, null);
        _visual.Brush = null;
        _brush.Surface = null;
        // ICompositionSurface is not IClosable. Release our projected reference after detaching the
        // native brush; its remaining wrapper lifetime is managed by CsWinRT, not COM RCW APIs.
        _surface = null;
        var previous = _swapChain;
        _swapChain = IntPtr.Zero;
        if (previous != IntPtr.Zero) Marshal.Release(previous);
    }

    public void Dispose()
    {
        if (_disposed) return;
        VerifyAccess();
        try
        {
            DetachSurface();
        }
        finally
        {
            _disposed = true;
            _visual.Clip = null;
            _visual.Dispose();
            _clip.Dispose();
            _brush.Dispose();
        }
    }

    private void VerifyAccess()
    {
        if (!_host.DispatcherQueue.HasThreadAccess)
            throw new InvalidOperationException("The video surface must be accessed on its host's UI thread.");
    }

    private static float ToDimension(double value) =>
        double.IsFinite(value) && value > 0 ? (float)Math.Min(value, 1_000_000) : 0;

    // Microsoft.UI.Composition.Interop.h in Windows App SDK 2.7:
    // IUnknown + ICompositorInterop.CreateGraphicsDevice + the two swap-chain methods.
    // This is not the similarly named Windows.UI.Composition (UWP) interface.
    [ComImport]
    [Guid("FC084699-67D8-40E1-ADE7-08901D84FFDA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorSwapChainInterop
    {
        void CreateGraphicsDevice(IntPtr renderingDevice, out IntPtr result);
        void CreateCompositionSurfaceForHandle(IntPtr swapChain, out IntPtr result);
        void CreateCompositionSurfaceForSwapChain(IntPtr swapChain, out IntPtr result);
    }
}
