using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System;

namespace Koukei.UI.Controls;

public sealed class MediaNavigationSettings : StackPanel
{
    public MediaNavigationSettings() => Loaded += (_, _) => Render();
    private void Persist(MediaNavigationPreferences preferences)
    {
        try { preferences.Save(); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            Children.Add(new InfoBar { IsOpen = true, Severity = InfoBarSeverity.Error,
                Title = MediaWorkspaceCatalog.Text("save_error"), Message = error.Message });
        }
    }
    private void Render(string? focusKey = null, int focusDirection = 0)
    {
        Children.Clear();
        Spacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace8"];
        var preferences = MediaNavigationPreferences.Load();
        Children.Add(new TextBlock { Text = MediaWorkspaceCatalog.Text("navigation"),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSectionTitleTextStyle"] });
        var empty = new CheckBox { Content = MediaWorkspaceCatalog.Text("hide_empty"), IsChecked = preferences.HideEmpty };
        empty.Click += (_, _) => { preferences.HideEmpty = empty.IsChecked == true; Persist(preferences); };
        Children.Add(empty);
        foreach (var key in preferences.Order)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var check = new CheckBox { Content = MediaWorkspaceCatalog.Text(key), IsChecked = !preferences.Hidden.Contains(key) };
            check.Click += (_, _) => { preferences.Hidden.Remove(key); if (check.IsChecked != true) preferences.Hidden.Add(key); Persist(preferences); };
            row.Children.Add(check);
            for (var direction = -1; direction <= 1; direction += 2)
            {
                var offset = direction;
                var button = new Button { Content = new FontIcon { Glyph = direction < 0 ? "\uE74A" : "\uE74B" },
                    IsEnabled = preferences.Order.IndexOf(key) + direction >= 0 && preferences.Order.IndexOf(key) + direction < preferences.Order.Count };
                var name = MediaWorkspaceCatalog.Text(direction < 0 ? "move_up" : "move_down") + ": " + MediaWorkspaceCatalog.Text(key);
                AutomationProperties.SetName(button, name); ToolTipService.SetToolTip(button, name);
                Grid.SetColumn(button, direction < 0 ? 1 : 2);
                button.Click += (_, _) => { var index = preferences.Order.IndexOf(key); preferences.Order.RemoveAt(index); preferences.Order.Insert(index + offset, key); Persist(preferences); Render(key, offset); };
                if (key == focusKey && offset == focusDirection)
                    button.Loaded += (_, _) => { if (button.IsEnabled) button.Focus(FocusState.Keyboard); else check.Focus(FocusState.Keyboard); };
                row.Children.Add(button);
            }
            Children.Add(row);
        }
        var reset = new Button { Content = MediaWorkspaceCatalog.Text("reset") };
        reset.Click += (_, _) => { Persist(new MediaNavigationPreferences()); Render(); };
        Children.Add(reset);
    }
}
