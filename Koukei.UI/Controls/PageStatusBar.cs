using System;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public sealed class PageStatusBar : ContentControl
{
    private static readonly TimeSpan DefaultTransientDuration = TimeSpan.FromSeconds(4);

    private readonly TextBlock _statusText;
    private CancellationTokenSource? _transientCancellation;
    private string _summaryText = string.Empty;
    private string? _overrideText;
    private string _requestedText = string.Empty;
    private long _displayVersion;
    private bool _isBusyOverride;
    private bool _isLoaded;
    private ContentPresenter? _statusPresenter;
    private ContentPresenter? _actionsPresenter;
    private UiBreakpoint? _breakpointOverride;
    private Thickness? _paddingOverride;

    public static readonly DependencyProperty StatusContentProperty = DependencyProperty.Register(
        nameof(StatusContent),
        typeof(object),
        typeof(PageStatusBar),
        new PropertyMetadata(null, OnSlotContentChanged));

    public static readonly DependencyProperty ActionsContentProperty = DependencyProperty.Register(
        nameof(ActionsContent),
        typeof(object),
        typeof(PageStatusBar),
        new PropertyMetadata(null, OnSlotContentChanged));

    public static readonly DependencyProperty UseResponsivePaddingProperty = DependencyProperty.Register(
        nameof(UseResponsivePadding),
        typeof(bool),
        typeof(PageStatusBar),
        new PropertyMetadata(true, OnUseResponsivePaddingChanged));

    public static readonly DependencyProperty StackActionsOnCompactProperty = DependencyProperty.Register(
        nameof(StackActionsOnCompact),
        typeof(bool),
        typeof(PageStatusBar),
        new PropertyMetadata(true, OnStackActionsOnCompactChanged));

    public static readonly DependencyProperty ContentMaxWidthProperty = DependencyProperty.Register(
        nameof(ContentMaxWidth),
        typeof(double),
        typeof(PageStatusBar),
        new PropertyMetadata(double.PositiveInfinity));

    public PageStatusBar()
    {
        _statusText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(
                "KoukeiMetadataTextStyle",
                out var resource) &&
            resource is Style style)
        {
            _statusText.Style = style;
        }

        AutomationProperties.SetLiveSetting(_statusText, AutomationLiveSetting.Polite);
        StatusContent = _statusText;
        RegisterPropertyChangedCallback(ContentProperty, OnLegacyContentChanged);

        Loaded += PageStatusBar_Loaded;
        Unloaded += PageStatusBar_Unloaded;
        SizeChanged += PageStatusBar_SizeChanged;
    }

    public object? StatusContent
    {
        get => GetValue(StatusContentProperty);
        set => SetValue(StatusContentProperty, value);
    }

    public object? ActionsContent
    {
        get => GetValue(ActionsContentProperty);
        set => SetValue(ActionsContentProperty, value);
    }

    public bool UseResponsivePadding
    {
        get => (bool)GetValue(UseResponsivePaddingProperty);
        set => SetValue(UseResponsivePaddingProperty, value);
    }

    public bool StackActionsOnCompact
    {
        get => (bool)GetValue(StackActionsOnCompactProperty);
        set => SetValue(StackActionsOnCompactProperty, value);
    }

    public double ContentMaxWidth
    {
        get => (double)GetValue(ContentMaxWidthProperty);
        set => SetValue(ContentMaxWidthProperty, value);
    }

    internal void SetLayoutOverride(UiBreakpoint breakpoint, Thickness pagePadding)
    {
        var padding = new Thickness(pagePadding.Left, 8, pagePadding.Right, 8);
        if (_breakpointOverride == breakpoint && _paddingOverride == padding) return;
        _breakpointOverride = breakpoint;
        _paddingOverride = padding;
        UpdateResponsivePadding(ActualWidth);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _statusPresenter = GetTemplateChild("StatusPresenter") as ContentPresenter;
        _actionsPresenter = GetTemplateChild("ActionsPresenter") as ContentPresenter;
        UpdateSlotLayout(ActualWidth);
    }

    internal void SetSummary(string text)
    {
        _summaryText = Normalize(text);
        if (_overrideText is null)
        {
            SetDisplayedText(_summaryText);
        }
    }

    internal void ShowBusy(string text)
    {
        var animate = _overrideText is null || _transientCancellation is not null;
        CancelTransientRestore();
        _isBusyOverride = true;
        _overrideText = Normalize(text);
        SetDisplayedText(_overrideText, animate);
    }

    internal void ShowTransient(string text, TimeSpan? duration = null)
    {
        CancelTransientRestore();
        _isBusyOverride = false;
        _overrideText = Normalize(text);
        SetDisplayedText(_overrideText);

        var cancellation = new CancellationTokenSource();
        var cancellationToken = cancellation.Token;
        _transientCancellation = cancellation;
        _ = RestoreSummaryAfterDelayAsync(
            cancellation,
            cancellationToken,
            duration ?? DefaultTransientDuration);
    }

    internal void ClearOverride()
    {
        CancelTransientRestore();
        _isBusyOverride = false;
        _overrideText = null;
        SetDisplayedText(_summaryText);
    }

    private static string Normalize(string? text) => text?.Trim() ?? string.Empty;

    private void PageStatusBar_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        var automationId = AutomationProperties.GetAutomationId(this);
        if (!string.IsNullOrWhiteSpace(automationId))
        {
            AutomationProperties.SetAutomationId(_statusText, automationId);
        }
        UpdateResponsivePadding(ActualWidth);
        SetDisplayedText(_overrideText ?? _summaryText);
    }

    private void PageStatusBar_Unloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        if (!_isBusyOverride)
        {
            CancelTransientRestore();
            _overrideText = null;
        }

        _displayVersion++;
        var currentText = _overrideText ?? _summaryText;
        _requestedText = currentText;
        AutomationProperties.SetName(_statusText, currentText);
        MotionHelper.SetVisibleInstant(_statusText, isVisible: true);
        _statusText.Text = currentText;
    }

    private void PageStatusBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsivePadding(e.NewSize.Width);
    }

    private void UpdateResponsivePadding(double width)
    {
        if (UseResponsivePadding)
        {
            var breakpoint = _breakpointOverride ?? ResponsiveLayout.Resolve(Math.Min(width, ContentMaxWidth));
            var pagePadding = ResponsiveLayout.GetPagePadding(breakpoint);
            Padding = _paddingOverride ?? new Thickness(pagePadding.Left, 8, pagePadding.Right, 8);
        }
        // Explicit padding must not disable the compact action layout.
        UpdateSlotLayout(width);
    }

    private void UpdateSlotLayout(double width)
    {
        if (_statusPresenter is null || _actionsPresenter is null)
        {
            return;
        }

        var hasStatus = StatusContent is not null;
        var hasActions = ActionsContent is not null;
        _statusPresenter.Visibility = hasStatus ? Visibility.Visible : Visibility.Collapsed;
        _actionsPresenter.Visibility = hasActions ? Visibility.Visible : Visibility.Collapsed;

        var compact = _breakpointOverride is { } breakpoint
            ? breakpoint == UiBreakpoint.Compact
            : Math.Min(width, ContentMaxWidth) < ResponsiveLayout.CompactUpperBound;
        var stackActions = StackActionsOnCompact && compact &&
            hasStatus &&
            hasActions;
        Grid.SetColumnSpan(_statusPresenter, stackActions || !hasActions ? 2 : 1);
        _statusPresenter.HorizontalAlignment = hasActions && !stackActions ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _statusPresenter.HorizontalContentAlignment = hasActions && !stackActions ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _statusText.TextAlignment = hasActions && !stackActions ? TextAlignment.Left : TextAlignment.Center;
        Grid.SetRow(_actionsPresenter, stackActions ? 1 : 0);
        Grid.SetColumn(_actionsPresenter, stackActions || !hasStatus ? 0 : 1);
        Grid.SetColumnSpan(_actionsPresenter, stackActions || !hasStatus ? 2 : 1);
        _actionsPresenter.HorizontalAlignment = stackActions || !hasStatus ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        _actionsPresenter.HorizontalContentAlignment = stackActions || !hasStatus ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        _actionsPresenter.Margin = stackActions ? new Thickness(0, 8, 0, 0) : default;
    }

    private static void OnSlotContentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is PageStatusBar statusBar)
        {
            statusBar.UpdateSlotLayout(statusBar.ActualWidth);
        }
    }

    private static void OnUseResponsivePaddingChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        if (sender is PageStatusBar statusBar && (bool)args.NewValue)
        {
            statusBar.UpdateResponsivePadding(statusBar.ActualWidth);
        }
    }

    private static void OnStackActionsOnCompactChanged(
        DependencyObject sender,
        DependencyPropertyChangedEventArgs args)
    {
        if (sender is PageStatusBar statusBar)
        {
            statusBar.UpdateSlotLayout(statusBar.ActualWidth);
        }
    }

    private static void OnLegacyContentChanged(DependencyObject sender, DependencyProperty property)
    {
        if (sender is PageStatusBar statusBar)
        {
            statusBar.StatusContent = statusBar.Content ?? statusBar._statusText;
        }
    }

    private void CancelTransientRestore()
    {
        var cancellation = _transientCancellation;
        _transientCancellation = null;
        cancellation?.Cancel();
    }

    private async Task RestoreSummaryAfterDelayAsync(
        CancellationTokenSource cancellation,
        CancellationToken cancellationToken,
        TimeSpan duration)
    {
        try
        {
            await Task.Delay(duration, cancellationToken);
            if (!ReferenceEquals(_transientCancellation, cancellation))
            {
                return;
            }

            _transientCancellation = null;
            _isBusyOverride = false;
            _overrideText = null;
            SetDisplayedText(_summaryText);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private void SetDisplayedText(string text, bool animate = true)
    {
        if (string.Equals(_requestedText, text, StringComparison.Ordinal))
        {
            return;
        }

        _requestedText = text;
        var displayVersion = ++_displayVersion;
        AutomationProperties.SetName(_statusText, text);
        ToolTipService.SetToolTip(_statusText, text);
        if (!animate || !_isLoaded || !MotionHelper.AnimationsEnabled)
        {
            MotionHelper.SetVisibleInstant(_statusText, isVisible: true);
            _statusText.Text = text;
            return;
        }

        _ = MotionHelper.SwapContentAsync(
            _statusText,
            () =>
            {
                if (displayVersion == _displayVersion)
                {
                    _statusText.Text = text;
                }
            },
            MotionPreset.Fast);
    }
}
