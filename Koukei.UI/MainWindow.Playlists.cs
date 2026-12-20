using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private async void OpenPlaylist()
    {
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            foreach (var ext in LocalPlaylist.Extensions) picker.FileTypeFilter.Add(ext);
            if (await picker.PickSingleFileAsync() is { } file) await PlayLocalAsync(new[] { file.Path });
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private async void SavePlaylist()
    {
        var queue = _player.PlaybackQueue.Where(item => !Koukei.Mpv.NetworkMedia.IsKey(item.FilePath)).ToList();
        if (queue.Count != _player.PlaybackQueue.Count)
            ShowNotice(T("NetworkNotSaved"), InfoBarSeverity.Informational, false);
        var paths = queue.Select(item => item.Cue?.Sheet ?? item.FilePath).ToArray();
        var cueNumbers = new Dictionary<int, int>();
        for (int i = 0; i < queue.Count; i++) if (queue[i].Cue is { } cue) cueNumbers[i] = cue.Number;
        if (paths.Length == 0) return;
        try
        {
            var picker = new FileSavePicker { SuggestedFileName = "Koukei" };
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            foreach (var ext in LocalPlaylist.Extensions) picker.FileTypeChoices.Add(ext[1..].ToUpperInvariant(), new[] { ext });
            if (await picker.PickSaveFileAsync() is not { } file) return;
            if (!LocalPlaylist.Supports(file.Path)) throw new InvalidDataException(T("InvalidPlaylist"));
            await Task.Run(() => LocalPlaylist.Write(file.Path, paths, cueNumbers));
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void OnLocalFilesUnavailable(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        var count = _player.PlaybackQueue.Count(item => item.IsOffline);
        if (!_closing && count > 0)
            ShowNotice(string.Format(CultureInfo.CurrentCulture, T("OfflineCount"), count), InfoBarSeverity.Warning, false);
    });

    private async Task ReconnectAsync()
    {
        var offline = _player.PlaybackQueue.Where(item => item.IsOffline).ToArray();
        var found = await Task.Run(() => offline.Where(item => File.Exists(item.FilePath))
            .ToDictionary(item => item.QueueEntryId, item => item.FilePath));
        _player.ReconnectQueue(found);
        var remaining = offline.Length - found.Count;
        if (remaining > 0)
            ShowNotice(string.Format(CultureInfo.CurrentCulture, T("OfflineCount"), remaining), InfoBarSeverity.Warning, false);
    }

    internal async void LocateQueueEntry(Guid id)
    {
        var entry = _player.PlaybackQueue.FirstOrDefault(item => item.QueueEntryId == id && item.IsOffline);
        if (entry == null) return;
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            foreach (var ext in entry.Kind == MediaLibraryItemKind.Audio ? AudioExtensions : VideoExtensions)
                picker.FileTypeFilter.Add(ext);
            if (await picker.PickSingleFileAsync() is not { } file) return;
            if (!File.Exists(file.Path)) throw new FileNotFoundException(T("FilesUnavailable"));
            var paths = new Dictionary<Guid, string> { [id] = file.Path };
            var folder = Path.GetDirectoryName(file.Path)!;
            var original = Path.GetDirectoryName(entry.FilePath);
            var siblings = _player.PlaybackQueue.Where(row => row.IsOffline && row.QueueEntryId != id &&
                string.Equals(original, Path.GetDirectoryName(row.FilePath), StringComparison.OrdinalIgnoreCase)).ToArray();
            var candidates = await Task.Run(() => siblings.Select(row => (row.QueueEntryId,
                Path: Path.Combine(folder, Path.GetFileName(row.FilePath)))).Where(p => File.Exists(p.Path)).ToArray());
            if (candidates.Length > 0)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = T("ReconnectFolder"),
                    Content = string.Format(CultureInfo.CurrentCulture, T("ReconnectMatches"), folder, candidates.Length),
                    PrimaryButtonText = T("ReconnectAll"), SecondaryButtonText = T("ReconnectOne"),
                    CloseButtonText = _resources.GetString("PlayerSettings_Cancel"), DefaultButton = ContentDialogButton.Close
                };
                var result = await dialog.ShowAsync();
                if (result == ContentDialogResult.None) return;
                if (result == ContentDialogResult.Primary)
                    foreach (var match in candidates) paths[match.QueueEntryId] = match.Path;
            }
            _player.ReconnectQueue(paths);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    internal Task PlayQueueEntryAsync(Guid id) => PlayQueueEntryAsync(id, false);

    internal async Task PlayQueueEntryAsync(Guid id, bool background)
    {
        var item = _player.PlaybackQueue.FirstOrDefault(row => row.QueueEntryId == id);
        if (item == null) return;
        if (item.IsLocalFile && !item.IsOffline && !await Task.Run(() => File.Exists(item.FilePath)))
        {
            _player.MarkUnavailable(item.FilePath);
            return;
        }
        if (item.IsOffline)
        {
            if (!await Task.Run(() => File.Exists(item.FilePath)))
            {
                ShowNotice(T("OfflineHint"), InfoBarSeverity.Warning, false);
                return;
            }
            _player.ReconnectQueue(new Dictionary<Guid, string> { [id] = item.FilePath });
        }
        if (background) await _player.PlayInBackgroundAsync(id);
        else await _player.PlayQueueItemAsync(id);
    }

    private async void SearchQueue(FrameworkElement? source = null)
    {
        try
        {
            source ??= Root;
            var input = new TextBox { PlaceholderText = T("SearchHint"), MinHeight = 40 };
            AutomationProperties.SetName(input, T("SearchQueue"));
            var list = new ListView
            {
                MaxHeight = Math.Clamp(source.XamlRoot.Size.Height - 300, 100, 360),
                ItemTemplate = (DataTemplate)Root.Resources["QueueSearchTemplate"],
                SelectionMode = ListViewSelectionMode.None,
                IsItemClickEnabled = true
            };
            AutomationProperties.SetName(list, T("SearchQueue"));
            var empty = new TextBlock { Text = T("NoMatches"), TextWrapping = TextWrapping.Wrap };
            var dialog = new ContentDialog
            {
                XamlRoot = source.XamlRoot, Title = T("SearchQueue"),
                RequestedTheme = source.ActualTheme,
                CloseButtonText = _resources.GetString("PlayerSettings_Cancel"),
                Content = new StackPanel { Spacing = 8, Children = { input, list, empty } }
            };
            Guid? selected = null;
            void Filter()
            {
                var query = input.Text.Trim();
                var queue = _player.PlaybackQueue;
                var rows = new List<QueueSearchRow>();
                for (int i = 0; i < queue.Count; i++)
                {
                    var item = queue[i];
                    if (!LocalPlaylist.Matches(item, query)) continue;
                    var title = $"{i + 1} · {QueueRowActions.DisplayTitle(item)}";
                    var detail = string.Join(" · ", new[] { item.Artist, item.Album, Koukei.Mpv.NetworkMedia.DisplayPath(item.FilePath) }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    rows.Add(new(item.QueueEntryId, title, detail));
                }
                list.ItemsSource = rows;
                empty.Visibility = ToVisibility(rows.Count == 0);
                list.Visibility = ToVisibility(rows.Count > 0);
            }
            void Choose(QueueSearchRow row) { selected = row.Id; dialog.Hide(); }
            input.TextChanged += (_, _) => Filter();
            input.KeyDown += (_, args) =>
            {
                if (args.Key != VirtualKey.Enter || list.Items.Count == 0) return;
                args.Handled = true;
                Choose((QueueSearchRow)list.Items[0]);
            };
            list.ItemClick += (_, args) => Choose((QueueSearchRow)args.ClickedItem);
            list.PreviewKeyDown += (_, args) =>
            {
                if (args.Key != VirtualKey.Enter || QueueRowActions.GetPlaybackTarget(args.OriginalSource) is not QueueSearchRow row) return;
                args.Handled = true;
                Choose(row);
            };
            dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
            Filter();
            void OnQueueChange(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
            {
                if (dialog.XamlRoot != null) Filter();
            });
            _player.PlaybackQueueChanged += OnQueueChange;
            try { await dialog.ShowAsync(); }
            finally { _player.PlaybackQueueChanged -= OnQueueChange; }
            if (selected is { } id) await RunAsync(() => PlayQueueEntryAsync(id));
        }
        catch (Exception ex) { ReportError(ex); }
    }
}

public sealed record QueueSearchRow(Guid Id, string Title, string Detail)
{
    public string AccessibleName => $"{Title}, {Detail}";
}
