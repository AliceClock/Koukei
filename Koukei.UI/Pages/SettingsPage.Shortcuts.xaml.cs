using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Koukei.UI.Pages;

public sealed partial class SettingsPage
{
    private sealed record ShortcutRow(PlaybackShortcut Shortcut, Grid Root, TextBlock Label,
        Button Record, TextBlock Gesture, MenuFlyoutItem Clear, MenuFlyoutItem Reset);

    private readonly ShortcutProfiles _profiles = App.Services.GetRequiredService<ShortcutProfiles>();
    private ShortcutStore _shortcuts => ShortcutTabs.SelectedItem == ShortcutMusicTab ? _profiles.Music : _profiles.Video;
    private readonly Dictionary<ShortcutGroup, TextBlock> _shortcutHeaders = [];
    private readonly List<ShortcutRow> _shortcutRows = [];
    internal bool EditingShortcut { get; private set; }

    private void ShortcutProfileChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        ShortcutRows.Children.Clear();
        _shortcutRows.Clear();
        _shortcutHeaders.Clear();
        if (_activePage == InputPage) ShowShortcutRows();
    }

    private void ShowShortcutRows()
    {
        if (_shortcutRows.Count == 0)
        {
            ShortcutIntro.Text = T(_shortcuts.Profile == ShortcutProfile.Music ? "ShortcutMusicAbout" : "ShortcutAbout");
            ShortcutFixed.Text = T("ShortcutFixed");
            ShortcutSearch.PlaceholderText = T("ShortcutSearch");
            AutomationProperties.SetName(ShortcutSearch, ShortcutSearch.PlaceholderText);
            ShortcutEmpty.Text = T("ShortcutEmpty");
            ShortcutReset.Content = T(_shortcuts.Profile == ShortcutProfile.Music ? "ShortcutResetMusic" : "ShortcutResetAll");
            ShortcutWarning.Text = T("ShortcutLoadFailed");
            foreach (var group in _shortcuts.Entries.GroupBy(s => s.Group))
            {
                var header = new TextBlock
                {
                    Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSettingsSectionHeaderStyle"],
                    Text = T("ShortcutGroup" + group.Key)
                };
                _shortcutHeaders.Add(group.Key, header);
                ShortcutRows.Children.Add(header);
                foreach (var entry in group) AddShortcutRow(entry);
            }
        }
        RefreshShortcutRows();
    }

    private void ShortcutToolbar_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        var wrap = args.NewSize.Width - ShortcutReset.ActualWidth < 220;
        Grid.SetColumn(ShortcutReset, wrap ? 0 : 1);
        Grid.SetColumnSpan(ShortcutSearch, wrap ? 2 : 1);
        Grid.SetRow(ShortcutReset, wrap ? 1 : 0);
    }

    private void AddShortcutRow(PlaybackShortcut entry)
    {
        var row = (Grid)((DataTemplate)Resources["ShortcutRow"]).LoadContent();
        var action = entry.Action;
        var label = (TextBlock)row.FindName("ActionLabel");
        label.Text = T("Shortcut" + action);
        if (entry.Scope != ShortcutScope.Both)
            label.Text = string.Format(T("ShortcutScopeLabel"), label.Text, T("Shortcut" + entry.Scope + "Only"));
        var record = (Button)row.FindName("Record");
        AutomationProperties.SetAutomationId(record, "ShortcutRecord" + action);
        record.Click += async (_, _) => await RecordShortcutAsync(action, record);
        var options = (Button)row.FindName("Options");
        AutomationProperties.SetAutomationId(options, "ShortcutOptions" + action);
        var more = string.Format(T("ShortcutMore"), label.Text);
        AutomationProperties.SetName(options, more);
        ToolTipService.SetToolTip(options, more);
        var clear = new MenuFlyoutItem { Text = T("ShortcutClear") };
        var reset = new MenuFlyoutItem { Text = T("ShortcutReset") };
        clear.Click += async (_, _) => await SaveShortcutAsync(action, null);
        reset.Click += async (_, _) => await SaveShortcutAsync(action, entry.Default);
        options.Flyout = new MenuFlyout { Items = { clear, reset } };

        var buttons = (Grid)row.FindName("Actions");
        row.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 410;
            Grid.SetColumn(buttons, narrow ? 0 : 1);
            Grid.SetRow(buttons, narrow ? 1 : 0);
            Grid.SetColumnSpan(buttons, narrow ? 2 : 1);
            Grid.SetColumnSpan(label, narrow ? 2 : 1);
        };
        _shortcutRows.Add(new(entry, row, label, record, (TextBlock)record.Content, clear, reset));
        ShortcutRows.Children.Add(row);
    }

    private void ShortcutBindingsChanged(object? sender, EventArgs args) => RefreshShortcutRows();

    private void RefreshShortcutRows()
    {
        if (_shortcutRows.Count == 0) return;
        ShortcutWarning.Visibility = _shortcuts.LoadError == null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var row in _shortcutRows)
        {
            var key = _shortcuts[row.Shortcut.Action];
            row.Gesture.Text = key?.ToString() ?? T("ShortcutUnbound");
            var label = string.Format(T("ShortcutKeyLabel"), row.Label.Text, row.Gesture.Text);
            AutomationProperties.SetName(row.Record, label);
            ToolTipService.SetToolTip(row.Record, label);
            row.Clear.IsEnabled = key != null;
            row.Reset.IsEnabled = key != row.Shortcut.Default;
        }
        FilterShortcuts();
    }

    private void ShortcutSearch_TextChanged(object sender, TextChangedEventArgs args) => FilterShortcuts();

    private void FilterShortcuts()
    {
        static string Normalize(string text) => text.Replace(" ", "", StringComparison.Ordinal);
        var query = Normalize(ShortcutSearch.Text);
        foreach (var row in _shortcutRows)
        {
            var text = row.Label.Text + _shortcutHeaders[row.Shortcut.Group].Text + row.Gesture.Text;
            row.Root.Visibility = Normalize(text).Contains(query, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var (group, header) in _shortcutHeaders)
            header.Visibility = _shortcutRows.Any(r => r.Shortcut.Group == group && r.Root.Visibility == Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;
        ShortcutEmpty.Visibility = _shortcutRows.Any(r => r.Root.Visibility == Visibility.Visible)
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private ContentDialog ShortcutDialog(string title, string primary) => new()
    {
        Title = title, XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
        PrimaryButtonText = primary, CloseButtonText = T("PlayerSettings_Cancel"),
        DefaultButton = ContentDialogButton.Close
    };

    private async Task RecordShortcutAsync(ShortcutAction action, Button button)
    {
        var dialog = ShortcutDialog(string.Format(T("ShortcutRecord"), T("Shortcut" + action)), T("ShortcutSave"));
        var preview = new TextBlock
        {
            Text = T("ShortcutCapture"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSectionTitleTextStyle"]
        };
        AutomationProperties.SetLiveSetting(preview, AutomationLiveSetting.Polite);
        var capture = new Grid { IsTabStop = true, UseSystemFocusVisuals = true, Padding = new Thickness(12), Children = { preview } };
        AutomationProperties.SetAutomationId(capture, "ShortcutCapture");
        AutomationProperties.SetName(capture, T("ShortcutInstruction"));
        dialog.Content = new StackPanel { Spacing = 12, Children = {
            new TextBlock { Text = T("ShortcutInstruction"), TextWrapping = TextWrapping.Wrap,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiBodyTextStyle"] }, capture } };
        dialog.IsPrimaryButtonEnabled = false;
        ShortcutGesture? pending = null;
        capture.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Tab or VirtualKey.Escape) return;
            var gesture = ShortcutKeyboard.Read((int)e.Key);
            if (gesture.Key == 0 || gesture is { Key: 0x73, Modifiers: ShortcutModifiers.Alt }) return;
            e.Handled = true;
            if (e.KeyStatus.WasKeyDown || e.Key is VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift) return;
            pending = gesture.IsAllowed() ? gesture : null;
            preview.Text = pending?.ToString() ?? T("ShortcutInvalid");
            dialog.IsPrimaryButtonEnabled = pending.HasValue;
        };
        dialog.Opened += (_, _) => capture.Focus(FocusState.Keyboard);
        EditingShortcut = true;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && pending.HasValue && IsLoaded)
                await SaveShortcutAsync(action, pending);
        }
        finally
        {
            EditingShortcut = false;
            if (IsLoaded && !button.Focus(FocusState.Programmatic)) ShortcutSearch.Focus(FocusState.Programmatic);
        }
    }

    private async Task SaveShortcutAsync(ShortcutAction action, ShortcutGesture? key)
    {
        var store = _shortcuts;
        var owner = key is { } value ? store.Find(value)?.Action : null;
        if (owner.HasValue && owner != action)
        {
            var dialog = ShortcutDialog(T("ShortcutConflict"), T("ShortcutTransfer"));
            dialog.Content = string.Format(T("ShortcutConflictDetails"), key, T("Shortcut" + owner), T("Shortcut" + action));
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !IsLoaded) return;
        }
        await RunAsync(() =>
        {
            store.Assign(action, key, owner);
            return Task.CompletedTask;
        }, "ShortcutSaveFailed");
    }

    private async void ShortcutReset_Click(object sender, RoutedEventArgs args)
    {
        var store = _shortcuts;
        var dialog = ShortcutDialog(T(store.Profile == ShortcutProfile.Music ? "ShortcutResetMusicAsk" : "ShortcutResetAsk"), T("ShortcutReset"));
        dialog.Content = T("ShortcutResetDetails");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !IsLoaded) return;
        await RunAsync(() =>
        {
            store.Reset();
            return Task.CompletedTask;
        }, "ShortcutSaveFailed");
    }
}
