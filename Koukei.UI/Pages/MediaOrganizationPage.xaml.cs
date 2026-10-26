using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Dialogs;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Pages;

public sealed partial class MediaOrganizationPage : Page
{
    private const int PageSize = 100;
    private readonly ResourceLoader _resourceLoader = new();
    private Dictionary<Guid, MediaOrganizationDraft> _drafts => _management.OrganizationDrafts;
    private HashSet<Guid> _selectedItemIds => _management.CheckedIds;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _metadataLoadCts;
    private CancellationTokenSource? _metadataRefreshCts;
    private MediaOrganizationNavigationRoute _route = MediaOrganizationNavigationRoute.Inbox;
    private MetadataItemEditor? _metadataEditor;
    private MediaItemDetail? _metadataDetail;
    private Guid? _metadataItemId;
    private int _loadGeneration;
    private int _editorRefreshGeneration;
    private int _metadataLoadGeneration;
    private int _totalCount;
    private string? _inboxCursor;
    private IReadOnlyCollection<Guid>? _inboxItemIds;
    private bool _isLoading;
    private bool _isOperationBusy;
    private bool _isMetadataBusy;
    private bool _isMetadataRefreshBusy;
    private bool _isMetadataDirty;
    private bool _isPopulatingMetadata;

    private bool _isRestoringSelection;
    private bool _isUpdatingControls;
    private bool _isViewInitialized;
    private bool _filtersInitialized;
    private bool _hasLoaded;
    private bool _restrictToRouteItems;
    private string? _routeKey;

    public MediaOrganizationPage()
    {
        InitializeComponent();
        _isViewInitialized = true;
        NavigationCacheMode = NavigationCacheMode.Required;
        InitializeStaticFilters();
        InitializeMetadataEditor();
        Unloaded += MediaOrganizationPage_Unloaded;
    }

    public ObservableCollection<MediaOrganizationItemViewModel> Items { get; } = [];

    public ObservableCollection<MetadataFieldLockViewModel> MetadataFieldLocks { get; } = [];

    public ObservableCollection<ManagementFileRowViewModel> ManagementVersions { get; } = [];

    public ObservableCollection<ManagementFileRowViewModel> ManagementAttachments { get; } = [];

    public ObservableCollection<ManagementExternalIdViewModel> ManagementExternalIds { get; } = [];

    public MediaOrganizationNavigationRoute Route => _route;

    internal bool HasUnsavedChanges => _isMetadataDirty || _drafts.Count > 0 || _management.MetadataDrafts.Count > 0;

    internal async Task<bool> ConfirmNavigationAsync()
    {
        _selectionCts?.Cancel();
        _historyCts?.Cancel();
        _metadataRefreshCts?.Cancel();
        _searchCts?.Cancel();
        while (ManagementWriteBusy || _selectionCts is not null) await Task.Delay(40);
        // Pending edits are not kept across sessions, so closing the window asks like leaving an item does.
        return await ConfirmLeaveAsync() && await PersistManagementAsync();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var route = e.Parameter as MediaOrganizationNavigationRoute ??
            MediaOrganizationNavigationRoute.Inbox;
        LibraryServices.Set(this, route.Preview?.Library.Services ?? App.Services);
        var key = GetRouteKey(route);
        var routeChanged = !string.Equals(key, _routeKey, StringComparison.Ordinal);
        if (routeChanged)
        {
            _loadCts?.Cancel();
            _route = route;
            _routeKey = key;
            if (route.Preview is { } preview)
                _managementStore = new(System.IO.Path.Combine(preview.Library.Directory, "management.json"));
            _restrictToRouteItems = route.ItemIds.Count > 0;
            CaptureMetadataBuffer();
            _filtersInitialized = false;
            Items.Clear();
            _hasLoaded = false;
        }

        if (!routeChanged && _hasLoaded)
        {
            RestoreVisibleSelection();
            UpdateListState();
            _ = RefreshEditorAsync();
            // Asked again for 需处理 while the window already shows this scope: switch back to that view.
            if (route.OnlyAttention) _ = ShowAttentionViewAsync();
            return;
        }

        _ = InitializeAndLoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        // The page is cached deliberately. Filters, list position, selection, and
        // draft edits remain alive while users inspect a collection or media item.
        base.OnNavigatedFrom(e);
    }

