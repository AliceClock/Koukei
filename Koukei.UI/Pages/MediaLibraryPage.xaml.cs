using Koukei.Audio;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Controls;
using Koukei.Ffmpeg;
using Koukei.Video;
using Koukei.UI.Dialogs;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace Koukei.UI.Pages;

public sealed class MediaStructureCreatedEventArgs : EventArgs
{
    public MediaStructureCreatedEventArgs(
        Guid structureId,
        MediaCollectionKind kind)
    {
        if (structureId == Guid.Empty)
        {
            throw new ArgumentException(
                "A created structure id must be non-empty.",
                nameof(structureId));
        }

        StructureId = structureId;
        Kind = kind;
    }

    public Guid StructureId { get; }

    public MediaCollectionKind Kind { get; }
}

public sealed class MediaItemDetailsRequestedEventArgs(Guid itemId, MediaLibraryCategory category) : EventArgs
{
    public Guid ItemId { get; } = itemId != Guid.Empty
        ? itemId
        : throw new ArgumentException("A media item id is required.", nameof(itemId));

    public MediaLibraryCategory Category { get; } = category;
}

/// <summary>
/// Media library page.
/// </summary>
public sealed partial class MediaLibraryPage : UserControl, INotifyPropertyChanged
{
    private sealed record PreparedMediaItem(
        MediaLibraryItem Item,
        long FileSize,
        DateTimeOffset? ObservedLastModified,
        string? PreferredAttachmentPath);
    private sealed record PendingFileProbeUpdate(
        MediaItemViewModel Item,
        MediaFileProbeUpdate Update);
    private sealed record StorageImportCandidate(StorageFile File, string FilePath, string FileName);
    private sealed record PathImportCandidate(string FilePath, string FileName);
    private readonly record struct ImportCounts(
        int Added,
        int Skipped,
        int Failed,
        bool Cancelled = false,
        int AutoOrganized = 0,
        int NeedsAttention = 0)
    {
        public ImportCounts Add(ImportCounts other) => new(
            Added + other.Added,
            Skipped + other.Skipped,
            Failed + other.Failed,
            Cancelled || other.Cancelled,
            AutoOrganized + other.AutoOrganized,
            NeedsAttention + other.NeedsAttention);
    }
    private sealed record PropertyDetail(string Label, string Value, bool Wrap = false);
    private sealed record PropertySection(
        string Title,
        string Glyph,
        IReadOnlyList<PropertyDetail> Details);
    private sealed record MediaLibraryFilterFacet(string Name, int Count);

    private enum MediaLibraryShortcutCommand
    {
        SelectAll,
        FocusSearch,
        AddFiles,
        AddFolder,
        Refresh,
        PlaySelected,
        ShowProperties,
        DeleteSelected,
        ClearSelection
    }

