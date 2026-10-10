using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Dialogs;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Pages;

public sealed partial class MediaCollectionDetailPage : Page
{
    private const int MemberPageSize = 100;
    private readonly ResourceLoader _resourceLoader = new();
    private CancellationTokenSource? _loadCts;
    private string? _nextMemberCursor;
    private string? _nextSeasonCursor;
    private bool _isLoadingSeasons;
    private int _totalMemberCount;
    private bool _isLoadingMembers;
    private bool _hasLoadError;
    private bool _isCreatingSeason;
    private bool _isSelectingMembers;
    private bool _isRemovingMembers;
    private bool _isShowingSeasonDialog;
    private bool _isDeletingCollection;
    private bool _isDeletingTracks;
    private MediaCollectionDetail? _currentDetail;
    private bool _albumOverviewExpanded;
    private bool _albumOverviewWasTrimmed;

    public MediaCollectionDetailPage()
    {
        InitializeComponent();
        SelectMembersButton.Content = GetResourceString(
            "MediaStructure_SelectMembers",
            "Select");
        RemoveSelectedMembersButton.Content = GetResourceString(
            "MediaStructure_RemoveFromCurrent",
            "Remove from this group");
        CancelMemberSelectionButton.Content = GetResourceString(
            "MediaCollection_CancelAction",
            "Cancel");
        NavigationCacheMode = NavigationCacheMode.Disabled;
    }

    public ObservableCollection<MediaCollectionCardViewModel> Seasons { get; } = [];

    public ObservableCollection<MediaCollectionMemberViewModel> Members { get; } = [];

    public MediaCollectionNavigationRoute? Route { get; private set; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not MediaCollectionNavigationRoute route)
        {
            throw new ArgumentException(
                "A media-collection navigation route is required.",
                nameof(e));
        }

