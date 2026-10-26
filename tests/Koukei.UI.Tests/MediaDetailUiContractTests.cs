using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaDetailUiContractTests
{
    [Fact]
    public void Movies_and_tv_series_share_one_responsive_detail_template()
    {
        var page = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaDetailPage.xaml"));
        var templateXaml = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "KoukeiMediaDetailTemplate.xaml"));
        var templateSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "KoukeiMediaDetailTemplate.xaml.cs"));

        Assert.Single(page.Descendants(), element =>
            element.Name.LocalName == "KoukeiMediaDetailTemplate");
        var pageXaml = page.ToString();
        foreach (var slot in new[]
                 {
                     "HeroArtworkContent", "HeroIdentityContent", "HeroActionsContent",
                     "OverviewContent", "FactsContent", "VersionContent", "SectionsContent"
                 })
        {
            Assert.Contains($"KoukeiMediaDetailTemplate.{slot}", pageXaml, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("KoukeiDetailContentMaxWidth", templateXaml, StringComparison.Ordinal);
        Assert.Contains("KoukeiPagePadding", templateXaml, StringComparison.Ordinal);
        Assert.Contains("BreakpointProperty", templateSource, StringComparison.Ordinal);
        Assert.DoesNotContain("<controls:KoukeiDetailBanner", templateXaml, StringComparison.Ordinal);
        
        Assert.Contains("HasOverviewProperty", templateSource, StringComparison.Ordinal);
        Assert.Contains("HasVersionProperty", templateSource, StringComparison.Ordinal);
        Assert.Contains("useTwoColumns", templateSource, StringComparison.Ordinal);
        Assert.Contains("KoukeiDetailSidebarWidth", templateSource, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaDetailKind", templateSource, StringComparison.Ordinal);
        foreach (var breakpoint in new[] { "Compact", "Medium", "Expanded", "Wide" })
        {
            Assert.Contains($"MinBreakpoint=\"{breakpoint}\"", templateXaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Shared_track_selector_preserves_page_specific_automation_and_selection_contracts()
    {
        var xaml = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "MediaTrackSelector.xaml"));
        var source = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "MediaTrackSelector.xaml.cs"));

        Assert.Contains("VideoSummary", source, StringComparison.Ordinal);
        Assert.Contains("AudioItemsSource", source, StringComparison.Ordinal);
        Assert.Contains("SubtitleItemsSource", source, StringComparison.Ordinal);
        Assert.Contains("SelectedAudioItemProperty", source, StringComparison.Ordinal);
        Assert.Contains("SelectedSubtitleItemProperty", source, StringComparison.Ordinal);
        Assert.Contains("AudioAutomationIdProperty", source, StringComparison.Ordinal);
        Assert.Contains("SubtitleAutomationIdProperty", source, StringComparison.Ordinal);
        Assert.Contains("AudioSelectionChanged", source, StringComparison.Ordinal);
        Assert.Contains("SubtitleSelectionChanged", source, StringComparison.Ordinal);
        Assert.Contains("MediaTrackSelector_AudioLabel", xaml, StringComparison.Ordinal);
        Assert.Contains("MediaTrackSelector_SubtitleLabel", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Media_detail_exposes_in_shell_cinematic_metadata_track_and_episode_surfaces()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaDetailPage.xaml"));
        var automationIds = document
            .Descendants()
            .Attributes()
            .Where(attribute => attribute.Name.LocalName is
                "AutomationProperties.AutomationId" or
                "AudioAutomationId" or
                "SubtitleAutomationId")
            .Select(attribute => attribute.Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("PageMediaDetail", automationIds);
        Assert.Contains("MediaDetailTitle", automationIds);
        Assert.Contains("MediaDetailBackdrop", automationIds);
        Assert.Contains("MediaDetailPlay", automationIds);
        Assert.Contains("MediaDetailAudioTracks", automationIds);
        Assert.Contains("MediaDetailSubtitleTracks", automationIds);
        Assert.Contains("MediaDetailEpisodeList", automationIds);

        var xaml = document.ToString();
        Assert.Contains("KoukeiCanvasBrush", xaml, StringComparison.Ordinal);
        Assert.Contains("HeroDateRuntime", xaml, StringComparison.Ordinal);
        Assert.Contains("HeroOfficialRatingBadge", xaml, StringComparison.Ordinal);
        Assert.Contains("HeroRatingPanel", xaml, StringComparison.Ordinal);
        Assert.Contains("KoukeiHeroPrimaryButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("OverviewToggleButton", xaml, StringComparison.Ordinal);
        Assert.Contains("KoukeiDetailCardStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("MediaTrackSelector", xaml, StringComparison.Ordinal);
        Assert.Contains("MediaDetailMemberTemplateSelector", xaml, StringComparison.Ordinal);
        Assert.Contains("PosterMemberVisualTemplate", xaml, StringComparison.Ordinal);
        Assert.Contains("LandscapeMemberVisualTemplate", xaml, StringComparison.Ordinal);
        Assert.Contains("PageStatePresenter", xaml, StringComparison.Ordinal);
        Assert.Contains("KoukeiMediaDetailTemplate", xaml, StringComparison.Ordinal);
        Assert.Contains("MemberInteractionStates", xaml, StringComparison.Ordinal);
        Assert.Contains("MediaDetail_OverviewToggle", xaml, StringComparison.Ordinal);

        var source = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaDetailPage.xaml.cs"));
        Assert.Contains("ApplyCredits(detail)", source, StringComparison.Ordinal);
        Assert.Contains("ApplyHeroArtwork(detail)", source, StringComparison.Ordinal);
        Assert.Contains("ApplyExternalLinks(detail)", source, StringComparison.Ordinal);
        Assert.Contains("ApplyTrackChoices(detail)", source, StringComparison.Ordinal);
        Assert.Contains("ApplyFileControls(detail)", source, StringComparison.Ordinal);
        Assert.Contains("VersionSelector.SetVersions(detail.Files, _selectedFileId, detail.PreferredFileId, Koukei.UI.Helpers.MediaVersionChoice.Select(detail, Route?.LibraryRoute.Medium)?.VersionId)", source, StringComparison.Ordinal);
        Assert.Contains("_selectedFileId = e.File.Id", source, StringComparison.Ordinal);
        Assert.Contains("ApplyTrackChoices(_detail)", source, StringComparison.Ordinal);
        Assert.Contains("ApplyMovieVersionVideos(_detail)", source, StringComparison.Ordinal);
        Assert.Contains("VersionSelector.SelectedFiles", source, StringComparison.Ordinal);
        Assert.Contains("foreach (var selectedFile in selectedFiles)", source, StringComparison.Ordinal);
        Assert.Contains("MembersHeader.Visibility = Visibility.Collapsed", source, StringComparison.Ordinal);
        Assert.Contains("var backdropPath = FindArtworkPath(detail, MediaArtworkKind.Banner) ?? FindArtworkPath(detail, MediaArtworkKind.Backdrop)", source, StringComparison.Ordinal);
        Assert.Contains("var thumbnailPath = FindArtworkPath(detail, MediaArtworkKind.Thumbnail)", source, StringComparison.Ordinal);
        Assert.Contains("_heroThumbnailPath = posterPath ?? thumbnailPath ?? backdropPath", source, StringComparison.Ordinal);
        Assert.Contains("_videoThumbnailPath = thumbnailPath", source, StringComparison.Ordinal);
        Assert.Contains("CreateImageSource(thumbnailPath, 768)", source, StringComparison.Ordinal);
        Assert.Contains("episode.ThumbnailPath", source, StringComparison.Ordinal);
        Assert.Contains("MediaThumbnailResolver.TryCreateVideoAsync(", source, StringComparison.Ordinal);
        Assert.Contains("files.SetThumbnailFileAsync(missing.ItemId, thumbnailPath, cancellationToken)", source, StringComparison.Ordinal);
        Assert.Contains("member.SetThumbnail(thumbnailPath, imageSource)", source, StringComparison.Ordinal);
        Assert.Contains("ArtworkOwnerId == missing.ItemId", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateVideoCardImageSource", source, StringComparison.Ordinal);
        Assert.DoesNotContain("BackdropImage.Source ?? LogoImage.Source", source, StringComparison.Ordinal);
        Assert.Contains("file.PartIndex ?? int.MaxValue", source, StringComparison.Ordinal);
        Assert.Contains("PlayPlaylistAsync(versionQueue, startIndex)", source, StringComparison.Ordinal);
        Assert.Contains("IsCurrentVideo = true", source, StringComparison.Ordinal);
        Assert.Contains("TracksCard.Visibility = Visibility.Collapsed", source, StringComparison.Ordinal);
        Assert.Contains("GetSelectedFile(detail)?.Path", source, StringComparison.Ordinal);
        Assert.Contains("MediaFileId: GetSelectedFile(detail)?.Id", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplyMovieVideos", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IsFileVersion", source, StringComparison.Ordinal);
        Assert.Contains("RedirectToVideoDetail(detail)", source, StringComparison.Ordinal);
        Assert.Contains("item.IsEpisode || item.IsRelatedVideo", source, StringComparison.Ordinal);
        Assert.Contains("VideoDetailNavigationRoute", source, StringComparison.Ordinal);
        Assert.Contains("Frame.BackStack.RemoveAt(lastIndex)", source, StringComparison.Ordinal);
        Assert.Contains("ApplyHeroMetadata(detail)", source, StringComparison.Ordinal);
        Assert.Contains("HeroTitle.Visibility = showLogo", source, StringComparison.Ordinal);
        Assert.Contains("JoinPeople(detail.People, MediaCreditRole.Director)", source, StringComparison.Ordinal);
        Assert.Contains("OverviewText_IsTextTrimmedChanged", source, StringComparison.Ordinal);
        Assert.Contains("ExternalLinkProviderKind.Imdb", source, StringComparison.Ordinal);
        Assert.Contains("ResponsiveLayout.Resolve(width)", source, StringComparison.Ordinal);
        var templateSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "KoukeiMediaDetailTemplate.xaml.cs"));
        Assert.Contains("BreakpointProperty", templateSource, StringComparison.Ordinal);
        Assert.Contains("DetailTemplate.HasOverview", source, StringComparison.Ordinal);
        Assert.Contains("DetailTemplate.HasVersion", source, StringComparison.Ordinal);
        Assert.Contains("MediaCardVariant.Poster", source, StringComparison.Ordinal);
        Assert.Contains("MediaCardVariant.Landscape", source, StringComparison.Ordinal);
        Assert.Contains("SelectTemplateCore(object item, DependencyObject container)", source, StringComparison.Ordinal);
        Assert.Contains("private DataTemplate ChooseTemplate(object item)", source, StringComparison.Ordinal);
        Assert.Contains("SetCardSize", source, StringComparison.Ordinal);
        Assert.Contains("LoadCollectionContentAsync", source, StringComparison.Ordinal);
        Assert.Contains("MediaCollectionKind.TvSeason", source, StringComparison.Ordinal);
        Assert.Contains("LoadSeasonVersionContentAsync", source, StringComparison.Ordinal);
        Assert.Contains("MediaVersionGroups.DefaultFiles(episodeDetail.Files", source, StringComparison.Ordinal);
        Assert.Contains("ApplySeasonVersionVideos(_memberItems)", source, StringComparison.Ordinal);
        Assert.Contains("var usesTitlelessVideoLayout = detail.DetailKind == MediaDetailKind.TvSeason", source, StringComparison.Ordinal);
        Assert.Contains("MembersHeader.Visibility = Visibility.Collapsed", source, StringComparison.Ordinal);
        Assert.Contains("MembersPlayButton.Visibility = Visibility.Collapsed", source, StringComparison.Ordinal);
        Assert.Contains("VersionSelector.SetVersions(Array.Empty<MediaFileSummary>(), null, null)", source, StringComparison.Ordinal);
        Assert.Contains("PlayPlaylistAsync(seasonQueue)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SetPreferredFileAsync(episodeFiles.Key", source, StringComparison.Ordinal);
        Assert.Contains("GetSimilarAsync", source, StringComparison.Ordinal);
        Assert.Contains("CreateCollectionQueueAsync", source, StringComparison.Ordinal);

        var windowSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "MainWindow.xaml.cs"));
        Assert.Contains("TitleBar.IsBackButtonVisible = RootFrame.CanGoBack;", windowSource, StringComparison.Ordinal);

        var collectionXaml = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml"));
        var collectionSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml.cs"));
        Assert.Contains("Visibility=\"{x:Bind DetailsVisibility, Mode=OneWay}\"", collectionXaml, StringComparison.Ordinal);
        Assert.Contains("item.Category == MediaLibraryCategory.TvEpisode", collectionSource, StringComparison.Ordinal);

        var categoryPageSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml.cs"));
        Assert.Contains("typeof(VideoDetailPage)", categoryPageSource, StringComparison.Ordinal);
        Assert.Contains("MediaDetailKind.TvEpisode or MediaDetailKind.Video", categoryPageSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Movies_and_series_have_discoverable_detail_navigation()
    {
        var librarySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));
        Assert.Contains("ItemDetailsRequested", librarySource, StringComparison.Ordinal);
        Assert.Contains("DetailsButton_Click", librarySource, StringComparison.Ordinal);

        var categorySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml.cs"));
        Assert.Contains("typeof(MediaDetailPage)", categorySource, StringComparison.Ordinal);
        Assert.Contains("MediaCollectionKind.MovieSeries", categorySource, StringComparison.Ordinal);
        Assert.Contains("MediaCollectionKind.TvSeries", categorySource, StringComparison.Ordinal);
        Assert.Contains("LibraryView.ConfigureCategoryNavigationRoute(", categorySource, StringComparison.Ordinal);
        var viewCatalogSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Helpers",
            "MediaLibraryViewCatalog.cs"));
        Assert.Contains("MediaLibraryCategory.Movie or MediaLibraryCategory.TvEpisode", viewCatalogSource, StringComparison.Ordinal);

        var mapperSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.Root,
            "Koukei.Application",
            "Services",
            "MediaBusMapper.cs"));
        Assert.Contains("DataMediaItemKind.MovieSeries => MediaLibraryCategory.Movie", mapperSource, StringComparison.Ordinal);
        Assert.Contains("DataMediaItemKind.TvSeries => MediaLibraryCategory.TvEpisode", mapperSource, StringComparison.Ordinal);

        var libraryPageSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));
        Assert.Contains("MediaLibraryViewKind.Poster", viewCatalogSource, StringComparison.Ordinal);
        Assert.Contains("PrefersPosterArtwork", libraryPageSource, StringComparison.Ordinal);
        Assert.Contains("PrefersPosterArtwork\n        ? PosterPath\n        : ThumbnailPath", libraryPageSource.Replace("\r\n", "\n"), StringComparison.Ordinal);

        var posterViewSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml.cs"));
        Assert.Contains("PosterSource = CreateImageSource(item.PosterPath)", posterViewSource, StringComparison.Ordinal);
        Assert.Contains("PosterSource = CreateImageSource(collection.PosterPath)", posterViewSource, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateImageSource(item.PosterPath, item.ThumbnailPath", posterViewSource, StringComparison.Ordinal);


    }

    [Fact]
    public void Detail_member_cards_expose_an_adaptive_standard_context_menu()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaDetailPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var template = document.Descendants().Single(element =>
            element.Name.LocalName == "DataTemplate" &&
            (string?)element.Attribute(x + "Key") == "MemberTemplate");
        var menu = Assert.Single(template.Descendants(), element =>
            element.Name.LocalName == "MenuFlyout");
        var children = menu.Elements().ToArray();

        Assert.Equal(
            ["MenuFlyoutItem", "MenuFlyoutItem", "MenuFlyoutItem", "MenuFlyoutSeparator", "MenuFlyoutItem", "MenuFlyoutSubItem"],
            children.Select(element => element.Name.LocalName));
        Assert.Equal(
            ["MediaDetailContextPlay", "MediaDetailContextDetails", "MediaDetailContextAddToQueue", "MediaDetailContextFavorite", "MediaDetailContextMetadata"],
            children.Where(element => element.Name.LocalName != "MenuFlyoutSeparator")
                .Select(GetAutomationId));
        Assert.Equal("{x:Bind IsPlayable, Mode=OneWay}", GetAttribute(children[0], "IsEnabled"));
        Assert.Equal("{x:Bind IsPlayable, Mode=OneWay}", GetAttribute(children[2], "IsEnabled"));
        Assert.Equal("{x:Bind FavoriteVisibility, Mode=OneWay}", GetAttribute(children[4], "Visibility"));
        Assert.Equal("{x:Bind MetadataVisibility, Mode=OneWay}", GetAttribute(children[5], "Visibility"));
        Assert.Equal("MemberPlayMenuFlyoutItem_Click", GetAttribute(children[0], "Click"));
        Assert.Equal("MemberDetailsMenuFlyoutItem_Click", GetAttribute(children[1], "Click"));
        Assert.Equal("MemberAddToQueueMenuFlyoutItem_Click", GetAttribute(children[2], "Click"));
        Assert.Equal("MemberFavoriteMenuFlyoutItem_Click", GetAttribute(children[4], "Click"));

        var metadataIds = children[5].Elements()
            .Where(element => element.Name.LocalName == "MenuFlyoutItem")
            .Select(GetAutomationId);
        Assert.Equal(
            ["MediaDetailContextIdentifyMetadata", "MediaDetailContextUpdateOnlineMetadata", "MediaDetailContextEditMetadata", "MediaDetailContextManageImages"],
            metadataIds);

        var source = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaDetailPage.xaml.cs"));
        Assert.Contains("PlayInOwnerSequence", source, StringComparison.Ordinal);
        Assert.Contains("FavoriteVisibility => CanToggleFavorite", source, StringComparison.Ordinal);
        Assert.Contains("MetadataVisibility => CanEditMetadata", source, StringComparison.Ordinal);
        Assert.Contains("IsCurrentVideo", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IsFileVersion", source, StringComparison.Ordinal);
    }

    private static string? GetAutomationId(XElement element) =>
        GetAttribute(element, "AutomationProperties.AutomationId");

    private static string? GetAttribute(XElement element, string localName) =>
        element.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == localName)?.Value;
}
