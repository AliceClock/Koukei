using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Controls;

/// <summary>
/// Tabs of one primary category (every category ends with "Other"), the category's attention
/// count, and the manage and add commands.
/// </summary>
public sealed partial class MediaWorkspaceBar : UserControl
{
    private readonly MediaLibraryNavigationRoute _route;
    private readonly Dictionary<SelectorBarItem, string> _tabs = [];
    private CancellationTokenSource? _countCancellation;
    private bool _isSelecting;
    public event EventHandler<MediaLibraryNavigationRoute>? RouteRequested;
    public event EventHandler? AddRequested;
    public event EventHandler? ManageRequested;
    public event EventHandler? AttentionRequested;

    public MediaWorkspaceBar(MediaLibraryNavigationRoute route)
    {
        InitializeComponent();
        _route = route;
        var category = route.PrimaryCategory ?? throw new ArgumentException("A primary category is required.", nameof(route));
        AutomationProperties.SetAutomationId(Tabs, "WorkspaceTabs_" + category);
        AutomationProperties.SetName(Tabs, MediaWorkspaceCatalog.Text("tabs"));
        foreach (var tab in MediaWorkspaceCatalog.Tabs(category))
        {
            var item = new SelectorBarItem { Text = tab.Name };
            AutomationProperties.SetAutomationId(item, "WorkspaceTab_" + tab.Key);
            AutomationProperties.SetName(item, tab.Name);
            _tabs[item] = tab.Key!;
            Tabs.Items.Add(item);
        }
        _isSelecting = true;
        Tabs.SelectedItem = _tabs.FirstOrDefault(pair => pair.Value == route.Tab).Key;
        _isSelecting = false;
        AddLabel.Text = MediaWorkspaceCatalog.Text("add");
        AutomationProperties.SetName(AddButton, AddLabel.Text);
        ToolTipService.SetToolTip(AddButton, AddLabel.Text);
        Loaded += (_, _) => _ = RefreshAttentionAsync();
        Unloaded += (_, _) => _countCancellation?.Cancel();
    }

    private async Task RefreshAttentionAsync()
    {
        if (App.Services is null || App.DataInitializationException is not null) return;
        _countCancellation?.Cancel();
        var cancellation = _countCancellation = new CancellationTokenSource();
        try
        {
            using var scope = App.Services.CreateScope();
            var count = await MediaAttentionCount.ReadAsync(scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>(),
                _route.PrimaryCategory, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            AttentionCountText.Text = count.ToString("N0", CultureInfo.CurrentCulture);
            var name = string.Format(CultureInfo.CurrentCulture, new ResourceLoader().GetString("LibraryBar_AttentionName"), count);
            AutomationProperties.SetName(AttentionButton, name);
            ToolTipService.SetToolTip(AttentionButton, name);
            AttentionButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // The count is a shortcut; the page works without it.
            App.WriteStartupDiagnostic("Workspace attention count failed", exception);
        }
    }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_isSelecting && sender.SelectedItem is { } item && _tabs.TryGetValue(item, out var tab) && tab != _route.Tab)
            RouteRequested?.Invoke(this, new MediaLibraryNavigationRoute(_route.PrimaryCategory!, tab));
    }

    private void BarRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Wide windows keep tabs and commands on one row; narrower ones move the commands
        // above the tabs so no tab is cut off.
        var breakpoint = ResponsiveLayout.Resolve(e.NewSize.Width);
        var singleRow = breakpoint is UiBreakpoint.Expanded or UiBreakpoint.Wide;
        Grid.SetRow(TabsScroller, singleRow ? 0 : 1);
        Grid.SetColumnSpan(TabsScroller, singleRow ? 1 : 2);
        Grid.SetColumn(CommandsPanel, singleRow ? 1 : 0);
        Grid.SetColumnSpan(CommandsPanel, singleRow ? 1 : 2);
        CommandsPanel.HorizontalAlignment = singleRow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        var compact = breakpoint == UiBreakpoint.Compact;
        ManageLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        AttentionLabelText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddRequested?.Invoke(this, EventArgs.Empty);
    private void ManageButton_Click(object sender, RoutedEventArgs e) => ManageRequested?.Invoke(this, EventArgs.Empty);
    private void AttentionButton_Click(object sender, RoutedEventArgs e) => AttentionRequested?.Invoke(this, EventArgs.Empty);
}
