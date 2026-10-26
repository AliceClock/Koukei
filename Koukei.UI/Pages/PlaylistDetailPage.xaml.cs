using Koukei.UI.Controls;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Koukei.UI.Pages;

public sealed partial class PlaylistDetailPage : Page, INotifyPropertyChanged
{
    private readonly record struct PlaylistImportCounts(
        int Imported,
        int Failed,
        int AddedToPlaylist,
        int AlreadyInPlaylist)
    {
        public PlaylistImportCounts Add(PlaylistImportCounts other) => new(
            Imported + other.Imported,
            Failed + other.Failed,
            AddedToPlaylist + other.AddedToPlaylist,
            AlreadyInPlaylist + other.AlreadyInPlaylist);
    }

    private const int ImportBatchSize = 32;
    private readonly List<PlaylistDetailItemViewModel> _allItems = [];
    private readonly LatestOperationController _loadController = new();
    private readonly ResourceLoader _resourceLoader = new();
    private readonly string _retryText;
    private Guid _playlistId;
    private long _playlistRevision;
    private int _loadRequestId;
    private string _playlistName = string.Empty;
    private string _playlistDescription = string.Empty;
    private string? _loadErrorMessage;
    private bool _isLoading;
    private bool _isBusy;
    private bool _isViewInitialized;
    private bool _isSortDescending;
    private string _sortField = "PlaylistOrder";
    private CancellationTokenSource? _importCancellation;
    private PlaylistDetailItemViewModel? _draggedItem;
    private int _draggedItemOriginalIndex = -1;
    private PlaybackCoordinator? _playbackCoordinator;

    public PlaylistDetailPage()
    {
        InitializeComponent();
        _isViewInitialized = true;
        _retryText = StatePresenter.RetryText;
        UpdateSortState();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<PlaylistDetailItemViewModel> Items { get; } = [];

    public string PlaylistName
    {
        get => _playlistName;
        private set
        {
            if (_playlistName == value)
            {
                return;
            }

            _playlistName = value;
            OnPropertyChanged();
        }
    }

    public string PlaylistDescription
    {
        get => _playlistDescription;
        private set
        {
            if (_playlistDescription == value)
            {
                return;
            }

            _playlistDescription = value;
            OnPropertyChanged();
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not Guid playlistId || playlistId == Guid.Empty)
        {
            _loadErrorMessage = GetResourceString(
                "PlaylistDetailPage_InvalidPlaylist",
                "The playlist could not be opened.");
            UpdatePageState();
            FooterStatusBar.ShowBusy(
                GetResourceString("Common_PageStatus_LoadFailed", "Failed to load"));
            return;
        }

        _playlistId = playlistId;
        if (App.Services is not null)
        {
            _playbackCoordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            _playbackCoordinator.PlaybackQueueChanged += PlaybackCoordinator_PlaybackQueueChanged;
        }

        _ = LoadPlaylistAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _loadRequestId++;
        _loadController.Cancel();
        _importCancellation?.Cancel();
        if (_playbackCoordinator is not null)
        {
            _playbackCoordinator.PlaybackQueueChanged -= PlaybackCoordinator_PlaybackQueueChanged;
            _playbackCoordinator = null;
        }

        base.OnNavigatedFrom(e);
    }

    private async Task LoadPlaylistAsync()
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(OperationInfoBar);
        if (_playlistId == Guid.Empty || App.Services is null)
        {
            return;
        }

        var requestId = ++_loadRequestId;
        var hadItems = _allItems.Count > 0;
        _isLoading = true;
        _loadErrorMessage = null;
        Koukei.UI.Controls.InfoBarFeedback.Clear(OperationInfoBar);
        FooterStatusBar.ShowBusy(
            GetResourceString(
                hadItems
                    ? "Common_PageStatus_Refreshing"
                    : "Common_PageStatus_Loading",
                hadItems ? "Refreshing..." : "Loading..."));
        UpdatePageState();

        await _loadController.RunAsync(
            async cancellationToken =>
            {
                using var scope = App.Services.CreateScope();
                var playlistBus = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
                return await playlistBus.GetAsync(_playlistId, cancellationToken)
                    ?? throw new InvalidOperationException(
                        GetResourceString(
                            "PlaylistDetailPage_NotFound",
                            "The playlist no longer exists."));
            },
            ApplyPlaylist,
            exception => _loadErrorMessage = exception.Message);

        if (requestId != _loadRequestId)
        {
            return;
        }

        _isLoading = false;
        UpdatePageState();
        if (!string.IsNullOrWhiteSpace(_loadErrorMessage) && _allItems.Count == 0)
        {
            FooterStatusBar.ShowBusy(
                GetResourceString("Common_PageStatus_LoadFailed", "Failed to load"));
        }
        else
        {
            FooterStatusBar.ClearOverride();
        }

        if (_allItems.Count > 0 && !string.IsNullOrWhiteSpace(_loadErrorMessage))
        {
            Koukei.UI.Controls.InfoBarFeedback.Show(OperationInfoBar, GetResourceString(
                "PlaylistDetailPage_RefreshFailed",
                "Could not refresh the playlist"), _loadErrorMessage, InfoBarSeverity.Error);
        }

        if (!hadItems && Items.Count > 0)
        {
            _ = DispatcherQueue.TryEnqueue(() =>
                _ = MotionHelper.AnimateVisibleItemsEntranceAsync(ItemList));
        }
    }

    private void ApplyPlaylist(PlaylistDetail playlist)
    {
        _playlistRevision = playlist.Revision;
        PlaylistName = playlist.Name;
        PlaylistDescription = string.IsNullOrWhiteSpace(playlist.Description)
            ? GetResourceString("PlaylistsPage_NoDescription", "No description")
            : playlist.Description;
        ReconcileAllItems(playlist.Items.Select(item => new PlaylistDetailItemViewModel(item)).ToArray());
        UpdateHeaderSummary(playlist.Description);
        var covers = _allItems.Select(item => item.ThumbnailSource).Where(source => source is not null).Take(3).ToArray();
        PlaylistArtwork.FrontSource = covers.ElementAtOrDefault(0);
        PlaylistArtwork.MiddleSource = covers.ElementAtOrDefault(1);
        PlaylistArtwork.BackSource = covers.ElementAtOrDefault(2);
        RefreshVisibleItems();
        UpdatePlaybackState();
        UpdateStatus();
    }

