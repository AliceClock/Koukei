using System;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    internal async System.Threading.Tasks.Task EditQueueAsync(FrameworkElement anchor)
    {
        var original = _player.CaptureQueueEdit();
        if (original.Length == 0) return;
        var rows = new ObservableCollection<QueueUnit>(original);
        var list = new ListView
        {
            ItemsSource = rows, SelectionMode = ListViewSelectionMode.Multiple, CanReorderItems = true,
            CanDragItems = true, AllowDrop = true, MaxHeight = Math.Clamp(anchor.XamlRoot.Size.Height - 320, 112, 420)
        };
        AutomationProperties.SetName(list, T("EditQueue"));
        AutomationProperties.SetAutomationId(list, "QueueEditList");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button Command(string key, Symbol icon, Action execute)
        {
            var button = new Button { Content = new SymbolIcon(icon), MinWidth = 40, MinHeight = 40,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiIconButtonStyle"] };
            ToolTipService.SetToolTip(button, T(key));
            AutomationProperties.SetName(button, T(key));
            AutomationProperties.SetAutomationId(button, key);
            button.Click += (_, _) => execute();
            actions.Children.Add(button);
            return button;
        }
        void Move(int step)
        {
            var selected = list.SelectedItems.Cast<QueueUnit>().ToHashSet();
            var indices = Enumerable.Range(0, rows.Count);
            foreach (var i in step < 0 ? indices : indices.Reverse())
            {
                var to = i + step;
                if (selected.Contains(rows[i]) && to >= 0 && to < rows.Count && !selected.Contains(rows[to]))
                    rows.Move(i, to);
            }
            list.SelectedItems.Clear();
            foreach (var row in selected) list.SelectedItems.Add(row);
            if (selected.Count > 0) list.ScrollIntoView(step < 0 ? rows.First(selected.Contains) : rows.Last(selected.Contains));
        }
        var up = Command("MoveSelectionUp", Symbol.Up, () => Move(-1));
        var down = Command("MoveSelectionDown", (Symbol)0xE74B, () => Move(1));
        var remove = Command("RemoveSelection", Symbol.Delete, () =>
        {
            foreach (var row in list.SelectedItems.Cast<QueueUnit>().Where(row => !row.Current).ToArray()) rows.Remove(row);
        });
        Command("SelectAll", Symbol.SelectAll, list.SelectAll);
        void Refresh()
        {
            up.IsEnabled = down.IsEnabled = list.SelectedItems.Count > 0;
            remove.IsEnabled = list.SelectedItems.Cast<QueueUnit>().Any(row => !row.Current);
        }
        list.SelectionChanged += (_, _) => Refresh();
        Refresh();
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = T("QueueEditHint"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(actions);
        content.Children.Add(list);
        var dialog = new ContentDialog
        {
            XamlRoot = anchor.XamlRoot, RequestedTheme = anchor.ActualTheme, Title = T("EditQueue"), Content = content,
            PrimaryButtonText = _resources.GetString("VideoSaveChange"),
            CloseButtonText = _resources.GetString("PlayerSettings_Cancel"), DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (!_player.ApplyQueueEdit(original, rows.Select(row => row.Id).ToArray()))
            ShowNotice(T("QueueChanged"), InfoBarSeverity.Warning, false);
    }
}
