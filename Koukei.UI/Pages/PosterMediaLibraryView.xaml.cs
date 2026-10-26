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
using Koukei.UI.Controls;
using Koukei.UI.Dialogs;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Pages;

/// <summary>
/// The focused, poster-first browser used only by Movie and TV routes.  It keeps
/// paging and filtering in the data services instead of composing client-side
/// lists, so every view always represents the complete scoped catalog.
/// </summary>
public sealed partial class PosterMediaLibraryView : UserControl
{
    private const int PageSize = 60;
    private const double MinimumPosterWidth = 112;
    private const double StandardPosterWidth = 184;
    private const double WidePosterWidth = 264;
    private const double PosterGridSpacing = 16;
    private readonly ResourceLoader _resourceLoader = new();
    private readonly HashSet<string> _tagNames = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _menuActionCancellation;
    private MediaLibraryNavigationRoute? _route;
    private MediaLibraryCategory _category;
    // Set for a primary category tab: whole works of that tab, whatever their structure.
    private string? _workspaceCategory;
    private string? _workspaceTab;
    private double _artworkRatio = 1.5;
    private double _preferredCardWidth = StandardPosterWidth;
    private MediaLibraryFilterTab _activeFilterTab;
    private string? _genreName;
    private string? _searchText;
    private MediaLibrarySortField _sortField = MediaLibrarySortField.SortName;
    private SortDirection _sortDirection = SortDirection.Ascending;
    private int _totalCount;
    private int _nextOffset;
    private string? _nextCursor;
    private bool _isLoading;
    private bool _isConfigured;
    private bool _focusFirstAfterLoad;
    private bool _isDeletingCard;
    private double _currentCardWidth = StandardPosterWidth;
    private double _currentPosterHeight = 276;
    private string _emptyTitle = string.Empty;
    private string _emptyDescription = string.Empty;
    private MediaContentChangeNotifier? _contentChangeNotifier;

    public PosterMediaLibraryView()
    {
        InitializeComponent();
        StatePresenter.RetryText = GetResourceString("Common_RetryButton.Content", "Retry");
    }

    public ObservableCollection<PosterMediaCardViewModel> Cards { get; } = [];

    public event EventHandler<PosterMediaDetailsRequestedEventArgs>? DetailsRequested;

    public event EventHandler? ImportRequested;

    /// <summary>
    /// When the page's add button lives in the shell bar, the empty state points to it
    /// instead of showing a second add button.
    /// </summary>
    public string? ShellBarEmptyHint { get; set; }

    internal event EventHandler<PosterMediaResultSummaryChangedEventArgs>? ResultSummaryChanged;

    public void Configure(MediaLibraryNavigationRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);

        _route = route;
        _menuActionCancellation?.Cancel();
        _menuActionCancellation?.Dispose();
        _menuActionCancellation = new CancellationTokenSource();
        SubscribeContentChanges();
        _workspaceCategory = route.PrimaryCategory;
        _workspaceTab = route.Tab;
        if (_workspaceCategory is not null)
        {
            _category = MediaLibraryCategory.Unknown;
            _artworkRatio = MediaWorkspaceCatalog.ArtworkRatio(_workspaceCategory, _workspaceTab);
        }
        else
        {
            _category = route.Category ??
                throw new ArgumentException("A media category is required.", nameof(route));
            if (_category is not (MediaLibraryCategory.Movie or MediaLibraryCategory.TvEpisode or MediaLibraryCategory.Music))
            {
                throw new ArgumentOutOfRangeException(nameof(route), "The cinematic browser supports movie and TV categories only.");
            }
            _artworkRatio = _category == MediaLibraryCategory.Music ? 1 : 1.5;
        }

        // Wide video frames need a wider card to stay legible; posters and squares keep the standard width.
        _preferredCardWidth = _artworkRatio < 1 ? WidePosterWidth : StandardPosterWidth;
        _currentCardWidth = Math.Min(_currentCardWidth, _preferredCardWidth);
        _currentPosterHeight = Math.Round(_currentCardWidth * _artworkRatio);
        _emptyTitle = _workspaceCategory is not null
            ? GetResourceString("Workspace_empty_title", "Nothing here yet")
            : _category == MediaLibraryCategory.Music
            ? GetResourceString("Album_EmptyTitle", "No albums")
            : _category == MediaLibraryCategory.Movie
            ? GetResourceString("Cinematic_EmptyMovieTitle", "No movies")
            : GetResourceString("Cinematic_EmptyTvTitle", "No TV shows");
        _emptyDescription = _workspaceCategory is not null
            ? GetResourceString("Cinematic_EmptyMovieDescription", "Add media to view it here.")
            : _category == MediaLibraryCategory.Music
            ? GetResourceString("Album_EmptyDescription", "Import music and choose an album to begin.")
            : _category == MediaLibraryCategory.Movie
            ? GetResourceString("Cinematic_EmptyMovieDescription", "Add media to view it here.")
            : GetResourceString("Cinematic_EmptyTvDescription", "Add media to view it here.");
        _isConfigured = false;
        _activeFilterTab = MediaLibraryFilterTab.All;
        _tagNames.Clear();
        _genreName = null;
        _searchText = null;
        _sortField = MediaLibrarySortField.SortName;
        _sortDirection = SortDirection.Ascending;

