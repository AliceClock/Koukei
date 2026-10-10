using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaCollectionNavigationContractTests
{
    private static readonly string[] CategoryNavigationIds =
    [
        "NavVideoMovie",
        "NavVideoTvShow",
        "NavVideoMusicVideo",
        "NavVideoRecording",
        "NavVideoOther",
        "NavAudioMusic",
        "NavAudioBook",
        "NavAudioRadioEpisode",
        "NavAudioRecording",
        "NavAudioOther"
    ];

    /// <summary>
    /// Navigation keeps only the 视频 and 音频 families; their categories (and each family's
    /// playlists) are tabs of the family page, which keep the former navigation ids.
    /// </summary>
    [Fact]
    public void Every_playable_category_is_a_tab_of_its_family_page()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "MainWindow.xaml"));
        var navigationIds = document
            .Descendants()
            .Where(element => element.Name.LocalName == "NavigationViewItem")
            .SelectMany(element => element.Attributes())
            .Where(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId")
            .Select(attribute => attribute.Value)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("NavVideoLibrary", navigationIds);
        Assert.Contains("NavAudioLibrary", navigationIds);
        Assert.DoesNotContain("NavMediaLibrary", navigationIds);
        Assert.DoesNotContain("NavPlaylists", navigationIds);
        Assert.All(CategoryNavigationIds, id => Assert.DoesNotContain(id, navigationIds));

        var bar = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "LibraryFamilyBar.xaml.cs"));
        Assert.All(CategoryNavigationIds, id => Assert.Contains($"\"{id}\"", bar, StringComparison.Ordinal));
        Assert.Contains("\"NavVideoPlaylists\"", bar, StringComparison.Ordinal);
        Assert.Contains("\"NavAudioPlaylists\"", bar, StringComparison.Ordinal);
        Assert.Equal(CategoryNavigationIds.Length, CategoryNavigationIds.Distinct().Count());
    }

    [Fact]
    public void Audio_categories_use_the_shared_media_library_page()
    {
        var categoryXamlPath = Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml");
        var categoryDocument = XDocument.Load(categoryXamlPath);
        var libraryView = Assert.Single(categoryDocument.Descendants(), element =>
            element.Name.LocalName == "MediaLibraryPage" &&
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name" &&
                attribute.Value == "LibraryView"));
        Assert.Null((string?)libraryView.Attribute("Visibility"));
        Assert.DoesNotContain(categoryDocument.Descendants(), element =>
            element.Name.LocalName == "PosterMediaLibraryView");
        Assert.DoesNotContain(categoryDocument.Descendants(), element =>
            element.Name.LocalName == "PageScaffold");

        var categorySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml.cs"));
        Assert.Contains("LibraryView.ConfigureCategoryNavigationRoute(", categorySource, StringComparison.Ordinal);

        var libraryXaml = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml"));
        Assert.Contains("LayoutProfile=\"Workspace\"", libraryXaml, StringComparison.Ordinal);
        Assert.Contains("BodyPaddingMode=\"Horizontal\"", libraryXaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.AutomationId=\"LibrarySearchBox\"", libraryXaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.AutomationId=\"MediaLibraryGrid\"", libraryXaml, StringComparison.Ordinal);
        Assert.Contains("local:PosterMediaLibraryView", libraryXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Media_library_page_hosts_semantic_presentation_views()
    {
        var libraryXaml = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml"));
        var librarySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));
        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "MediaLibraryViewHost.cs"));
        var catalogSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Helpers",
            "MediaLibraryViewCatalog.cs"));

        Assert.Contains("controls:MediaLibraryViewHost", libraryXaml, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.AutomationId=\"MediaLibraryViewHost\"", libraryXaml, StringComparison.Ordinal);
        foreach (var kind in new[] { "Poster", "Album", "Bookshelf", "Tile", "List" })
        {
            Assert.Contains($"MediaLibraryViewKind.{kind}", librarySource, StringComparison.Ordinal);
            Assert.Contains(kind, hostSource, StringComparison.Ordinal);
        }

        Assert.Contains("MediaLibraryCategory.Music => allowPosterView ? MediaLibraryViewKind.Album : MediaLibraryViewKind.Tile", catalogSource, StringComparison.Ordinal);
        Assert.Contains("MediaLibraryCategory.AudioBook => MediaLibraryViewKind.Bookshelf", catalogSource, StringComparison.Ordinal);
        Assert.Contains("MediaLibraryCategory.RadioEpisode or", catalogSource, StringComparison.Ordinal);
        Assert.Contains("MediaLibraryViewKind.List", catalogSource, StringComparison.Ordinal);
        Assert.Contains("MediaLibraryViewKind.Tile", catalogSource, StringComparison.Ordinal);
        Assert.Contains("allowPosterView", catalogSource, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml")));
    }

    [Fact]
    public void Collection_categories_and_detail_page_have_real_navigation_contracts()
    {
        var librarySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));
        foreach (var mapping in new[]
        {
            "MediaLibraryCategory.Music => MediaCollectionKind.MusicAlbum",
            "MediaLibraryCategory.AudioBook => MediaCollectionKind.AudioBookSeries",
            "MediaLibraryCategory.RadioEpisode => MediaCollectionKind.Radio",
            "MediaLibraryCategory.Movie => MediaCollectionKind.MovieSeries",
            "MediaLibraryCategory.TvEpisode => MediaCollectionKind.TvSeries"
        })
        {
            Assert.Contains(mapping, librarySource, StringComparison.Ordinal);
        }

        var categorySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml.cs"));
        Assert.Contains(
            "CreateCollectionNavigationRoute(e.StructureId)",
            categorySource,
            StringComparison.Ordinal);

        var detailDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml"));
        var detailAutomationIds = detailDocument
            .Descendants()
            .Attributes()
            .Where(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId")
            .Select(attribute => attribute.Value)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("PageMediaCollectionDetail", detailAutomationIds);
        Assert.Contains("MediaCollectionSeasonGrid", detailAutomationIds);
        Assert.Contains("MediaCollectionMemberList", detailAutomationIds);

        var mainWindowSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "MainWindow.xaml.cs"));
        Assert.Contains(
            "SynchronizeCollectionOwnerNavigationSelection(collectionRoute.OwnerRoute)",
            mainWindowSource,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Collection_pages_expose_creation_and_media_management_contracts()
    {
        var categoryDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml"));
        var categoryIds = GetAutomationIds(categoryDocument);
        Assert.DoesNotContain("MediaCollectionCreate", categoryIds);
        Assert.DoesNotContain("MediaCollectionCreateEmpty", categoryIds);

        var categorySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml.cs"));
        Assert.Contains("LibraryView.StructureCreated +=", categorySource, StringComparison.Ordinal);
        Assert.Contains("CreateCollectionNavigationRoute(e.StructureId)", categorySource, StringComparison.Ordinal);

        var detailDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml"));
        var detailIds = GetAutomationIds(detailDocument);
        Assert.Contains("MediaCollectionAddMedia", detailIds);
        Assert.Contains("MediaCollectionEmptyAddMedia", detailIds);
        Assert.Contains("MediaCollectionCreateSeason", detailIds);

        var detailSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml.cs"));
        Assert.Contains("MediaCollectionKind.TvSeason", detailSource, StringComparison.Ordinal);
        Assert.Contains("parentCollectionId: series.Id", detailSource, StringComparison.Ordinal);
        Assert.Contains("await LoadDetailAsync(Route);", detailSource, StringComparison.Ordinal);
        Assert.Contains("MediaOrganizationNavigationRoute", detailSource, StringComparison.Ordinal);
        Assert.Contains("preferredCollectionId", detailSource, StringComparison.Ordinal);
        Assert.Contains("preferredSeasonId", detailSource, StringComparison.Ordinal);
        Assert.Contains("detail.ParentCollectionId", detailSource, StringComparison.Ordinal);
        Assert.Contains("OpenAddMediaBrowser();", detailSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Collection_owner_route_preserves_library_scope()
    {
        var routeSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Navigation",
            "MediaCollectionNavigationRoute.cs"));
        Assert.Contains("MediaLibraryNavigationRoute LibraryRoute", routeSource, StringComparison.Ordinal);
        Assert.Contains("public object OwnerRoute", routeSource, StringComparison.Ordinal);
        Assert.Contains("MediaCollectionAddItemsNavigationRoute", routeSource, StringComparison.Ordinal);

        var categorySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml.cs"));
        Assert.Contains("LibraryView.ConfigureCategoryNavigationRoute(", categorySource, StringComparison.Ordinal);
        Assert.Contains("new MediaCollectionNavigationRoute(", categorySource, StringComparison.Ordinal);
        Assert.Contains("Route ?? throw new InvalidOperationException", categorySource, StringComparison.Ordinal);
    }

    [Fact]
    public void Structure_detail_can_remove_members_without_deleting_media()
    {
        var detailDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml"));
        var automationIds = GetAutomationIds(detailDocument);
        Assert.Contains("MediaStructureSelectMembers", automationIds);
        Assert.Contains("MediaStructureRemoveMembers", automationIds);
        Assert.Contains("MediaStructureCancelMemberSelection", automationIds);

        var detailSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml.cs"));
        Assert.Contains("MediaDeletionCoordinator.ConfirmAndDeleteAsync", detailSource, StringComparison.Ordinal);
        Assert.Contains("Operation = MediaDeletionOperation.CollectionMembership", detailSource, StringComparison.Ordinal);
        Assert.Contains("DirectMembersOnly = _currentDetail?.Kind == MediaCollectionKind.TvSeries", detailSource, StringComparison.Ordinal);
        var resources = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Strings", "en-US", "Resources.resw"));
        Assert.Contains("Media records, favorites, playback history, and original files on disk will be kept.", resources, StringComparison.Ordinal);
    }

    [Fact]
    public void Structure_detail_can_delete_the_collection_without_deleting_media()
    {
        var detailDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml"));
        Assert.Contains("MediaCollectionDelete", GetAutomationIds(detailDocument));

        var detailSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCollectionDetailPage.xaml.cs"));
        Assert.Contains("DeleteCollectionMenuFlyoutItem_Click", detailSource, StringComparison.Ordinal);
        Assert.Contains("MediaDeletionCoordinator.ConfirmAndDeleteAsync", detailSource, StringComparison.Ordinal);
        Assert.Contains("MediaDeletionOperation.CollectionStructure", detailSource, StringComparison.Ordinal);
        Assert.Contains("Ids = [detail.Id]", detailSource, StringComparison.Ordinal);

        var busContract = File.ReadAllText(Path.Combine(
            RepositoryPaths.Root,
            "Koukei.Application",
            "Services",
            "IMediaLifecycleBus.cs"));
        Assert.Contains("Task<MediaDeletionPreview> PreviewDeleteAsync(", busContract, StringComparison.Ordinal);
        Assert.Contains("Task<MediaDeletionResult> DeleteAsync(", busContract, StringComparison.Ordinal);
    }

    private static HashSet<string> GetAutomationIds(XDocument document) => document
        .Descendants()
        .Attributes()
        .Where(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId")
        .Select(attribute => attribute.Value)
        .ToHashSet(StringComparer.Ordinal);
}
