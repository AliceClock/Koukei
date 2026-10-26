using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Koukei.UI.Controls;
using Koukei.UI.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.System;

namespace Koukei.UI.Pages;

/// <summary>
/// The common cinematic detail surface for movies, collections, TV series,
/// seasons, and episodes. It intentionally contains no raw file/artwork
/// explorer: those are management concerns, not viewing concerns.
/// </summary>
public sealed partial class MediaDetailPage : Page
{
    private const int CollectionPageSize = 200;
    private sealed record MissingVideoThumbnail(Guid ItemId, string SourcePath);

    private readonly ResourceLoader _resourceLoader = new();
    private readonly List<MediaLibraryItem> _memberItems = [];
    private readonly Dictionary<Guid, MediaItemDetail> _seasonEpisodeDetails = [];
    private readonly Dictionary<Guid, string> _resolvedVideoThumbnailPaths = [];
    private CancellationTokenSource? _loadCts;
    private IReadOnlyList<MediaCollectionSummary> _seriesSeasons = [];
    private ItemsPanelTemplate? _cardPanel;
    private DataTemplate? _cardTemplate;
    private CancellationTokenSource? _thumbnailRepairCts;
    private MediaItemDetail? _detail;
    private long _versionRevision;
    private string? _heroThumbnailPath;
    private string? _videoThumbnailPath;
    private bool _isApplyingUserState;
    private bool _isChangingUserState;
    private DetailTrackChoiceViewModel? _selectedAudioTrack;
    private DetailTrackChoiceViewModel? _selectedSubtitleTrack;
    private PlaybackCoordinator? _trackSelectionCoordinator;
    private bool _overviewExpanded;
    private string? _playText;
    private bool _overviewWasTrimmed;
    private Guid? _selectedFileId;
    private MediaContentChangeNotifier? _contentChangeNotifier;