    private void ReconcileAllItems(IReadOnlyList<PlaylistDetailItemViewModel> desiredItems)
    {
        for (var targetIndex = 0; targetIndex < desiredItems.Count; targetIndex++)
        {
            var desiredItem = desiredItems[targetIndex];
            if (targetIndex < _allItems.Count &&
                _allItems[targetIndex].PlaylistItemId == desiredItem.PlaylistItemId)
            {
                _allItems[targetIndex].ApplySnapshot(desiredItem);
                continue;
            }

            var currentIndex = -1;
            for (var index = targetIndex + 1; index < _allItems.Count; index++)
            {
                if (_allItems[index].PlaylistItemId == desiredItem.PlaylistItemId)
                {
                    currentIndex = index;
                    break;
                }
            }

            if (currentIndex >= 0)
            {
                var existing = _allItems[currentIndex];
                _allItems.RemoveAt(currentIndex);
                _allItems.Insert(targetIndex, existing);
                existing.ApplySnapshot(desiredItem);
            }
            else
            {
                _allItems.Insert(targetIndex, desiredItem);
            }
        }

        while (_allItems.Count > desiredItems.Count)
        {
            _allItems.RemoveAt(_allItems.Count - 1);
        }
    }

    private void RefreshVisibleItems()
    {
        var selectedIds = ItemList.SelectedItems
            .OfType<PlaylistDetailItemViewModel>()
            .Select(item => item.PlaylistItemId)
            .ToHashSet();
        ItemList.SelectedItems.Clear();
        var searchText = SearchBox.Text.Trim();
        IEnumerable<PlaylistDetailItemViewModel> query = _allItems;
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            query = query.Where(item =>
                item.Title.Contains(searchText, StringComparison.CurrentCultureIgnoreCase) ||
                item.SecondaryText.Contains(searchText, StringComparison.CurrentCultureIgnoreCase) ||
                item.FilePath.Contains(searchText, StringComparison.CurrentCultureIgnoreCase) ||
                item.KindLabel.Contains(searchText, StringComparison.CurrentCultureIgnoreCase));
        }

