using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using System;
using System.Numerics;
using Windows.Foundation;
using AppResources = Microsoft.UI.Xaml.Application;

namespace Koukei.UI.Helpers;

public sealed record LyricFill(int Start, int End, double Fraction);

// Keep one shaped text run. Only the foreground of the current
// run changes on a word tick. Layout and the accessibility tree stay intact.
public static class LyricHighlight
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.RegisterAttached(
        "Fill", typeof(LyricFill), typeof(LyricHighlight), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty AccentProperty = DependencyProperty.RegisterAttached(
        "Accent", typeof(SolidColorBrush), typeof(LyricHighlight), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty InkProperty = DependencyProperty.RegisterAttached(
        "Ink", typeof(SolidColorBrush), typeof(LyricHighlight), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty EmphasisProperty = DependencyProperty.RegisterAttached(
        "Emphasis", typeof(double), typeof(LyricHighlight), new PropertyMetadata(-1d, ChangeEmphasis));

    public static LyricFill? GetFill(DependencyObject target) => target.GetValue(FillProperty) as LyricFill;
    public static void SetFill(DependencyObject target, LyricFill? value) => target.SetValue(FillProperty, value);
    public static SolidColorBrush? GetAccent(DependencyObject target) => target.GetValue(AccentProperty) as SolidColorBrush;
    public static void SetAccent(DependencyObject target, SolidColorBrush value) => target.SetValue(AccentProperty, value);
    public static SolidColorBrush? GetInk(DependencyObject target) => target.GetValue(InkProperty) as SolidColorBrush;
    public static void SetInk(DependencyObject target, SolidColorBrush value) => target.SetValue(InkProperty, value);
    public static double GetEmphasis(DependencyObject target) => (double)target.GetValue(EmphasisProperty);
    public static void SetEmphasis(DependencyObject target, double value) => target.SetValue(EmphasisProperty, value);

    private static void ChangeEmphasis(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var group = (StackPanel)target;
        if ((double)args.OldValue < 0)
        {
            group.SizeChanged += SizeChanged;
            group.EffectiveViewportChanged += ViewportChanged;
        }
        var animate = group.IsLoaded && MotionHelper.AnimationsEnabled &&
            group.DataContext is AudioLyricLineViewModel { AllowMotion: true };
        if (animate)
        {
            var duration = MotionHelper.GetDuration(MotionPreset.Panel);
            group.OpacityTransition ??= new ScalarTransition { Duration = duration };
            group.ScaleTransition ??= new Vector3Transition { Duration = duration };
        }
        else
        {
            group.OpacityTransition = null;
            group.ScaleTransition = null;
        }
        SetPivot(group);
        var opacity = (double)args.NewValue;
        var scale = opacity < 1 ? (float)(double)AppResources.Current.Resources["KoukeiLyricRestScale"] : 1f;
        group.Scale = new Vector3(scale, scale, 1);
        group.Opacity = opacity;
    }

    // The virtualizing panel reports the visible rectangle in row-local DIPs.
    // Fade just the clipped fragment. Never dim a focused or browsed line.
    private static void ViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        var opacity = GetEmphasis(sender);
        if (opacity >= 1 || sender.ActualHeight <= 0) return;
        var view = args.EffectiveViewport;
        var clipped = Math.Max(0, view.Top) + Math.Max(0, sender.ActualHeight - view.Bottom);
        var fraction = Math.Clamp(1 - clipped / sender.ActualHeight, 0, 1);
        sender.Opacity = opacity * fraction * fraction;
    }

    private static void SizeChanged(object sender, SizeChangedEventArgs args) => SetPivot((StackPanel)sender);

    private static void SetPivot(StackPanel group)
    {
        var alignment = (group.DataContext as AudioLyricLineViewModel)?.Alignment;
        var x = alignment switch { TextAlignment.Center => .5, TextAlignment.Right => 1, _ => 0 };
        group.CenterPoint = new Vector3((float)(group.ActualWidth * x), (float)group.ActualHeight / 2, 0);
    }

    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var text = (TextBlock)target;
        if (args.Property == FillProperty)
        {
            if (args.OldValue == null) text.SizeChanged += LineResized;
            if (args.NewValue == null) text.SizeChanged -= LineResized;
        }
        Paint(text);
    }

    private static void LineResized(object sender, SizeChangedEventArgs args) => Paint((TextBlock)sender);

    private static void Paint(TextBlock text)
    {
        if (GetInk(text) is not { } ink) return;
        if (GetFill(text) is not { } fill || GetAccent(text) is not { } accent ||
            text.RenderSize.Width <= 0 || fill.End > text.Text.Length || text.Inlines.Count == 0)
        {
            text.TextHighlighters.Clear();
            text.Foreground = ink;
            return;
        }
        if (fill.Fraction >= 1 && fill.End == text.Text.Length)
        {
            text.TextHighlighters.Clear();
            text.Foreground = accent;
            return;
        }

        // Offsets inside the Run count actual UTF-16 characters. TextBlock
        // positions also count the enclosing paragraph and run boundaries.
        var origin = text.Inlines[0].ContentStart;
        Rect Caret(int index) => origin.GetPositionAtOffset(index, LogicalDirection.Forward)?
            .GetCharacterRect(LogicalDirection.Forward) ?? default;
        var start = Caret(fill.Start);
        var end = Caret(fill.End);
        if (fill.Fraction < 1 && end.X > start.X && Math.Abs(Caret(text.Text.Length).Y - Caret(0).Y) < 1)
        {
            if (text.TextHighlighters.Count > 0) text.TextHighlighters.Clear();
            var x = start.X + (end.X - start.X) * fill.Fraction;
            var feather = Math.Min(text.FontSize * .4, (end.X - start.X) / 2);
            if (text.Foreground is not LinearGradientBrush brush)
            {
                brush = new LinearGradientBrush();
                brush.GradientStops.Add(new GradientStop { Offset = 0, Color = accent.Color });
                brush.GradientStops.Add(new GradientStop { Offset = 1, Color = ink.Color });
                text.Foreground = brush;
            }
            else
            {
                brush.GradientStops[0].Color = accent.Color;
                brush.GradientStops[1].Color = ink.Color;
            }
            // ActualWidth on TextBlock reports the ink's desired width. The
            // gradient spans the entire arranged slot, including alignment space.
            brush.StartPoint = new Point((x - feather) / text.RenderSize.Width, 0);
            brush.EndPoint = new Point((x + feather) / text.RenderSize.Width, 0);
            return;
        }

        // A single horizontal gradient would also light up the next wrapped line.
        if (text.TextHighlighters.Count == 1 && text.TextHighlighters[0].Ranges[0].Length == fill.End &&
            text.TextHighlighters[0].Foreground == accent && text.Foreground == ink) return;
        text.TextHighlighters.Clear();
        text.Foreground = ink;
        var marker = new TextHighlighter
        {
            Foreground = accent,
            Background = (SolidColorBrush)AppResources.Current.Resources["KoukeiGlassClearBrush"]
        };
        marker.Ranges.Add(new TextRange { StartIndex = 0, Length = fill.End });
        text.TextHighlighters.Add(marker);
    }
}