    public MediaDetailPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Disabled;
        FactsInformationHeading.Text = GetResourceString("MediaDetail_MediaInformation.Text", "Media information");
        VersionInformationHeading.Text = GetResourceString("MediaDetail_VersionInformation.Text", "Version information");
        var videoDetailsLabel = GetResourceString("MediaDetail_VideoDetails.Content", "Video details");
        VersionDetailsButton.Content = videoDetailsLabel;
        AutomationProperties.SetName(VersionDetailsButton, videoDetailsLabel);
        ToolTipService.SetToolTip(VersionDetailsButton, videoDetailsLabel);
        ApplyIdentityLayout();
        // Theme resources update for High Contrast without subscribing to desktop-incompatible WinRT events.
        LogoImage.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) => UpdateLogoVisibility());
        StatePresenter.RetryText = GetResourceString("Common_RetryButton.Content", "Retry");
    }

    public MediaDetailNavigationRoute? Route { get; private set; }


    public ObservableCollection<MediaDetailMemberViewModel> Members { get; } = [];

    public ObservableCollection<MediaDetailMemberViewModel> SimilarItems { get; } = [];

    public ObservableCollection<MediaDetailMemberViewModel> RelatedVideoItems { get; } = [];

    public ObservableCollection<MediaFactViewModel> Facts { get; } = [];

    public ObservableCollection<ExternalLinkViewModel> ExternalLinkItems { get; } = [];

    public ObservableCollection<DetailTrackChoiceViewModel> AudioTrackChoices { get; } = [];

    public ObservableCollection<DetailTrackChoiceViewModel> SubtitleTrackChoices { get; } = [];

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Route = e.Parameter as MediaDetailNavigationRoute ?? throw new ArgumentException(
            "A media detail navigation route is required.", nameof(e));
        SubscribeContentChanges();
        SubscribeTrackSelectionFallback();
        _ = LoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_trackSelectionCoordinator is not null)
        {
            _trackSelectionCoordinator.TrackSelectionFallback -= TrackSelectionCoordinator_TrackSelectionFallback;
            _trackSelectionCoordinator = null;
        }
        if (_contentChangeNotifier is not null)
        {
            _contentChangeNotifier.Changed -= ContentChangeNotifier_Changed;
            _contentChangeNotifier = null;
        }
        CancelLoad();
        base.OnNavigatedFrom(e);
    }

    private async Task LoadAsync()
    {
        if (Route is null)
        {
            return;
        }

        CancelLoad();
        _loadCts = new CancellationTokenSource();
        var cancellationToken = _loadCts.Token;
        ShowLoadingState();
        try
        {
            if (App.DataInitializationException is not null)
            {
                throw new InvalidOperationException(
                    GetResourceString("MediaDetail_DataUnavailable", "The media database is unavailable."),
                    App.DataInitializationException);
            }

            var services = App.Services ?? throw new InvalidOperationException(
                GetResourceString("MediaDetail_ServiceUnavailable", "Media services are unavailable."));
            using var scope = services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var detail = await library.GetDetailAsync(Route.ItemId, cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            if (detail is null)
            {
                throw new KeyNotFoundException(
                    GetResourceString("MediaDetail_NotFound", "This media item is no longer available."));
            }

            if (detail.DetailKind is MediaDetailKind.TvEpisode or MediaDetailKind.Video &&
                RedirectToVideoDetail(detail))
            {
                return;
            }

            _detail = detail;
            _versionRevision = detail.Revision;
            ApplyDetail(detail);
            if (IsCollection(detail.DetailKind))
            {
                await LoadCollectionContentAsync(
                    scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(),
                    library,
                    detail,
                    cancellationToken).ConfigureAwait(true);
            }
            UpdateDetailTemplateSlots();
            await LoadSimilarAsync(library, detail.Id, cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            ShowContentState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowErrorState(
                GetResourceString("MediaDetail_LoadFailed", "The details could not be loaded"),
                ex.Message);
        }
    }

    private void ApplyDetail(MediaItemDetail detail)
    {
        GroupedCredits.Source = null;
        Facts.Clear();
        ExternalLinkItems.Clear();
        AudioTrackChoices.Clear();
        SubtitleTrackChoices.Clear();
        Members.Clear();
        SimilarItems.Clear();
        RelatedVideoItems.Clear();
        _memberItems.Clear();
        _seasonEpisodeDetails.Clear();
        _resolvedVideoThumbnailPaths.Clear();
        _selectedAudioTrack = null;
        _selectedSubtitleTrack = null;
        _selectedFileId = Koukei.UI.Helpers.MediaVersionChoice.Select(detail, Route?.LibraryRoute.Medium)?.Id;
        MembersSection.Visibility = Visibility.Collapsed;
        MembersHeader.Visibility = Visibility.Visible;
        MemberList.Visibility = Visibility.Collapsed;
        EmptyMembersState.Visibility = Visibility.Collapsed;
        MembersPlayButton.Visibility = Visibility.Collapsed;

        HeroTitle.Text = detail.Name;
        HeroOriginalTitle.Text = detail.OriginalTitle ?? string.Empty;
        HeroOriginalTitle.Visibility = string.IsNullOrWhiteSpace(detail.OriginalTitle) ||
            string.Equals(detail.OriginalTitle, detail.Name, StringComparison.CurrentCultureIgnoreCase)
                ? Visibility.Collapsed
                : Visibility.Visible;
        ApplyHeroMetadata(detail);
        HeroCategoryLink.Content = Koukei.UI.Controls.LibraryFamilyBar.CategoryTitle(detail.Category);
        HeroGenres.Text = string.Join(" · ", detail.GenreNames);
        HeroGenres.Visibility = HeroBreadcrumbChevron.Visibility = detail.GenreNames.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        HeroBreadcrumb.Visibility = detail.Kind == MediaLibraryItemKind.Video ? Visibility.Visible : Visibility.Collapsed;

        OverviewText.Text = detail.Overview?.Trim() ?? string.Empty;
        OverviewText.Visibility = string.IsNullOrWhiteSpace(OverviewText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        _overviewExpanded = false;
        OverviewText.MaxLines = 4;
        OverviewText.TextTrimming = TextTrimming.CharacterEllipsis;
        OverviewToggleIcon.Glyph = "\uE70D";
        OverviewToggleButton.Visibility = Visibility.Collapsed;
        TaglineText.Text = detail.Tagline?.Trim() ?? string.Empty;
        TaglineText.Visibility = string.IsNullOrWhiteSpace(TaglineText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        ApplyHeroArtwork(detail);
        ApplyFacts(detail);
        ApplyCredits(detail);
        ApplyExternalLinks(detail);
        UpdateOverviewSectionVisibility();
        ApplyFileControls(detail);
        ApplyUserState(detail);
        ApplyRelatedVideos(detail);
        UpdateDetailTemplateSlots();

        EmptyMembersState.Text = GetResourceString("MediaDetail_NoEpisodesLabel", "No items are available yet.");
        PlayButton.IsEnabled = IsPlayable(detail) || IsCollection(detail.DetailKind);
        UpdateResumeState(detail);
        UpdateMemberCardSizes(ActualWidth);
    }

    /// <summary>A started title resumes from its saved position; 从头播放 offers the beginning instead.</summary>
    private void UpdateResumeState(MediaItemDetail detail)
    {
        _playText ??= PlayButtonText.Text;
        var position = IsCollection(detail.DetailKind) ? null : GetSelectedFile(detail)?.PlaybackPosition;
        var resumable = position is { TotalSeconds: >= 30 } value && (detail.Duration is not { } duration || value < duration * 0.95);
        PlayButtonText.Text = resumable ? GetResourceString("MediaDetail_Resume", "Resume") : _playText;
        PlayResumeText.Text = resumable
            ? string.Format(CultureInfo.CurrentCulture, GetResourceString("MediaDetail_ResumeFromFormat", "from {0}"), FormatClock(position!.Value))
            : string.Empty;
        PlayResumeText.Visibility = RestartButton.Visibility = resumable ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(PlayButton, resumable ? $"{PlayButtonText.Text} {PlayResumeText.Text}" : PlayButtonText.Text);
    }

    private static string FormatClock(TimeSpan value) => value.TotalHours >= 1
        ? value.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
        : value.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    private void HeroCategoryLink_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null) return;
        Frame.Navigate(typeof(MediaCategoryPage), _detail.PrimaryCategory is { } primary
            ? new MediaLibraryNavigationRoute(primary) : new MediaLibraryNavigationRoute(_detail.Kind, _detail.Category));
    }

    private async void RestartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || App.Services is null) return;
        try
        {
            // Starting over discards the saved position of every part, then plays as usual.
            using var scope = App.Services.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var token = _loadCts?.Token ?? CancellationToken.None;
            foreach (var versionId in _detail.Files.Select(file => file.VersionId).OfType<Guid>().Distinct())
            {
                foreach (var part in await files.GetVersionPlaybackAsync(_detail.Id, versionId, token))
                {
                    if (part.PlaybackPosition is { TotalSeconds: > 0 } && part.VersionPartId is { } partId)
                        await library.SetPartPlaybackPositionAsync(_detail.Id, partId, null, token);
                }
            }
        }
        catch (Exception ex)
        {
            ShowActionError(ex.Message);
            return;
        }
        RestartButton.Visibility = PlayResumeText.Visibility = Visibility.Collapsed;
        PlayButtonText.Text = _playText ?? PlayButtonText.Text;
        PlayButton_Click(sender, e);
    }

    private async void DetailEditMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || App.Services is null || XamlRoot is null) return;
        if (!IsCollection(_detail.DetailKind))
        {
            MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(
                family: MediaLibraryItemKind.Video,
                category: _detail.DetailKind == MediaDetailKind.TvEpisode ? MediaLibraryCategory.TvEpisode : null,
                itemIds: [_detail.Id]));
            return;
        }
        using var scope = App.Services.CreateScope();
        var dialog = new MetadataEditorDialog(scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(), _detail.Id) { XamlRoot = XamlRoot };
        await dialog.ShowEditorAsync(this);
    }

    private async void DetailUpdateMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null) return;
        await StartMetadataRefreshAsync(_detail.Id, IsCollection(_detail.DetailKind));
    }

    private async void DetailIdentifyMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || App.Services is null || XamlRoot is null) return;
        using var scope = App.Services.CreateScope();
        var dialog = new MetadataIdentifyDialog(scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(),
            _detail.Id, _detail.Name, _detail.ProductionYear) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }

    private async void DetailManageImages_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || App.Services is null || XamlRoot is null) return;
        using var scope = App.Services.CreateScope();
        var dialog = new MetadataImageManagerDialog(scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(), _detail.Id) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }

    private void DetailOrganize_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null) return;
        MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(
            family: _detail.Kind, category: _detail.Category, itemIds: [_detail.Id]));
    }

    private void ApplyFileControls(MediaItemDetail detail)
    {
        VersionSelector.SetVersions(detail.Files, _selectedFileId, detail.PreferredFileId, Koukei.UI.Helpers.MediaVersionChoice.Select(detail, Route?.LibraryRoute.Medium)?.VersionId);
        if (detail.DetailKind == MediaDetailKind.Movie)
        {
            ClearTrackChoices();
            ApplyMovieVersionVideos(detail);
            return;
        }

        ApplyTrackChoices(detail);
    }

    private void ClearTrackChoices()
    {
        AudioTrackChoices.Clear();
        SubtitleTrackChoices.Clear();
        _selectedAudioTrack = null;
        _selectedSubtitleTrack = null;
        TrackSelector.VideoSummary = string.Empty;
        TrackSelector.ShowAudio = false;
        TrackSelector.ShowSubtitles = false;
        TrackSelector.SelectedAudioItem = null;
        TrackSelector.SelectedSubtitleItem = null;
        TracksCard.Visibility = Visibility.Collapsed;
        UpdateDetailTemplateSlots();
    }

    private void ApplyMovieVersionVideos(MediaItemDetail detail)
    {
        Members.Clear();
        var thumbnailPath = GetExistingArtworkPath(_videoThumbnailPath) ??
            GetExistingArtworkPath(_resolvedVideoThumbnailPaths.GetValueOrDefault(detail.Id));
        var selectedFiles = VersionSelector.SelectedFiles
            .Where(file => file.Role == MediaFileRole.Playable &&
                file.Availability is MediaAvailability.Available or MediaAvailability.Unmanaged &&
                !string.IsNullOrWhiteSpace(file.Path))
            .OrderBy(file => file.PartIndex ?? int.MaxValue)
            .ThenBy(file => file.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        if (selectedFiles.Length == 0)
        {
            MembersSection.Visibility = Visibility.Collapsed;
            MemberList.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var selectedFile in selectedFiles)
        {
            var attachmentPath = detail.Files
                .Where(file => file.OwnerFileId == selectedFile.Id &&
                    file.Role == MediaFileRole.Subtitle &&
                    file.Availability is MediaAvailability.Available or MediaAvailability.Unmanaged)
                .OrderBy(file => file.FileName, StringComparer.CurrentCultureIgnoreCase)
                .Select(file => file.Path)
                .FirstOrDefault();
            Members.Add(new MediaDetailMemberViewModel(
                detail,
                selectedFile,
                CreateImageSource(thumbnailPath, 768),
                thumbnailPath,
                selectedFile.Id == detail.PreferredFileId,
                attachmentPath));
        }
        MembersHeader.Visibility = Visibility.Collapsed;
        MembersSection.Visibility = Visibility.Visible;
        MemberList.Visibility = Visibility.Visible;
        EmptyMembersState.Visibility = Visibility.Collapsed;
        MembersPlayButton.Visibility = Visibility.Collapsed;
        UpdateMemberCardSizes(ActualWidth);
        var thumbnailSourceFile = selectedFiles.FirstOrDefault(file => file.Id == detail.PreferredFileId) ??
            selectedFiles[0];
        StartVideoThumbnailRepair(string.IsNullOrWhiteSpace(thumbnailPath)
            ? [new MissingVideoThumbnail(detail.Id, thumbnailSourceFile.Path)]
            : []);
    }

    private void ApplyRelatedVideos(MediaItemDetail detail)
    {
        RelatedVideoItems.Clear();
        foreach (var related in detail.RelatedVideos)
        {
            RelatedVideoItems.Add(new MediaDetailMemberViewModel(
                related,
                CreateImageSource(related.ThumbnailPath, 768)));
        }
        RelatedVideosTitle.Text = GetResourceString("MediaDetail_RelatedVideosLabel", "Related videos");
        RelatedVideosSection.Visibility = RelatedVideoItems.Count == 0
            && detail.DetailKind is not (MediaDetailKind.Movie or MediaDetailKind.TvSeason)
                ? Visibility.Collapsed
                : Visibility.Visible;
        AddRelatedVideoButton.Visibility = detail.DetailKind is MediaDetailKind.Movie or MediaDetailKind.TvSeason
            ? Visibility.Visible
            : Visibility.Collapsed;
        OrganizeRelatedVideoButton.Visibility = RelatedVideoItems.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void AddRelatedVideoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || App.Services is null) return;
        var result = await App.Services.GetRequiredService<MediaImportDialogService>()
            .OpenRelatedVideoAsync(XamlRoot, _detail.Id);
        if (result.HasChanges) await LoadAsync();
    }

    private void OrganizeRelatedVideoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || RelatedVideoItems.Count == 0) return;
        MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(
            family: MediaLibraryItemKind.Video,
            category: MediaLibraryCategory.OtherVideo,
            itemIds: RelatedVideoItems.Select(item => item.Id).ToArray()));
    }

    private void ApplyHeroArtwork(MediaItemDetail detail)
    {
        var posterPath = FindArtworkPath(detail, MediaArtworkKind.Poster);
        var backdropPath = FindArtworkPath(detail, MediaArtworkKind.Banner) ?? FindArtworkPath(detail, MediaArtworkKind.Backdrop);
        var thumbnailPath = FindArtworkPath(detail, MediaArtworkKind.Thumbnail);
        _heroThumbnailPath = posterPath ?? thumbnailPath ?? backdropPath;
        _videoThumbnailPath = thumbnailPath;
        BackdropImage.Source = CreateImageSource(backdropPath, 1600);
        HeroCoverImage.Source = CreateImageSource(posterPath ?? thumbnailPath, 480);
        LogoImage.Source = CreateImageSource(FindArtworkPath(detail, MediaArtworkKind.Logo), 800);
        UpdateLogoVisibility();

    }

    private void UpdateLogoVisibility()
    {
        var showLogo = LogoImage.Source is not null && LogoImage.Opacity > 0;
        AutomationProperties.SetName(LogoImage, HeroTitle.Text);
        LogoImage.Visibility = showLogo ? Visibility.Visible : Visibility.Collapsed;
        HeroTitle.Visibility = showLogo ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LogoImage_ImageOpened(object sender, RoutedEventArgs e) => UpdateLogoVisibility();

    private void LogoImage_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        LogoImage.Source = null;
        UpdateLogoVisibility();
    }

    private void BackdropImage_ImageFailed(object sender, ExceptionRoutedEventArgs e) => BackdropImage.Source = null;

    private void UpdateVersionSummary()
    {
        var files = VersionSelector.SelectedFiles;
        var isMovie = _detail?.DetailKind == MediaDetailKind.Movie;
        var isSeason = _detail?.DetailKind == MediaDetailKind.TvSeason;
        var hasVersion = (isMovie || isSeason) && files.Count > 0;
        VersionSummaryPanel.Visibility = hasVersion ? Visibility.Visible : Visibility.Collapsed;
        VersionDetailsButton.Visibility = isMovie && hasVersion ? Visibility.Visible : Visibility.Collapsed;
        DetailTemplate.HasVersion = hasVersion || TracksCard.Visibility == Visibility.Visible;
        if (!hasVersion) return;
        var count = isSeason ? Members.Where(item => item.IsEpisode).Select(item => item.Id).Distinct().Count() : files.Count;
        VersionSummaryText.Text = string.Format(CultureInfo.CurrentCulture,
            isSeason ? GetResourceString("MediaDetail_VersionEpisodeCount", "Selected version · {0} episodes")
                : GetResourceString("MediaDetail_VersionFileCount", "Selected version · {0} files"), count);
        var file = files.FirstOrDefault(item => item.Id == VersionSelector.SelectedFileId) ?? files[0];
        var video = file.Streams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Video);
        // A season has no single representative stream; its episode cards retain file-level details.
        VersionTechnicalText.Text = isSeason ? string.Empty : string.Join(" · ", new[]
        {
            file.EditionName, file.VersionLabel,
            video is null ? null : MediaInfoFormatter.FormatResolution(video.Width, video.Height),
            file.Container, video?.Codec
        }.Where(value => !string.IsNullOrWhiteSpace(value) && value != "--"));
        VersionTechnicalText.Visibility = string.IsNullOrWhiteSpace(VersionTechnicalText.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void VersionDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || _detail.DetailKind != MediaDetailKind.Movie) return;
        var file = VersionSelector.SelectedFiles.FirstOrDefault(item => item.Id == VersionSelector.SelectedFileId)
            ?? VersionSelector.SelectedFiles.FirstOrDefault();
        if (file is not null) NavigateVideo(_detail.Id, file.Id, _detail.Id);
    }

    private void ApplyFacts(MediaItemDetail detail)
    {
        AddFact(GetResourceString("MediaDetail_FactGenres", "Genres"), Join(detail.GenreNames));
        AddFact(GetResourceString("MediaDetail_FactDirector", "Director"), JoinPeople(detail.People, MediaCreditRole.Director));
        AddFact(
            detail.DetailKind is MediaDetailKind.TvSeries or MediaDetailKind.TvSeason
                ? GetResourceString("MediaDetail_FactCreator", "Creator")
                : GetResourceString("MediaDetail_FactWriter", "Writer"),
            JoinPeople(
                detail.People,
                detail.DetailKind is MediaDetailKind.TvSeries or MediaDetailKind.TvSeason
                    ? MediaCreditRole.Creator
                    : MediaCreditRole.Writer));
        var studios = detail.Studios.Where(studio => studio.StudioId != Guid.Empty).ToArray();
        StudioLinks.ItemsSource = studios;
        StudioLinksSection.Visibility = studios.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (studios.Length == 0) AddFact(GetResourceString("MediaDetail_FactStudios", "Studios"), Join(detail.StudioNames));
        AddFact(GetResourceString("MediaDetail_FactPremiere", "Released"), detail.PremiereDate?.ToString("d", CultureInfo.CurrentCulture));
        FactsCard.Visibility = Visibility.Visible;
    }

    private void ApplyCredits(MediaItemDetail detail)
    {
        GroupedCredits.Source = MediaCreditPresentation.Group(detail.People).Select(group =>
            new MediaCreditDisplayGroup(MediaCreditsText.Role(group.Role, CreditPresentationKind.Video),
                detail.People.Where(credit => credit.Role == group.Role).OrderBy(credit => credit.SortOrder)
                    .Select(credit => new MediaCreditViewModel(credit.PersonId, credit.DisplayName,
                        credit.RoleName ?? MediaCreditsText.Role(credit.Role, CreditPresentationKind.Video),
                        CreateImageSource(credit.ImagePath, 256))))).ToArray();
        CreditsTitle.Text = GetResourceString("MediaDetail_CastCrewLabel", "Cast & crew");
        CreditsSection.Visibility = Visibility.Visible;
        ManagePeopleButton.Content = MediaCreditsText.Manage(CreditPresentationKind.Video);
    }

    private void ApplyExternalLinks(MediaItemDetail detail)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var externalId in detail.ExternalIds)
        {
            var uri = ResolveExternalUri(detail, externalId);
            if (uri is null || !seen.Add(uri.AbsoluteUri))
            {
                continue;
            }
            ExternalLinkItems.Add(new ExternalLinkViewModel(
                GetExternalLabel(externalId.ProviderKey),
                uri,
                ExternalLinkViewModel.GetProviderKind(externalId.ProviderKey)));
        }

        ExternalLinks.Visibility = ExternalLinkItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ManagePeople_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is { } detail) await MediaCreditAssociationDialog.EditAsync(this, detail.Id);
    }

    private void Credit_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MediaCreditViewModel { PersonId: var id } && id != Guid.Empty && Route is { } route)
            Frame.Navigate(typeof(PersonDetailPage), new PersonDetailNavigationRoute(id, route.LibraryRoute) { Services = Koukei.UI.Helpers.LibraryServices.Get(this) });
    }

    private void StudioLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is HyperlinkButton { Tag: Guid id } && id != Guid.Empty && Route is { } route)
            Frame.Navigate(typeof(StudioDetailPage), new StudioDetailNavigationRoute(id, route.LibraryRoute) { Services = Koukei.UI.Helpers.LibraryServices.Get(this) });
    }

    private void UpdateOverviewSectionVisibility()
    {
        OverviewSection.Visibility = TaglineText.Visibility == Visibility.Visible ||
            OverviewText.Visibility == Visibility.Visible ||
            ExternalLinks.Visibility == Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void ApplyTrackChoices(MediaItemDetail detail)
    {
        AudioTrackChoices.Clear();
        SubtitleTrackChoices.Clear();
        _selectedAudioTrack = null;
        _selectedSubtitleTrack = null;
        var preferredFileId = _selectedFileId ?? detail.PreferredFileId ?? detail.Files
            .FirstOrDefault(file => file.Role == MediaFileRole.Playable)?.Id;
        var selectedFile = detail.Files.FirstOrDefault(file => file.Id == preferredFileId);
        var selectedStreams = selectedFile?.Streams ?? detail.Streams;
        var audioTracks = selectedStreams.Where(stream => stream.Kind == MediaLibraryStreamKind.Audio)
            .OrderBy(stream => stream.StreamIndex).ToArray();
        var subtitleTracks = selectedStreams.Where(stream => stream.Kind == MediaLibraryStreamKind.Subtitle)
            .OrderBy(stream => stream.StreamIndex).ToArray();
        var externalSubtitles = detail.Files
            .Where(file => file.OwnerFileId == preferredFileId &&
                file.Role == MediaFileRole.Subtitle &&
                file.Availability is MediaAvailability.Available or MediaAvailability.Unmanaged)
            .OrderBy(file => file.FileName)
            .ToArray();

        if (audioTracks.Length > 0)
        {
            AudioTrackChoices.Add(DetailTrackChoiceViewModel.DefaultAudio(GetResourceString));
            foreach (var track in audioTracks)
            {
                AudioTrackChoices.Add(DetailTrackChoiceViewModel.Audio(track, GetResourceString));
            }
        }
        TrackSelector.ShowAudio = audioTracks.Length > 0;
        TrackSelector.SelectedAudioItem = AudioTrackChoices.FirstOrDefault();
        _selectedAudioTrack = TrackSelector.SelectedAudioItem as DetailTrackChoiceViewModel;

        SubtitleTrackChoices.Add(DetailTrackChoiceViewModel.SubtitlesOff(GetResourceString));
        if (subtitleTracks.Length > 0)
        {
            SubtitleTrackChoices.Add(DetailTrackChoiceViewModel.DefaultSubtitles(GetResourceString));
            foreach (var track in subtitleTracks)
            {
                SubtitleTrackChoices.Add(DetailTrackChoiceViewModel.Subtitle(track, GetResourceString));
            }
        }
        foreach (var subtitle in externalSubtitles)
        {
            SubtitleTrackChoices.Add(DetailTrackChoiceViewModel.ExternalSubtitle(subtitle, GetResourceString));
        }
        TrackSelector.ShowSubtitles = subtitleTracks.Length > 0 || externalSubtitles.Length > 0;
        var subtitleIndex = subtitleTracks.Any(track => track.IsDefault) ? 1 : 0;
        TrackSelector.SelectedSubtitleItem = SubtitleTrackChoices.ElementAtOrDefault(subtitleIndex);
        _selectedSubtitleTrack = TrackSelector.SelectedSubtitleItem as DetailTrackChoiceViewModel;

        var primaryVideo = selectedStreams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Video);
        TrackSelector.VideoSummary = primaryVideo is null
            ? string.Empty
            : string.Join(" · ", new[]
            {
                MediaInfoFormatter.FormatResolution(primaryVideo.Width, primaryVideo.Height),
                primaryVideo.Codec,
                MediaInfoFormatter.FormatFrameRate(primaryVideo.FrameRate)
            }.Where(value => !string.IsNullOrWhiteSpace(value) && value != "--"));
        TracksCard.Visibility = selectedStreams.Count > 0 || externalSubtitles.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateDetailTemplateSlots();
    }

    private void UpdateDetailTemplateSlots()
    {
        DetailTemplate.HasOverview = OverviewSection.Visibility == Visibility.Visible;
        DetailTemplate.HasFacts = FactsCard.Visibility == Visibility.Visible;
        UpdateVersionSummary();
    }

    private async Task LoadCollectionContentAsync(
        IMediaCollectionBus collections,
        IMediaLibraryBus library,
        MediaItemDetail detail,
        CancellationToken cancellationToken)
    {
        Members.Clear();
        _memberItems.Clear();
        MembersHeader.Visibility = Visibility.Visible;
        MembersTitle.Text = detail.DetailKind switch
        {
            MediaDetailKind.TvSeries => GetResourceString("MediaDetail_SeasonsLabel", "Seasons"),
            MediaDetailKind.TvSeason => GetResourceString("MediaDetail_EpisodesLabel", "Episodes"),
            MediaDetailKind.MovieSeries => GetResourceString("MediaDetail_MoviesLabel", "Movies"),
            _ => GetResourceString("MediaDetail_EpisodesLabel", "Episodes")
        };

        UseEpisodeRows(false);
        SeasonTabs.Visibility = Visibility.Collapsed;
        if (detail.DetailKind == MediaDetailKind.TvSeries)
        {
            var seasons = await GetAllSeasonsAsync(collections, detail.Id, cancellationToken).ConfigureAwait(true);
            _seriesSeasons = seasons;
            if (seasons.Count > 0)
            {
                // Seasons become tabs; the first season's episodes are listed right away.
                BuildSeasonTabs(seasons);
                await LoadSeriesSeasonAsync(collections, library, seasons[0], cancellationToken).ConfigureAwait(true);
                MembersTitle.Text = GetResourceString("MediaDetail_EpisodesLabel", "Episodes");
            }
        }
        else
        {
            var items = await GetAllCollectionItemsAsync(collections, detail.Id, cancellationToken)
                .ConfigureAwait(true);
            _memberItems.AddRange(items);
            if (detail.DetailKind == MediaDetailKind.TvSeason)
            {
                await LoadSeasonVersionContentAsync(library, items, cancellationToken).ConfigureAwait(true);
            }
            else
            {
                for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
                {
                    var item = items[itemIndex];
                    Members.Add(new MediaDetailMemberViewModel(
                        item,
                        CreateImageSource(
                            item.ThumbnailPath ?? item.PosterPath,
                            item.Category == MediaLibraryCategory.TvEpisode ? 768 : 480),
                        itemIndex + 1,
                        playInOwnerSequence: true));
                }
            }
        }

        if (detail.DetailKind == MediaDetailKind.TvSeason)
        {
            UseEpisodeRows(true);
        }

        var usesTitlelessVideoLayout = detail.DetailKind == MediaDetailKind.TvSeason;
        MembersHeader.Visibility = usesTitlelessVideoLayout
            ? Visibility.Collapsed
            : Visibility.Visible;
        MembersSection.Visibility = Visibility.Visible;
        EmptyMembersState.Visibility = Members.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MemberList.Visibility = Members.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        MembersPlayButton.Visibility = !usesTitlelessVideoLayout && Members.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        PlayButton.IsEnabled = Members.Count > 0 || IsPlayable(detail);
    }

    private void BuildSeasonTabs(IReadOnlyList<MediaCollectionSummary> seasons)
    {
        SeasonTabs.Items.Clear();
        foreach (var season in seasons)
        {
            var tab = new SelectorBarItem { Text = season.Name, Tag = season };
            AutomationProperties.SetName(tab, season.Name);
            SeasonTabs.Items.Add(tab);
        }

        SeasonTabs.Tag = true; // suppress the selection handler while selecting the first tab
        SeasonTabs.SelectedItem = SeasonTabs.Items[0];
        SeasonTabs.Tag = null;
        SeasonTabs.Visibility = seasons.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadSeriesSeasonAsync(
        IMediaCollectionBus collections,
        IMediaLibraryBus library,
        MediaCollectionSummary season,
        CancellationToken cancellationToken)
    {
        var episodes = await GetAllCollectionItemsAsync(collections, season.Id, cancellationToken).ConfigureAwait(true);
        _memberItems.Clear();
        _memberItems.AddRange(episodes);
        await LoadSeasonVersionContentAsync(library, episodes, cancellationToken).ConfigureAwait(true);
        UseEpisodeRows(true);
        MembersHeader.Visibility = Visibility.Visible;
    }

    private async void SeasonTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.Tag is not null || sender.SelectedItem?.Tag is not MediaCollectionSummary season || App.Services is null)
        {
            return;
        }

        try
        {
            using var scope = App.Services.CreateScope();
            await LoadSeriesSeasonAsync(
                scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(),
                scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(),
                season,
                _loadCts?.Token ?? CancellationToken.None);
            EmptyMembersState.Visibility = Members.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MemberList.Visibility = Members.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Episodes are listed as rows; seasons, movies and related videos stay a card strip.</summary>
    private void UseEpisodeRows(bool rows)
    {
        _cardPanel ??= MemberList.ItemsPanel;
        _cardTemplate ??= MemberList.ItemTemplate;
        MemberList.ItemsPanel = rows ? (ItemsPanelTemplate)Resources["EpisodeRowsPanel"] : _cardPanel;
        MemberList.ItemTemplate = rows ? (DataTemplate)Resources["EpisodeRowTemplate"] : _cardTemplate;
        MemberList.ItemContainerStyle = rows ? (Style)Resources["EpisodeRowContainerStyle"] : (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiShelfItemContainerStyle"];
        ScrollViewer.SetHorizontalScrollMode(MemberList, rows ? ScrollMode.Disabled : ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(MemberList, rows ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private async Task LoadSeasonVersionContentAsync(
        IMediaLibraryBus library,
        IReadOnlyList<MediaLibraryItem> episodes,
        CancellationToken cancellationToken)
    {
        _seasonEpisodeDetails.Clear();
        foreach (var episode in episodes)
        {
            var episodeDetail = await library.GetDetailAsync(episode.Id, cancellationToken).ConfigureAwait(true);
            if (episodeDetail is not null)
            {
                _seasonEpisodeDetails[episode.Id] = episodeDetail;
            }
        }

        // Versions belong to each episode; matching labels do not create a season-wide version.
        VersionSelector.SetVersions(Array.Empty<MediaFileSummary>(), null, null);
        _selectedFileId = null;
        ApplySeasonVersionVideos(episodes);
    }

    private void ApplySeasonVersionVideos(IReadOnlyList<MediaLibraryItem> episodes)
    {
        Members.Clear();
        MembersHeader.Visibility = Visibility.Collapsed;

        var missingThumbnails = new List<MissingVideoThumbnail>();
        for (var episodeIndex = 0; episodeIndex < episodes.Count; episodeIndex++)
        {
            var episode = episodes[episodeIndex];
            if (!_seasonEpisodeDetails.TryGetValue(episode.Id, out var episodeDetail))
            {
                continue;
            }

            var selectedFiles = MediaVersionGroups.DefaultFiles(episodeDetail.Files
                .Where(file => file.Role == MediaFileRole.Playable &&
                    file.Availability is MediaAvailability.Available or MediaAvailability.Unmanaged),
                episodeDetail.PreferredFileId).ToArray();
            var thumbnailPath = GetExistingArtworkPath(episode.ThumbnailPath) ??
                GetExistingArtworkPath(_resolvedVideoThumbnailPaths.GetValueOrDefault(episode.Id));
            foreach (var selectedFile in selectedFiles)
            {
                Members.Add(new MediaDetailMemberViewModel(
                    episode,
                    selectedFile,
                    CreateImageSource(thumbnailPath, 768),
                    episodeIndex + 1,
                FindPreferredAttachmentPath(episodeDetail, selectedFile.Id)));
            }

            if (string.IsNullOrWhiteSpace(thumbnailPath) && selectedFiles.Length > 0)
            {
                missingThumbnails.Add(new MissingVideoThumbnail(episode.Id, selectedFiles[0].Path));
            }
        }
        StartVideoThumbnailRepair(missingThumbnails);
    }

    private void StartVideoThumbnailRepair(IReadOnlyList<MissingVideoThumbnail> missingThumbnails)
    {
        _thumbnailRepairCts?.Cancel();
        _thumbnailRepairCts?.Dispose();
        _thumbnailRepairCts = null;
        if (missingThumbnails.Count == 0 || App.Services is null)
        {
            return;
        }

        _thumbnailRepairCts = _loadCts is null
            ? new CancellationTokenSource()
            : CancellationTokenSource.CreateLinkedTokenSource(_loadCts.Token);
        _ = RepairVideoThumbnailsAsync(missingThumbnails, _thumbnailRepairCts.Token);
    }

    private async Task RepairVideoThumbnailsAsync(
        IReadOnlyList<MissingVideoThumbnail> missingThumbnails,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = App.Services!.CreateScope();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            foreach (var missing in missingThumbnails.DistinctBy(item => item.ItemId))
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var thumbnailPath = await MediaThumbnailResolver.TryCreateVideoAsync(
                        missing.SourcePath,
                        cancellationToken);
                    if (string.IsNullOrWhiteSpace(thumbnailPath))
                    {
                        continue;
                    }

                    await files.SetThumbnailFileAsync(missing.ItemId, thumbnailPath, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    _resolvedVideoThumbnailPaths[missing.ItemId] = thumbnailPath;
                    if (_detail?.Id == missing.ItemId)
                    {
                        _videoThumbnailPath = thumbnailPath;
                    }

                    var imageSource = CreateImageSource(thumbnailPath, 768);
                    foreach (var member in Members.Where(member => member.ArtworkOwnerId == missing.ItemId))
                    {
                        member.SetThumbnail(thumbnailPath, imageSource);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Failed to repair the video thumbnail for '{missing.SourcePath}': {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task LoadSimilarAsync(
        IMediaLibraryBus library,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        SimilarItems.Clear();
        var similar = await library.GetSimilarAsync(itemId, 12, cancellationToken).ConfigureAwait(true);
        foreach (var item in similar)
        {
            SimilarItems.Add(new MediaDetailMemberViewModel(
                item,
                CreateImageSource(
                    item.Category == MediaLibraryCategory.TvEpisode
                        ? item.ThumbnailPath
                        : item.PosterPath,
                    480)));
        }
        SimilarTitle.Text = GetResourceString("MediaDetail_SimilarLabel", "More like this");
        SimilarSection.Visibility = SimilarItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static async Task<IReadOnlyList<MediaLibraryItem>> GetAllCollectionItemsAsync(
        IMediaCollectionBus collections,
        Guid collectionId,
        CancellationToken cancellationToken)
    {
        var result = new List<MediaLibraryItem>();
        string? cursor = null;
        do
        {
            var page = await collections.GetItemsAsync(new MediaCollectionItemsQuery
            {
                CollectionId = collectionId,
                Cursor = cursor,
                Take = CollectionPageSize
            }, cancellationToken).ConfigureAwait(true);
            result.AddRange(page.Items);
            cursor = page.NextCursor;
            if (page.Items.Count == 0)
            {
                break;
            }
        }
        while (cursor is not null);
        return result;
    }

    private static async Task<IReadOnlyList<MediaCollectionSummary>> GetAllSeasonsAsync(
        IMediaCollectionBus collections,
        Guid seriesId,
        CancellationToken cancellationToken)
    {
        var result = new List<MediaCollectionSummary>();
        string? cursor = null;
        do
        {
            var page = await collections.SearchAsync(new MediaCollectionQuery
            {
                Kind = MediaCollectionKind.TvSeason,
                ParentCollectionId = seriesId,
                SortField = MediaLibrarySortField.SortName,
                SortDirection = SortDirection.Ascending,
                Cursor = cursor,
                Take = CollectionPageSize
            }, cancellationToken).ConfigureAwait(true);
            result.AddRange(page.Items);
            cursor = page.NextCursor;
            if (page.Items.Count == 0)
            {
                break;
            }
        }
        while (cursor is not null);
        return result.OrderBy(item => item.IndexNumber ?? int.MaxValue).ThenBy(item => item.Name).ToArray();
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || App.Services is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);

        try
        {
            var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
            if (_detail.DetailKind == MediaDetailKind.Movie)
            {
                var versionQueue = Members
                    .Where(item => item.IsCurrentVideo && item.IsPlayable)
                    .Select(item => item.ToQueueEntry())
                    .ToList();
                if (versionQueue.Count > 1)
                {
                    var startIndex = 0;
                    var versionId = _detail.Files.FirstOrDefault(file =>
                        file.VersionPartId == versionQueue[0].VersionPartId)?.VersionId;
                    if (versionId is { } selectedVersion)
                    {
                        var parts = await App.Services.GetRequiredService<IMediaFileBus>()
                            .GetVersionPlaybackAsync(_detail.Id, selectedVersion, _loadCts?.Token ?? CancellationToken.None);
                        var resumePart = parts.FirstOrDefault(part => part.PlaybackPosition is { TotalSeconds: > 0 });
                        var resumeIndex = versionQueue.FindIndex(entry => entry.VersionPartId == resumePart?.VersionPartId);
                        if (resumeIndex >= 0) startIndex = resumeIndex;
                    }
                    await coordinator.PlayPlaylistAsync(versionQueue, startIndex);
                    return;
                }
                if (versionQueue.Count == 1)
                {
                    await coordinator.PlayItemAsync(versionQueue[0]);
                    return;
                }
            }
            if (_detail.DetailKind == MediaDetailKind.TvSeason)
            {
                var seasonQueue = Members
                    .Where(item => item.IsEpisode && item.IsPlayable)
                    .Select(item => item.ToQueueEntry())
                    .ToList();
                if (seasonQueue.Count > 0)
                {
                    await coordinator.PlayPlaylistAsync(seasonQueue);
                    return;
                }
            }
            if (IsPlayable(_detail))
            {
                await coordinator.PlayItemAsync(CreateQueueEntry(_detail));
                return;
            }

            var queue = await CreateCollectionQueueAsync(_detail.Id, _loadCts?.Token ?? CancellationToken.None);
            if (queue.Count > 0)
            {
                await coordinator.PlayPlaylistAsync(queue);
            }
        }
        catch (Exception ex)
        {
            ShowActionError(ex.Message);
        }
    }

    private async void MemberPlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MediaDetailMemberViewModel item } || App.Services is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);

        try
        {
            await PlayMemberAsync(item);
        }
        catch (Exception ex)
        {
            ShowActionError(ex.Message);
        }
    }

    private async void MemberPlayMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaDetailMemberViewModel item })
        {
            await RunMemberActionAsync(() => PlayMemberAsync(item));
        }
    }

    private void MemberDetailsMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaDetailMemberViewModel item })
        {
            ShowMemberDetails(item);
        }
    }

    private async void MemberAddToQueueMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaDetailMemberViewModel item })
        {
            await RunMemberActionAsync(() => QueueMemberAsync(item));
        }
    }

    private async void MemberFavoriteMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaDetailMemberViewModel item })
        {
            await RunMemberActionAsync(() => ToggleMemberFavoriteAsync(item));
        }
    }

    private async void MemberIdentifyMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaDetailMemberViewModel item })
        {
            await RunMemberActionAsync(() => ShowMemberMetadataIdentifyAsync(item));
        }
    }

    private async void MemberUpdateOnlineMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaDetailMemberViewModel item })
        {
            await RunMemberActionAsync(() => StartMemberMetadataRefreshAsync(item));
        }
    }

    private async void MemberEditMetadataMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaDetailMemberViewModel item })
        {
            await RunMemberActionAsync(() => EditMemberMetadataAsync(item));
        }
    }

    private async void MemberManageImagesMenuFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: MediaDetailMemberViewModel item })
        {
            await RunMemberActionAsync(() => ShowMemberMetadataImagesAsync(item));
        }
    }

    private async Task RunMemberActionAsync(Func<Task> action)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);

        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowActionError(ex.Message);
        }
    }

    private async Task PlayMemberAsync(MediaDetailMemberViewModel item)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);
        var coordinator = App.Services!.GetRequiredService<PlaybackCoordinator>();
        if (item.IsCurrentVideo)
        {
            await coordinator.PlayItemAsync(item.ToQueueEntry());
            return;
        }
        if (item.IsCollection)
        {
            var collectionQueue = await CreateCollectionQueueAsync(item.Id, _loadCts?.Token ?? CancellationToken.None);
            if (collectionQueue.Count > 0)
            {
                await coordinator.PlayPlaylistAsync(collectionQueue);
            }
            else
            {
                ShowActionWarning(GetResourceString(
                    "Cinematic_NoPlayableSeries", "This series has no playable media."));
            }
            return;
        }

        if (_detail?.DetailKind == MediaDetailKind.TvSeason && item.IsEpisode)
        {
            var versionMembers = Members
                .Where(member => member.IsEpisode && member.IsPlayable)
                .ToList();
            var seasonVersionQueue = versionMembers.Select(member => member.ToQueueEntry()).ToList();
            var seasonVersionStartIndex = versionMembers.FindIndex(member =>
                member.Id == item.Id && member.MediaFileId == item.MediaFileId);
            await coordinator.PlayPlaylistAsync(seasonVersionQueue, Math.Max(0, seasonVersionStartIndex));
            return;
        }

        var playableMembers = _memberItems
            .Where(member => !string.IsNullOrWhiteSpace(member.Path) && File.Exists(member.Path))
            .ToList();
        var queue = item.PlayInOwnerSequence && playableMembers.Count > 0
            ? playableMembers.Select(CreateQueueEntry).ToList()
            : [item.ToQueueEntry()];
        var startIndex = item.PlayInOwnerSequence && playableMembers.Count > 0
            ? playableMembers.FindIndex(member => member.Id == item.Id)
            : 0;
        await coordinator.PlayPlaylistAsync(queue, Math.Max(0, startIndex));
    }

    private async Task QueueMemberAsync(MediaDetailMemberViewModel item)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);
        if (App.Services is null)
        {
            return;
        }

        var coordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
        if (item.IsCollection)
        {
            var queue = await CreateCollectionQueueAsync(
                item.Id, _loadCts?.Token ?? CancellationToken.None);
            if (queue.Count == 0)
            {
                ShowActionWarning(GetResourceString(
                    "Cinematic_NoPlayableSeries", "This series has no playable media."));
                return;
            }
            await coordinator.EnqueuePlaylistAsync(queue);
            return;
        }

        if (item.IsPlayable)
        {
            await coordinator.EnqueueItemAsync(item.ToQueueEntry());
        }
    }

    private async Task<List<PlaybackQueueEntry>> CreateCollectionQueueAsync(
        Guid collectionId,
        CancellationToken cancellationToken)
    {
        if (App.Services is null)
        {
            return [];
        }
        using var scope = App.Services.CreateScope();
        var items = await GetAllCollectionItemsAsync(
            scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(),
            collectionId,
            cancellationToken).ConfigureAwait(true);
        return items.Where(item => !string.IsNullOrWhiteSpace(item.Path) && File.Exists(item.Path))
            .Select(CreateQueueEntry).ToList();
    }

    private async void MemberList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not MediaDetailMemberViewModel item || Route is null)
        {
            return;
        }
        ShowMemberDetails(item);
    }

    private void ShowMemberDetails(MediaDetailMemberViewModel item)
    {
        if (Route is null)
        {
            return;
        }
        if (item.IsCurrentVideo)
        {
            NavigateVideo(_detail!.Id, item.Id, _detail.Id);
            return;
        }

        if (item.IsEpisode || item.IsRelatedVideo)
        {
            NavigateVideo(item.Id, item.MediaFileId, _detail?.Id);
            return;
        }

        Frame.Navigate(typeof(MediaDetailPage), Route.WithItem(item.Id));
    }

    private async Task ToggleMemberFavoriteAsync(MediaDetailMemberViewModel item)
    {
        if (!item.CanToggleFavorite || App.Services is null)
        {
            return;
        }

        using var scope = App.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
            .SetFavoriteAsync(item.Id, !item.IsFavorite);
        item.IsFavorite = !item.IsFavorite;
        App.Services.GetService<MediaContentChangeNotifier>()?.Publish();
    }

    private async Task ShowMemberMetadataIdentifyAsync(MediaDetailMemberViewModel item)
    {
        if (!item.CanEditMetadata || App.Services is null || XamlRoot is null)
        {
            return;
        }

        using var scope = App.Services.CreateScope();
        var dialog = new MetadataIdentifyDialog(
            scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(),
            item.Id,
            item.Title,
            item.ProductionYear)
        {
            XamlRoot = XamlRoot
        };
        await dialog.ShowAsync();
    }

    private async Task EditMemberMetadataAsync(MediaDetailMemberViewModel item)
    {
        if (!item.CanEditMetadata || App.Services is null || XamlRoot is null)
        {
            return;
        }

        if (!item.IsCollection)
        {
            MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(
                family: MediaLibraryItemKind.Video,
                category: item.IsEpisode ? MediaLibraryCategory.TvEpisode : null,
                itemIds: [item.Id]));
            return;
        }

        using var scope = App.Services.CreateScope();
        var dialog = new MetadataEditorDialog(
            scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(), item.Id)
        {
            XamlRoot = XamlRoot
        };
        await dialog.ShowEditorAsync(this);
    }

    private async Task ShowMemberMetadataImagesAsync(MediaDetailMemberViewModel item)
    {
        if (!item.CanEditMetadata || App.Services is null || XamlRoot is null)
        {
            return;
        }

        using var scope = App.Services.CreateScope();
        var dialog = new MetadataImageManagerDialog(
            scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>(),
            item.Id)
        {
            XamlRoot = XamlRoot
        };
        await dialog.ShowAsync();
    }

    private async Task StartMemberMetadataRefreshAsync(MediaDetailMemberViewModel item)
    {
        if (!item.CanEditMetadata) return;
        await StartMetadataRefreshAsync(item.Id, item.IsCollection);
    }

    private async Task StartMetadataRefreshAsync(Guid itemId, bool isCollection)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);
        if (App.Services is null || XamlRoot is null)
        {
            return;
        }

        var includeChildren = true;
        if (isCollection)
        {
            var includeChildrenCheckBox = new CheckBox
            {
                Content = GetResourceString(
                    "MediaCollection_MetadataIncludeChildren",
                    "Also update seasons, episodes, or movies"),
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

        await App.Services.GetRequiredService<IMetadataRefreshController>().StartAsync(
            new MetadataRefreshRequest
            {
                ItemIds = isCollection ? [] : [itemId],
                CollectionId = isCollection ? itemId : null,
                IncludeChildren = isCollection && includeChildren,
                Mode = MetadataApplyMode.UpdateIdentified,
                ImagePolicy = MetadataImagePolicy.FillMissing,
                AutomaticallyApplyExactMatches = true
            });
        Koukei.UI.Controls.InfoBarFeedback.Show(ActionInfoBar, GetResourceString(
            "MediaCollection_MetadataJobStarted", "Online metadata update started"), GetResourceString(
            "MediaCollection_MetadataJobStartedDescription",
            "Progress and items that need confirmation are available in metadata tasks."), InfoBarSeverity.Success);
    }

    private void NavigateVideo(Guid itemId, Guid? mediaFileId, Guid? returnItemId)
    {
        if (Route is null) return;
        var route = new VideoDetailNavigationRoute(
            itemId,
            mediaFileId,
            Route.LibraryRoute,
            returnItemId);
        Frame.Navigate(typeof(VideoDetailPage), route);
    }

    private bool RedirectToVideoDetail(MediaItemDetail detail)
    {
        if (Route is null) return false;
        var route = new VideoDetailNavigationRoute(
            detail.Id,
            detail.PreferredFileId,
            Route.LibraryRoute);
        if (!Frame.Navigate(typeof(VideoDetailPage), route)) return false;
        var lastIndex = Frame.BackStack.Count - 1;
        if (lastIndex >= 0 && Frame.BackStack[lastIndex].SourcePageType == typeof(MediaDetailPage) &&
            Frame.BackStack[lastIndex].Parameter is MediaDetailNavigationRoute previous && previous.ItemId == detail.Id)
            Frame.BackStack.RemoveAt(lastIndex);
        return true;
    }

    private void VersionSelector_SelectionChanged(object sender, MediaVersionEventArgs e)
    {
        if (_detail is null) return;
        _selectedFileId = e.File.Id;
        if (_detail.DetailKind == MediaDetailKind.Movie)
        {
            ApplyMovieVersionVideos(_detail);
        }
        else if (_detail.DetailKind == MediaDetailKind.TvSeason)
        {
            ApplySeasonVersionVideos(_memberItems);
            EmptyMembersState.Visibility = Members.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MemberList.Visibility = Members.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            MembersPlayButton.Visibility = Visibility.Collapsed;
            PlayButton.IsEnabled = Members.Count > 0;
            UpdateMemberCardSizes(ActualWidth);
        }
        else
        {
            ApplyTrackChoices(_detail);
        }
        UpdateResumeState(_detail);
        UpdateDetailTemplateSlots();
    }

    private async void VersionSelector_SetPreferredRequested(object sender, MediaVersionEventArgs e)
    {
        if (_detail is null || App.Services is null) return;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);
        try
        {
            using var scope = App.Services.CreateScope();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            if (e.File.VersionId is not { } versionId) return;
            _versionRevision = await files.SetDefaultVersionAsync(_detail.Id, versionId, _versionRevision);
            VersionSelector.ConfirmPreferred(e.File.Id);
            Koukei.UI.Controls.InfoBarFeedback.Show(ActionInfoBar, GetResourceString("MediaVersionSelector_DefaultUpdated", "Default version updated"), e.File.FileName, InfoBarSeverity.Success);
        }
        catch (MediaVersionConflictException)
        {
            ShowActionError(GetResourceString("MediaVersionSelector_Conflict", "This item changed. Refresh the page before changing its default version."));
        }
        catch (Exception ex)
        {
            ShowActionError(ex.Message);
        }
    }

    private void VersionSelector_DetailsRequested(object sender, MediaVersionEventArgs e)
    {
        if (_detail is null) return;
        var itemId = _detail.DetailKind == MediaDetailKind.TvSeason
            ? ResolveSeasonEpisodeId(e.File)
            : _detail.Id;
        if (itemId is not null)
        {
            NavigateVideo(itemId.Value, e.File.Id, _detail.Id);
        }
    }

    private Guid? ResolveSeasonEpisodeId(MediaFileSummary file)
    {
        if (file.MediaItemId is not null)
        {
            return file.MediaItemId;
        }

        foreach (var (itemId, detail) in _seasonEpisodeDetails)
        {
            if (detail.Files.Any(candidate => candidate.Id == file.Id))
            {
                return itemId;
            }
        }

        return null;
    }

    private void TrackSelector_AudioSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _selectedAudioTrack = TrackSelector.SelectedAudioItem as DetailTrackChoiceViewModel;

    private void TrackSelector_SubtitleSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _selectedSubtitleTrack = TrackSelector.SelectedSubtitleItem as DetailTrackChoiceViewModel;

    private async void ExternalLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ExternalLinkViewModel link })
        {
            await Launcher.LaunchUriAsync(link.Uri);
        }
    }

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is null || _isChangingUserState || App.Services is null)
        {
            return;
        }

        _isChangingUserState = true;
        FavoriteButton.IsEnabled = false;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);
        try
        {
            var nextValue = !_detail.IsFavorite;
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
                .SetFavoriteAsync(_detail.Id, nextValue);
            _detail = CopyUserState(_detail, nextValue, _detail.UserRating);
            UpdateFavoriteButton(nextValue);
        }
        catch (Exception ex)
        {
            ShowActionError(ex.Message);
        }
        finally
        {
            FavoriteButton.IsEnabled = true;
            _isChangingUserState = false;
        }
    }

    private async void UserRatingControl_ValueChanged(RatingControl sender, object args)
    {
        if (_isApplyingUserState || _detail is null || App.Services is null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(ActionInfoBar);

        try
        {
            var rating = sender.Value <= 0 ? null : (int?)Math.Round(sender.Value);
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
                .SetUserRatingAsync(_detail.Id, rating);
            _detail = CopyUserState(_detail, _detail.IsFavorite, rating ?? 0);
        }
        catch (Exception ex)
        {
            _isApplyingUserState = true;
            sender.Value = _detail.UserRating;
            _isApplyingUserState = false;
            ShowActionError(ex.Message);
        }
    }

    private void ApplyUserState(MediaItemDetail detail)
    {
        _isApplyingUserState = true;
        try
        {
            UserRatingControl.Value = detail.UserRating;
            UpdateFavoriteButton(detail.IsFavorite);
        }
        finally
        {
            _isApplyingUserState = false;
        }
    }

    private void UpdateFavoriteButton(bool isFavorite)
    {
        FavoriteIcon.Glyph = isFavorite ? "\uE735" : "\uEB51";
        var label = isFavorite
            ? GetResourceString("MediaDetail_Favorited", "In favorites")
            : GetResourceString("MediaDetail_Favorite", "Add to favorites");
        AutomationProperties.SetName(FavoriteButton, label);
        AutomationProperties.SetItemStatus(FavoriteButton, label);
        ToolTipService.SetToolTip(FavoriteButton, label);
    }

    private void NavigateBack()
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
            return;
        }
        if (Route?.OwnerRoute is MediaLibraryNavigationRoute)
        {
            Frame.Navigate(typeof(MediaCategoryPage), Route.OwnerRoute);
        }
    }

    private void RootLayout_ResponsiveLayoutChanged(object? sender, ResponsiveLayoutChangedEventArgs e) => ApplyIdentityLayout();

    private void ApplyIdentityLayout()
    {
        if (LogoImage is null || HeroMetadataGrid is null) return;
        var compact = RootLayout.Breakpoint == UiBreakpoint.Compact;
        var suffix = compact ? "Compact" : string.Empty;
        LogoImage.MaxWidth = (double)Microsoft.UI.Xaml.Application.Current.Resources[$"KoukeiCinematicLogoWidth{suffix}"];
        LogoImage.MaxHeight = (double)Microsoft.UI.Xaml.Application.Current.Resources[$"KoukeiCinematicLogoHeight{suffix}"];
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMemberCardSizes(e.NewSize.Width);
    }

    private void UpdateMemberCardSizes(double width)
    {
        if (width <= 0)
        {
            return;
        }

        var breakpoint = ResponsiveLayout.Resolve(width);
        var posterWidth = breakpoint == UiBreakpoint.Compact ? 144d : 160d;
        var landscapeWidth = breakpoint switch
        {
            UiBreakpoint.Compact => Math.Clamp(width - 64, 240, 320),
            UiBreakpoint.Medium => 320d,
            _ => 360d
        };
        foreach (var item in Members.Concat(RelatedVideoItems).Concat(SimilarItems))
        {
            item.SetCardSize(posterWidth, landscapeWidth);
        }
    }

    private static void SetMemberInteractionState(object sender, string state)
    {
        if (sender is Control control)
        {
            VisualStateManager.GoToState(control, state, MotionHelper.AnimationsEnabled);
        }
    }

    private void MemberCard_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        SetMemberInteractionState(sender, "Interactive");

    private void MemberCard_PointerExited(object sender, PointerRoutedEventArgs e) =>
        SetMemberInteractionState(sender, "Normal");

    private void MemberCard_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        SetMemberInteractionState(sender, "Pressed");

    private void MemberCard_PointerReleased(object sender, PointerRoutedEventArgs e) =>
        SetMemberInteractionState(sender, "Interactive");

    private void MemberCard_PointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        SetMemberInteractionState(sender, "Normal");

    private void MemberCard_GettingFocus(UIElement sender, GettingFocusEventArgs args) =>
        SetMemberInteractionState(sender, "Interactive");

    private void MemberCard_LosingFocus(UIElement sender, LosingFocusEventArgs args) =>
        SetMemberInteractionState(sender, "Normal");

    private void OverviewText_IsTextTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args)
    {
        if (_overviewExpanded)
        {
            return;
        }

        _overviewWasTrimmed = sender.IsTextTrimmed;
        OverviewToggleButton.Visibility = _overviewWasTrimmed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OverviewToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _overviewExpanded = !_overviewExpanded;
        OverviewText.MaxLines = _overviewExpanded ? 0 : 4;
        OverviewText.TextTrimming = _overviewExpanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        OverviewToggleIcon.Glyph = _overviewExpanded ? "\uE70E" : "\uE70D";
        var label = _overviewExpanded
            ? GetResourceString("MediaDetail_OverviewCollapseAction", "Collapse overview")
            : GetResourceString("MediaDetail_OverviewExpandAction", "Expand overview");
        AutomationProperties.SetName(OverviewToggleButton, label);
        ToolTipService.SetToolTip(OverviewToggleButton, label);
        OverviewToggleButton.Visibility = _overviewExpanded || _overviewWasTrimmed
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ShowLoadingState()
    {
        Koukei.UI.Controls.InfoBarFeedback.Clear(ActionInfoBar);
        StatePresenter.Title = GetResourceString("MediaDetail_Loading", "Loading details");
        StatePresenter.Description = string.Empty;
        StatePresenter.State = PageViewState.InitialLoading;
    }

    private void ShowContentState()
    {
        UpdateMemberCardSizes(ActualWidth);
        StatePresenter.Title = string.Empty;
        StatePresenter.Description = string.Empty;
        StatePresenter.State = PageViewState.Content;
    }

    private void ShowErrorState(string title, string message)
    {
        StatePresenter.Title = title;
        StatePresenter.Description = message;
        StatePresenter.State = PageViewState.Error;
    }

    private void StatePresenter_RetryRequested(object? sender, EventArgs e) => _ = LoadAsync();

    private void ShowActionError(string message, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(ActionInfoBar, GetResourceString("MediaDetail_ActionFailed", "The action could not be completed"), message, InfoBarSeverity.Error, operation: operation);
    }

    private void ShowActionWarning(string message, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(ActionInfoBar, GetResourceString(
            "MediaDetail_ActionFailed", "The action could not be completed"), message, InfoBarSeverity.Warning, operation: operation);
    }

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
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (!IsLoaded || XamlRoot is null) return;
            var scroll = MediaCreditShelf.FindScroll(DetailTemplate);
            var offset = scroll?.VerticalOffset ?? 0;
            var focus = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) as Control;
            await LoadAsync();
            DetailTemplate.UpdateLayout();
            scroll?.ChangeView(null, offset, null, true);
            if (focus?.IsLoaded == true) focus.Focus(FocusState.Programmatic);
        });

    private void SubscribeTrackSelectionFallback()
    {
        if (App.Services?.GetService(typeof(PlaybackCoordinator)) is not PlaybackCoordinator coordinator ||
            ReferenceEquals(_trackSelectionCoordinator, coordinator))
        {
            return;
        }

        if (_trackSelectionCoordinator is not null)
        {
            _trackSelectionCoordinator.TrackSelectionFallback -= TrackSelectionCoordinator_TrackSelectionFallback;
        }
        _trackSelectionCoordinator = coordinator;
        coordinator.TrackSelectionFallback += TrackSelectionCoordinator_TrackSelectionFallback;
    }

    private void TrackSelectionCoordinator_TrackSelectionFallback(
        object? sender,
        TrackSelectionFallbackEventArgs e)
    {
        if (_detail?.Id != e.MediaId)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            Koukei.UI.Controls.InfoBarFeedback.Show(ActionInfoBar, GetResourceString("MediaDetail_TrackFallbackTitle", "Track selection changed"), e.Kind switch
            {
                TrackSelectionFallbackKind.Audio => GetResourceString(
                    "MediaDetail_TrackFallbackAudio",
                    "The selected audio track is unavailable, so the default audio is being used."),
                TrackSelectionFallbackKind.Subtitle => GetResourceString(
                    "MediaDetail_TrackFallbackSubtitle",
                    "The selected subtitle track is unavailable, so the default subtitle setting is being used."),
                _ => GetResourceString(
                    "MediaDetail_TrackFallbackGeneric",
                    "The requested track could not be selected, so the default track setting is being used.")
            }, InfoBarSeverity.Warning);
        });
    }

    private void CancelLoad()
    {
        _thumbnailRepairCts?.Cancel();
        _thumbnailRepairCts?.Dispose();
        _thumbnailRepairCts = null;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    private PlaybackQueueEntry CreateQueueEntry(MediaItemDetail detail) => new(
        detail.Id,
        detail.Name,
        GetSelectedFile(detail)?.Path ?? throw new InvalidOperationException(GetResourceString("Workspace_unavailable", "The selected version is unavailable.")),
        GetSelectedFile(detail)?.MediaClass ?? detail.Kind,
        ThumbnailPath: _heroThumbnailPath,
        PlaybackPosition: GetSelectedFile(detail)?.PlaybackPosition,
        PreferredAttachmentPath: _selectedSubtitleTrack?.ExternalPath ?? FindPreferredAttachmentPath(detail, _selectedFileId),
        PreferredAudioFfIndex: _selectedAudioTrack?.Kind == DetailTrackChoiceKind.Audio
            ? _selectedAudioTrack.StreamIndex : null,
        PreferredSubtitleFfIndex: _selectedSubtitleTrack?.Kind == DetailTrackChoiceKind.Subtitle
            ? _selectedSubtitleTrack.StreamIndex : null,
        DisableSubtitles: _selectedSubtitleTrack?.Kind == DetailTrackChoiceKind.SubtitlesOff,
        MediaFileId: GetSelectedFile(detail)?.Id, VersionPartId: GetSelectedFile(detail)?.VersionPartId, VersionId: GetSelectedFile(detail)?.VersionId);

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

    private MediaFileSummary? GetSelectedFile(MediaItemDetail detail)
    {
        var selected = detail.Files.FirstOrDefault(file => file.Id == _selectedFileId &&
            (VersionSelector.SelectedVersionId == null || file.VersionId == VersionSelector.SelectedVersionId));
        if (selected is not null || VersionSelector.SelectedVersionId is not null) return selected;
        return detail.Files.FirstOrDefault(file => file.Id == detail.PreferredFileId) ?? detail.Files.FirstOrDefault(file => file.Role == MediaFileRole.Playable);
    }

    private static string? FindPreferredAttachmentPath(MediaItemDetail detail, Guid? selectedFileId = null)
    {
        var preferredFileId = selectedFileId ?? detail.PreferredFileId ?? detail.Files
            .FirstOrDefault(file => file.Role == MediaFileRole.Playable)?.Id;
        return detail.Files.Where(file => file.OwnerFileId == preferredFileId &&
                file.Availability is MediaAvailability.Available or MediaAvailability.Unmanaged)
            .OrderBy(file => file.Role).ThenBy(file => file.Id).Select(file => file.Path).FirstOrDefault();
    }

    private void ApplyHeroMetadata(MediaItemDetail detail)
    {
        var parts = new List<string>();
        if (detail.PremiereDate is { } premiereDate)
        {
            parts.Add(premiereDate.Year.ToString(CultureInfo.CurrentCulture));
        }
        else if (detail.ProductionYear is { } year)
        {
            parts.Add(year.ToString(CultureInfo.CurrentCulture));
        }
        if (detail.Duration is { } duration) parts.Add(FormatLongDuration(duration));
        HeroDateRuntime.Text = string.Join(" · ", parts);
        HeroDateRuntime.Visibility = parts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        HeroOfficialRating.Text = detail.OfficialRating?.Trim() ?? string.Empty;
        HeroOfficialRatingBadge.Visibility = string.IsNullOrWhiteSpace(HeroOfficialRating.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        var rating = detail.Ratings.FirstOrDefault(value => value.Value is not null)?.Value;
        HeroRatingText.Text = rating?.ToString("0.#", CultureInfo.CurrentCulture) ?? string.Empty;
        HeroRatingPanel.Visibility = rating is null ? Visibility.Collapsed : Visibility.Visible;
        var tags = FormatTags(GetSelectedFile(detail));
        HeroFormatTags.ItemsSource = tags;
        HeroFormatTags.Visibility = tags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        HeroMetadataGrid.Visibility = parts.Count == 0 && string.IsNullOrWhiteSpace(HeroOfficialRating.Text) && rating is null && tags.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    /// <summary>Neutral technical tags for the selected file: resolution class and surround layout.</summary>
    private static List<string> FormatTags(MediaFileSummary? file)
    {
        var tags = new List<string>();
        if (file is null) return tags;
        var video = file.Streams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Video);
        var height = Math.Max(video?.Height ?? 0, (video?.Width ?? 0) * 9 / 16);
        if (height >= 2000) tags.Add("4K");
        else if (height >= 1000) tags.Add("1080p");
        else if (height >= 700) tags.Add("720p");
        var channels = file.Streams.Where(stream => stream.Kind == MediaLibraryStreamKind.Audio).Max(stream => stream.Channels) ?? 0;
        if (channels >= 8) tags.Add("7.1");
        else if (channels >= 6) tags.Add("5.1");
        return tags;
    }

    private void AddFact(string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) Facts.Add(new MediaFactViewModel(label, value.Trim()));
    }

    private static string? Join(IReadOnlyList<string> values) => values.Count == 0 ? null : string.Join(", ", values);

    private static string? JoinPeople(IReadOnlyList<MediaCredit> people, MediaCreditRole role)
    {
        return MediaCreditPresentation.Group(people).FirstOrDefault(group => group.Role == role)?.DisplayText;
    }

    private static Uri? ResolveExternalUri(MediaItemDetail detail, MediaExternalId value)
    {
        if (Uri.TryCreate(value.CanonicalUri, UriKind.Absolute, out var canonical) &&
            canonical.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return canonical;
        var provider = value.ProviderKey.Trim().ToLowerInvariant();
        var escaped = Uri.EscapeDataString(value.Value.Trim());
        if (string.IsNullOrWhiteSpace(escaped)) return null;
        var path = provider switch
        {
            "imdb" => $"https://www.imdb.com/title/{escaped}/",
            "tmdb" or "themoviedb" => detail.DetailKind == MediaDetailKind.MovieSeries
                ? $"https://www.themoviedb.org/collection/{escaped}" :
                detail.DetailKind is MediaDetailKind.TvSeries or MediaDetailKind.TvSeason
                    ? $"https://www.themoviedb.org/tv/{escaped}" : $"https://www.themoviedb.org/movie/{escaped}",
            "tvdb" or "thetvdb" => $"https://thetvdb.com/?tab=series&id={escaped}",
            "trakt" => $"https://trakt.tv/search?query={escaped}",
            _ => null
        };
        return path is not null && Uri.TryCreate(path, UriKind.Absolute, out var uri) ? uri : null;
    }

    private static string GetExternalLabel(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "imdb" => "IMDb", "tmdb" or "themoviedb" => "TheMovieDB", "tvdb" or "thetvdb" => "TheTVDB", "trakt" => "Trakt", _ => provider
    };

    private static string? GetExistingArtworkPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;

    private static string? FindArtworkPath(MediaItemDetail detail, MediaArtworkKind kind) => detail.Artwork.Where(image => image.Kind == kind)
        .OrderBy(image => image.Index).Select(image => image.Path).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));

    internal static ImageSource? CreateImageSource(string? path, int decodePixelWidth = 480)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            return new BitmapImage(new Uri(Path.GetFullPath(path)))
            {
                DecodePixelWidth = Math.Max(1, decodePixelWidth)
            };
        }
        catch
        {
            return null;
        }
    }

    private static bool IsCollection(MediaDetailKind kind) => kind is MediaDetailKind.MovieSeries or MediaDetailKind.TvSeries or MediaDetailKind.TvSeason;

    private static bool IsPlayable(MediaItemDetail detail) => detail.Kind is MediaLibraryItemKind.Video or MediaLibraryItemKind.Audio && detail.Files.Any(file => file.Role == MediaFileRole.Playable);

    private string FormatLongDuration(TimeSpan duration) => duration.TotalHours >= 1
        ? string.Format(CultureInfo.CurrentCulture, GetResourceString("MediaDetail_DurationHoursFormat", "{0} h {1} min"), (int)duration.TotalHours, duration.Minutes)
        : string.Format(CultureInfo.CurrentCulture, GetResourceString("MediaDetail_DurationMinutesFormat", "{0} min"), Math.Max(1, (int)Math.Round(duration.TotalMinutes)));

    private static MediaItemDetail CopyUserState(MediaItemDetail source, bool isFavorite, int userRating) => new()
    {
        PrimaryCategory = source.PrimaryCategory, ContentForm = source.ContentForm, IsPrimaryCategoryUserSelected = source.IsPrimaryCategoryUserSelected,
        Id = source.Id, Revision = source.Revision, PlaybackPartId = source.PlaybackPartId, DetailKind = source.DetailKind, Kind = source.Kind, Category = source.Category, Name = source.Name,
        OriginalTitle = source.OriginalTitle, SeriesName = source.SeriesName, Overview = source.Overview, Tagline = source.Tagline, OfficialRating = source.OfficialRating,
        ProductionYear = source.ProductionYear, PremiereDate = source.PremiereDate, IndexNumber = source.IndexNumber, ParentIndexNumber = source.ParentIndexNumber,
        Path = source.Path, PreferredFileId = source.PreferredFileId, Files = source.Files, ContainerFormat = source.ContainerFormat, FileSize = source.FileSize,
        Duration = source.Duration, Width = source.Width, Height = source.Height, CollectionId = source.CollectionId, SeasonId = source.SeasonId,
        LibraryId = source.LibraryId, LibraryIds = source.LibraryIds, RootId = source.RootId, Availability = source.Availability, GenreNames = source.GenreNames, TagNames = source.TagNames,
        StudioNames = source.StudioNames, Studios = source.Studios, People = source.People, Ratings = source.Ratings, ExternalIds = source.ExternalIds, Artwork = source.Artwork,
        Streams = source.Streams, IsFavorite = isFavorite, UserRating = userRating, PlaybackPosition = source.PlaybackPosition, PlayCount = source.PlayCount,
        DateCreated = source.DateCreated, MetadataRefreshedAt = source.MetadataRefreshedAt, LastModified = source.LastModified,
        IdentificationStatus = source.IdentificationStatus, MetadataStatus = source.MetadataStatus, OrganizationStatus = source.OrganizationStatus
    };

    private string GetResourceString(string key, string fallback)
    {
        try
        {
            var value = _resourceLoader.GetString(key.Replace('.', '/'));
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch
        {
            // A missing localization entry must not make an otherwise valid
            // media item look as if its database resource disappeared.
            return fallback;
        }
    }
}

