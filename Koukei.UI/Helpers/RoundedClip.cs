using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace Koukei.UI.Helpers;

/// <summary>Clips artwork and its overlays together at the arranged size, including transformed children.</summary>
public static class RoundedClip
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
        "CornerRadius", typeof(CornerRadius), typeof(RoundedClip),
        new PropertyMetadata(default(CornerRadius), OnCornerRadiusChanged));

    private static readonly DependencyProperty ClipProperty = DependencyProperty.RegisterAttached(
        "Clip", typeof(RectangleClip), typeof(RoundedClip), new PropertyMetadata(null));

    public static CornerRadius GetCornerRadius(DependencyObject element) => (CornerRadius)element.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject element, CornerRadius value) => element.SetValue(CornerRadiusProperty, value);

    private static void OnCornerRadiusChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not FrameworkElement element) return;
        element.Loaded -= OnLoaded;
        element.Unloaded -= OnUnloaded;
        if (GetCornerRadius(element) == default(CornerRadius))
        {
            OnUnloaded(element, new RoutedEventArgs());
            return;
        }
        element.Loaded += OnLoaded;
        element.Unloaded += OnUnloaded;
        if (element.IsLoaded) Attach(element);
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Attach((FrameworkElement)sender);

    private static void Attach(FrameworkElement element)
    {
        element.SizeChanged -= OnSizeChanged;
        element.SizeChanged += OnSizeChanged;
        Update(element);
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs args) => Update((FrameworkElement)sender);

    private static void OnUnloaded(object sender, RoutedEventArgs args)
    {
        var element = (FrameworkElement)sender;
        element.SizeChanged -= OnSizeChanged;
        if (element.GetValue(ClipProperty) is not RectangleClip clip) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (visual.Clip == clip) visual.Clip = null;
        element.ClearValue(ClipProperty);
        clip.Dispose();
    }

    private static void Update(FrameworkElement element)
    {
        var width = (float)element.ActualWidth;
        var height = (float)element.ActualHeight;
        if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (element.GetValue(ClipProperty) is not RectangleClip clip)
        {
            clip = visual.Compositor.CreateRectangleClip();
            element.SetValue(ClipProperty, clip);
            visual.Clip = clip;
        }

        var radius = GetCornerRadius(element);
        var limit = Math.Min(width, height) / 2;
        Vector2 Clamp(double value) => new((float)Math.Clamp(value, 0, limit));
        clip.Left = clip.Top = 0;
        clip.Right = width;
        clip.Bottom = height;
        clip.TopLeftRadius = Clamp(radius.TopLeft);
        clip.TopRightRadius = Clamp(radius.TopRight);
        clip.BottomLeftRadius = Clamp(radius.BottomLeft);
        clip.BottomRightRadius = Clamp(radius.BottomRight);
    }
}
