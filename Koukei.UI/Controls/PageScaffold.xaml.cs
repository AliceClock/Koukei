using System;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public enum PageLayoutProfile
{
    Standard,
    Reading,
    Workspace,
    Detail
}

public enum PageBodyPaddingMode
{
    Page,
    Content,
    Horizontal,
    None
}

public sealed class ResponsiveLayoutChangedEventArgs : EventArgs
{
    public ResponsiveLayoutChangedEventArgs(UiBreakpoint breakpoint)
    {
        Breakpoint = breakpoint;
    }

    public UiBreakpoint Breakpoint { get; }
}

public sealed partial class PageScaffold : UserControl
{
    private UiBreakpoint? _appliedBreakpoint;
    private UiBreakpoint? _breakpointOverride;

    public static readonly DependencyProperty TitleContentProperty = RegisterSlot(nameof(TitleContent));
    public static readonly DependencyProperty BannerContentProperty = RegisterSlot(nameof(BannerContent));
    public static readonly DependencyProperty PrimaryCommandsContentProperty = RegisterSlot(nameof(PrimaryCommandsContent));
    public static readonly DependencyProperty UtilityCommandsContentProperty = RegisterSlot(nameof(UtilityCommandsContent));
    public static readonly DependencyProperty OptionsContentProperty = RegisterSlot(nameof(OptionsContent));
    public static readonly DependencyProperty SupplementalContentProperty = RegisterSlot(nameof(SupplementalContent));
    public static readonly DependencyProperty NoticeContentProperty = RegisterSlot(nameof(NoticeContent));
    public static readonly DependencyProperty IsNoticeVisibleProperty = DependencyProperty.Register(
        nameof(IsNoticeVisible), typeof(bool), typeof(PageScaffold), new PropertyMetadata(true, OnSlotChanged));
    public static readonly DependencyProperty BodyProperty = RegisterSlot(nameof(Body));
    public static readonly DependencyProperty StatusContentProperty = RegisterSlot(nameof(StatusContent));
    public static readonly DependencyProperty FooterActionsContentProperty = RegisterSlot(nameof(FooterActionsContent));
    public static readonly DependencyProperty FooterContentProperty = RegisterSlot(nameof(FooterContent));
    public static readonly DependencyProperty OverlayContentProperty = RegisterSlot(nameof(OverlayContent));

    public static readonly DependencyProperty LayoutProfileProperty = DependencyProperty.Register(
        nameof(LayoutProfile), typeof(PageLayoutProfile), typeof(PageScaffold),
        new PropertyMetadata(PageLayoutProfile.Standard, OnLayoutPropertyChanged));

    public static readonly DependencyProperty BodyPaddingModeProperty = DependencyProperty.Register(
        nameof(BodyPaddingMode), typeof(PageBodyPaddingMode), typeof(PageScaffold),
        new PropertyMetadata(PageBodyPaddingMode.Content, OnLayoutPropertyChanged));

    public static readonly DependencyProperty SupplementalContentSpacingProperty = DependencyProperty.Register(
        nameof(SupplementalContentSpacing), typeof(double), typeof(PageScaffold),
        new PropertyMetadata(16d, OnLayoutPropertyChanged));