public sealed class MediaCreditViewModel(Guid personId, string name, string role, ImageSource? imageSource)
{
    public Guid PersonId { get; } = personId;
    public string Name { get; } = name;
    public string Role { get; } = role;
    public ImageSource? ImageSource { get; } = imageSource;
    public Visibility ImageVisibility => ImageSource is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PlaceholderVisibility => ImageSource is null ? Visibility.Visible : Visibility.Collapsed;
    public string AccessibleName => string.IsNullOrWhiteSpace(Role) ? Name : $"{Name}, {Role}";
}

public sealed class MediaFactViewModel(string label, string value)
{
    public string Label { get; } = label;
    public string Value { get; } = value;
}

public enum ExternalLinkProviderKind { Other, Imdb, Tmdb, Tvdb, Trakt }

public sealed class ExternalLinkViewModel(string label, Uri uri, ExternalLinkProviderKind providerKind)
{
    public string Label { get; } = label;
    public Uri Uri { get; } = uri;
    public string UriText => Uri.AbsoluteUri;
    public ExternalLinkProviderKind ProviderKind { get; } = providerKind;

    public static ExternalLinkProviderKind GetProviderKind(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "imdb" => ExternalLinkProviderKind.Imdb,
        "tmdb" or "themoviedb" => ExternalLinkProviderKind.Tmdb,
        "tvdb" or "thetvdb" => ExternalLinkProviderKind.Tvdb,
        "trakt" => ExternalLinkProviderKind.Trakt,
        _ => ExternalLinkProviderKind.Other
    };
}

