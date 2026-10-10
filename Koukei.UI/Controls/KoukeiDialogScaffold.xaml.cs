using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public enum DialogLayoutProfile
{
    Compact,
    Standard,
    Wide
}

public sealed partial class KoukeiDialogScaffold : UserControl
{
    public static readonly DependencyProperty NoticeContentProperty = RegisterSlot(nameof(NoticeContent));
    public static readonly DependencyProperty IsNoticeVisibleProperty = DependencyProperty.Register(
        nameof(IsNoticeVisible), typeof(bool), typeof(KoukeiDialogScaffold), new PropertyMetadata(true, OnSlotChanged));
    public static readonly DependencyProperty BodyProperty = RegisterSlot(nameof(Body));
    public static readonly DependencyProperty ProgressContentProperty = RegisterSlot(nameof(ProgressContent));
    public static readonly DependencyProperty FooterContentProperty = RegisterSlot(nameof(FooterContent));
    public static readonly DependencyProperty LayoutProfileProperty = DependencyProperty.Register(
        nameof(LayoutProfile), typeof(DialogLayoutProfile), typeof(KoukeiDialogScaffold),
        new PropertyMetadata(DialogLayoutProfile.Compact, OnLayoutProfileChanged));
    public static readonly DependencyProperty BreakpointProperty = DependencyProperty.Register(
        nameof(Breakpoint), typeof(UiBreakpoint), typeof(KoukeiDialogScaffold),
        new PropertyMetadata(UiBreakpoint.Expanded));

    public KoukeiDialogScaffold()
    {
        InitializeComponent();
        UpdateSlots();
        ApplyLayout(ActualWidth);
    }

    public object? NoticeContent { get => GetValue(NoticeContentProperty); set => SetValue(NoticeContentProperty, value); }
    public bool IsNoticeVisible { get => (bool)GetValue(IsNoticeVisibleProperty); set => SetValue(IsNoticeVisibleProperty, value); }
    public object? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
    public object? ProgressContent { get => GetValue(ProgressContentProperty); set => SetValue(ProgressContentProperty, value); }
    public object? FooterContent { get => GetValue(FooterContentProperty); set => SetValue(FooterContentProperty, value); }
    public DialogLayoutProfile LayoutProfile { get => (DialogLayoutProfile)GetValue(LayoutProfileProperty); set => SetValue(LayoutProfileProperty, value); }
    public UiBreakpoint Breakpoint { get => (UiBreakpoint)GetValue(BreakpointProperty); private set => SetValue(BreakpointProperty, value); }

    private static DependencyProperty RegisterSlot(string name) => DependencyProperty.Register(
        name, typeof(object), typeof(KoukeiDialogScaffold), new PropertyMetadata(null, OnSlotChanged));

    private static void OnSlotChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiDialogScaffold scaffold && scaffold.LayoutRoot is not null)
        {
            scaffold.UpdateSlots();
        }
    }

    private static void OnLayoutProfileChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiDialogScaffold scaffold && scaffold.LayoutRoot is not null)
        {
            scaffold.ApplyLayout(scaffold.ActualWidth);
        }
    }

    private void DialogRoot_Loaded(object sender, RoutedEventArgs e) => ApplyLayout(ActualWidth);
    private void DialogRoot_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width);

    private void ApplyLayout(double width)
    {
        Breakpoint = ResponsiveLayout.Resolve(width);
        MaxWidth = ResourceDouble(LayoutProfile switch
        {
            DialogLayoutProfile.Standard => "KoukeiDialogStandardMaxWidth",
            DialogLayoutProfile.Wide => "KoukeiDialogWideMaxWidth",
            _ => "KoukeiDialogCompactMaxWidth"
        });
    }

    private void UpdateSlots()
    {
        var noticeVisible = NoticeContent is not null && IsNoticeVisible;
        NoticeHost.Visibility = noticeVisible ? Visibility.Visible : Visibility.Collapsed;
        ProgressHost.Visibility = ProgressContent is null ? Visibility.Collapsed : Visibility.Visible;
        FooterHost.Visibility = FooterContent is null ? Visibility.Collapsed : Visibility.Visible;
        BodyHost.Margin = noticeVisible ? new Thickness(0, ResourceDouble("KoukeiSpace12"), 0, 0) : default;
        ProgressHost.Margin = ProgressContent is null ? default : new Thickness(0, 12, 0, 0);
        FooterHost.Margin = FooterContent is null ? default : new Thickness(0, 16, 0, 0);
    }

    private static double ResourceDouble(string key) =>
        Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out var value) && value is double number
            ? number
            : double.PositiveInfinity;
}