    private const uint ThumbnailSize = 320;
    private const double GridItemMinimumWidth = 184;
    private const double GridItemPreferredWidth = 220;
    private const double GridItemMaximumWidth = 240;
    private const double PosterGridItemMinimumWidth = 160;
    private const double PosterGridItemPreferredWidth = 188;
    private const double PosterGridItemMaximumWidth = 192;
    private const double GridItemChromeHeight = 36;
    private const double GridItemScaledTextHeight = 60;
    private const double GridItemHorizontalSpacing = 12;
    private const double GridItemVerticalSpacing = 12;
    private const double GridItemLayoutWidthReduction = 2;
    private const double CategoryCardMinimumWidth = 184;
    private const double CategoryCardPreferredWidth = 220;
    private const double CategoryCardMaximumWidth = 240;
    private const double CategoryCardHeight = 240;
    private const int MediaPageSize = 60;
    private const int FolderImportQueueCapacity = 128;
    private const int MetadataRefreshBatchSize = 8;
    private const int IncrementalLoadTriggerItemCount = 12;
    private static readonly TimeSpan SearchRefreshDelay = TimeSpan.FromMilliseconds(250);

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".3g2", ".3gp", ".asf", ".avi", ".divx", ".f4v", ".flv", ".m2ts",
        ".m4v", ".mkv", ".mov", ".mp4", ".mpeg", ".mpg", ".mts", ".ogv",
        ".rm", ".rmvb", ".ts", ".vob", ".webm", ".wmv"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".aac", ".ac3", ".aif", ".aiff", ".alac", ".amr", ".ape", ".au",
        ".caf", ".dff", ".dsf", ".dts", ".eac3", ".flac", ".m4a", ".mka",
        ".mp3", ".mpc", ".oga", ".ogg", ".opus", ".ra", ".tak", ".tta",
        ".wav", ".weba", ".wma", ".wv"
    };

    private static IReadOnlyList<string> LinkedSubtitleExtensions =>
        VideoSubtitleSidecar.SupportedExtensions;

    private readonly List<MediaItemViewModel> _allItems = [];
    private readonly ObservableCollection<MediaCategoryCardViewModel> _categoryCards = [];
    private readonly HashSet<string> _tagNames = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _metadataRefreshGate = new(1, 1);
    private readonly List<MediaItemViewModel> _selectedItems = [];
    private Queue<MediaItemViewModel> _thumbnailQueue = [];
    private HashSet<Guid> _queuedThumbnailIds = [];
    private static readonly ResourceLoader StaticResourceLoader = new();
    private readonly ResourceLoader _resourceLoader = new();
    private readonly UISettings _uiSettings = new();
    private readonly MediaContentChangeNotifier _contentChangeNotifier;
    private ObservableCollection<MediaItemViewModel> _mediaItems = [];
    private bool _hasMoreMediaItems;
    private bool _hasCompletedInitialLoad;
    private bool _hasLoadedCategorySummaries;
    private bool _isDeletingItems;
    private bool _isAddingToPlaybackQueue;
    private bool _isAddingToSavedPlaylist;
    private bool _isLoading;
    private bool _isLoadingCategorySummaries;
    private bool _isLoadingNextPage;
    private bool _isIncrementalLoadSuspended;
    private bool _isPageActive;
    private bool _isRunningSelectionAction;
    private bool _isRefreshingMetadata;
    private bool _isSelectingAll;
    private bool _isSortDescending = true;
    private bool _isSyncingSelection;
    private bool _isThumbnailWorkerRunning;
    private bool _isTextScaleSubscribed;
    private bool _isSelectionActionBarVisible;
    private bool _isCategoryOverview = true;
    private bool _isNavigationRouteFixed;
    private bool _suppressHeaderSelectionChanged;
    private bool _suppressFacetSelectionChanged;
    private MediaLibraryItemKind _libraryKind = MediaLibraryItemKind.Video;
    private MediaLibraryCategory? _activeCategory;
    private MediaLibraryNavigationRoute? _workspaceRoute;
    private MediaLibraryFilterTab _activeFilterTab = MediaLibraryFilterTab.All;
    private string? _genreName;
    private Guid? _preferredCollectionId;
    private Guid? _preferredSeasonId;
    private long _observedLibraryContentRevision;
    private int _nextMediaItemOffset;
    private string? _nextMediaCursor;
    private string _sortField = "AddedTime";
    private int _totalMediaItemCount;
    private string? _importStatusText;
    private string? _categorySummaryError;
    private string? _loadErrorMessage;
    private UiBreakpoint? _commandBreakpoint;
    private UiBreakpoint _currentBreakpoint = UiBreakpoint.Expanded;
    private CancellationTokenSource? _loadMediaItemsCts;
    private CancellationTokenSource? _categorySummaryCts;
    private CancellationTokenSource? _importCts;
    private CancellationTokenSource? _manualMetadataRefreshCts;
    private CancellationTokenSource? _playbackQueueBuildCts;
    private CancellationTokenSource? _searchRefreshCts;
    private CancellationTokenSource? _filterFacetCts;
    private CancellationTokenSource? _thumbnailGenerationCts;
    private CancellationTokenSource? _initialEntranceMotionCancellation;
    private CancellationTokenSource? _libraryStateMotionCancellation;
    private UIElement? _visibleLibraryStateSurface;
    private long _playbackQueueRequestId;

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler<MediaStructureCreatedEventArgs>? StructureCreated;

    public event EventHandler<MediaItemDetailsRequestedEventArgs>? ItemDetailsRequested;

    public event EventHandler<PosterMediaDetailsRequestedEventArgs>? PosterDetailsRequested;

    public MediaLibraryViewKind ActiveViewKind { get; private set; } =
        MediaLibraryViewKind.Tile;

    public ObservableCollection<MediaItemViewModel> MediaItems
    {
        get => _mediaItems;
        set
        {
            if (_mediaItems == value)
            {
                return;
            }

            _mediaItems = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    public ObservableCollection<MediaCategoryCardViewModel> CategoryCards => _categoryCards;

    public ObservableCollection<MediaLibraryFacetFilterOption> FacetOptions { get; } = [];

    public Visibility HasSelection => _selectedItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility IsEmpty => !_isLoading && MediaItems.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility CategoryOverviewVisibility => _isCategoryOverview
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility CategoryBrowserVisibility => _isCategoryOverview
        ? Visibility.Collapsed
        : Visibility.Visible;

    public Visibility CategoryBackNavigationVisibility =>
        !_isNavigationRouteFixed && !_isCategoryOverview
            ? Visibility.Visible
            : Visibility.Collapsed;

    public MediaLibraryItemKind LibraryKind
    {
        get => _libraryKind;
        set
        {
            var normalizedKind = value == MediaLibraryItemKind.Audio
                ? MediaLibraryItemKind.Audio
                : MediaLibraryItemKind.Video;
            if (_libraryKind == normalizedKind)
            {
                return;
            }

            _libraryKind = normalizedKind;
            _activeCategory = null;
            _isCategoryOverview = true;
            _hasLoadedCategorySummaries = false;
            InitializeCategoryCards();
            UpdateLibraryTitle();
            OnPropertyChanged(nameof(CategoryOverviewVisibility));
            OnPropertyChanged(nameof(CategoryBrowserVisibility));
            OnPropertyChanged(nameof(IsGridView));
            OnPropertyChanged(nameof(IsListView));

            if (_isPageActive)
            {
                ClearSelection();
                _ = RefreshCurrentLibraryViewAsync();
            }
        }
    }

    public Visibility IsGridView => !_isCategoryOverview && ActiveViewKind is
        MediaLibraryViewKind.Album or
        MediaLibraryViewKind.Bookshelf or
        MediaLibraryViewKind.Tile
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility IsListView => !_isCategoryOverview && ActiveViewKind == MediaLibraryViewKind.List
        ? Visibility.Visible
        : Visibility.Collapsed;

    public MediaLibraryPage()
    {
        InitializeComponent();
        RegisterLibraryViews();
        _contentChangeNotifier = App.Services?.GetRequiredService<MediaContentChangeNotifier>() ??
            new MediaContentChangeNotifier();
        DataContext = this;
        InitializeCategoryCards();
        UpdateLibraryTitle();
        UpdateSortState();
        UpdateFacetFilterPresentation(MediaLibraryFilterTab.Tags);
        UpdateTagPickerSummary(_tagNames);
        UpdateSelectionBar();
        MotionHelper.SetVisibleInstant(InitialLoadingOverlay, isVisible: false);
        MotionHelper.SetVisibleInstant(EmptyStatePanel, isVisible: false);
        MotionHelper.SetVisibleInstant(NoResultsPanel, isVisible: false);
        MotionHelper.SetVisibleInstant(InitialErrorPanel, isVisible: false);
        MediaGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(MediaView_PointerPressed), true);
        MediaList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(MediaView_PointerPressed), true);
        PosterLibraryView.DetailsRequested += PosterLibraryView_DetailsRequested;
        PosterLibraryView.ImportRequested += PosterLibraryView_ImportRequested;
        PosterLibraryView.ResultSummaryChanged += PosterLibraryView_ResultSummaryChanged;
        Loaded += MediaLibraryPage_Loaded;
        Unloaded += MediaLibraryPage_Unloaded;
    }

    /// <summary>
    /// Configures the media-library view host for a category route. Movie and TV
    /// destinations default to the poster view unless the caller needs the shared
    /// selectable surface, such as collection editing.
    /// </summary>
    public void ConfigureCategoryNavigationRoute(
        MediaLibraryNavigationRoute route,
        bool allowPosterView = true)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (route.PrimaryCategory is not null)
        {
            _workspaceRoute = route;
            if (!route.OnlyUnclassified && allowPosterView)
            {
                // A category tab lists whole works: one card per film series, show or album.
                ConfigurePosterNavigationRoute(route);
                SetActiveViewKind(MediaLibraryViewKind.Poster);
                LibraryTitleText.Text = MediaWorkspaceCatalog.Text(route.PrimaryCategory);
                PosterLibraryView.Configure(route);
                return;
            }
            _libraryKind = MediaLibraryItemKind.Unknown;
            _activeCategory = null;
            _isNavigationRouteFixed = true;
            _isCategoryOverview = false;
            SetActiveViewKind(MediaLibraryViewKind.Tile);
            LibraryTitleText.Text = MediaWorkspaceCatalog.Text(route.OnlyUnclassified ? "pending" : route.PrimaryCategory);
            OnPropertyChanged(nameof(CategoryOverviewVisibility)); OnPropertyChanged(nameof(CategoryBrowserVisibility));
            OnPropertyChanged(nameof(CategoryBackNavigationVisibility));
            return;
        }
        var viewKind = MediaLibraryViewCatalog.Resolve(
            route.Family,
            route.Category,
            allowPosterView);

        if (viewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album)
        {
            ConfigurePosterNavigationRoute(route);
            SetActiveViewKind(viewKind);
            PosterLibraryView.Configure(route);
            return;
        }

        ConfigureNavigationRoute(route.Family, route.Category);
    }

    /// <summary>
    /// The page's tabs, add and manage commands live in the shell bar above the content card
    /// (<see cref="Controls.LibraryFamilyBar"/>); drop the in-page title and those buttons.
    /// </summary>
    public void UseShellBar()
    {
        RootLayout.TitleContent = null;
        AddMediaButton.Visibility = Visibility.Collapsed;
        ManageMediaButton.Visibility = Visibility.Collapsed;
        var hint = GetResourceString("LibraryBar_EmptyHint", "Use the add button at the top right to choose a folder.");
        EmptyStatePanel.PrimaryAction = null;
        EmptyStatePanel.Description = hint;
        PosterLibraryView.ShellBarEmptyHint = hint;
    }

    public void RequestImport() => _ = ImportMediaAsync(MediaImportWindowStartMode.None);

    public void RequestManage() => ManageMediaButton_Click(this, new RoutedEventArgs());

    public void Deactivate()
    {
        _filterFacetCts?.Cancel();
        PosterLibraryView.Deactivate();
    }

    internal void SetHostResponsiveWidth(double availableWidth)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
        {
            return;
        }

        var commandBreakpoint = ResponsiveLayout.Resolve(availableWidth);
        RootLayout.SetBreakpointOverride(commandBreakpoint);
    }

    private void RegisterLibraryViews()
    {
        LibraryViewHost.RegisterView(MediaLibraryViewKind.Poster, PosterLibraryView);
        LibraryViewHost.RegisterView(MediaLibraryViewKind.Album, PosterLibraryView);
        LibraryViewHost.RegisterView(MediaLibraryViewKind.Bookshelf, ContentRegion);
        LibraryViewHost.RegisterView(MediaLibraryViewKind.Tile, ContentRegion);
        LibraryViewHost.RegisterView(MediaLibraryViewKind.List, ContentRegion);
        LibraryViewHost.ActivateView(ActiveViewKind);
    }

    private void SetActiveViewKind(MediaLibraryViewKind viewKind)
    {
        ActiveViewKind = viewKind;
        LibraryViewHost.ActivateView(viewKind);
        var isPosterView = viewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album;
        if (!isPosterView)
        {
            PosterLibraryView.Deactivate();
        }

        SortYearItem.Visibility = isPosterView
            ? Visibility.Visible
            : Visibility.Collapsed;
        SortRatingItem.Visibility = isPosterView && _workspaceRoute is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        // Category tabs sort works by running time too; the older movie and album browsers don't.
        SortDurationItem.Visibility = isPosterView && _workspaceRoute is null
            ? Visibility.Collapsed
            : Visibility.Visible;
        SortFileSizeItem.Visibility = isPosterView
            ? Visibility.Collapsed
            : Visibility.Visible;
        AutomationProperties.SetAutomationId(
            SearchBox,
            isPosterView ? "CinematicMediaSearchBox" : "LibrarySearchBox");
        AutomationProperties.SetAutomationId(
            SortButton,
            isPosterView ? "CinematicMediaSortButton" : "MediaLibrarySortButton");

        foreach (var item in _allItems)
        {
            item.SetViewKind(viewKind);
        }

        OnPropertyChanged(nameof(ActiveViewKind));
        OnPropertyChanged(nameof(IsGridView));
        OnPropertyChanged(nameof(IsListView));
        UpdateLibraryTitle();
        UpdateSortState();
        UpdateGridItemSize();
    }

    private void ConfigurePosterNavigationRoute(MediaLibraryNavigationRoute route)
    {
        if (route.PrimaryCategory is null &&
            route.Category is not (MediaLibraryCategory.Movie or MediaLibraryCategory.TvEpisode or MediaLibraryCategory.Music))
        {
            throw new ArgumentException(
                "The poster presentation is available only for category tabs and movie, TV and album routes.",
                nameof(route));
        }

        _loadMediaItemsCts?.Cancel();
        _searchRefreshCts?.Cancel();
        ClearSelection();
        _isNavigationRouteFixed = true;
        _preferredCollectionId = null;
        _preferredSeasonId = null;
        _workspaceRoute = route.PrimaryCategory is null ? null : route;
        _libraryKind = route.Family;
        _activeCategory = route.Category;
        _isCategoryOverview = false;
        _hasCompletedInitialLoad = true;
        _loadErrorMessage = null;
        _sortField = "Title";
        _isSortDescending = false;
        ResetFilterState();
        SearchBox.Text = string.Empty;
        OnPropertyChanged(nameof(CategoryOverviewVisibility));
        OnPropertyChanged(nameof(CategoryBrowserVisibility));
        OnPropertyChanged(nameof(CategoryBackNavigationVisibility));
        OnPropertyChanged(nameof(IsGridView));
        OnPropertyChanged(nameof(IsListView));
    }

    private void PosterLibraryView_DetailsRequested(
        object? sender,
        PosterMediaDetailsRequestedEventArgs e)
    {
        PosterDetailsRequested?.Invoke(this, e);
    }

    private void PosterLibraryView_ImportRequested(object? sender, EventArgs e) =>
        _ = ImportMediaAsync(MediaImportWindowStartMode.None);

    private void PosterLibraryView_ResultSummaryChanged(
        object? sender,
        PosterMediaResultSummaryChangedEventArgs e)
    {
        if ((ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album))
        {
            SetMediaStatistics(e.TotalCount);
        }
    }

    /// <summary>
    /// Configures this control as a root-frame destination for one fixed family/category.
    /// </summary>
    public void ConfigureNavigationRoute(
        MediaLibraryItemKind family,
        MediaLibraryCategory? category)
    {
        if (family is not (MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video))
        {
            throw new ArgumentOutOfRangeException(nameof(family));
        }

        if (category is { } concreteCategory &&
            !MediaLibraryCategoryCatalog.BelongsToFamily(concreteCategory, family))
        {
            throw new ArgumentException(
                $"Category '{concreteCategory}' does not belong to the '{family}' family.",
                nameof(category));
        }

        SetActiveViewKind(MediaLibraryViewCatalog.Resolve(
            family,
            category,
            allowPosterView: false));
        _isNavigationRouteFixed = true;
        _preferredCollectionId = null;
        _preferredSeasonId = null;
        LibraryKind = family;
        ShowCategoryBrowser(category);
        OnPropertyChanged(nameof(CategoryBackNavigationVisibility));
    }

    public void ConfigurePreferredCollectionTarget(
        Guid? collectionId,
        Guid? seasonId = null)
    {
        if (collectionId == Guid.Empty)
        {
            throw new ArgumentException(
                "A preferred collection id must be non-empty when supplied.",
                nameof(collectionId));
        }

        if (seasonId == Guid.Empty)
        {
            throw new ArgumentException(
                "A preferred season id must be non-empty when supplied.",
                nameof(seasonId));
        }

        if (seasonId is not null && collectionId is null)
        {
            throw new ArgumentException(
                "A preferred season requires its parent series.",
                nameof(seasonId));
        }

        _preferredCollectionId = collectionId;
        _preferredSeasonId = seasonId;
    }

    private void RootLayout_ResponsiveLayoutChanged(
        object? sender,
        ResponsiveLayoutChangedEventArgs e)
    {
        ApplyResponsiveLayout(RootLayout.ActualWidth, e.Breakpoint);
    }

    private void SearchFieldHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // MaxWidth alone does not expand a right-aligned, auto-sized control.
        // The star-column host supplies a width independent of the search field.
        var width = Math.Min(SearchBox.MaxWidth, Math.Max(0, e.NewSize.Width));
        if (SearchBox.Width != width) SearchBox.Width = width;
    }

    private void ApplyResponsiveLayout(
        double availableWidth,
        UiBreakpoint commandBreakpoint)
    {
        if (_commandBreakpoint != commandBreakpoint)
        {
            _commandBreakpoint = commandBreakpoint;
            var headerCommands = ResponsiveLayout.GetHeaderCommandLayout(commandBreakpoint);
            SortButtonLabel.Visibility = headerCommands.ShowSortLabel
                ? Visibility.Visible
                : Visibility.Collapsed;
            AddMediaButtonLabel.Visibility = headerCommands.ShowImportLabel
                ? Visibility.Visible
                : Visibility.Collapsed;
            ManageMediaButtonLabel.Visibility = commandBreakpoint == UiBreakpoint.Compact
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        var contentBreakpoint = ResponsiveLayout.ResolveMediaContent(availableWidth);
        if (_currentBreakpoint == contentBreakpoint)
        {
            return;
        }

        _currentBreakpoint = contentBreakpoint;

        foreach (var item in _allItems)
        {
            item.SetLayoutBreakpoint(_currentBreakpoint);
        }

        UpdateGridItemSize();
        UpdateCategoryCardSize();
    }

    private void UpdateLibraryTitle()
    {
        if (LibraryTitleText is null)
        {
            return;
        }

        var libraryTitle = _libraryKind == MediaLibraryItemKind.Audio
            ? GetResourceString("LibraryPage_AudioTitle", "Audio library")
            : GetResourceString("LibraryPage_VideoTitle", "Video library");
        LibraryTitleText.Text = !_isCategoryOverview && _activeCategory is { } category
            ? (ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album)
                ? category == MediaLibraryCategory.Music
                    ? GetResourceString("Album_Title", "Albums")
                    : category == MediaLibraryCategory.Movie
                    ? GetResourceString("Cinematic_TitleMovie", "Movies")
                    : GetResourceString("Cinematic_TitleTv", "TV shows")
                : GetCategoryTitle(category)
            : !_isCategoryOverview
                ? GetResourceString("LibraryPage_CategoryAll", "All media")
                : libraryTitle;
        BackToCategoriesText.Text = string.Format(
            GetResourceString("LibraryPage_BackToCategories", "{0} categories"),
            libraryTitle);
        AutomationProperties.SetAutomationId(
            LibraryTitleText,
            (ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album)
                ? "TitleText"
                : _libraryKind == MediaLibraryItemKind.Audio
                ? "PageAudioLibrary"
                : "PageVideoLibrary");
        EmptyStateIcon.Glyph = _libraryKind == MediaLibraryItemKind.Audio
            ? "\uE8D6"
            : "\uE8B2";
    }

    private void InitializeCategoryCards()
    {
        _categoryCards.Clear();
        _categoryCards.Add(new MediaCategoryCardViewModel(
            category: null,
            GetResourceString("LibraryPage_CategoryAll", "All media"),
            _libraryKind == MediaLibraryItemKind.Audio ? "\uE8D6" : "\uE714"));

        foreach (var category in MediaLibraryCategoryCatalog.GetCategories(_libraryKind))
        {
            _categoryCards.Add(new MediaCategoryCardViewModel(
                category,
                GetCategoryTitle(category),
                GetCategoryGlyph(category)));
        }
    }

    private string GetCategoryTitle(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Music => GetResourceString("LibraryPage_CategoryMusic", "Music"),
        MediaLibraryCategory.AudioBook => GetResourceString("LibraryPage_CategoryAudioBook", "Audiobooks"),
        MediaLibraryCategory.RadioEpisode => GetResourceString("LibraryPage_CategoryRadioEpisode", "Radio shows"),
        MediaLibraryCategory.AudioRecording => GetResourceString("LibraryPage_CategoryAudioRecording", "Recordings"),
        MediaLibraryCategory.OtherAudio => GetResourceString("LibraryPage_CategoryOtherAudio", "Other audio"),
        MediaLibraryCategory.Movie => GetResourceString("LibraryPage_CategoryMovie", "Movies"),
        MediaLibraryCategory.TvEpisode => GetResourceString("LibraryPage_CategoryTvEpisode", "TV episodes"),
        MediaLibraryCategory.MusicVideo => GetResourceString("LibraryPage_CategoryMusicVideo", "Music videos"),
        MediaLibraryCategory.VideoRecording => GetResourceString("LibraryPage_CategoryVideoRecording", "Recordings"),
        MediaLibraryCategory.OtherVideo => GetResourceString("LibraryPage_CategoryOtherVideo", "Other video"),
        _ => GetResourceString("LibraryPage_CategoryAll", "All media")
    };

    private static string GetCategoryGlyph(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Music => "\uE8D6",
        MediaLibraryCategory.AudioBook => "\uE82D",
        MediaLibraryCategory.RadioEpisode => "\uE720",
        MediaLibraryCategory.AudioRecording => "\uE8C6",
        MediaLibraryCategory.Movie => "\uE8B2",
        MediaLibraryCategory.TvEpisode => "\uE7F4",
        MediaLibraryCategory.MusicVideo => "\uE8D6",
        MediaLibraryCategory.VideoRecording => "\uE714",
        MediaLibraryCategory.OtherAudio => "\uE8D6",
        _ => "\uE714"
    };

    private async Task LoadCategorySummariesAsync()
    {
        if (App.DataInitializationException is not null || App.Services is null)
        {
            _categorySummaryError = App.DataInitializationException?.Message ??
                GetResourceString("LibraryPage_ServiceUnavailable", "The media library is not available.");
            UpdateCategoryOverviewState();
            return;
        }

        var previousLoad = _categorySummaryCts;
        previousLoad?.Cancel();
        previousLoad?.Dispose();
        var summaryCts = new CancellationTokenSource();
        _categorySummaryCts = summaryCts;

        try
        {
            _isLoadingCategorySummaries = true;
            _categorySummaryError = null;
            UpdateCategoryOverviewState();

            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var summaries = await library.GetCategorySummariesAsync(
                _libraryKind,
                summaryCts.Token);
            summaryCts.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_categorySummaryCts, summaryCts))
            {
                return;
            }

            var summaryByCategory = summaries.ToDictionary(summary => summary.Category);
            foreach (var card in _categoryCards.Where(card => card.Category is not null))
            {
                if (summaryByCategory.TryGetValue(card.Category!.Value, out var summary))
                {
                    card.Update(summary.ItemCount, summary.ThumbnailPaths);
                }
                else
                {
                    card.Update(0, []);
                }
            }

            var totalCount = summaries.Sum(summary => summary.ItemCount);
            var allThumbnailPaths = summaries
                .SelectMany(summary => summary.ThumbnailPaths)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(4)
                .ToArray();
            _categoryCards[0].Update(totalCount, allThumbnailPaths);
            _hasLoadedCategorySummaries = true;
            if (_isCategoryOverview)
            {
                SetMediaStatistics(totalCount);
            }
        }
        catch (OperationCanceledException) when (summaryCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_categorySummaryCts, summaryCts))
            {
                _categorySummaryError = ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_categorySummaryCts, summaryCts))
            {
                _isLoadingCategorySummaries = false;
                UpdateCategoryOverviewState();
            }
        }
    }

    private void UpdateCategoryOverviewState()
    {
        if (CategoryLoadingRing is null)
        {
            return;
        }

        CategoryLoadingRing.IsActive = _isLoadingCategorySummaries;
        CategoryLoadingRing.Visibility = _isLoadingCategorySummaries
            ? Visibility.Visible
            : Visibility.Collapsed;
        CategoryOverviewErrorInfoBar.Message = _categorySummaryError ?? string.Empty;
        Koukei.UI.Controls.InfoBarFeedback.SetConditionOpen(CategoryOverviewErrorInfoBar, _isCategoryOverview && !string.IsNullOrWhiteSpace(_categorySummaryError));
        RefreshButton.IsEnabled = !_isLoading && !_isLoadingCategorySummaries;
    }

    private void ShowCategoryBrowser(MediaLibraryCategory? category)
    {
        _loadMediaItemsCts?.Cancel();
        _searchRefreshCts?.Cancel();
        ClearSelection();
        ClearLoadedMediaItemsForCategoryChange();
        _activeCategory = category;
        _isCategoryOverview = false;
        ResetFilterState();
        _hasCompletedInitialLoad = false;
        _loadErrorMessage = null;
        OnPropertyChanged(nameof(CategoryOverviewVisibility));
        OnPropertyChanged(nameof(CategoryBrowserVisibility));
        OnPropertyChanged(nameof(CategoryBackNavigationVisibility));
        OnPropertyChanged(nameof(IsGridView));
        OnPropertyChanged(nameof(IsListView));
        UpdateLibraryTitle();
        UpdateContentState();
        _ = LoadMediaItemsAsync();
    }

    private void ShowCategoryOverview()
    {
        _loadMediaItemsCts?.Cancel();
        _searchRefreshCts?.Cancel();
        _isLoading = false;
        SetLoadingProgressVisible(isVisible: false);
        SetInitialLoadingIndicator(isVisible: false);
        ClearSelection();
        SearchBox.Text = string.Empty;
        ResetFilterState();
        _activeCategory = null;
        _isCategoryOverview = true;
        OnPropertyChanged(nameof(CategoryOverviewVisibility));
        OnPropertyChanged(nameof(CategoryBrowserVisibility));
        OnPropertyChanged(nameof(CategoryBackNavigationVisibility));
        OnPropertyChanged(nameof(IsGridView));
        OnPropertyChanged(nameof(IsListView));
        UpdateLibraryTitle();
        UpdateContentState();
        _ = RefreshCurrentLibraryViewAsync();
    }

    private void ClearLoadedMediaItemsForCategoryChange()
    {
        ResetThumbnailGeneration();
        foreach (var item in _allItems)
        {
            item.PropertyChanged -= MediaItem_PropertyChanged;
            item.ReleaseThumbnailSource();
        }

        _allItems.Clear();
        ReconcileMediaItems([]);
        _totalMediaItemCount = 0;
        _nextMediaItemOffset = 0;
        _nextMediaCursor = null;
        _hasMoreMediaItems = false;
        UpdateFooterSummary();
    }

    private void CategoryCardButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MediaCategoryCardViewModel card })
        {
            ShowCategoryBrowser(card.Category);
        }
    }

    private void BackToCategoriesButton_Click(object sender, RoutedEventArgs e)
    {
        ShowCategoryOverview();
    }

    private void CategoryGrid_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateCategoryCardSize();
    }

    private void CategoryGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCategoryCardSize(e.NewSize.Width);
    }

    private void UpdateCategoryCardSize(double? availableWidth = null)
    {
        if (CategoryGrid?.ItemsPanelRoot is not ItemsWrapGrid itemsPanel)
        {
            return;
        }

        var width = availableWidth is > 0 and var currentWidth && !double.IsNaN(currentWidth)
            ? currentWidth
            : CategoryGrid.ActualWidth;
        if (width <= 0 || double.IsNaN(width))
        {
            return;
        }

        var metrics = AdaptiveGridLayout.Calculate(
            width,
            preferredItemWidth: CategoryCardPreferredWidth,
            minimumItemWidth: CategoryCardMinimumWidth,
            maximumItemWidth: CategoryCardMaximumWidth,
            minimumSpacing: GridItemHorizontalSpacing);
        itemsPanel.ItemWidth = metrics.SlotWidth;
        itemsPanel.ItemHeight = CategoryCardHeight;
        foreach (var card in _categoryCards)
        {
            card.SetCardWidth(metrics.ItemWidth);
        }
    }

    private void UpdateSortState()
    {
        if (SortButtonLabel is null)
        {
            return;
        }

        SortButtonLabel.Text = _sortField switch
        {
            "Title" => GetResourceString("LibraryPage_SortCurrent_Title", "Title"),
            "Year" => GetResourceString("Cinematic_SortYear.Text", "Year"),
            "Rating" => GetResourceString("LibraryPage_SortCurrent_Rating", "Rating"),
            "Duration" => GetResourceString("LibraryPage_SortCurrent_Duration", "Duration"),
            "FileSize" => GetResourceString("LibraryPage_SortCurrent_FileSize", "File size"),
            _ => GetResourceString("LibraryPage_SortCurrent_AddedTime", "Added")
        };
        SortDirectionIcon.Glyph = _isSortDescending ? "\uE70D" : "\uE70E";
        SortTitleItem.IsChecked = _sortField == "Title";
        SortAddedTimeItem.IsChecked = _sortField == "AddedTime";
        SortYearItem.IsChecked = _sortField == "Year";
        SortRatingItem.IsChecked = _sortField == "Rating";
        SortDurationItem.IsChecked = _sortField == "Duration";
        SortFileSizeItem.IsChecked = _sortField == "FileSize";
        SortAscendingItem.IsChecked = !_isSortDescending;
        SortDescendingItem.IsChecked = _isSortDescending;
    }

    private void ResetFilterState()
    {
        _suppressHeaderSelectionChanged = true;
        _suppressFacetSelectionChanged = true;
        try
        {
            _activeFilterTab = MediaLibraryFilterTab.All;
            UpdateFilterButton();
            _tagNames.Clear();
            _genreName = null;
            HeaderTabs.SelectedItem = AllTab;
            TagPicker.SelectedItems.Clear();
            StylePicker.SelectedItem = null;
            FacetOptions.Clear();
            FacetFilterSurface.Visibility = Visibility.Collapsed;
            Koukei.UI.Controls.InfoBarFeedback.SetConditionOpen(FacetErrorInfoBar, false);
            FacetErrorInfoBar.Visibility = Visibility.Collapsed;
            UpdateTagPickerSummary(_tagNames);
        }
        finally
        {
            _suppressFacetSelectionChanged = false;
            _suppressHeaderSelectionChanged = false;
        }
    }

    private void HeaderTabs_SelectionChanged(
        SelectorBar sender,
        SelectorBarSelectionChangedEventArgs args)
    {
        if (_suppressHeaderSelectionChanged || _isCategoryOverview)
        {
            return;
        }

        var selectedItem = sender.SelectedItem;
        if (selectedItem is null)
        {
            _suppressHeaderSelectionChanged = true;
            try
            {
                sender.SelectedItem = AllTab;
                selectedItem = AllTab;
            }
            finally
            {
                _suppressHeaderSelectionChanged = false;
            }
        }

        var nextTab = ReferenceEquals(selectedItem, AllTab)
            ? MediaLibraryFilterTab.All
            : ReferenceEquals(selectedItem, FavoritesTab)
                ? MediaLibraryFilterTab.Favorites
                : ReferenceEquals(selectedItem, StylesTab)
                    ? MediaLibraryFilterTab.Styles
                    : ReferenceEquals(selectedItem, TagsTab)
                        ? MediaLibraryFilterTab.Tags
                        : _activeFilterTab;
        if (nextTab == _activeFilterTab)
        {
            return;
        }

        _activeFilterTab = nextTab;
        UpdateFilterButton();
        _tagNames.Clear();
        _genreName = null;
        Koukei.UI.Controls.InfoBarFeedback.SetConditionOpen(FacetErrorInfoBar, false);
        FacetErrorInfoBar.Visibility = Visibility.Collapsed;
        FacetFilterSurface.Visibility = IsFacetFilterTab(nextTab)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (IsFacetFilterTab(nextTab))
        {
            ApplyFacetOptions(nextTab, [], [], null);
            _ = LoadFacetOptionsAsync();
        }
        else
        {
            _filterFacetCts?.Cancel();
        }

        RefreshFilteredContent();
    }

    private void FilterMenuItem_Click(object sender, RoutedEventArgs e)
    {
        HeaderTabs.SelectedItem = ReferenceEquals(sender, FilterFavoritesItem) ? FavoritesTab
            : ReferenceEquals(sender, FilterStylesItem) ? StylesTab
            : ReferenceEquals(sender, FilterTagsItem) ? TagsTab
            : AllTab;
    }

    /// <summary>Mirrors the hidden filter tabs on the 筛选 button: its checked item and its label.</summary>
    private void UpdateFilterButton()
    {
        FilterAllItem.IsChecked = _activeFilterTab == MediaLibraryFilterTab.All;
        FilterFavoritesItem.IsChecked = _activeFilterTab == MediaLibraryFilterTab.Favorites;
        FilterStylesItem.IsChecked = _activeFilterTab == MediaLibraryFilterTab.Styles;
        FilterTagsItem.IsChecked = _activeFilterTab == MediaLibraryFilterTab.Tags;
        FilterButtonLabel.Text = _activeFilterTab switch
        {
            MediaLibraryFilterTab.Favorites => FilterFavoritesItem.Text,
            MediaLibraryFilterTab.Styles => FilterStylesItem.Text,
            MediaLibraryFilterTab.Tags => FilterTagsItem.Text,
            _ => GetResourceString("LibraryPage_FilterButtonLabel/Text", "Filter")
        };
    }

    private void StylePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFacetSelectionChanged ||
            _activeFilterTab != MediaLibraryFilterTab.Styles ||
            StylePicker.SelectedItem is not MediaLibraryFacetFilterOption option ||
            string.Equals(_genreName, option.Name, StringComparison.Ordinal))
        {
            return;
        }

        _genreName = option.Name;
        RefreshFilteredContent();
    }

    private void TagPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFacetSelectionChanged ||
            _activeFilterTab != MediaLibraryFilterTab.Tags)
        {
            return;
        }

        _tagNames.Clear();
        foreach (var option in TagPicker.SelectedItems.OfType<MediaLibraryFacetFilterOption>())
        {
            if (!string.IsNullOrWhiteSpace(option.Name))
            {
                _tagNames.Add(option.Name);
            }
        }

        UpdateTagPickerSummary(_tagNames);
        RefreshFilteredContent();
    }

    private void ClearTagsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_tagNames.Count == 0)
        {
            return;
        }

        _suppressFacetSelectionChanged = true;
        try
        {
            TagPicker.SelectedItems.Clear();
            _tagNames.Clear();
            UpdateTagPickerSummary(_tagNames);
        }
        finally
        {
            _suppressFacetSelectionChanged = false;
        }

        RefreshFilteredContent();
    }

    private void RefreshFilteredContent()
    {
        if ((ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album))
        {
            PosterLibraryView.SetFilter(_activeFilterTab, _tagNames, _genreName);
        }
        else if (!_isCategoryOverview)
        {
            _ = LoadMediaItemsAsync();
        }
    }

    private async Task LoadFacetOptionsAsync()
    {
        if (!IsFacetFilterTab(_activeFilterTab) ||
            _isCategoryOverview ||
            App.DataInitializationException is not null ||
            App.Services is null)
        {
            return;
        }

        var previousLoad = _filterFacetCts;
        previousLoad?.Cancel();
        previousLoad?.Dispose();
        var loadCts = new CancellationTokenSource();
        _filterFacetCts = loadCts;
        var requestedTab = _activeFilterTab;
        Koukei.UI.Controls.InfoBarFeedback.SetConditionOpen(FacetErrorInfoBar, false);
        FacetErrorInfoBar.Visibility = Visibility.Collapsed;

        try
        {
            var facets = await QueryFacetOptionsAsync(requestedTab, loadCts.Token);
            loadCts.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_filterFacetCts, loadCts) || requestedTab != _activeFilterTab)
            {
                return;
            }

            ApplyFacetOptions(requestedTab, facets, _tagNames, _genreName);
        }
        catch (OperationCanceledException) when (loadCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_filterFacetCts, loadCts))
            {
                FacetErrorInfoBar.Title = GetResourceString(
                    "Cinematic_LoadErrorTitle",
                    "Couldn’t load the media filters");
                FacetErrorInfoBar.Message = ex.Message;
                FacetErrorInfoBar.Visibility = Visibility.Visible;
                Koukei.UI.Controls.InfoBarFeedback.SetConditionOpen(FacetErrorInfoBar, true);
            }
        }
        finally
        {
            if (ReferenceEquals(_filterFacetCts, loadCts))
            {
                _filterFacetCts = null;
            }

            loadCts.Dispose();
        }
    }

    private async Task<IReadOnlyList<MediaLibraryFilterFacet>> QueryFacetOptionsAsync(
        MediaLibraryFilterTab tab,
        CancellationToken cancellationToken)
    {
        using var scope = App.Services!.CreateScope();
        var searchText = SearchBox.Text?.Trim();
        if ((ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album) &&
            _activeCategory is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.Music)
        {
            var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            var query = new MediaCollectionQuery
            {
                Kind = _activeCategory == MediaLibraryCategory.Music ? MediaCollectionKind.MusicAlbum : MediaCollectionKind.TvSeries,
                SearchText = string.IsNullOrWhiteSpace(searchText) ? null : searchText
            };
            return tab == MediaLibraryFilterTab.Tags
                ? (await collections.GetTagFacetsAsync(query, cancellationToken))
                    .Select(facet => new MediaLibraryFilterFacet(facet.Name, facet.Count))
                    .ToArray()
                : (await collections.GetGenreFacetsAsync(query, cancellationToken))
                    .Select(facet => new MediaLibraryFilterFacet(facet.Name, facet.Count))
                    .ToArray();
        }

        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var mediaQuery = new MediaLibraryQuery
        {
            PrimaryCategory = _workspaceRoute?.OnlyUnclassified == true ? null : _workspaceRoute?.PrimaryCategory,
            Tab = _workspaceRoute?.Tab, OnlyUnclassified = _workspaceRoute?.OnlyUnclassified == true,
            PlayableOnly = _workspaceRoute is not null && ActiveViewKind is not MediaLibraryViewKind.Poster,
            WorksOnly = _workspaceRoute is not null && ActiveViewKind is MediaLibraryViewKind.Poster,
            Kind = _workspaceRoute?.Medium ?? (_libraryKind == MediaLibraryItemKind.Unknown ? null : _libraryKind),
            Category = _activeCategory,
            TopLevelOnly = _workspaceRoute is null && (ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album),
            RelatedVideoScope = _libraryKind == MediaLibraryItemKind.Video
                ? MediaRelatedVideoScope.UnrelatedOnly
                : MediaRelatedVideoScope.All,
            SearchText = string.IsNullOrWhiteSpace(searchText) ? null : searchText
        };
        return tab == MediaLibraryFilterTab.Tags
            ? (await library.GetTagFacetsAsync(mediaQuery, cancellationToken))
                .Select(facet => new MediaLibraryFilterFacet(facet.Name, facet.Count))
                .ToArray()
            : (await library.GetGenreFacetsAsync(mediaQuery, cancellationToken))
                .Select(facet => new MediaLibraryFilterFacet(facet.Name, facet.Count))
                .ToArray();
    }

    private void ApplyFacetOptions(
        MediaLibraryFilterTab tab,
        IReadOnlyList<MediaLibraryFilterFacet> facets,
        IReadOnlyCollection<string> selectedTags,
        string? selectedStyle)
    {
        _suppressFacetSelectionChanged = true;
        try
        {
            UpdateFacetFilterPresentation(tab);
            TagPicker.SelectedItems.Clear();
            StylePicker.SelectedItem = null;
            FacetOptions.Clear();

            if (tab == MediaLibraryFilterTab.Tags)
            {
                foreach (var selectedTag in selectedTags.Where(selectedTag =>
                             !facets.Any(facet => string.Equals(
                                 facet.Name,
                                 selectedTag,
                                 StringComparison.Ordinal))))
                {
                    FacetOptions.Add(CreateFacetOption(selectedTag, 0));
                }

                foreach (var facet in facets)
                {
                    FacetOptions.Add(CreateFacetOption(facet.Name, facet.Count));
                }

                foreach (var option in FacetOptions.Where(option =>
                             option.Name is not null && selectedTags.Contains(option.Name)))
                {
                    TagPicker.SelectedItems.Add(option);
                }

                UpdateTagPickerSummary(selectedTags);
                return;
            }

            FacetOptions.Add(new MediaLibraryFacetFilterOption(
                null,
                GetResourceString("Cinematic_AllStyles", "All styles")));
            if (!string.IsNullOrWhiteSpace(selectedStyle) &&
                !facets.Any(facet => string.Equals(facet.Name, selectedStyle, StringComparison.Ordinal)))
            {
                FacetOptions.Add(CreateFacetOption(selectedStyle, 0));
            }

            foreach (var facet in facets)
            {
                FacetOptions.Add(CreateFacetOption(facet.Name, facet.Count));
            }

            StylePicker.SelectedItem = FacetOptions.First(option =>
                string.Equals(option.Name, selectedStyle, StringComparison.Ordinal));
        }
        finally
        {
            _suppressFacetSelectionChanged = false;
        }
    }

    private MediaLibraryFacetFilterOption CreateFacetOption(string name, int count) => new(
        name,
        string.Format(
            CultureInfo.CurrentCulture,
            GetResourceString("Cinematic_FacetOptionFormat", "{0} ({1:N0})"),
            name,
            count));

    private void UpdateFacetFilterPresentation(MediaLibraryFilterTab tab)
    {
        var isTagFilter = tab == MediaLibraryFilterTab.Tags;
        TagPickerButton.Visibility = isTagFilter ? Visibility.Visible : Visibility.Collapsed;
        StylePicker.Visibility = isTagFilter ? Visibility.Collapsed : Visibility.Visible;
        FacetFilterIcon.Glyph = isTagFilter ? "\uE8EC" : "\uE790";
        FacetFilterTitle.Text = GetResourceString(
            isTagFilter ? "Cinematic_TagFilterTitle/Text" : "Cinematic_StyleFilterTitle/Text",
            isTagFilter ? "Filter by tag" : "Filter by style");
        FacetFilterDescription.Text = GetResourceString(
            isTagFilter ? "Cinematic_TagFilterDescription/Text" : "Cinematic_StyleFilterDescription/Text",
            isTagFilter
                ? "Choose one or more tags. Media matching any selected tag is shown."
                : "Choose one style to narrow the current view.");
        if (isTagFilter)
        {
            UpdateTagPickerSummary(_tagNames);
        }
        else
        {
            var pickerName = GetResourceString("Cinematic_StylePickerName", "Style filter");
            AutomationProperties.SetName(StylePicker, pickerName);
            ToolTipService.SetToolTip(StylePicker, pickerName);
        }
    }

    private void UpdateTagPickerSummary(IReadOnlyCollection<string> selectedTags)
    {
        var summary = selectedTags.Count switch
        {
            0 => GetResourceString("Cinematic_AllTags", "All tags"),
            1 => selectedTags.First(),
            _ => string.Format(
                CultureInfo.CurrentCulture,
                GetResourceString("Cinematic_SelectedTagsFormat", "{0:N0} tags selected"),
                selectedTags.Count)
        };
        TagPickerSummary.Text = summary;
        AutomationProperties.SetName(TagPickerButton, summary);
        ToolTipService.SetToolTip(TagPickerButton, summary);
        ClearTagsButton.IsEnabled = selectedTags.Count > 0;
    }

    private static bool IsFacetFilterTab(MediaLibraryFilterTab tab) =>
        tab is MediaLibraryFilterTab.Tags or MediaLibraryFilterTab.Styles;

    private void ManageMediaButton_Click(object sender, RoutedEventArgs e) =>
        MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(
            family: _libraryKind == MediaLibraryItemKind.Unknown ? null : _libraryKind,
            category: _activeCategory,
            preferredCollectionId: _preferredCollectionId,
            preferredSeasonId: _preferredSeasonId));

    private void ResumeCachedMediaPage()
    {
        if (_importCts is not null)
        {
            _isLoading = true;
            _isLoadingNextPage = false;
            ShowImportStatus(
                _importStatusText ??
                GetResourceString("Common_PageStatus_Working", "Working..."));
            SetInitialLoadingIndicator(isVisible: false);
            SetLoadingProgressVisible(isVisible: true);
            UpdateContentState();
            return;
        }

        var previousLoad = _loadMediaItemsCts;
        previousLoad?.Cancel();
        previousLoad?.Dispose();
        _loadMediaItemsCts = new CancellationTokenSource();
        _isLoading = false;
        _isLoadingNextPage = false;
        SetLoadingProgressVisible(isVisible: false);
        SetInitialLoadingIndicator(isVisible: false);
        UpdateContentState();
        DispatcherQueue.TryEnqueue(
            DispatcherQueuePriority.Low,
            QueueVisibleThumbnailGeneration);
    }

    private void MediaLibraryPage_Loaded(object sender, RoutedEventArgs e)
    {
        if ((ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album))
        {
            return;
        }

        if (!_isTextScaleSubscribed)
        {
            _uiSettings.TextScaleFactorChanged += UiSettings_TextScaleFactorChanged;
            _isTextScaleSubscribed = true;
        }

        if (!_isPageActive)
        {
            _isPageActive = true;
            var hasStaleCachedContent = _observedLibraryContentRevision <
                _contentChangeNotifier.Revision;
            if (_isCategoryOverview)
            {
                UpdateContentState();
                if ((hasStaleCachedContent || !_hasLoadedCategorySummaries) &&
                    !_isLoadingCategorySummaries)
                {
                    _ = RefreshCurrentLibraryViewAsync();
                }
                else
                {
                    UpdateCategoryOverviewState();
                    var totalCount = _categoryCards.FirstOrDefault()?.ItemCount ?? 0;
                    SetMediaStatistics(totalCount);
                }
            }
            else if (hasStaleCachedContent && _importCts is null)
            {
                _ = RefreshCurrentLibraryViewAsync();
            }
            else if (_importCts is not null || _hasCompletedInitialLoad)
            {
                ResumeCachedMediaPage();
            }
            else if (!_isLoading)
            {
                QueueInitialMediaLoad();
            }
        }

        if (App.DataInitializationException is { } exception)
        {
            if (_isCategoryOverview)
            {
                _categorySummaryError = exception.Message;
                UpdateCategoryOverviewState();
            }
            else
            {
                _loadErrorMessage = exception.Message;
            }
            UpdateContentState();
        }

        if (!_isLoading && !_isCategoryOverview)
        {
            UpdateLoadStatus();
        }

    }

    private async Task LoadMediaItemsAsync()
    {
        if (App.DataInitializationException is not null || App.Services is null)
        {
            _loadErrorMessage = App.DataInitializationException?.Message ??
                GetResourceString("LibraryPage_ServiceUnavailable", "The media library is not available.");
            UpdateContentState();
            FooterStatusBar.ShowBusy(
                GetResourceString("Common_PageStatus_LoadFailed", "Failed to load"));
            return;
        }

        var previousLoad = _loadMediaItemsCts;
        previousLoad?.Cancel();
        previousLoad?.Dispose();
        var previousEntrance = _initialEntranceMotionCancellation;
        _initialEntranceMotionCancellation = null;
        previousEntrance?.Cancel();
        previousEntrance?.Dispose();
        ResetThumbnailGeneration();

        var loadCts = new CancellationTokenSource();
        _loadMediaItemsCts = loadCts;
        var hadExistingItems = _allItems.Count > 0;

        try
        {
            _isLoading = true;
            _loadErrorMessage = null;
            _isIncrementalLoadSuspended = false;
            if (_importCts is null)
            {
                FooterStatusBar.ShowBusy(
                    GetResourceString(
                        hadExistingItems
                            ? "Common_PageStatus_Refreshing"
                            : "Common_PageStatus_Loading",
                        hadExistingItems ? "Refreshing..." : "Loading..."));
            }
            SetInitialLoadingIndicator(isVisible: !hadExistingItems && _isPageActive);
            _isLoadingNextPage = false;
            SetLoadingProgressVisible(hadExistingItems && _isPageActive);
            UpdateContentState();

            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var page = await library.SearchAsync(CreateMediaLibraryQuery(skip: 0), loadCts.Token);
            var preparedItems = await PrepareMediaItemsAsync(page.Items, loadCts.Token);
            await PersistDiscoveredLinkedFilesAsync(files, preparedItems, loadCts.Token);
            loadCts.Token.ThrowIfCancellationRequested();

            if (!ReferenceEquals(_loadMediaItemsCts, loadCts) ||
                (!_isPageActive && _importCts is null))
            {
                return;
            }

            var loadedItems = preparedItems
                .Select(item => CreateMediaItemViewModel(
                    item.Item,
                    item.FileSize,
                    item.ObservedLastModified,
                    item.PreferredAttachmentPath))
                .ToList();
            var selectedIds = _selectedItems.Select(item => item.Id).ToHashSet();
            var existingItemsById = _allItems.ToDictionary(item => item.Id);
            var reusedItemIds = new HashSet<Guid>();
            for (var index = 0; index < loadedItems.Count; index++)
            {
                var loadedItem = loadedItems[index];
                if (!existingItemsById.TryGetValue(loadedItem.Id, out var existingItem))
                {
                    continue;
                }

                existingItem.ApplySnapshot(loadedItem);
                loadedItems[index] = existingItem;
                reusedItemIds.Add(existingItem.Id);
            }

            foreach (var item in _allItems)
            {
                item.PropertyChanged -= MediaItem_PropertyChanged;
                if (!reusedItemIds.Contains(item.Id))
                {
                    item.ReleaseThumbnailSource();
                }
            }

            _allItems.Clear();
            _selectedItems.Clear();
            foreach (var item in loadedItems)
            {
                item.SetLayoutBreakpoint(_currentBreakpoint);
                RegisterMediaItem(item);
                item.IsSelected = selectedIds.Contains(item.Id);
                if (item.IsSelected)
                {
                    _selectedItems.Add(item);
                }
            }

            loadedItems.Sort(CompareMediaItems);
            ReconcileMediaItems(loadedItems);
            App.Services
                .GetRequiredService<PlaybackCoordinator>()
                .SynchronizeQueueItems(
                    loadedItems.Select(CreatePlaybackQueueEntry).ToArray());
            RestoreSelectionToActiveView();
            OnPropertyChanged(nameof(HasSelection));
            UpdateSelectionBar();

            _totalMediaItemCount = page.TotalCount;
            _nextMediaItemOffset = page.Items.Count;
            _nextMediaCursor = page.NextCursor;
            _hasMoreMediaItems = page.NextCursor is not null;
            _hasCompletedInitialLoad = true;
            _ = PopulateMediaMetadataSafelyAsync(loadedItems, loadCts);
            UpdateLoadStatus();
            DispatcherQueue.TryEnqueue(
                DispatcherQueuePriority.Low,
                QueueVisibleThumbnailGeneration);
        }
        catch (OperationCanceledException)
        {
            // A newer load request superseded this one.
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_loadMediaItemsCts, loadCts))
            {
                _loadErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_loadMediaItemsCts, loadCts))
            {
                if (_importCts is null)
                {
                    _isLoading = false;
                }

                SetInitialLoadingIndicator(isVisible: false);
                if (_importCts is null && !_isLoadingNextPage)
                {
                    SetLoadingProgressVisible(isVisible: false);
                }

                OnPropertyChanged(nameof(IsEmpty));
                UpdateContentState();
                if (_importCts is null &&
                    !string.IsNullOrWhiteSpace(_loadErrorMessage) &&
                    MediaItems.Count == 0)
                {
                    FooterStatusBar.ShowBusy(
                        GetResourceString("Common_PageStatus_LoadFailed", "Failed to load"));
                }
                else if (_importCts is null)
                {
                    FooterStatusBar.ClearOverride();
                }

                if (!hadExistingItems &&
                    MediaItems.Count > 0 &&
                    string.IsNullOrWhiteSpace(_loadErrorMessage))
                {
                    var entranceCancellation = new CancellationTokenSource();
                    var entranceToken = entranceCancellation.Token;
                    _initialEntranceMotionCancellation = entranceCancellation;
                    _ = DispatcherQueue.TryEnqueue(
                        DispatcherQueuePriority.Low,
                        () =>
                        {
                            if (!_isPageActive ||
                                !ReferenceEquals(
                                    _initialEntranceMotionCancellation,
                                    entranceCancellation))
                            {
                                return;
                            }

                            _ = MotionHelper.AnimateVisibleItemsEntranceAsync(
                                GetActiveView(),
                                cancellationToken: entranceToken);
                        });
                }
            }
        }
    }

    private void QueueInitialMediaLoad()
    {
        if (DispatcherQueue.TryEnqueue(
                DispatcherQueuePriority.Low,
                () =>
                {
                    if (_isPageActive && !_hasCompletedInitialLoad && !_isLoading)
                    {
                        _ = LoadMediaItemsAsync();
                    }
                }))
        {
            return;
        }

        _ = LoadMediaItemsAsync();
    }

    private void MediaLibraryPage_Unloaded(object sender, RoutedEventArgs e)
    {
        PosterLibraryView.Deactivate();
        _isPageActive = false;
        if (_isTextScaleSubscribed)
        {
            _uiSettings.TextScaleFactorChanged -= UiSettings_TextScaleFactorChanged;
            _isTextScaleSubscribed = false;
        }
        if (_importCts is null)
        {
            _loadMediaItemsCts?.Cancel();
            _isLoading = false;
        }

        _categorySummaryCts?.Cancel();
        _filterFacetCts?.Cancel();
        _isLoadingCategorySummaries = false;

        _isLoadingNextPage = false;
        _manualMetadataRefreshCts?.Cancel();
        _playbackQueueBuildCts?.Cancel();
        _searchRefreshCts?.Cancel();
        ResetThumbnailGeneration();

        var entranceCancellation = _initialEntranceMotionCancellation;
        _initialEntranceMotionCancellation = null;
        entranceCancellation?.Cancel();
        entranceCancellation?.Dispose();
        _libraryStateMotionCancellation?.Cancel();
        _libraryStateMotionCancellation?.Dispose();
        _libraryStateMotionCancellation = null;
        SetLoadingProgressVisible(isVisible: false);
        SetInitialLoadingIndicator(isVisible: false);
    }

    private void SetInitialLoadingIndicator(bool isVisible)
    {
        InitialLoadingRing.IsActive = isVisible;
    }

    private void UpdateContentState()
    {
        if (EmptyStatePanel is null || SearchBox is null)
        {
            return;
        }

        var hasItems = MediaItems.Count > 0;
        var hasSearch = !string.IsNullOrWhiteSpace(SearchBox.Text);
        var isInitialLoading = _isLoading && !hasItems;
        var isInitialError = !_isLoading && !hasItems && !string.IsNullOrWhiteSpace(_loadErrorMessage);

        UIElement? targetStateSurface = _isCategoryOverview
            ? null
            : isInitialLoading
                ? InitialLoadingOverlay
                : isInitialError
                    ? InitialErrorPanel
                    : !hasItems && !hasSearch
                        ? EmptyStatePanel
                        : !hasItems && hasSearch
                            ? NoResultsPanel
                            : null;
        SetLibraryStateSurface(targetStateSurface, animate: _isPageActive);
        InitialErrorPanel.Title = GetResourceString(
            "LibraryPage_FailedToLoadDialog_Title",
            "Failed to load library");
        InitialErrorPanel.Description = _loadErrorMessage ?? string.Empty;

        var showRefreshError = !_isLoading && hasItems && !string.IsNullOrWhiteSpace(_loadErrorMessage);
        RefreshErrorInfoBar.Title = GetResourceString(
            "LibraryPage_RefreshFailed",
            "Could not refresh the library");
        RefreshErrorInfoBar.Message = _loadErrorMessage ?? string.Empty;
        SetInfoBarOpen(
            RefreshErrorInfoBar,
            !_isCategoryOverview && showRefreshError);
        RefreshButton.IsEnabled = !_isLoading && !_isLoadingCategorySummaries;
        SearchBox.IsEnabled = !isInitialLoading;
        SortButton.IsEnabled = !isInitialLoading;
    }

    private void SetLoadingProgressVisible(bool isVisible)
    {
        _ = isVisible
            ? MotionHelper.ShowAsync(
                LoadingProgress,
                MotionPreset.Fast,
                MotionDirection.None,
                distance: 0)
            : MotionHelper.HideAsync(
                LoadingProgress,
                MotionPreset.Fast,
                MotionDirection.None,
                distance: 0);
    }

    private static void SetInfoBarOpen(InfoBar infoBar, bool isOpen) =>
        Koukei.UI.Controls.InfoBarFeedback.SetConditionOpen(infoBar, isOpen);

    private void InfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        sender.Visibility = Visibility.Collapsed;
    }

    private void ShowImportStatus(string text)
    {
        _importStatusText = text;
        FooterStatusBar.ShowBusy(text);
        ImportStatusTextBlock.Text = text;
        ImportProgressRing.IsActive = true;
        SetInfoBarOpen(ImportInfoBar, isOpen: true);
        AddMediaButton.IsEnabled = false;
    }

    private void HideImportStatus()
    {
        _importStatusText = null;
        ImportProgressRing.IsActive = false;
        SetInfoBarOpen(ImportInfoBar, isOpen: false);
        AddMediaButton.IsEnabled = true;
    }

    private void SetLibraryStateSurface(UIElement? target, bool animate)
    {
        if (ReferenceEquals(_visibleLibraryStateSurface, target))
        {
            return;
        }

        var previous = _visibleLibraryStateSurface;
        _visibleLibraryStateSurface = target;
        _libraryStateMotionCancellation?.Cancel();
        _libraryStateMotionCancellation?.Dispose();
        _libraryStateMotionCancellation = new CancellationTokenSource();

        if (!animate || !_isPageActive || !MotionHelper.AnimationsEnabled)
        {
            MotionHelper.SetVisibleInstant(
                InitialLoadingOverlay,
                ReferenceEquals(target, InitialLoadingOverlay));
            MotionHelper.SetVisibleInstant(
                EmptyStatePanel,
                ReferenceEquals(target, EmptyStatePanel));
            MotionHelper.SetVisibleInstant(
                NoResultsPanel,
                ReferenceEquals(target, NoResultsPanel));
            MotionHelper.SetVisibleInstant(
                InitialErrorPanel,
                ReferenceEquals(target, InitialErrorPanel));
            return;
        }

        _ = MotionHelper.CrossFadeAsync(
            previous,
            target,
            MotionPreset.Standard,
            MotionDirection.Down,
            _libraryStateMotionCancellation.Token);
    }

    private async Task LoadNextMediaPageAsync(
        CancellationTokenSource loadCts,
        bool isInitialLoad = false,
        bool suppressFeedback = false)
    {
        if (!ReferenceEquals(_loadMediaItemsCts, loadCts) ||
            loadCts.IsCancellationRequested ||
            _isLoadingNextPage ||
            !_hasMoreMediaItems ||
            !_isPageActive ||
            App.Services is null)
        {
            return;
        }

        _isLoadingNextPage = true;
        if (!suppressFeedback)
        {
            SetLoadingProgressVisible(isVisible: true);
        }
        try
        {
            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var page = await library.SearchAsync(
                CreateMediaLibraryQuery(_nextMediaItemOffset),
                loadCts.Token);
            var preparedItems = await PrepareMediaItemsAsync(page.Items, loadCts.Token);
            await PersistDiscoveredLinkedFilesAsync(files, preparedItems, loadCts.Token);

            loadCts.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_loadMediaItemsCts, loadCts) || !_isPageActive)
            {
                return;
            }

            var loadedItems = preparedItems
                .Select(item => CreateMediaItemViewModel(
                    item.Item,
                    item.FileSize,
                    item.ObservedLastModified,
                    item.PreferredAttachmentPath))
                .ToList();
            await AppendLoadedMediaItemsAsync(loadedItems, loadCts.Token);
            _ = PopulateMediaMetadataSafelyAsync(loadedItems, loadCts);

            _totalMediaItemCount = page.TotalCount;
            _nextMediaItemOffset += page.Items.Count;
            _nextMediaCursor = page.NextCursor;
            _hasMoreMediaItems = page.NextCursor is not null;
            _isIncrementalLoadSuspended = false;
            if (isInitialLoad)
            {
                _hasCompletedInitialLoad = true;
            }

            UpdateContentState();
            if (!suppressFeedback)
            {
                UpdateLoadStatus();
            }
        }
        finally
        {
            if (ReferenceEquals(_loadMediaItemsCts, loadCts))
            {
                _isLoadingNextPage = false;
                if (!suppressFeedback)
                {
                    SetLoadingProgressVisible(isVisible: false);
                }

                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    private async Task PopulateMediaMetadataSafelyAsync(
        IReadOnlyList<MediaItemViewModel> items,
        CancellationTokenSource loadCts)
    {
        try
        {
            await RefreshMediaMetadataAsync(
                items,
                forceRefresh: false,
                loadCts.Token);

            if (_sortField == "Title" &&
                ReferenceEquals(_loadMediaItemsCts, loadCts) &&
                !loadCts.IsCancellationRequested &&
                _isPageActive)
            {
                RefreshMediaList();
            }
        }
        catch (OperationCanceledException) when (loadCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to populate media metadata: {ex.Message}");
        }
    }

    private async Task<ImportCounts> RefreshMediaMetadataAsync(
        IReadOnlyList<MediaItemViewModel> items,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        await _metadataRefreshGate.WaitAsync(cancellationToken);
        try
        {
            var pendingUpdates = new List<PendingFileProbeUpdate>(MetadataRefreshBatchSize);
            using var probeScope = App.Services.CreateScope();
            var fileBus = probeScope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var updatedCount = 0;
            var failedCount = 0;
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!forceRefresh && !NeedsMetadataRefresh(item))
                {
                    continue;
                }

                try
                {
                    var fileId = item.MediaFileId ?? throw new InvalidOperationException("The media item has no file identity to probe.");
                    var confirmation = await fileBus.ReadProbeConfirmationAsync(fileId, item.Id, cancellationToken: cancellationToken);
                    var mediaInfo = await TryGetVideoMediaInfoAsync(item.FilePath, cancellationToken)
                        ?? throw new InvalidDataException(
                            $"FFmpeg could not read media information from '{item.FilePath}'.");
                    var audioMetadata = item.Kind == MediaLibraryItemKind.Audio
                        ? await TryGetAudioMetadataAsync(item.FilePath, cancellationToken)
                        : null;
                    cancellationToken.ThrowIfCancellationRequested();
                    pendingUpdates.Add(new PendingFileProbeUpdate(
                        item,
                        CreateMediaFileProbeUpdate(item, mediaInfo, audioMetadata, confirmation)));

                    if (pendingUpdates.Count >= MetadataRefreshBatchSize)
                    {
                        var persistCounts = await TryPersistMetadataUpdatesAsync(
                            pendingUpdates,
                            cancellationToken);
                        updatedCount += persistCounts.Added;
                        failedCount += persistCounts.Failed;
                        pendingUpdates.Clear();
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to refresh metadata for '{item.FilePath}': {ex.Message}");
                    failedCount++;
                }
            }

            if (pendingUpdates.Count > 0)
            {
                var persistCounts = await TryPersistMetadataUpdatesAsync(
                    pendingUpdates,
                    cancellationToken);
                updatedCount += persistCounts.Added;
                failedCount += persistCounts.Failed;
            }

            return new ImportCounts(updatedCount, Skipped: 0, Failed: failedCount);
        }
        finally
        {
            _metadataRefreshGate.Release();
        }
    }

    private static MediaFileProbeUpdate CreateMediaFileProbeUpdate(
        MediaItemViewModel item,
        VideoMediaInfo mediaInfo,
        AudioFileMetadata? audioMetadata,
        ProbeTargetConfirmation confirmation)
    {
        return new MediaFileProbeUpdate
        {
            OriginalConfirmation = confirmation,
            MediaItemId = item.Id,
            ProbeResult = new MediaFileProbeResult
            {
                Path = item.FilePath,
                Extension = item.Extension,
                ContainerFormat = audioMetadata?.FormatName ?? mediaInfo.ContainerFormat,
                FileSize = mediaInfo.FileSize,
                LastModified = TryGetLastModified(item.FilePath),
                Duration = audioMetadata?.Duration ?? mediaInfo.Duration,
                Width = mediaInfo.Video?.Width,
                Height = mediaInfo.Video?.Height,
                Streams = CreateImportedStreams(mediaInfo, audioMetadata)
            }
        };
    }

    private static async Task<int> PersistMetadataUpdatesAsync(
        IReadOnlyList<PendingFileProbeUpdate> pendingUpdates,
        CancellationToken cancellationToken)
    {
        if (pendingUpdates.Count == 0 || App.Services is null)
        {
            return 0;
        }

        using var scope = App.Services.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        await files.RefreshFileFactsAsync(
            pendingUpdates.Select(pending => pending.Update).ToList(),
            cancellationToken);
        var refreshedAt = DateTimeOffset.UtcNow;
        foreach (var pending in pendingUpdates)
        {
            pending.Item.ApplyPersistedFileFacts(pending.Update.ProbeResult, refreshedAt);
        }

        return pendingUpdates.Count;
    }

    private static async Task<ImportCounts> TryPersistMetadataUpdatesAsync(
        IReadOnlyList<PendingFileProbeUpdate> pendingUpdates,
        CancellationToken cancellationToken)
    {
        try
        {
            var updatedCount = await PersistMetadataUpdatesAsync(
                pendingUpdates,
                cancellationToken);
            return new ImportCounts(updatedCount, Skipped: 0, Failed: 0);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to persist metadata refresh batch: {ex.Message}");
            return new ImportCounts(Added: 0, Skipped: 0, Failed: pendingUpdates.Count);
        }
    }

    private static Task<IReadOnlyList<PreparedMediaItem>> PrepareMediaItemsAsync(
        IReadOnlyList<MediaLibraryItem> items,
        CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<PreparedMediaItem>>(() =>
        {
            var preparedItems = new List<PreparedMediaItem>(items.Count);
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var observedLastModified = TryGetLastModified(item.Path);
                var preferredAttachmentPath = MediaAttachmentSelector.FindPreferredPath(
                        item.Attachments,
                        item.Kind) ??
                    FindMatchingAttachmentPath(item.Path, item.Kind);
                preparedItems.Add(new PreparedMediaItem(
                    item,
                    item.FileSize is >= 0 ? item.FileSize.Value : TryGetFileSize(item.Path),
                    observedLastModified,
                    preferredAttachmentPath));
            }

            return preparedItems;
        }, cancellationToken);
    }

    private static async Task PersistDiscoveredLinkedFilesAsync(
        IMediaFileBus files,
        IReadOnlyList<PreparedMediaItem> preparedItems,
        CancellationToken cancellationToken)
    {
        foreach (var preparedItem in preparedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (preparedItem.Item.Attachments.Count > 0 ||
                string.IsNullOrWhiteSpace(preparedItem.PreferredAttachmentPath))
            {
                continue;
            }

            try
            {
                var original = await files.ReadFileRegistrationConfirmationAsync(
                    preparedItem.Item.Id,
                    preparedItem.Item.Revision,
                    preparedItem.PreferredAttachmentPath,
                    Path.GetExtension(preparedItem.PreferredAttachmentPath).Equals(".lrc", StringComparison.OrdinalIgnoreCase)
                        ? Koukei.Application.Models.MediaFileRole.Lyrics
                        : Koukei.Application.Models.MediaFileRole.Subtitle,
                    parentFileId: preparedItem.Item.MediaFileId,
                    cancellationToken: cancellationToken);
                await files.RegisterFileAsync(original, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"Failed to persist linked file for '{preparedItem.Item.Path}': {ex.Message}");
            }
        }
    }

    private static bool NeedsMetadataRefresh(MediaItemViewModel item)
    {
        if (item.ObservedLastModified is null)
        {
            return false;
        }

        if (item.FileProbedAt is null || item.LastModified is null)
        {
            return true;
        }

        var expectedStreamKind = item.Kind switch
        {
            MediaLibraryItemKind.Video => MediaLibraryStreamKind.Video,
            MediaLibraryItemKind.Audio => MediaLibraryStreamKind.Audio,
            _ => MediaLibraryStreamKind.Unknown
        };
        if (expectedStreamKind != MediaLibraryStreamKind.Unknown &&
            !item.Streams.Any(stream =>
                stream.Kind == expectedStreamKind &&
                !string.IsNullOrWhiteSpace(stream.Codec)))
        {
            return true;
        }

        return Math.Abs(
            (item.ObservedLastModified.Value - item.LastModified.Value).TotalSeconds) > 1;
    }

    private MediaLibraryQuery CreateMediaLibraryQuery(int skip)
    {
        var keyword = SearchBox?.Text?.Trim();
        return new MediaLibraryQuery
        {
            PrimaryCategory = _workspaceRoute?.OnlyUnclassified == true ? null : _workspaceRoute?.PrimaryCategory,
            Tab = _workspaceRoute?.Tab, OnlyUnclassified = _workspaceRoute?.OnlyUnclassified == true, PlayableOnly = _workspaceRoute is not null,
            SearchText = !string.IsNullOrWhiteSpace(keyword) ? keyword : null,
            Kind = _workspaceRoute?.Medium ?? (_libraryKind is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video ? _libraryKind : null),
            Category = _activeCategory,
            OnlyFavorite = _activeFilterTab == MediaLibraryFilterTab.Favorites,
            GenreName = _genreName,
            TagNames = _tagNames.Order(StringComparer.CurrentCultureIgnoreCase).ToArray(),
            RelatedVideoScope = _libraryKind == MediaLibraryItemKind.Video
                ? MediaRelatedVideoScope.UnrelatedOnly
                : MediaRelatedVideoScope.All,
            Cursor = skip == 0 ? null : _nextMediaCursor,
            Take = MediaPageSize,
            SortField = _sortField switch
            {
                "Title" => MediaLibrarySortField.Name,
                _ => MediaLibrarySortField.DateCreated
            },
            SortDirection = _isSortDescending
                ? SortDirection.Descending
                : SortDirection.Ascending
        };
    }

    private void ResetThumbnailGeneration()
    {
        _thumbnailGenerationCts?.Cancel();
        _thumbnailGenerationCts = null;
        _thumbnailQueue = [];
        _queuedThumbnailIds = [];
        _isThumbnailWorkerRunning = false;
    }

    private void PauseMediaBackgroundWorkForImport()
    {
        _loadMediaItemsCts?.Cancel();
        ResetThumbnailGeneration();
        SetInitialLoadingIndicator(isVisible: false);
    }

    private bool ShouldResumeMediaBackgroundWorkAfterImport()
    {
        return _isPageActive && !_isCategoryOverview &&
            (_loadMediaItemsCts?.IsCancellationRequested ?? false);
    }

    private void QueueMissingThumbnailGeneration(IReadOnlyList<MediaItemViewModel> items)
    {
        foreach (var item in items)
        {
            if (item.Kind is (MediaLibraryItemKind.Video or MediaLibraryItemKind.Audio or MediaLibraryItemKind.Image) &&
                _queuedThumbnailIds.Add(item.Id))
            {
                _thumbnailQueue.Enqueue(item);
            }
        }

        if (_thumbnailQueue.Count == 0 || _isThumbnailWorkerRunning)
        {
            return;
        }

        var thumbnailCts = new CancellationTokenSource();
        _thumbnailGenerationCts = thumbnailCts;
        _isThumbnailWorkerRunning = true;
        _ = GenerateMissingThumbnailsAsync(
            _thumbnailQueue,
            _queuedThumbnailIds,
            thumbnailCts);
    }

    private async Task GenerateMissingThumbnailsAsync(
        Queue<MediaItemViewModel> thumbnailQueue,
        HashSet<Guid> queuedThumbnailIds,
        CancellationTokenSource thumbnailCts)
    {
        var cancellationToken = thumbnailCts.Token;

        try
        {
            if (App.Services is null)
            {
                return;
            }

            using var scope = App.Services.CreateScope();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var playbackCoordinator = App.Services.GetRequiredService<PlaybackCoordinator>();

            while (thumbnailQueue.TryDequeue(out var item))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var needsThumbnail = await Task.Run(
                        () => NeedsThumbnailGenerationAsync(item, cancellationToken),
                        cancellationToken);
                    if (!needsThumbnail)
                    {
                        continue;
                    }

                    var thumbnailPath = await TryCreateThumbnailAsync(item, cancellationToken);
                    if (string.IsNullOrWhiteSpace(thumbnailPath))
                    {
                        if (item.Kind == MediaLibraryItemKind.Video &&
                            !string.IsNullOrWhiteSpace(item.ThumbnailPath) &&
                            !string.Equals(
                                item.ThumbnailPath,
                                await GetVideoThumbnailCachePathAsync(item.FilePath, cancellationToken),
                                StringComparison.OrdinalIgnoreCase))
                        {
                            item.ThumbnailPath = null;
                            await files.SetThumbnailFileAsync(item.Id, null, cancellationToken);
                            playbackCoordinator.UpdateQueueItemThumbnail(
                                item.Id,
                                item.FilePath,
                                thumbnailPath: null);
                        }

                        if (item.Kind == MediaLibraryItemKind.Audio &&
                            !string.IsNullOrWhiteSpace(item.ThumbnailPath) &&
                            File.Exists(await GetAudioThumbnailMissingMarkerPathAsync(item.FilePath, cancellationToken)))
                        {
                            item.ThumbnailPath = null;
                            await files.SetThumbnailFileAsync(item.Id, null, cancellationToken);
                            playbackCoordinator.UpdateQueueItemThumbnail(
                                item.Id,
                                item.FilePath,
                                thumbnailPath: null);
                        }

                        continue;
                    }

                    item.ThumbnailPath = thumbnailPath;
                    await files.SetThumbnailFileAsync(item.Id, thumbnailPath, cancellationToken);
                    playbackCoordinator.UpdateQueueItemThumbnail(
                        item.Id,
                        item.FilePath,
                        thumbnailPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A source can disappear or become inaccessible while the library is scrolling.
                    // Keep processing the remaining items; the missing item retains its placeholder.
                    Debug.WriteLine($"Thumbnail source unavailable: {ex.Message}");
                }
                finally
                {
                    queuedThumbnailIds.Remove(item.Id);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The page navigated away or a newer load started.
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Failed to generate missing media thumbnails:");
            Debug.WriteLine(ex);
        }
        finally
        {
            if (ReferenceEquals(_thumbnailGenerationCts, thumbnailCts))
            {
                _thumbnailGenerationCts = null;
                _isThumbnailWorkerRunning = false;
            }

            thumbnailCts.Dispose();

            if (_thumbnailQueue.Count > 0 && !_isThumbnailWorkerRunning)
            {
                QueueMissingThumbnailGeneration([]);
            }
        }
    }

    private async void AddMediaButton_Click(object sender, RoutedEventArgs e) =>
        await ImportMediaAsync(MediaImportWindowStartMode.None);

    private Task AddFilesButtonClickAsync() => ImportMediaAsync(MediaImportWindowStartMode.Files);

    private Task AddFolderButtonClickAsync() => ImportMediaAsync(MediaImportWindowStartMode.Folder);

    private async Task ImportMediaAsync(MediaImportWindowStartMode startMode)
    {
        try
        {
            // 添加视频 / 添加音频 belong to the family, not to the open tab: items can go to any category of the family.
            var importer = App.Services.GetRequiredService<MediaImportDialogService>();
            var result = _workspaceRoute is { } workspace
                ? await MediaImportWindow.ShowAsync(startMode, primaryCategory: workspace.PrimaryCategory)
                : await (startMode switch
            {
                MediaImportWindowStartMode.Files => importer.ImportFilesAsync(XamlRoot, _libraryKind),
                MediaImportWindowStartMode.Folder => importer.ImportFolderAsync(XamlRoot, _libraryKind),
                _ => importer.OpenAsync(XamlRoot, _libraryKind)
            });
            if (result.HasChanges)
            {
                await RefreshCurrentLibraryViewAsync();
            }
        }
        catch (Exception ex)
        {
            var title = startMode == MediaImportWindowStartMode.Folder
                ? GetResourceString("LibraryPage_FailedToAddFolderDialog_Title", "Failed to add folder")
                : GetResourceString("LibraryPage_FailedToAddFilesDialog_Title", "Failed to add files");
            await ShowErrorDialog(title, ex.Message);
        }
    }

    private async Task ScanFolderAsync(string folderPath)
    {
        _importCts?.Cancel();
        var importCts = new CancellationTokenSource();
        _importCts = importCts;
        var cancellationToken = importCts.Token;
        Task? producer = null;
        PauseMediaBackgroundWorkForImport();

        try
        {
            _isLoading = true;
            ShowImportStatus(
                GetResourceString(
                    "Common_PageStatus_Scanning",
                    "Scanning folder..."));
            SetLoadingProgressVisible(isVisible: true);
            var extensions = GetCurrentMediaExtensions();
            var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(FolderImportQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });
            producer = ProduceMediaFilePathsAsync(
                folderPath,
                extensions,
                channel.Writer,
                cancellationToken);
            var mediaPaths = new List<string>();

            await foreach (var mediaPath in channel.Reader.ReadAllAsync(cancellationToken))
            {
                mediaPaths.Add(mediaPath);
            }

            await producer;
            cancellationToken.ThrowIfCancellationRequested();
            if (mediaPaths.Count == 0)
            {
                await ShowInfoDialog(
                    GetResourceString("LibraryPage_NoFilesDialog_Title", "No media items"),
                    GetResourceString("LibraryPage_NoFilesDialog_Message", "There are no media items in the selected folder"));
                FooterStatusBar.ClearOverride();
                return;
            }

            var counts = await ImportMediaPathBatchAsync(
                mediaPaths,
                processedBeforeBatch: 0,
                importCts);
            if (counts.Cancelled)
            {
                FooterStatusBar.ShowTransient(GetResourceString(
                    "LibraryPage_Status_ImportCancelled",
                    "Import cancelled"));
                return;
            }

            await RefreshAfterLibraryMutationAsync();
            FooterStatusBar.ShowTransient(FormatImportSummary(counts));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            FooterStatusBar.ClearOverride();
        }
        catch (Exception ex)
        {
            FooterStatusBar.ClearOverride();
            await ShowErrorDialog(GetResourceString("LibraryPage_FailedToScanFolderDialog_Title", "Failed to scan folder"), ex.Message);
        }
        finally
        {
            var ownsImport = ReferenceEquals(_importCts, importCts);
            var shouldResumeBackgroundWork = ownsImport &&
                ShouldResumeMediaBackgroundWorkAfterImport();
            importCts.Cancel();
            if (producer is not null)
            {
                try
                {
                    await producer;
                }
                catch
                {
                    // Cancellation or enumeration failures are handled by the scan path.
                }
            }

            if (ownsImport)
            {
                _importCts = null;
                _isLoading = false;
                SetLoadingProgressVisible(isVisible: false);
                HideImportStatus();
            }

            importCts.Dispose();
            if (shouldResumeBackgroundWork)
            {
                _ = RefreshAfterLibraryMutationAsync();
            }
        }
    }

    private static Task ProduceMediaFilePathsAsync(
        string folderPath,
        IReadOnlySet<string> extensions,
        ChannelWriter<string> writer,
        CancellationToken cancellationToken)
    {
        return Task.Run(async () =>
        {
            Exception? completionError = null;
            try
            {
                foreach (var filePath in Directory.EnumerateFiles(
                    folderPath,
                    "*.*",
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (extensions.Contains(Path.GetExtension(filePath)))
                    {
                        await writer.WriteAsync(filePath, cancellationToken);
                    }
                }
            }
            catch (Exception ex)
            {
                completionError = ex;
            }
            finally
            {
                writer.TryComplete(completionError);
            }
        }, CancellationToken.None);
    }

    private async Task AddMediaItemsAsync(IReadOnlyList<StorageFile> files)
    {
        _importCts?.Cancel();
        var importCts = new CancellationTokenSource();
        _importCts = importCts;
        var cancellationToken = importCts.Token;
        PauseMediaBackgroundWorkForImport();

        try
        {
            _isLoading = true;
            ShowImportStatus(
                GetResourceString("Common_PageStatus_Working", "Working..."));
            SetLoadingProgressVisible(isVisible: true);

            var candidates = new List<StorageImportCandidate>(files.Count);
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileName = GetStorageFileName(file);
                var filePath = GetStorageFilePath(file);
                candidates.Add(new StorageImportCandidate(file, filePath, fileName));
            }

            var counts = await ImportCandidatesAsync(
                candidates,
                static candidate => candidate.FilePath,
                static candidate => candidate.FileName,
                static (candidate, token) => CreateMediaItemAsync(
                    candidate.File,
                    candidate.FilePath,
                    candidate.FileName,
                    token),
                importCts,
                progressOffset: 0,
                progressTotal: files.Count,
                initialSkipped: 0,
                initialFailed: 0);
            cancellationToken.ThrowIfCancellationRequested();
            if (counts.Cancelled)
            {
                FooterStatusBar.ShowTransient(GetResourceString(
                    "LibraryPage_Status_ImportCancelled",
                    "Import cancelled"));
                return;
            }

            await RefreshAfterLibraryMutationAsync();

            FooterStatusBar.ShowTransient(FormatImportSummary(counts));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            FooterStatusBar.ClearOverride();
        }
        catch (Exception ex)
        {
            FooterStatusBar.ClearOverride();
            await ShowErrorDialog(GetResourceString("LibraryPage_FailedToAddFilesDialog_Title", "Failed to add files"), ex.Message);
        }
        finally
        {
            var ownsImport = ReferenceEquals(_importCts, importCts);
            var shouldResumeBackgroundWork = ownsImport &&
                ShouldResumeMediaBackgroundWorkAfterImport();
            if (ownsImport)
            {
                _importCts = null;
                _isLoading = false;
                SetLoadingProgressVisible(isVisible: false);
                HideImportStatus();
            }

            importCts.Dispose();
            if (shouldResumeBackgroundWork)
            {
                _ = RefreshAfterLibraryMutationAsync();
            }
        }
    }

    private async Task<ImportCounts> ImportMediaPathBatchAsync(
        IReadOnlyList<string> filePaths,
        int processedBeforeBatch,
        CancellationTokenSource importCts)
    {
        var cancellationToken = importCts.Token;
        var candidates = new List<PathImportCandidate>(filePaths.Count);
        foreach (var filePath in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(filePath);
            candidates.Add(new PathImportCandidate(filePath, fileName));
        }

        return await ImportCandidatesAsync(
            candidates,
            static candidate => candidate.FilePath,
            static candidate => candidate.FileName,
            (candidate, token) => CreateMediaItemAsync(candidate.FilePath, token),
            importCts,
            progressOffset: processedBeforeBatch,
            progressTotal: processedBeforeBatch + filePaths.Count,
            initialSkipped: 0,
            initialFailed: 0);
    }

    private string FormatImportSummary(ImportCounts counts) => string.Format(
        GetResourceString(
            "LibraryPage_Status_ImportSummary",
            "Added {0} · organized {1} · needs attention {2} · skipped {3} · failed {4}"),
        counts.Added,
        counts.AutoOrganized,
        counts.NeedsAttention,
        counts.Skipped,
        counts.Failed);

    private async Task<ImportCounts> ImportCandidatesAsync<TCandidate>(
        IReadOnlyList<TCandidate> candidates,
        Func<TCandidate, string> getPath,
        Func<TCandidate, string> getName,
        Func<TCandidate, CancellationToken, Task<MediaItemViewModel>> createItemAsync,
        CancellationTokenSource importCts,
        int progressOffset,
        int progressTotal,
        int initialSkipped,
        int initialFailed)
    {
        var services = App.Services ?? throw new InvalidOperationException(
            GetResourceString("LibraryPage_ServiceUnavailable", "The media library is not available."));
        var cancellationToken = importCts.Token;
        var libraryKind = _libraryKind;
        var progressFormat = GetResourceString(
            "LibraryPage_Status_ProcessingFiles",
            "Processing {0}/{1}: {2}");
        var addedCount = 0;
        var skippedCount = initialSkipped;
        var failedCount = initialFailed;
        var processedCount = initialSkipped + initialFailed;
        var createdItems = new List<(MediaItemViewModel Item, Guid MediaFileId, ProbeTargetConfirmation Confirmation)>(candidates.Count);
        var seenInputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var scope = services.CreateScope();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var existingPaths = await files.GetImportedPathsAsync(
            candidates.Select(getPath).ToArray(),
            cancellationToken);

        for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
        {
            var candidate = candidates[candidateIndex];
            cancellationToken.ThrowIfCancellationRequested();
            var filePath = getPath(candidate);
            var fileName = getName(candidate);
            MediaFileSummary? discoveredFile = null;
            try
            {
                if (string.IsNullOrWhiteSpace(filePath))
                {
                    failedCount++;
                    continue;
                }

                if (!seenInputPaths.Add(filePath) || existingPaths.Contains(filePath))
                {
                    skippedCount++;
                    continue;
                }

                FileInfo? fileInfo = null;
                try
                {
                    fileInfo = new FileInfo(filePath);
                    fileInfo.Refresh();
                }
                catch
                {
                    fileInfo = null;
                }
                discoveredFile = await files.RegisterDiscoveredFileAsync(
                    new MediaFileDiscovery
                    {
                        Path = filePath,
                        FileSize = fileInfo?.Exists == true ? fileInfo.Length : null,
                        FileCreatedAt = fileInfo?.Exists == true
                            ? new DateTimeOffset(fileInfo.CreationTimeUtc)
                            : null,
                        FileModifiedAt = fileInfo?.Exists == true
                            ? new DateTimeOffset(fileInfo.LastWriteTimeUtc)
                            : null
                    },
                    cancellationToken);
                var confirmation = await files.ReadProbeConfirmationAsync(discoveredFile.Id, cancellationToken: cancellationToken);
                var item = await createItemAsync(candidate, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var isPlayableFamily = item.Kind is
                    MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video;
                var matchesRequestedFamily = libraryKind == MediaLibraryItemKind.Unknown ||
                    item.Kind == libraryKind;
                if (!isPlayableFamily || !matchesRequestedFamily)
                {
                    await files.SetFileProbeStatusAsync(
                        discoveredFile.Id,
                        MediaFileProbeStatus.Unsupported,
                        "The detected media family does not match this view.",
                        cancellationToken);
                    failedCount++;
                    continue;
                }

                createdItems.Add((item, discoveredFile.Id, confirmation));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to import '{filePath}': {ex.Message}");
                if (discoveredFile is not null)
                {
                    try
                    {
                        await files.SetFileProbeStatusAsync(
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
            finally
            {
                processedCount++;
                QueueImportProgress(
                    importCts,
                    progressFormat,
                    progressOffset + processedCount,
                    progressTotal,
                    fileName);
            }
        }

        if (createdItems.Count > 0)
        {
            ShowImportStatus(GetResourceString(
                "LibraryPage_Status_SavingImport",
                "Saving media..."));
            var addedItems = new List<MediaLibraryItem>(createdItems.Count);
            foreach (var (item, mediaFileId, confirmation) in createdItems)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var requestedCategory = _activeCategory is { } category &&
                        MediaLibraryCategoryCatalog.BelongsToFamily(category, item.Kind)
                            ? category
                            : item.Kind == MediaLibraryItemKind.Audio
                                ? MediaLibraryCategory.OtherAudio
                                : MediaLibraryCategory.OtherVideo;
                    item.Category = requestedCategory;
                    addedItems.Add(await files.CompleteDiscoveredFileAsync(
                        confirmation,
                        CreateMediaImportRequest(item),
                        cancellationToken));
                    addedCount++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to persist media import '{item.FilePath}': {ex.Message}");
                    failedCount++;
                    try
                    {
                        await files.SetFileProbeStatusAsync(
                            mediaFileId,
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
            }

            services.GetRequiredService<PlaybackCoordinator>()
                .SynchronizeQueueItems(addedItems.Select(CreatePlaybackQueueEntry).ToArray());
            if (addedItems.Count > 0)
            {
                var organization = await services
                    .GetRequiredService<IMediaOrganizationSuggestionCoordinator>()
                    .ProcessNowAsync(
                        MediaOrganizationSuggestionTrigger.Import,
                        addedItems.Select(item => item.Id).ToArray(),
                        cancellationToken);
                return new ImportCounts(
                    addedCount,
                    skippedCount,
                    failedCount,
                    AutoOrganized: organization.AppliedCount + organization.KeptIndependentCount,
                    NeedsAttention: organization.NeedsAttentionCount);
            }
        }

        return new ImportCounts(addedCount, skippedCount, failedCount);
    }

    internal static async Task<MediaLibraryImportResult> ImportMediaItemsDirectAsync(
        IServiceProvider services,
        IReadOnlyList<MediaItemViewModel> items,
        IReadOnlyList<FileImportConfirmation> originals,
        MediaLibraryCategory? preferredCategory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(originals);
        if (originals.Count != items.Count) throw new ArgumentException("Each imported item requires its original confirmation.", nameof(originals));

        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requestedCategory = preferredCategory is { } category &&
                MediaLibraryCategoryCatalog.BelongsToFamily(category, item.Kind)
                    ? category
                    : item.Category;
            item.Category = MediaLibraryCategoryCatalog.Normalize(
                requestedCategory,
                item.Kind);
        }

        using var scope = services.CreateScope();
        return await scope.ServiceProvider
            .GetRequiredService<IMediaLifecycleBus>()
            .ImportFilesAsync(
                items.Select((item, index) => new ConfirmedFileImport
                { Original = originals[index], Request = CreateMediaImportRequest(item), DuplicatePolicy = FileImportDuplicatePolicy.Skip }).ToArray(),
                cancellationToken);
    }

    internal static async Task<OrganizationImportCommitOutcome?> CommitOrganizedImportAsync(
        XamlRoot xamlRoot,
        IServiceProvider services,
        IReadOnlyList<MediaItemViewModel> items,
        Func<string, string, string> getResourceString,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(getResourceString);
        using var scope = services.CreateScope();
        var organizationBus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var importDraft = await BuildOrganizationImportRequestAsync(
            organizationBus,
            services,
            items,
            getResourceString,
            cancellationToken);
        var effectiveRequest = await MediaOrganizationImportEditorDialog.ShowAsync(
            xamlRoot,
            getResourceString,
            importDraft.Request,
            importDraft.ItemNames,
            importDraft.Suggestions,
            importDraft.Targets);
        if (effectiveRequest is null)
        {
            return null;
        }

        var preview = await organizationBus.PreviewImportAsync(
            effectiveRequest,
            cancellationToken);
        if (!await ConfirmOrganizationImportPreviewAsync(
                xamlRoot,
                getResourceString,
                preview,
                importDraft.ItemNames))
        {
            return null;
        }

        var result = await scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>().CreateOrganizedMediaAsync(
            new MediaOrganizationImportCommitRequest
            {
                PreviewToken = preview.PreviewToken,
                PreviewRequest = effectiveRequest
            },
            cancellationToken);
        var conflictIds = result.Conflicts.Select(conflict => conflict.ItemId).ToHashSet();
        return new OrganizationImportCommitOutcome(
            result,
            items.Where(item => !conflictIds.Contains(item.Id)).ToArray());
    }

    private static async Task<OrganizationImportDraft> BuildOrganizationImportRequestAsync(
        IMediaOrganizationBus organizationBus,
        IServiceProvider services,
        IReadOnlyList<MediaItemViewModel> items,
        Func<string, string, string> getResourceString,
        CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            if (item.Id == Guid.Empty)
            {
                item.Id = Guid.NewGuid();
            }
        }

        var targets = new List<MediaOrganizationTarget>();
        string? targetCursor = null;
        while (true)
        {
            var targetPage = await organizationBus.GetTargetsAsync(
                new MediaOrganizationTargetQuery
                {
                    OnlyUnmanaged = true,
                    Cursor = targetCursor,
                    Take = 500
                },
                cancellationToken);
            targets.AddRange(targetPage.Items);
            targetCursor = targetPage.NextCursor;
            if (targetCursor is null)
            {
                break;
            }
        }
        var engine = services.GetRequiredService<IMediaOrganizationSuggestionEngine>();
        var inputs = items.Select(item => new MediaOrganizationSuggestionInput
        {
            ItemId = item.Id,
            Name = item.Title,
            Path = item.FilePath,
            Category = item.Category,
            Artist = item.Artist,
            Album = item.Album,
            DateLastSaved = item.LastModified,
            Revision = $"import:{item.FileSize}:{item.LastModified?.UtcTicks ?? 0}"
        }).ToArray();
        var computations = engine.Compute(inputs, targets)
            .ToDictionary(value => value.ItemId);
        var suggestionsByItem = computations.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Suggestions);
        var assignments = new List<MediaOrganizationAssignment>(items.Count);
        var draftTargets = new Dictionary<string, MediaOrganizationDraftTarget>(StringComparer.Ordinal);
        var names = items.ToDictionary(item => item.Id, item => item.Title);
        var reasons = new Dictionary<Guid, string>();
        var suggestionItemIds = new HashSet<Guid>();

        foreach (var item in items)
        {
            var computation = computations[item.Id];
            var suggestion = computation.Suggestions
                .OrderBy(value => value.SortOrder)
                .FirstOrDefault();
            if (suggestion is not null)
            {
                suggestionItemIds.Add(item.Id);
            }
            reasons[item.Id] = suggestion?.Reason ?? getResourceString(
                "MediaOrganization_ImportKeepReason",
                "No reliable grouping evidence was found; keep this item independent.");
            var targetCategory = suggestion?.TargetCategory ?? item.Category;
            var collectionTarget = suggestion is null
                ? null
                : CreateOrganizationTargetRef(
                    suggestion.ExistingCollectionId,
                    suggestion.CollectionDraftKey);
            var seasonTarget = suggestion is null
                ? null
                : CreateOrganizationTargetRef(
                    suggestion.ExistingSeasonId,
                    suggestion.SeasonDraftKey);
            assignments.Add(new MediaOrganizationAssignment
            {
                ItemId = item.Id,
                // Import revisions are generated and verified inside the Data
                // service; callers never depend on its private snapshot format.
                ExpectedRevision = string.Empty,
                TargetCategory = targetCategory,
                CollectionTarget = collectionTarget,
                SeasonTarget = seasonTarget,
                IndexNumber = suggestion?.IndexNumber,
                ParentIndexNumber = suggestion?.ParentIndexNumber,
                Resolution = suggestion is null
                    ? (GetCollectionKind(item.Category) == MediaCollectionKind.Unknown
                        ? MediaOrganizationResolutionKind.KeepCurrent
                        : MediaOrganizationResolutionKind.KeepIndependent)
                    : MediaOrganizationResolutionKind.Applied
            });

            if (suggestion?.CollectionDraftKey is { } collectionDraftKey &&
                GetCollectionKind(targetCategory) is var collectionKind &&
                collectionKind != MediaCollectionKind.Unknown)
            {
                draftTargets.TryAdd(collectionDraftKey, new MediaOrganizationDraftTarget
                {
                    DraftKey = collectionDraftKey,
                    Kind = collectionKind,
                    Name = suggestion.CollectionName ?? string.Empty,
                    ExternalIds = CreateOrganizationExternalIds(
                        suggestion.ProviderKey,
                        suggestion.ProviderExternalId)
                });
            }
            if (suggestion?.SeasonDraftKey is { } seasonDraftKey)
            {
                draftTargets.TryAdd(seasonDraftKey, new MediaOrganizationDraftTarget
                {
                    DraftKey = seasonDraftKey,
                    Kind = MediaCollectionKind.TvSeason,
                    Name = suggestion.SeasonName ?? string.Empty,
                    IndexNumber = suggestion.ParentIndexNumber,
                    Parent = collectionTarget,
                    ExternalIds = CreateOrganizationExternalIds(
                        suggestion.SeasonProviderKey,
                        suggestion.SeasonProviderExternalId)
                });
            }
        }

        var organization = new MediaOrganizationPreviewRequest
        {
            Assignments = assignments,
            DraftTargets = draftTargets.Values.ToArray(),
            Description = getResourceString(
                "MediaOrganization_ImportOperation",
                "Import and organize media")
        };
        return new OrganizationImportDraft(
            new MediaOrganizationImportPreviewRequest
            {
                Items = items.Select(item => new MediaOrganizationImportItem
                {
                    ItemId = item.Id,
                    Item = CreateMediaImportRequest(item)
                }).ToArray(),
                Organization = organization
            },
            names,
            reasons,
            suggestionItemIds,
            suggestionsByItem,
            targets);
    }

    private static async Task<bool> ConfirmOrganizationImportPreviewAsync(
        XamlRoot xamlRoot,
        Func<string, string, string> getResourceString,
        MediaOrganizationPreviewResult preview,
        IReadOnlyDictionary<Guid, string> itemNames)
    {
        var rows = preview.Items.Select(item =>
        {
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock
            {
                Text = itemNames.GetValueOrDefault(item.ItemId, item.ItemId.ToString()),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            IReadOnlyList<string> values = item.IsValid
                ? item.Changes
                : item.Changes.Concat([
                    item.ConflictMessage ?? item.ConflictKind.ToString()
                ]).ToArray();
            panel.Children.Add(new TextBlock
            {
                Text = values.Count == 0
                    ? getResourceString(
                        "MediaOrganization_ImportNoChanges",
                        "Keep the reviewed classification and organization.")
                    : string.Join(Environment.NewLine, values.Select(change => $"• {change}")),
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMetadataTextStyle"],
                TextWrapping = TextWrapping.Wrap
            });
            return panel;
        }).ToArray();
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = string.Format(
                CultureInfo.CurrentCulture,
                getResourceString(
                    "MediaOrganization_ImportPreviewSummary",
                    "{0} items are ready; {1} conflicts will be skipped."),
                preview.ValidCount,
                preview.ConflictCount),
            TextWrapping = TextWrapping.Wrap
        });
        if (preview.DraftTargets.Count > 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = getResourceString(
                    "MediaOrganization_ImportCreatesStructures",
                    "New structures to create:") + Environment.NewLine +
                    string.Join(
                        Environment.NewLine,
                        preview.DraftTargets.Select(target =>
                            $"• {target.Kind}: {target.Name}")),
                TextWrapping = TextWrapping.Wrap
            });
        }
        content.Children.Add(new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            ItemsSource = rows,
            MaxHeight = 470,
            MinWidth = 620
        });
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = getResourceString(
                "MediaOrganization_ImportFinalPreviewTitle",
                "Confirm import changes"),
            Content = content,
            PrimaryButtonText = getResourceString(
                "MediaOrganization_ImportCommit",
                "Import and apply"),
            CloseButtonText = getResourceString(
                "MediaCollection_CancelAction",
                "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = preview.ValidCount > 0
        };
        AutomationProperties.SetAutomationId(dialog, "MediaOrganizationImportFinalPreview");
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static async Task<IReadOnlySet<Guid>?> ShowOrganizationImportPreviewAsync(
        XamlRoot xamlRoot,
        Func<string, string, string> getResourceString,
        MediaOrganizationPreviewResult preview,
        IReadOnlyDictionary<Guid, string> itemNames,
        IReadOnlyDictionary<Guid, string> reasons,
        IReadOnlySet<Guid> suggestionItemIds)
    {
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = string.Format(
                CultureInfo.CurrentCulture,
                getResourceString(
                    "MediaOrganization_ImportPreviewSummary",
                    "{0} items are ready; {1} conflicts will be skipped."),
                preview.ValidCount,
                preview.ConflictCount),
            TextWrapping = TextWrapping.Wrap
        });
        var choices = new List<CheckBox>();
        // The ListView virtualizes the rows, so every import candidate can be reviewed
        // without silently accepting organization changes beyond an arbitrary limit.
        foreach (var item in preview.Items)
        {
            var details = new StackPanel { Spacing = 2 };
            details.Children.Add(new TextBlock
            {
                Text = itemNames.GetValueOrDefault(item.ItemId, item.ItemId.ToString()),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            if (reasons.TryGetValue(item.ItemId, out var reason))
            {
                details.Children.Add(new TextBlock
                {
                    Text = reason,
                    Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMetadataTextStyle"],
                    TextWrapping = TextWrapping.Wrap
                });
            }
            var changes = new List<string>(item.Changes);
            if (!item.IsValid)
            {
                changes.Add(item.ConflictMessage ?? item.ConflictKind.ToString());
            }
            if (changes.Count > 0)
            {
                details.Children.Add(new TextBlock
                {
                    Text = string.Join(Environment.NewLine, changes.Select(change => $"• {change}")),
                    Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMetadataTextStyle"],
                    TextWrapping = TextWrapping.Wrap
                });
            }
            var choice = new CheckBox
            {
                Content = details,
                Tag = item.ItemId,
                IsChecked = suggestionItemIds.Contains(item.ItemId),
                IsEnabled = item.IsValid && suggestionItemIds.Contains(item.ItemId),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetAutomationId(
                choice,
                $"MediaOrganizationImportSuggestion_{item.ItemId:N}");
            choices.Add(choice);
        }
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            ItemsSource = choices,
            MaxHeight = 470
        };
        content.Children.Add(list);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = getResourceString(
                "MediaOrganization_ImportPreviewTitle",
                "Review classification and grouping"),
            Content = content,
            PrimaryButtonText = getResourceString(
                "MediaOrganization_ImportCommit",
                "Import and apply"),
            SecondaryButtonText = getResourceString(
                "MediaOrganization_ImportWithoutGrouping",
                "Import without suggestions"),
            CloseButtonText = getResourceString(
                "MediaCollection_CancelAction",
                "Cancel"),
            IsPrimaryButtonEnabled = preview.ValidCount > 0,
            DefaultButton = ContentDialogButton.Primary
        };
        var result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => choices
                .Where(choice => choice.IsChecked == true && choice.Tag is Guid)
                .Select(choice => (Guid)choice.Tag)
                .ToHashSet(),
            ContentDialogResult.Secondary => new HashSet<Guid>(),
            _ => null
        };
    }

    private static MediaOrganizationImportPreviewRequest ApplyImportSuggestionChoices(
        OrganizationImportDraft draft,
        IReadOnlySet<Guid> acceptedSuggestions)
    {
        if (draft.SuggestionItemIds.SetEquals(acceptedSuggestions))
        {
            return draft.Request;
        }

        var assignments = draft.Request.Organization.Assignments
            .Select(assignment =>
            {
                if (!draft.SuggestionItemIds.Contains(assignment.ItemId) ||
                    acceptedSuggestions.Contains(assignment.ItemId))
                {
                    return assignment;
                }

                var category = draft.Request.Items
                    .Single(item => item.ItemId == assignment.ItemId)
                    .Item.Media.Category;
                return new MediaOrganizationAssignment
                {
                    ItemId = assignment.ItemId,
                    ExpectedRevision = assignment.ExpectedRevision,
                    TargetCategory = category,
                    Resolution = GetCollectionKind(category) == MediaCollectionKind.Unknown
                        ? MediaOrganizationResolutionKind.KeepCurrent
                        : MediaOrganizationResolutionKind.KeepIndependent
                };
            })
            .ToArray();
        var referencedDraftKeys = assignments
            .SelectMany(assignment => new[]
            {
                assignment.CollectionTarget?.DraftKey,
                assignment.SeasonTarget?.DraftKey
            })
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .ToHashSet(StringComparer.Ordinal);
        var retainedDrafts = draft.Request.Organization.DraftTargets
            .Where(target => referencedDraftKeys.Contains(target.DraftKey))
            .ToArray();
        return new MediaOrganizationImportPreviewRequest
        {
            Items = draft.Request.Items,
            Organization = new MediaOrganizationPreviewRequest
            {
                Assignments = assignments,
                DraftTargets = retainedDrafts,
                Description = draft.Request.Organization.Description
            }
        };
    }

    private static MediaOrganizationTargetRef? CreateOrganizationTargetRef(
        Guid? existingId,
        string? draftKey) => existingId is null && string.IsNullOrWhiteSpace(draftKey)
            ? null
            : new MediaOrganizationTargetRef
            {
                ExistingId = existingId,
                DraftKey = draftKey
            };

    private static IReadOnlyList<MetadataExternalId> CreateOrganizationExternalIds(
        string? providerKey,
        string? externalId) => string.IsNullOrWhiteSpace(providerKey) ||
            string.IsNullOrWhiteSpace(externalId)
            ? []
            : [new MetadataExternalId(providerKey.Trim(), externalId.Trim(), true)];

    internal sealed record OrganizationImportCommitOutcome(
        MediaOrganizationCommitResult Result,
        IReadOnlyList<MediaItemViewModel> AddedItems);

    internal sealed record OrganizationImportDraft(
        MediaOrganizationImportPreviewRequest Request,
        IReadOnlyDictionary<Guid, string> ItemNames,
        IReadOnlyDictionary<Guid, string> Reasons,
        IReadOnlySet<Guid> SuggestionItemIds,
        IReadOnlyDictionary<Guid, IReadOnlyList<MediaOrganizationSuggestion>> Suggestions,
        IReadOnlyList<MediaOrganizationTarget> Targets);

    private void QueueImportProgress(
        CancellationTokenSource importCts,
        string format,
        int processed,
        int total,
        string fileName)
    {
        var status = string.Format(format, Math.Min(processed, total), total, fileName);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(_importCts, importCts))
            {
                ShowImportStatus(status);
            }
        });
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshCurrentLibraryViewAsync();
    }

    private async Task RefreshCurrentLibraryViewAsync()
    {
        if ((ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album))
        {
            await Task.WhenAll(
                PosterLibraryView.RefreshAsync(),
                LoadFacetOptionsAsync());
            return;
        }

        var requestedRevision = _contentChangeNotifier.Revision;
        if (_isCategoryOverview)
        {
            await LoadCategorySummariesAsync();
        }
        else
        {
            await Task.WhenAll(
                LoadMediaItemsAsync(),
                LoadCategorySummariesAsync(),
                LoadFacetOptionsAsync());
        }

        var refreshSucceeded = string.IsNullOrWhiteSpace(_categorySummaryError) &&
            (_isCategoryOverview || string.IsNullOrWhiteSpace(_loadErrorMessage));
        if (refreshSucceeded)
        {
            _observedLibraryContentRevision = Math.Max(
                _observedLibraryContentRevision,
                requestedRevision);
        }
    }

    private async Task RefreshAfterLibraryMutationAsync()
    {
        await RefreshCurrentLibraryViewAsync();
    }

    private void MarkCachedLibraryViewsStale()
    {
        _contentChangeNotifier.Publish();
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        _searchRefreshCts?.Cancel();
        _ = LoadMediaItemsAsync();
        _ = LoadFacetOptionsAsync();
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            if ((ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album))
            {
                PosterLibraryView.SetSearchText(sender.Text);
                _ = LoadFacetOptionsAsync();
                return;
            }

            ScheduleSearchRefresh();
        }
    }

    private void ScheduleSearchRefresh()
    {
        _loadMediaItemsCts?.Cancel();
        _searchRefreshCts?.Cancel();
        _searchRefreshCts?.Dispose();
        var searchCts = new CancellationTokenSource();
        _searchRefreshCts = searchCts;
        _ = RefreshSearchAfterDelayAsync(searchCts);
    }

    private async Task RefreshSearchAfterDelayAsync(CancellationTokenSource searchCts)
    {
        try
        {
            await Task.Delay(SearchRefreshDelay, searchCts.Token);
            if (ReferenceEquals(_searchRefreshCts, searchCts))
            {
                await Task.WhenAll(
                    LoadMediaItemsAsync(),
                    LoadFacetOptionsAsync());
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_searchRefreshCts, searchCts))
            {
                _searchRefreshCts = null;
            }

            searchCts.Dispose();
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
        if ((ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album))
        {
            PosterLibraryView.SetSort(_sortField, _isSortDescending);
        }
        else
        {
            _ = LoadMediaItemsAsync();
        }
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSelection();
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        _ = DeleteItemsAsync(_selectedItems.ToList());
    }

    private async void PlaySelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunningSelectionAction || App.Services is null)
        {
            return;
        }

        var selectedItems = GetOrderedSelectedItems();
        if (selectedItems.Count == 0)
        {
            return;
        }

        _isRunningSelectionAction = true;
        UpdateSelectionBar();
        try
        {
            var playlist = selectedItems
                .Where(item => item.Kind is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video && File.Exists(item.FilePath))
                .Select(CreatePlaybackQueueEntry)
                .ToList();
            if (playlist.Count == 0)
            {
                return;
            }

            var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            await coordinator.PlayPlaylistAsync(playlist);

            FooterStatusBar.ShowTransient(string.Format(
                GetResourceString("LibraryPage_Status_PlayingSelected", "Playing {0} selected items"),
                playlist.Count));
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString("LibraryPage_PlaySelectedFailed", "Could not play the selected items"),
                ex.Message);
        }
        finally
        {
            _isRunningSelectionAction = false;
            UpdateSelectionBar();
        }
    }

    private async void QueueSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunningSelectionAction)
        {
            return;
        }

        _isRunningSelectionAction = true;
        UpdateSelectionBar();
        try
        {
            await AddItemsToPlaylistAsync(GetOrderedSelectedItems());
        }
        finally
        {
            _isRunningSelectionAction = false;
            UpdateSelectionBar();
        }
    }

    private async void AddSelectedToSavedPlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunningSelectionAction)
        {
            return;
        }

        _isRunningSelectionAction = true;
        UpdateSelectionBar();
        try
        {
            await AddItemsToSavedPlaylistAsync(GetOrderedSelectedItems());
        }
        finally
        {
            _isRunningSelectionAction = false;
            UpdateSelectionBar();
        }
    }

    private List<MediaItemViewModel> GetOrderedSelectedItems()
    {
        var selected = _selectedItems.ToHashSet();
        return MediaItems.Where(selected.Contains).ToList();
    }

    private void UpdateSelectionBar()
    {
        if (SelectionActionBar is null ||
            DeleteSelectedButton is null)
        {
            return;
        }

        var canRunSelectionAction = !_isRunningSelectionAction && !_isDeletingItems;
        SelectionActionBar.IsEnabled = canRunSelectionAction;
        DeleteSelectedButton.IsEnabled = _selectedItems.Count > 0 && canRunSelectionAction;
        var removalHelpText = GetResourceString(
            "LibraryPage_CommandBar_DeleteButton_ToolTip",
            "Remove the selected items from the media library");
        ToolTipService.SetToolTip(DeleteSelectedButton, removalHelpText);
        AutomationProperties.SetHelpText(DeleteSelectedButton, removalHelpText);
        UpdateOrganizationSelectionCommand();
        var shouldShowSelectionActions = _selectedItems.Count > 0;
        if (_isSelectionActionBarVisible == shouldShowSelectionActions)
        {
            return;
        }

        _isSelectionActionBarVisible = shouldShowSelectionActions;
        if (!IsLoaded || !MotionHelper.AnimationsEnabled)
        {
            MotionHelper.SetVisibleInstant(SelectionActionBar, shouldShowSelectionActions);
            return;
        }

        _ = shouldShowSelectionActions
            ? MotionHelper.ShowAsync(
                SelectionActionBar,
                MotionPreset.Fast,
                MotionDirection.Down,
                distance: 4)
            : MotionHelper.HideAsync(
                SelectionActionBar,
                MotionPreset.Fast,
                MotionDirection.Up,
                distance: 4);
    }

    private void UpdateOrganizationSelectionCommand()
    {
        if (OrganizeSelectedMediaButton is null)
        {
            return;
        }

        var hasSelection = _selectedItems.Count > 0;
        OrganizeSelectedMediaButton.Visibility = hasSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
        OrganizeSelectedMediaButton.IsEnabled = hasSelection &&
            !_isRunningSelectionAction &&
            !_isDeletingItems;

        var helpText = GetResourceString(
            "LibraryPage_OrganizeSelectedMediaTooltip",
            "Review category, album, series, season, and numbering in the organization workbench.");
        ToolTipService.SetToolTip(OrganizeSelectedMediaButton, helpText);
        AutomationProperties.SetHelpText(OrganizeSelectedMediaButton, helpText);
    }

    private void MediaLibraryKeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        var command = ResolveMediaLibraryShortcut(sender);
        if (command is null)
        {
            return;
        }

        args.Handled = TryExecuteMediaLibraryShortcut(command.Value);
    }

    private static MediaLibraryShortcutCommand? ResolveMediaLibraryShortcut(
        KeyboardAccelerator accelerator)
    {
        return (accelerator.Key, accelerator.Modifiers) switch
        {
            (VirtualKey.A, VirtualKeyModifiers.Control) => MediaLibraryShortcutCommand.SelectAll,
            (VirtualKey.F, VirtualKeyModifiers.Control) => MediaLibraryShortcutCommand.FocusSearch,
            (VirtualKey.O, VirtualKeyModifiers.Control) => MediaLibraryShortcutCommand.AddFiles,
            (VirtualKey.O, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift) => MediaLibraryShortcutCommand.AddFolder,
            (VirtualKey.F5, VirtualKeyModifiers.None) => MediaLibraryShortcutCommand.Refresh,
            (VirtualKey.Enter, VirtualKeyModifiers.None) => MediaLibraryShortcutCommand.PlaySelected,
            (VirtualKey.Enter, VirtualKeyModifiers.Menu) => MediaLibraryShortcutCommand.ShowProperties,
            (VirtualKey.Delete, VirtualKeyModifiers.None) => MediaLibraryShortcutCommand.DeleteSelected,
            (VirtualKey.Escape, VirtualKeyModifiers.None) => MediaLibraryShortcutCommand.ClearSelection,
            _ => null
        };
    }

    private bool TryExecuteMediaLibraryShortcut(MediaLibraryShortcutCommand command)
    {
        if ((ActiveViewKind is MediaLibraryViewKind.Poster or MediaLibraryViewKind.Album))
        {
            return TryExecutePosterLibraryShortcut(command);
        }

        if (_isCategoryOverview && command is
            (MediaLibraryShortcutCommand.SelectAll or
             MediaLibraryShortcutCommand.FocusSearch or
             MediaLibraryShortcutCommand.PlaySelected or
             MediaLibraryShortcutCommand.ShowProperties or
             MediaLibraryShortcutCommand.DeleteSelected or
             MediaLibraryShortcutCommand.ClearSelection))
        {
            return false;
        }

        switch (command)
        {
            case MediaLibraryShortcutCommand.SelectAll:
                if (IsTextInputFocused() || _isDeletingItems)
                {
                    return false;
                }

                _ = SelectAllMediaItemsAsync();
                return true;

            case MediaLibraryShortcutCommand.FocusSearch:
                if (!SearchBox.IsEnabled)
                {
                    return false;
                }

                SearchBox.Focus(FocusState.Keyboard);
                DispatcherQueue.TryEnqueue(() =>
                    FindVisualDescendant<TextBox>(SearchBox)?.SelectAll());
                return true;

            case MediaLibraryShortcutCommand.AddFiles:
                if (_isLoading || _isDeletingItems)
                {
                    return false;
                }

                _ = AddFilesButtonClickAsync();
                return true;

            case MediaLibraryShortcutCommand.AddFolder:
                if (_isLoading || _isDeletingItems)
                {
                    return false;
                }

                _ = AddFolderButtonClickAsync();
                return true;

            case MediaLibraryShortcutCommand.Refresh:
                if (_isLoading || !RefreshButton.IsEnabled)
                {
                    return false;
                }

                _ = RefreshCurrentLibraryViewAsync();
                return true;

            case MediaLibraryShortcutCommand.PlaySelected:
                if (IsItemCommandFocusBlocked() || GetKeyboardTargetItem() is not { } playItem)
                {
                    return false;
                }

                _ = PlayAsync(playItem);
                return true;

            case MediaLibraryShortcutCommand.ShowProperties:
                if (IsItemCommandFocusBlocked() || GetKeyboardTargetItem() is not { } propertyItem)
                {
                    return false;
                }

                _ = ShowPropertiesDialog(propertyItem);
                return true;

            case MediaLibraryShortcutCommand.DeleteSelected:
                if (IsTextInputFocused() ||
                    _isSelectingAll ||
                    _selectedItems.Count == 0)
                {
                    return false;
                }

                _ = DeleteItemsAsync(_selectedItems.ToList());
                return true;

            case MediaLibraryShortcutCommand.ClearSelection:
                if (IsTextInputFocused() || _selectedItems.Count == 0)
                {
                    return false;
                }

                ClearSelection();
                return true;

            default:
                return false;
        }
    }

    private MediaItemViewModel? GetKeyboardTargetItem()
    {
        var activeView = GetActiveView();
        return activeView.SelectedItem as MediaItemViewModel ??
            activeView.SelectedItems.OfType<MediaItemViewModel>().FirstOrDefault();
    }

    private bool IsItemCommandFocusBlocked()
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        return focused is Button or CheckBox or RatingControl or TextBox or ComboBox or AutoSuggestBox ||
            (focused is not null &&
             (HasVisualAncestor<Button>(focused) ||
              HasVisualAncestor<CheckBox>(focused) ||
              HasVisualAncestor<RatingControl>(focused)));
    }

    private bool IsTextInputFocused()
    {
        return FocusManager.GetFocusedElement(XamlRoot) is
            TextBox or RichEditBox or PasswordBox or NumberBox or AutoSuggestBox;
    }

    private async Task SelectAllMediaItemsAsync()
    {
        if (_isSelectingAll || !_isPageActive)
        {
            return;
        }

        _isSelectingAll = true;
        try
        {
            if (_loadMediaItemsCts is not { IsCancellationRequested: false } loadCts)
            {
                ResumeCachedMediaPage();
                loadCts = _loadMediaItemsCts!;
            }

            while (_hasMoreMediaItems && ReferenceEquals(_loadMediaItemsCts, loadCts))
            {
                loadCts.Token.ThrowIfCancellationRequested();
                if (_isLoadingNextPage)
                {
                    await Task.Delay(20, loadCts.Token);
                    continue;
                }

                var previousOffset = _nextMediaItemOffset;
                await LoadNextMediaPageAsync(loadCts, suppressFeedback: true);
                if (previousOffset == _nextMediaItemOffset && !_isLoadingNextPage)
                {
                    break;
                }
            }

            loadCts.Token.ThrowIfCancellationRequested();
            if (!_isPageActive || !ReferenceEquals(_loadMediaItemsCts, loadCts))
            {
                return;
            }

            _isSyncingSelection = true;
            try
            {
                MediaGrid.SelectedItems.Clear();
                MediaList.SelectedItems.Clear();
                _selectedItems.Clear();
                foreach (var item in MediaItems)
                {
                    item.IsSelected = true;
                    _selectedItems.Add(item);
                }

                GetActiveView().SelectAll();
            }
            finally
            {
                _isSyncingSelection = false;
                OnPropertyChanged(nameof(HasSelection));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Failed to select all media-library items:");
            Debug.WriteLine(ex);
        }
        finally
        {
            _isSelectingAll = false;
        }
    }

    private void MediaGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SyncSelectionFromView(e);
    }

    private void MediaGrid_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateGridItemSize();
        DispatcherQueue.TryEnqueue(() => UpdateGridItemSize());
    }

    private void MediaView_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.Item is MediaItemViewModel recycledItem)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_isPageActive || GetActiveView().ContainerFromItem(recycledItem) is null)
                    {
                        recycledItem.ReleaseThumbnailSource();
                    }
                });
            }

            return;
        }

        if (args.Item is MediaItemViewModel item)
        {
            item.EnsureThumbnailSource();
            QueueMissingThumbnailGeneration([item]);
        }

        if (args.ItemIndex < Math.Max(0, MediaItems.Count - IncrementalLoadTriggerItemCount) ||
            _isIncrementalLoadSuspended ||
            _isSelectingAll ||
            _loadMediaItemsCts is not { } loadCts)
        {
            return;
        }

        _ = LoadNextMediaPageSafelyAsync(loadCts);
    }

    private void QueueVisibleThumbnailGeneration()
    {
        if (!_isPageActive || MediaItems.Count == 0)
        {
            return;
        }

        var activeView = GetActiveView();
        var visibleItems = MediaItems
            .Where(item => activeView.ContainerFromItem(item) is not null)
            .ToList();
        foreach (var item in visibleItems)
        {
            item.EnsureThumbnailSource();
        }

        QueueMissingThumbnailGeneration(visibleItems);
    }

    private async Task LoadNextMediaPageSafelyAsync(CancellationTokenSource loadCts)
    {
        try
        {
            await LoadNextMediaPageAsync(loadCts);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            if (ReferenceEquals(_loadMediaItemsCts, loadCts))
            {
                _isIncrementalLoadSuspended = true;
            }
        }
    }

    private void MediaGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateGridItemSize(e.NewSize.Width);
        DispatcherQueue.TryEnqueue(() => UpdateGridItemSize());
    }

    private void UiSettings_TextScaleFactorChanged(UISettings sender, object args)
    {
        _ = DispatcherQueue.TryEnqueue(() => UpdateGridItemSize());
    }

    private void UpdateGridItemSize(double? availableWidth = null)
    {
        if (MediaGrid?.ItemsPanelRoot is not ItemsWrapGrid itemsPanel)
        {
            return;
        }

        var width = availableWidth is > 0 and var currentWidth && !double.IsNaN(currentWidth)
            ? currentWidth
            : GetMediaGridViewportWidth(itemsPanel);
        if (double.IsNaN(width) || width <= 0)
        {
            return;
        }

        var layoutWidth = Math.Max(1, width - GridItemLayoutWidthReduction);

        // ItemsWrapGrid item slots include each GridViewItem's right margin.
        var usePortraitLayout = ActiveViewKind == MediaLibraryViewKind.Bookshelf;
        var minimumWidth = usePortraitLayout ? PosterGridItemMinimumWidth : GridItemMinimumWidth;
        var preferredWidth = usePortraitLayout ? PosterGridItemPreferredWidth : GridItemPreferredWidth;
        var maximumWidth = usePortraitLayout ? PosterGridItemMaximumWidth : GridItemMaximumWidth;
        var metrics = AdaptiveGridLayout.Calculate(
            layoutWidth,
            preferredItemWidth: preferredWidth,
            minimumItemWidth: minimumWidth,
            maximumItemWidth: maximumWidth,
            minimumSpacing: GridItemHorizontalSpacing);

        itemsPanel.ItemWidth = metrics.SlotWidth;
        var textScale = Math.Max(1, _uiSettings.TextScaleFactor);
        var artworkHeight = ActiveViewKind switch
        {
            MediaLibraryViewKind.Album => metrics.ItemWidth,
            MediaLibraryViewKind.Bookshelf => metrics.ItemWidth * 1.5,
            MediaLibraryViewKind.Tile => metrics.ItemWidth * 9 / 16,
            _ => 144
        };
        itemsPanel.ItemHeight = artworkHeight +
            GridItemChromeHeight +
            (GridItemScaledTextHeight * textScale) +
            GridItemVerticalSpacing;
        foreach (var item in MediaItems)
        {
            item.SetGridCardWidth(metrics.ItemWidth);
        }
    }

    private double GetMediaGridViewportWidth(ItemsWrapGrid itemsPanel)
    {
        var scrollViewer = FindVisualDescendant<ScrollViewer>(MediaGrid);
        if (scrollViewer?.ViewportWidth is > 0 and var viewportWidth && !double.IsNaN(viewportWidth))
        {
            return viewportWidth;
        }

        return itemsPanel.ActualWidth > 0 ? itemsPanel.ActualWidth : MediaGrid.ActualWidth;
    }

    private static T? FindVisualDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        var childCount = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }

            if (FindVisualDescendant<T>(child) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private void MediaList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SyncSelectionFromView(e);
    }

    private void MediaView_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement source || HasVisualAncestor<ScrollBar>(e.OriginalSource))
        {
            return;
        }

        var pointerProperties = e.GetCurrentPoint(source).Properties;
        if (pointerProperties.IsRightButtonPressed)
        {
            var rightClickedItem = GetMediaItemFromOriginalSource(e.OriginalSource);
            ClearSelection();
            if (rightClickedItem is not null && MediaItems.Contains(rightClickedItem))
            {
                rightClickedItem.IsSelected = true;
            }

            return;
        }

        if (pointerProperties.IsLeftButtonPressed &&
            GetMediaItemFromOriginalSource(e.OriginalSource) is null)
        {
            ClearSelection();
        }
    }

    private async void MediaGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (GetMediaItemFromOriginalSource(e.OriginalSource) is { } item)
        {
            e.Handled = true;
            await PlayAsync(item);
        }
    }

    private async void MediaList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (GetMediaItemFromOriginalSource(e.OriginalSource) is { } item)
        {
            e.Handled = true;
            await PlayAsync(item);
        }
    }

    private void MediaItem_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MediaItemViewModel item })
        {
            item.IsPointerOver = true;
        }
    }

    private void MediaItem_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MediaItemViewModel item })
        {
            item.IsPointerOver = false;
        }
    }

    private async void ManagePeopleMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
            await Koukei.UI.Dialogs.MediaCreditAssociationDialog.EditAsync(this, item.Id);
    }

    private async void PlayMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            await PlayAsync(item);
        }
    }

    private async void AddToPlaylistMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            await AddItemsToPlaylistAsync([item]);
        }
    }

    private bool TryExecutePosterLibraryShortcut(MediaLibraryShortcutCommand command)
    {
        switch (command)
        {
            case MediaLibraryShortcutCommand.FocusSearch:
                if (!SearchBox.IsEnabled)
                {
                    return false;
                }

                SearchBox.Focus(FocusState.Keyboard);
                DispatcherQueue.TryEnqueue(() =>
                    FindVisualDescendant<TextBox>(SearchBox)?.SelectAll());
                return true;

            case MediaLibraryShortcutCommand.AddFiles:
                _ = AddFilesButtonClickAsync();
                return true;

            case MediaLibraryShortcutCommand.AddFolder:
                _ = AddFolderButtonClickAsync();
                return true;

            case MediaLibraryShortcutCommand.Refresh:
                if (!RefreshButton.IsEnabled)
                {
                    return false;
                }

                _ = PosterLibraryView.RefreshAsync();
                return true;

            case MediaLibraryShortcutCommand.ClearSelection:
                if (string.IsNullOrEmpty(SearchBox.Text))
                {
                    return false;
                }

                SearchBox.Text = string.Empty;
                PosterLibraryView.SetSearchText(null);
                _ = LoadFacetOptionsAsync();
                SearchBox.Focus(FocusState.Keyboard);
                return true;

            default:
                return false;
        }
    }

    private async void CardPlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MediaItemViewModel item })
        {
            await PlayAsync(item);
        }
    }

    private void DetailsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MediaItemViewModel item })
        {
            ItemDetailsRequested?.Invoke(this, new MediaItemDetailsRequestedEventArgs(item.Id, item.Category));
        }
    }

    private void DetailsMenuFlyoutItem_Click(object sender, RoutedEventArgs e) =>
        DetailsButton_Click(sender, e);

    private async void AddToSavedPlaylistMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            await AddItemsToSavedPlaylistAsync([item]);
        }
    }

    private async Task AddItemsToSavedPlaylistAsync(IReadOnlyList<MediaItemViewModel> items)
    {
        if (items.Count == 0 ||
            App.Services is null ||
            _isAddingToSavedPlaylist)
        {
            return;
        }

        var itemIds = items
            .Where(item => item.Id != Guid.Empty)
            .Select(item => item.Id)
            .Distinct()
            .ToArray();
        if (itemIds.Length == 0)
        {
            return;
        }

        _isAddingToSavedPlaylist = true;
        try
        {
            using var scope = App.Services.CreateScope();
            var playlistBus = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
            var playlist = await PlaylistPickerHelper.ChooseOrCreateAsync(
                Content.XamlRoot,
                playlistBus,
                scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>(),
                GetResourceString);
            if (playlist is null)
            {
                return;
            }

            var result = await playlistBus.AddItemsAsync(playlist.Id, itemIds, playlist.Revision);
            FooterStatusBar.ShowTransient(string.Format(
                GetResourceString(
                    "LibraryPage_Status_AddedToSavedPlaylist",
                    "Added {0} items to \"{1}\"; {2} already present"),
                result.AddedCount,
                playlist.Name,
                result.DuplicateCount));
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString(
                    "LibraryPage_AddToSavedPlaylistFailed",
                    "Could not add items to the playlist"),
                ex.Message);
        }
        finally
        {
            _isAddingToSavedPlaylist = false;
        }
    }

    private async Task AddItemsToPlaylistAsync(IReadOnlyList<MediaItemViewModel> items)
    {
        if (items.Count == 0 || App.Services is null || _isAddingToPlaybackQueue)
        {
            return;
        }

        _isAddingToPlaybackQueue = true;
        try
        {
            var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            var added = 0;
            foreach (var item in items)
            {
                if (item.Kind is not (MediaLibraryItemKind.Video or MediaLibraryItemKind.Audio) ||
                    string.IsNullOrWhiteSpace(item.FilePath) ||
                    !File.Exists(item.FilePath))
                {
                    continue;
                }

                await coordinator.EnqueueItemAsync(CreatePlaybackQueueEntry(item));
                added++;
            }

            FooterStatusBar.ShowTransient(string.Format(
                GetResourceString("LibraryPage_Status_Queued", "Added {0} items to the playback queue"),
                added));
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString("LibraryPage_QueueSelectedFailed", "Could not add items to the playback queue"),
                ex.Message);
        }
        finally
        {
            _isAddingToPlaybackQueue = false;
        }
    }

    private async Task PlayAsync(MediaItemViewModel item)
    {
        if (item.Kind is MediaLibraryItemKind.Video or MediaLibraryItemKind.Audio)
        {
            await PlayLibraryMediaAsync(item);
            return;
        }

        try
        {
            StorageFile? file = item.StorageFile;
            if (file is null && !string.IsNullOrWhiteSpace(item.FilePath))
            {
                if (!File.Exists(item.FilePath))
                {
                    throw new FileNotFoundException(item.FilePath);
                }

                file = await StorageFile.GetFileFromPathAsync(item.FilePath);
            }

            if (file is null)
            {
                throw new FileNotFoundException(item.FilePath);
            }

            var launched = await Launcher.LaunchFileAsync(file);
            if (launched)
            {
                await RecordPlayedAsync(item);
            }

            if (!launched)
            {
                await ShowInfoDialog(
                    GetResourceString("LibraryPage_PlayDialog_Title", "Play"),
                    string.Format(GetResourceString("LibraryPage_PlayDialog_Message", "Ready to play: {0}"), item.Title));
            }
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(GetResourceString("LibraryPage_FailedToPlayDialog_Title", "Failed to play"), ex.Message);
        }
    }

    private async Task PlayLibraryMediaAsync(MediaItemViewModel item)
    {
        var requestId = Interlocked.Increment(ref _playbackQueueRequestId);
        _playbackQueueBuildCts?.Cancel();
        var cancellation = new CancellationTokenSource();
        _playbackQueueBuildCts = cancellation;

        try
        {
            if (string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath))
            {
                throw new FileNotFoundException(item.FilePath);
            }

            var queueBuilder = App.Services.GetRequiredService<PlaybackQueueBuilder>();
            var displayedItems = MediaItems
                .Select(displayedItem => new PlaybackQueueSelection(
                    displayedItem.Id,
                    displayedItem.Title,
                    displayedItem.FilePath,
                    displayedItem.Kind,
                    displayedItem.Artist,
                    displayedItem.Album,
                    displayedItem.ThumbnailPath,
                    displayedItem.PlaybackPosition,
                    displayedItem.PreferredAttachmentPath, displayedItem.VersionId, displayedItem.VersionPartId))
                .ToArray();
            var context = await queueBuilder.BuildDisplayedQueueAsync(
                displayedItems,
                item.Id,
                cancellation.Token);

            if (cancellation.IsCancellationRequested ||
                requestId != Interlocked.Read(ref _playbackQueueRequestId))
            {
                return;
            }

            var playbackCoordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            await playbackCoordinator.PlayContextAsync(context, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (requestId == Interlocked.Read(ref _playbackQueueRequestId))
            {
                await ShowErrorDialog(
                    GetResourceString("LibraryPage_FailedToPlayDialog_Title", "Failed to play"),
                    ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_playbackQueueBuildCts, cancellation))
            {
                _playbackQueueBuildCts = null;
            }

            cancellation.Dispose();
        }
    }

    private void LikeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MediaItemViewModel item })
        {
            _ = ToggleLikeAsync(item);
        }
    }

    private void LikeMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = ToggleLikeAsync(item);
        }
    }

    private void RefreshMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = RefreshMetadataManuallyAsync([item]);
        }
    }

    private void RefreshSelectedMetadataButton_Click(object sender, RoutedEventArgs e) =>
        _ = RefreshMetadataManuallyAsync(_selectedItems.ToList());

    private void IdentifyMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = ShowMetadataIdentifyAsync(item);
        }
    }

    private void UpdateOnlineMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = StartOnlineMetadataRefreshAsync([item]);
        }
    }

    private void UpdateSelectedOnlineMetadataButton_Click(object sender, RoutedEventArgs e) =>
        _ = StartOnlineMetadataRefreshAsync(GetOrderedSelectedItems());

    private void EditMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = ShowMetadataEditorAsync(item);
        }
    }

    private void ManageMetadataImagesMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = ShowMetadataImageManagerAsync(item);
        }
    }

    private async Task ShowMetadataIdentifyAsync(MediaItemViewModel item)
    {
        if (App.Services is null || XamlRoot is null)
        {
            return;
        }

        try
        {
            using var scope = App.Services.CreateScope();
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var dialog = new MetadataIdentifyDialog(metadata, item.Id, item.Title)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            if (dialog.Result is not null)
            {
                await RefreshOrganizationSuggestionsAfterMetadataAsync(item.Id);
                await RefreshAfterLibraryMutationAsync();
                if (dialog.Result.Warnings.Count > 0)
                {
                    await ShowInfoDialog(
                        GetResourceString(
                            "LibraryPage_MetadataSavedWithWarningsTitle",
                            "Metadata saved with warnings"),
                        string.Join(Environment.NewLine, dialog.Result.Warnings));
                }
                else
                {
                    FooterStatusBar.ShowTransient(GetResourceString(
                        "LibraryPage_Status_OnlineMetadataApplied",
                        "Online metadata was applied"));
                }
            }
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString("LibraryPage_OnlineMetadataFailedTitle", "Online metadata failed"),
                ex.Message);
        }
    }

    private Task ShowMetadataEditorAsync(MediaItemViewModel item)
    {
        MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(itemIds: [item.Id]));
        return Task.CompletedTask;
    }

    private async Task ShowMetadataImageManagerAsync(MediaItemViewModel item)
    {
        if (App.Services is null || XamlRoot is null)
        {
            return;
        }

        try
        {
            using var scope = App.Services.CreateScope();
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var dialog = new MetadataImageManagerDialog(metadata, item.Id)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            if (dialog.Result is not null)
            {
                await RefreshAfterLibraryMutationAsync();
                if (dialog.Result.Warnings.Count > 0)
                {
                    await ShowInfoDialog(
                        GetResourceString(
                            "LibraryPage_MetadataSavedWithWarningsTitle",
                            "Metadata saved with warnings"),
                        string.Join(Environment.NewLine, dialog.Result.Warnings));
                }
                else
                {
                    FooterStatusBar.ShowTransient(GetResourceString(
                        "LibraryPage_Status_MetadataImagesApplied",
                        "Metadata images were updated"));
                }
            }
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString("LibraryPage_MetadataImagesFailedTitle", "Could not update images"),
                ex.Message);
        }
    }

    private async Task RefreshOrganizationSuggestionsAfterMetadataAsync(Guid itemId)
    {
        if (App.Services is null || itemId == Guid.Empty)
        {
            return;
        }

        try
        {
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>()
                .RefreshSuggestionsAsync(new MediaOrganizationRefreshRequest
                {
                    ItemIds = [itemId],
                    Trigger = MediaOrganizationSuggestionTrigger.EvidenceChanged,
                    IncludeOnlineCandidates = false
                });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to refresh organization evidence: {ex.Message}");
        }
    }

    private async Task StartOnlineMetadataRefreshAsync(IReadOnlyList<MediaItemViewModel> items)
    {
        if (items.Count == 0 || App.Services is null)
        {
            return;
        }

        try
        {
            var controller = App.Services.GetRequiredService<IMetadataRefreshController>();
            var jobId = await controller.StartAsync(new MetadataRefreshRequest
            {
                ItemIds = items.Select(item => item.Id).Distinct().ToArray(),
                Mode = MetadataApplyMode.UpdateIdentified,
                ImagePolicy = MetadataImagePolicy.FillMissing,
                AutomaticallyApplyExactMatches = true
            });
            ClearSelection();
            FooterStatusBar.ShowTransient(string.Format(
                CultureInfo.CurrentCulture,
                GetResourceString(
                    "LibraryPage_Status_MetadataJobStarted",
                    "Started online metadata job for {0} item(s)"),
                items.Count));
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString("LibraryPage_OnlineMetadataFailedTitle", "Online metadata failed"),
                ex.Message);
        }
    }

    private void OrganizeMediaMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            OpenOrganizationWorkbench([item]);
        }
    }

    private void OrganizeSelectedMediaButton_Click(object sender, RoutedEventArgs e) =>
        OpenOrganizationWorkbench(GetOrderedSelectedItems());

    private void OpenOrganizationWorkbench(IReadOnlyCollection<MediaItemViewModel> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        var route = new MediaOrganizationNavigationRoute(
            family: _libraryKind == MediaLibraryItemKind.Unknown ? null : _libraryKind,
            category: _activeCategory,
            itemIds: items.Select(static item => item.Id).ToArray(),
            preferredCollectionId: _preferredCollectionId,
            preferredSeasonId: _preferredSeasonId);
        ClearSelection();
        MediaOrganizationWindow.Show(route);
    }

    private void ChangeCategoryMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = ChangeMediaCategoriesAsync([item]);
        }
    }

    private void ManageCollectionMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = ManageMediaCollectionsAsync([item]);
        }
    }

    private void ManageSelectedCollectionButton_Click(object sender, RoutedEventArgs e) =>
        _ = ManageMediaCollectionsAsync(GetOrderedSelectedItems());

    private async Task ManageMediaCollectionsAsync(
        IReadOnlyList<MediaItemViewModel> items)
    {
        if (_isRunningSelectionAction || items.Count == 0 || App.Services is null)
        {
            return;
        }

        if (!TryGetCompatibleCollectionCategory(items, out var category))
        {
            await ShowInfoDialog(
                GetResourceString(
                    "LibraryPage_ManageCollectionUnavailableTitle",
                    "Grouping action unavailable"),
                GetResourceString(
                    "LibraryPage_ManageCollectionMixedSelection",
                    "Select media of one type at a time."));
            return;
        }

        var currentCollectionIds = items
            .Select(item => item.CollectionId)
            .Distinct()
            .Take(2)
            .ToArray();
        var currentSeasonIds = items
            .Select(item => item.SeasonId)
            .Distinct()
            .Take(2)
            .ToArray();
        var preferredCollectionId = _preferredCollectionId ??
            (currentCollectionIds.Length == 1 ? currentCollectionIds[0] : null);
        var preferredSeasonId = _preferredSeasonId ??
            (currentSeasonIds.Length == 1 ? currentSeasonIds[0] : null);
        var hasMixedMembership = currentCollectionIds.Length > 1 ||
            currentSeasonIds.Length > 1;
        var canRemove = items.Any(item => item.CollectionId is not null);

        _isRunningSelectionAction = true;
        UpdateSelectionBar();
        try
        {
            using var scope = App.Services.CreateScope();
            var collectionBus = scope.ServiceProvider
                .GetRequiredService<IMediaCollectionBus>();
            var sourceRevisions = await collectionBus.ReadAssignmentRevisionsAsync(items.Select(x => x.Id).Distinct().ToArray());
            var dialog = new MediaCollectionPickerDialog(
                collectionBus,
                category,
                items.Count,
                preferredCollectionId,
                preferredSeasonId,
                canRemove,
                hasMixedMembership)
            {
                XamlRoot = XamlRoot
            };
            var selection = await dialog.ShowPickerAsync();
            if (selection is null)
            {
                return;
            }

            var assignmentResult = await ApplyCollectionSelectionAsync(
                scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>(),
                items.Select(item => item.Id).Distinct().ToArray(),
                selection,
                sourceRevisions);

            ClearSelection();
            MarkCachedLibraryViewsStale();
            await RefreshAfterLibraryMutationAsync();

            FooterStatusBar.ShowTransient(string.Format(
                selection.RemoveFromCollection
                    ? GetResourceString(
                        "LibraryPage_Status_RemovedFromCollection",
                        "Cleared the structural grouping for {0} media item(s)")
                    : GetResourceString(
                        "LibraryPage_Status_AddedToCollection",
                        "Updated the structural grouping for {0} media item(s)"),
                assignmentResult.AffectedCount));

            if ((selection.CreatesCollection || selection.CreatesSeason) &&
                assignmentResult.CollectionId is { } createdStructureId)
            {
                StructureCreated?.Invoke(
                    this,
                    new MediaStructureCreatedEventArgs(
                        createdStructureId,
                        GetCollectionKind(category)));
            }
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString(
                    "LibraryPage_ManageCollectionFailed",
                    "Could not update the media grouping"),
                ex.Message);
        }
        finally
        {
            _isRunningSelectionAction = false;
            UpdateSelectionBar();
        }
    }

    private static async Task<MediaCollectionAssignmentResult> ApplyCollectionSelectionAsync(
        IMediaLifecycleBus lifecycle,
        IReadOnlyCollection<Guid> itemIds,
        MediaCollectionPickerSelection selection,
        IReadOnlyDictionary<Guid, long> sourceRevisions)
    {
        if (!MediaCollectionPickerDialog.IsSupportedCategory(selection.Category))
        {
            throw new InvalidOperationException(
                $"Media category '{selection.Category}' does not support collections.");
        }

        var expected = sourceRevisions.ToDictionary(x => x.Key, x => x.Value);
        foreach (var pair in selection.ExpectedRevisions) expected.TryAdd(pair.Key, pair.Value);
        return await lifecycle.AssignCollectionAsync(
            new MediaCollectionAssignment
            {
                ExpectedRevisions = expected,
                CollectionKind = GetCollectionKind(selection.Category),
                MemberKind = GetCollectionMemberKind(selection.Category),
                ItemIds = itemIds,
                RemoveFromCollection = selection.RemoveFromCollection,
                ExistingCollectionId = selection.ExistingCollectionId,
                NewCollectionName = selection.NewCollectionName,
                ExistingSeasonId = selection.ExistingSeasonId,
                NewSeasonName = selection.NewSeasonName,
                NewSeasonIndexNumber = selection.NewSeasonNumber
            });
    }

    private static MediaCollectionKind GetCollectionKind(
        MediaLibraryCategory category) => category switch
        {
            MediaLibraryCategory.Music => MediaCollectionKind.MusicAlbum,
            MediaLibraryCategory.AudioBook => MediaCollectionKind.AudioBookSeries,
            MediaLibraryCategory.RadioEpisode => MediaCollectionKind.Radio,
            MediaLibraryCategory.Movie => MediaCollectionKind.MovieSeries,
            MediaLibraryCategory.TvEpisode => MediaCollectionKind.TvSeries,
            _ => MediaCollectionKind.Unknown
        };

    private static MediaCollectionMemberKind GetCollectionMemberKind(
        MediaLibraryCategory category) => category switch
        {
            MediaLibraryCategory.Music => MediaCollectionMemberKind.Music,
            MediaLibraryCategory.AudioBook => MediaCollectionMemberKind.AudioBook,
            MediaLibraryCategory.RadioEpisode => MediaCollectionMemberKind.RadioEpisode,
            MediaLibraryCategory.Movie => MediaCollectionMemberKind.Movie,
            MediaLibraryCategory.TvEpisode => MediaCollectionMemberKind.TvEpisode,
            _ => MediaCollectionMemberKind.Unknown
        };

    private static bool TryGetCompatibleCollectionCategory(
        IReadOnlyList<MediaItemViewModel> items,
        out MediaLibraryCategory category)
    {
        var categories = items
            .Select(item => item.Category)
            .Distinct()
            .Take(2)
            .ToArray();
        if (categories.Length == 1 &&
            MediaCollectionPickerDialog.IsSupportedCategory(categories[0]))
        {
            category = categories[0];
            return true;
        }

        category = MediaLibraryCategory.Unknown;
        return false;
    }

    private void ChangeSelectedCategoryButton_Click(object sender, RoutedEventArgs e) =>
        _ = ChangeMediaCategoriesAsync(_selectedItems.ToList());

    private async Task ChangeMediaCategoriesAsync(IReadOnlyList<MediaItemViewModel> items)
    {
        if (_isRunningSelectionAction || items.Count == 0 || App.Services is null)
        {
            return;
        }

        if (_workspaceRoute is not null)
        {
            try
            {
            using var scope = App.Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var revisions = await bus.ReadReclassificationRevisionsAsync(items.Select(i => i.Id).ToArray());
            var picker = new ComboBox { ItemsSource = MediaWorkspaceCatalog.Categories(true), DisplayMemberPath = "Name", SelectedIndex = -1 };
            var categories = items.Select(i => i.PrimaryCategory).Distinct().ToArray();
            if (categories.Length == 1) picker.SelectedItem = ((System.Collections.Generic.IReadOnlyList<WorkspaceOption>)picker.ItemsSource).First(o => o.Key == categories[0]);
            AutomationProperties.SetName(picker, MediaWorkspaceCatalog.Text("classify"));
            var primaryDialog = new ContentDialog { XamlRoot = XamlRoot, Title = MediaWorkspaceCatalog.Text("classify"), Content = picker, IsPrimaryButtonEnabled = picker.SelectedItem is not null,
                PrimaryButtonText = MediaWorkspaceCatalog.Text("save"), CloseButtonText = MediaWorkspaceCatalog.Text("cancel") };
            picker.SelectionChanged += (_, _) => primaryDialog.IsPrimaryButtonEnabled = picker.SelectedItem is not null;
            if (await primaryDialog.ShowAsync() == ContentDialogResult.Primary && picker.SelectedItem is WorkspaceOption chosen)
            {
                await bus.AssignPrimaryCategoriesAsync(items.Select(i => new PrimaryCategoryAssignment(i.Id, chosen.Key, IncludeDescendants: true)).ToArray(), revisions);
                ClearSelection(); MarkCachedLibraryViewsStale(); await RefreshAfterLibraryMutationAsync();
            }
            }
            catch (Exception error) { await ShowErrorDialog(MediaWorkspaceCatalog.Text("classify"), error.Message); }
            return;
        }
        var options = MediaLibraryCategoryOption.CreateForFamily(_libraryKind);
        if (options.Count == 0)
        {
            return;
        }

        using var classificationScope = App.Services.CreateScope();
        var classificationBus = classificationScope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var expectedRevisions = await classificationBus.ReadReclassificationRevisionsAsync(items.Select(item => item.Id).Distinct().ToArray());

        var categoryBox = new ComboBox
        {
            MinWidth = 280,
            ItemsSource = options,
            DisplayMemberPath = nameof(MediaLibraryCategoryOption.DisplayName),
            PlaceholderText = GetResourceString(
                "LibraryPage_ChangeCategoryPlaceholder",
                "Choose a category")
        };
        AutomationProperties.SetAutomationId(categoryBox, "ChangeMediaCategoryPicker");

        var currentCategories = items
            .Select(item => item.Category)
            .Distinct()
            .ToArray();
        if (currentCategories.Length == 1)
        {
            categoryBox.SelectedItem = options.FirstOrDefault(
                option => option.Category == currentCategories[0]);
        }

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = string.Format(
                GetResourceString(
                    "LibraryPage_ChangeCategoryDescription",
                    "Choose a new category for {0} media item(s)."),
                items.Count),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(categoryBox);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = GetResourceString(
                "LibraryPage_ChangeCategoryTitle",
                "Change category"),
            Content = content,
            PrimaryButtonText = GetResourceString(
                "LibraryPage_ChangeCategoryConfirm",
                "Apply"),
            CloseButtonText = GetResourceString(
                "LibraryPage_DeleteDialog_CancelButton",
                "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = categoryBox.SelectedItem is not null
        };
        categoryBox.SelectionChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled = categoryBox.SelectedItem is not null;

        if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
            categoryBox.SelectedItem is not MediaLibraryCategoryOption selected)
        {
            return;
        }

        _isRunningSelectionAction = true;
        UpdateSelectionBar();
        try
        {
            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            await library.ReclassifyAsync(items
                .Select(item => new MediaCategoryAssignment
                {
                    ItemId = item.Id,
                    Category = selected.Category
                })
                .ToArray(), expectedRevisions);

            foreach (var item in items)
            {
                item.Category = selected.Category;
            }

            ClearSelection();
            MarkCachedLibraryViewsStale();
            await RefreshAfterLibraryMutationAsync();
            FooterStatusBar.ShowTransient(string.Format(
                GetResourceString(
                    "LibraryPage_Status_CategoryChanged",
                    "Changed the category of {0} media item(s)"),
                items.Count));
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString(
                    "LibraryPage_ChangeCategoryFailed",
                    "Could not change the media category"),
                ex.Message);
        }
        finally
        {
            _isRunningSelectionAction = false;
            UpdateSelectionBar();
        }
    }

    private async Task RefreshMetadataManuallyAsync(
        IReadOnlyList<MediaItemViewModel> items)
    {
        if (_isRefreshingMetadata || items.Count == 0)
        {
            return;
        }

        _isRefreshingMetadata = true;
        RefreshSelectedMetadataButton.IsEnabled = false;
        var previousCancellation = _manualMetadataRefreshCts;
        previousCancellation?.Cancel();
        previousCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _manualMetadataRefreshCts = cancellation;
        try
        {
            var counts = await RefreshMediaMetadataAsync(
                items,
                forceRefresh: true,
                cancellation.Token);
            if (counts.Added > 0)
            {
                FooterStatusBar.ShowTransient(string.Format(
                    GetResourceString(
                        "LibraryPage_Status_MetadataRefreshed",
                        "Refreshed metadata for {0} item(s)"),
                    counts.Added));
                if (_sortField == "Title")
                {
                    RefreshMediaList();
                }
            }
            else if (counts.Failed > 0)
            {
                FooterStatusBar.ShowTransient(GetResourceString(
                    "LibraryPage_Status_MetadataRefreshFailed",
                    "Could not refresh media metadata"));
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to refresh media metadata: {ex.Message}");
            FooterStatusBar.ShowTransient(GetResourceString(
                "LibraryPage_Status_MetadataRefreshFailed",
                "Could not refresh media metadata"));
        }
        finally
        {
            if (ReferenceEquals(_manualMetadataRefreshCts, cancellation))
            {
                _manualMetadataRefreshCts = null;
            }

            cancellation.Dispose();
            _isRefreshingMetadata = false;
            RefreshSelectedMetadataButton.IsEnabled = true;
        }
    }

    private async Task ToggleLikeAsync(MediaItemViewModel item)
    {
        var oldValue = item.IsLike;
        item.IsLike = !item.IsLike;

        try
        {
            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            await library.SetFavoriteAsync(item.Id, item.IsLike);
            if (_activeFilterTab == MediaLibraryFilterTab.Favorites && !item.IsLike)
            {
                await LoadMediaItemsAsync();
            }
        }
        catch (Exception ex)
        {
            item.IsLike = oldValue;
            await ShowErrorDialog(GetResourceString("LibraryPage_FailedToLikeDialog_Title", "Failed to like"), ex.Message);
        }
    }

    private void RatingControl_ValueChanged(RatingControl sender, object args)
    {
        if (_isLoading || sender.Tag is not MediaItemViewModel item)
        {
            return;
        }

        var newRating = (int)sender.Value;
        if (item.Rating == newRating)
        {
            return;
        }

        _ = SetRatingAsync(item, newRating);
    }

    private async Task SetRatingAsync(MediaItemViewModel item, int newRating)
    {
        var oldRating = item.Rating;
        item.Rating = newRating;

        try
        {
            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            await library.SetUserRatingAsync(item.Id, newRating == 0 ? null : newRating);

            if (newRating == 0)
            {
                FooterStatusBar.ShowTransient(string.Format(
                    GetResourceString(
                        "LibraryPage_Status_ClearedRating",
                        "Cleared rating for {0}"),
                    item.Title));
            }
        }
        catch (Exception ex)
        {
            item.Rating = oldRating;
            await ShowErrorDialog(GetResourceString("LibraryPage_FailedToRateDialog_Title", "Failed to rate"), ex.Message);
        }
    }

    private void DeleteMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = DeleteItemsAsync([item]);
        }
    }

    private static bool CanRemoveSelection(IReadOnlyCollection<MediaItemViewModel> items)
    {
        return items.Count > 0;
    }

    private async Task DeleteItemsAsync(List<MediaItemViewModel> items)
    {
        if (_isDeletingItems || items.Count == 0) return;
        _isDeletingItems = true;
        UpdateSelectionBar();
        try
        {
            var result = await MediaDeletionCoordinator.ConfirmAndDeleteAsync(Content.XamlRoot,
                new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = items.Select(item => item.Id).Distinct().ToArray() });
            if (result is null) return;
            foreach (var item in items)
            {
                item.PropertyChanged -= MediaItem_PropertyChanged;
                _allItems.Remove(item);
                _selectedItems.Remove(item);
            }
            await RefreshAfterLibraryMutationAsync();
            FooterStatusBar.ShowTransient(string.Format(GetResourceString("LibraryPage_Status_Deleted", "Removed {0} items"), result.AffectedCount));
        }
        catch (Exception ex) { await ShowErrorDialog(GetResourceString("LibraryPage_FailedToDeleteDialog_Title", "Failed to delete"), ex.Message); }
        finally { _isDeletingItems = false; UpdateSelectionBar(); }
    }

    private void PropertiesButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MediaItemViewModel item })
        {
            _ = ShowPropertiesDialog(item);
        }
    }

    private void PropertiesMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaItemViewModel item })
        {
            _ = ShowPropertiesDialog(item);
        }
    }

    private async Task ShowPropertiesDialog(MediaItemViewModel item)
    {
        MediaFileSummary? technical = null;
        if (item.MediaFileId is { } fileId)
        {
            try
            {
                using var scope = App.Services.CreateScope();
                technical = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().GetTechnicalDetailsAsync(fileId);
            }
            catch (Exception ex)
            {
                await ShowErrorDialog(GetResourceString("LibraryPage_FailedToLoadDialog_Title", "Failed to load"), ex.Message);
                return;
            }
        }
        var propertyPath = technical?.Path ?? item.FilePath;
        var linkedPath = item.PreferredAttachmentPath;
        if (item.Kind == MediaLibraryItemKind.Audio)
        {
            try
            {
                linkedPath = (await App.Services.GetRequiredService<AudioLyricsPreferenceStore>().GetAsync(item.MediaFileId, propertyPath)).PreferredLyricsPath;
            }
            catch (Exception ex)
            {
                await ShowErrorDialog(GetResourceString("AudioPage_PreferencesReadError", "Could not read lyrics preferences"), ex.Message);
                return;
            }
        }
        var propertyStreams = technical?.Streams ?? item.Streams;
        var propertyContainer = technical is null ? item.ContainerFormat : technical.Container;
        var hasPersistedTechnicalMetadata = propertyStreams.Count > 0 || !string.IsNullOrWhiteSpace(propertyContainer);
        var mediaInfo = hasPersistedTechnicalMetadata
            ? null
            : await TryGetFfmpegMediaInfoAsync(propertyPath);
        var displayTitle = FirstNonEmptyOrNull(item.Title)
            ?? Path.GetFileNameWithoutExtension(propertyPath);
        var formattedDuration = MediaInfoFormatter.FormatDuration(item.Duration);
        var formattedFileSize = technical?.FileSize is { } fileSize ? FormatFileSize(fileSize) : item.FormattedFileSize;
        var mediaSections = hasPersistedTechnicalMetadata
            ? CreatePersistedPropertySections(propertyStreams, propertyContainer)
            : CreateFfmpegPropertySections(mediaInfo);

        var summarySecondaryLabel = item.Kind == MediaLibraryItemKind.Video
            ? GetPropertyLabel("LibraryPage_PropertiesDialog_Content_Resolution", "Resolution: {0}")
            : GetPropertyLabel("MediaInfo_Artist", "Artist: {0}");
        var summarySecondaryValue = item.Kind == MediaLibraryItemKind.Video
            ? item.Resolution
            : NormalizePropertyValue(item.Artist);
        var xamlRoot = Content.XamlRoot;
        // ContentDialog's visual border is sized by theme resources inside its
        // template. Keep the outer smoke-layer control unconstrained so the
        // template can center the visual border within the complete XamlRoot.
        var dialogWidth = Math.Max(360, Math.Min(700, xamlRoot.Size.Width - 48));
        var dialogMaxHeight = Math.Max(280, Math.Min(760, xamlRoot.Size.Height - 48));
        var scrollViewerWidth = dialogWidth - 48;
        var contentWidth = Math.Min(632, dialogWidth - 68);
        var contentHeight = Math.Max(160, dialogMaxHeight - 176);
        var fileDetails = new List<PropertyDetail>
        {
            new(
                GetPropertyLabel("LibraryPage_PropertiesDialog_Content_FileSize", "File size: {0}"),
                formattedFileSize),
            new(
                GetPropertyLabel("LibraryPage_PropertiesDialog_Content_AddedTime", "Added time: {0}"),
                item.DateAdded.ToLocalTime().ToString("g")),
            new(
                GetPropertyLabel("LibraryPage_PropertiesDialog_Content_FileLocation", "File location: {0}"),
                propertyPath,
                Wrap: true),
            new(
                GetPropertyLabel(
                    item.Kind == MediaLibraryItemKind.Audio
                        ? "LibraryPage_PropertiesDialog_Content_LinkedLyrics"
                        : "LibraryPage_PropertiesDialog_Content_LinkedSubtitle",
                    item.Kind == MediaLibraryItemKind.Audio
                        ? "Linked lyrics: {0}"
                        : "Linked subtitles: {0}"),
                string.IsNullOrWhiteSpace(linkedPath)
                    ? GetResourceString(
                        "LibraryPage_PropertiesDialog_LinkedFileAutomatic",
                        "Automatic matching")
                    : $"{Path.GetFileName(linkedPath)}{Environment.NewLine}{linkedPath}",
                Wrap: true)
        };
        var content = CreatePropertiesDialogContent(
            item,
            displayTitle,
            formattedDuration,
            summarySecondaryLabel,
            summarySecondaryValue,
            formattedFileSize,
            mediaSections,
            fileDetails,
            contentWidth);

        var dialog = new ContentDialog
        {
            Title = GetResourceString("LibraryPage_PropertiesDialog_Title", "Properties"),
            Content = new ScrollViewer
            {
                Content = content,
                Width = scrollViewerWidth,
                Height = contentHeight,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            PrimaryButtonText = GetResourceString(
                item.Kind == MediaLibraryItemKind.Audio
                    ? "LibraryPage_PropertiesDialog_ChangeLinkedLyricsButton"
                    : "LibraryPage_PropertiesDialog_ChangeLinkedSubtitleButton",
                item.Kind == MediaLibraryItemKind.Audio
                    ? "Change lyrics..."
                    : "Change subtitles..."),
            SecondaryButtonText = string.IsNullOrWhiteSpace(linkedPath)
                ? string.Empty
                : GetResourceString(
                    "LibraryPage_PropertiesDialog_ClearLinkedFileButton",
                    "Use automatic matching"),
            CloseButtonText = GetResourceString("LibraryPage_Dialog_CloseButton", "Close"),
            XamlRoot = xamlRoot,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            FullSizeDesired = false
        };
        dialog.Resources["ContentDialogMinWidth"] = dialogWidth;
        dialog.Resources["ContentDialogMaxWidth"] = dialogWidth;
        dialog.Resources["ContentDialogMaxHeight"] = dialogMaxHeight;

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await PickAndSetLinkedFileAsync(item);
        }
        else if (result == ContentDialogResult.Secondary)
        {
            await UpdateAttachmentAssociationAsync(item, preferredAttachmentPath: null);
        }
    }

    private async Task PickAndSetLinkedFileAsync(MediaItemViewModel item)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = item.Kind == MediaLibraryItemKind.Audio
                ? PickerLocationId.MusicLibrary
                : PickerLocationId.DocumentsLibrary
        };
        var extensions = item.Kind == MediaLibraryItemKind.Audio
            ? [".lrc"]
            : LinkedSubtitleExtensions;
        foreach (var extension in extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        if (!TryInitializePickerWithMainWindow(picker, out var pickerError))
        {
            await ShowErrorDialog(
                GetResourceString(
                    "LibraryPage_FailedToChangeLinkedFileDialog_Title",
                    "Failed to change linked file"),
                pickerError);
            return;
        }

        var file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            await UpdateAttachmentAssociationAsync(item, file.Path);
        }
    }

    private async Task UpdateAttachmentAssociationAsync(
        MediaItemViewModel item,
        string? preferredAttachmentPath)
    {
        try
        {
            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var detail = await library.GetDetailAsync(item.Id);
            if (item.Kind == MediaLibraryItemKind.Audio)
            {
                var playable = detail?.Files.FirstOrDefault(file => file.Role == Koukei.Application.Models.MediaFileRole.Playable &&
                    string.Equals(Path.GetFullPath(file.Path), Path.GetFullPath(item.FilePath), StringComparison.OrdinalIgnoreCase));
                if (preferredAttachmentPath is not null)
                    await Koukei.Audio.AudioLyricsLoader.LoadSelectedAsync(preferredAttachmentPath);
                await App.Services.GetRequiredService<AudioLyricsPreferenceStore>().SaveAsync(
                    playable?.Id, item.FilePath, new AudioLyricsPreferences(preferredAttachmentPath, 0));
                FooterStatusBar.ShowTransient(preferredAttachmentPath is null
                    ? GetResourceString("LibraryPage_Status_LinkedFileAutomatic", "Using automatic linked-file matching")
                    : string.Format(GetResourceString("LibraryPage_Status_LinkedFileChanged", "Linked file changed to {0}"), Path.GetFileName(preferredAttachmentPath)));
                return;
            }
            var ownerFile = detail?.Files.FirstOrDefault(file => file.Role == Koukei.Application.Models.MediaFileRole.Playable &&
                string.Equals(Path.GetFullPath(file.Path), Path.GetFullPath(item.FilePath), StringComparison.OrdinalIgnoreCase));
            if (ownerFile is null)
                throw new InvalidOperationException(GetResourceString("LibraryPage_FailedToChangeLinkedFileDialog_Title", "Failed to change linked file"));
            var editState = await files.GetAttachmentEditStateAsync(ownerFile.Id);
            await files.SetSidecarAsync(editState, Koukei.Application.Models.MediaFileRole.Subtitle,
                string.IsNullOrWhiteSpace(preferredAttachmentPath) ? null : preferredAttachmentPath);
            item.PreferredAttachmentPath = preferredAttachmentPath;
            App.Services
                .GetRequiredService<PlaybackCoordinator>()
                .UpdateQueueItemAttachment(item.Id, preferredAttachmentPath);

            FooterStatusBar.ShowTransient(string.IsNullOrWhiteSpace(preferredAttachmentPath)
                ? GetResourceString(
                    "LibraryPage_Status_LinkedFileAutomatic",
                    "Using automatic linked-file matching")
                : string.Format(
                    GetResourceString(
                        "LibraryPage_Status_LinkedFileChanged",
                        "Linked file changed to {0}"),
                    Path.GetFileName(preferredAttachmentPath)));
        }
        catch (Exception ex)
        {
            await ShowErrorDialog(
                GetResourceString(
                    "LibraryPage_FailedToChangeLinkedFileDialog_Title",
                    "Failed to change linked file"),
                ex.Message);
        }
    }

    private List<PropertySection> CreatePersistedPropertySections(IReadOnlyList<MediaStreamProbeResult> streams, string? container)
    {
        var sections = new List<PropertySection>();
        var videoStreams = streams
            .Where(stream => stream.Kind == MediaLibraryStreamKind.Video)
            .OrderBy(stream => stream.StreamIndex)
            .ToArray();
        var audioStreams = streams
            .Where(stream => stream.Kind == MediaLibraryStreamKind.Audio)
            .OrderBy(stream => stream.StreamIndex)
            .ToArray();

        sections.Add(new PropertySection(
            GetResourceString("LibraryPage_PropertiesDialog_ContainerDetails", "Container information"),
            "\uE7C3",
            [
                new PropertyDetail(
                    GetPropertyLabel("MediaInfo_ContainerFormat", "Container: {0}"),
                    NormalizePropertyValue(container))
            ]));

        if (videoStreams.FirstOrDefault() is { } video)
        {
            var details = new List<PropertyDetail>
            {
                new(
                    GetPropertyLabel("MediaInfo_VideoCodec", "Codec: {0}"),
                    MediaInfoFormatter.FormatCodec(video.Codec, description: null)),
                new(
                    GetPropertyLabel("MediaInfo_CodecProfile", "Profile: {0}"),
                    NormalizePropertyValue(video.CodecProfile)),
                new(
                    GetPropertyLabel("MediaInfo_Resolution", "Resolution: {0}"),
                    MediaInfoFormatter.FormatResolution(video.Width, video.Height)),
                new(
                    GetPropertyLabel("MediaInfo_FrameRate", "Frame rate: {0}"),
                    MediaInfoFormatter.FormatFrameRate(video.FrameRate)),
                new(
                    GetPropertyLabel("MediaInfo_VideoBitRate", "Bit rate: {0}"),
                    MediaInfoFormatter.FormatBitRate(video.BitRate)),
                new(
                    GetPropertyLabel("MediaInfo_PixelFormat", "Pixel format: {0}"),
                    NormalizePropertyValue(video.PixelFormat))
            };
            AddOptionalProperty(
                details,
                "MediaInfo_Rotation",
                "Rotation: {0}",
                MediaInfoFormatter.FormatRotation(video.Rotation));
            AddOptionalProperty(
                details,
                "MediaInfo_StreamTitle",
                "Stream title: {0}",
                video.Title);
            AddOptionalProperty(
                details,
                "MediaInfo_StreamLanguage",
                "Language: {0}",
                video.Language);
            sections.Add(new PropertySection(
                GetResourceString("LibraryPage_PropertiesDialog_VideoDetails", "Video stream"),
                "\uE714",
                details));
        }

        if (audioStreams.FirstOrDefault() is { } audio)
        {
            var details = new List<PropertyDetail>
            {
                new(
                    GetPropertyLabel("MediaInfo_AudioCodec", "Codec: {0}"),
                    MediaInfoFormatter.FormatCodec(audio.Codec, description: null)),
                new(
                    GetPropertyLabel("MediaInfo_ChannelCount", "Channels: {0}"),
                    MediaInfoFormatter.FormatChannelCount(audio.Channels)),
                new(
                    GetPropertyLabel("MediaInfo_ChannelLayout", "Channel layout: {0}"),
                    NormalizePropertyValue(audio.ChannelLayout)),
                new(
                    GetPropertyLabel("MediaInfo_SampleRate", "Sample rate: {0}"),
                    MediaInfoFormatter.FormatSampleRate(audio.SampleRate)),
                new(
                    GetPropertyLabel("MediaInfo_BitsPerSample", "Bit depth: {0}"),
                    MediaInfoFormatter.FormatBitsPerSample(audio.BitDepth)),
                new(
                    GetPropertyLabel("MediaInfo_AudioBitRate", "Bit rate: {0}"),
                    MediaInfoFormatter.FormatBitRate(audio.BitRate))
            };
            AddOptionalProperty(
                details,
                "MediaInfo_CodecProfile",
                "Profile: {0}",
                audio.CodecProfile);
            AddOptionalProperty(
                details,
                "MediaInfo_StreamTitle",
                "Stream title: {0}",
                audio.Title);
            AddOptionalProperty(
                details,
                "MediaInfo_StreamLanguage",
                "Language: {0}",
                audio.Language);
            sections.Add(new PropertySection(
                GetResourceString("LibraryPage_PropertiesDialog_AudioDetails", "Audio stream"),
                "\uE8D6",
                details));
        }

        return sections;
    }

    private List<PropertySection> CreateFfmpegPropertySections(FfmpegMediaInfo? mediaInfo)
    {
        if (mediaInfo is null)
        {
            return [];
        }

        var sections = new List<PropertySection>();
        sections.Add(new PropertySection(
            GetResourceString("LibraryPage_PropertiesDialog_ContainerDetails", "Container information"),
            "\uE7C3",
            [
                new PropertyDetail(
                    GetPropertyLabel("MediaInfo_ContainerFormat", "Container: {0}"),
                    NormalizePropertyValue(mediaInfo.ContainerFormat)),
                new PropertyDetail(
                    GetPropertyLabel("MediaInfo_ContainerDescription", "Format description: {0}"),
                    NormalizePropertyValue(mediaInfo.ContainerDescription),
                    Wrap: true),
                new PropertyDetail(
                    GetPropertyLabel("MediaInfo_OverallBitRate", "Overall bit rate: {0}"),
                    MediaInfoFormatter.FormatBitRate(mediaInfo.BitRate)),
                new PropertyDetail(
                    GetResourceString("LibraryPage_PropertiesDialog_TracksLabel", "Streams"),
                    string.Format(
                        GetResourceString(
                            "LibraryPage_PropertiesDialog_TrackSummary",
                            "Video {0} · Audio {1} · Subtitles {2}"),
                        mediaInfo.VideoTrackCount,
                        mediaInfo.AudioTrackCount,
                        mediaInfo.SubtitleTrackCount))
            ]));

        if (mediaInfo.PrimaryVideo is { } video)
        {
            var details = new List<PropertyDetail>
            {
                new(
                    GetPropertyLabel("MediaInfo_VideoCodec", "Codec: {0}"),
                    MediaInfoFormatter.FormatCodec(video.CodecName, video.CodecDescription)),
                new(
                    GetPropertyLabel("MediaInfo_CodecProfile", "Profile: {0}"),
                    NormalizePropertyValue(video.CodecProfile)),
                new(
                    GetPropertyLabel("MediaInfo_Resolution", "Resolution: {0}"),
                    MediaInfoFormatter.FormatResolution(video.Width, video.Height)),
                new(
                    GetPropertyLabel("MediaInfo_FrameRate", "Frame rate: {0}"),
                    MediaInfoFormatter.FormatFrameRate(video.FrameRate)),
                new(
                    GetPropertyLabel("MediaInfo_VideoBitRate", "Bit rate: {0}"),
                    MediaInfoFormatter.FormatBitRate(video.BitRate)),
                new(
                    GetPropertyLabel("MediaInfo_PixelFormat", "Pixel format: {0}"),
                    NormalizePropertyValue(video.PixelFormat))
            };
            AddOptionalProperty(
                details,
                "MediaInfo_Rotation",
                "Rotation: {0}",
                MediaInfoFormatter.FormatRotation(video.Rotation));
            AddOptionalProperty(
                details,
                "MediaInfo_StreamTitle",
                "Stream title: {0}",
                GetTag(video.Tags, "title"));
            AddOptionalProperty(
                details,
                "MediaInfo_StreamLanguage",
                "Language: {0}",
                GetTag(video.Tags, "language", "lang"));
            sections.Add(new PropertySection(
                GetResourceString("LibraryPage_PropertiesDialog_VideoDetails", "Video stream"),
                "\uE714",
                details));
        }

        if (mediaInfo.PrimaryAudio is { } audio)
        {
            var details = new List<PropertyDetail>
            {
                new(
                    GetPropertyLabel("MediaInfo_AudioCodec", "Codec: {0}"),
                    MediaInfoFormatter.FormatCodec(audio.CodecName, audio.CodecDescription)),
                new(
                    GetPropertyLabel("MediaInfo_ChannelCount", "Channels: {0}"),
                    MediaInfoFormatter.FormatChannelCount(audio.ChannelCount)),
                new(
                    GetPropertyLabel("MediaInfo_ChannelLayout", "Channel layout: {0}"),
                    NormalizePropertyValue(audio.ChannelLayout)),
                new(
                    GetPropertyLabel("MediaInfo_SampleRate", "Sample rate: {0}"),
                    MediaInfoFormatter.FormatSampleRate(audio.SampleRate)),
                new(
                    GetPropertyLabel("MediaInfo_SampleFormat", "Sample format: {0}"),
                    NormalizePropertyValue(audio.SampleFormat)),
                new(
                    GetPropertyLabel("MediaInfo_BitsPerSample", "Bit depth: {0}"),
                    MediaInfoFormatter.FormatBitsPerSample(audio.BitsPerSample)),
                new(
                    GetPropertyLabel("MediaInfo_AudioBitRate", "Bit rate: {0}"),
                    MediaInfoFormatter.FormatBitRate(audio.BitRate))
            };
            AddOptionalProperty(
                details,
                "MediaInfo_CodecProfile",
                "Profile: {0}",
                audio.CodecProfile);
            AddOptionalProperty(
                details,
                "MediaInfo_StreamTitle",
                "Stream title: {0}",
                GetTag(audio.Tags, "title"));
            AddOptionalProperty(
                details,
                "MediaInfo_StreamLanguage",
                "Language: {0}",
                GetTag(audio.Tags, "language", "lang"));
            sections.Add(new PropertySection(
                GetResourceString("LibraryPage_PropertiesDialog_AudioDetails", "Audio stream"),
                "\uE8D6",
                details));
        }

        var title = FirstNonEmptyOrNull(
            GetTag(mediaInfo.Tags, "title"));
        var artist = FirstNonEmptyOrNull(
            GetTag(mediaInfo.PrimaryAudio?.Tags, "artist", "album_artist", "albumartist"),
            GetTag(mediaInfo.Tags, "artist", "album_artist", "albumartist"));
        var album = FirstNonEmptyOrNull(
            GetTag(mediaInfo.PrimaryAudio?.Tags, "album"),
            GetTag(mediaInfo.Tags, "album"));
        var metadataDetails = new List<PropertyDetail>();
        AddOptionalProperty(metadataDetails, "MediaInfo_Title", "Title: {0}", title, wrap: true);
        AddOptionalProperty(metadataDetails, "MediaInfo_Artist", "Artist: {0}", artist, wrap: true);
        AddOptionalProperty(metadataDetails, "MediaInfo_Album", "Album: {0}", album, wrap: true);
        if (metadataDetails.Count > 0)
        {
            sections.Add(new PropertySection(
                GetResourceString("LibraryPage_PropertiesDialog_MetadataDetails", "Media tags"),
                "\uE8EC",
                metadataDetails));
        }

        return sections;
    }

    private void AddOptionalProperty(
        ICollection<PropertyDetail> details,
        string resourceKey,
        string fallback,
        string? value,
        bool wrap = false)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            details.Add(new PropertyDetail(
                GetPropertyLabel(resourceKey, fallback),
                value.Trim(),
                wrap));
        }
    }

    private StackPanel CreatePropertiesDialogContent(
        MediaItemViewModel item,
        string displayTitle,
        string duration,
        string secondaryLabel,
        string secondaryValue,
        string fileSize,
        IReadOnlyList<PropertySection> mediaSections,
        IReadOnlyList<PropertyDetail> fileDetails,
        double contentWidth)
    {
        var content = new StackPanel
        {
            Width = contentWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 14
        };
        var useCompactLayout = contentWidth < 500;
        content.Children.Add(CreatePropertiesHeader(item, displayTitle, contentWidth));

        var summaryCards = new[]
        {
            CreatePropertySummaryCard(
                GetPropertyLabel("LibraryPage_PropertiesDialog_Content_Duration", "Duration: {0}"),
                duration,
                "\uE916"),
            CreatePropertySummaryCard(secondaryLabel, secondaryValue, item.Kind == MediaLibraryItemKind.Video ? "\uE7F4" : "\uE8D6"),
            CreatePropertySummaryCard(
                GetPropertyLabel("LibraryPage_PropertiesDialog_Content_FileSize", "File size: {0}"),
                fileSize,
                "\uE7C3")
        };
        if (useCompactLayout)
        {
            var summary = new StackPanel { Spacing = 8 };
            foreach (var card in summaryCards)
            {
                card.MinHeight = 76;
                summary.Children.Add(card);
            }
            content.Children.Add(summary);
        }
        else
        {
            var summary = new Grid { ColumnSpacing = 12 };
            for (var index = 0; index < summaryCards.Length; index++)
            {
                summary.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(summaryCards[index], index);
                summary.Children.Add(summaryCards[index]);
            }
            content.Children.Add(summary);
        }

        foreach (var section in mediaSections)
        {
            content.Children.Add(CreatePropertySection(
                section.Title,
                section.Glyph,
                section.Details,
                useCompactLayout));
        }

        content.Children.Add(CreatePropertySection(
            GetResourceString("LibraryPage_PropertiesDialog_FileDetails", "File information"),
            "\uE8A5",
            fileDetails,
            useCompactLayout));
        return content;
    }

    private StackPanel CreatePropertiesHeader(
        MediaItemViewModel item,
        string displayTitle,
        double contentWidth)
    {
        var fileName = Path.GetFileName(item.FilePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = displayTitle;
        }
        var title = string.IsNullOrWhiteSpace(displayTitle)
            ? fileName
            : displayTitle;

        var header = new StackPanel
        {
            Width = contentWidth,
            Spacing = 6
        };
        header.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            MaxLines = 0,
            TextTrimming = TextTrimming.None,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsTextSelectionEnabled = true
        });

        if (!string.IsNullOrWhiteSpace(fileName)
            && !string.Equals(fileName, title, StringComparison.OrdinalIgnoreCase))
        {
            header.Children.Add(new TextBlock
            {
                Text = fileName,
                FontSize = 13,
                Foreground = GetPropertiesBrush("TextFillColorSecondaryBrush"),
                MaxLines = 0,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsTextSelectionEnabled = true
            });
        }

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        badges.Children.Add(CreatePropertyBadge(
            item.Kind == MediaLibraryItemKind.Video
                ? GetResourceString("LibraryPage_PropertiesDialog_VideoKind", "Video")
                : GetResourceString("LibraryPage_PropertiesDialog_AudioKind", "Audio")));
        var extension = string.IsNullOrWhiteSpace(item.Extension)
            ? Path.GetExtension(item.FilePath)
            : item.Extension;
        if (!string.IsNullOrWhiteSpace(extension))
        {
            badges.Children.Add(CreatePropertyBadge(extension.TrimStart('.').ToUpperInvariant()));
        }
        header.Children.Add(badges);
        return header;
    }

    private Border CreatePropertyBadge(string text)
    {
        return new Border
        {
            Padding = new Thickness(9, 4, 9, 4),
            Background = GetPropertiesBrush("AccentFillColorSecondaryBrush"),
            CornerRadius = new CornerRadius(10),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = GetPropertiesBrush("TextOnAccentFillColorPrimaryBrush")
            }
        };
    }

    private Border CreatePropertySummaryCard(string label, string value, string glyph)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 18,
            HorizontalAlignment = HorizontalAlignment.Left,
            Foreground = GetPropertiesBrush("AccentTextFillColorPrimaryBrush")
        });
        panel.Children.Add(new TextBlock
        {
            Text = NormalizePropertyValue(value),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = GetPropertiesBrush("TextFillColorSecondaryBrush")
        });
        return new Border
        {
            MinHeight = 84,
            Padding = new Thickness(12),
            Background = GetPropertiesBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = GetPropertiesBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = panel
        };
    }

    private Border CreatePropertySection(
        string title,
        string glyph,
        IReadOnlyList<PropertyDetail> details,
        bool useCompactLayout)
    {
        var content = new StackPanel { Spacing = 0 };
        var heading = new Grid { Margin = new Thickness(0, 0, 0, 10), ColumnSpacing = 10 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        heading.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 17,
            Foreground = GetPropertiesBrush("AccentTextFillColorPrimaryBrush")
        });
        var headingText = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(headingText, 1);
        heading.Children.Add(headingText);
        content.Children.Add(heading);

        for (var index = 0; index < details.Count; index++)
        {
            if (index > 0)
            {
                content.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 2, 0, 2),
                    Background = GetPropertiesBrush("DividerStrokeColorDefaultBrush")
                });
            }
            content.Children.Add(CreatePropertyDetailRow(details[index], useCompactLayout));
        }

        return new Border
        {
            Padding = new Thickness(16, 14, 16, 12),
            Background = GetPropertiesBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = GetPropertiesBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = content
        };
    }

    private Grid CreatePropertyDetailRow(PropertyDetail detail, bool useCompactLayout)
    {
        var row = new Grid
        {
            MinHeight = 34,
            Padding = new Thickness(2, 5, 2, 5),
            ColumnSpacing = useCompactLayout ? 0 : 18,
            RowSpacing = useCompactLayout ? 4 : 0
        };
        if (useCompactLayout)
        {
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        else
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
        }

        var label = new TextBlock
        {
            Text = detail.Label,
            FontSize = 13,
            Foreground = GetPropertiesBrush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Top
        };
        row.Children.Add(label);
        var value = new TextBlock
        {
            Text = NormalizePropertyValue(detail.Value),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            IsTextSelectionEnabled = true,
            TextWrapping = detail.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = detail.Wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Top
        };
        if (useCompactLayout)
        {
            Grid.SetRow(value, 1);
        }
        else
        {
            Grid.SetColumn(value, 1);
        }
        row.Children.Add(value);
        return row;
    }

    private string GetPropertyLabel(string key, string fallback)
    {
        var template = GetResourceString(key, fallback);
        var placeholderIndex = template.IndexOf('{');
        var label = placeholderIndex >= 0 ? template[..placeholderIndex] : template;
        return label.Trim().TrimEnd(':', '：');
    }

    private static string? GetTag(
        IReadOnlyDictionary<string, string>? tags,
        params string[] names)
    {
        if (tags is null)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (tags.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static string? FirstNonEmptyOrNull(params string?[] values)
    {
        return values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value))?.Trim();
    }

    private static string NormalizePropertyValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "--" : value.Trim();
    }

    private static Brush GetPropertiesBrush(string key)
    {
        return Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out var resource) && resource is Brush brush
            ? brush
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private void RefreshMediaList()
    {
        if (SearchBox is null)
        {
            return;
        }

        var sortedItems = _allItems.ToList();
        sortedItems.Sort(CompareMediaItems);
        if (MediaItems.Count != sortedItems.Count || sortedItems.Any(item => !MediaItems.Contains(item)))
        {
            ReconcileMediaItems(sortedItems);
        }
        else
        {
            for (var targetIndex = 0; targetIndex < sortedItems.Count; targetIndex++)
            {
                var currentIndex = MediaItems.IndexOf(sortedItems[targetIndex]);
                if (currentIndex >= 0 && currentIndex != targetIndex)
                {
                    MediaItems.Move(currentIndex, targetIndex);
                }
            }
        }

        TrimSelectionToVisibleItems();
        RestoreSelectionToActiveView();
        OnPropertyChanged(nameof(IsEmpty));
        UpdateContentState();
    }

    private void ReconcileMediaItems(IReadOnlyList<MediaItemViewModel> desiredItems)
    {
        for (var targetIndex = 0; targetIndex < desiredItems.Count; targetIndex++)
        {
            var desiredItem = desiredItems[targetIndex];
            if (targetIndex < MediaItems.Count &&
                ReferenceEquals(MediaItems[targetIndex], desiredItem))
            {
                continue;
            }

            var currentIndex = MediaItems.IndexOf(desiredItem);
            if (currentIndex >= 0)
            {
                MediaItems.Move(currentIndex, targetIndex);
            }
            else
            {
                MediaItems.Insert(targetIndex, desiredItem);
            }
        }

        while (MediaItems.Count > desiredItems.Count)
        {
            MediaItems.RemoveAt(MediaItems.Count - 1);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    private async Task AppendLoadedMediaItemsAsync(
        IReadOnlyList<MediaItemViewModel> items,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return;
        }

        if (MediaItems.Count == 0)
        {
            foreach (var item in items)
            {
                RegisterMediaItem(item);
            }

            var sortedItems = items.ToList();
            sortedItems.Sort(CompareMediaItems);
            ReconcileMediaItems(sortedItems);
            return;
        }

        var addedItems = new List<MediaItemViewModel>(items.Count);
        try
        {
            for (var index = 0; index < items.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = items[index];
                RegisterMediaItem(item);
                addedItems.Add(item);
                var insertionIndex = FindMediaItemInsertionIndex(item);
                MediaItems.Insert(insertionIndex, item);

                if ((index + 1) % 8 == 0)
                {
                    await Task.Yield();
                }
            }
        }
        catch
        {
            foreach (var item in addedItems)
            {
                item.PropertyChanged -= MediaItem_PropertyChanged;
                _allItems.Remove(item);
                MediaItems.Remove(item);
            }

            throw;
        }

    }

    private int FindMediaItemInsertionIndex(MediaItemViewModel item)
    {
        var low = 0;
        var high = MediaItems.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (CompareMediaItems(MediaItems[middle], item) <= 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private int CompareMediaItems(MediaItemViewModel left, MediaItemViewModel right)
    {
        var comparison = _sortField switch
        {
            "Title" => StringComparer.CurrentCulture.Compare(left.Title, right.Title),
            "Duration" => Nullable.Compare(left.Duration, right.Duration),
            "FileSize" => left.FileSize.CompareTo(right.FileSize),
            _ => left.DateAdded.CompareTo(right.DateAdded)
        };
        if (_isSortDescending)
        {
            comparison = -comparison;
        }

        if (comparison != 0)
        {
            return comparison;
        }

        comparison = StringComparer.CurrentCulture.Compare(left.Title, right.Title);
        return comparison != 0 ? comparison : left.Id.CompareTo(right.Id);
    }

    private void UpdateLoadStatus()
    {
        UpdateFooterSummary();
    }

    private void UpdateFooterSummary()
    {
        if (FooterStatusBar is null)
        {
            return;
        }

        var totalCount = Math.Max(_totalMediaItemCount, _allItems.Count);
        SetMediaStatistics(totalCount);
    }

    private void SetMediaStatistics(int totalCount)
    {
        if (FooterStatusBar is null)
        {
            return;
        }

        FooterStatusBar.SetSummary(string.Format(
            CultureInfo.CurrentCulture,
            GetResourceString(ActiveViewKind == MediaLibraryViewKind.Album ? "Album_Count" : "LibraryPage_CategoryOverviewCount", "{0} media items"),
            Math.Max(0, totalCount)));
    }

    private void RegisterMediaItem(MediaItemViewModel item)
    {
        item.SetLayoutBreakpoint(_currentBreakpoint);
        item.SetViewKind(ActiveViewKind);
        item.PropertyChanged += MediaItem_PropertyChanged;
        _allItems.Add(item);
    }

    private void MediaItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MediaItemViewModel.IsSelected) ||
            sender is not MediaItemViewModel item ||
            _isSyncingSelection)
        {
            return;
        }

        _isSyncingSelection = true;
        try
        {
            if (item.IsSelected)
            {
                if (!_selectedItems.Contains(item))
                {
                    _selectedItems.Add(item);
                }

                var activeView = GetActiveView();
                if (MediaItems.Contains(item) && !activeView.SelectedItems.Contains(item))
                {
                    activeView.SelectedItems.Add(item);
                }
            }
            else
            {
                _selectedItems.Remove(item);
                MediaGrid.SelectedItems.Remove(item);
                MediaList.SelectedItems.Remove(item);
            }
        }
        finally
        {
            _isSyncingSelection = false;
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    private void SyncSelectionFromView(SelectionChangedEventArgs e)
    {
        if (_isSyncingSelection)
        {
            return;
        }

        _isSyncingSelection = true;
        try
        {
            foreach (var removedItem in e.RemovedItems.OfType<MediaItemViewModel>())
            {
                removedItem.IsSelected = false;
                _selectedItems.Remove(removedItem);
            }

            foreach (var addedItem in e.AddedItems.OfType<MediaItemViewModel>())
            {
                addedItem.IsSelected = true;
                if (!_selectedItems.Contains(addedItem))
                {
                    _selectedItems.Add(addedItem);
                }
            }
        }
        finally
        {
            _isSyncingSelection = false;
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    private void ClearSelection()
    {
        _isSyncingSelection = true;
        try
        {
            foreach (var item in _selectedItems.ToList())
            {
                item.IsSelected = false;
            }

            _selectedItems.Clear();
            MediaGrid.SelectedItems.Clear();
            MediaList.SelectedItems.Clear();
        }
        finally
        {
            _isSyncingSelection = false;
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    private void TrimSelectionToVisibleItems()
    {
        var visibleItems = MediaItems.ToHashSet();
        foreach (var selectedItem in _selectedItems.ToList())
        {
            if (visibleItems.Contains(selectedItem))
            {
                continue;
            }

            selectedItem.IsSelected = false;
            _selectedItems.Remove(selectedItem);
        }

        OnPropertyChanged(nameof(HasSelection));
    }

    private void RestoreSelectionToActiveView()
    {
        if (MediaGrid is null || MediaList is null)
        {
            return;
        }

        _isSyncingSelection = true;
        try
        {
            MediaGrid.SelectedItems.Clear();
            MediaList.SelectedItems.Clear();

            var activeView = GetActiveView();
            foreach (var item in _selectedItems.Where(MediaItems.Contains))
            {
                activeView.SelectedItems.Add(item);
            }
        }
        finally
        {
            _isSyncingSelection = false;
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    private ListViewBase GetActiveView()
    {
        return ActiveViewKind == MediaLibraryViewKind.List
            ? MediaList
            : MediaGrid;
    }

    private async Task RecordPlayedAsync(MediaItemViewModel item)
    {
        try
        {
            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            await library.RecordPlayedAsync(item.Id);
        }
        catch
        {
            // Playback should not fail just because history persistence failed.
        }
    }

    internal static MediaImportRequest CreateMediaImportRequest(MediaItemViewModel item)
    {
        return new MediaImportRequest
        {
            Media = new MediaItemDraft
            {
                Name = item.Title,
                DateCreated = item.DateAdded,
                Kind = item.Kind,
                Category = item.Category,
                Artist = item.Artist,
                Album = item.Album
            },
            ArtworkFiles = string.IsNullOrWhiteSpace(item.ThumbnailPath)
                ? []
                :
                [
                    new MediaArtworkFileProbeResult
                    {
                        Path = item.ThumbnailPath,
                        IsDerived = true,
                        Kind = MediaArtworkKind.Thumbnail
                    }
                ],
            File = new MediaFileProbeResult
            {
                Path = item.FilePath,
                Attachments = string.IsNullOrWhiteSpace(item.PreferredAttachmentPath)
                    ? []
                    :
                    [
                        new MediaAttachmentFileProbeResult
                        {
                            Path = item.PreferredAttachmentPath,
                            Role = Path.GetExtension(item.PreferredAttachmentPath)
                                .Equals(".lrc", StringComparison.OrdinalIgnoreCase)
                                    ? Koukei.Application.Models.MediaFileRole.Lyrics
                                    : Koukei.Application.Models.MediaFileRole.Subtitle
                        }
                    ],
                Extension = item.Extension,
                ContainerFormat = item.ContainerFormat,
                FileSize = item.FileSize,
                LastModified = TryGetLastModified(item.FilePath),
                Duration = item.Duration,
                Width = item.Width,
                Height = item.Height,
                Streams = item.Streams
            }
        };
    }

    private static PlaybackQueueEntry CreatePlaybackQueueEntry(MediaItemViewModel item)
    {
        return new PlaybackQueueEntry(
            item.Id == Guid.Empty ? null : item.Id,
            item.Title,
            item.FilePath,
            item.Kind,
            item.Artist,
            item.Album,
            item.ThumbnailPath,
            item.PlaybackPosition,
            item.PreferredAttachmentPath, VersionId: item.VersionId, VersionPartId: item.VersionPartId);
    }

    private static PlaybackQueueEntry CreatePlaybackQueueEntry(MediaLibraryItem item)
    {
        return new PlaybackQueueEntry(
            item.Id,
            item.Name,
            item.Path,
            item.Kind,
            item.Artist,
            item.Album,
            item.ThumbnailPath,
            item.PlaybackPosition,
            MediaAttachmentSelector.FindPreferredPath(item.Attachments, item.Kind), VersionId: item.VersionId, VersionPartId: item.VersionPartId);
    }

    private MediaItemViewModel CreateMediaItemViewModel(
        MediaLibraryItem item,
        long fileSize,
        DateTimeOffset? observedLastModified,
        string? preferredAttachmentPath)
    {
        var title = FirstNonEmptyOrNull(
                item.Name,
                Path.GetFileNameWithoutExtension(item.Path))
            ?? string.Empty;

        return new MediaItemViewModel
        {
            Id = item.Id,
            VersionId = item.VersionId, VersionPartId = item.VersionPartId, PrimaryCategory = item.PrimaryCategory,
            Title = title,
            MediaFileId = item.MediaFileId,
            FilePath = item.Path,
            PreferredAttachmentPath = preferredAttachmentPath,
            FileSize = fileSize,
            ContainerFormat = item.ContainerFormat,
            Streams = item.Streams,
            DateAdded = item.DateCreated,
            MetadataRefreshedAt = item.MetadataRefreshedAt,
            FileProbedAt = item.FileProbedAt,
            LastModified = item.LastModified,
            ObservedLastModified = observedLastModified,
            Duration = item.Duration,
            Width = item.Width,
            Height = item.Height,
            Kind = item.Kind,
            Category = item.Category,
            LibraryId = item.LibraryId,
            LibraryIds = item.LibraryIds,
            CollectionId = item.CollectionId,
            SeasonId = item.SeasonId,
            Availability = item.Availability,
            Extension = item.Extension,
            ThumbnailPath = item.ThumbnailPath,
            PosterPath = item.PosterPath,
            ProductionYear = item.ProductionYear,
            CreditPresentationKind = item.CreditPresentationKind,
            Artist = item.Artist,
            Album = item.Album,
            IsLike = item.IsFavorite,
            Rating = item.UserRating,
            PlaybackPosition = item.PlaybackPosition
        };
    }

    private static long TryGetFileSize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return 0L;
        }

        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return 0L;
        }
    }

    private static DateTimeOffset? TryGetLastModified(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> NeedsThumbnailGenerationAsync(MediaItemViewModel item, CancellationToken cancellationToken)
    {
        if (item.Kind is not (MediaLibraryItemKind.Video or MediaLibraryItemKind.Audio or MediaLibraryItemKind.Image))
        {
            return false;
        }

        if (item.Kind == MediaLibraryItemKind.Video)
        {
            if (string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath))
            {
                return false;
            }

            var expectedThumbnailPath = await GetVideoThumbnailCachePathAsync(item.FilePath, cancellationToken);
            return string.IsNullOrWhiteSpace(item.ThumbnailPath) ||
                !string.Equals(item.ThumbnailPath, expectedThumbnailPath, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(item.ThumbnailPath);
        }

        if (item.Kind == MediaLibraryItemKind.Audio)
        {
            if (string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath))
            {
                return false;
            }

            var marker = await GetAudioThumbnailMissingMarkerPathAsync(item.FilePath, cancellationToken);
            if (File.Exists(marker) && File.GetLastWriteTimeUtc(marker) > DateTime.UtcNow.AddHours(-24))
            {
                return !string.IsNullOrWhiteSpace(item.ThumbnailPath);
            }

            return string.IsNullOrWhiteSpace(item.ThumbnailPath) ||
                !await IsCurrentAudioThumbnailCachePathAsync(item.FilePath, item.ThumbnailPath, cancellationToken) ||
                !File.Exists(item.ThumbnailPath);
        }

        if (!string.IsNullOrWhiteSpace(item.ThumbnailPath) && File.Exists(item.ThumbnailPath))
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath);
    }

    private static async Task<string?> TryCreateThumbnailAsync(
        MediaItemViewModel item,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (item.Kind == MediaLibraryItemKind.Audio)
            {
                return await TryCreateAudioThumbnailAsync(item.FilePath, metadata: null, cancellationToken);
            }

            var file = item.StorageFile;
            if (file is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                file = await StorageFile.GetFileFromPathAsync(item.FilePath);
            }

            return await TryCreateThumbnailAsync(file, item.Kind, item.FilePath, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Failed to create thumbnail for '{item.FilePath}': {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> TryCreateThumbnailAsync(
        StorageFile file,
        MediaLibraryItemKind kind,
        string? fallbackPath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (kind == MediaLibraryItemKind.Video)
            {
                var sourcePath = string.IsNullOrWhiteSpace(fallbackPath) ? file.Path : fallbackPath;
                return await TryCreateVideoThumbnailAsync(sourcePath, cancellationToken);
            }

            if (kind == MediaLibraryItemKind.Audio)
            {
                var sourcePath = string.IsNullOrWhiteSpace(fallbackPath) ? file.Path : fallbackPath;
                return await TryCreateAudioThumbnailAsync(sourcePath, metadata: null, cancellationToken);
            }

            var mode = GetThumbnailMode(kind);
            using var thumbnail = await file.GetThumbnailAsync(mode, ThumbnailSize);
            if (thumbnail is null || thumbnail.Size == 0)
            {
                return kind == MediaLibraryItemKind.Image ? fallbackPath : null;
            }

            var sourcePathForKey = string.IsNullOrWhiteSpace(fallbackPath) ? file.Path : fallbackPath;
            var outputPath = (await MediaThumbnailResolver.GetCacheStemAsync(sourcePathForKey,
                new("windows-shell", 1, "shell-thumbnail", (int)ThumbnailSize, (int)ThumbnailSize), cancellationToken)) +
                GetThumbnailFileExtension(thumbnail.ContentType);
            if (thumbnail.Size > 32 * 1024 * 1024) throw new InvalidDataException("Shell thumbnail is too large.");
            thumbnail.Seek(0);
            using var input = thumbnail.AsStreamForRead();
            var bytes = new byte[(int)thumbnail.Size];
            await input.ReadExactlyAsync(bytes, cancellationToken);
            await App.Services.GetRequiredService<IDerivedCacheMaintenanceBus>().PublishAsync(outputPath, bytes, cancellationToken);
            return MediaThumbnailResolver.RecordCacheUse(outputPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Failed to save thumbnail for '{fallbackPath ?? file.Path}': {ex.Message}");
            return kind == MediaLibraryItemKind.Image ? fallbackPath : null;
        }
    }

    private static async Task<string?> TryCreateVideoThumbnailAsync(
        string? sourcePath,
        CancellationToken cancellationToken)
    {
        return await MediaThumbnailResolver.TryCreateVideoAsync(sourcePath, cancellationToken);
    }

    private static async Task<string?> TryCreateAudioThumbnailAsync(
        string? sourcePath,
        AudioFileMetadata? metadata,
        CancellationToken cancellationToken)
    {
        return await MediaThumbnailResolver.TryCreateAudioAsync(
            sourcePath,
            metadata,
            cancellationToken);
    }

    private static ThumbnailMode GetThumbnailMode(MediaLibraryItemKind kind)
    {
        return kind switch
        {
            MediaLibraryItemKind.Video => ThumbnailMode.VideosView,
            MediaLibraryItemKind.Image => ThumbnailMode.PicturesView,
            _ => ThumbnailMode.SingleItem
        };
    }

    private static Task<string> GetVideoThumbnailCachePathAsync(string sourcePath, CancellationToken cancellationToken)
    {
        return VideoThumbnailCache.GetPathAsync(sourcePath, cancellationToken);
    }

    private static Task<bool> IsCurrentAudioThumbnailCachePathAsync(string sourcePath, string? thumbnailPath, CancellationToken cancellationToken)
    {
        return MediaThumbnailResolver.IsCurrentAudioThumbnailAsync(sourcePath, thumbnailPath, cancellationToken);
    }

    private static Task<string> GetAudioThumbnailMissingMarkerPathAsync(string sourcePath, CancellationToken cancellationToken)
    {
        return MediaThumbnailResolver.GetAudioMissingMarkerPathAsync(sourcePath, cancellationToken);
    }

    private static string GetThumbnailFileExtension(string? contentType)
    {
        return contentType?.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/bmp" => ".bmp",
            "image/gif" => ".gif",
            "image/tiff" => ".tiff",
            "image/webp" => ".webp",
            _ => ".jpg"
        };
    }

    internal static async Task<MediaItemViewModel> CreateMediaItemAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        StorageFile? storageFile = null;
        try
        {
            storageFile = await StorageFile.GetFileFromPathAsync(filePath);
        }
        catch
        {
        }

        if (storageFile is not null)
        {
            return await CreateMediaItemAsync(storageFile, cancellationToken: cancellationToken);
        }

        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The media file does not exist.", filePath);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var mediaInfo = await TryGetVideoMediaInfoAsync(info.FullName, cancellationToken)
            ?? throw new InvalidDataException(
                $"FFmpeg could not read media information from '{info.FullName}'.");
        cancellationToken.ThrowIfCancellationRequested();
        var mediaKind = GetProbedMediaKind(mediaInfo, info.FullName);
        var audioMetadata = mediaKind == MediaLibraryItemKind.Audio
            ? await TryGetAudioMetadataAsync(info.FullName, cancellationToken)
            : null;
        var thumbnailPath = mediaKind == MediaLibraryItemKind.Audio
            ? await TryCreateAudioThumbnailAsync(info.FullName, audioMetadata, cancellationToken)
            : null;
        cancellationToken.ThrowIfCancellationRequested();
        return new MediaItemViewModel
        {
            Id = Guid.NewGuid(),
            Title = FirstNonEmptyOrNull(
                    audioMetadata?.Title,
                    mediaInfo.Title,
                    Path.GetFileNameWithoutExtension(info.Name))
                ?? Path.GetFileNameWithoutExtension(info.Name),
            FilePath = info.FullName,
            PreferredAttachmentPath = FindMatchingAttachmentPath(info.FullName, mediaKind),
            FileSize = mediaInfo.FileSize,
            DateAdded = DateTimeOffset.UtcNow,
            Duration = audioMetadata?.Duration ?? mediaInfo.Duration,
            Width = mediaInfo.Video?.Width,
            Height = mediaInfo.Video?.Height,
            Kind = mediaKind,
            Extension = info.Extension,
            ContainerFormat = audioMetadata?.FormatName ?? mediaInfo.ContainerFormat,
            ThumbnailPath = thumbnailPath,
            Artist = audioMetadata?.Artist,
            Album = audioMetadata?.Album,
            Streams = CreateImportedStreams(mediaInfo, audioMetadata)
        };
    }

    private static async Task<MediaItemViewModel> CreateMediaItemAsync(
        StorageFile file,
        string? knownPath = null,
        string? knownName = null,
        CancellationToken cancellationToken = default)
    {
        var fileName = string.IsNullOrWhiteSpace(knownName) ? GetStorageFileName(file) : knownName;
        var filePath = string.IsNullOrWhiteSpace(knownPath) ? GetStorageFilePath(file) : knownPath;
        var fileType = GetStorageFileType(file);
        var extension = string.IsNullOrWhiteSpace(fileType) ? Path.GetExtension(fileName) : fileType;
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = Path.GetExtension(filePath);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var mediaInfo = await TryGetVideoMediaInfoAsync(filePath, cancellationToken)
            ?? throw new InvalidDataException(
                $"FFmpeg could not read media information from '{filePath}'.");
        cancellationToken.ThrowIfCancellationRequested();
        var mediaKind = GetProbedMediaKind(mediaInfo, filePath);
        var audioMetadata = mediaKind == MediaLibraryItemKind.Audio
            ? await TryGetAudioMetadataAsync(filePath, cancellationToken)
            : null;
        var thumbnailPath = mediaKind == MediaLibraryItemKind.Audio
            ? await TryCreateAudioThumbnailAsync(filePath, audioMetadata, cancellationToken)
            : null;
        cancellationToken.ThrowIfCancellationRequested();

        return new MediaItemViewModel
        {
            Id = Guid.NewGuid(),
            StorageFile = file,
            Title = FirstNonEmptyOrNull(
                    audioMetadata?.Title,
                    mediaInfo.Title,
                    Path.GetFileNameWithoutExtension(fileName))
                ?? Path.GetFileNameWithoutExtension(fileName),
            FilePath = filePath,
            PreferredAttachmentPath = FindMatchingAttachmentPath(filePath, mediaKind),
            FileSize = mediaInfo.FileSize,
            DateAdded = DateTimeOffset.UtcNow,
            Duration = audioMetadata?.Duration ?? mediaInfo.Duration,
            Width = mediaInfo.Video?.Width,
            Height = mediaInfo.Video?.Height,
            Kind = mediaKind,
            Extension = extension,
            ContainerFormat = audioMetadata?.FormatName ?? mediaInfo.ContainerFormat,
            ThumbnailPath = thumbnailPath,
            Artist = audioMetadata?.Artist,
            Album = audioMetadata?.Album,
            Streams = CreateImportedStreams(mediaInfo, audioMetadata)
        };
    }

    private static IReadOnlyList<MediaStreamProbeResult> CreateImportedStreams(
        VideoMediaInfo mediaInfo,
        AudioFileMetadata? audioMetadata)
    {
        return mediaInfo.Tracks.Select(track => new MediaStreamProbeResult
        {
            Kind = track.Kind switch
            {
                VideoMediaTrackKind.Video => MediaLibraryStreamKind.Video,
                VideoMediaTrackKind.Audio => MediaLibraryStreamKind.Audio,
                VideoMediaTrackKind.Subtitle => MediaLibraryStreamKind.Subtitle,
                _ => MediaLibraryStreamKind.Unknown
            },
            StreamIndex = track.FfIndex,
            Duration = track.Duration ?? mediaInfo.Duration,
            Codec = track.Kind == VideoMediaTrackKind.Audio ? audioMetadata?.CodecName ?? track.Codec : track.Codec,
            CodecProfile = track.CodecProfile,
            Language = track.Language,
            BitRate = track.Kind == VideoMediaTrackKind.Audio ? audioMetadata?.BitRate ?? track.BitRate : track.BitRate,
            IsDefault = track.IsDefault,
            IsForced = track.IsForced,
            Title = track.Title,
            Width = track.Width,
            Height = track.Height,
            FrameRate = track.FrameRate,
            PixelFormat = track.PixelFormat,
            Rotation = track.Rotation,
            Channels = track.Kind == VideoMediaTrackKind.Audio ? audioMetadata?.ChannelCount ?? track.Channels : track.Channels,
            ChannelLayout = track.ChannelLayout,
            SampleRate = track.Kind == VideoMediaTrackKind.Audio ? audioMetadata?.SampleRate ?? track.SampleRate : track.SampleRate,
            BitDepth = track.Kind == VideoMediaTrackKind.Audio ? audioMetadata?.BitsPerSample ?? track.BitDepth : track.BitDepth
        }).ToArray();
    }

    private static string? FindMatchingAttachmentPath(
        string mediaFilePath,
        MediaLibraryItemKind kind)
    {
        if (string.IsNullOrWhiteSpace(mediaFilePath))
        {
            return null;
        }

        if (kind == MediaLibraryItemKind.Video)
        {
            return VideoSubtitleSidecar.FindMatch(mediaFilePath);
        }

        string[] extensions = kind == MediaLibraryItemKind.Audio
            ? [".lrc"]
            : [];
        foreach (var extension in extensions)
        {
            var candidate = Path.ChangeExtension(mediaFilePath, extension);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private async void UnassignedFilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services is null) return;
        var dialog = new UnassignedFilesDialog(App.Services.GetRequiredService<IServiceScopeFactory>()) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }
    private static MediaLibraryItemKind GetProbedMediaKind(VideoMediaInfo? mediaInfo, string? filePath)
    {
        if (mediaInfo?.VideoTrackCount > 0)
        {
            return MediaLibraryItemKind.Video;
        }

        if (mediaInfo?.AudioTrackCount > 0)
        {
            return MediaLibraryItemKind.Audio;
        }

        throw new InvalidDataException(
            $"FFmpeg did not find a playable audio or video track in '{filePath}'.");
    }

    private static async Task<FfmpegMediaInfo?> TryGetFfmpegMediaInfoAsync(
        string? filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || App.Services is null)
        {
            return null;
        }

        var service = App.Services.GetService<IFfmpegMediaProbe>();
        if (service is null)
        {
            return null;
        }

        try
        {
            return await service.ProbeAsync(filePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FFmpeg property probe failed for '{filePath}': {ex.Message}");
            return null;
        }
    }

    private static async Task<VideoMediaInfo?> TryGetVideoMediaInfoAsync(
        string? filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || App.Services is null)
        {
            return null;
        }

        var service = App.Services.GetService<IVideoMediaInfoService>();
        if (service is null)
        {
            return null;
        }

        try
        {
            return await service.GetMediaInfoAsync(filePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FFmpeg media information probe failed for '{filePath}': {ex.Message}");
            return null;
        }
    }

    private static async Task<AudioFileMetadata?> TryGetAudioMetadataAsync(
        string? filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || App.Services is null)
        {
            return null;
        }

        var service = App.Services.GetService<IAudioMetadataService>();
        if (service is null)
        {
            return null;
        }

        try
        {
            return await service.GetMetadataAsync(filePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FFmpeg audio metadata probe failed for '{filePath}': {ex.Message}");
            return null;
        }
    }

    private static string GetStorageFileName(StorageFile file)
    {
        var localizedName = StaticResourceLoader.GetString("LibraryPage_UnknownFile");
        var unknownFileName = string.IsNullOrWhiteSpace(localizedName)
            ? "Unknown file"
            : localizedName;
        try
        {
            return string.IsNullOrWhiteSpace(file.Name) ? unknownFileName : file.Name;
        }
        catch
        {
            return unknownFileName;
        }
    }

    private static string GetStorageFilePath(StorageFile file)
    {
        try
        {
            return file.Path ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string GetStorageFileType(StorageFile file)
    {
        try
        {
            return file.FileType ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private IReadOnlySet<string> GetCurrentMediaExtensions()
    {
        return _libraryKind switch
        {
            MediaLibraryItemKind.Audio => AudioExtensions,
            MediaLibraryItemKind.Video => VideoExtensions,
            _ => GetSupportedMediaExtensions()
        };
    }

    internal static IReadOnlySet<string> GetSupportedMediaExtensions()
    {
        return AudioExtensions
            .Concat(VideoExtensions)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private bool IsSupportedMediaFileForCurrentView(string filePath)
    {
        return GetCurrentMediaExtensions().Contains(Path.GetExtension(filePath));
    }

    private static MediaItemViewModel? GetMediaItemFromOriginalSource(object originalSource)
    {
        var current = originalSource as DependencyObject;
        while (current is not null)
        {
            if (current is FrameworkElement { Tag: MediaItemViewModel taggedItem })
            {
                return taggedItem;
            }

            if (current is SelectorItem { Content: MediaItemViewModel selectorItem })
            {
                return selectorItem;
            }

            if (current is FrameworkElement { DataContext: MediaItemViewModel dataContextItem })
            {
                return dataContextItem;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static bool HasVisualAncestor<T>(object originalSource)
        where T : DependencyObject
    {
        var current = originalSource as DependencyObject;
        while (current is not null)
        {
            if (current is T)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private bool TryInitializePickerWithMainWindow(object picker, out string errorMessage)
    {
        if (App.MainWindow is not { } window)
        {
            errorMessage = GetResourceString(
                "LibraryPage_FilePickerNoWindow",
                "The file picker could not find the main application window.");
            return false;
        }

        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero)
        {
            errorMessage = GetResourceString(
                "LibraryPage_FilePickerNoWindow",
                "The file picker could not find the main application window.");
            return false;
        }

        try
        {
            InitializeWithWindow.Initialize(picker, hwnd);
        }
        catch (ArgumentException ex)
        {
            errorMessage = string.Format(
                GetResourceString("LibraryPage_FilePickerInitializeFailed", "Failed to initialize the file picker: {0}"),
                ex.Message);
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private string GetResourceString(string key, string fallback)
    {
        try
        {
            var value = _resourceLoader.GetString(key);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load resource '{key}': {ex.Message}");
            return fallback;
        }
    }

    private async Task ShowErrorDialog(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = GetResourceString("LibraryPage_Dialog_CloseButton", "Close"),
            XamlRoot = Content.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private async Task ShowInfoDialog(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = GetResourceString("LibraryPage_Dialog_CloseButton", "Close"),
            XamlRoot = Content.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:D2}:{duration.Seconds:D2}"
            : $"{duration.Minutes}:{duration.Seconds:D2}";
    }

    private static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)Math.Max(bytes, 0);
        var unitIndex = 0;

        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        return unitIndex == 0 ? $"{size:0} {units[unitIndex]}" : $"{size:0.##} {units[unitIndex]}";
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        if (propertyName == nameof(HasSelection))
        {
            UpdateSelectionBar();
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class MediaItemViewModel : INotifyPropertyChanged
{
    public Guid? VersionId { get; set; }
    public Guid? VersionPartId { get; set; }
    public string? PrimaryCategory { get; set; }
    private const int ThumbnailDecodePixelWidth = 320;
    private static readonly ResourceLoader ResourceLoader = new();
    private bool _isLike;
    private bool _isPointerOver;
    private bool _isSelected;
    private bool _isThumbnailSourceRequested;
    private bool _hasPresentedThumbnail;
    private UiBreakpoint _layoutBreakpoint = UiBreakpoint.Expanded;
    private string? _album;
    private string? _artist;
    private MediaLibraryCategory _category;
    private string? _preferredAttachmentPath;
    private string _title = string.Empty;
    private int _rating;
    private string? _thumbnailPath;
    private string? _posterPath;
    private ImageSource? _thumbnailSource;
    private double _gridCardWidth = 220;
    private MediaLibraryViewKind _viewKind = MediaLibraryViewKind.Tile;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid Id { get; set; }
    public Guid? MediaFileId { get; set; }

    public StorageFile? StorageFile { get; set; }

    public string Title
    {
        get => _title;
        set
        {
            var normalizedValue = value?.Trim() ?? string.Empty;
            if (string.Equals(_title, normalizedValue, StringComparison.Ordinal))
            {
                return;
            }

            _title = normalizedValue;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TitleToolTipText));
        }
    }

    public string FilePath { get; set; } = string.Empty;

    public string? PreferredAttachmentPath
    {
        get => _preferredAttachmentPath;
        set
        {
            var normalizedValue = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (string.Equals(
                    _preferredAttachmentPath,
                    normalizedValue,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _preferredAttachmentPath = normalizedValue;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PreferredAttachmentName));
        }
    }

    public string? PreferredAttachmentName => string.IsNullOrWhiteSpace(PreferredAttachmentPath)
        ? null
        : Path.GetFileName(PreferredAttachmentPath);

    public string TitleToolTipText => LongTextToolTip.CreateMediaText(Title, FilePath);

    public string? Artist
    {
        get => _artist;
        set
        {
            if (_artist == value)
            {
                return;
            }

            _artist = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ArtistDisplay));
            OnPropertyChanged(nameof(CardSubtitle));
            OnPropertyChanged(nameof(AudioMetadataVisibility));
        }
    }

    public string? Album
    {
        get => _album;
        set
        {
            if (_album == value)
            {
                return;
            }

            _album = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AlbumDisplay));
        }
    }

    private CreditPresentationKind _creditPresentationKind;
    public CreditPresentationKind CreditPresentationKind
    {
        get => _creditPresentationKind;
        set { if (_creditPresentationKind == value) return; _creditPresentationKind = value; OnPropertyChanged(); OnPropertyChanged(nameof(ManagePeopleText)); OnPropertyChanged(nameof(ArtistDisplay)); }
    }
    public string ManagePeopleText => MediaCreditsText.Manage(CreditPresentationKind);
    public string ArtistDisplay => FormatAudioMetadata(
        CreditPresentationKind switch
        {
            CreditPresentationKind.Book or CreditPresentationKind.AudioBook => "Association_AuthorFormat",
            CreditPresentationKind.Album => "Association_AlbumArtistFormat",
            _ => "MediaInfo_Artist"
        },
        "Artist: {0}",
        Artist,
        "AudioPlayer_UnknownArtist",
        "Unknown artist");

    public string AlbumDisplay => FormatAudioMetadata(
        "MediaInfo_Album",
        "Album: {0}",
        Album,
        "AudioPlayer_UnknownAlbum",
        "Unknown album");

    public long FileSize { get; set; }

    public string? ContainerFormat { get; set; }

    public IReadOnlyList<MediaStreamProbeResult> Streams { get; set; } = [];

    public DateTimeOffset DateAdded { get; set; }

    public DateTimeOffset? MetadataRefreshedAt { get; set; }

    public DateTimeOffset? FileProbedAt { get; set; }

    public DateTimeOffset? LastModified { get; set; }

    public DateTimeOffset? ObservedLastModified { get; set; }

    public TimeSpan? PlaybackPosition { get; set; }

    public TimeSpan? Duration { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    public MediaLibraryItemKind Kind { get; set; }

    public Guid? LibraryId { get; set; }

    public IReadOnlyList<Guid> LibraryIds { get; set; } = [];

    public Guid? CollectionId { get; set; }

    public Guid? SeasonId { get; set; }

    public bool CanRemoveFromLibrary => true;

    public string RemovalToolTip => GetResourceString(
        "LibraryPage_CommandBar_DeleteButton_ToolTip",
        "Remove from the media library");

    public MediaLibraryCategory Category
    {
        get => _category;
        set
        {
            if (_category == value)
            {
                return;
            }

            _category = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StructureActionText));
            OnPropertyChanged(nameof(CollectionActionVisibility));
            OnPropertyChanged(nameof(DetailsVisibility));
            RefreshArtworkSource();
            OnPropertyChanged(nameof(GridArtworkHeight));
            OnPropertyChanged(nameof(GridCardMinHeight));
            OnPropertyChanged(nameof(CardSubtitle));
        }
    }

    public Visibility CategoryActionVisibility => LibraryIds.Count == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility DetailsVisibility => Kind is MediaLibraryItemKind.Video or MediaLibraryItemKind.Audio
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string StructureActionText => Category switch
    {
        MediaLibraryCategory.Music => GetResourceString(
            "LibraryPage_StructureAction_Music",
            "Change album"),
        MediaLibraryCategory.AudioBook => GetResourceString(
            "LibraryPage_StructureAction_AudioBook",
            "Change series"),
        MediaLibraryCategory.RadioEpisode => GetResourceString(
            "LibraryPage_StructureAction_Radio",
            "Change show"),
        MediaLibraryCategory.Movie => GetResourceString(
            "LibraryPage_StructureAction_Movie",
            "Change movie series"),
        MediaLibraryCategory.TvEpisode => GetResourceString(
            "LibraryPage_StructureAction_Tv",
            "Change TV series and season"),
        _ => GetResourceString(
            "LibraryPage_StructureAction_Default",
            "Change grouping")
    };

    public Visibility CollectionActionVisibility => Category is
        MediaLibraryCategory.Music or
        MediaLibraryCategory.AudioBook or
        MediaLibraryCategory.RadioEpisode or
        MediaLibraryCategory.Movie or
        MediaLibraryCategory.TvEpisode
            ? Visibility.Visible
            : Visibility.Collapsed;

    public MediaAvailability Availability { get; set; } = MediaAvailability.Unmanaged;

    public double ListThumbnailWidth => _layoutBreakpoint == UiBreakpoint.Compact
        ? 68
        : Kind == MediaLibraryItemKind.Audio ? 68 : 120;

    public string Extension { get; set; } = string.Empty;

    public int? ProductionYear { get; set; }

    public double GridCardWidth => _gridCardWidth;

    public double GridArtworkHeight => MediaCardLayout.InsetArtworkHeight(_gridCardWidth, _viewKind switch
    {
        MediaLibraryViewKind.Poster => _gridCardWidth * 1.5,
        MediaLibraryViewKind.Album => _gridCardWidth,
        MediaLibraryViewKind.Bookshelf => _gridCardWidth * 1.5,
        MediaLibraryViewKind.Tile => _gridCardWidth * 9 / 16,
        _ => 144
    });

    public double GridCardMinHeight => GridArtworkHeight + 96;

    public void SetGridCardWidth(double width)
    {
        if (Math.Abs(_gridCardWidth - width) < 0.5)
        {
            return;
        }

        _gridCardWidth = width;
        OnPropertyChanged(nameof(GridCardWidth));
        OnPropertyChanged(nameof(GridArtworkHeight));
        OnPropertyChanged(nameof(GridCardMinHeight));
    }

    public void SetViewKind(MediaLibraryViewKind viewKind)
    {
        if (_viewKind == viewKind)
        {
            return;
        }

        _viewKind = viewKind;
        RefreshArtworkSource();
        OnPropertyChanged(nameof(GridArtworkHeight));
        OnPropertyChanged(nameof(GridCardMinHeight));
    }

    public string CardSubtitle => string.Join(" · ", new[]
    {
        string.IsNullOrWhiteSpace(Artist) ? null : Artist, CardDateCaption
    }.Where(value => !string.IsNullOrWhiteSpace(value)));

    private string CardDateCaption => ProductionYear is { } year
        ? year.ToString(CultureInfo.CurrentCulture)
        : Category switch
        {
            MediaLibraryCategory.Movie => GetResourceString("LibraryPage_MediaTypeMovie", "Movie"),
            MediaLibraryCategory.TvEpisode => GetResourceString("LibraryPage_MediaTypeEpisode", "Episode"),
            _ => string.Empty
        };

    public string? PosterPath
    {
        get => _posterPath;
        set
        {
            var normalizedValue = string.IsNullOrWhiteSpace(value) ? null : value;
            if (string.Equals(_posterPath, normalizedValue, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _posterPath = normalizedValue;
            RefreshArtworkSource();
            OnPropertyChanged();
        }
    }

    public string? ThumbnailPath
    {
        get => _thumbnailPath;
        set
        {
            if (_thumbnailPath == value)
            {
                return;
            }

            _thumbnailPath = value;
            RefreshArtworkSource();
            OnPropertyChanged();
        }
    }

    public ImageSource? ThumbnailSource => _thumbnailSource;

    public double ThumbnailOpacity => _thumbnailSource is not null || _hasPresentedThumbnail
        ? 1
        : 0;

    public void ApplySnapshot(MediaItemViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Id = source.Id;
        MediaFileId = source.MediaFileId;
        StorageFile = source.StorageFile;
        Title = source.Title;
        FilePath = source.FilePath;
        PreferredAttachmentPath = source.PreferredAttachmentPath;
        CreditPresentationKind = source.CreditPresentationKind;
        Artist = source.Artist;
        Album = source.Album;
        FileSize = source.FileSize;
        ContainerFormat = source.ContainerFormat;
        Streams = source.Streams;
        DateAdded = source.DateAdded;
        MetadataRefreshedAt = source.MetadataRefreshedAt;
        FileProbedAt = source.FileProbedAt;
        LastModified = source.LastModified;
        ObservedLastModified = source.ObservedLastModified;
        PlaybackPosition = source.PlaybackPosition;
        Duration = source.Duration;
        Width = source.Width;
        Height = source.Height;
        Kind = source.Kind;
        LibraryId = source.LibraryId;
        LibraryIds = source.LibraryIds;
        CollectionId = source.CollectionId;
        SeasonId = source.SeasonId;
        Category = source.Category;
        Availability = source.Availability;
        Extension = source.Extension;
        ThumbnailPath = source.ThumbnailPath;
        PosterPath = source.PosterPath;
        ProductionYear = source.ProductionYear;
        IsLike = source.IsLike;
        Rating = source.Rating;

        OnPropertyChanged(nameof(TitleToolTipText));
        OnPropertyChanged(nameof(FormattedFileSize));
        OnPropertyChanged(nameof(FormattedDuration));
        OnPropertyChanged(nameof(Resolution));
        OnPropertyChanged(nameof(PlaceholderGlyph));
        OnPropertyChanged(nameof(ResolutionVisibility));
        OnPropertyChanged(nameof(AudioMetadataVisibility));
        OnPropertyChanged(nameof(AlbumMetadataVisibility));
        OnPropertyChanged(nameof(KindLabel));
        OnPropertyChanged(nameof(KindLabelVisibility));
        OnPropertyChanged(nameof(ExtendedKindLabelVisibility));
        OnPropertyChanged(nameof(ListThumbnailWidth));
        OnPropertyChanged(nameof(CardSubtitle));
        OnPropertyChanged(nameof(CategoryActionVisibility));
        OnPropertyChanged(nameof(CanRemoveFromLibrary));
        OnPropertyChanged(nameof(RemovalToolTip));
    }

    public void ApplyPersistedFileFacts(
        MediaFileProbeResult probeResult,
        DateTimeOffset probedAt)
    {
        ArgumentNullException.ThrowIfNull(probeResult);

        FileSize = probeResult.FileSize ?? FileSize;
        Duration = probeResult.Duration;
        Width = probeResult.Width;
        Height = probeResult.Height;
        Extension = probeResult.Extension;
        ContainerFormat = probeResult.ContainerFormat;
        Streams = probeResult.Streams;
        LastModified = probeResult.LastModified;
        ObservedLastModified = probeResult.LastModified;
        FileProbedAt = probedAt;
        OnPropertyChanged(nameof(FormattedFileSize));
        OnPropertyChanged(nameof(FormattedDuration));
        OnPropertyChanged(nameof(Resolution));
    }

    public bool HasThumbnail => ThumbnailSource is not null;

    public Visibility NoThumbnailVisibility => HasThumbnail ? Visibility.Collapsed : Visibility.Visible;

    public void EnsureThumbnailSource()
    {
        if (_isThumbnailSourceRequested &&
            (_thumbnailSource is not null || string.IsNullOrWhiteSpace(GetDisplayArtworkPath())))
        {
            return;
        }

        _isThumbnailSourceRequested = true;
        _thumbnailSource = CreateThumbnailSource(GetDisplayArtworkPath());
        if (_thumbnailSource is not null)
        {
            _hasPresentedThumbnail = true;
        }
        OnPropertyChanged(nameof(ThumbnailSource));
        OnPropertyChanged(nameof(ThumbnailOpacity));
        OnPropertyChanged(nameof(HasThumbnail));
        OnPropertyChanged(nameof(NoThumbnailVisibility));
    }

    public void ReleaseThumbnailSource()
    {
        _isThumbnailSourceRequested = false;
        if (_thumbnailSource is null)
        {
            return;
        }

        _thumbnailSource = null;
        OnPropertyChanged(nameof(ThumbnailSource));
        OnPropertyChanged(nameof(ThumbnailOpacity));
        OnPropertyChanged(nameof(HasThumbnail));
        OnPropertyChanged(nameof(NoThumbnailVisibility));
    }

    private static ImageSource? CreateThumbnailSource(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            if (!Uri.TryCreate(path, UriKind.Absolute, out var uri))
            {
                uri = new Uri(Path.GetFullPath(path));
            }

            return new BitmapImage
            {
                DecodePixelWidth = ThumbnailDecodePixelWidth,
                UriSource = uri
            };
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (UriFormatException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    public string PlaceholderGlyph => Kind switch
    {
        MediaLibraryItemKind.Audio => "\uE8D6",
        MediaLibraryItemKind.Image => "\uEB9F",
        _ => "\uE714"
    };

    public string FormattedDuration => Duration is { } duration && duration > TimeSpan.Zero
        ? FormatDuration(duration)
        : "--:--";

    public string Resolution => Width is > 0 && Height is > 0 ? $"{Width}x{Height}" : "--";

    public Visibility ResolutionVisibility => Kind == MediaLibraryItemKind.Video
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility AudioMetadataVisibility => Kind == MediaLibraryItemKind.Audio || !string.IsNullOrWhiteSpace(Artist)
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility AlbumMetadataVisibility =>
        Kind == MediaLibraryItemKind.Audio && (int)_layoutBreakpoint >= (int)UiBreakpoint.Expanded
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility ExtendedMetadataVisibility => (int)_layoutBreakpoint >= (int)UiBreakpoint.Expanded
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility RatingVisibility => (int)_layoutBreakpoint >= (int)UiBreakpoint.Expanded
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility SecondaryActionVisibility => _layoutBreakpoint == UiBreakpoint.Compact
        ? Visibility.Collapsed
        : Visibility.Visible;

    public string FormattedFileSize => FormatFileSize(FileSize);

    public string KindLabel => Kind switch
    {
        MediaLibraryItemKind.Video => GetResourceString("LibraryPage_KindVideo", "Video"),
        MediaLibraryItemKind.Audio => GetResourceString("LibraryPage_KindAudio", "Audio"),
        MediaLibraryItemKind.Image => GetResourceString("LibraryPage_KindImage", "Image"),
        _ => string.IsNullOrWhiteSpace(Extension)
            ? GetResourceString("LibraryPage_KindMedia", "Media")
            : Extension.TrimStart('.').ToUpperInvariant()
    };

    public Visibility KindLabelVisibility => Kind is MediaLibraryItemKind.Video or MediaLibraryItemKind.Audio
        ? Visibility.Collapsed
        : Visibility.Visible;

    public Visibility ExtendedKindLabelVisibility =>
        ExtendedMetadataVisibility == Visibility.Visible
            ? KindLabelVisibility
            : Visibility.Collapsed;

    public void SetLayoutBreakpoint(UiBreakpoint breakpoint)
    {
        if (_layoutBreakpoint == breakpoint)
        {
            return;
        }

        _layoutBreakpoint = breakpoint;
        OnPropertyChanged(nameof(ListThumbnailWidth));
        OnPropertyChanged(nameof(AlbumMetadataVisibility));
        OnPropertyChanged(nameof(ExtendedMetadataVisibility));
        OnPropertyChanged(nameof(RatingVisibility));
        OnPropertyChanged(nameof(SecondaryActionVisibility));
        OnPropertyChanged(nameof(ExtendedKindLabelVisibility));
    }

    private static string FormatAudioMetadata(
        string formatResourceKey,
        string fallbackFormat,
        string? value,
        string unknownResourceKey,
        string fallbackUnknown)
    {
        var format = ResourceLoader.GetString(formatResourceKey);
        if (string.IsNullOrWhiteSpace(format))
        {
            format = fallbackFormat;
        }

        var displayValue = string.IsNullOrWhiteSpace(value)
            ? ResourceLoader.GetString(unknownResourceKey)
            : value.Trim();
        if (string.IsNullOrWhiteSpace(displayValue))
        {
            displayValue = fallbackUnknown;
        }

        return string.Format(format, displayValue);
    }

    public bool IsLike
    {
        get => _isLike;
        set
        {
            if (_isLike == value)
            {
                return;
            }

            _isLike = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LikeText));
            OnPropertyChanged(nameof(LikeIconGlyph));
            OnPropertyChanged(nameof(LikeForegroundBrush));
        }
    }

    public int Rating
    {
        get => _rating;
        set
        {
            if (_rating == value)
            {
                return;
            }

            _rating = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RatingValue));
        }
    }

    public double RatingValue => Rating;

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
            OnPropertyChanged(nameof(CheckBoxOpacity));
            OnPropertyChanged(nameof(IsCheckBoxVisible));
            OnPropertyChanged(nameof(CardActionOpacity));
        }
    }

    public bool IsPointerOver
    {
        get => _isPointerOver;
        set
        {
            if (_isPointerOver == value)
            {
                return;
            }

            _isPointerOver = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CheckBoxOpacity));
            OnPropertyChanged(nameof(IsCheckBoxVisible));
            OnPropertyChanged(nameof(CardActionOpacity));
        }
    }

    public double CheckBoxOpacity => IsPointerOver || IsSelected ? 1.0 : 0.0;

    public bool IsCheckBoxVisible => IsPointerOver || IsSelected;

    public double CardActionOpacity => IsPointerOver ? 1.0 : 0.0;

    public string LikeText => IsLike
        ? GetResourceString("LibraryPage_Unlike", "Unlike")
        : GetResourceString("LibraryPage_Like", "Like");

    public string LikeIconGlyph => IsLike ? "\uEB52" : "\uEB51";

    public Brush LikeForegroundBrush => GetBrush(
        IsLike ? "KoukeiAccentBrush" : "KoukeiAccentBrush");

    private static Brush GetBrush(string resourceKey)
    {
        return Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(resourceKey, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private static string GetResourceString(string key, string fallback)
    {
        var value = ResourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:D2}:{duration.Seconds:D2}"
            : $"{duration.Minutes}:{duration.Seconds:D2}";
    }

    private static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)Math.Max(bytes, 0);
        var unitIndex = 0;

        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        return unitIndex == 0 ? $"{size:0} {units[unitIndex]}" : $"{size:0.##} {units[unitIndex]}";
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private bool PrefersPosterArtwork => _viewKind is
        MediaLibraryViewKind.Poster or MediaLibraryViewKind.Bookshelf;

    private string? GetDisplayArtworkPath() => PrefersPosterArtwork
        ? PosterPath
        : ThumbnailPath;

    private void RefreshArtworkSource()
    {
        _thumbnailSource = _isThumbnailSourceRequested
            ? CreateThumbnailSource(GetDisplayArtworkPath())
            : null;
        if (_thumbnailSource is not null)
        {
            _hasPresentedThumbnail = true;
        }

        OnPropertyChanged(nameof(ThumbnailSource));
        OnPropertyChanged(nameof(ThumbnailOpacity));
        OnPropertyChanged(nameof(HasThumbnail));
        OnPropertyChanged(nameof(NoThumbnailVisibility));
    }
}

public sealed class MediaCategoryCardViewModel : INotifyPropertyChanged
{
    private const int CoverDecodePixelWidth = 480;
    private static readonly ResourceLoader ResourceLoader = new();
    private ImageSource?[] _coverSources = [];
    private int _itemCount;
    private double _cardWidth = 220;

    public MediaCategoryCardViewModel(
        MediaLibraryCategory? category,
        string title,
        string glyph)
    {
        Category = category;
        Title = title;
        Glyph = glyph;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public MediaLibraryCategory? Category { get; }

    public string Title { get; }

    public string Glyph { get; }

    public int ItemCount => _itemCount;

    public double CardWidth => _cardWidth;

    public string ItemCountText => string.Format(
        _itemCount == 1
            ? GetResourceString("LibraryPage_CategoryItemCountSingle", "{0} item")
            : GetResourceString("LibraryPage_CategoryItemCountPlural", "{0} items"),
        _itemCount);

    public string AutomationName => $"{Title}, {ItemCountText}";

    public string AutomationId => Category is { } category
        ? $"MediaCategory_{category}"
        : "MediaCategory_All";

    public string EmptyText => GetResourceString("LibraryPage_CategoryEmpty", "No media yet");

    public ImageSource? Cover1Source => _coverSources.ElementAtOrDefault(0);

    public ImageSource? Cover2Source => _coverSources.ElementAtOrDefault(1);

    public ImageSource? Cover3Source => _coverSources.ElementAtOrDefault(2);

    public ImageSource? Cover4Source => _coverSources.ElementAtOrDefault(3);

    public Visibility PlaceholderVisibility => _coverSources.Length == 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility SingleCoverVisibility => _coverSources.Length == 1
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility DoubleCoverVisibility => _coverSources.Length == 2
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility TripleCoverVisibility => _coverSources.Length == 3
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility QuadCoverVisibility => _coverSources.Length >= 4
        ? Visibility.Visible
        : Visibility.Collapsed;

    public void Update(int itemCount, IReadOnlyList<string> thumbnailPaths)
    {
        _itemCount = Math.Max(0, itemCount);
        _coverSources = thumbnailPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(CreateThumbnailSource)
            .Where(source => source is not null)
            .Take(4)
            .ToArray()!;

        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(ItemCountText));
        OnPropertyChanged(nameof(AutomationName));
        OnPropertyChanged(nameof(Cover1Source));
        OnPropertyChanged(nameof(Cover2Source));
        OnPropertyChanged(nameof(Cover3Source));
        OnPropertyChanged(nameof(Cover4Source));
        OnPropertyChanged(nameof(PlaceholderVisibility));
        OnPropertyChanged(nameof(SingleCoverVisibility));
        OnPropertyChanged(nameof(DoubleCoverVisibility));
        OnPropertyChanged(nameof(TripleCoverVisibility));
        OnPropertyChanged(nameof(QuadCoverVisibility));
    }

    public void SetCardWidth(double width)
    {
        if (Math.Abs(_cardWidth - width) < 0.5)
        {
            return;
        }

        _cardWidth = width;
        OnPropertyChanged(nameof(CardWidth));
    }

    private static ImageSource? CreateThumbnailSource(string path)
    {
        try
        {
            if (!Uri.TryCreate(path, UriKind.Absolute, out var uri))
            {
                uri = new Uri(Path.GetFullPath(path));
            }

            return new BitmapImage
            {
                DecodePixelWidth = CoverDecodePixelWidth,
                UriSource = uri
            };
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (UriFormatException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static string GetResourceString(string key, string fallback)
    {
        var value = ResourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

