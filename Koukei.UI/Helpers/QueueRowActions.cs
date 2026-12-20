using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Koukei.UI.Pages;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Helpers;

/// <summary>Common keyboard and menu behavior for the home, music and video queues.</summary>
internal static class QueueRowActions
{
    internal static string DisplayTitle(PlaybackQueueItem item) => item.IsOffline
        ? $"{new ResourceLoader().GetString("PlayerHome_Offline")} · {item.Title}" : item.Title;

    public static Style TitleStyle(Visibility current) =>
        (Style)Microsoft.UI.Xaml.Application.Current.Resources[current == Visibility.Visible
            ? "KoukeiCurrentTitleTextStyle" : "KoukeiListTitleTextStyle"];

    public static object? GetPlaybackTarget(object source)
    {
        // Enter on a nested button belongs to the button, even when the row also has focus.
        for (var node = source as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ButtonBase or ListView) return null;
            if (node is ListViewItem row) return row.Content;
        }
        return null;
    }

    public static void FocusItem(ListView list, object item)
    {
        list.ScrollIntoView(item);
        // ScrollIntoView can schedule container realization after the current layout pass.
        list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (list.IsLoaded && list.Visibility == Visibility.Visible &&
                list.ContainerFromItem(item) is ListViewItem row)
                row.Focus(FocusState.Keyboard);
        });
    }

    public static void ShowMenu(Button anchor, Guid entryId, Func<Guid, Task> removeAsync)
    {
        var menu = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiFloatingPresenterStyle"]
        };
        var remove = new MenuFlyoutItem { Text = new ResourceLoader().GetString("QueueItem_Remove") };
        var list = Ancestor<ListView>(anchor);
        var row = Ancestor<ListViewItem>(anchor);
        var index = list is not null && row is not null ? list.IndexFromContainer(row) : -1;
        var keyboard = anchor.FocusState == FocusState.Keyboard;
        remove.Click += async (_, _) =>
        {
            // Capture identity at open time. A virtualized row can be recycled while the menu is open.
            await removeAsync(entryId);
            if (!keyboard || list is null || index < 0) return;
            list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!list.IsLoaded || list.Visibility != Visibility.Visible) return;
                if (list.Items.Count == 0)
                {
                    list.Focus(FocusState.Keyboard);
                    return;
                }
                FocusItem(list, list.Items[Math.Min(index, list.Items.Count - 1)]);
            });
        };
        var queue = App.Services.GetRequiredService<PlaybackCoordinator>();
        if (queue.PlaybackQueue.Any(row => row.QueueEntryId == entryId && row.IsOffline) && App.MainWindow is { } host)
        {
            var locate = new MenuFlyoutItem { Text = new ResourceLoader().GetString("PlayerHome_Locate") };
            locate.Click += (_, _) => host.LocateQueueEntry(entryId);
            menu.Items.Add(locate);
        }
        AddMove("QueueMoveUp", queue.Neighbor(entryId, -1), QueuePlacement.Before);
        AddMove("QueueMoveDown", queue.Neighbor(entryId, 1), QueuePlacement.After);
        AddMove("QueueAfterCurrent", queue.Snapshot.QueueEntryId, QueuePlacement.After);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(remove);

        void AddMove(string key, Guid? target, QueuePlacement placement)
        {
            var move = new MenuFlyoutItem
            {
                Text = new ResourceLoader().GetString(key),
                IsEnabled = target.HasValue && target != entryId
            };
            move.Click += async (_, _) =>
            {
                if (target is not { } id) return;
                await queue.MoveQueueItemAsync(entryId, id, placement);
                if (!keyboard || list is null) return;
                list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (!list.IsLoaded) return;
                    var item = list.Items.FirstOrDefault(row => row switch
                    {
                        AudioQueueRow a => a.QueueEntryId == entryId,
                        PlayerQueueItem v => v.Metadata.EntryId == entryId,
                        PlayerFileRow f => f.QueueEntryId == entryId,
                        _ => false
                    });
                    if (item is not null) FocusItem(list, item);
                });
            };
            menu.Items.Add(move);
        }
        menu.ShowAt(anchor);
    }

    private static T? Ancestor<T>(DependencyObject child) where T : DependencyObject
    {
        for (var node = VisualTreeHelper.GetParent(child); node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is T match) return match;
        return null;
    }
}