        Route = route;
        _ = LoadDetailAsync(route);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        CancelLoad();
        base.OnNavigatedFrom(e);
    }

    private async Task LoadDetailAsync(MediaCollectionNavigationRoute route)
    {
        CancelLoad();
        _loadCts = new CancellationTokenSource();
        var cancellationToken = _loadCts.Token;
        LoadingOverlay.Visibility = Visibility.Visible;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);
        try
        {
            Koukei.UI.Controls.InfoBarFeedback.Clear(DetailErrorInfoBar);
            ExitMemberSelection();
            Seasons.Clear();
            _nextSeasonCursor = null;
            _isLoadingSeasons = false;
            SeasonsLoadMoreButton.Visibility = Visibility.Collapsed;
            Members.Clear();
            _nextMemberCursor = null;
            _totalMemberCount = 0;
            _hasLoadError = false;
            _currentDetail = null;
            AlbumHeader.Visibility = AlbumActions.Visibility = Visibility.Collapsed;
            LoadingStatusText.Text = GetResourceString(
                "MediaCollection_LoadingDetails",
                "Loading group details...");
            AddMediaButton.Visibility = Visibility.Collapsed;
            CreateSeasonButton.Visibility = Visibility.Collapsed;
            IdentifyMetadataButton.Visibility = Visibility.Collapsed;
            UpdateMetadataButton.Visibility = Visibility.Collapsed;
            MetadataMoreButton.Visibility = Visibility.Collapsed;
            UpdateManagementButtons();

            if (App.DataInitializationException is not null)
            {
                throw new InvalidOperationException(
                    GetResourceString(
                        "MediaCollection_DataUnavailable",
                        "The media database is unavailable."),
                    App.DataInitializationException);
            }

            var services = App.Services ?? throw new InvalidOperationException(
                GetResourceString(
                    "MediaCollection_ServiceUnavailable",
                    "Media collection services are unavailable."));
            using var scope = services.CreateScope();
            var collectionBus = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            var detail = await collectionBus.GetAsync(route.CollectionId, cancellationToken)
                ?? throw new KeyNotFoundException(
                    GetResourceString(
                        "MediaCollection_NotFound",
                        "This collection no longer exists."));

            cancellationToken.ThrowIfCancellationRequested();
            ApplyDetail(detail);
            var credits = await scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>().GetEditorAsync(detail.Id, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            CollectionPeople.SetCredits(credits.Credits, credits.PresentationKind); AlbumPeople.SetCredits(credits.Credits, credits.PresentationKind);

            if (detail.Kind == MediaCollectionKind.TvSeries)
            {
                await LoadSeasonPageAsync(collectionBus, detail.Id, cancellationToken);
                SeasonSection.Visibility = Visibility.Visible;
            }
            else
            {
                SeasonSection.Visibility = Visibility.Collapsed;
            }

            LoadingStatusText.Text = GetResourceString(
                "MediaCollection_LoadingMembers",
                "Loading assigned media...");
            await LoadMemberPageAsync(collectionBus, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _hasLoadError = true;
            ShowDetailError(
                GetResourceString(
                    "MediaCollection_LoadFailedTitle",
                    "Collections could not be loaded"),
                ex.Message);
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            UpdateMemberState();
        }
    }

    private void ApplyDetail(MediaCollectionDetail detail)
    {
        _currentDetail = detail;
        RemoveSelectedMembersButton.Content = detail.Kind == MediaCollectionKind.MusicAlbum ? GetResourceString("Album_MoveTracks", "Move to album") : GetResourceString("MediaStructure_RemoveFromCurrent", "Remove from this group");
        DetailTitle.Text = detail.Name;
        var isAlbum = detail.Kind == MediaCollectionKind.MusicAlbum;
        AlbumHeader.Visibility = AlbumActions.Visibility = isAlbum ? Visibility.Visible : Visibility.Collapsed;
        CollectionActionsScroller.Visibility = MembersTitle.Visibility = isAlbum ? Visibility.Collapsed : Visibility.Visible;
        RootLayout.BannerContent = isAlbum ? null : CollectionBanner;
        RootLayout.SupplementalContent = isAlbum ? null : CollectionSupplemental;
        RootLayout.BodyPaddingMode = isAlbum ? Controls.PageBodyPaddingMode.None : Controls.PageBodyPaddingMode.Horizontal;
        MemberList.Header = isAlbum ? AlbumHeader : null;
        AlbumHeader.ViewportHeight = MemberList.ActualHeight;
        MemberList.Style = isAlbum ? (Style)Resources["AlbumTrackListStyle"] : null;
        MemberList.ItemContainerStyle = isAlbum ? (Style)Resources["AlbumTrackItemStyle"]
            : (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiDetailListItemStyle"];
        _albumFavorite = detail.IsFavorite;
        UpdateAlbumFavoriteButton();
        AlbumPlayButton.IsEnabled = AlbumQueueButton.IsEnabled = false;
        MemberList.ItemTemplate = (DataTemplate)Resources[isAlbum ? "AlbumTrackTemplate" : "CollectionMemberTemplate"];
        DetailKindAndCountText.Text = isAlbum
            ? string.Join(" · ", new[] { string.Join(" / ", detail.Artists), detail.ProductionYear?.ToString(),
                FormatDetailCount(detail), detail.TotalDuration?.ToString(@"h\:mm\:ss") }.Where(value => !string.IsNullOrWhiteSpace(value)))
            : FormatDetailCount(detail);
        AlbumCategoryLink.Content = Koukei.UI.Controls.LibraryFamilyBar.CategoryTitle(MediaLibraryCategory.Music);
        AlbumArtistText.Text = string.Join(" / ", detail.Artists);
        AlbumArtistText.Visibility = detail.Artists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AlbumMetadataText.Text = string.Join(" · ", new[] { detail.ProductionYear?.ToString(),
            FormatDetailCount(detail), detail.TotalDuration?.ToString(@"h\:mm\:ss") }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        _albumOverviewExpanded = _albumOverviewWasTrimmed = false;
        UpdateAlbumOverviewPresentation();
        AlbumOverviewCard.Visibility = string.IsNullOrWhiteSpace(detail.Overview) ? Visibility.Collapsed : Visibility.Visible;
        DetailOverviewText.Text = detail.Overview ?? string.Empty;
        DetailOverviewText.Visibility = string.IsNullOrWhiteSpace(detail.Overview)
            ? Visibility.Collapsed
            : Visibility.Visible;
        MembersTitle.Text = GetMembersTitle(detail.Kind);
        EmptyMembersText.Text = detail.Kind == MediaCollectionKind.TvSeries
            ? GetResourceString(
                "MediaCollection_NoUnseasonedEpisodes",
                "No unseasoned episodes")
            : GetResourceString(
                "MediaCollection_NoMembers",
                "No media has been assigned here.");
        EmptyMembersDescription.Text = detail.Kind == MediaCollectionKind.TvSeries
            ? GetResourceString(
                "MediaCollection_UnseasonedEpisodesDescription",
                "Episodes assigned to a season are shown inside that season. Add media here only for episodes without a season.")
            : GetResourceString(
                "MediaCollection_AddMediaDescription",
                "Choose Add media to select the items that belong here.");
        AddMediaButton.Visibility = Visibility.Visible;
        CreateSeasonButton.Visibility = detail.Kind == MediaCollectionKind.TvSeries
            ? Visibility.Visible
            : Visibility.Collapsed;
        IdentifyMetadataButton.Visibility = Visibility.Visible;
        UpdateMetadataButton.Visibility = Visibility.Visible;
        MetadataMoreButton.Visibility = Visibility.Visible;
        UpdateManagementButtons();

        var labels = detail.GenreNames.Concat(detail.TagNames).Distinct().ToArray();
        DetailGenresText.Text = string.Join(" · ", labels);
        DetailGenresText.Visibility = labels.Length == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        var cover = MediaCollectionCardViewModel.CreateThumbnail(detail.PosterPath, detail.ThumbnailPaths);
        DetailCoverImage.Source = cover;
        DetailCoverImage.Visibility = cover is null ? Visibility.Collapsed : Visibility.Visible;
        DetailCoverPlaceholder.Visibility = cover is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MemberList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        AlbumHeader.ViewportHeight = e.NewSize.Height;
    }

    private void AlbumOverviewText_IsTextTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args)
    {
        if (_albumOverviewExpanded) return;
        _albumOverviewWasTrimmed = sender.IsTextTrimmed;
        AlbumOverviewToggleButton.Visibility = _albumOverviewWasTrimmed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AlbumOverviewToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _albumOverviewExpanded = !_albumOverviewExpanded;
        UpdateAlbumOverviewPresentation();
    }

    private void UpdateAlbumOverviewPresentation()
    {
        AlbumOverviewText.MaxLines = _albumOverviewExpanded ? 0 : 4;
        AlbumOverviewText.TextTrimming = _albumOverviewExpanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        AlbumOverviewToggleIcon.Glyph = _albumOverviewExpanded ? "\uE70E" : "\uE70D";
        var label = _albumOverviewExpanded
            ? GetResourceString("MediaDetail_OverviewCollapseAction", "Collapse overview")
            : GetResourceString("MediaDetail_OverviewExpandAction", "Expand overview");
        AutomationProperties.SetName(AlbumOverviewToggleButton, label);
        ToolTipService.SetToolTip(AlbumOverviewToggleButton, label);
        AlbumOverviewToggleButton.Visibility = _albumOverviewExpanded || _albumOverviewWasTrimmed
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadSeasonPageAsync(IMediaCollectionBus collectionBus, Guid seriesId, CancellationToken token)
    {
        if (_isLoadingSeasons) return;
        _isLoadingSeasons = true;
        SeasonsLoadMoreButton.IsEnabled = false;
        try
        {
            var page = await collectionBus.SearchAsync(new MediaCollectionQuery
            {
                Kind = MediaCollectionKind.TvSeason,
                ParentCollectionId = seriesId,
                SortField = MediaLibrarySortField.SortName,
                SortDirection = SortDirection.Ascending,
                Cursor = _nextSeasonCursor,
                Take = 60
            }, token);
            token.ThrowIfCancellationRequested();
            foreach (var season in page.Items)
                Seasons.Add(new MediaCollectionCardViewModel(season, FormatItemCount(season.ItemCount)));
            _nextSeasonCursor = page.NextCursor;
            SeasonsLoadMoreButton.Visibility = _nextSeasonCursor is null ? Visibility.Collapsed : Visibility.Visible;
            SeasonSectionTitle.Text = string.Format(CultureInfo.CurrentCulture,
                GetResourceString("MediaCollection_SeasonsCount", "Seasons ({0})"), page.TotalCount);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                _isLoadingSeasons = false;
                SeasonsLoadMoreButton.IsEnabled = true;
            }
        }
    }

    private async void SeasonsLoadMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSeasons || _nextSeasonCursor is null ||
            _currentDetail is not { Kind: MediaCollectionKind.TvSeries } detail || _loadCts is null) return;
        var token = _loadCts.Token;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);
        try
        {
            using var scope = App.Services.CreateScope();
            await LoadSeasonPageAsync(scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(), detail.Id, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (token.IsCancellationRequested) return;
            ShowDetailError(GetResourceString("MediaCollection_LoadFailedTitle", "Collections could not be loaded"), exception.Message);
        }
    }

    private async Task LoadMemberPageAsync(
        IMediaCollectionBus collectionBus,
        CancellationToken cancellationToken)
    {
        if (Route is null || _isLoadingMembers)
        {
            return;
        }

        _isLoadingMembers = true;
        MembersLoadMoreButton.IsEnabled = false;
        try
        {
            var page = await collectionBus.GetItemsAsync(new MediaCollectionItemsQuery
            {
                CollectionId = Route.CollectionId,
                DirectMembersOnly = _currentDetail?.Kind == MediaCollectionKind.TvSeries,
                Cursor = _nextMemberCursor,
                Take = MemberPageSize
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var item in page.Items)
            {
                Members.Add(new MediaCollectionMemberViewModel(item));
            }

            _totalMemberCount = page.TotalCount;
            _nextMemberCursor = page.NextCursor;
        }
        finally
        {
            _isLoadingMembers = false;
            MembersLoadMoreButton.IsEnabled = true;
            UpdateMemberState();
        }
    }

    private async void MembersLoadMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingMembers || Route is null || App.Services is null)
        {
            return;
        }

        var cancellationToken = _loadCts?.Token ?? CancellationToken.None;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);
        try
        {
            using var scope = App.Services.CreateScope();
            var collectionBus = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            await LoadMemberPageAsync(collectionBus, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _hasLoadError = true;
            ShowDetailError(
                GetResourceString(
                    "MediaCollection_LoadFailedTitle",
                    "Collections could not be loaded"),
                ex.Message);
        }
    }

    private void AddMediaButton_Click(object sender, RoutedEventArgs e)
    {
        OpenAddMediaBrowser();
    }

    private void OpenAddMediaBrowser()
    {
        if (_currentDetail is not { } detail ||
            Route is null)
        {
            return;
        }

        var collectionId = detail.Kind == MediaCollectionKind.TvSeason
            ? detail.ParentCollectionId
            : detail.Id;
        if (collectionId is null)
        {
            ShowDetailError(
                GetResourceString(
                    "MediaCollection_LoadFailedTitle",
                    "Collections could not be loaded"),
                GetResourceString(
                    "MediaCollection_MissingParentSeries",
                    "This season is not linked to a TV series."));
            return;
        }

        var libraryRoute = Route.LibraryRoute;
        MediaOrganizationWindow.Show(
            new MediaOrganizationNavigationRoute(
                family: libraryRoute.Family,
                category: libraryRoute.Category,
                preferredCollectionId: collectionId.Value,
                preferredSeasonId: detail.Kind == MediaCollectionKind.TvSeason
                    ? detail.Id
                    : null));
    }

    private void CreateSeasonButton_Click(object sender, RoutedEventArgs e)
    {
        _ = CreateSeasonAsync();
    }

    private void IdentifyMetadataButton_Click(object sender, RoutedEventArgs e) =>
        _ = ShowMetadataIdentifyAsync();

    private void EditMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e) =>
        _ = ShowMetadataEditorAsync();

    private void ManageImagesMenuFlyoutItem_Click(object sender, RoutedEventArgs e) =>
        _ = ShowMetadataImagesAsync();

    private void UpdateMetadataButton_Click(object sender, RoutedEventArgs e) =>
        _ = StartMetadataRefreshAsync();

    private async Task ShowMetadataIdentifyAsync()
    {
        if (_currentDetail is not { } detail || App.Services is null || XamlRoot is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);

        try
        {
            using var scope = App.Services.CreateScope();
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var dialog = new MetadataIdentifyDialog(
                metadata,
                detail.Id,
                detail.Name)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            if (dialog.Result is not null && Route is not null)
            {
                await RefreshOrganizationAfterStructureMetadataAsync(detail.Kind);
                await LoadDetailAsync(Route);
                ShowMetadataWarnings(dialog.Result.Warnings);
            }
        }
        catch (Exception ex)
        {
            ShowDetailError(
                GetResourceString("LibraryPage_OnlineMetadataFailedTitle", "Online metadata failed"),
                ex.Message);
        }
    }

    private void Person_Requested(object? sender, Guid id)
    { if (Route is { } route) Frame.Navigate(typeof(PersonDetailPage), new PersonDetailNavigationRoute(id, route.LibraryRoute) { Services = Koukei.UI.Helpers.LibraryServices.Get(this) }); }

    private void ManagePeopleMenu_Click(object sender, RoutedEventArgs e) => ManagePeople_Click(sender, EventArgs.Empty);

    private async void ManagePeople_Click(object? sender, EventArgs e)
    {
        if (_currentDetail is not { } detail || App.Services is null) return;
        if (!await MediaCreditAssociationDialog.EditAsync(this, detail.Id) || !IsLoaded) return;
        try
        {
            using var scope = App.Services.CreateScope();
            var credits = await scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>().GetEditorAsync(detail.Id);
            var updated = await scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(detail.Id);
            if (!IsLoaded) return;
            CollectionPeople.SetCredits(credits.Credits, credits.PresentationKind); AlbumPeople.SetCredits(credits.Credits, credits.PresentationKind);
            if (updated is not null) ApplyDetail(updated);
        }
        catch (Exception ex) { ShowDetailError(GetResourceString("Association_Failed", "Could not load people"), ex.Message); }
    }

    private async Task ShowMetadataEditorAsync()
    {
        if (_currentDetail is not { } detail || App.Services is null || XamlRoot is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);

        try
        {
            using var scope = App.Services.CreateScope();
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var dialog = new MetadataEditorDialog(metadata, detail.Id)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowEditorAsync(this);
            if (dialog.Result is not null && Route is not null)
            {
                await RefreshOrganizationAfterStructureMetadataAsync(detail.Kind);
                await LoadDetailAsync(Route);
            }
        }
        catch (Exception ex)
        {
            ShowDetailError(
                GetResourceString("LibraryPage_MetadataEditFailedTitle", "Could not edit metadata"),
                ex.Message);
        }
    }

    private async Task ShowMetadataImagesAsync()
    {
        if (_currentDetail is not { } detail || App.Services is null || XamlRoot is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);

        try
        {
            using var scope = App.Services.CreateScope();
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var dialog = new MetadataImageManagerDialog(
                metadata,
                detail.Id)
            {
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            if (dialog.Result is not null && Route is not null)
            {
                await LoadDetailAsync(Route);
                ShowMetadataWarnings(dialog.Result.Warnings);
            }
        }
        catch (Exception ex)
        {
            ShowDetailError(
                GetResourceString("LibraryPage_MetadataImagesFailedTitle", "Could not update images"),
                ex.Message);
        }
    }

    private async Task RefreshOrganizationAfterStructureMetadataAsync(
        MediaCollectionKind kind)
    {
        if (App.Services is null || Route is null)
        {
            return;
        }

        var category = kind switch
        {
            MediaCollectionKind.MusicAlbum => MediaLibraryCategory.Music,
            MediaCollectionKind.AudioBookSeries => MediaLibraryCategory.AudioBook,
            MediaCollectionKind.Radio => MediaLibraryCategory.RadioEpisode,
            MediaCollectionKind.MovieSeries => MediaLibraryCategory.Movie,
            MediaCollectionKind.TvSeries or MediaCollectionKind.TvSeason =>
                MediaLibraryCategory.TvEpisode,
            _ => MediaLibraryCategory.Unknown
        };
        if (category == MediaLibraryCategory.Unknown)
        {
            return;
        }

        try
        {
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>()
                .RefreshSuggestionsAsync(new MediaOrganizationRefreshRequest
                {
                    Query = new MediaOrganizationQuery
                    {
                        LibraryId = null,
                        OnlyUnmanaged = false,
                        Categories = [category],
                        Take = 500
                    },
                    Trigger = MediaOrganizationSuggestionTrigger.EvidenceChanged,
                    IncludeOnlineCandidates = false
                });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Failed to refresh structure organization evidence: {ex.Message}");
        }
    }

    private async Task StartMetadataRefreshAsync()
    {
        if (_currentDetail is not { } detail || App.Services is null || XamlRoot is null)
        {
            return;
        }

        var includeChildren = new CheckBox
        {
            Content = GetResourceString(
                "MediaCollection_MetadataIncludeChildren",
                "Also update seasons, episodes, or tracks"),
            IsChecked = true
        };
        var dialog = new ContentDialog
        {
            Title = GetResourceString("MediaCollection_UpdateMetadataTitle", "Update online metadata"),
            Content = includeChildren,
            PrimaryButtonText = GetResourceString("MediaCollection_StartMetadataUpdate", "Start update"),
            CloseButtonText = GetResourceString("MediaCollection_CancelAction", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);

        try
        {
            var controller = App.Services.GetRequiredService<IMetadataRefreshController>();
            await controller.StartAsync(new MetadataRefreshRequest
            {
                CollectionId = detail.Id,
                IncludeChildren = includeChildren.IsChecked == true,
                Mode = MetadataApplyMode.UpdateIdentified,
                ImagePolicy = MetadataImagePolicy.FillMissing,
                AutomaticallyApplyExactMatches = true
            });
            Koukei.UI.Controls.InfoBarFeedback.Show(DetailErrorInfoBar, GetResourceString(
                "MediaCollection_MetadataJobStarted",
                "Online metadata update started"), GetResourceString(
                "MediaCollection_MetadataJobStartedDescription",
                "Progress and items that need confirmation are available in metadata tasks."), InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowDetailError(
                GetResourceString("LibraryPage_OnlineMetadataFailedTitle", "Online metadata failed"),
                ex.Message);
        }
    }

    private async Task CreateSeasonAsync()
    {
        if (_currentDetail is not { Kind: MediaCollectionKind.TvSeries } series ||
            Route is null ||
            _isCreatingSeason ||
            _isLoadingSeasons ||
            _isShowingSeasonDialog ||
            XamlRoot is null)
        {
            return;
        }

        var nextIndex = (int)Math.Clamp((long)(series.MaximumSeasonNumber ?? 0) + 1, 1, int.MaxValue);
        var nameBox = new TextBox
        {
            Header = GetResourceString("MediaCollection_Name", "Name"),
            Text = string.Format(
                CultureInfo.CurrentCulture,
                GetResourceString("MediaCollection_DefaultSeasonName", "Season {0}"),
                nextIndex)
        };
        var indexBox = new NumberBox
        {
            Header = GetResourceString("MediaCollection_SeasonNumber", "Season number"),
            Minimum = 0,
            Maximum = int.MaxValue,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = nextIndex
        };
        var overviewBox = new TextBox
        {
            Header = GetResourceString("MediaCollection_Overview", "Description (optional)"),
            AcceptsReturn = true,
            Height = 88,
            TextWrapping = TextWrapping.Wrap
        };
        var content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                nameBox,
                indexBox,
                overviewBox
            }
        };
        var dialog = new ContentDialog
        {
            Title = GetResourceString("MediaCollection_CreateSeasonDialogTitle", "Create season"),
            Content = content,
            PrimaryButtonText = GetResourceString("MediaCollection_CreateAction", "Create"),
            CloseButtonText = GetResourceString("MediaCollection_CancelAction", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        void UpdateDialogState()
        {
            dialog.IsPrimaryButtonEnabled =
                !string.IsNullOrWhiteSpace(nameBox.Text) &&
                !double.IsNaN(indexBox.Value) &&
                indexBox.Value >= 0 &&
                indexBox.Value <= int.MaxValue &&
                Math.Truncate(indexBox.Value) == indexBox.Value;
        }

        nameBox.TextChanged += (_, _) => UpdateDialogState();
        indexBox.ValueChanged += (_, _) => UpdateDialogState();
        UpdateDialogState();

        _isShowingSeasonDialog = true;
        UpdateManagementButtons();
        ContentDialogResult result;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);
        try
        {
            result = await dialog.ShowAsync();
        }
        finally
        {
            _isShowingSeasonDialog = false;
            UpdateManagementButtons();
        }

        if (result != ContentDialogResult.Primary ||
            string.IsNullOrWhiteSpace(nameBox.Text))
        {
            return;
        }

        _isCreatingSeason = true;
        UpdateManagementButtons();
        Koukei.UI.Controls.InfoBarFeedback.Clear(DetailErrorInfoBar);
        try
        {
            if (App.DataInitializationException is not null)
            {
                throw new InvalidOperationException(
                    GetResourceString(
                        "MediaCollection_DataUnavailable",
                        "The media database is unavailable."),
                    App.DataInitializationException);
            }

            var services = App.Services ?? throw new InvalidOperationException(
                GetResourceString(
                    "MediaCollection_ServiceUnavailable",
                    "Media collection services are unavailable."));
            using var scope = services.CreateScope();
            var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
            var created = await lifecycle.CreateCollectionAsync(
                MediaCollectionKind.TvSeason,
                nameBox.Text.Trim(),
                string.IsNullOrWhiteSpace(overviewBox.Text) ? null : overviewBox.Text.Trim(),
                parentCollectionId: series.Id,
                expectedParentRevision: series.Revision,
                indexNumber: (int)indexBox.Value);

            await LoadDetailAsync(Route);
            if (!_hasLoadError)
            {
                Koukei.UI.Controls.InfoBarFeedback.Show(DetailErrorInfoBar, string.Format(
                    CultureInfo.CurrentCulture,
                    GetResourceString("MediaCollection_CreatedTitle", "Created \"{0}\""),
                    created.Name), GetResourceString(
                    "MediaCollection_SeasonCreatedMessage",
                    "The season is ready for episodes."), InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowDetailError(
                GetResourceString("MediaCollection_CreateSeasonFailedTitle", "The season could not be created"),
                ex.Message);
        }
        finally
        {
            _isCreatingSeason = false;
            UpdateManagementButtons();
        }
    }

    private void UpdateMemberState()
    {
        if (Members.Count == 0 && _isSelectingMembers)
        {
            ExitMemberSelection();
        }

        var isAlbum = _currentDetail?.Kind == MediaCollectionKind.MusicAlbum;
        var showEmpty = !_hasLoadError && !_isLoadingMembers && Members.Count == 0;
        EmptyMembersState.Visibility = !isAlbum && showEmpty ? Visibility.Visible : Visibility.Collapsed;
        AlbumEmptyState.Visibility = isAlbum && showEmpty ? Visibility.Visible : Visibility.Collapsed;
        MemberList.Visibility = isAlbum || Members.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        MembersLoadMoreButton.Visibility =
            !_isLoadingMembers && _nextMemberCursor is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
        AlbumPlayButton.IsEnabled = AlbumQueueButton.IsEnabled = _totalMemberCount > 0;
        UpdateManagementButtons();
        MembersCountText.Text = _currentDetail?.Kind == MediaCollectionKind.MusicAlbum ? string.Format(GetResourceString("Album_TrackCount", "{0} tracks"), _totalMemberCount) : FormatItemCount(_totalMemberCount);
        AutomationProperties.SetName(MembersCountText, MembersCountText.Text);
        SelectMembersButton.Visibility = Members.Count > 0 && !_isSelectingMembers
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateMemberSelectionState();
    }

    private async void MemberList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (_isSelectingMembers || _isDeletingTracks ||
            e.ClickedItem is not MediaCollectionMemberViewModel item ||
            !item.IsPlayable ||
            App.Services is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);

        try
        {
            if (_currentDetail?.Kind == MediaCollectionKind.MusicAlbum)
            {
                await PlayAlbumAsync(item.Id);
                return;
            }
            var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            await coordinator.PlayItemAsync(new PlaybackQueueEntry(
                item.Id,
                item.Name,
                item.FilePath,
                item.Kind,
                item.Artist,
                item.Album,
                item.ThumbnailPath,
                item.PlaybackPosition,
                item.PreferredAttachmentPath));
        }
        catch (Exception ex)
        {
            ShowDetailError(
                GetResourceString(
                    "MediaCollection_PlayFailedTitle",
                    "The media could not be played"),
                ex.Message);
        }
    }

    private async void AlbumPlayButton_Click(object sender, RoutedEventArgs e) => await PlayAlbumAsync();
    private async void AlbumQueueButton_Click(object sender, RoutedEventArgs e) => await PlayAlbumAsync(enqueue: true);
    private async void AlbumShuffleButton_Click(object sender, RoutedEventArgs e) => await PlayAlbumAsync(shuffle: true);

    private void AlbumCategoryLink_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(MediaCategoryPage), new MediaLibraryNavigationRoute(MediaLibraryItemKind.Audio, MediaLibraryCategory.Music));

    private async Task PlayAlbumAsync(Guid? startId = null, bool enqueue = false, bool shuffle = false)
    {
        if (_isDeletingTracks || Route is null || App.Services is null) return;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);
        try
        {
            var token = _loadCts?.Token ?? CancellationToken.None;
            using var scope = App.Services.CreateScope();
            var result = await CollectionPlaybackLoader.LoadAsync(scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(), Route.CollectionId, token);
            if (result.MissingCount > 0)
                Koukei.UI.Controls.InfoBarFeedback.Show(DetailErrorInfoBar, GetResourceString("Album_MissingTitle", "Unavailable tracks"),
                    string.Format(GetResourceString("Album_MissingTracks", "Skipped {0} unavailable tracks."), result.MissingCount), InfoBarSeverity.Warning);
            if (result.Entries.Count == 0) { AlbumPlayButton.IsEnabled = AlbumQueueButton.IsEnabled = false; return; }
            var entries = shuffle ? result.Entries.OrderBy(_ => Random.Shared.Next()).ToList() : result.Entries.ToList();
            var index = startId is null ? 0 : entries.FindIndex(entry => entry.MediaId == startId);
            if (index < 0) return;
            var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            if (enqueue) await coordinator.EnqueuePlaylistAsync(entries, token);
            else await coordinator.PlayPlaylistAsync(entries, index, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowDetailError(GetResourceString("MediaCollection_PlayFailedTitle", "The media could not be played"), ex.Message); }
    }

    private bool _albumFavorite;
    private async void AlbumFavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSavingAlbumFavorite || _currentDetail?.Kind != MediaCollectionKind.MusicAlbum || Route is null || App.Services is null) return;
        _isSavingAlbumFavorite = true;
        UpdateManagementButtons();
        try
        {
            var nextValue = !_albumFavorite;
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().SetFavoriteAsync(Route.CollectionId, nextValue);
            _albumFavorite = nextValue;
            UpdateAlbumFavoriteButton();
            App.Services.GetRequiredService<MediaContentChangeNotifier>().Publish();
        }
        catch (Exception ex) { ShowDetailError(GetResourceString("Cinematic_LoadErrorTitle", "Could not save changes"), ex.Message); }
        finally
        {
            _isSavingAlbumFavorite = false;
            UpdateManagementButtons();
        }
    }

    private bool _isSavingAlbumFavorite;

    private void UpdateAlbumFavoriteButton()
    {
        AlbumFavoriteIcon.Glyph = _albumFavorite ? "\uE735" : "\uEB51";
        var action = _albumFavorite
            ? GetResourceString("Cinematic_RemoveFavorite", "Remove from favorites")
            : GetResourceString("Cinematic_AddFavorite", "Add to favorites");
        AutomationProperties.SetName(AlbumFavoriteButton, action);
        AutomationProperties.SetItemStatus(AlbumFavoriteButton, GetResourceString(
            _albumFavorite ? "Album_FavoritedState" : "Album_NotFavoritedState",
            _albumFavorite ? "Favorited" : "Not favorited"));
        ToolTipService.SetToolTip(AlbumFavoriteButton, action);
    }

    private void MemberDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: MediaCollectionMemberViewModel item } || Route is null)
        {
            return;
        }

        if (item.Category == MediaLibraryCategory.TvEpisode)
        {
            var videoRoute = new VideoDetailNavigationRoute(
                item.Id,
                null,
                Route.LibraryRoute,
                Route.CollectionId);
            Frame.Navigate(typeof(VideoDetailPage), videoRoute);
            return;
        }

        var detailRoute = new MediaDetailNavigationRoute(item.Id, Route.LibraryRoute);
        Frame.Navigate(typeof(MediaDetailPage), detailRoute);
    }

    private void SelectMembersButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRemovingMembers || _isDeletingTracks || Members.Count == 0)
        {
            return;
        }

        _isSelectingMembers = true;
        MemberList.IsItemClickEnabled = false;
        MemberList.SelectionMode = ListViewSelectionMode.Multiple;
        UpdateMemberSelectionState();
        UpdateManagementButtons();
    }

    private void CancelMemberSelectionButton_Click(object sender, RoutedEventArgs e) =>
        ExitMemberSelection();

    private void MemberList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) => UpdateMemberSelectionState();

    private void RemoveSelectedMembersButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDeletingTracks) return;
        if (_currentDetail?.Kind == MediaCollectionKind.MusicAlbum)
        {
            var ids = MemberList.SelectedItems.OfType<MediaCollectionMemberViewModel>().Select(item => item.Id).ToArray();
            MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(MediaLibraryItemKind.Audio, MediaLibraryCategory.Music, ids));
        }
        else _ = RemoveSelectedMembersAsync();
    }

    private void ExitMemberSelection()
    {
        _isSelectingMembers = false;
        if (MemberList is not null)
        {
            if (MemberList.SelectionMode != ListViewSelectionMode.None)
            {
                MemberList.SelectedItems.Clear();
                MemberList.SelectionMode = ListViewSelectionMode.None;
            }

            MemberList.IsItemClickEnabled = true;
        }

        UpdateMemberSelectionState();
        UpdateManagementButtons();
    }

    private void UpdateMemberSelectionState()
    {
        if (MemberSelectionBar is null)
        {
            return;
        }

        MemberSelectionBar.Visibility = _isSelectingMembers
            ? Visibility.Visible
            : Visibility.Collapsed;
        MembersFooter.Visibility = _isSelectingMembers
            ? Visibility.Collapsed
            : Visibility.Visible;
        SelectMembersButton.Visibility = Members.Count > 0 && !_isSelectingMembers
            ? Visibility.Visible
            : Visibility.Collapsed;

        var selectedCount = MemberList?.SelectedItems.Count ?? 0;
        SelectedMembersCountText.Text = string.Format(
            CultureInfo.CurrentCulture,
            GetResourceString(
                "MediaStructure_SelectedCount",
                "{0} selected"),
            selectedCount);
        RemoveSelectedMembersButton.IsEnabled = selectedCount > 0 && !_isRemovingMembers && !_isDeletingTracks;
        DeleteSelectedTracksButton.Visibility = _currentDetail?.Kind == MediaCollectionKind.MusicAlbum
            ? Visibility.Visible : Visibility.Collapsed;
        DeleteSelectedTracksButton.IsEnabled = selectedCount > 0 && !_isRemovingMembers && !_isDeletingTracks;
        CancelMemberSelectionButton.IsEnabled = !_isDeletingTracks;
    }

    private async void DeleteTrackMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MediaCollectionMemberViewModel item })
            await DeleteTracksAsync([item]);
    }

    private async void DeleteSelectedTracksButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSelectingMembers)
            await DeleteTracksAsync(MemberList.SelectedItems.OfType<MediaCollectionMemberViewModel>().ToArray());
    }

    private async Task DeleteTracksAsync(IReadOnlyList<MediaCollectionMemberViewModel> items)
    {
        if (_isDeletingTracks || _isRemovingMembers || _isDeletingCollection ||
            _currentDetail?.Kind != MediaCollectionKind.MusicAlbum || Route is not { } route ||
            _loadCts is not { } loadCts || XamlRoot is null || items.Count == 0 ||
            items.Any(item => item.Category != MediaLibraryCategory.Music)) return;
        var cancellationToken = loadCts.Token;
        _isDeletingTracks = true;
        UpdateMemberSelectionState(); UpdateManagementButtons();
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);
        try
        {
            var result = await MediaDeletionCoordinator.ConfirmAndDeleteAsync(XamlRoot,
                new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = items.Select(item => item.Id).Distinct().ToArray() },
                cancellationToken, "AlbumRemoveTracksConfirmation");
            if (result is null || cancellationToken.IsCancellationRequested) return;
            await LoadDetailAsync(route);
            if (_hasLoadError) return;
            Koukei.UI.Controls.InfoBarFeedback.Show(DetailErrorInfoBar,
                GetResourceString("Album_TracksRemovedTitle", "Media library updated"),
                string.Format(CultureInfo.CurrentCulture, GetResourceString("Album_TracksRemoved", "Removed {0} tracks from the media library. The original files were kept."), result.AffectedCount),
                InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) { ShowDetailError(GetResourceString("LibraryPage_FailedToDeleteDialog_Title", "Failed to remove"), ex.Message); }
        finally { _isDeletingTracks = false; UpdateMemberSelectionState(); UpdateManagementButtons(); }
    }

    private async Task RemoveSelectedMembersAsync()
    {
        if (_isRemovingMembers || !_isSelectingMembers || _currentDetail is not { } detail ||
            Route is not { } route || XamlRoot is null) return;
        var itemIds = MemberList.SelectedItems.OfType<MediaCollectionMemberViewModel>().Select(item => item.Id).Distinct().ToArray();
        if (itemIds.Length == 0) return;
        _isRemovingMembers = true;
        UpdateMemberSelectionState(); UpdateManagementButtons();
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);
        try
        {
            var result = await MediaDeletionCoordinator.ConfirmAndDeleteAsync(XamlRoot, new MediaDeletionRequest
            { Operation = MediaDeletionOperation.CollectionMembership, OwnerId = detail.Id, Ids = itemIds }, _loadCts?.Token ?? CancellationToken.None);
            if (result is null) return;
            await LoadDetailAsync(route);
            if (!_hasLoadError)
                Koukei.UI.Controls.InfoBarFeedback.Show(DetailErrorInfoBar,
                    GetResourceString("MediaStructure_RemoveMembersSucceededTitle", "Grouping updated"),
                    string.Format(CultureInfo.CurrentCulture, GetResourceString("MediaStructure_RemoveMembersSucceeded", "Removed {0} item(s) from this grouping. No media files were deleted."), result.AffectedCount), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowDetailError(GetResourceString("MediaStructure_RemoveMembersFailed", "The selected items could not be removed"), ex.Message); }
        finally { _isRemovingMembers = false; UpdateMemberSelectionState(); UpdateManagementButtons(); }
    }

    private void SeasonGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not MediaCollectionCardViewModel season || Route is null)
        {
            return;
        }

        Frame.Navigate(
            typeof(MediaCollectionDetailPage),
            Route.WithCollection(season.Id));
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateBackToOwner();
    }

    private void NavigateBackToOwner()
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
            return;
        }

        if (Route is not null)
        {
            Frame.Navigate(typeof(MediaCategoryPage), Route.OwnerRoute);
        }
    }

    private async void DeleteCollectionMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDetail is not { } detail || Route is null || App.Services is null || _isDeletingCollection || XamlRoot is null) return;
        _isDeletingCollection = true;
        UpdateManagementButtons();
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(DetailErrorInfoBar);
        try
        {
            var result = await MediaDeletionCoordinator.ConfirmAndDeleteAsync(XamlRoot, new MediaDeletionRequest
            {
                Operation = detail.Kind == MediaCollectionKind.MusicAlbum ? MediaDeletionOperation.LibraryRecords : MediaDeletionOperation.CollectionStructure,
                Ids = [detail.Id]
            }, _loadCts?.Token ?? CancellationToken.None);
            if (result is not null) NavigateBackToOwner();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowDetailError(GetResourceString("MediaCollection_DeleteFailedTitle", "The collection could not be deleted"), ex.Message); }
        finally { _isDeletingCollection = false; UpdateManagementButtons(); }
    }

    private void CancelLoad()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _isLoadingMembers = false;
    }

    private void UpdateManagementButtons()
    {
        var hasDetail = _currentDetail is not null && !_isDeletingTracks && !_isDeletingCollection;
        MemberList.IsEnabled = !_isDeletingTracks && !_isDeletingCollection;
        MembersLoadMoreButton.IsEnabled = !_isDeletingTracks && !_isLoadingMembers;
        AlbumPlayButton.IsEnabled = AlbumQueueButton.IsEnabled = hasDetail && _totalMemberCount > 0;
        AlbumFavoriteButton.IsEnabled = hasDetail && !_isDeletingCollection && !_isSavingAlbumFavorite;
        AddMediaButton.IsEnabled = hasDetail &&
            !_isDeletingCollection &&
            !_isCreatingSeason &&
            !_isRemovingMembers &&
            !_isSelectingMembers &&
            !_isShowingSeasonDialog;
        EmptyAddMediaButton.IsEnabled = hasDetail &&
            !_isDeletingCollection &&
            !_isCreatingSeason &&
            !_isRemovingMembers &&
            !_isShowingSeasonDialog;
        CreateSeasonButton.IsEnabled = _currentDetail?.Kind == MediaCollectionKind.TvSeries &&
            !_isDeletingCollection &&
            !_isCreatingSeason &&
            !_isRemovingMembers &&
            !_isSelectingMembers &&
            !_isShowingSeasonDialog;
        SelectMembersButton.IsEnabled = hasDetail &&
            !_isDeletingCollection &&
            Members.Count > 0 &&
            !_isCreatingSeason &&
            !_isRemovingMembers &&
            !_isShowingSeasonDialog;
        MetadataMoreButton.IsEnabled = hasDetail && !_isDeletingCollection;
        DeleteCollectionMenuFlyoutItem.IsEnabled = hasDetail && !_isDeletingCollection &&
            !_isRemovingMembers && !_isShowingSeasonDialog;
    }

    private void ShowDetailError(string title, string message, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(DetailErrorInfoBar, title, message, InfoBarSeverity.Error, operation: operation);
    }

    private void ShowMetadataWarnings(IReadOnlyList<string> warnings, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        if (warnings.Count == 0)
        {
            return;
        }

        Koukei.UI.Controls.InfoBarFeedback.Show(DetailErrorInfoBar, GetResourceString(
            "LibraryPage_MetadataSavedWithWarningsTitle",
            "Metadata saved with warnings"), string.Join(Environment.NewLine, warnings), InfoBarSeverity.Warning, operation: operation);
    }

    private string FormatDetailCount(MediaCollectionDetail detail)
    {
        if (detail.Kind == MediaCollectionKind.MusicAlbum)
        {
            return string.Format(CultureInfo.CurrentCulture, GetResourceString("Album_TrackCount", "{0} tracks"), detail.ItemCount);
        }

        var kind = GetCollectionKindLabel(detail.Kind);
        if (detail.Kind == MediaCollectionKind.TvSeries)
        {
            return string.Format(
                CultureInfo.CurrentCulture,
                GetResourceString(
                    "MediaCollection_DetailSeriesCount",
                    "{0} · {1} seasons · {2} episodes"),
                kind,
                detail.ChildCollectionCount,
                detail.ItemCount);
        }

        return string.Format(
            CultureInfo.CurrentCulture,
            GetResourceString("MediaCollection_DetailItemCount", "{0} · {1} items"),
            kind,
            detail.ItemCount);
    }

    private string GetCollectionKindLabel(MediaCollectionKind kind) => kind switch
    {
        MediaCollectionKind.MusicAlbum => GetResourceString("MediaCollection_Album", "Album"),
        MediaCollectionKind.AudioBookSeries => GetResourceString("MediaCollection_AudioBookSeriesSingle", "Audiobook series"),
        MediaCollectionKind.Radio => GetResourceString("MediaCollection_RadioShow", "Radio show"),
        MediaCollectionKind.MovieSeries => GetResourceString("MediaCollection_MovieSeriesSingle", "Movie series"),
        MediaCollectionKind.TvSeries => GetResourceString("MediaCollection_TvSeriesSingle", "TV series"),
        MediaCollectionKind.TvSeason => GetResourceString("MediaCollection_Season", "Season"),
        _ => GetResourceString("MediaCollection_Collections", "Collection")
    };

    private string GetMembersTitle(MediaCollectionKind kind) => kind switch
    {
        MediaCollectionKind.MusicAlbum => GetResourceString("MediaCollection_Tracks", "Tracks"),
        MediaCollectionKind.AudioBookSeries => GetResourceString("MediaCollection_Books", "Books"),
        MediaCollectionKind.MovieSeries => GetResourceString("MediaCollection_Movies", "Movies"),
        MediaCollectionKind.TvSeries => GetResourceString(
            "MediaCollection_UnseasonedEpisodes",
            "Unseasoned episodes"),
        _ => GetResourceString("MediaCollection_Episodes", "Episodes")
    };

    private string FormatItemCount(int count) => string.Format(
        CultureInfo.CurrentCulture,
        GetResourceString("MediaCollection_ItemCount", "{0} items"),
        count);

    private string GetResourceString(string key, string fallback)
    {
        var value = _resourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}

