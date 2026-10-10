using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public sealed partial class KoukeiSectionHeader : UserControl
{
    public static readonly DependencyProperty TitleContentProperty = RegisterSlot(nameof(TitleContent));
    public static readonly DependencyProperty SubtitleContentProperty = RegisterSlot(nameof(SubtitleContent));
    public static readonly DependencyProperty ActionsContentProperty = RegisterSlot(nameof(ActionsContent));

    public KoukeiSectionHeader()
    {
        InitializeComponent();
        UpdateSlots();
    }

    public object? TitleContent { get => GetValue(TitleContentProperty); set => SetValue(TitleContentProperty, value); }
    public object? SubtitleContent { get => GetValue(SubtitleContentProperty); set => SetValue(SubtitleContentProperty, value); }
    public object? ActionsContent { get => GetValue(ActionsContentProperty); set => SetValue(ActionsContentProperty, value); }

    private static DependencyProperty RegisterSlot(string name) => DependencyProperty.Register(
        name, typeof(object), typeof(KoukeiSectionHeader), new PropertyMetadata(null, OnSlotChanged));

    private static void OnSlotChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiSectionHeader header && header.LayoutRoot is not null)
        {
            header.UpdateSlots();
        }
    }

    private void SectionRoot_Loaded(object sender, RoutedEventArgs e) => ApplyLayout(ActualWidth);
    private void SectionRoot_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width);

    private void ApplyLayout(double width)
    {
        var compact = ResponsiveLayout.Resolve(width) == UiBreakpoint.Compact;
        Grid.SetRow(ActionsHost, compact ? 1 : 0);
        Grid.SetColumn(ActionsHost, compact ? 0 : 1);
        Grid.SetColumnSpan(ActionsHost, compact ? 2 : 1);
        ActionsHost.Margin = ActionsContent is not null && TextHost.Visibility == Visibility.Visible
            ? compact ? new Thickness(0, 12, 0, 0) : new Thickness(16, 0, 0, 0)
            : default;
    }

    private void UpdateSlots()
    {
        TitleHost.Visibility = TitleContent is null ? Visibility.Collapsed : Visibility.Visible;
        SubtitleHost.Visibility = SubtitleContent is null ? Visibility.Collapsed : Visibility.Visible;
        TextHost.Visibility = TitleContent is null && SubtitleContent is null ? Visibility.Collapsed : Visibility.Visible;
        ActionsHost.Visibility = ActionsContent is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyLayout(ActualWidth);
    }
}
