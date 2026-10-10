using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Koukei.UI.Helpers;
using System;
using Windows.Foundation;

namespace Koukei.UI.Controls;

public enum MediaWorkspaceView { List, Editor, Full }

/// <summary>Owns only presentation. Slot contents remain in their caller's namescope.</summary>
public sealed partial class KoukeiMediaWorkspaceTemplate : UserControl
{
    public static readonly DependencyProperty ListContentProperty = Slot(nameof(ListContent));
    public static readonly DependencyProperty EditorContentProperty = Slot(nameof(EditorContent));
    public static readonly DependencyProperty FullContentProperty = Slot(nameof(FullContent));
    public static readonly DependencyProperty BreakpointProperty = DependencyProperty.Register(nameof(Breakpoint), typeof(UiBreakpoint), typeof(KoukeiMediaWorkspaceTemplate), new PropertyMetadata(UiBreakpoint.Compact, Changed));
    public static readonly DependencyProperty ActiveViewProperty = DependencyProperty.Register(nameof(ActiveView), typeof(MediaWorkspaceView), typeof(KoukeiMediaWorkspaceTemplate), new PropertyMetadata(MediaWorkspaceView.List, Changed));
    public object? ListContent { get => GetValue(ListContentProperty); set => SetValue(ListContentProperty, value); }
    public object? EditorContent { get => GetValue(EditorContentProperty); set => SetValue(EditorContentProperty, value); }
    public object? FullContent { get => GetValue(FullContentProperty); set => SetValue(FullContentProperty, value); }
    public UiBreakpoint Breakpoint { get => (UiBreakpoint)GetValue(BreakpointProperty); set => SetValue(BreakpointProperty, value); }
    public MediaWorkspaceView ActiveView { get => (MediaWorkspaceView)GetValue(ActiveViewProperty); set => SetValue(ActiveViewProperty, value); }
    public bool IsSplit => ActiveView == MediaWorkspaceView.Editor && Breakpoint >= UiBreakpoint.Expanded;
    public KoukeiMediaWorkspaceTemplate() { InitializeComponent(); Loaded += (_, _) => UpdateLayoutState(); UpdateLayoutState(); }
    private static DependencyProperty Slot(string name) => DependencyProperty.Register(name, typeof(object), typeof(KoukeiMediaWorkspaceTemplate), new PropertyMetadata(null));
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((KoukeiMediaWorkspaceTemplate)sender).UpdateLayoutState();
    private void UpdateLayoutState()
    {
        if (ListHost is null) return;
        var full = ActiveView == MediaWorkspaceView.Full;
        var edit = ActiveView == MediaWorkspaceView.Editor;
        ListHost.Visibility = !full && (!edit || IsSplit) ? Visibility.Visible : Visibility.Collapsed;
        EditorHost.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        FullHost.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        Divider.Visibility = IsSplit ? Visibility.Visible : Visibility.Collapsed;
        ListColumn.Width = IsSplit ? new GridLength((double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceListWidth"]) : new GridLength(1, GridUnitType.Star);
        DividerColumn.Width = IsSplit ? new GridLength((double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceDividerWidth"]) : new GridLength(0);
        EditorColumn.Width = IsSplit ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(EditorHost, IsSplit ? 2 : 0);
    }
}
