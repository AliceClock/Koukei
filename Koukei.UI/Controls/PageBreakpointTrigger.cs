using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;

namespace Koukei.UI.Controls;

/// <summary>Uses the owning PageScaffold's content breakpoint instead of window width.</summary>
public sealed class PageBreakpointTrigger : StateTriggerBase
{
    public static readonly DependencyProperty BreakpointProperty = DependencyProperty.Register(
        nameof(Breakpoint), typeof(UiBreakpoint), typeof(PageBreakpointTrigger),
        new PropertyMetadata(UiBreakpoint.Compact, OnRangeChanged));

    public static readonly DependencyProperty MinBreakpointProperty = DependencyProperty.Register(
        nameof(MinBreakpoint), typeof(UiBreakpoint), typeof(PageBreakpointTrigger),
        new PropertyMetadata(UiBreakpoint.Compact, OnRangeChanged));

    public static readonly DependencyProperty MaxBreakpointProperty = DependencyProperty.Register(
        nameof(MaxBreakpoint), typeof(UiBreakpoint), typeof(PageBreakpointTrigger),
        new PropertyMetadata(UiBreakpoint.Wide, OnRangeChanged));

    public PageBreakpointTrigger() => UpdateActive();

    public UiBreakpoint Breakpoint
    {
        get => (UiBreakpoint)GetValue(BreakpointProperty);
        set => SetValue(BreakpointProperty, value);
    }

    public UiBreakpoint MinBreakpoint
    {
        get => (UiBreakpoint)GetValue(MinBreakpointProperty);
        set => SetValue(MinBreakpointProperty, value);
    }

    public UiBreakpoint MaxBreakpoint
    {
        get => (UiBreakpoint)GetValue(MaxBreakpointProperty);
        set => SetValue(MaxBreakpointProperty, value);
    }

    private static void OnRangeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((PageBreakpointTrigger)sender).UpdateActive();

    private void UpdateActive() => SetActive(Breakpoint >= MinBreakpoint && Breakpoint <= MaxBreakpoint);
}