    private void MediaOrganizationPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _detached = true;
        _draftTimer?.Stop();
        _searchCts?.Cancel();
        _selectionCts?.Cancel();
        _historyCts?.Cancel();
        _loadCts?.Cancel();
        _metadataLoadCts?.Cancel();
        _metadataRefreshCts?.Cancel();
    }

    private async Task InitializeAndLoadAsync()
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        await RestoreManagementAsync();
        if (_route.OnlyAttention) await ApplyAttentionRouteAsync();
        var restoreCount = _management.LoadedCount;
        if (!_filtersInitialized)
        {
            await InitializeScopesAsync();
            ApplyRouteFilters();
            _filtersInitialized = true;
        }

        await LoadPageAsync(reset: true);
        while (Items.Count < Math.Min(restoreCount, _totalCount))
            if (await LoadPageAsync(false) == 0) break;
        await HydrateEditingItemsAsync();
        await EnsureRouteSelectionAsync();
        await RefreshEditorAsync();
        RestoreListPosition();
    }

    private void InitializeStaticFilters()
    {
        _isUpdatingControls = true;
        try
        {
            FamilyFilter.ItemsSource = new[]
            {
                new OrganizationEnumOption<MediaLibraryItemKind?>(Text("MediaOrganization_FilterAllFamilies", "All media"), null),
                new OrganizationEnumOption<MediaLibraryItemKind?>(Text("LibraryPage_AudioTitle", "Audio"), MediaLibraryItemKind.Audio),
                new OrganizationEnumOption<MediaLibraryItemKind?>(Text("LibraryPage_VideoTitle", "Video"), MediaLibraryItemKind.Video)
            };
            FamilyFilter.SelectedIndex = 0;

            RebuildCategoryFilter(null);
        }
        finally
        {
            _isUpdatingControls = false;
        }
    }

    private void InitializeMetadataEditor()
    {
        MetadataExternalIdsDescriptionText.Text = Text(
            "MetadataEditor_ExternalIdsDescription",
            "Use one provider=value pair per line. External IDs make future updates exact and repeatable.");
        MetadataLocksDescriptionText.Text = Text(
            "MetadataEditor_LocksDescription",
            "Locked fields are never changed by automatic refresh unless you explicitly override them in a preview.");
        MetadataLockChangedFieldsCheckBox.Content = Text(
            "MetadataEditor_LockChanged",
            "Lock fields edited manually");

        foreach (var field in Enum.GetValues<MetadataField>())
        {
            var item = new MetadataFieldLockViewModel(field, MetadataFieldName(field), string.Format(
                CultureInfo.CurrentCulture, Text("Management_LockFieldFormat", "Lock {0}"), MetadataFieldName(field)));
            item.PropertyChanged += MetadataFieldLock_PropertyChanged;
            MetadataFieldLocks.Add(item);
        }
        UpdateFieldHeaders();
        SetGroupingLabels(null);
        SyncExternalIdRows();

        MetadataStatePresenter.State = PageViewState.Empty;
        MetadataStatePresenter.Title = Text(
            "MetadataWorkbench_SelectPromptTitle",
            "Select media to begin");
        MetadataStatePresenter.Description = Text(
            "MetadataWorkbench_SelectPromptDescription",
            "Choose one item to edit its metadata, or select several items to update their category and grouping together.");
        MetadataStatePresenter.RetryText = Text("MetadataWorkbench_Retry", "Try again");
        MetadataFooterStatusTextBlock.Text = Text(
            "MetadataWorkbench_NoSelectionStatus",
            "No media selected");
        UpdateMetadataCommandState();
    }

    private Task InitializeScopesAsync() => Task.CompletedTask;

    private void ApplyRouteFilters()
    {
        _isUpdatingControls = true;
        try
        {

            if (FamilyFilter.ItemsSource is IEnumerable<OrganizationEnumOption<MediaLibraryItemKind?>> families)
            {
                FamilyFilter.SelectedItem = families.First(option => option.Value == _route.Family);
            }

            RebuildCategoryFilter(_route.Family);
            if (CategoryFilter.ItemsSource is IEnumerable<OrganizationEnumOption<MediaLibraryCategory?>> categories)
            {
                CategoryFilter.SelectedItem = categories.FirstOrDefault(option => option.Value == _route.Category) ?? categories.First();
            }

            foreach (var itemId in _route.ItemIds)
            {
                _selectedItemIds.Add(itemId);
            }
            if (_route.ItemIds.Count > 0)
            {
                _management.ActiveItemId = _route.ItemIds.First();
                _management.BatchIds = _route.ItemIds.ToList();
                _management.View = _route.ItemIds.Count > 1 ? MediaManagementView.Batch : MediaManagementView.Item;
            }
        }
        finally
        {
            _isUpdatingControls = false;
        }
    }

    private void RebuildCategoryFilter(MediaLibraryItemKind? family)
    {
        var categories = family is null
            ? MediaLibraryCategoryCatalog.GetCategories(MediaLibraryItemKind.Audio)
                .Concat(MediaLibraryCategoryCatalog.GetCategories(MediaLibraryItemKind.Video))
            : MediaLibraryCategoryCatalog.GetCategories(family.Value);
        var options = new List<OrganizationEnumOption<MediaLibraryCategory?>>
        {
            new(Text("MediaOrganization_FilterAllCategories", "All categories"), null)
        };
        options.AddRange(categories.Select(category =>
            new OrganizationEnumOption<MediaLibraryCategory?>(CategoryName(category), category)));
        CategoryFilter.ItemsSource = options;
        CategoryFilter.SelectedIndex = 0;
    }

    private MediaOrganizationQuery CreateQuery(string? cursor, int take)
    {
        var family = (FamilyFilter.SelectedItem as OrganizationEnumOption<MediaLibraryItemKind?>)?.Value;
        var category = (CategoryFilter.SelectedItem as OrganizationEnumOption<MediaLibraryCategory?>)?.Value;
        return new MediaOrganizationQuery
        {
            SearchText = string.IsNullOrWhiteSpace(SearchBox.Text) ? null : SearchBox.Text.Trim(),
            Family = family,
            Categories = category is null ? null : Preview is not null && category == MediaLibraryCategory.TvEpisode ? [MediaLibraryCategory.TvEpisode, MediaLibraryCategory.OtherVideo]
                : Preview is not null && category == MediaLibraryCategory.Music ? [MediaLibraryCategory.Music, MediaLibraryCategory.OtherAudio] : [category.Value],
            IncludeResolved = true,
            IncludeAllPlayable = true,
            // In the preview, attention also covers items waiting for information, so it is a set of items.
            PrimaryCategory = OnlyPrimaryPending.IsChecked == true ? null : (PrimaryCategoryFilter.SelectedItem as WorkspaceOption)?.Key,
            ContentForm = _route.ContentForm,
            OnlyUnclassified = OnlyPrimaryPending.IsChecked == true,
            IssueKinds = _management.OnlyAttention && Preview is null ? AttentionIssues : null,
            ItemIds = cursor is not null ? _inboxItemIds
                : _management.OnlySelected ? _selectedItemIds.DefaultIfEmpty(Guid.Empty).ToArray()
                : _management.OnlyAttention && Preview is not null ? _previewAttentionIds ?? [Guid.Empty] : null,
            Cursor = cursor,
            Take = take
        };
    }

    private async Task<int> LoadPageAsync(bool reset)
    {
        if (!reset && _inboxCursor is null) return 0;
        if (Services is null)
        {
            return 0;
        }

        CancellationTokenSource requestCts;
        CancellationTokenSource? previousCts = null;
        int generation;
        if (reset)
        {
            _inboxCursor = null;
            LoadMoreButton.Visibility = Visibility.Collapsed;
            requestCts = new CancellationTokenSource();
            previousCts = _loadCts;
            _loadCts = requestCts;
            generation = ++_loadGeneration;
            previousCts?.Cancel();
        }
        else
        {
            if (_loadCts is null)
            {
                _loadCts = new CancellationTokenSource();
                ++_loadGeneration;
            }
            requestCts = _loadCts;
            generation = _loadGeneration;
        }

        var gateEntered = false;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            await _loadGate.WaitAsync(requestCts.Token);
            gateEntered = true;
            previousCts?.Dispose();
            if (generation != _loadGeneration || requestCts.IsCancellationRequested)
            {
                return 0;
            }

            SetLoading(true);
            if (App.DataInitializationException is not null)
            {
                throw new InvalidOperationException(
                    Text("MediaOrganization_DataUnavailable", "The media database is unavailable."),
                    App.DataInitializationException);
            }

            var cancellationToken = requestCts.Token;
            var cursor = reset ? null : _inboxCursor;
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            if (reset && Preview is not null && _management.OnlyAttention) await ReadPreviewAttentionAsync(bus, cancellationToken);
            var query = CreateQuery(cursor, PageSize);
            var result = await bus.SearchInboxAsync(query, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (generation != _loadGeneration)
            {
                return 0;
            }

            if (reset)
            {
                _inboxItemIds = query.ItemIds;
                Items.Clear();
            }

            var before = Items.Count;
            var existingIds = Items.Select(item => item.ItemId).ToHashSet();
            foreach (var item in result.Items)
            {
                if (!existingIds.Add(item.ItemId))
                {
                    continue;
                }
                var viewModel = new MediaOrganizationItemViewModel(item, CategoryName, Preview is null ? null : PreviewCollectionLabel, Preview is null ? null : PreviewCategoryLabel);
                _itemCache[item.ItemId] = viewModel;
                if (_drafts.TryGetValue(item.ItemId, out var draft))
                {
                    draft.Rebase(item);
                    viewModel.ApplyDraft(DescribeDraft(draft));
                }
                Items.Add(viewModel);
            }

            _totalCount = result.TotalCount;
            _inboxCursor = result.NextCursor;
            _hasLoaded = true;
            RestoreVisibleSelection();
            UpdateListState();
            if (reset) _ = RefreshManagementCountsAsync();
            return Items.Count - before;
        }
        catch (OperationCanceledException) when (requestCts.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            if (generation == _loadGeneration)
            {
                ShowStatus(Text("MediaOrganization_LoadFailed", "The media management list could not be loaded."), ex.Message, InfoBarSeverity.Error);
            }
            return 0;
        }
        finally
        {
            if (gateEntered)
            {
                if (generation == _loadGeneration)
                {
                    SetLoading(false);
                }
                _loadGate.Release();
            }
            if (!ReferenceEquals(requestCts, _loadCts))
            {
                requestCts.Dispose();
            }
        }
    }

    private async Task EnsureRouteSelectionAsync()
    {
        _restrictToRouteItems = false;
        await HydrateEditingItemsAsync();
        RestoreVisibleSelection();
    }

    private async void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls || !_filtersInitialized)
        {
            return;
        }

        if (!await ConfirmMetadataTransitionAsync())
        {
            if (sender is ComboBox comboBox && e.RemovedItems.FirstOrDefault() is { } previous)
            {
                _isUpdatingControls = true;
                comboBox.SelectedItem = previous;
                _isUpdatingControls = false;
            }
            return;
        }

        if (ReferenceEquals(sender, FamilyFilter))
        {
            _isUpdatingControls = true;
            RebuildCategoryFilter((FamilyFilter.SelectedItem as OrganizationEnumOption<MediaLibraryItemKind?>)?.Value);
            _isUpdatingControls = false;
        }

        _restrictToRouteItems = false;
        _isUpdatingControls = true;
        SelectAllMatchingCheckBox.IsChecked = false;
        _isUpdatingControls = false;
        await LoadPageAsync(reset: true);
        await RefreshEditorAsync();
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (!await ConfirmMetadataTransitionAsync())
        {
            return;
        }
        _restrictToRouteItems = false;
        _isUpdatingControls = true;
        SelectAllMatchingCheckBox.IsChecked = false;
        _isUpdatingControls = false;
        await LoadPageAsync(reset: true);
        await RefreshEditorAsync();
    }

    private async void LoadMoreButton_Click(object sender, RoutedEventArgs e) =>
        await LoadPageAsync(reset: false);

    private async void SelectAllMatchingCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingControls || ManagementWriteBusy || _selectionCts is not null) return;
        if (SelectAllMatchingCheckBox.IsChecked != true)
        {
            _selectedItemIds.Clear(); RestoreVisibleSelection(); UpdateManagementUi(); ScheduleManagementSave(); return;
        }
        _selectionCts = new CancellationTokenSource();
        var token = _selectionCts.Token;
        var query = CreateQuery(null, PageSize);
        UpdateManagementUi();
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            using var scope = Services!.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            await ManagementSelectionCollector.CollectAsync(async (cursor, take, cancellation) =>
            {
                var page = await bus.SearchInboxAsync(new MediaOrganizationQuery
                {
                    SearchText = query.SearchText, Family = query.Family, Categories = query.Categories,
                    ItemIds = query.ItemIds, IncludeResolved = true, IncludeAllPlayable = true, Cursor = cursor, Take = take
                }, cancellation);
                cancellation.ThrowIfCancellationRequested();
                foreach (var item in page.Items) _itemCache.TryAdd(item.ItemId, new(item, CategoryName));
                return ((IReadOnlyList<Guid>)page.Items.Select(item => item.ItemId).ToArray(), page.NextCursor);
            }, ids => { _selectedItemIds.UnionWith(ids); RestoreVisibleSelection(); UpdateManagementUi(); }, token, PageSize);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { ShowStatus(Text("Management_SelectFailed", "Selection could not be completed"), error.Message, InfoBarSeverity.Warning); }
        finally
        {
            _selectionCts.Dispose(); _selectionCts = null; UpdateManagementUi(); ScheduleManagementSave();
        }
    }

    private void InboxList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRestoringSelection || _isLoading || ManagementWriteBusy) return;
        foreach (var item in e.AddedItems.OfType<MediaOrganizationItemViewModel>()) _selectedItemIds.Add(item.ItemId);
        foreach (var item in e.RemovedItems.OfType<MediaOrganizationItemViewModel>()) _selectedItemIds.Remove(item.ItemId);
        UpdateManagementUi();
        ScheduleManagementSave();
    }

    private async Task RefreshEditorAsync()
    {
        var generation = ++_editorRefreshGeneration;
        await HydrateEditingItemsAsync();
        var selected = SelectedItems();
        ApplyObjectMode();
        if (IsCollectionEditing)
        {
            // A collection has no category-and-grouping card; its members are listed in the third section.
            UpdateGroupingCard([]);
            await RefreshMetadataEditorAsync(selected);
            if (_activeCollection is { } collection)
                SelectedSummaryTextBlock.Text = collection.Kind switch
                {
                    MediaCollectionKind.TvSeries => string.Format(CultureInfo.CurrentCulture, Text("Management_SeriesMetaFormat", "Series · {0} seasons · {1} episodes"), collection.ChildCollectionCount, collection.ItemCount),
                    MediaCollectionKind.TvSeason => Text("Management_LabelSeason", "Season") + Text("MediaImport_SummarySeparator", " · ") +
                        string.Format(CultureInfo.CurrentCulture, Text("Management_SeasonMetaFormat", "{0} episodes"), collection.ItemCount),
                    _ => string.Format(CultureInfo.CurrentCulture, Text("Management_CollectionMetaFormat", "{0} · {1} items"), CollectionKindName(collection.Kind), collection.ItemCount)
                };
            await LoadMembersAsync();
            UpdateManagementUi();
            return;
        }
        _isUpdatingControls = true;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            var hasSelection = selected.Count > 0;
            var singleItem = selected.Count == 1 && _management.View != MediaManagementView.Batch ? selected[0] : null;
            SelectedSummaryTextBlock.Text = singleItem is not null
                ? singleItem.DisplayDescription
                : hasSelection
                ? string.Format(CultureInfo.CurrentCulture, Text("MediaOrganization_SelectedFormat", "{0} selected"), selected.Count)
                : Text("MediaOrganization_SelectPrompt", "Select one or more items to edit their organization.");
            ToolTipService.SetToolTip(SelectedSummaryTextBlock, singleItem is not null
                ? string.Join(Environment.NewLine, new[] { singleItem.DisplayDescription, singleItem.Path }.Where(value => !string.IsNullOrWhiteSpace(value)))
                : SelectedSummaryTextBlock.Text);
            KeepCurrentButton.IsEnabled = hasSelection;
            KeepIndependentButton.IsEnabled = hasSelection && selected.All(item => item.Source.CollectionId is null && item.Source.SeasonId is null);
            ApplyLocalSuggestionButton.IsEnabled = selected.Any(item => GetLocalSuggestion(item) is not null);

            if (!hasSelection)
            {
                CategoryEditor.ItemsSource = Array.Empty<OrganizationEnumOption<MediaLibraryCategory?>>();
                CollectionEditor.ItemsSource = Array.Empty<OrganizationTargetOption>();
                SetEditorEnabled(false);
            }
            else
            {
                SetEditorEnabled(false);
                var families = selected.Select(item => item.Source.Family).Distinct().ToArray();
                var family = families.Length == 1 ? families[0] : MediaLibraryItemKind.Unknown;
                var categoryOptions = family == MediaLibraryItemKind.Unknown
                    ? Array.Empty<OrganizationEnumOption<MediaLibraryCategory?>>()
                    : MediaLibraryCategoryCatalog.GetCategories(family)
                        .Select(category => new OrganizationEnumOption<MediaLibraryCategory?>(CategoryName(category), category))
                        .ToArray();
                CategoryEditor.ItemsSource = categoryOptions;

                var first = selected[0];
                var firstDraft = GetEffectiveDraft(first);
                var commonCategory = selected.All(item => GetEffectiveDraft(item).TargetCategory == firstDraft.TargetCategory)
                    ? firstDraft.TargetCategory
                    : MediaLibraryCategory.Unknown;
                CategoryEditor.PlaceholderText = Text("Management_DifferentValues", "Different values · unchanged");
                CategoryEditor.SelectedItem = categoryOptions.FirstOrDefault(option => option.Value == commonCategory);
                IndexNumberBox.PlaceholderText = selected.Select(item => GetEffectiveDraft(item).IndexNumber).Distinct().Count() > 1 ? Text("Management_DifferentValues", "Different values · unchanged") : string.Empty;
                ParentIndexNumberBox.PlaceholderText = selected.Select(item => GetEffectiveDraft(item).ParentIndexNumber).Distinct().Count() > 1 ? Text("Management_DifferentValues", "Different values · unchanged") : string.Empty;
                CategoryEditor.IsEnabled = family != MediaLibraryItemKind.Unknown;

                SetNumberValue(IndexNumberBox, selected.All(item => GetEffectiveDraft(item).IndexNumber == firstDraft.IndexNumber) ? firstDraft.IndexNumber : null);
                SetNumberValue(ParentIndexNumberBox, selected.All(item => GetEffectiveDraft(item).ParentIndexNumber == firstDraft.ParentIndexNumber) ? firstDraft.ParentIndexNumber : null);
                await PopulateTargetEditorsAsync(selected, commonCategory, generation);
                SetGroupingLabels(commonCategory);
                if (generation != _editorRefreshGeneration)
                {
                    return;
                }
                foreach (var (field, input) in new[] { ("IndexNumber", IndexNumberBox), ("ParentIndexNumber", ParentIndexNumberBox), ("SeasonIndexNumber", NewSeasonNumberBox) })
                    if (selected.All(item => GetEffectiveDraft(item).RawNumbers.GetValueOrDefault(field) == firstDraft.RawNumbers.GetValueOrDefault(field)) && firstDraft.RawNumbers.TryGetValue(field, out var raw)) input.Text = raw;
                SetEditorEnabled(true, preserveCategoryState: true);
            }
            ApplyResolutionState(selected);
            UpdateGroupingCard(selected);
        }
        catch (Exception ex)
        {
            if (generation != _editorRefreshGeneration)
            {
                return;
            }
            SetEditorEnabled(false);
            ShowStatus(
                Text("MetadataWorkbench_GroupingLoadFailed", "Grouping options could not be loaded."),
                ex.Message,
                InfoBarSeverity.Warning);
        }
        finally
        {
            if (generation == _editorRefreshGeneration)
            {
                _isUpdatingControls = false;
            }
        }
        if (generation != _editorRefreshGeneration)
        {
            return;
        }
        UpdateDraftStatus();
        await RefreshMetadataEditorAsync(selected);
    }

    private async Task RefreshMetadataEditorAsync(
        IReadOnlyList<MediaOrganizationItemViewModel> selected)
    {
        if (selected.Count == 0)
        {
            ResetMetadataEditor();
            MetadataEditorHeading.Text = Text(
                "MetadataWorkbench_SelectPromptTitle",
                "Select media to begin");
            MetadataIdentityArtwork.Visibility = Visibility.Collapsed;
            MetadataStatePresenter.State = PageViewState.Empty;
            MetadataStatePresenter.Title = Text(
                "MetadataWorkbench_SelectPromptTitle",
                "Select media to begin");
            MetadataStatePresenter.Description = Text(
                "MetadataWorkbench_SelectPromptDescription",
                "Choose one item to edit its metadata, or select several items to update their category and grouping together.");
            MetadataFooterStatusTextBlock.Text = Text(
                "MetadataWorkbench_NoSelectionStatus",
                "No media selected");
            UpdateMetadataCommandState();
            return;
        }

        if (selected.Count > 1 || _management.View == MediaManagementView.Batch)
        {
            ResetMetadataEditor();
            MetadataEditorHeading.Text = Text(
                "MetadataWorkbench_BatchTitle",
                "Batch organization");
            MetadataIdentityArtwork.Visibility = Visibility.Collapsed;
            SetMetadataTabsEnabled(false);
            MetadataTabs.SelectedItem = MetadataBasicTab;
            MetadataStatePresenter.State = PageViewState.Content;
            MetadataFooterStatusTextBlock.Text = Text(
                "MetadataWorkbench_BatchStatus",
                "Use Category & grouping to edit the selected media together.");
            UpdateMetadataCommandState();
            return;
        }

        var selectedItem = selected[0];
        MetadataEditorHeading.Text = selectedItem.Name;
        MetadataIdentityArtwork.Visibility = Visibility.Visible;
        if (_metadataItemId == selectedItem.ItemId && _metadataEditor is not null)
        {
            MetadataStatePresenter.State = PageViewState.Content;
            SetMetadataTabsEnabled(true);
            UpdateMetadataCommandState();
            return;
        }

        var requestCts = new CancellationTokenSource();
        var previous = _metadataLoadCts;
        _metadataLoadCts = requestCts;
        var generation = ++_metadataLoadGeneration;
        previous?.Cancel();
        var cancellationToken = requestCts.Token;
        _metadataItemId = selectedItem.ItemId;
        _metadataEditor = null;
        _metadataDetail = null;
        SetMetadataDirty(false);
        SetMetadataBusy(true);
        MetadataStatePresenter.State = PageViewState.InitialLoading;
        MetadataStatePresenter.Title = Text(
            "MetadataWorkbench_LoadingTitle",
            "Loading metadata");
        MetadataStatePresenter.Description = selectedItem.Name;

        try
        {
            if (Services is null || App.DataInitializationException is not null)
            {
                throw new InvalidOperationException(
                    Text("MediaOrganization_DataUnavailable", "The media database is unavailable."),
                    App.DataInitializationException);
            }

            using var scope = Services.CreateScope();
            var editor = await scope.ServiceProvider
                .GetRequiredService<IMetadataScraperBus>()
                .GetItemEditorAsync(selectedItem.ItemId, cancellationToken)
                ?? throw new KeyNotFoundException(Text(
                    "MetadataEditor_NotFound",
                    "The media item no longer exists."));
            var detail = await scope.ServiceProvider
                .GetRequiredService<IMediaLibraryBus>()
                .GetDetailAsync(selectedItem.ItemId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (generation != _metadataLoadGeneration || _metadataItemId != selectedItem.ItemId)
            {
                return;
            }

            _metadataEditor = editor;
            _metadataDetail = detail;
            PopulateMetadataEditor(editor, detail, selectedItem);
            SetMetadataTabsEnabled(true);
            MetadataStatePresenter.State = PageViewState.Content;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (generation == _metadataLoadGeneration && _metadataItemId == selectedItem.ItemId)
            {
                MetadataStatePresenter.State = PageViewState.Error;
                MetadataStatePresenter.Title = Text(
                    "MetadataWorkbench_LoadFailed",
                    "Metadata could not be loaded");
                MetadataStatePresenter.Description = ex.Message;
            }
        }
        finally
        {
            if (generation == _metadataLoadGeneration)
            {
                SetMetadataBusy(false);
                if (ReferenceEquals(_metadataLoadCts, requestCts))
                {
                    _metadataLoadCts = null;
                }
            }
            requestCts.Dispose();
        }
    }

    private void ResetMetadataEditor()
    {
        ++_metadataLoadGeneration;
        var previous = _metadataLoadCts;
        _metadataLoadCts = null;
        previous?.Cancel();
        _metadataItemId = null;
        _metadataEditor = null;
        _metadataDetail = null;
        MetadataArtworkImage.Source = null;
        MetadataRefreshedText.Text = string.Empty;
        foreach (var item in MetadataFieldLocks) item.Source = string.Empty;
        PopulateManagementFiles(null, null);
        UpdateItemAlert(null);
        SetMetadataBusy(false);
        SetMetadataDirty(false);
        SetMetadataTabsEnabled(false);
    }

    private void PopulateMetadataEditor(
        MetadataItemEditor editor,
        MediaItemDetail? detail,
        MediaOrganizationItemViewModel selectedItem)
    {
        _isPopulatingMetadata = true;
        try
        {
            MetadataNameTextBox.Text = editor.Name;
            MetadataOriginalTitleTextBox.Text = editor.OriginalTitle ?? string.Empty;
            MetadataSortNameTextBox.Text = editor.SortName ?? string.Empty;
            MetadataOverviewTextBox.Text = editor.Overview ?? string.Empty;
            MetadataTaglineTextBox.Text = editor.Tagline ?? string.Empty;
            MetadataOfficialRatingTextBox.Text = editor.OfficialRating ?? string.Empty;
            MetadataProductionYearNumberBox.Value = editor.ProductionYear ?? double.NaN;
            MetadataPremiereDatePicker.Date = editor.PremiereDate;
            MetadataReleaseDatePicker.Date = editor.ReleaseDate;
            MetadataArtistTextBox.Text = editor.Artist ?? string.Empty;
            MetadataArtistTextBox.Header = Text("MetadataField_Artist", "Artist");
            MetadataArtistTextBox.IsReadOnly = true;
            MetadataManagePeople.Visibility = Visibility.Visible;
            MetadataManagePeople.Content = MediaCreditsText.Manage(MediaCreditPresentation.Kind(editor.Kind));
            MetadataGenresTextBox.Text = string.Join(", ", editor.Genres);
            MetadataTagsTextBox.Text = string.Join(", ", editor.Tags);
            MetadataStudiosTextBox.SetSelections(editor.Studios);
            MetadataExternalIdsTextBox.Text = string.Join(
                Environment.NewLine,
                editor.ExternalIds.Select(externalId =>
                    $"{externalId.ProviderKey}={externalId.Value}"));

            foreach (var item in MetadataFieldLocks)
            {
                item.IsLocked = editor.LockedFields.Contains(item.Field);
                item.Source = editor.FieldSources.GetValueOrDefault(item.Field) ?? string.Empty;
            }

            var isAudio = editor.Kind is >= MetadataMediaKind.OtherAudio and < MetadataMediaKind.OtherVideo;
            MetadataAudioFields.Visibility = isAudio ? Visibility.Visible : Visibility.Collapsed;
            // One date per kind: premiere for films and episodes, release for music and books.
            var usesRelease = editor.Kind is MetadataMediaKind.MusicTrack or MetadataMediaKind.MusicAlbum or MetadataMediaKind.AudioBook;
            MetadataReleaseDatePicker.Visibility = usesRelease ? Visibility.Visible : Visibility.Collapsed;
            MetadataPremiereDatePicker.Visibility = usesRelease ? Visibility.Collapsed : Visibility.Visible;
            MetadataPremiereDatePicker.IsEnabled = editor.Kind is MetadataMediaKind.Movie or MetadataMediaKind.TvEpisode;

            MetadataRefreshedText.Text = editor.LastRefreshedAt is { } refreshed
                ? string.Format(CultureInfo.CurrentCulture, Text("Management_LastRefreshed", "Last updated online {0}"), refreshed.ToString("g", CultureInfo.CurrentCulture))
                : Text("MetadataWorkbench_NotRefreshed", "Not refreshed");
            PopulateManagementFiles(detail, selectedItem.Path);
            ManagementCollectionNumberBox.Value = editor.IndexNumber ?? double.NaN;
            UpdateItemAlert(detail);
            MetadataArtworkImage.Source = CreateMetadataArtwork(detail);
        }
        finally
        {
            _isPopulatingMetadata = false;
        }

        SetMetadataDirty(false);
        RestoreMetadataBuffer(editor);
        UpdateFieldHeaders();
        SyncExternalIdRows();
    }

    private MetadataItemEditor ReadMetadataEditor(MetadataItemEditor original)
    {
        var name = MetadataNameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException(Text(
                "MetadataEditor_NameRequired",
                "A name is required."));
        }

        var externalIds = MetadataEditorMapper.ParseExternalIds(
                MetadataExternalIdsTextBox.Text,
                value => string.Format(
                    CultureInfo.CurrentCulture,
                    Text("Metadata_Common_InvalidExternalId", "Invalid external ID '{0}'. Use provider=value."),
                    value),
                provider => string.Format(
                    CultureInfo.CurrentCulture,
                    Text("Metadata_Common_DuplicateExternalIdProvider", "Provider '{0}' appears more than once."),
                    provider))
            .Select(externalId => original.ExternalIds.FirstOrDefault(existing =>
                    existing.ProviderKey.Equals(externalId.ProviderKey, StringComparison.OrdinalIgnoreCase) &&
                    existing.Value.Equals(externalId.Value, StringComparison.Ordinal)) is { IsPrimary: true }
                ? externalId with { IsPrimary = true }
                : externalId)
            .ToArray();

        var collectionNumber = IsCollectionEditing && ManagementCollectionNumberBox.Visibility == Visibility.Visible
            ? ReadManagementInteger(ManagementCollectionNumberBox) : original.IndexNumber;
        return original with
        {
            IndexNumber = collectionNumber,
            Name = name,
            OriginalTitle = MetadataEditorMapper.Normalize(MetadataOriginalTitleTextBox.Text),
            SortName = MetadataEditorMapper.Normalize(MetadataSortNameTextBox.Text),
            Overview = MetadataEditorMapper.Normalize(MetadataOverviewTextBox.Text),
            Tagline = MetadataEditorMapper.Normalize(MetadataTaglineTextBox.Text),
            OfficialRating = MetadataEditorMapper.Normalize(MetadataOfficialRatingTextBox.Text),
            ProductionYear = ReadManagementInteger(MetadataProductionYearNumberBox),
            PremiereDate = MetadataPremiereDatePicker.Date,
            ReleaseDate = MetadataReleaseDatePicker.Date,
            Artist = MetadataEditorMapper.Normalize(MetadataArtistTextBox.Text),
            Genres = MetadataEditorMapper.SplitNames(MetadataGenresTextBox.Text),
            Tags = MetadataEditorMapper.SplitNames(MetadataTagsTextBox.Text),
            Studios = MetadataStudiosTextBox.Selections,
            ExternalIds = externalIds
        };
    }

    private async void MetadataManagePeople_Click(object sender, RoutedEventArgs e)
    {
        if (_metadataEditor is null || _isOperationBusy) return;
        if (_isMetadataDirty) { ShowStatus(Text("Association_Manage", "Manage people"), Text("Association_SaveDraftFirst", "Save or cancel the current metadata changes first."), InfoBarSeverity.Informational); return; }
        if (await Koukei.UI.Dialogs.MediaCreditAssociationDialog.EditAsync(this, _metadataEditor.ItemId, services: Services)) await ReloadCurrentMetadataAsync();
    }

    private async Task<bool> SaveMetadataAsync()
    {
        if (_metadataEditor is null || _metadataItemId is null || Services is null)
        {
            return false;
        }

        if (ManagementWriteBusy)
        {
            return false;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);

        try
        {
            CaptureMetadataBuffer();
            if (_management.MetadataDrafts.TryGetValue(_metadataEditor.ItemId, out var pending) && pending.Conflicts.Count > 0)
            { await ResolveMetadataConflictsAsync(pending); return false; }
            SetMetadataBusy(true);
            using var latestScope = Services.CreateScope();
            var latest = await latestScope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(_metadataEditor.ItemId);
            if (latest is null) throw new InvalidOperationException(Text("MetadataEditor_NotFound", "The media item no longer exists."));
            if (_management.MetadataDrafts.TryGetValue(latest.ItemId, out var currentDraft))
            {
                currentDraft.Reconcile(latest);
                _metadataEditor = latest;
                RestoreMetadataBuffer(latest);
                if (currentDraft.Conflicts.Count > 0) { await PersistManagementAsync(); return false; }
            }
            var edited = ReadMetadataEditor(_metadataEditor);
            var changedFields = MetadataEditorMapper.FindChangedFields(_metadataEditor, edited);
            var lockedFields = MetadataFieldLocks
                .Where(field => field.IsLocked)
                .Select(field => field.Field)
                .ToHashSet();
            if (MetadataLockChangedFieldsCheckBox.IsChecked == true)
            {
                lockedFields.UnionWith(changedFields);
            }

            if (changedFields.Count == 0 && lockedFields.SetEquals(_metadataEditor.LockedFields) && !_drafts.ContainsKey(_metadataEditor.ItemId))
            {
                SetMetadataDirty(false);
                return true;
            }

            SetMetadataBusy(true);
            using var scope = Services.CreateScope();
            MediaOrganizationPreviewRequest? grouping = null;
            if (_management.View == MediaManagementView.Item && _drafts.ContainsKey(edited.ItemId)) {
                await RefreshGroupingBaselinesAsync();
                var full = BuildPreviewRequest();
                var assignments = full.Assignments.Where(a => a.ItemId == edited.ItemId).ToArray();
                var referenced = assignments.SelectMany(a => new[] { a.CollectionTarget?.DraftKey, a.SeasonTarget?.DraftKey }).Where(key => key is not null).ToHashSet(StringComparer.Ordinal);
                grouping = new() { Assignments = assignments, DraftTargets = full.DraftTargets.Where(t => referenced.Contains(t.DraftKey)).ToArray(), Description = full.Description };
            }
            var result = await scope.ServiceProvider.GetRequiredService<IMediaManagementService>().SaveAsync(new MetadataEditRequest {
                Item = edited, ChangedFields = changedFields, LockedFields = lockedFields
            }, grouping);
            var saved = result.Metadata;
            if (result.Organization is { } receipt) {
                _management.ApplyReceipt([saved.ItemId], receipt);
                _itemCache.GetValueOrDefault(saved.ItemId)?.ClearDraft();
            }

            var organizationRebased = await RefreshOrganizationEvidenceAsync(saved.ItemId);

            _management.MetadataDrafts.Remove(saved.ItemId);
            _metadataEditor = saved;
            var selected = SelectedItems().SingleOrDefault(item => item.ItemId == saved.ItemId);
            if (selected is not null)
            {
                selected.ApplyMetadataName(saved.Name);
                PopulateMetadataEditor(saved, _metadataDetail, selected);
                MetadataEditorHeading.Text = saved.Name;
            }
            else
            {
                SetMetadataDirty(false);
            }

            ShowStatus(
                Text("MetadataWorkbench_SaveSucceeded", "Metadata changes were saved."),
                organizationRebased
                    ? null
                    : Text(
                        "MetadataWorkbench_GroupingRefreshFailed",
                        "Grouping data could not be refreshed; reopen the editor before grouping this item."),
                organizationRebased ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            await PersistManagementAsync();
            return true;
        }
        catch (Exception ex)
        {
            FocusMetadataError(ex);
            ShowStatus(
                Text("MetadataWorkbench_SaveFailed", "Metadata changes could not be saved."),
                ex.Message,
                InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            SetMetadataBusy(false);
        }
    }

    private Task<bool> ConfirmMetadataTransitionAsync() => PersistManagementAsync();

    private void SetMetadataTabsEnabled(bool enabled)
    {
        // A batch only edits category and grouping; images, files and online data belong to one item,
        // so their tabs leave the navigation instead of showing as unusable.
        ManagementImagesTab.IsAvailable = enabled;
        ManagementFilesTab.IsAvailable = enabled;
        MetadataExternalIdsTab.IsAvailable = enabled;
        MetadataInformationCards.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetMetadataBusy(bool busy)
    {
        _isMetadataBusy = busy;
        UpdateMetadataCommandState();
    }

    private void SetMetadataDirty(bool dirty)
    {
        _isMetadataDirty = dirty && _metadataEditor is not null;
        MetadataDirtyBadge.Visibility = _isMetadataDirty ? Visibility.Visible : Visibility.Collapsed;
        if (_metadataEditor is not null)
        {
            var status = _isMetadataDirty
                ? Text("MetadataWorkbench_UnsavedStatus", "Unsaved metadata changes")
                : Text("MetadataWorkbench_SavedStatus", "All metadata changes are saved");
            MetadataFooterStatusTextBlock.Text = status;
        }
        UpdateMetadataCommandState();
        if (dirty) ScheduleManagementSave();
        UpdateManagementUi();
    }

    private void UpdateMetadataCommandState()
    {
        // IsChecked on the lock option can raise Checked while InitializeComponent
        // is still constructing the later command buttons in the XAML tree.
        if (!_isViewInitialized)
        {
            return;
        }

        var canEdit = _metadataEditor is not null && !ManagementWriteBusy;
        UpdateManagementUi();
        var changed = ActiveItemHasChanges;
        MetadataSaveButton.IsEnabled = canEdit && changed && !_isOperationBusy;
        MetadataRevertButton.IsEnabled = canEdit && changed;
        MetadataIdentifyButton.IsEnabled = canEdit;
        MetadataImagesButton.IsEnabled = canEdit;
        MetadataOnlineRefreshButton.IsEnabled = canEdit;
    }

    private void MetadataStudios_Changed(object? sender, EventArgs e)
    {
        if (_isPopulatingMetadata) return;
        SetMetadataDirty(true); ScheduleManagementSave();
    }

    private void MetadataField_Changed(object sender, TextChangedEventArgs e)
    {
        if (ReferenceEquals(sender, MetadataExternalIdsTextBox)) SyncExternalIdRows();
        if (!_isPopulatingMetadata)
        {
            SetMetadataDirty(true);
        }
    }

    private void MetadataNumberField_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_isPopulatingMetadata)
        {
            SetMetadataDirty(true);
        }
    }

    private void MetadataDateField_Changed(
        CalendarDatePicker sender,
        CalendarDatePickerDateChangedEventArgs args)
    {
        if (!_isPopulatingMetadata)
        {
            SetMetadataDirty(true);
        }
    }

    private void MetadataLockOption_Changed(object sender, RoutedEventArgs e) =>
        UpdateMetadataCommandState();

    private void MetadataFieldLock_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MetadataFieldLockViewModel.IsLocked)) return;
        if (!_isPopulatingMetadata) UpdateFieldHeaders();
        if (!_isPopulatingMetadata)
        {
            SetMetadataDirty(true);
        }
    }

    private async void MetadataSaveButton_Click(object sender, RoutedEventArgs e) =>
        await SaveItemAsync();

    private async void MetadataRevertButton_Click(object sender, RoutedEventArgs e)
    {
        RevertMetadataChanges();
        await RefreshEditorAsync();
    }

    private void RevertMetadataChanges(bool showStatus = true)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        if (_metadataEditor is null ||
            SelectedItems().SingleOrDefault(item => item.ItemId == _metadataEditor.ItemId) is not { } selected)
        {
            return;
        }

        _management.MetadataDrafts.Remove(_metadataEditor.ItemId);
        // Information and grouping are one save now, so reverting discards both.
        if (_drafts.Remove(_metadataEditor.ItemId)) selected.ClearDraft();
        PopulateMetadataEditor(_metadataEditor, _metadataDetail, selected);
        ScheduleManagementSave();
        if (showStatus)
        {
            ShowStatus(
                Text("MetadataWorkbench_Reverted", "Unsaved metadata changes were discarded."),
                null,
                InfoBarSeverity.Informational);
        }
    }

    private async void MetadataIdentifyButton_Click(object sender, RoutedEventArgs e) =>
        await ShowMetadataIdentifyAsync();

    private async Task ShowMetadataIdentifyAsync()
    {
        if (_metadataEditor is null || Services is null || XamlRoot is null)
        {
            return;
        }
        if (!await ConfirmMetadataTransitionAsync())
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);

        try
        {
            using var scope = Services.CreateScope();
            var dialog = new MetadataIdentifyDialog(
                scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(),
                _metadataEditor.ItemId,
                _metadataEditor.Name,
                _metadataEditor.ProductionYear)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            if (dialog.Result is not null)
            {
                var organizationRebased = await RefreshOrganizationEvidenceAsync(_metadataEditor.ItemId);
                await ReloadCurrentMetadataAsync();
                ShowMetadataWarnings(dialog.Result.Warnings, organizationRebased);
            }
        }
        catch (Exception ex)
        {
            ShowStatus(
                Text("LibraryPage_OnlineMetadataFailedTitle", "Online metadata failed"),
                ex.Message,
                InfoBarSeverity.Error);
        }
    }

    private async void MetadataImagesButton_Click(object sender, RoutedEventArgs e) =>
        await ShowMetadataImagesAsync();

    private async Task ShowMetadataImagesAsync()
    {
        if (_metadataEditor is null || Services is null || XamlRoot is null)
        {
            return;
        }
        if (!await ConfirmMetadataTransitionAsync())
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);

        try
        {
            using var scope = Services.CreateScope();
            var dialog = new MetadataImageManagerDialog(
                scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(),
                _metadataEditor.ItemId)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            if (dialog.Result is not null)
            {
                var organizationRebased = await RefreshOrganizationEvidenceAsync(_metadataEditor.ItemId);
                await ReloadCurrentMetadataAsync();
                ShowMetadataWarnings(dialog.Result.Warnings, organizationRebased);
            }
        }
        catch (Exception ex)
        {
            ShowStatus(
                Text("LibraryPage_MetadataImagesFailedTitle", "Could not update images"),
                ex.Message,
                InfoBarSeverity.Error);
        }
    }

    private async void MetadataOnlineRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_metadataEditor is null || Services is null || _isMetadataRefreshBusy ||
            !await ConfirmMetadataTransitionAsync())
        {
            return;
        }

        _isMetadataRefreshBusy = true;
        UpdateMetadataCommandState();
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            var itemId = _metadataEditor.ItemId;
            var jobId = await Services.GetRequiredService<IMetadataRefreshCoordinator>()
                .StartAsync(new MetadataRefreshRequest
                {
                    ItemIds = [itemId],
                    Mode = MetadataApplyMode.UpdateIdentified,
                    ImagePolicy = MetadataImagePolicy.FillMissing,
                    AutomaticallyApplyExactMatches = true
                });
            ShowStatus(
                Text("MetadataWorkbench_RefreshStarted", "Online metadata refresh started."),
                null,
                InfoBarSeverity.Informational);
            _ = MonitorMetadataRefreshAsync(jobId, itemId);
        }
        catch (Exception ex)
        {
            _isMetadataRefreshBusy = false;
            UpdateMetadataCommandState();
            ShowStatus(
                Text("LibraryPage_OnlineMetadataFailedTitle", "Online metadata failed"),
                ex.Message,
                InfoBarSeverity.Error);
        }
    }

    private async Task MonitorMetadataRefreshAsync(Guid jobId, Guid itemId)
    {
        var requestCts = new CancellationTokenSource();
        var previous = _metadataRefreshCts;
        _metadataRefreshCts = requestCts;
        previous?.Cancel();
        var cancellationToken = requestCts.Token;
        var missingPolls = 0;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(750, cancellationToken);
                if (Services is null)
                {
                    return;
                }

                using var scope = Services.CreateScope();
                var job = await scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>()
                    .GetJobAsync(jobId, cancellationToken);
                if (job is null)
                {
                    if (++missingPolls >= 4)
                    {
                        throw new KeyNotFoundException(Text(
                            "MetadataWorkbench_RefreshJobMissing",
                            "The metadata refresh job could not be found."));
                    }
                    continue;
                }
                missingPolls = 0;
                if (job.Summary.Status is MetadataJobStatus.Pending or MetadataJobStatus.Running)
                {
                    continue;
                }

                var organizationRebased = await RefreshOrganizationEvidenceAsync(itemId);
                if (_metadataItemId == itemId)
                {
                await ReloadCurrentMetadataAsync();
                }
                var needsReview = job.Summary.AwaitingConfirmationCount > 0;
                var statusDetails = new[]
                    {
                        job.Items.Select(item => item.Error).FirstOrDefault(error => error?.StartsWith("CreditAssociation_", StringComparison.Ordinal) == true) is { } creditError
                            ? Text(creditError.Replace("CreditAssociation_", "Association_"), creditError) : job.Summary.Error,
                        organizationRebased
                            ? null
                            : Text(
                                "MetadataWorkbench_GroupingRefreshFailed",
                                "Grouping data could not be refreshed; reopen the editor before grouping this item.")
                    }
                    .Where(detail => !string.IsNullOrWhiteSpace(detail));
                ShowStatus(
                    needsReview
                        ? Text("MetadataWorkbench_RefreshNeedsReview", "A metadata match needs your review.")
                        : Text("MetadataWorkbench_RefreshCompleted", "Online metadata refresh completed."),
                    string.Join(Environment.NewLine, statusDetails),
                    needsReview || job.Summary.FailedCount > 0 || !organizationRebased
                        ? InfoBarSeverity.Warning
                        : InfoBarSeverity.Success);
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowStatus(
                Text("LibraryPage_OnlineMetadataFailedTitle", "Online metadata failed"),
                ex.Message,
                InfoBarSeverity.Error);
        }
        finally
        {
            if (ReferenceEquals(_metadataRefreshCts, requestCts))
            {
                _metadataRefreshCts = null;
                _isMetadataRefreshBusy = false;
                UpdateMetadataCommandState();
            }
            requestCts.Dispose();
        }
    }

    private async Task ReloadCurrentMetadataAsync()
    {
        CaptureMetadataBuffer();
        _metadataEditor = null;
        _metadataDetail = null;
        await RefreshMetadataEditorAsync(SelectedItems());
    }

    private async Task<bool> RefreshOrganizationEvidenceAsync(Guid itemId)
    {
        if (Services is null)
        {
            return false;
        }

        using var scope = Services.CreateScope();
        var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var evidenceRefreshed = true;
        try
        {
            await organization.RefreshSuggestionsAsync(new MediaOrganizationRefreshRequest
                {
                    ItemIds = [itemId],
                    Trigger = MediaOrganizationSuggestionTrigger.EvidenceChanged,
                    IncludeOnlineCandidates = false
                });
        }
        catch (Exception ex)
        {
            evidenceRefreshed = false;
            System.Diagnostics.Debug.WriteLine(
                $"Metadata organization evidence refresh failed: {ex.Message}");
        }

        if (!evidenceRefreshed)
        {
            // Keep any draft on its previous revision and evidence fingerprint so
            // Preview/Commit will reject stale organization data safely.
            return false;
        }

        try
        {
            if (await organization.GetItemAsync(itemId) is not { } source)
            {
                return false;
            }
            RebaseOrganizationSource(source);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Metadata organization snapshot reload failed: {ex.Message}");
            return false;
        }
    }

    private void RebaseOrganizationSource(MediaOrganizationInboxItem source)
    {
        _drafts.TryGetValue(source.ItemId, out var draft);
        draft?.Rebase(source);
        ScheduleManagementSave();

        var item = _itemCache.GetValueOrDefault(source.ItemId);
        if (item is null)
        {
            return;
        }

        item.RefreshSource(source, CategoryName);
        if (draft is not null)
        {
            item.ApplyDraft(DescribeDraft(draft));
        }
        else
        {
            item.ClearDraft();
        }
    }

    private void ShowMetadataWarnings(IReadOnlyList<string> warnings, bool organizationRebased = true)
    {
        var messages = warnings.Select(message => message.StartsWith("CreditAssociation_", StringComparison.Ordinal)
            ? Text(message.Replace("CreditAssociation_", "Association_"), message) : message).ToList();
        if (!organizationRebased)
        {
            messages.Add(Text(
                "MetadataWorkbench_GroupingRefreshFailed",
                "Grouping data could not be refreshed; reopen the editor before grouping this item."));
        }
        if (messages.Count == 0)
        {
            return;
        }
        ShowStatus(
            Text("Metadata_Common_Warning", "Metadata warning"),
            string.Join(Environment.NewLine, messages),
            InfoBarSeverity.Warning);
    }

    private async void MetadataStatePresenter_RetryRequested(object? sender, EventArgs e) =>
        await ReloadCurrentMetadataAsync();

    private async void SaveAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ManagementWriteBusy || _management.View == MediaManagementView.List) return;
        args.Handled = true;
        if (_management.View == MediaManagementView.Batch) PreviewApplyButton_Click(sender, null!);
        else await SaveItemAsync();
    }

    private async void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (ManagementWriteBusy || !await PersistManagementAsync()) return;
        if (_reviewKind != ManagementReviewKind.None) ManagementReviewBack_Click(sender, null!);
        _management.View = MediaManagementView.List;
        UpdateManagementUi();
        DispatcherQueue.TryEnqueue(() => SearchBox.Focus(FocusState.Keyboard));
    }

    private async void RefreshAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (ManagementWriteBusy || !await PersistManagementAsync()) return;
        await LoadPageAsync(true);
        await ReconcileAffectedMetadataAsync(_management.MetadataDrafts.Keys.Union(_drafts.Keys).ToArray());
        await RefreshEditorAsync();
    }

    private BitmapImage? CreateMetadataArtwork(MediaItemDetail? detail)
    {
        var path = detail?.Artwork
            .OrderBy(artwork => artwork.Kind switch
            {
                MediaArtworkKind.Poster => 0,
                MediaArtworkKind.Thumbnail => 1,
                MediaArtworkKind.Backdrop => 2,
                _ => 3
            })
            .ThenBy(artwork => artwork.Index)
            .Select(artwork => artwork.Path)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var uri = Uri.TryCreate(path, UriKind.Absolute, out var absolute) &&
                      absolute.Scheme is "http" or "https" or "ms-appx" or "ms-appdata"
                ? absolute
                : new Uri(Path.GetFullPath(path));
            return new BitmapImage
            {
                DecodePixelWidth = Math.Max(1, (int)Math.Ceiling(MetadataIdentityArtwork.Width * (XamlRoot?.RasterizationScale ?? 1))),
                UriSource = uri
            };
        }
        catch
        {
            return null;
        }
    }

    private string MetadataFieldName(MetadataField field) => field switch
    {
        MetadataField.Name => Text("MetadataField_Name", "Name"),
        MetadataField.OriginalTitle => Text("MetadataField_OriginalTitle", "Original title"),
        MetadataField.SortName => Text("MetadataField_SortName", "Sort name"),
        MetadataField.Overview => Text("MetadataField_Overview", "Overview"),
        MetadataField.Tagline => Text("MetadataField_Tagline", "Tagline"),
        MetadataField.OfficialRating => Text("MetadataField_OfficialRating", "Content rating"),
        MetadataField.ProductionYear => Text("MetadataField_ProductionYear", "Year"),
        MetadataField.PremiereDate => Text("MetadataField_PremiereDate", "Premiere date"),
        MetadataField.ReleaseDate => Text("MetadataField_ReleaseDate", "Release date"),
        MetadataField.Artist => Text("MetadataField_Artist", "Artist"),
        MetadataField.Album => Text("MetadataField_Album", "Album"),
        MetadataField.IndexNumber => Text("MetadataField_IndexNumber", "Index"),
        MetadataField.ParentIndexNumber => Text("MetadataField_ParentIndexNumber", "Parent index"),
        MetadataField.Genres => Text("MetadataField_Genres", "Genres"),
        MetadataField.Tags => Text("MetadataField_Tags", "Tags"),
        MetadataField.Studios => Text("MetadataField_Studios", "Studios"),
        MetadataField.ExternalIds => Text("MetadataEditor_ExternalIds", "External IDs"),
        MetadataField.People => Text("MetadataField_People", "People"),
        MetadataField.Ratings => Text("MetadataField_Ratings", "Ratings"),
        MetadataField.Images => Text("MetadataField_Images", "Images"),
        _ => field.ToString()
    };

    private async Task PopulateTargetEditorsAsync(
        IReadOnlyList<MediaOrganizationItemViewModel> selected,
        MediaLibraryCategory category,
        int generation)
    {
        var kind = CollectionKindFor(category);
        if (kind is null || Services is null)
        {
            CollectionEditor.ItemsSource = Array.Empty<OrganizationTargetOption>();
            CollectionEditor.IsEnabled = false;
            SeasonEditor.Visibility = Visibility.Collapsed;
            NewSeasonPanel.Visibility = Visibility.Collapsed;
            NewCollectionNameTextBox.Visibility = Visibility.Collapsed;
            return;
        }

        var first = selected[0];
        var options = new List<OrganizationTargetOption>
        {
            OrganizationTargetOption.None(Text("MediaOrganization_NoCollection", "Keep ungrouped"))
        };
        using var scope = Services.CreateScope();
        var page = await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>()
            .GetTargetsAsync(new MediaOrganizationTargetQuery
            {
                Kind = kind,
                Take = PageSize
            });
        if (generation != _editorRefreshGeneration)
        {
            return;
        }
        options.AddRange(page.Items.Select(OrganizationTargetOption.Existing));
        foreach (var item in selected.Where(item => item.Source.CollectionId is not null))
            if (!options.Any(option => option.ExistingId == item.Source.CollectionId)) options.Add(OrganizationTargetOption.Existing(new() { Id = item.Source.CollectionId!.Value, Name = item.Source.CollectionName ?? item.Source.CollectionId.ToString()! }));
        if (_route.PreferredCollectionId is { } routeCollection && !options.Any(option => option.ExistingId == routeCollection) &&
            await scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(routeCollection) is { } routeTarget)
            options.Add(OrganizationTargetOption.Existing(new() { Id = routeTarget.Id, Name = routeTarget.Name, Kind = routeTarget.Kind }));
        options.Add(OrganizationTargetOption.New(Text("MediaOrganization_CreateInline", "Create new…")));
        CollectionEditor.ItemsSource = options;
        CollectionEditor.IsEnabled = true;

        // A collection-detail route is an editing intent, not merely a visual
        // hint. Seed an actual draft for newly selected inbox items so users can
        // go straight to the final diff without touching the combo box first.
        // Existing user drafts always win.
        var routeAppliedItemIds = new HashSet<Guid>();
        if (_route.PreferredCollectionId is { } preferredCollectionId &&
            options.Any(option => option.ExistingId == preferredCollectionId))
        {
            foreach (var item in selected.Where(item => !_drafts.ContainsKey(item.ItemId)))
            {
                var routeDraft = MediaOrganizationDraft.From(item.Source);
                routeDraft.CollectionExistingId = preferredCollectionId;
                routeDraft.CollectionDraftKey = null;
                routeDraft.CollectionDraftName = null;
                routeDraft.SeasonExistingId = null;
                routeDraft.SeasonDraftKey = null;
                routeDraft.SeasonDraftName = null;
                routeDraft.Resolution = MediaOrganizationResolutionKind.Applied;
                MarkDraft(item, routeDraft);
                routeAppliedItemIds.Add(item.ItemId);
            }
        }

        var draft = GetEffectiveDraft(first);
        var commonCollectionId = selected.All(item => GetEffectiveDraft(item).CollectionExistingId == draft.CollectionExistingId)
            ? draft.CollectionExistingId
            : null;
        CollectionEditor.SelectedItem = draft.CollectionDraftKey is not null &&
            selected.All(item => GetEffectiveDraft(item).CollectionDraftKey == draft.CollectionDraftKey)
                ? options.Last(option => option.IsNew)
                : options.FirstOrDefault(option =>
                    option.ExistingId == commonCollectionId && commonCollectionId is not null) ?? options[0];
        if (selected.Select(item => (GetEffectiveDraft(item).CollectionExistingId, GetEffectiveDraft(item).CollectionDraftKey)).Distinct().Count() > 1)
        {
            var unchanged = OrganizationTargetOption.Unchanged(Text("Management_DifferentValues", "Different values · unchanged"));
            options.Add(unchanged); CollectionEditor.ItemsSource = options.ToArray(); CollectionEditor.SelectedItem = unchanged;
        }
        NewCollectionNameTextBox.Visibility = draft.CollectionDraftKey is null ? Visibility.Collapsed : Visibility.Visible;
        NewCollectionNameTextBox.Text = draft.CollectionDraftName ?? string.Empty;

        if (category == MediaLibraryCategory.TvEpisode)
        {
            SeasonEditor.Visibility = Visibility.Visible;
            await PopulateSeasonEditorAsync(selected, commonCollectionId, routeAppliedItemIds, generation);
        }
        else
        {
            SeasonEditor.Visibility = Visibility.Collapsed;
            NewSeasonPanel.Visibility = Visibility.Collapsed;
        }
    }

    private async Task PopulateSeasonEditorAsync(
        IReadOnlyList<MediaOrganizationItemViewModel> selected,
        Guid? seriesId,
        IReadOnlySet<Guid> routeAppliedItemIds,
        int generation)
    {
        var options = new List<OrganizationTargetOption>
        {
            OrganizationTargetOption.None(Text("MediaOrganization_NoSeason", "No season"))
        };
        if (seriesId is not null && Services is not null)
        {
            using var scope = Services.CreateScope();
            var page = await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>()
                .GetTargetsAsync(new MediaOrganizationTargetQuery
                {
                    Kind = MediaCollectionKind.TvSeason,
                    ParentCollectionId = seriesId,
                    Take = PageSize
                });
            if (generation != _editorRefreshGeneration)
            {
                return;
            }
            options.AddRange(page.Items.Select(OrganizationTargetOption.Existing));
        }
        foreach (var item in selected.Where(item => item.Source.SeasonId is not null))
            if (!options.Any(option => option.ExistingId == item.Source.SeasonId)) options.Add(OrganizationTargetOption.Existing(new() { Id = item.Source.SeasonId!.Value, Name = item.Source.SeasonName ?? item.Source.SeasonId.ToString()! }));
        if (_route.PreferredSeasonId is { } routeSeason && !options.Any(option => option.ExistingId == routeSeason) && Services is not null)
        {
            using var routeScope = Services.CreateScope();
            if (await routeScope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(routeSeason) is { } target && target.ParentCollectionId == seriesId)
                options.Add(OrganizationTargetOption.Existing(new() { Id = target.Id, Name = target.Name, Kind = target.Kind }));
        }
        options.Add(OrganizationTargetOption.New(Text("MediaOrganization_CreateSeasonInline", "Create season…")));
        SeasonEditor.ItemsSource = options;

        if (_route.PreferredSeasonId is { } preferredSeasonId &&
            options.Any(option => option.ExistingId == preferredSeasonId))
        {
            foreach (var item in selected.Where(item => routeAppliedItemIds.Contains(item.ItemId)))
            {
                var routeDraft = GetOrCreateDraft(item);
                routeDraft.SeasonExistingId = preferredSeasonId;
                routeDraft.SeasonDraftKey = null;
                routeDraft.SeasonDraftName = null;
                routeDraft.Resolution = MediaOrganizationResolutionKind.Applied;
                MarkDraft(item, routeDraft);
            }
        }

        var firstDraft = GetEffectiveDraft(selected[0]);
        var commonSeason = selected.All(item => GetEffectiveDraft(item).SeasonExistingId == firstDraft.SeasonExistingId)
            ? firstDraft.SeasonExistingId
            : null;
        SeasonEditor.SelectedItem = firstDraft.SeasonDraftKey is not null &&
            selected.All(item => GetEffectiveDraft(item).SeasonDraftKey == firstDraft.SeasonDraftKey)
                ? options.Last(option => option.IsNew)
                : options.FirstOrDefault(option =>
                    option.ExistingId == commonSeason && commonSeason is not null) ?? options[0];
        if (selected.Select(item => (GetEffectiveDraft(item).SeasonExistingId, GetEffectiveDraft(item).SeasonDraftKey)).Distinct().Count() > 1)
        {
            var unchanged = OrganizationTargetOption.Unchanged(Text("Management_DifferentValues", "Different values · unchanged"));
            options.Add(unchanged); SeasonEditor.ItemsSource = options.ToArray(); SeasonEditor.SelectedItem = unchanged;
        }
        NewSeasonPanel.Visibility = firstDraft.SeasonDraftKey is null ? Visibility.Collapsed : Visibility.Visible;
        NewSeasonNameTextBox.Text = firstDraft.SeasonDraftName ?? string.Empty;
        SetNumberValue(NewSeasonNumberBox, firstDraft.SeasonIndexNumber);
    }

    private async void CategoryEditor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls || CategoryEditor.SelectedItem is not OrganizationEnumOption<MediaLibraryCategory?> { Value: { } category })
        {
            return;
        }

        var selected = SelectedItems();
        foreach (var item in selected)
        {
            if (!MediaLibraryCategoryCatalog.BelongsToFamily(category, item.Source.Family))
            {
                continue;
            }
            var draft = GetOrCreateDraft(item);
            if (CollectionKindFor(draft.TargetCategory) != CollectionKindFor(category))
            {
                draft.ClearTargets();
            }
            draft.TargetCategory = category;
            draft.Resolution = MediaOrganizationResolutionKind.Applied;
            MarkDraft(item, draft);
        }
        await RefreshEditorAsync();
    }

    private async void CollectionEditor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls || CollectionEditor.SelectedItem is not OrganizationTargetOption option || option.IsUnchanged)
        {
            return;
        }

        var draftKey = option.IsNew ? $"collection-{Guid.NewGuid():N}" : null;
        foreach (var item in SelectedItems())
        {
            var draft = GetOrCreateDraft(item);
            draft.CollectionExistingId = option.ExistingId;
            draft.CollectionDraftKey = draftKey;
            draft.CollectionDraftName = option.IsNew ? NewCollectionNameTextBox.Text : null;
            draft.CollectionExternalIds = [];
            draft.SeasonExistingId = null;
            draft.SeasonDraftKey = null;
            draft.SeasonDraftName = null;
            draft.SeasonExternalIds = [];
            draft.Resolution = MediaOrganizationResolutionKind.Applied;
            MarkDraft(item, draft);
        }
        await RefreshEditorAsync();
    }

    private void SeasonEditor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls || SeasonEditor.SelectedItem is not OrganizationTargetOption option || option.IsUnchanged)
        {
            return;
        }

        var draftKey = option.IsNew ? $"season-{Guid.NewGuid():N}" : null;
        foreach (var item in SelectedItems())
        {
            var draft = GetOrCreateDraft(item);
            draft.SeasonExistingId = option.ExistingId;
            draft.SeasonDraftKey = draftKey;
            draft.SeasonDraftName = option.IsNew ? NewSeasonNameTextBox.Text : null;
            draft.SeasonIndexNumber = option.IsNew ? ToNullableInt(NewSeasonNumberBox.Value) : null;
            draft.SeasonExternalIds = [];
            draft.Resolution = MediaOrganizationResolutionKind.Applied;
            MarkDraft(item, draft);
        }
        NewSeasonPanel.Visibility = option.IsNew ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NewCollectionNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingControls)
        {
            return;
        }
        var sharedKeys = SelectedItems()
            .Select(item => GetOrCreateDraft(item).CollectionDraftKey)
            .Where(key => key is not null)
            .Select(key => key!)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var draft in _drafts.Values.Where(draft =>
            draft.CollectionDraftKey is not null && sharedKeys.Contains(draft.CollectionDraftKey)))
        {
            draft.CollectionDraftName = NewCollectionNameTextBox.Text;
        }
        RefreshDraftViewModels();
    }

    private void NewSeasonNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingControls)
        {
            return;
        }
        var sharedKeys = SelectedItems()
            .Select(item => GetOrCreateDraft(item).SeasonDraftKey)
            .Where(key => key is not null)
            .Select(key => key!)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var draft in _drafts.Values.Where(draft =>
            draft.SeasonDraftKey is not null && sharedKeys.Contains(draft.SeasonDraftKey)))
        {
            draft.SeasonDraftName = NewSeasonNameTextBox.Text;
        }
        RefreshDraftViewModels();
    }

    private void OrganizationNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isUpdatingControls)
        {
            return;
        }
        foreach (var item in SelectedItems())
        {
            var draft = GetOrCreateDraft(item);
            if (ReferenceEquals(sender, IndexNumberBox))
            {
                draft.IndexNumber = ToNullableInt(args.NewValue);
                draft.IndexNumberTouched = true;
            }
            else if (ReferenceEquals(sender, ParentIndexNumberBox))
            {
                draft.ParentIndexNumber = ToNullableInt(args.NewValue);
                draft.ParentIndexNumberTouched = true;
            }
            else if (ReferenceEquals(sender, NewSeasonNumberBox) && draft.SeasonDraftKey is not null)
            {
                var seasonKey = draft.SeasonDraftKey;
                foreach (var shared in _drafts.Values.Where(value =>
                    string.Equals(value.SeasonDraftKey, seasonKey, StringComparison.Ordinal)))
                {
                    shared.SeasonIndexNumber = ToNullableInt(args.NewValue);
                }
            }
            MarkDraft(item, draft);
        }
    }

    private async void ApplyLocalSuggestionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ManagementWriteBusy && await PersistManagementAsync()) OpenSuggestionsReview();
    }

    private static MediaOrganizationSuggestion? GetLocalSuggestion(
        MediaOrganizationItemViewModel item) => item.Source.Suggestions
            .Where(suggestion => string.IsNullOrWhiteSpace(suggestion.ProviderKey))
            .OrderBy(suggestion => suggestion.SortOrder)
            .FirstOrDefault();

    private void ApplyLocalSuggestion(
        MediaOrganizationItemViewModel item,
        MediaOrganizationSuggestion suggestion)
    {
        var draft = GetOrCreateDraft(item);
        draft.TargetCategory = suggestion.TargetCategory;
        draft.CollectionExistingId = suggestion.ExistingCollectionId;
        draft.CollectionDraftKey = suggestion.CollectionDraftKey ??
            (suggestion.ExistingCollectionId is null && !string.IsNullOrWhiteSpace(suggestion.CollectionName)
                ? SharedDraftKey("collection", suggestion.CollectionName)
                : null);
        draft.CollectionDraftName = suggestion.CollectionName;
        draft.CollectionExternalIds = [];
        draft.SeasonExistingId = suggestion.ExistingSeasonId;
        draft.SeasonDraftKey = suggestion.SeasonDraftKey ??
            (suggestion.ExistingSeasonId is null && !string.IsNullOrWhiteSpace(suggestion.SeasonName)
                ? SharedDraftKey("season", suggestion.SeasonName)
                : null);
        draft.SeasonDraftName = suggestion.SeasonName;
        draft.SeasonExternalIds = [];
        draft.IndexNumber = suggestion.IndexNumber;
        draft.ParentIndexNumber = suggestion.ParentIndexNumber;
        draft.IndexNumberTouched = true;
        draft.ParentIndexNumberTouched = true;
        draft.SeasonIndexNumber = suggestion.ParentIndexNumber;
        draft.Resolution = MediaOrganizationResolutionKind.Applied;
        MarkDraft(item, draft);
    }

    private static int ResolutionIndex(MediaOrganizationResolutionKind kind) => kind switch
    {
        MediaOrganizationResolutionKind.KeepCurrent => 1,
        MediaOrganizationResolutionKind.KeepIndependent => 2,
        _ => 0
    };

    private void ApplyResolutionState(IReadOnlyList<MediaOrganizationItemViewModel> selected)
    {
        var kinds = selected
            .Select(item => _drafts.TryGetValue(item.ItemId, out var draft) ? draft.Resolution : MediaOrganizationResolutionKind.Applied)
            .Distinct()
            .ToArray();
        var kind = kinds.Length == 1 ? kinds[0] : MediaOrganizationResolutionKind.Applied;
        ManagementResolutionChoice.SelectedIndex = ResolutionIndex(kind);
        ManagementResolutionChoice.IsEnabled = selected.Count > 0;
        ManagementResolutionHint.Text = kind switch
        {
            MediaOrganizationResolutionKind.KeepCurrent => Text("Management_ResolutionHintKeepCurrent", "The current category and grouping stay as they are; suggestions are not used."),
            MediaOrganizationResolutionKind.KeepIndependent => Text("Management_ResolutionHintKeepIndependent", "This media stays on its own, outside any collection or season."),
            _ => Text("Management_ResolutionHintApply", "Change the category and grouping below. They are saved with the rest of this item.")
        };
        if (kind != MediaOrganizationResolutionKind.Applied)
        {
            SetEditorEnabled(false);
            ApplyLocalSuggestionButton.IsEnabled = false;
        }
    }

    private async void ManagementResolution_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls || ManagementResolutionChoice.SelectedIndex < 0) return;
        var kind = ManagementResolutionChoice.SelectedIndex switch
        {
            1 => MediaOrganizationResolutionKind.KeepCurrent,
            2 => MediaOrganizationResolutionKind.KeepIndependent,
            _ => MediaOrganizationResolutionKind.Applied
        };
        foreach (var item in SelectedItems())
        {
            if (kind == MediaOrganizationResolutionKind.Applied)
            {
                // Going back to "apply" drops a keep decision; edits below then start from the current grouping.
                if (_drafts.TryGetValue(item.ItemId, out var existing) &&
                    existing.Resolution != MediaOrganizationResolutionKind.Applied &&
                    _drafts.Remove(item.ItemId))
                {
                    item.ClearDraft();
                }
                continue;
            }
            var draft = MediaOrganizationDraft.From(item.Source);
            if (kind == MediaOrganizationResolutionKind.KeepIndependent) draft.ClearTargets();
            draft.Resolution = kind;
            MarkDraft(item, draft);
        }
        UpdateDraftStatus();
        await RefreshEditorAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || !await PersistManagementAsync()) return;
        await LoadPageAsync(true);
        await ReconcileAffectedMetadataAsync(_management.MetadataDrafts.Keys.Union(_drafts.Keys).ToArray());
        await RefreshEditorAsync();
    }

    private async void PreviewApplyButton_Click(object sender, RoutedEventArgs e) => await OpenGroupingReviewAsync();

    private MediaOrganizationPreviewRequest BuildPreviewRequest()
    {
        var assignments = new List<MediaOrganizationAssignment>();
        foreach (var (itemId, draft) in _drafts)
        {
            assignments.Add(new MediaOrganizationAssignment
            {
                ItemId = itemId,
                ExpectedRevision = draft.Conflicts.Count > 0 || !ReadDraftNumbers(draft) ? "unresolved-local-edit" : draft.ExpectedRevision,
                ExpectedEvidenceFingerprint = draft.ExpectedEvidenceFingerprint,
                TargetCategory = draft.TargetCategory,
                CollectionTarget = draft.Resolution == MediaOrganizationResolutionKind.Applied ? ToTargetRef(draft.CollectionExistingId, draft.CollectionDraftKey) : null,
                SeasonTarget = draft.Resolution == MediaOrganizationResolutionKind.Applied ? ToTargetRef(draft.SeasonExistingId, draft.SeasonDraftKey) : null,
                IndexNumber = draft.IndexNumber,
                ParentIndexNumber = draft.ParentIndexNumber,
                Resolution = draft.Resolution
            });
        }

        var targets = new Dictionary<string, MediaOrganizationDraftTarget>(StringComparer.Ordinal);
        foreach (var draft in _drafts.Values.Where(draft => draft.Resolution == MediaOrganizationResolutionKind.Applied))
        {
            if (draft.CollectionDraftKey is { } collectionKey &&
                CollectionKindFor(draft.TargetCategory) is { } collectionKind)
            {
                targets.TryAdd(collectionKey, new MediaOrganizationDraftTarget
                {
                    DraftKey = collectionKey,
                    Kind = collectionKind,
                    Name = draft.CollectionDraftName?.Trim() ?? string.Empty,
                    ExternalIds = draft.CollectionExternalIds
                });
            }
            if (draft.SeasonDraftKey is { } seasonKey)
            {
                targets.TryAdd(seasonKey, new MediaOrganizationDraftTarget
                {
                    DraftKey = seasonKey,
                    Kind = MediaCollectionKind.TvSeason,
                    Name = draft.SeasonDraftName?.Trim() ?? string.Empty,
                    IndexNumber = draft.SeasonIndexNumber,
                    Parent = ToTargetRef(draft.CollectionExistingId, draft.CollectionDraftKey),
                    ExternalIds = draft.SeasonExternalIds
                });
            }
        }

        return new MediaOrganizationPreviewRequest
        {
            Assignments = assignments,
            DraftTargets = targets.Values.ToArray(),
            Description = Text("MediaOrganization_OperationDescription", "Organize media")
        };
    }

    private async void HistoryButton_Click(object sender, RoutedEventArgs e) => await OpenHistoryAsync();

    private IReadOnlyList<MediaOrganizationItemViewModel> SelectedItems() =>
        _management.EditingIds.Where(_itemCache.ContainsKey).Select(id => _itemCache[id]).ToArray();

    private MediaOrganizationDraft GetOrCreateDraft(MediaOrganizationItemViewModel item)
    {
        if (_drafts.TryGetValue(item.ItemId, out var draft))
        {
            return draft;
        }
        draft = MediaOrganizationDraft.From(item.Source);
        _drafts[item.ItemId] = draft;
        return draft;
    }

    private MediaOrganizationDraft GetEffectiveDraft(MediaOrganizationItemViewModel item) =>
        _drafts.TryGetValue(item.ItemId, out var draft)
            ? draft
            : MediaOrganizationDraft.From(item.Source);

    private void MarkDraft(MediaOrganizationItemViewModel item, MediaOrganizationDraft draft)
    {
        draft.Error = null;
        _drafts[item.ItemId] = draft;
        item.ApplyDraft(DescribeDraft(draft));
        UpdateDraftStatus();
    }

    private void RefreshDraftViewModels()
    {
        foreach (var item in Items)
        {
            if (_drafts.TryGetValue(item.ItemId, out var draft))
            {
                item.ApplyDraft(DescribeDraft(draft));
            }
        }
        UpdateDraftStatus();
    }

    private void RestoreVisibleSelection()
    {
        _isRestoringSelection = true;
        try
        {
            InboxList.SelectedItems.Clear();
            foreach (var item in Items.Where(item => _selectedItemIds.Contains(item.ItemId)))
            {
                InboxList.SelectedItems.Add(item);
            }
        }
        finally
        {
            _isRestoringSelection = false;
        }
    }

    private void UpdateListState()
    {
        var filtered = HasActiveListFilters;
        EmptyState.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InboxList.Visibility = Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (Items.Count == 0)
        {
            // A filtered empty list is recoverable in place; an empty library is not.
            EmptyState.State = filtered ? PageViewState.NoResults : PageViewState.Empty;
            EmptyState.Title = filtered
                ? Text("Management_NoMatchesTitle", "No matching media")
                : Text("Management_EmptyLibraryTitle", "No media to manage yet");
            EmptyState.Description = filtered
                ? Text("Management_NoMatchesDescription", "Change the search, filters, or view to see other media.")
                : Text("Management_EmptyLibraryDescription", "Media appears here after it is added to the library.");
            ManagementClearFiltersButton.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        }
        // The list foot only appears when there is more to load.
        LoadMoreButton.Visibility = _inboxCursor is not null ? Visibility.Visible : Visibility.Collapsed;
        PageStatusTextBlock.Visibility = ManagementListFoot.Visibility = _inboxCursor is not null || Items.Count > PageSize ? Visibility.Visible : Visibility.Collapsed;
        PageStatusTextBlock.Text = string.Format(CultureInfo.CurrentCulture, Text("Management_LoadedFormat", "Showing {0} of {1}"), Items.Count, _totalCount);
        if (!_management.OnlySelected && !_management.OnlyAttention) _unfilteredCount = _totalCount;
        UpdateDraftStatus();
    }

    private void UpdateDraftStatus()
    {
        PreviewApplyButton.IsEnabled = _drafts.Count > 0 && !ManagementWriteBusy && _selectionCts is null;
        ScheduleManagementSave();
        UpdateMetadataCommandState();
    }

    private void SetEditorEnabled(bool enabled, bool preserveCategoryState = false)
    {
        if (!preserveCategoryState)
        {
            CategoryEditor.IsEnabled = enabled;
        }
        CollectionEditor.IsEnabled = enabled && CollectionEditor.Items.Count > 0;
        SeasonEditor.IsEnabled = enabled;
        IndexNumberBox.IsEnabled = enabled;
        ParentIndexNumberBox.IsEnabled = enabled;
        NewCollectionNameTextBox.IsEnabled = enabled;
        NewSeasonNameTextBox.IsEnabled = enabled;
        NewSeasonNumberBox.IsEnabled = enabled;
    }

    private void SetBusy(bool busy)
    {
        _isOperationBusy = busy;
        UpdateBusyVisualState();
        UpdateDraftStatus();
    }

    private void SetLoading(bool loading)
    {
        _isLoading = loading;
        UpdateBusyVisualState();
        UpdateDraftStatus();
    }

    private void UpdateBusyVisualState()
    {
        var busy = _isOperationBusy || _isLoading;
        LoadingRing.IsActive = busy;
        RefreshButton.IsEnabled = !busy;
        HistoryButton.IsEnabled = !busy;
        LoadMoreButton.IsEnabled = !busy;
        SelectAllMatchingCheckBox.IsEnabled = !busy;
    }

    private void ShowStatus(string title, string? message, InfoBarSeverity severity, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(StatusInfoBar, title, message ?? string.Empty, severity, operation: operation);
    }

    private static Task RefreshShellAsync() => Task.CompletedTask;

    private string DescribeDraft(MediaOrganizationDraft draft)
    {
        if (draft.Resolution == MediaOrganizationResolutionKind.KeepIndependent)
        {
            return Text("MediaOrganization_IndependentDescription", "Keep independent");
        }
        if (draft.Resolution == MediaOrganizationResolutionKind.KeepCurrent)
        {
            return Text("MediaOrganization_KeepCurrentDescription", "Keep current organization");
        }
        var pieces = new List<string> { CategoryName(draft.TargetCategory) };
        if (!string.IsNullOrWhiteSpace(draft.CollectionDraftName))
        {
            pieces.Add(draft.CollectionDraftName);
        }
        else if (draft.CollectionExistingId is not null)
        {
            pieces.Add(Text("MediaOrganization_ExistingTarget", "Existing group"));
        }
        if (!string.IsNullOrWhiteSpace(draft.SeasonDraftName))
        {
            pieces.Add(draft.SeasonDraftName);
        }
        if (draft.ParentIndexNumber is { } season && draft.IndexNumber is { } episode)
        {
            pieces.Add($"S{season:00}E{episode:00}");
        }
        else if (draft.IndexNumber is { } index)
        {
            pieces.Add($"#{index}");
        }
        return string.Join(" · ", pieces);
    }

    private string CategoryName(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Music => Text("LibraryPage_CategoryMusic", "Music"),
        MediaLibraryCategory.AudioBook => Text("LibraryPage_CategoryAudioBook", "Audiobooks"),
        MediaLibraryCategory.RadioEpisode => Text("LibraryPage_CategoryRadioEpisode", "Radio shows"),
        MediaLibraryCategory.AudioRecording => Text("LibraryPage_CategoryAudioRecording", "Recordings"),
        MediaLibraryCategory.OtherAudio => Text("LibraryPage_CategoryOtherAudio", "Other audio"),
        MediaLibraryCategory.Movie => Text("LibraryPage_CategoryMovie", "Movies"),
        MediaLibraryCategory.TvEpisode => Text("LibraryPage_CategoryTvEpisode", "TV episodes"),
        MediaLibraryCategory.MusicVideo => Text("LibraryPage_CategoryMusicVideo", "Music videos"),
        MediaLibraryCategory.VideoRecording => Text("LibraryPage_CategoryVideoRecording", "Recordings"),
        MediaLibraryCategory.OtherVideo => Text("LibraryPage_CategoryOtherVideo", "Other video"),
        _ => Text("LibraryPage_CategoryAll", "Unknown")
    };

    private string Text(string key, string fallback)
    {
        // A key that only exists as a control resource (Key.Text) is not a string; use the fallback.
        try
        {
            var value = _resourceLoader.GetString(key);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private static MediaCollectionKind? CollectionKindFor(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Music => MediaCollectionKind.MusicAlbum,
        MediaLibraryCategory.AudioBook => MediaCollectionKind.AudioBookSeries,
        MediaLibraryCategory.RadioEpisode => MediaCollectionKind.Radio,
        MediaLibraryCategory.Movie => MediaCollectionKind.MovieSeries,
        MediaLibraryCategory.TvEpisode => MediaCollectionKind.TvSeries,
        _ => null
    };

    private static MediaOrganizationTargetRef? ToTargetRef(Guid? existingId, string? draftKey) =>
        existingId is null && string.IsNullOrWhiteSpace(draftKey)
            ? null
            : new MediaOrganizationTargetRef { ExistingId = existingId, DraftKey = draftKey };

    private static int? ToNullableInt(double value) =>
        double.IsNaN(value) ? null : checked((int)Math.Round(value));

    private static void SetNumberValue(NumberBox numberBox, int? value) =>
        numberBox.Value = value ?? double.NaN;

    private static string SharedDraftKey(string prefix, string name) =>
        $"{prefix}-{name.Trim().ToUpperInvariant().GetHashCode(StringComparison.Ordinal):X8}";

    private async Task ShowAttentionViewAsync()
    {
        if (ManagementWriteBusy || _selectionCts is not null || !await ConfirmLeaveAsync() || !await PersistManagementAsync()) return;
        _restrictToRouteItems = false;
        await ApplyAttentionRouteAsync();
        if (_management.Area == MediaManagementArea.Media) await LoadPageAsync(true);
        UpdateManagementUi();
    }

    /// <summary>
    /// 需处理 from the library opens where the problems are: files that could not be identified or read are
    /// listed under 文件 · 需处理; otherwise the media list shows its 需处理 view.
    /// </summary>
    private async Task ApplyAttentionRouteAsync()
    {
        _management.OnlySelected = false;
        _management.View = MediaManagementView.List;
        _management.ActiveFileId = null;
        var fileAttention = 0;
        if (Preview is null && Services is { } services)
        {
            try
            {
                using var scope = services.CreateScope();
                fileAttention = (await scope.ServiceProvider.GetRequiredService<IMediaFileBus>()
                    .SearchFilesAsync(FileQuery(ManagementFileFilter.Attention, null, 1))).TotalCount;
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine($"File attention count failed: {error.Message}"); }
        }
        _management.Area = fileAttention > 0 ? MediaManagementArea.Files : MediaManagementArea.Media;
        _isUpdatingControls = true;
        ManagementAreaSwitch.SelectedItem = AreaItem(_management.Area);
        _isUpdatingControls = false;
        if (fileAttention > 0)
        {
            _management.FileFilter = ManagementFileFilter.Attention;
            _management.OnlyAttention = false;
            await LoadFilesAsync(true);
        }
        else
        {
            _management.OnlyAttention = true;
        }
    }

    private static string GetRouteKey(MediaOrganizationNavigationRoute route) => string.Join("|",
        route.Preview?.Library.Directory,
        route.OnlyAttention,
        route.Family,
        route.Category,
        string.Join(",", route.ItemIds.Order()),
        route.PreferredCollectionId,
        route.PreferredSeasonId);
}

public sealed class MediaOrganizationItemViewModel : INotifyPropertyChanged
{
    private string _managementStatus = string.Empty;
    private bool _managementAttention;
    private string _reason = string.Empty;
    private BitmapImage? _thumbnail;
    /// <summary>Empty for saved items: the row only calls out pending or conflicting work.</summary>
    public string ManagementStatus { get => _managementStatus; private set => SetField(ref _managementStatus, value); }
    /// <summary>Unsaved work uses the neutral tag; conflicts use the warning tag. Both carry a glyph and text.</summary>
    public Visibility NormalStatusVisibility => string.IsNullOrEmpty(ManagementStatus) || _managementAttention ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AttentionStatusVisibility => !string.IsNullOrEmpty(ManagementStatus) && _managementAttention ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Why the item needs attention, shown as a third line in the row.</summary>
    public string Reason { get => _reason; private set => SetField(ref _reason, value); }
    public Visibility ReasonVisibility => string.IsNullOrEmpty(Reason) ? Visibility.Collapsed : Visibility.Visible;
    /// <summary>Video covers are 16:9; audio covers are square.</summary>
    public double ThumbnailWidth => (double)Microsoft.UI.Xaml.Application.Current.Resources[Source.Family == MediaLibraryItemKind.Video
        ? "KoukeiManagementRowArtworkWideWidth" : "KoukeiManagementRowArtworkHeight"];
    /// <summary>Decoded at row size; created on first use so items scrolled past never decode.</summary>
    public BitmapImage? Thumbnail => _thumbnail ??= CreateThumbnail(Source.ThumbnailPath, ThumbnailWidth);
    private string _displayDescription;
    private string _name;
    private string _path;
    private string _currentDescription;

    private readonly Func<MediaOrganizationInboxItem, string?>? _collectionLabel;
    private readonly Func<MediaOrganizationInboxItem, string?>? _categoryLabel;

    /// <param name="collectionLabel">Replaces the collection name in the description, as the preview's “(new)”.</param>
    public MediaOrganizationItemViewModel(
        MediaOrganizationInboxItem source,
        Func<MediaLibraryCategory, string> categoryName,
        Func<MediaOrganizationInboxItem, string?>? collectionLabel = null,
        Func<MediaOrganizationInboxItem, string?>? categoryLabel = null)
    {
        _collectionLabel = collectionLabel;
        _categoryLabel = categoryLabel;
        Source = source;
        _name = source.Name;
        _path = source.Path ?? string.Empty;
        _currentDescription = string.Join(" · ", new[]
        {
            categoryLabel?.Invoke(source) ?? MediaWorkspaceCatalog.Text(source.PrimaryCategory ?? "pending"), collectionLabel?.Invoke(source) ?? source.CollectionName, source.SeasonName
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        _displayDescription = _currentDescription;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public MediaOrganizationInboxItem Source { get; private set; }
    public Guid ItemId => Source.ItemId;
    public string Name { get => _name; private set => SetField(ref _name, value); }
    public string Path { get => _path; private set => SetField(ref _path, value); }
    public string CurrentDescription
    {
        get => _currentDescription;
        private set => SetField(ref _currentDescription, value);
    }
    public string DisplayDescription { get => _displayDescription; private set => SetField(ref _displayDescription, value); }
    public string AutomationName => string.Join("; ", new[] { Name, DisplayDescription, ManagementStatus, Reason }
        .Where(value => !string.IsNullOrEmpty(value)));

    internal void SetManagementState(string status, bool attention, string reason)
    {
        var changed = SetField(ref _managementStatus, status, nameof(ManagementStatus));
        changed |= SetField(ref _managementAttention, attention, nameof(AttentionStatusVisibility));
        changed |= SetField(ref _reason, reason, nameof(Reason));
        if (!changed) return;
        OnPropertyChanged(nameof(NormalStatusVisibility));
        OnPropertyChanged(nameof(AttentionStatusVisibility));
        OnPropertyChanged(nameof(ReasonVisibility));
        OnPropertyChanged(nameof(AutomationName));
    }

    private static BitmapImage? CreateThumbnail(string? path, double width)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var uri = Uri.TryCreate(path, UriKind.Absolute, out var absolute) &&
                      absolute.Scheme is "http" or "https" or "ms-appx" or "ms-appdata"
                ? absolute
                : new Uri(System.IO.Path.GetFullPath(path));
            return new BitmapImage { DecodePixelWidth = (int)Math.Ceiling(width * 2), UriSource = uri };
        }
        catch
        {
            return null;
        }
    }

    public string KindGlyph => Source.Family switch
    {
        MediaLibraryItemKind.Audio => "\uE8D6",
        MediaLibraryItemKind.Video => "\uE714",
        MediaLibraryItemKind.Image => "\uEB9F",
        _ => "\uE8B7"
    };

    internal void ApplyMetadataName(string name)
    {
        Name = name;
        OnPropertyChanged(nameof(AutomationName));
    }

    internal void RefreshSource(
        MediaOrganizationInboxItem source,
        Func<MediaLibraryCategory, string> categoryName)
    {
        if (source.ThumbnailPath != Source.ThumbnailPath)
        {
            _thumbnail = null;
            OnPropertyChanged(nameof(Thumbnail));
        }
        Source = source;
        Name = source.Name;
        Path = source.Path ?? string.Empty;
        CurrentDescription = string.Join(" · ", new[]
        {
            _categoryLabel?.Invoke(source) ?? categoryName(source.Category), _collectionLabel?.Invoke(source) ?? source.CollectionName, source.SeasonName
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(ItemId));
        OnPropertyChanged(nameof(KindGlyph));
        OnPropertyChanged(nameof(AutomationName));
    }

    internal void ApplyDraft(string description)
    {
        DisplayDescription = description;
        OnPropertyChanged(nameof(AutomationName));
    }

    internal void ClearDraft()
    {
        DisplayDescription = CurrentDescription;
        OnPropertyChanged(nameof(AutomationName));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class MetadataFieldLockViewModel : INotifyPropertyChanged
{
    private bool _isLocked;
    private string _source = string.Empty;

    public MetadataFieldLockViewModel(MetadataField field, string displayName, string lockAutomationName)
    {
        Field = field;
        DisplayName = displayName;
        LockAutomationName = lockAutomationName;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public MetadataField Field { get; }

    public string DisplayName { get; }

    public string LockAutomationName { get; }

    /// <summary>The 来源 column; a dash when no source is recorded.</summary>
    public string SourceText => string.IsNullOrEmpty(_source) ? "—" : _source;

    /// <summary>Where the current value came from; empty when no source is recorded.</summary>
    public string Source
    {
        get => _source;
        set
        {
            if (_source == value)
            {
                return;
            }
            _source = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Source)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SourceText)));
        }
    }

    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (_isLocked == value)
            {
                return;
            }
            _isLocked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLocked)));
        }
    }
}