        query = _sortField switch
        {
            "Title" when _isSortDescending => query
                .OrderByDescending(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
            "Title" => query.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
            "Duration" when _isSortDescending => query
                .OrderByDescending(item => item.Duration ?? TimeSpan.MinValue),
            "Duration" => query.OrderBy(item => item.Duration ?? TimeSpan.MaxValue),
            "Kind" when _isSortDescending => query
                .OrderByDescending(item => item.KindLabel, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
            "Kind" => query
                .OrderBy(item => item.KindLabel, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
            "PlaylistOrder" when _isSortDescending => query.Reverse(),
            _ => query
        };

        ReconcileVisibleItems(query.ToArray());
        foreach (var item in Items.Where(item => selectedIds.Contains(item.PlaylistItemId)))
        {
            ItemList.SelectedItems.Add(item);
        }

        UpdatePageState();
        UpdateStatus();
    }

    private void ReconcileVisibleItems(IReadOnlyList<PlaylistDetailItemViewModel> desiredItems)
    {
        for (var targetIndex = 0; targetIndex < desiredItems.Count; targetIndex++)
        {
            var desiredItem = desiredItems[targetIndex];
            if (targetIndex < Items.Count &&
                Items[targetIndex].PlaylistItemId == desiredItem.PlaylistItemId)
            {
                continue;
            }

            var currentIndex = -1;
            for (var index = targetIndex + 1; index < Items.Count; index++)
            {
                if (Items[index].PlaylistItemId == desiredItem.PlaylistItemId)
                {
                    currentIndex = index;
                    break;
                }
            }

            if (currentIndex >= 0)
            {
                Items.Move(currentIndex, targetIndex);
            }
            else
            {
                Items.Insert(targetIndex, desiredItem);
            }
        }

        while (Items.Count > desiredItems.Count)
        {
            Items.RemoveAt(Items.Count - 1);
        }
    }

    private void UpdatePageState()
    {
        var hasAnyItems = _allItems.Count > 0;
        var hasVisibleItems = Items.Count > 0;
        var hasSearch = !string.IsNullOrWhiteSpace(SearchBox.Text);
        var isInitialLoading = _isLoading && !hasAnyItems;
        var isInitialError = !_isLoading &&
            !hasAnyItems &&
            !string.IsNullOrWhiteSpace(_loadErrorMessage);
        StatePresenter.State = isInitialLoading
            ? PageViewState.InitialLoading
            : isInitialError
                ? PageViewState.Error
                : !hasAnyItems
                    ? PageViewState.Empty
                    : !hasVisibleItems && hasSearch
                        ? PageViewState.NoResults
                    : _isLoading
                        ? PageViewState.Refreshing
                        : PageViewState.Content;
        StatePresenter.Title = isInitialLoading
            ? GetResourceString("PlaylistDetailPage_Loading", "Loading playlist")
            : isInitialError
                ? GetResourceString("PlaylistDetailPage_LoadFailed", "Could not load playlist")
                : !hasAnyItems
                    ? GetResourceString("PlaylistDetailPage_EmptyTitleMessage", "This playlist is empty")
                    : !hasVisibleItems && hasSearch
                        ? GetResourceString("PlaylistDetailPage_NoResultsTitle", "No matching items")
                    : string.Empty;
        StatePresenter.Description = isInitialError
            ? _loadErrorMessage ?? string.Empty
            : !hasAnyItems
                ? GetResourceString(
                    "PlaylistDetailPage_EmptyDescriptionMessage",
                    "Use Add files or Add folder to add audio and video.")
                : !hasVisibleItems && hasSearch
                    ? GetResourceString(
                        "PlaylistDetailPage_NoResultsDescription",
                        "Try another title, artist, album, file name, or media type.")
                : string.Empty;
        StatePresenter.RetryText = isInitialError ? _retryText : string.Empty;
        UpdateCommandState();
    }

    private void UpdateCommandState()
    {
        AddFilesButton.IsEnabled = !_isBusy && App.Services is not null;
        AddFolderButton.IsEnabled = !_isBusy && App.Services is not null;
        RefreshButton.IsEnabled = !_isBusy && !_isLoading;
        SearchBox.IsEnabled = !_isBusy && !_isLoading;
        SortButton.IsEnabled = !_isBusy && !_isLoading;
        ItemList.IsEnabled = !_isBusy;
        var canReorder = !_isBusy &&
            string.IsNullOrWhiteSpace(SearchBox.Text) &&
            _sortField == "PlaylistOrder" &&
            !_isSortDescending;
        ItemList.CanDragItems = canReorder;
        ItemList.CanReorderItems = canReorder;
        ItemList.ReorderMode = canReorder ? ListViewReorderMode.Enabled : ListViewReorderMode.Disabled;
        UpdateSelectionState();
    }

    private void UpdateSelectionState()
    {
        if (!_isViewInitialized ||
            ItemList is null ||
            SelectedCountText is null ||
            SelectionActionBar is null)
        {
            return;
        }

        var selectedItems = GetOrderedSelectedItems();
        var selectedIds = selectedItems
            .Select(item => item.PlaylistItemId)
            .ToHashSet();
        foreach (var item in _allItems)
        {
            item.IsSelected = selectedIds.Contains(item.PlaylistItemId);
        }

        var hasSelection = selectedItems.Count > 0;
        var hasPlayableSelection = selectedItems.Any(item => item.IsPlayable);
        SelectedCountText.Text = string.Format(CultureInfo.CurrentCulture,
            GetResourceString("PlaylistDetailPage_SelectedFormat", "{0} selected"), selectedItems.Count);
        SelectionActionBar.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        SelectionActionBar.IsEnabled = !_isBusy;
        PlaySelectedButton.IsEnabled = !_isBusy && hasPlayableSelection;
        QueueSelectedButton.IsEnabled = !_isBusy && hasPlayableSelection;
        RemoveSelectedButton.IsEnabled = !_isBusy && hasSelection;
        UpdateFooterSummary();
    }

    private void UpdateStatus()
    {
        UpdateSelectionState();
    }

    /// <summary>Breadcrumb family and the "description · N items · total time" line under the name.</summary>
    private void UpdateHeaderSummary(string? description)
    {
        var audio = _allItems.Count(item => item.Kind == MediaLibraryItemKind.Audio);
        FamilyCrumbText.Text = audio * 2 > _allItems.Count && _allItems.Count > 0
            ? GetResourceString("PlaylistDetailPage_FamilyAudio", "Audio")
            : GetResourceString("PlaylistDetailPage_FamilyVideo", "Video");
        var total = TimeSpan.FromTicks(_allItems.Sum(item => item.Duration?.Ticks ?? 0));
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(description)) parts.Add(description.Trim());
        parts.Add(string.Format(CultureInfo.CurrentCulture, GetResourceString("PlaylistDetailPage_ItemCountFormat", "{0} items"), _allItems.Count));
        if (total > TimeSpan.Zero)
            parts.Add(total.TotalHours >= 1
                ? string.Format(CultureInfo.CurrentCulture, GetResourceString("MediaDetail_DurationHoursFormat", "{0} h {1} min"), (int)total.TotalHours, total.Minutes)
                : string.Format(CultureInfo.CurrentCulture, GetResourceString("MediaDetail_DurationMinutesFormat", "{0} min"), Math.Max(1, (int)Math.Round(total.TotalMinutes))));
        PlaylistSummaryText.Text = string.Join(" · ", parts);
        PlayAllButton.IsEnabled = ShuffleButton.IsEnabled = _allItems.Any(item => item.IsPlayable);
    }

    private async void PlayAllButton_Click(object sender, RoutedEventArgs e) => await PlayAsync(null);

    private async void ShuffleButton_Click(object sender, RoutedEventArgs e) => await PlayAsync(null, shuffle: true);

    private void UpdateFooterSummary()
    {
        if (!_isViewInitialized || FooterStatusBar is null || ItemList is null)
        {
            return;
        }

        if (_allItems.Count == 0)
        {
            FooterStatusBar.SetSummary(
                GetResourceString("Common_PageStatus_Empty", "0 items"));
            return;
        }

        var selectedCount = ItemList.SelectedItems.Count;
        var playableCount = _allItems.Count(item => item.IsPlayable);
        FooterStatusBar.SetSummary(
            selectedCount > 0
                ? string.Format(
                    GetResourceString(
                        "PlaylistDetailPage_StatusSummaryWithSelection",
                        "{0} shown / {1} total · {2} playable · {3} selected"),
                    Items.Count,
                    _allItems.Count,
                    playableCount,
                    selectedCount)
                : string.Format(
                    GetResourceString(
                        "PlaylistDetailPage_StatusSummary",
                        "{0} shown / {1} total · {2} playable"),
                    Items.Count,
                    _allItems.Count,
                    playableCount));
    }

    private void RootLayout_ResponsiveLayoutChanged(object sender, ResponsiveLayoutChangedEventArgs e)
    {
        if (!_isViewInitialized ||
            OperationInfoBar is null ||
            ContentRegion is null ||
            SearchAndSortPanel is null)
        {
            return;
        }

        var breakpoint = e.Breakpoint;
        var stackCommands = breakpoint is UiBreakpoint.Compact or UiBreakpoint.Medium;

        SearchBox.Width = stackCommands
            ? double.NaN
            : breakpoint == UiBreakpoint.Wide ? 320 : 240;
        SearchBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        SortButtonLabel.Visibility = breakpoint == UiBreakpoint.Compact
            ? Visibility.Collapsed
            : Visibility.Visible;
        OperationInfoBar.Margin = new Thickness(0, 8, 0, 0);
        ContentRegion.Padding = default;
        Grid.SetRow(SelectionActionBar, breakpoint == UiBreakpoint.Compact ? 1 : 0);
        Grid.SetColumn(SelectionActionBar, breakpoint == UiBreakpoint.Compact ? 0 : 1);
        Grid.SetColumnSpan(SelectionActionBar, breakpoint == UiBreakpoint.Compact ? 2 : 1);
        SelectionActionBar.Margin = breakpoint == UiBreakpoint.Compact ? default : new Thickness(12, 0, 0, 0);
    }

    private void SearchBox_TextChanged(
        AutoSuggestBox sender,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            RefreshVisibleItems();
        }
    }