public enum MediaCardVariant
{
    Poster,
    Landscape
}

public sealed class MediaDetailMemberTemplateSelector : DataTemplateSelector
{
    public DataTemplate PosterTemplate { get; set; } = null!;

    public DataTemplate LandscapeTemplate { get; set; } = null!;

    protected override DataTemplate SelectTemplateCore(object item) =>
        ChooseTemplate(item);

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) =>
        ChooseTemplate(item);

    private DataTemplate ChooseTemplate(object item) =>
        item is MediaDetailMemberViewModel { CardVariant: MediaCardVariant.Landscape }
            ? LandscapeTemplate
            : PosterTemplate;
}

public sealed class MediaDetailMemberViewModel : INotifyPropertyChanged
{
    private static readonly ResourceLoader ResourceLoader = new();
    private readonly MediaLibraryItem? _item;
    private PlaybackQueueEntry? _queueEntry;
    private bool _isFavorite;
    private double _cardWidth;
    private double _cardHeight;

    public MediaDetailMemberViewModel(
        MediaLibraryItem item,
        ImageSource? imageSource,
        int? ordinal = null,
        bool playInOwnerSequence = false)
    {
        _item = item; Id = item.Id; ArtworkOwnerId = item.Id; Title = item.Name; ImageSource = imageSource;
        ProductionYear = item.ProductionYear;
        PlayInOwnerSequence = playInOwnerSequence;
        CanToggleFavorite = true;
        CanEditMetadata = true;
        _isFavorite = item.IsFavorite;
        IsPlayable = !string.IsNullOrWhiteSpace(item.Path) && File.Exists(item.Path);
        var episode = item.Category == MediaLibraryCategory.TvEpisode;
        IsEpisode = episode;
        CardVariant = episode ? MediaCardVariant.Landscape : MediaCardVariant.Poster;
        SetCardSize(160, 360);
        var numberText = episode
            ? ordinal is { } episodeIndex ? $"第 {episodeIndex} 集" : null
            : item.ProductionYear?.ToString(CultureInfo.CurrentCulture);
        Subtitle = string.Join(" · ", new[] { numberText, MediaInfoFormatter.FormatDuration(item.Duration) }.Where(value => !string.IsNullOrWhiteSpace(value) && value != "--"));
        Badge = item.PlayCount > 0 ? "✓" : string.Empty;
        Progress = item.Duration is { TotalSeconds: > 0 } duration && item.PlaybackPosition is { TotalSeconds: > 0 } position ? Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0, 1) : 0;
        _queueEntry = new PlaybackQueueEntry(item.Id, item.Name, item.Path, item.Kind, item.Artist, item.Album, item.ThumbnailPath, item.PlaybackPosition, MediaAttachmentSelector.FindPreferredPath(item.Attachments, item.Kind), VersionId: item.VersionId, VersionPartId: item.VersionPartId);
    }
    public MediaDetailMemberViewModel(
        MediaLibraryItem item,
        MediaFileSummary file,
        ImageSource? imageSource,
        int episodeOrdinal,
        string? attachmentPath)
    {
        _item = item;
        Id = item.Id;
        ArtworkOwnerId = item.Id;
        MediaFileId = file.Id;
        Title = item.Name;
        ImageSource = imageSource;
        ProductionYear = item.ProductionYear;
        PlayInOwnerSequence = true;
        CanToggleFavorite = true;
        CanEditMetadata = true;
        _isFavorite = item.IsFavorite;
        IsEpisode = true;
        IsPlayable = !string.IsNullOrWhiteSpace(file.Path) && File.Exists(file.Path);
        CardVariant = MediaCardVariant.Landscape;
        SetCardSize(160, 360);

        var duration = file.Streams
            .Where(stream => stream.Duration is not null)
            .Select(stream => stream.Duration)
            .Max() ?? item.Duration;
        var partLabel = file.PartIndex is { } partIndex
            ? string.Format(
                CultureInfo.CurrentCulture,
                GetResourceString("MediaVersionSelector_PartNumber", "Part {0}"),
                partIndex)
            : null;
        Subtitle = string.Join(" · ", new[]
        {
            $"第 {episodeOrdinal} 集",
            partLabel,
            MediaInfoFormatter.FormatDuration(duration)
        }.Where(value => !string.IsNullOrWhiteSpace(value) && value != "--"));
        Badge = file.PlayCount > 0 ? "✓" : string.Empty;
        Progress = duration is { TotalSeconds: > 0 } total &&
            file.PlaybackPosition is { TotalSeconds: > 0 } position
                ? Math.Clamp(position.TotalSeconds / total.TotalSeconds, 0, 1)
                : 0;
        _queueEntry = new PlaybackQueueEntry(
            item.Id,
            item.Name,
            file.Path,
            file.MediaClass,
            item.Artist,
            item.Album,
            item.ThumbnailPath,
            file.PlaybackPosition,
            attachmentPath,
            MediaFileId: file.Id, VersionPartId: file.VersionPartId, VersionId: file.VersionId);
    }
    public MediaDetailMemberViewModel(MediaRelatedVideoSummary item, ImageSource? imageSource)
    {
        Id = item.VideoItemId;
        ArtworkOwnerId = item.VideoItemId;
        MediaFileId = item.PreferredFileId ?? item.Files.FirstOrDefault()?.Id;
        IsRelatedVideo = true;
        CanToggleFavorite = true;
        CanEditMetadata = true;
        _isFavorite = item.IsFavorite;
        Title = item.Name;
        ImageSource = imageSource;
        CardVariant = MediaCardVariant.Landscape;
        SetCardSize(160, 360);
        Subtitle = item.Kind.ToString();
        Badge = string.Empty;
        var file = item.Files.FirstOrDefault(candidate => candidate.Id == MediaFileId);
        Progress = item.Duration is { TotalSeconds: > 0 } duration &&
            file?.PlaybackPosition is { TotalSeconds: > 0 } position
                ? Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0, 1)
                : 0;
        if (file is not null)
        {
            IsPlayable = !string.IsNullOrWhiteSpace(file.Path) && File.Exists(file.Path);
            _queueEntry = new PlaybackQueueEntry(
                item.VideoItemId,
                item.Name,
                file.Path,
                MediaLibraryItemKind.Video,
                PlaybackPosition: file.PlaybackPosition,
                MediaFileId: file.Id, VersionPartId: file.VersionPartId, VersionId: file.VersionId);
        }
    }
    public MediaDetailMemberViewModel(MediaCollectionSummary collection, ImageSource? imageSource)
    {
        Id = collection.Id; ArtworkOwnerId = collection.Id; Title = collection.Name; ImageSource = imageSource; IsCollection = true;
        ProductionYear = collection.ProductionYear;
        CanToggleFavorite = true;
        CanEditMetadata = true;
        _isFavorite = collection.IsFavorite;
        IsPlayable = collection.ItemCount > 0;
        CardVariant = MediaCardVariant.Poster;
        SetCardSize(160, 360);
        Subtitle = collection.IndexNumber is { } seasonNumber
            ? $"第 {seasonNumber} 季 · {collection.ItemCount} 集"
            : $"{collection.ItemCount} 集";
        Badge = collection.ItemCount > 0 && collection.UnplayedItemCount == 0
            ? "✓"
            : collection.UnplayedItemCount > 0
                ? collection.UnplayedItemCount.ToString(CultureInfo.CurrentCulture)
                : string.Empty;
    }
    public MediaDetailMemberViewModel(
        MediaItemDetail detail,
        MediaFileSummary file,
        ImageSource? imageSource,
        string? thumbnailPath,
        bool isPreferred,
        string? attachmentPath)
    {
        Id = file.Id;
        ArtworkOwnerId = detail.Id;
        MediaFileId = file.Id;
        IsCurrentVideo = true;
        IsPlayable = !string.IsNullOrWhiteSpace(file.Path) && File.Exists(file.Path);
        ImageSource = imageSource;
        CardVariant = MediaCardVariant.Landscape;
        SetCardSize(160, 360);

        var labels = new[] { file.EditionName, file.VersionLabel }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        var partLabel = file.PartIndex is { } partIndex
            ? string.Format(
                CultureInfo.CurrentCulture,
                GetResourceString("MediaVersionSelector_PartNumber", "Part {0}"),
                partIndex)
            : null;
        Title = labels.Length > 0
            ? string.Join(" · ", labels.Append(partLabel).Where(value => !string.IsNullOrWhiteSpace(value)))
            : partLabel ?? file.FileName;

        var video = file.Streams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Video);
        var duration = file.Streams
            .Where(stream => stream.Duration is not null)
            .Select(stream => stream.Duration)
            .Max() ?? detail.Duration;
        Subtitle = string.Join(" · ", new[]
        {
            video is null ? null : MediaInfoFormatter.FormatResolution(video.Width, video.Height),
            video?.Codec,
            duration is { } value ? MediaInfoFormatter.FormatDuration(value) : null,
            file.FileSize is > 0 and var bytes ? MediaInfoFormatter.FormatFileSize(bytes) : null
        }.Where(value => !string.IsNullOrWhiteSpace(value) && value != "--"));
        Progress = duration is { TotalSeconds: > 0 } total &&
            file.PlaybackPosition is { TotalSeconds: > 0 } position
                ? Math.Clamp(position.TotalSeconds / total.TotalSeconds, 0, 1)
                : 0;
        Badge = isPreferred
            ? GetResourceString("MediaVersionSelector_Default", "Default")
            : string.Empty;
        _queueEntry = new PlaybackQueueEntry(
            detail.Id,
            detail.Name,
            file.Path,
            file.MediaClass,
            ThumbnailPath: thumbnailPath,
            PlaybackPosition: file.PlaybackPosition,
            PreferredAttachmentPath: attachmentPath,
            MediaFileId: file.Id, VersionPartId: file.VersionPartId, VersionId: file.VersionId);
    }
    public Guid Id { get; }
    public Guid ArtworkOwnerId { get; }
    public bool IsCollection { get; }
    public bool IsCurrentVideo { get; }
    public bool IsEpisode { get; }
    public bool IsRelatedVideo { get; }
    public bool IsPlayable { get; }
    public bool CanToggleFavorite { get; }
    public bool CanEditMetadata { get; }
    public bool PlayInOwnerSequence { get; }
    public Guid? MediaFileId { get; }
    public int? ProductionYear { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string Badge { get; }
    public MediaCardVariant CardVariant { get; }
    public double CardWidth => _cardWidth;
    public double CardHeight => MediaCardLayout.InsetArtworkHeight(_cardWidth, _cardHeight);
    public double Progress { get; }
    public string AutomationName => string.IsNullOrWhiteSpace(Subtitle) ? Title : $"{Title}, {Subtitle}";
    public ImageSource? ImageSource { get; private set; }
    public Visibility ImageVisibility => ImageSource is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PlaceholderVisibility => ImageSource is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BadgeVisibility => string.IsNullOrWhiteSpace(Badge) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ProgressVisibility => Progress > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FavoriteVisibility => CanToggleFavorite ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MetadataVisibility => CanEditMetadata ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ExtendedActionsVisibility => CanToggleFavorite || CanEditMetadata
        ? Visibility.Visible
        : Visibility.Collapsed;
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
    internal PlaybackQueueEntry ToQueueEntry() => _queueEntry ??
        throw new InvalidOperationException("A collection is not directly playable.");

    public void SetThumbnail(string thumbnailPath, ImageSource? imageSource)
    {
        ImageSource = imageSource;
        if (_queueEntry is not null)
        {
            _queueEntry = _queueEntry with { ThumbnailPath = thumbnailPath };
        }

        OnPropertyChanged(nameof(ImageSource));
        OnPropertyChanged(nameof(ImageVisibility));
        OnPropertyChanged(nameof(PlaceholderVisibility));
    }

    public void SetCardSize(double posterWidth, double landscapeWidth)
    {
        var nextWidth = CardVariant == MediaCardVariant.Poster ? posterWidth : landscapeWidth;
        var nextHeight = CardVariant == MediaCardVariant.Poster
            ? Math.Round(nextWidth * 1.5)
            : Math.Round(nextWidth * 9 / 16);
        if (Math.Abs(_cardWidth - nextWidth) < 0.5 && Math.Abs(_cardHeight - nextHeight) < 0.5)
        {
            return;
        }

        _cardWidth = nextWidth;
        _cardHeight = nextHeight;
        OnPropertyChanged(nameof(CardWidth));
        OnPropertyChanged(nameof(CardHeight));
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

public sealed class MediaCreditDisplayGroup(string title, IEnumerable<MediaCreditViewModel> rows) : List<MediaCreditViewModel>(rows)
{
    public string Title { get; } = title;
    public override string ToString() => Title;
}
