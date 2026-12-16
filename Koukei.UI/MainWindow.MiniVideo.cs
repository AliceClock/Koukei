using System;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private MiniVideoCorner _miniVideoCorner = MiniVideoCorner.BottomRight;
    private double? _miniVideoPreferredLongEdge;
    private MiniVideoBounds _miniVideoBounds;
    private MiniVideoGesture? _miniVideoGesture;
    private WeakReference<Control>? _videoReturnFocus;
    private ShellView _videoReturnFocusView;

    private sealed record MiniVideoGesture(MiniVideoBounds StartBounds, MiniVideoResizeEdges Edges);

    internal FrameworkElement MiniVideoCoordinateRoot => MiniVideoLayer;

    private static double MiniVideoToken(string key) => (double)Microsoft.UI.Xaml.Application.Current.Resources[key];

    private double MiniVideoPreferredLongEdge => _miniVideoPreferredLongEdge ?? MiniVideoToken(
        Root.ActualWidth < ResponsiveLayout.CompactUpperBound ? "KoukeiMiniVideoWidthCompact" : "KoukeiMiniVideoWidth");

    private void ApplyVideoHostLayout()
    {
        // A host reflow invalidates the bounds captured at the start of a resize.
        _miniVideoGesture = null;
        var view = _videoMini ? _videoView : null;
        var mini = view is not null;
        Grid.SetRow(MiniVideoLayer, mini ? 2 : 0);
        Grid.SetRowSpan(MiniVideoLayer, mini ? 1 : 3);
        VideoHost.HorizontalAlignment = mini ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        VideoHost.VerticalAlignment = mini ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        var radius = mini ? (CornerRadius)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiRadiusCard"] : default;
        VideoFrame.CornerRadius = VideoShadow.CornerRadius = radius;
        RoundedClip.SetCornerRadius(VideoFrame, radius);
        if (view is null)
        {
            VideoHost.Width = VideoHost.Height = double.NaN;
            VideoHost.Margin = new Thickness(0);
            VideoShadow.Visibility = Visibility.Collapsed;
            VideoShadow.Shadow = null;
            VideoShadow.Translation = System.Numerics.Vector3.Zero;
            VideoTileStroke.Visibility = Visibility.Collapsed;
            return;
        }

        ApplyMiniVideoBounds(view, MiniVideoPreferredLongEdge);
        var highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        VideoShadow.Shadow = highContrast ? null : (_videoMiniShadow ??= new ThemeShadow());
        VideoShadow.Translation = highContrast ? System.Numerics.Vector3.Zero : new System.Numerics.Vector3(0, 0, (float)MiniVideoToken("KoukeiMiniVideoElevation"));
        VideoShadow.Visibility = highContrast ? Visibility.Collapsed : Visibility.Visible;
        VideoTileStroke.Visibility = Visibility.Visible;
    }

    private void ApplyMiniVideoBounds(VideoPlayerView view, double longEdge)
    {
        // The floating layer is independent of the page beneath it.
        var compact = MiniVideoLayer.ActualWidth < ResponsiveLayout.CompactUpperBound;
        var stripWidth = MiniVideoToken("KoukeiMiniVideoControlStripMinimumWidth");
        var stripHeight = MiniVideoToken("KoukeiMiniVideoControlStripHeight");
        var area = MiniVideoLayout.AvailableArea(MiniVideoLayer.ActualWidth, MiniVideoLayer.ActualHeight,
            MiniVideoToken(compact ? "KoukeiSpace12" : "KoukeiSpace24"), stripWidth, stripHeight);
        var (bounds, isControlStrip) = MiniVideoLayout.Fit(area, view.VideoAspectRatio, longEdge, _miniVideoCorner,
            MiniVideoToken("KoukeiMiniVideoMinimumPictureWidth"), MiniVideoToken("KoukeiMiniVideoMinimumPictureHeight"),
            stripHeight, stripWidth);
        _miniVideoBounds = bounds;
        VideoHost.Width = bounds.Width;
        VideoHost.Height = bounds.Height;
        VideoHost.Margin = new Thickness(bounds.X, bounds.Y, 0, 0);
        view.UpdateMiniLayout(isControlStrip);
    }

    private void MiniVideoLayer_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateVideoTileLayout();

    internal void BeginMiniVideoResize(MiniVideoResizeEdges edges)
    {
        ResetVideoHostMotion();
        _miniVideoGesture = new(_miniVideoBounds, edges);
    }

    internal void UpdateMiniVideoResize(double dx, double dy)
    {
        if (_miniVideoGesture is not { } gesture || _videoView is null) return;
        var longEdge = MiniVideoLayout.ResizeLongEdge(gesture.StartBounds, gesture.Edges, dx, dy,
            MiniVideoToken("KoukeiMiniVideoMinimumLongEdge"), MiniVideoToken("KoukeiMiniVideoMaximumLongEdge"));
        ApplyMiniVideoBounds(_videoView, longEdge);
    }

    internal void CompleteMiniVideoResize(bool canceled)
    {
        if (_miniVideoGesture is null) return;
        _miniVideoGesture = null;
        // Only a completed resize changes the preference. Cancellation just refits the saved size.
        if (canceled) ApplyVideoHostLayout();
        else _miniVideoPreferredLongEdge = _miniVideoBounds.LongEdge;
    }

    internal void SetMiniVideoCorner(MiniVideoCorner corner)
    {
        _miniVideoCorner = corner;
        ResetVideoHostMotion();
        UpdateVideoTileLayout();
    }

    internal void SetMiniVideoSize(double longEdge)
    {
        _miniVideoPreferredLongEdge = longEdge;
        ResetVideoHostMotion();
        UpdateVideoTileLayout();
    }

    private bool HasVideoHostFocus() => Root.XamlRoot is { } root &&
        IsWithin(FocusManager.GetFocusedElement(root) as DependencyObject, VideoHost);

    private void CaptureVideoReturnFocus()
    {
        if (_view == ShellView.Video) return;
        if (_videoReturnFocusView != _view) _videoReturnFocus = null;
        _videoReturnFocusView = _view;
        if (Root.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is Control control && !IsWithin(control, VideoHost))
            _videoReturnFocus = new(control);
    }

    private void RestoreVideoReturnFocus()
    {
        if (_closing || _closed) return;
        if (_videoReturnFocusView == _view && _videoReturnFocus?.TryGetTarget(out var previous) == true &&
            IsVisibleFocusTarget(previous) && previous.Focus(FocusState.Programmatic)) return;

        Control? fallback = _view switch
        {
            ShellView.Home => _welcome ? WelcomeOpenButton : ContinueCard.Visibility == Visibility.Visible ? ContinueButton : OpenFilesButton,
            ShellView.Audio => FocusManager.FindFirstFocusableElement(AudioFrame) as Control,
            ShellView.Settings => FocusManager.FindFirstFocusableElement(SettingsFrame) as Control,
            _ => null
        };
        if (fallback is null || !fallback.Focus(FocusState.Programmatic))
            SettingsButton.Focus(FocusState.Programmatic);
    }

    private bool IsVisibleFocusTarget(Control control)
    {
        if (!control.IsEnabled) return false;
        for (DependencyObject? current = control; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
            if (ReferenceEquals(current, Root)) return true;
        }

        return false;
    }
}