        _isConfigured = true;
        ResultSummaryChanged?.Invoke(this, new PosterMediaResultSummaryChangedEventArgs(0));
        _ = LoadAsync(reset: true);
    }

    public void Deactivate()
    {
        if (_contentChangeNotifier is not null)
        {
            _contentChangeNotifier.Changed -= ContentChangeNotifier_Changed;
            _contentChangeNotifier = null;
        }
        _menuActionCancellation?.Cancel();
        _menuActionCancellation?.Dispose();
        _menuActionCancellation = null;
        _isConfigured = false;
        CancelLoad();
        Koukei.UI.Controls.InfoBarFeedback.Clear(ErrorInfoBar);
    }

    internal void SetSearchText(string? searchText)
    {
        var normalized = string.IsNullOrWhiteSpace(searchText) ? null : searchText.Trim();
        if (string.Equals(_searchText, normalized, StringComparison.CurrentCulture)) return;
        _searchText = normalized;
        _ = LoadAsync(reset: true);
    }

    internal void SetSort(string field, bool descending)
    {
        var nextField = field switch
        {
            "Year" => MediaLibrarySortField.ProductionYear,
            "AddedTime" => MediaLibrarySortField.DateCreated,
            "Rating" => MediaLibrarySortField.CommunityRating,
            "Duration" => MediaLibrarySortField.Duration,
            _ => MediaLibrarySortField.SortName
        };
        var nextDirection = descending ? SortDirection.Descending : SortDirection.Ascending;
        if (_sortField == nextField && _sortDirection == nextDirection) return;
        _sortField = nextField;
        _sortDirection = nextDirection;
        _ = LoadAsync(reset: true);
    }

    internal void SetFilter(
        MediaLibraryFilterTab tab,
        IReadOnlyCollection<string> tagNames,
        string? genreName)
    {
        ArgumentNullException.ThrowIfNull(tagNames);
        var normalizedGenre = string.IsNullOrWhiteSpace(genreName) ? null : genreName.Trim();
        var normalizedTags = tagNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .ToHashSet(StringComparer.Ordinal);
        if (_activeFilterTab == tab &&
            _tagNames.SetEquals(normalizedTags) &&
            string.Equals(_genreName, normalizedGenre, StringComparison.Ordinal))
        {
            return;
        }

        _activeFilterTab = tab;
        _tagNames.Clear();
        _tagNames.UnionWith(normalizedTags);
        _genreName = normalizedGenre;
        _ = LoadAsync(reset: true);
    }

    internal Task RefreshAsync() => LoadAsync(reset: true);

    private async Task LoadAsync(bool reset)
    {
        if (!_isConfigured ||
            _workspaceCategory is null && _category is not (MediaLibraryCategory.Movie or MediaLibraryCategory.TvEpisode or MediaLibraryCategory.Music) ||
            (!reset && _isLoading))
        {
            return;
        }

        var request = new PosterLoadRequest(
            _category,
            null,
            _activeFilterTab,
            _tagNames.Order(StringComparer.CurrentCultureIgnoreCase).ToArray(),
            _genreName,
            _searchText,
            _sortField,
            _sortDirection,
            reset ? 0 : _nextOffset,
            reset, reset ? null : _nextCursor);
        var loadCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
        var previousLoad = _loadCancellation;
        _loadCancellation = loadCancellation;
        previousLoad?.Cancel();
        var cancellationToken = loadCancellation.Token;
        _isLoading = true;
        LoadMoreButton.IsEnabled = false;
        Koukei.UI.Controls.InfoBarFeedback.Clear(ErrorInfoBar);
        StatePresenter.PrimaryAction = null;
        StatePresenter.Title = GetResourceString("Cinematic_LoadingTitle", "Loading media library");
        StatePresenter.Description = string.Empty;
        StatePresenter.State = reset && Cards.Count == 0
            ? PageViewState.InitialLoading
            : PageViewState.Refreshing;

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);

        try
        {
            var page = _workspaceCategory is { } workspace
                ? await LoadWorksAsync(workspace, _workspaceTab, _artworkRatio >= 1, request, cancellationToken)
                : request.Category == MediaLibraryCategory.Movie
                ? await LoadMoviesAsync(request, cancellationToken)
                : await LoadTvSeriesAsync(request, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_loadCancellation, loadCancellation))
            {
                return;
            }

            ApplyLoadResult(request, page);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_loadCancellation, loadCancellation))
            {
                return;
            }

            var title = GetResourceString("Cinematic_LoadErrorTitle", "Couldn’t load the media library");
            if (Cards.Count == 0)
            {
                StatePresenter.Title = title;
                StatePresenter.Description = ex.Message;
                StatePresenter.PrimaryAction = null;
                StatePresenter.State = PageViewState.Error;
            }
            else
            {
                Koukei.UI.Controls.InfoBarFeedback.Show(ErrorInfoBar, title, ex.Message, InfoBarSeverity.Error);
                StatePresenter.State = PageViewState.Content;
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, loadCancellation))
            {
                _loadCancellation = null;
                _isLoading = false;
                LoadMoreButton.IsEnabled = true;
            }

            loadCancellation.Dispose();
        }
    }

    private void ApplyLoadResult(
        PosterLoadRequest request,
        PosterPageResult page)
    {
        if (request.Reset)
        {
            Cards.Clear();
        }

        foreach (var card in page.Cards)
        {
            AddCard(card);
        }

        _totalCount = page.TotalCount;
        _nextOffset = page.NextOffset;
        _nextCursor = page.NextCursor;
        UpdateResultSummary();
        if (Cards.Count == 0)
        {
            StatePresenter.Title = _emptyTitle;
            StatePresenter.Description = ShellBarEmptyHint ?? _emptyDescription;
            StatePresenter.PrimaryAction = ShellBarEmptyHint is null ? EmptyImportButton : null;
            StatePresenter.State = PageViewState.Empty;
        }
        else
        {
            StatePresenter.Title = string.Empty;
            StatePresenter.Description = string.Empty;
            StatePresenter.PrimaryAction = null;
            StatePresenter.State = PageViewState.Content;
        }
        if (_focusFirstAfterLoad)
        {
            _focusFirstAfterLoad = false;
            if (Cards.Count > 0)
            {
                PosterGrid.UpdateLayout();
                PosterGrid.ScrollIntoView(Cards[0]);
                PosterGrid.Focus(FocusState.Programmatic);
            }
        }
    }

    private async Task<PosterPageResult> LoadMoviesAsync(
        PosterLoadRequest request,
        CancellationToken cancellationToken)
    {
        using var scope = App.Services!.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var page = await library.SearchAsync(new MediaLibraryQuery
        {
            Kind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie,
            LibraryId = request.LibraryId,
            TopLevelOnly = true,
            OnlyFavorite = request.Tab == MediaLibraryFilterTab.Favorites,
            TagNames = request.TagNames,
            GenreName = request.GenreName,
            SearchText = request.SearchText,
            SortField = request.SortField,
            SortDirection = request.SortDirection,
            Cursor = request.Cursor,
            Take = PageSize
        }, cancellationToken);
        var cards = new List<PosterMediaCardViewModel>(page.Items.Count);
        foreach (var item in page.Items)
        {
            var card = PosterMediaCardViewModel.FromMovie(item);
            if (card.IsCollection)
            {
                var detail = await collections.GetAsync(item.Id, cancellationToken);
                card.IsPlayable = detail?.ItemCount > 0;
            }
            cards.Add(card);
        }

        return new PosterPageResult(cards, page.TotalCount, page.Skip + page.Items.Count, page.NextCursor);
    }

    private static async Task<PosterPageResult> LoadWorksAsync(
        string category,
        string? tab,
        bool preferPoster,
        PosterLoadRequest request,
        CancellationToken cancellationToken)
    {
        using var scope = App.Services!.CreateScope();
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var page = await library.SearchAsync(new MediaLibraryQuery
        {
            PrimaryCategory = category,
            Tab = tab,
            WorksOnly = true,
            OnlyFavorite = request.Tab == MediaLibraryFilterTab.Favorites,
            TagNames = request.TagNames,
            GenreName = request.GenreName,
            SearchText = request.SearchText,
            SortField = request.SortField,
            SortDirection = request.SortDirection,
            Cursor = request.Cursor,
            Take = PageSize
        }, cancellationToken);
        var cards = page.Items.Select(item => PosterMediaCardViewModel.FromWork(item, preferPoster)).ToArray();
        return new PosterPageResult(cards, page.TotalCount, page.Skip + page.Items.Count, page.NextCursor);
    }

    private async Task<PosterPageResult> LoadTvSeriesAsync(
        PosterLoadRequest request,
        CancellationToken cancellationToken)
    {
        using var scope = App.Services!.CreateScope();
        var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var page = await collections.SearchAsync(new MediaCollectionQuery
        {
            Kind = request.Category == MediaLibraryCategory.Music ? MediaCollectionKind.MusicAlbum : MediaCollectionKind.TvSeries,
            LibraryId = request.LibraryId,
            OnlyFavorite = request.Tab == MediaLibraryFilterTab.Favorites,
            TagNames = request.TagNames,
            GenreName = request.GenreName,
            SearchText = request.SearchText,
            SortField = request.SortField,
            SortDirection = request.SortDirection,
            Cursor = request.Cursor,
            Take = PageSize
        }, cancellationToken);
        var cards = page.Items
            .Select(collection => request.Category == MediaLibraryCategory.Music
                ? PosterMediaCardViewModel.FromAlbum(collection) : PosterMediaCardViewModel.FromTvSeries(collection))
            .ToArray();
        return new PosterPageResult(cards, page.TotalCount, page.Skip + page.Items.Count, page.NextCursor);
    }

    private void PosterGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PosterMediaCardViewModel card)
        {
            RequestDetails(card);
        }
    }

    private async void CardPlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PosterMediaCardViewModel card } || App.Services is null)
        {
            return;
        }

        await PlayCardAsync(card);
    }

    private async void ManagePeopleMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel item })
            await Koukei.UI.Dialogs.MediaCreditAssociationDialog.EditAsync(this, item.Id);
    }

    private async void CardPlayMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            await PlayCardAsync(card);
        }
    }

    private void CardDetailsMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            RequestDetails(card);
        }
    }

    private async void CardAddToQueueMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            await QueueCardAsync(card);
        }
    }

    private async void CardFavoriteMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            await ToggleFavoriteAsync(card);
        }
    }

    private async void CardIdentifyMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            await ShowMetadataIdentifyAsync(card);
        }
    }

    private async void CardUpdateOnlineMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            await StartMetadataRefreshAsync(card);
        }
    }

    private async void CardEditMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            await EditMetadataAsync(card);
        }
    }

    private async void CardManageImagesMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            await ShowMetadataImagesAsync(card);
        }
    }

    private async void CardDeleteMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: PosterMediaCardViewModel card })
        {
            await DeleteCardAsync(card);
        }
    }

    private void RequestDetails(PosterMediaCardViewModel card) =>
        DetailsRequested?.Invoke(this, new PosterMediaDetailsRequestedEventArgs(card.Id, card.DetailKind, card.IsCollection));

    private async Task PlayCardAsync(PosterMediaCardViewModel card)
    {
        if (App.Services is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);

        try
        {
            var cancellationToken = _menuActionCancellation?.Token ?? CancellationToken.None;
            var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            if (card.IsCollection)
            {
                var queue = await CreateCollectionQueueAsync(card.Id, cancellationToken);
                if (queue.Count == 0)
                {
                    ShowWarning(GetResourceString(_category == MediaLibraryCategory.Music ? "Album_NoPlayable" : "Cinematic_NoPlayableSeries", "No playable media is available."));
                    return;
                }
                await coordinator.PlayPlaylistAsync(queue, cancellationToken: cancellationToken);
            }
            else if (card.SourceItem is not null && !string.IsNullOrWhiteSpace(card.SourceItem.Path))
            {
                await coordinator.PlayItemAsync(CreateQueueEntry(card.SourceItem), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Koukei.UI.Controls.InfoBarFeedback.Show(ErrorInfoBar, GetResourceString("Cinematic_PlaybackErrorTitle", "Couldn’t start playback"), ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void CardFavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PosterMediaCardViewModel card } || App.Services is null)
        {
            return;
        }

        await ToggleFavoriteAsync(card);
    }

    private async Task QueueCardAsync(PosterMediaCardViewModel card)
    {
        if (App.Services is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);

        try
        {
            var cancellationToken = _menuActionCancellation?.Token ?? CancellationToken.None;
            var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            if (card.IsCollection)
            {
                var queue = await CreateCollectionQueueAsync(card.Id, cancellationToken);
                if (queue.Count == 0)
                {
                    ShowWarning(GetResourceString(_category == MediaLibraryCategory.Music ? "Album_NoPlayable" : "Cinematic_NoPlayableSeries", "No playable media is available."));
                    return;
                }
                await coordinator.EnqueuePlaylistAsync(queue, cancellationToken);
            }
            else if (card.SourceItem is not null && card.IsPlayable)
            {
                await coordinator.EnqueueItemAsync(CreateQueueEntry(card.SourceItem), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Koukei.UI.Controls.InfoBarFeedback.Show(ErrorInfoBar, GetResourceString("Cinematic_QueueErrorTitle", "Couldn’t add to the playback queue"), ex.Message, InfoBarSeverity.Error);
        }
    }

    private async Task ToggleFavoriteAsync(PosterMediaCardViewModel card)
    {
        if (App.Services is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);

        try
        {
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
                .SetFavoriteAsync(card.Id, !card.IsFavorite);
            card.IsFavorite = !card.IsFavorite;
            PublishContentChange();
            if (_activeFilterTab == MediaLibraryFilterTab.Favorites && !card.IsFavorite)
            {
                Cards.Remove(card);
                _totalCount = Math.Max(0, _totalCount - 1);
                UpdateResultSummary();
            }
        }
        catch (Exception ex)
        {
            Koukei.UI.Controls.InfoBarFeedback.Show(ErrorInfoBar, GetResourceString("Cinematic_FavoriteErrorTitle", "Couldn’t update favorites"), ex.Message, InfoBarSeverity.Error);
        }
    }

    private async Task DeleteCardAsync(PosterMediaCardViewModel card)
    {
        if (App.Services is null || XamlRoot is null || _isDeletingCard) return;
        _isDeletingCard = true;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);
        try
        {
            var result = await MediaDeletionCoordinator.ConfirmAndDeleteAsync(XamlRoot, new MediaDeletionRequest
            {
                Operation = card.IsCollection && card.DetailKind != MediaDetailKind.MusicAlbum
                    ? MediaDeletionOperation.CollectionStructure : MediaDeletionOperation.LibraryRecords,
                Ids = [card.Id]
            }, _menuActionCancellation?.Token ?? CancellationToken.None);
            if (result is null) return;
            await RefreshAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Koukei.UI.Controls.InfoBarFeedback.Show(ErrorInfoBar,
                GetResourceString("LibraryPage_FailedToDeleteDialog_Title", "Failed to delete"), ex.Message, InfoBarSeverity.Error);
        }
        finally { _isDeletingCard = false; }
    }

    private async Task ShowMetadataIdentifyAsync(PosterMediaCardViewModel card)
    {
        if (App.Services is null || XamlRoot is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);

        try
        {
            using var scope = App.Services.CreateScope();
            var dialog = new MetadataIdentifyDialog(
                scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(),
                card.Id,
                card.Name,
                card.ProductionYear)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            if (dialog.Result is not null)
            {
            }
        }
        catch (Exception ex)
        {
            ShowMetadataError(ex);
        }
    }

    private async Task EditMetadataAsync(PosterMediaCardViewModel card)
    {
        if (App.Services is null || XamlRoot is null)
        {
            return;
        }

        if (!card.IsCollection)
        {
            MediaOrganizationWindow.Show(_workspaceCategory is not null
                ? new MediaOrganizationNavigationRoute(itemIds: [card.Id]) { PrimaryCategory = _workspaceCategory }
                : new MediaOrganizationNavigationRoute(
                    family: MediaLibraryItemKind.Video,
                    category: _category,
                    itemIds: [card.Id]));
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);

        try
        {
            using var scope = App.Services.CreateScope();
            var dialog = new MetadataEditorDialog(
                scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(), card.Id)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowEditorAsync(this);
            if (dialog.Result is not null)
            {
            }
        }
        catch (Exception ex)
        {
            ShowMetadataError(ex);
        }
    }

    private async Task ShowMetadataImagesAsync(PosterMediaCardViewModel card)
    {
        if (App.Services is null || XamlRoot is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);

        try
        {
            using var scope = App.Services.CreateScope();
            var dialog = new MetadataImageManagerDialog(
                scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(),
                card.Id)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            if (dialog.Result is not null)
            {
            }
        }
        catch (Exception ex)
        {
            ShowMetadataError(ex);
        }
    }

    private async Task StartMetadataRefreshAsync(PosterMediaCardViewModel card)
    {
        if (App.Services is null || XamlRoot is null)
        {
            return;
        }

        var includeChildren = true;
        if (card.IsCollection)
        {
            var includeChildrenCheckBox = new CheckBox
            {
                Content = GetResourceString("MediaCollection_MetadataIncludeChildren", "Also update seasons, episodes, or movies"),
                IsChecked = true
            };
            var confirmation = new ContentDialog
            {
                Title = GetResourceString("MediaCollection_UpdateMetadataTitle", "Update online metadata"),
                Content = includeChildrenCheckBox,
                PrimaryButtonText = GetResourceString("MediaCollection_StartMetadataUpdate", "Start update"),
                CloseButtonText = GetResourceString("MediaCollection_CancelAction", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
            includeChildren = includeChildrenCheckBox.IsChecked == true;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ErrorInfoBar);

        try
        {
            var controller = App.Services.GetRequiredService<IMetadataRefreshController>();
            await controller.StartAsync(new MetadataRefreshRequest
            {
                ItemIds = card.IsCollection ? [] : [card.Id],
                CollectionId = card.IsCollection ? card.Id : null,
                IncludeChildren = card.IsCollection && includeChildren,
                Mode = MetadataApplyMode.UpdateIdentified,
                ImagePolicy = MetadataImagePolicy.FillMissing,
                AutomaticallyApplyExactMatches = true
            });
            Koukei.UI.Controls.InfoBarFeedback.Show(ErrorInfoBar, GetResourceString("MediaCollection_MetadataJobStarted", "Online metadata update started"), GetResourceString("MediaCollection_MetadataJobStartedDescription", "Progress and items that need confirmation are available in metadata tasks."), InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowMetadataError(ex);
        }
    }

    private void PublishContentChange() =>
        App.Services?.GetService<MediaContentChangeNotifier>()?.Publish();

    private void SubscribeContentChanges()
    {
        var notifier = App.Services?.GetService<MediaContentChangeNotifier>();
        if (ReferenceEquals(_contentChangeNotifier, notifier))
        {
            return;
        }
        if (_contentChangeNotifier is not null)
        {
            _contentChangeNotifier.Changed -= ContentChangeNotifier_Changed;
        }
        _contentChangeNotifier = notifier;
        if (notifier is not null)
        {
            notifier.Changed += ContentChangeNotifier_Changed;
        }
    }

    private void ContentChangeNotifier_Changed(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() => _ = LoadAsync(reset: true));

    private void ShowMetadataError(Exception ex, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(ErrorInfoBar, GetResourceString("LibraryPage_OnlineMetadataFailedTitle", "Online metadata failed"), ex.Message, InfoBarSeverity.Error, operation: operation);
    }

    private async Task<List<PlaybackQueueEntry>> CreateCollectionQueueAsync(Guid collectionId, CancellationToken cancellationToken)
    {
        using var scope = App.Services!.CreateScope();
        var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var result = await CollectionPlaybackLoader.LoadAsync(collections, collectionId, cancellationToken);
        if (result.MissingCount > 0) ShowWarning(string.Format(GetResourceString("Album_MissingTracks", "Skipped {0} unavailable tracks."), result.MissingCount));
        return result.Entries.ToList();
    }

    private static PlaybackQueueEntry CreateQueueEntry(MediaLibraryItem item) => new(
        item.Id,
        item.Name,
        item.Path,
        item.Kind,
        item.Artist,
        item.Album,
        item.ThumbnailPath,
        item.PlaybackPosition,
        MediaAttachmentSelector.FindPreferredPath(item.Attachments, item.Kind));

    private void LoadMoreButton_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(reset: false);

    private void ImportButton_Click(object sender, RoutedEventArgs e) =>
        ImportRequested?.Invoke(this, EventArgs.Empty);

    private void PosterGrid_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdatePosterDensity(e.NewSize.Width);

    private void AddCard(PosterMediaCardViewModel card)
    {
        card.SetPosterSize(_currentCardWidth, _currentPosterHeight);
        Cards.Add(card);
    }

    private void UpdatePosterDensity(double viewportWidth)
    {
        if (viewportWidth <= 0)
        {
            return;
        }

        var metrics = AdaptiveGridLayout.Calculate(
            viewportWidth,
            preferredItemWidth: _preferredCardWidth,
            minimumItemWidth: MinimumPosterWidth,
            maximumItemWidth: _preferredCardWidth,
            minimumSpacing: PosterGridSpacing,
            minimumColumns: 2);
        if (PosterGrid.ItemsPanelRoot is ItemsWrapGrid itemsPanel)
        {
            itemsPanel.ItemWidth = metrics.SlotWidth;
        }

        var nextCardWidth = AdaptiveGridLayout.CalculateFixedItemWidth(
            viewportWidth,
            metrics.ColumnCount,
            _preferredCardWidth,
            PosterGridSpacing);
        if (Math.Abs(nextCardWidth - _currentCardWidth) < 0.5)
        {
            return;
        }

        _currentCardWidth = nextCardWidth;
        _currentPosterHeight = Math.Round(_currentCardWidth * _artworkRatio);
        foreach (var card in Cards)
        {
            card.SetPosterSize(_currentCardWidth, _currentPosterHeight);
        }
    }

    private static void SetPosterInteractionState(object sender, string state)
    {
        if (sender is Control control)
        {
            VisualStateManager.GoToState(control, state, MotionHelper.AnimationsEnabled);
        }
    }

    private void PosterCard_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        SetPosterInteractionState(sender, "Interactive");

    private void PosterCard_PointerExited(object sender, PointerRoutedEventArgs e) =>
        SetPosterInteractionState(sender, "Normal");

    private void PosterCard_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        SetPosterInteractionState(sender, "Pressed");

    private void PosterCard_PointerReleased(object sender, PointerRoutedEventArgs e) =>
        SetPosterInteractionState(sender, "Interactive");

    private void PosterCard_PointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        SetPosterInteractionState(sender, "Normal");

    private void PosterCard_GettingFocus(UIElement sender, GettingFocusEventArgs args) =>
        SetPosterInteractionState(sender, "Interactive");

    private void PosterCard_LosingFocus(UIElement sender, LosingFocusEventArgs args) =>
        SetPosterInteractionState(sender, "Normal");

    private void ShowWarning(string message, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(ErrorInfoBar, GetResourceString("Cinematic_PlaybackErrorTitle", "Couldn’t start playback"), message, InfoBarSeverity.Warning, operation: operation);
    }

    private void UpdateResultSummary()
    {
        ResultSummaryChanged?.Invoke(
            this,
            new PosterMediaResultSummaryChangedEventArgs(_totalCount));
        var loadMoreVisibility = _nextCursor is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        LoadMoreButton.Visibility = loadMoreVisibility;
    }

    private void CancelLoad()
    {
        var loadCancellation = _loadCancellation;
        _loadCancellation = null;
        loadCancellation?.Cancel();
        _isLoading = false;
        LoadMoreButton.IsEnabled = true;
    }

    private void StatePresenter_RetryRequested(object? sender, EventArgs e) => _ = LoadAsync(reset: true);

    private string GetResourceString(string key, string fallback)
    {
        try
        {
            var value = _resourceLoader.GetString(key);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch
        {
            return fallback;
        }
    }

    private sealed record PosterLoadRequest(
        MediaLibraryCategory Category,
        Guid? LibraryId,
        MediaLibraryFilterTab Tab,
        IReadOnlyList<string> TagNames,
        string? GenreName,
        string? SearchText,
        MediaLibrarySortField SortField,
        SortDirection SortDirection,
        int Skip,
        bool Reset, string? Cursor);

    private sealed record PosterPageResult(
        IReadOnlyList<PosterMediaCardViewModel> Cards,
        int TotalCount,
        int NextOffset, string? NextCursor = null);

}

public sealed class PosterMediaDetailsRequestedEventArgs(Guid id, MediaDetailKind detailKind, bool isCollection = false) : EventArgs
{
    public Guid Id { get; } = id;
    public MediaDetailKind DetailKind { get; } = detailKind;
    /// <summary>True for any collection card, including audiobook series and shows that have no detail kind of their own.</summary>
    public bool IsCollection { get; } = isCollection;
}

internal sealed class PosterMediaResultSummaryChangedEventArgs(int totalCount) : EventArgs
{
    public int TotalCount { get; } = totalCount;
}

public sealed class PosterMediaCardViewModel : INotifyPropertyChanged
{
    private static readonly ResourceLoader ResourceLoader = new();
    private bool _isFavorite;
    private double _cardWidth = 184;
    private double _posterHeight = 276;

    private PosterMediaCardViewModel() { }

    public Guid Id { get; private init; }
    public string Name { get; private init; } = string.Empty;
    public int? ProductionYear { get; private init; }
    public MediaDetailKind DetailKind { get; private init; }
    public bool IsCollection { get; private init; }
    private bool _isPlayable;
    public bool IsPlayable
    {
        get => _isPlayable;
        set
        {
            if (_isPlayable == value) return;
            _isPlayable = value;
            OnPropertyChanged();
        }
    }
    public MediaLibraryItem? SourceItem { get; private init; }
    public ImageSource? PosterSource { get; private init; }
    public Visibility PosterVisibility => PosterSource is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PlaceholderVisibility => PosterSource is null ? Visibility.Visible : Visibility.Collapsed;
    public string PlaceholderGlyph => IsCollection ? "\uE8B7" : "\uE8B9";
    public Visibility SeriesBadgeVisibility => DetailKind == MediaDetailKind.MovieSeries ? Visibility.Visible : Visibility.Collapsed;
    public string ManagePeopleText => MediaCreditsText.Manage(DetailKind == MediaDetailKind.MusicAlbum ? CreditPresentationKind.Album : CreditPresentationKind.Video);
    public string AlbumCaption { get; private init; } = string.Empty;
    public string AlbumArtist { get; private init; } = string.Empty;
    public Visibility AlbumArtistVisibility => string.IsNullOrWhiteSpace(AlbumArtist) ? Visibility.Collapsed : Visibility.Visible;
    public bool CanDelete { get; private init; } = true;
    public string YearText => DetailKind == MediaDetailKind.MusicAlbum ? AlbumCaption : ProductionYear?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
    public Visibility YearVisibility => string.IsNullOrEmpty(YearText) ? Visibility.Collapsed : Visibility.Visible;
    public string AccessibleName => string.Join(", ", new[] { Name, AlbumArtist, YearText }.Where(text => !string.IsNullOrWhiteSpace(text)));
    public double CardWidth => _cardWidth;
    public double PosterHeight => MediaCardLayout.InsetArtworkHeight(_cardWidth, _posterHeight);
    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value) return;
            _isFavorite = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FavoriteGlyph));
            OnPropertyChanged(nameof(FavoriteActionText));
            OnPropertyChanged(nameof(FavoriteStateText));
        }
    }

    public string FavoriteGlyph => IsFavorite ? "\uE735" : "\uEB51";

    public string FavoriteActionText => IsFavorite
        ? GetResourceString("Cinematic_RemoveFavorite", "Remove from favorites")
        : GetResourceString("Cinematic_AddFavorite", "Add to favorites");

    public string FavoriteStateText => FavoriteActionText;

    public static PosterMediaCardViewModel FromMovie(MediaLibraryItem item) => new()
    {
        Id = item.Id,
        Name = item.Name,
        ProductionYear = item.ProductionYear,
        DetailKind = item.DetailKind == MediaDetailKind.Unknown ? MediaDetailKind.Movie : item.DetailKind,
        IsCollection = item.DetailKind == MediaDetailKind.MovieSeries,
        _isPlayable = item.DetailKind != MediaDetailKind.MovieSeries &&
            !string.IsNullOrWhiteSpace(item.Path) && File.Exists(item.Path),
        SourceItem = item,
        PosterSource = CreateImageSource(item.PosterPath),
        _isFavorite = item.IsFavorite
    };

    /// <summary>
    /// A card of a category tab: collections (series, albums, shows) open their detail page and
    /// play their members; the query only returns collections that have something to play.
    /// </summary>
    /// <remarks>Portrait and square tabs show posters and covers; 16:9 tabs show a frame thumbnail. Neither falls back to the other shape.</remarks>
    public static PosterMediaCardViewModel FromWork(MediaLibraryItem item, bool preferPoster) => new()
    {
        Id = item.Id,
        Name = item.Name,
        ProductionYear = item.ProductionYear,
        DetailKind = item.CollectionKind switch
        {
            MediaCollectionKind.MusicAlbum => MediaDetailKind.MusicAlbum,
            MediaCollectionKind.MovieSeries => MediaDetailKind.MovieSeries,
            MediaCollectionKind.TvSeries => MediaDetailKind.TvSeries,
            MediaCollectionKind.TvSeason => MediaDetailKind.TvSeason,
            _ => item.DetailKind
        },
        IsCollection = item.CollectionKind is not null,
        _isPlayable = item.CollectionKind is not null || !string.IsNullOrWhiteSpace(item.Path) && File.Exists(item.Path),
        SourceItem = item,
        PosterSource = CreateImageSource(preferPoster ? item.PosterPath : item.ThumbnailPath),
        _isFavorite = item.IsFavorite
    };

    public static PosterMediaCardViewModel FromAlbum(MediaCollectionSummary album) => new()
    {
        Id = album.Id, Name = album.Name, ProductionYear = album.ProductionYear,
        DetailKind = MediaDetailKind.MusicAlbum, IsCollection = true,
        IsPlayable = album.ItemCount > 0, CanDelete = album.ItemCount == 0, _isFavorite = album.IsFavorite,
        AlbumArtist = string.Join(" / ", album.Artists),
        PosterSource = CreateImageSource(new[] { album.PosterPath }.Concat(album.ThumbnailPaths).ToArray()),
        AlbumCaption = string.Join(" · ", new[]
        {
            album.ProductionYear?.ToString(CultureInfo.CurrentCulture),
            string.Format(GetResourceString("Album_TrackCount", "{0} tracks"), album.ItemCount)
        }.Where(text => !string.IsNullOrWhiteSpace(text)))
    };

    public static PosterMediaCardViewModel FromTvSeries(MediaCollectionSummary collection) => new()
    {
        Id = collection.Id,
        Name = collection.Name,
        ProductionYear = collection.ProductionYear,
        DetailKind = MediaDetailKind.TvSeries,
        IsCollection = true,
        _isPlayable = collection.ItemCount > 0,
        PosterSource = CreateImageSource(collection.PosterPath),
        _isFavorite = collection.IsFavorite
    };

    public void SetPosterSize(double width, double height)
    {
        _cardWidth = width;
        _posterHeight = height;
        OnPropertyChanged(nameof(CardWidth));
        OnPropertyChanged(nameof(PosterHeight));
    }

    private static ImageSource? CreateImageSource(params string?[] paths)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            try
            {
                return new BitmapImage(new Uri(Path.GetFullPath(path)))
                {
                    DecodePixelWidth = 480
                };
            }
            catch { }
        }
        return null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static string GetResourceString(string key, string fallback)
    {
        try
        {
            var value = ResourceLoader.GetString(key);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch
        {
            return fallback;
        }
    }
}