public sealed class MediaCollectionMemberViewModel
{
    public MediaCollectionMemberViewModel(MediaLibraryItem item)
    {
        Id = item.Id;
        Name = item.Name;
        FilePath = item.Path;
        PreferredAttachmentPath = MediaAttachmentSelector.FindPreferredPath(item.Attachments, item.Kind);
        Kind = item.Kind;
        Category = item.Category;
        Artist = item.Artist;
        Album = item.Album;
        // Single-disc albums show the track number only; later discs keep the disc prefix.
        var trackLabel = item.TrackNumber is int trackNumber && trackNumber > 0
            ? trackNumber.ToString(CultureInfo.CurrentCulture)
            : "—";
        TrackLabel = item.Category != MediaLibraryCategory.Music ? string.Empty
            : item.DiscNumber > 1 ? $"{item.DiscNumber} · {trackLabel}"
            : trackLabel;
        ThumbnailPath = item.ThumbnailPath;
        PlaybackPosition = item.PlaybackPosition;
        SecondaryText = GetSecondaryText(item);
        DurationText = FormatDuration(item.Duration);
        Glyph = item.Kind == MediaLibraryItemKind.Audio ? "\uE8D6" : "\uE714";
        FavoriteVisibility = item.IsFavorite ? Visibility.Visible : Visibility.Collapsed;
        ThumbnailSource = CreateThumbnail(item.ThumbnailPath);
    }