internal sealed record OrganizationScopeOption(string DisplayName);

internal sealed record OrganizationEnumOption<T>(string DisplayName, T Value);

internal sealed class OrganizationTargetOption
{
    private OrganizationTargetOption(string displayName, Guid? existingId, bool isNew)
    {
        DisplayName = displayName;
        ExistingId = existingId;
        IsNew = isNew;
    }

    public string DisplayName { get; }
    public Guid? ExistingId { get; }
    public bool IsNew { get; }
    public bool IsUnchanged { get; private init; }
    public static OrganizationTargetOption Unchanged(string text) => new(text, null, false) { IsUnchanged = true };

    public static OrganizationTargetOption None(string displayName) => new(displayName, null, false);
    public static OrganizationTargetOption New(string displayName) => new(displayName, null, true);
    public static OrganizationTargetOption Existing(MediaOrganizationTarget target) => new(target.Name, target.Id, false);
}

internal sealed class OrganizationHistoryOption(MediaOrganizationOperationSummary operation)
{
    public MediaOrganizationOperationSummary Operation { get; } = operation;

    public override string ToString() => string.Format(
        CultureInfo.CurrentCulture,
        "{0:g} · {1} · {2} items · {3}",
        Operation.DateCreated,
        Operation.Kind,
        Operation.AppliedCount,
        Operation.Description);
}


