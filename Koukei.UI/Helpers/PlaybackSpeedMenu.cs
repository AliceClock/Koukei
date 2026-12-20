using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Helpers;

internal static class PlaybackSpeedMenu
{
    internal static void Populate(IList<MenuFlyoutItemBase> items, double current, bool enabled,
        ShortcutStore keys, Func<double, Task> apply, Func<Task> custom)
    {
        var resources = new ResourceLoader();
        var edit = new MenuFlyoutItem { Text = resources.GetString("SpeedCustom"), IsEnabled = enabled };
        edit.Click += async (_, _) => await custom();
        items.Add(edit);
        foreach (var action in new[] { ShortcutAction.SpeedDown, ShortcutAction.SpeedUp })
        {
            var speed = PlaybackSpeed.Adjust(current, action);
            var step = new MenuFlyoutItem
            {
                Text = resources.GetString("Shortcut" + action),
                KeyboardAcceleratorTextOverride = keys[action]?.ToString() ?? "",
                IsEnabled = enabled && speed != current
            };
            step.Click += async (_, _) => await apply(speed);
            items.Add(step);
        }
        items.Add(new MenuFlyoutSeparator());
        foreach (var speed in PlaybackSpeed.Presets)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = $"{speed:0.##}×", IsChecked = Math.Abs(current - speed) < .005, IsEnabled = enabled
            };
            if (speed == 1) item.KeyboardAcceleratorTextOverride = keys[ShortcutAction.SpeedReset]?.ToString() ?? "";
            item.Click += async (_, _) => await apply(speed);
            items.Add(item);
        }
    }

    internal static async Task<double?> EditAsync(FrameworkElement owner, double current)
    {
        var resources = new ResourceLoader();
        var input = new NumberBox
        {
            Minimum = .25, Maximum = 4, SmallChange = .05, LargeChange = .25, Value = current,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Header = resources.GetString("SpeedRange")
        };
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot, RequestedTheme = owner.ActualTheme, Content = input,
            PrimaryButtonText = resources.GetString("SpeedApply"),
            SecondaryButtonText = resources.GetString("ShortcutSpeedReset"),
            CloseButtonText = resources.GetString("PlayerSettings_Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        input.ValueChanged += (_, args) => dialog.IsPrimaryButtonEnabled = double.IsFinite(args.NewValue);
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary when double.IsFinite(input.Value) => Math.Round(input.Value, 2),
            ContentDialogResult.Secondary => 1,
            _ => null
        };
    }
}