    public Guid Id { get; }

    public string Name { get; }

    public string FilePath { get; }

    public string? PreferredAttachmentPath { get; }

    public MediaLibraryItemKind Kind { get; }

    public MediaLibraryCategory Category { get; }

    public Visibility DetailsVisibility => Visibility.Visible;

    public string? Artist { get; }

    public string? Album { get; }

    public string TrackLabel { get; }

    public string? ThumbnailPath { get; }

    public TimeSpan? PlaybackPosition { get; }

    public bool IsPlayable => !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);

    public string SecondaryText { get; }

    public string DurationText { get; }

    public string Glyph { get; }

    public Visibility FavoriteVisibility { get; }

    public BitmapImage? ThumbnailSource { get; }

    public Visibility ThumbnailVisibility => ThumbnailSource is null
        ? Visibility.Collapsed
        : Visibility.Visible;

    public Visibility PlaceholderVisibility => ThumbnailSource is null
        ? Visibility.Visible
        : Visibility.Collapsed;

    private static string GetSecondaryText(MediaLibraryItem item)
    {
        var metadata = new[] { item.Artist, item.Album }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        return metadata.Length > 0
            ? string.Join(" · ", metadata)
            : Path.GetFileName(item.Path);
    }

    private static string FormatDuration(TimeSpan? duration)
    {
        if (duration is null || duration <= TimeSpan.Zero)
        {
            return string.Empty;
        }

        return duration.Value.TotalHours >= 1
            ? duration.Value.ToString(@"h\:mm\:ss", CultureInfo.CurrentCulture)
            : duration.Value.ToString(@"m\:ss", CultureInfo.CurrentCulture);
    }

    private static BitmapImage? CreateThumbnail(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return new BitmapImage(new Uri(Path.GetFullPath(path)))
            {
                DecodePixelWidth = 480
            };
        }
        catch
        {
            return null;
        }
    }
}