    private void SortMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioMenuFlyoutItem item || item.Tag is not string value)
        {
            return;
        }

        if (value is "Ascending" or "Descending")
        {
            _isSortDescending = value == "Descending";
        }
        else
        {
            _sortField = value;
        }

        UpdateSortState();
        RefreshVisibleItems();
    }

    private void UpdateSortState()
    {
        if (!_isViewInitialized || SortButtonLabel is null || SortDirectionIcon is null)
        {
            return;
        }

        SortButtonLabel.Text = _sortField switch
        {
            "Title" => GetResourceString("LibraryPage_SortCurrent_Title", "Title"),
            "Duration" => GetResourceString("LibraryPage_SortCurrent_Duration", "Duration"),
            "Kind" => GetResourceString("PlaylistDetailPage_SortCurrent_Kind", "Media type"),
            _ => GetResourceString("PlaylistDetailPage_SortCurrent_PlaylistOrder", "Playlist order")
        };
        SortDirectionIcon.Glyph = _isSortDescending ? "\uE70D" : "\uE70E";
    }

    private Task AddFilesAsync() => RunOperationAsync(
        async () =>
        {
            if (_playlistId == Guid.Empty) return;
            var importer = App.Services.GetRequiredService<MediaImportDialogService>();
            var result = await importer.ImportFilesAsync(XamlRoot, playlistId: _playlistId);
            if (result.HasChanges)
            {
                await LoadPlaylistAsync();
            }
        },
        GetResourceString("LibraryPage_FailedToAddFilesDialog_Title", "Failed to add files"));

    private Task AddFolderAsync() => RunOperationAsync(
        async () =>
        {
            if (_playlistId == Guid.Empty) return;
            var importer = App.Services.GetRequiredService<MediaImportDialogService>();
            var result = await importer.ImportFolderAsync(XamlRoot, playlistId: _playlistId);
            if (result.HasChanges)
            {
                await LoadPlaylistAsync();
            }
        },
        GetResourceString("LibraryPage_FailedToAddFolderDialog_Title", "Failed to add folder"));

    private async Task RunImportOperationAsync(
        Func<CancellationToken, Task> operation,
        string errorTitle)
    {
        if (_isBusy || App.Services is null)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        var previousCancellation = _importCancellation;
        _importCancellation = cancellation;
        previousCancellation?.Cancel();

        try
        {
            await RunOperationAsync(
                () => operation(cancellation.Token),
                errorTitle);
        }
        finally
        {
            if (ReferenceEquals(_importCancellation, cancellation))
            {
                _importCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private async Task ImportPathsToPlaylistAsync(
        IReadOnlyList<string> requestedPaths,
        CancellationToken cancellationToken)
    {
        var supportedExtensions = MediaLibraryPage.GetSupportedMediaExtensions();
        var paths = requestedPaths
            .Where(path =>
                !string.IsNullOrWhiteSpace(path) &&
                supportedExtensions.Contains(Path.GetExtension(path)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0)
        {
            Koukei.UI.Controls.InfoBarFeedback.Show(OperationInfoBar, GetResourceString(
                "PlaylistDetailPage_NoFilesTitle",
                "No media files"), GetResourceString(
                "PlaylistDetailPage_NoFilesMessage",
                "No supported audio or video files were found."), InfoBarSeverity.Informational);
            FooterStatusBar.ClearOverride();
            return;
        }

        FooterStatusBar.ShowBusy(
            GetResourceString("Common_PageStatus_Working", "Working..."));
        using var scope = App.Services.CreateScope();
        var mediaFiles = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var playlistBus = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
        var progressFormat = GetResourceString(
            "PlaylistDetailPage_ImportProgress",
            "Processing {0}/{1}: {2}");

        var existingPaths = await mediaFiles.GetImportedPathsAsync(paths, cancellationToken);
        var pendingItems = new List<(MediaItemViewModel Item, Guid MediaFileId, ProbeTargetConfirmation Confirmation)>(
            paths.Length - existingPaths.Count);
        var failedCount = 0;
        for (var index = 0; index < paths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = paths[index];
            FooterStatusBar.ShowBusy(string.Format(
                progressFormat,
                index + 1,
                paths.Length,
                Path.GetFileName(path)));
            if (existingPaths.Contains(path))
            {
                continue;
            }

            MediaFileSummary? discoveredFile = null;
            using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(OperationInfoBar);
            try
            {
                var file = new FileInfo(path);
                file.Refresh();
                discoveredFile = await mediaFiles.RegisterDiscoveredFileAsync(
                    new MediaFileDiscovery
                    {
                        Path = file.FullName,
                        FileSize = file.Exists ? file.Length : null,
                        FileCreatedAt = file.Exists
                            ? new DateTimeOffset(file.CreationTimeUtc)
                            : null,
                        FileModifiedAt = file.Exists
                            ? new DateTimeOffset(file.LastWriteTimeUtc)
                            : null
                    },
                    cancellationToken);
                var confirmation = await mediaFiles.ReadProbeConfirmationAsync(discoveredFile.Id, cancellationToken: cancellationToken);
                var item = await MediaLibraryPage.CreateMediaItemAsync(
                    path,
                    cancellationToken);
                if (item.Kind is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video)
                {
                    item.Category = item.Kind == MediaLibraryItemKind.Audio
                        ? MediaLibraryCategory.OtherAudio
                        : MediaLibraryCategory.OtherVideo;
                    pendingItems.Add((item, discoveredFile.Id, confirmation));
                }
                else
                {
                    await mediaFiles.SetFileProbeStatusAsync(
                        discoveredFile.Id,
                        MediaFileProbeStatus.Unsupported,
                        "The detected file is not playable audio or video.",
                        cancellationToken);
                    failedCount++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to import '{path}' into playlist: {ex.Message}");
                if (discoveredFile is not null)
                {
                    try
                    {
                        await mediaFiles.SetFileProbeStatusAsync(
                            discoveredFile.Id,
                            ex is InvalidDataException
                                ? MediaFileProbeStatus.Unsupported
                                : MediaFileProbeStatus.Failed,
                            ex.Message,
                            CancellationToken.None);
                    }
                    catch
                    {
                    }
                }
                failedCount++;
            }
        }

        var playbackCoordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
        var importedCount = 0;
        if (pendingItems.Count > 0)
        {
            var addedItems = new List<MediaLibraryItem>(pendingItems.Count);
            foreach (var (item, mediaFileId, confirmation) in pendingItems)
            {
                try
                {
                    addedItems.Add(await mediaFiles.CompleteDiscoveredFileAsync(
                        confirmation,
                        MediaLibraryPage.CreateMediaImportRequest(item),
                        cancellationToken));
                    importedCount++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failedCount++;
                    try
                    {
                        await mediaFiles.SetFileProbeStatusAsync(
                            mediaFileId,
                            MediaFileProbeStatus.Failed,
                            ex.Message,
                            CancellationToken.None);
                    }
                    catch
                    {
                    }
                }
            }

            playbackCoordinator.SynchronizeQueueItems(
                addedItems
                    .Select(item => new PlaybackQueueEntry(
                        item.Id,
                        item.Name,
                        item.Path,
                        item.Kind,
                        item.Artist,
                        item.Album,
                        item.ThumbnailPath,
                        item.PlaybackPosition,
                        MediaAttachmentSelector.FindPreferredPath(item.Attachments, item.Kind)))
                    .ToArray());
            if (addedItems.Count > 0)
            {
                await App.Services.GetRequiredService<IMediaOrganizationSuggestionCoordinator>()
                    .ProcessNowAsync(
                        MediaOrganizationSuggestionTrigger.Import,
                        addedItems.Select(item => item.Id).ToArray(),
                        cancellationToken);
            }
        }

        var counts = new PlaylistImportCounts(
            importedCount,
            failedCount,
            AddedToPlaylist: 0,
            AlreadyInPlaylist: 0);
        for (var offset = 0; offset < paths.Length; offset += ImportBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = paths.Skip(offset).Take(ImportBatchSize).ToArray();
            var persistedItems = await mediaFiles.GetPlaybackItemsByPathsAsync(
                batch,
                cancellationToken);
            var persistedByPath = persistedItems
                .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First(),
                    StringComparer.OrdinalIgnoreCase);
            var orderedPersistedItems = batch
                .Where(persistedByPath.ContainsKey)
                .Select(path => persistedByPath[path])
                .ToArray();
            var addResult = await playlistBus.AddItemsAsync(
                _playlistId,
                orderedPersistedItems.Select(item => item.Id).ToArray(),
                _playlistRevision,
                cancellationToken);
            _playlistRevision = addResult.Revision;
            counts = counts.Add(new PlaylistImportCounts(
                Imported: 0,
                Failed: addResult.MissingCount,
                AddedToPlaylist: addResult.AddedCount,
                AlreadyInPlaylist: addResult.DuplicateCount));
        }

        await LoadPlaylistAsync();
        FooterStatusBar.ShowTransient(string.Format(
            GetResourceString(
                "PlaylistDetailPage_ImportResult",
                "Added {0} items; {1} already present; imported {2}; failed {3}"),
            counts.AddedToPlaylist,
            counts.AlreadyInPlaylist,
            counts.Imported,
            counts.Failed));
    }

    private void InitializePicker(object picker)
    {
        if (App.MainWindow is not { } window)
        {
            throw new InvalidOperationException(
                GetResourceString(
                    "LibraryPage_FilePickerNoWindow",
                    "The file picker could not find the main application window."));
        }

        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                GetResourceString(
                    "LibraryPage_FilePickerNoWindow",
                    "The file picker could not find the main application window."));
        }

        try
        {
            InitializeWithWindow.Initialize(picker, hwnd);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException(
                string.Format(
                    GetResourceString(
                        "LibraryPage_FilePickerInitializeFailed",
                        "Failed to initialize the file picker: {0}"),
                    ex.Message),
                ex);
        }
    }

    private IReadOnlyList<PlaylistDetailItemViewModel> GetOrderedSelectedItems()
    {
        var selectedIds = ItemList.SelectedItems
            .OfType<PlaylistDetailItemViewModel>()
            .Select(item => item.PlaylistItemId)
            .ToHashSet();
        return Items
            .Where(item => selectedIds.Contains(item.PlaylistItemId))
            .ToArray();
    }

    private IReadOnlyList<PlaybackQueueEntry> CreatePlayableEntries() =>
        CreatePlayableEntries(Items);

    private static IReadOnlyList<PlaybackQueueEntry> CreatePlayableEntries(
        IEnumerable<PlaylistDetailItemViewModel> source)
    {
        var identities = new HashSet<(Guid, Guid?, Guid?)>();
        return source
            .Where(item => item.IsPlayable && identities.Add((item.MediaId, item.VersionId, item.VersionPartId)))
            .Select(CreatePlaybackQueueEntry)
            .ToArray();
    }

    private static PlaybackQueueEntry CreatePlaybackQueueEntry(
        PlaylistDetailItemViewModel item) =>
        new(
            item.MediaId,
            item.Title,
            item.FilePath,
            item.Kind,
            item.Artist,
            item.Album,
            item.ThumbnailPath,
            item.PlaybackPosition,
            item.PreferredAttachmentPath, VersionId: item.VersionId, VersionPartId: item.VersionPartId);

    private async Task PlayAsync(PlaylistDetailItemViewModel? startItem, bool shuffle = false)
    {
        if (_isBusy || _playbackCoordinator is null)
        {
            return;
        }

        var entries = CreatePlayableEntries();
        if (shuffle) entries = entries.OrderBy(_ => Random.Shared.Next()).ToList();
        if (entries.Count == 0)
        {
            return;
        }

        var startIndex = 0;
        if (startItem is not null)
        {
            startIndex = entries
                .Select((item, index) => (item, index))
                .FirstOrDefault(pair =>
                    pair.item.MediaId == startItem.MediaId ||
                    string.Equals(
                        pair.item.FilePath,
                        startItem.FilePath,
                        StringComparison.OrdinalIgnoreCase))
                .index;
        }

        await RunOperationAsync(
            async () =>
            {
                await _playbackCoordinator.PlayPlaylistAsync(entries, startIndex);
                FooterStatusBar.ShowTransient(string.Format(
                    GetResourceString(
                        "PlaylistDetailPage_Playing",
                        "Playing {0} items"),
                    entries.Count));
            },
            GetResourceString(
                "PlaylistDetailPage_PlayFailed",
                "Could not play the playlist"));
    }

    private async Task QueueAllAsync()
    {
        if (_isBusy || _playbackCoordinator is null)
        {
            return;
        }

        var entries = CreatePlayableEntries();
        if (entries.Count == 0)
        {
            return;
        }

        await RunOperationAsync(
            async () =>
            {
                foreach (var entry in entries)
                {
                    await _playbackCoordinator.EnqueueItemAsync(entry);
                }

                FooterStatusBar.ShowTransient(string.Format(
                    GetResourceString(
                        "PlaylistDetailPage_Queued",
                        "Added {0} items to the playback queue"),
                    entries.Count));
            },
            GetResourceString(
                "PlaylistDetailPage_QueueFailed",
                "Could not add the playlist to the playback queue"));
    }

    private async Task PlaySelectedAsync()
    {
        if (_isBusy || _playbackCoordinator is null)
        {
            return;
        }

        var entries = CreatePlayableEntries(GetOrderedSelectedItems());
        if (entries.Count == 0)
        {
            return;
        }

        await RunOperationAsync(
            async () =>
            {
                await _playbackCoordinator.PlayPlaylistAsync(entries, startIndex: 0);
                FooterStatusBar.ShowTransient(string.Format(
                    GetResourceString(
                        "PlaylistDetailPage_PlayingSelected",
                        "Playing {0} selected items"),
                    entries.Count));
            },
            GetResourceString(
                "PlaylistDetailPage_PlaySelectedFailed",
                "Could not play the selected items"));
    }

    private async Task QueueSelectedAsync()
    {
        if (_isBusy || _playbackCoordinator is null)
        {
            return;
        }

        var entries = CreatePlayableEntries(GetOrderedSelectedItems());
        if (entries.Count == 0)
        {
            return;
        }

        await RunOperationAsync(
            async () =>
            {
                foreach (var entry in entries)
                {
                    await _playbackCoordinator.EnqueueItemAsync(entry);
                }

                FooterStatusBar.ShowTransient(string.Format(
                    GetResourceString(
                        "PlaylistDetailPage_QueuedSelected",
                        "Added {0} selected items to the playback queue"),
                    entries.Count));
            },
            GetResourceString(
                "PlaylistDetailPage_QueueSelectedFailed",
                "Could not add the selected items to the playback queue"));
    }

    private async Task QueueItemAsync(PlaylistDetailItemViewModel item)
    {
        if (_isBusy || _playbackCoordinator is null || !item.IsPlayable)
        {
            return;
        }

        await RunOperationAsync(
            async () =>
            {
                await _playbackCoordinator.EnqueueItemAsync(CreatePlaybackQueueEntry(item));
                FooterStatusBar.ShowTransient(string.Format(
                    GetResourceString(
                        "PlaylistDetailPage_QueuedItem",
                        "Added \"{0}\" to the playback queue"),
                    item.Title));
            },
            GetResourceString(
                "PlaylistDetailPage_QueueItemFailed",
                "Could not add the item to the playback queue"));
    }

    private Task RemoveItemAsync(PlaylistDetailItemViewModel item) => RemovePlaylistEntriesAsync([item.PlaylistItemId]);

    private Task RemoveSelectedAsync() => RemovePlaylistEntriesAsync(GetOrderedSelectedItems().Select(item => item.PlaylistItemId).ToArray());

    private async Task RemovePlaylistEntriesAsync(Guid[] ids)
    {
        if (ids.Length == 0) return;
        await RunOperationAsync(async () =>
        {
            var result = await MediaDeletionCoordinator.ConfirmAndDeleteAsync(Content.XamlRoot,
                new MediaDeletionRequest { Operation = MediaDeletionOperation.PlaylistMembership, OwnerId = _playlistId, Ids = ids });
            if (result is null) return;
            await LoadPlaylistAsync();
            FooterStatusBar.ShowTransient(string.Format(GetResourceString("PlaylistDetailPage_RemovedSelected", "Removed {0} selected items"), result.AffectedCount));
        }, GetResourceString("PlaylistDetailPage_RemoveFailed", "Could not remove the item"));
    }

    private async Task ClearAsync()
    {
        await RunOperationAsync(async () =>
        {
            var result = await MediaDeletionCoordinator.ConfirmAndDeleteAsync(Content.XamlRoot,
                new MediaDeletionRequest { Operation = MediaDeletionOperation.ClearPlaylist, OwnerId = _playlistId });
            if (result is null) return;
            await LoadPlaylistAsync();
            FooterStatusBar.ShowTransient(GetResourceString("PlaylistDetailPage_Cleared", "Playlist cleared"));
        }, GetResourceString("PlaylistDetailPage_ClearFailed", "Could not clear the playlist"));
    }

    private async Task RunOperationAsync(Func<Task> operation, string errorTitle)
    {
        if (_isBusy || App.Services is null)
        {
            return;
        }

        _isBusy = true;
        Koukei.UI.Controls.InfoBarFeedback.Clear(OperationInfoBar);
        UpdateCommandState();
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(OperationInfoBar);
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            FooterStatusBar.ClearOverride();
        }
        catch (Exception ex)
        {
            FooterStatusBar.ClearOverride();
            Koukei.UI.Controls.InfoBarFeedback.Show(OperationInfoBar, errorTitle,
                ex is PlaylistConflictException
                    ? GetResourceString("Playlist_ReorderConflict", "The playlist changed. Refresh before reordering again.")
                    : ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _isBusy = false;
            UpdatePageState();
        }
    }

    private void PlaybackCoordinator_PlaybackQueueChanged(object? sender, EventArgs e)
    {
        _ = DispatcherQueue.TryEnqueue(UpdatePlaybackState);
    }

    private void UpdatePlaybackState()
    {
        var current = _playbackCoordinator?.PlaybackQueue.FirstOrDefault(item => item.IsCurrent);
        foreach (var item in _allItems)
        {
            item.IsCurrent = current is not null &&
                ((current.MediaId is not null && current.MediaId == item.MediaId) ||
                 string.Equals(current.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) =>
        NavigateBack();

    private async void AddFilesButton_Click(object sender, RoutedEventArgs e) =>
        await AddFilesAsync();

    private async void AddFolderButton_Click(object sender, RoutedEventArgs e) =>
        await AddFolderAsync();

    private void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        _ = LoadPlaylistAsync();

    private async void PlaySelectedButton_Click(object sender, RoutedEventArgs e) =>
        await PlaySelectedAsync();

    private async void QueueSelectedButton_Click(object sender, RoutedEventArgs e) =>
        await QueueSelectedAsync();

    private async void RemoveSelectedButton_Click(object sender, RoutedEventArgs e) =>
        await RemoveSelectedAsync();

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        ItemList.SelectedItems.Clear();
        ItemList.Focus(FocusState.Programmatic);
    }

    private void StatePresenter_RetryRequested(object? sender, EventArgs e) =>
        _ = LoadPlaylistAsync();

    private async void PlayItemMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistDetailItemViewModel item })
        {
            await PlayAsync(item);
        }
    }

    private async void QueueItemMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistDetailItemViewModel item })
        {
            await QueueItemAsync(item);
        }
    }

    private async void RemoveItemMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PlaylistDetailItemViewModel item })
        {
            await RemoveItemAsync(item);
        }
    }

    private async void ItemList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (GetItemFromOriginalSource(e.OriginalSource) is { IsPlayable: true } item)
        {
            e.Handled = true;
            await PlayAsync(item);
        }
    }

    private async void ItemList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ItemList.SelectedItem is not PlaylistDetailItemViewModel item)
        {
            return;
        }

        if (e.Key == VirtualKey.Enter && item.IsPlayable)
        {
            e.Handled = true;
            await PlayAsync(item);
        }
        else if (e.Key == VirtualKey.Delete)
        {
            e.Handled = true;
            await RemoveSelectedAsync();
        }
    }

    private void ItemList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateSelectionState();

    private void ItemCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: PlaylistDetailItemViewModel item } checkBox)
        {
            return;
        }

        if (checkBox.IsChecked == true)
        {
            if (!ItemList.SelectedItems.Contains(item))
            {
                ItemList.SelectedItems.Add(item);
            }
        }
        else
        {
            ItemList.SelectedItems.Remove(item);
        }
    }

    private void ItemList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.Count != 1)
        {
            e.Cancel = true;
            _draggedItem = null;
            _draggedItemOriginalIndex = -1;
            return;
        }

        _draggedItem = e.Items.OfType<PlaylistDetailItemViewModel>().FirstOrDefault();
        _draggedItemOriginalIndex = _draggedItem is null ? -1 : Items.IndexOf(_draggedItem);
    }

    private async void ItemList_DragItemsCompleted(object sender, DragItemsCompletedEventArgs e)
    {
        var item = _draggedItem;
        var originalIndex = _draggedItemOriginalIndex;
        _draggedItem = null;
        _draggedItemOriginalIndex = -1;
        if (item is null || originalIndex < 0)
        {
            return;
        }

        var newIndex = Items.IndexOf(item);
        if (newIndex < 0 || newIndex == originalIndex)
        {
            return;
        }

        await RunOperationAsync(
            async () =>
            {
                using var scope = App.Services.CreateScope();
                var playlistBus = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
                await playlistBus.MoveItemAsync(item.PlaylistItemId, newIndex, _playlistRevision);
                await LoadPlaylistAsync();
            },
            GetResourceString(
                "PlaylistDetailPage_ReorderFailed",
                "Could not reorder the playlist"));
    }

    private async void KeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        switch (sender.Key)
        {
            case VirtualKey.F when sender.Modifiers.HasFlag(VirtualKeyModifiers.Control):
                SearchBox.Focus(FocusState.Keyboard);
                args.Handled = true;
                break;
            case VirtualKey.F5:
                _ = LoadPlaylistAsync();
                args.Handled = true;
                break;
            case VirtualKey.Enter when ItemList.SelectedItem is PlaylistDetailItemViewModel { IsPlayable: true } item:
                await PlayAsync(item);
                args.Handled = true;
                break;
            case VirtualKey.Delete when ItemList.SelectedItems.Count > 0:
                await RemoveSelectedAsync();
                args.Handled = true;
                break;
            case VirtualKey.Escape:
                NavigateBack();
                args.Handled = true;
                break;
        }
    }

    private void NavigateBack()
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
            return;
        }

        Frame.Navigate(
            typeof(PlaylistsPage),
            new PlaylistsNavigationRoute(MediaLibraryItemKind.Video),
            MotionHelper.AnimationsEnabled
                ? new SlideNavigationTransitionInfo
                {
                    Effect = SlideNavigationTransitionEffect.FromLeft
                }
                : new SuppressNavigationTransitionInfo());
    }

    private static PlaylistDetailItemViewModel? GetItemFromOriginalSource(object originalSource)
    {
        var current = originalSource as DependencyObject;
        while (current is not null)
        {
            if (current is Button)
            {
                return null;
            }

            if (current is FrameworkElement { Tag: PlaylistDetailItemViewModel taggedItem })
            {
                return taggedItem;
            }

            if (current is ListViewItem { Content: PlaylistDetailItemViewModel item })
            {
                return item;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private string GetResourceString(string key, string fallback)
    {
        var value = _resourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class PlaylistDetailItemViewModel : INotifyPropertyChanged
{
    private static readonly ResourceLoader ResourceLoader = new();
    private bool _isCurrent;
    private bool _isSelected;
    private ImageSource? _thumbnailSource;

    public PlaylistDetailItemViewModel(PlaylistMediaItem item)
    {
        PlaylistItemId = item.PlaylistItemId;
        MediaId = item.MediaId;
        VersionId = item.VersionId; VersionPartId = item.VersionPartId;
        Title = string.IsNullOrWhiteSpace(item.Title)
            ? Path.GetFileNameWithoutExtension(item.Path)
            : item.Title;
        FilePath = item.Path;
        PreferredAttachmentPath = MediaAttachmentSelector.FindPreferredPath(item.Attachments, item.Kind);
        Kind = item.Kind;
        Duration = item.Duration;
        Artist = item.Artist;
        Album = item.Album;
        ThumbnailPath = item.ThumbnailPath;
        PlaybackPosition = item.PlaybackPosition;
        _thumbnailSource = CreateThumbnailSource(item.ThumbnailPath);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid PlaylistItemId { get; private set; }

    public Guid MediaId { get; private set; }
    public Guid? VersionId { get; private set; }
    public Guid? VersionPartId { get; private set; }

    public string Title { get; private set; }

    public string FilePath { get; private set; }

    public string? PreferredAttachmentPath { get; private set; }

    public MediaLibraryItemKind Kind { get; private set; }

    public TimeSpan? Duration { get; private set; }

    public string? Artist { get; private set; }

    public string? Album { get; private set; }

    public string? ThumbnailPath { get; private set; }

    public TimeSpan? PlaybackPosition { get; private set; }

    public bool IsPlayable =>
        Kind is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video &&
        !string.IsNullOrWhiteSpace(FilePath) &&
        File.Exists(FilePath);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public string SecondaryText
    {
        get
        {
            var details = new[] { Artist, Album }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToArray();
            return details.Length > 0
                ? string.Join(" · ", details)
                : Path.GetFileName(FilePath);
        }
    }

    public string DurationText => MediaInfoFormatter.FormatDuration(Duration);

    public string KindGlyph => Kind == MediaLibraryItemKind.Audio ? "\uE8D6" : "\uE714";

    public double ThumbnailWidth => Kind == MediaLibraryItemKind.Video ? 88 : 50;

    /// <summary>"Last at 42:10" for a started video, shown as a neutral tag on the row.</summary>
    public Visibility ResumeVisibility => Kind == MediaLibraryItemKind.Video && PlaybackPosition is { TotalSeconds: >= 30 }
        ? Visibility.Visible : Visibility.Collapsed;

    public string ResumeText => PlaybackPosition is { } position
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, GetResourceString("PlaylistDetailPage_ResumeFormat", "Last at {0}"),
            position.TotalHours >= 1 ? position.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)
                : position.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture))
        : string.Empty;

    public ImageSource? ThumbnailSource => _thumbnailSource;

    public double ThumbnailOpacity => _thumbnailSource is null ? 0 : 1;

    public Visibility ThumbnailVisibility => _thumbnailSource is null
        ? Visibility.Collapsed
        : Visibility.Visible;

    public Visibility PlaceholderVisibility => _thumbnailSource is null
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string KindLabel => Kind == MediaLibraryItemKind.Audio
        ? GetResourceString("LibraryPage_KindAudio", "Audio")
        : GetResourceString("LibraryPage_KindVideo", "Video");

    public Visibility UnavailableVisibility => IsPlayable
        ? Visibility.Collapsed
        : Visibility.Visible;

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value)
            {
                return;
            }

            _isCurrent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentIndicatorVisibility));
        }
    }

    public Visibility CurrentIndicatorVisibility => IsCurrent
        ? Visibility.Visible
        : Visibility.Collapsed;

    public void ApplySnapshot(PlaylistDetailItemViewModel source)
    {
        var thumbnailChanged = !string.Equals(
            ThumbnailPath,
            source.ThumbnailPath,
            StringComparison.OrdinalIgnoreCase);
        MediaId = source.MediaId;
        VersionId = source.VersionId; VersionPartId = source.VersionPartId;
        Title = source.Title;
        FilePath = source.FilePath;
        PreferredAttachmentPath = source.PreferredAttachmentPath;
        Kind = source.Kind;
        Duration = source.Duration;
        Artist = source.Artist;
        Album = source.Album;
        ThumbnailPath = source.ThumbnailPath;
        PlaybackPosition = source.PlaybackPosition;
        if (thumbnailChanged)
        {
            _thumbnailSource = CreateThumbnailSource(ThumbnailPath);
        }

        OnPropertyChanged(string.Empty);
    }

    internal static ImageSource? CreateThumbnailSource(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var uri = Uri.TryCreate(path, UriKind.Absolute, out var absoluteUri)
                ? absoluteUri
                : new Uri(Path.GetFullPath(path));
            return new BitmapImage
            {
                DecodePixelWidth = 112,
                UriSource = uri
            };
        }
        catch (Exception exception) when (
            exception is ArgumentException or
            UriFormatException or
            NotSupportedException)
        {
            return null;
        }
    }

    private static string GetResourceString(string key, string fallback)
    {
        var value = ResourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