    public static readonly DependencyProperty BreakpointProperty = DependencyProperty.Register(
        nameof(Breakpoint), typeof(UiBreakpoint), typeof(PageScaffold),
        new PropertyMetadata(UiBreakpoint.Expanded));
    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        nameof(ViewportHeight), typeof(double), typeof(PageScaffold), new PropertyMetadata(0d));

    public PageScaffold()
    {
        InitializeComponent();
        UpdateSlotVisibility();
    }

    public event EventHandler<ResponsiveLayoutChangedEventArgs>? ResponsiveLayoutChanged;

    public object? TitleContent { get => GetValue(TitleContentProperty); set => SetValue(TitleContentProperty, value); }
    public object? BannerContent { get => GetValue(BannerContentProperty); set => SetValue(BannerContentProperty, value); }
    public object? PrimaryCommandsContent { get => GetValue(PrimaryCommandsContentProperty); set => SetValue(PrimaryCommandsContentProperty, value); }
    public object? UtilityCommandsContent { get => GetValue(UtilityCommandsContentProperty); set => SetValue(UtilityCommandsContentProperty, value); }
    public object? OptionsContent { get => GetValue(OptionsContentProperty); set => SetValue(OptionsContentProperty, value); }
    public object? SupplementalContent { get => GetValue(SupplementalContentProperty); set => SetValue(SupplementalContentProperty, value); }
    public object? NoticeContent { get => GetValue(NoticeContentProperty); set => SetValue(NoticeContentProperty, value); }
    public bool IsNoticeVisible { get => (bool)GetValue(IsNoticeVisibleProperty); set => SetValue(IsNoticeVisibleProperty, value); }
    public object? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
    public object? StatusContent { get => GetValue(StatusContentProperty); set => SetValue(StatusContentProperty, value); }
    public object? FooterActionsContent { get => GetValue(FooterActionsContentProperty); set => SetValue(FooterActionsContentProperty, value); }
    public object? FooterContent { get => GetValue(FooterContentProperty); set => SetValue(FooterContentProperty, value); }
    public object? OverlayContent { get => GetValue(OverlayContentProperty); set => SetValue(OverlayContentProperty, value); }

    public PageLayoutProfile LayoutProfile { get => (PageLayoutProfile)GetValue(LayoutProfileProperty); set => SetValue(LayoutProfileProperty, value); }
    public PageBodyPaddingMode BodyPaddingMode { get => (PageBodyPaddingMode)GetValue(BodyPaddingModeProperty); set => SetValue(BodyPaddingModeProperty, value); }
    public double SupplementalContentSpacing { get => (double)GetValue(SupplementalContentSpacingProperty); set => SetValue(SupplementalContentSpacingProperty, value); }
    public UiBreakpoint Breakpoint { get => (UiBreakpoint)GetValue(BreakpointProperty); private set => SetValue(BreakpointProperty, value); }
    public double ViewportHeight { get => (double)GetValue(ViewportHeightProperty); private set => SetValue(ViewportHeightProperty, value); }

    public void SetStatusSummary(string text) => DefaultFooter.SetSummary(text);
    public void ShowStatusBusy(string text) => DefaultFooter.ShowBusy(text);
    public void ShowStatusTransient(string text, TimeSpan? duration = null) => DefaultFooter.ShowTransient(text, duration);
    public void ClearStatusOverride() => DefaultFooter.ClearOverride();

    internal void SetBreakpointOverride(UiBreakpoint breakpoint)
    {
        if (_breakpointOverride == breakpoint)
        {
            return;
        }

        _breakpointOverride = breakpoint;
        UpdateLayout(ActualWidth, notifyResponsiveLayout: true);
    }

    private static DependencyProperty RegisterSlot(string name) => DependencyProperty.Register(
        name, typeof(object), typeof(PageScaffold), new PropertyMetadata(null, OnSlotChanged));

    private static void OnSlotChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is PageScaffold scaffold && scaffold.ContentAxis is not null)
        {
            scaffold.UpdateSlotVisibility();
            scaffold.UpdateLayout(scaffold.ActualWidth);
        }
    }

    private static void OnLayoutPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is PageScaffold scaffold && scaffold.ContentAxis is not null)
        {
            scaffold.UpdateLayout(scaffold.ActualWidth);
        }
    }

    private void ScaffoldRoot_Loaded(object sender, RoutedEventArgs e) =>
        UpdateLayout(ActualWidth, notifyResponsiveLayout: true);

    private void ScaffoldRoot_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayout(e.NewSize.Width);

    private void UpdateLayout(double width, bool notifyResponsiveLayout = false)
    {
        ViewportHeight = ActualHeight;
        if (!double.IsFinite(width) || width <= 0)
        {
            return;
        }

        var contentMaxWidth = LayoutProfile switch
        {
            PageLayoutProfile.Standard => ResourceDouble("KoukeiPageContentMaxWidth"),
            PageLayoutProfile.Reading => ResourceDouble("KoukeiReadingContentMaxWidth"),
            _ => double.PositiveInfinity
        };
        // Reading and Standard pages can be narrower than their host window.
        width = Math.Min(width, contentMaxWidth);
        var breakpoint = ResponsiveLayout.Resolve(width);
        if (_breakpointOverride is { } hostBreakpoint && hostBreakpoint < breakpoint)
        {
            breakpoint = hostBreakpoint;
        }
        var pagePadding = breakpoint != UiBreakpoint.Compact && LayoutProfile is PageLayoutProfile.Workspace or PageLayoutProfile.Detail
            ? ResourceThickness("KoukeiPagePadding")
            : ResponsiveLayout.GetPagePadding(breakpoint);
        Header.SetPaddingOverride(pagePadding);
        // Detail banners occupy the full content width, outside the normal header gutters.
        Header.BannerContent = LayoutProfile == PageLayoutProfile.Detail ? BannerContent : null;
        var breakpointChanged = _appliedBreakpoint != breakpoint;
        if (Breakpoint != breakpoint)
        {
            Breakpoint = breakpoint;
        }

        if (breakpointChanged)
        {
            _appliedBreakpoint = breakpoint;
            Header.SetBreakpointOverride(breakpoint);
        }

        if (ContentAxis.MaxWidth != contentMaxWidth)
        {
            ContentAxis.MaxWidth = contentMaxWidth;
        }

        if (DefaultFooter.ContentMaxWidth != contentMaxWidth)
        {
            DefaultFooter.ContentMaxWidth = contentMaxWidth;
        }

        DefaultFooter.SetLayoutOverride(breakpoint, pagePadding);
        if (CustomFooterHost.MaxWidth != contentMaxWidth)
        {
            CustomFooterHost.MaxWidth = contentMaxWidth;
        }
        if (FooterContent is PageStatusBar customStatusBar)
        {
            customStatusBar.ContentMaxWidth = contentMaxWidth;
            customStatusBar.SetLayoutOverride(breakpoint, pagePadding);
        }

        var bodyPadding = BodyPaddingMode switch
        {
            PageBodyPaddingMode.Page => pagePadding,
            PageBodyPaddingMode.Content => new Thickness(pagePadding.Left, 0, pagePadding.Right, pagePadding.Bottom),
            PageBodyPaddingMode.Horizontal => new Thickness(pagePadding.Left, 0, pagePadding.Right, 0),
            _ => default
        };
        if (!SameThickness(BodyHost.Padding, bodyPadding))
        {
            BodyHost.Padding = bodyPadding;
        }

        var noticePadding = new Thickness(pagePadding.Left, 0, pagePadding.Right, 0);
        if (!SameThickness(NoticeHost.Padding, noticePadding))
        {
            NoticeHost.Padding = noticePadding;
        }

        UpdateHeaderHeight();

        if (breakpointChanged || notifyResponsiveLayout)
        {
            ResponsiveLayoutChanged?.Invoke(
                this,
                new ResponsiveLayoutChangedEventArgs(breakpoint));
        }
    }

    private void Chrome_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateHeaderHeight();

    private void UpdateHeaderHeight()
    {
        if (Header is null || DefaultFooter is null || CustomFooterHost is null ||
            NoticeHost is null || !double.IsFinite(ActualHeight) || ActualHeight <= 0)
        {
            return;
        }

        // Only the header scrolls when space is tight; the body keeps its own
        // bounded viewport so ListView and GridView virtualization is preserved.
        var footerHeight = FooterContent is null
            ? (DefaultFooter.Visibility == Visibility.Visible ? DefaultFooter.ActualHeight : 0)
            : CustomFooterHost.ActualHeight;
        var noticeHeight = NoticeHost.Visibility == Visibility.Visible ? NoticeHost.ActualHeight : 0;
        var bodyReserve = Body is null ? 0 : ResourceDouble("KoukeiPageBodyMinimumViewportHeight");
        var maxHeight = Math.Max(0, ActualHeight - footerHeight - noticeHeight - bodyReserve);
        Header.SetHeightBudget(maxHeight);
    }

    private void UpdateSlotVisibility()
    {
        NoticeHost.Visibility = NoticeContent is null || !IsNoticeVisible ? Visibility.Collapsed : Visibility.Visible;
        var hasCustomFooter = FooterContent is not null;
        CustomFooterHost.Visibility = hasCustomFooter ? Visibility.Visible : Visibility.Collapsed;
        DefaultFooter.Visibility = !hasCustomFooter && (StatusContent is not null || FooterActionsContent is not null)
            ? Visibility.Visible
            : Visibility.Collapsed;
        OverlayHost.Visibility = OverlayContent is null ? Visibility.Collapsed : Visibility.Visible;
        OverlayHost.IsHitTestVisible = OverlayContent is not null;
    }

    private static double ResourceDouble(string key) =>
        Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out var value) && value is double number
            ? number
            : double.PositiveInfinity;

    private static Thickness ResourceThickness(string key) =>
        Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out var value) && value is Thickness thickness
            ? thickness
            : default;

    private static bool SameThickness(Thickness first, Thickness second) =>
        first.Left == second.Left &&
        first.Top == second.Top &&
        first.Right == second.Right &&
        first.Bottom == second.Bottom;
}
