using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaVersionAndVideoDetailUiContractTests
{
    [Fact]
    public void Generic_version_selector_is_accessible_virtualized_and_session_scoped()
    {
        var xamlPath = Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "MediaVersionSelector.xaml");
        var codePath = Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "MediaVersionSelector.xaml.cs");
        var document = XDocument.Load(xamlPath);
        var xaml = document.ToString();
        var source = File.ReadAllText(codePath);

        Assert.Contains("MediaVersionSelectorButton", xaml, StringComparison.Ordinal);
        Assert.Contains("ListView", xaml, StringComparison.Ordinal);
        Assert.Contains("SelectionVisibility", xaml, StringComparison.Ordinal);
        Assert.Contains("SetPreferredRequested", source, StringComparison.Ordinal);
        Assert.Contains("DetailsRequested", source, StringComparison.Ordinal);
        Assert.Contains("MediaVersionGroups.FromFiles", source, StringComparison.Ordinal);
        Assert.Contains("public IReadOnlyList<MediaFileSummary> SelectedFiles", source, StringComparison.Ordinal);
        Assert.Contains("Visibility = Versions.Count > 1", source, StringComparison.Ordinal);
        Assert.Contains("SelectorButton.Focus", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Video_detail_switches_versions_through_one_selector_without_embedding_a_player()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "VideoDetailPage.xaml"));
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "VideoDetailPage.xaml.cs"));

        Assert.Contains("PageVideoDetail", xaml, StringComparison.Ordinal);
        Assert.Contains("MediaVersionSelector", xaml, StringComparison.Ordinal);
        Assert.Contains("PageStatePresenter", xaml, StringComparison.Ordinal);
        Assert.Contains("MediaTrackSelector", xaml, StringComparison.Ordinal);
        Assert.Contains("KoukeiVideoDetailBackdropScrimBrush", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("KoukeiDetailBanner", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("KoukeiOnImageSoftScrimBrush", xaml, StringComparison.Ordinal);
        Assert.Contains("VideoDetailAudioTracks", xaml, StringComparison.Ordinal);
        Assert.Contains("VideoDetailSubtitleTracks", xaml, StringComparison.Ordinal);
        Assert.Contains("MediaFileId: file.Id", source, StringComparison.Ordinal);
        Assert.Contains("var position = _selectedFile?.PlaybackPosition;", source, StringComparison.Ordinal);
        Assert.DoesNotContain("_selectedFile.PlaybackPosition ?? _detail?.PlaybackPosition", source, StringComparison.Ordinal);
        Assert.Contains("PreferredAudioFfIndex", source, StringComparison.Ordinal);
        Assert.Contains("DisableSubtitles", source, StringComparison.Ordinal);
        Assert.Contains("SetDefaultVersionAsync", source, StringComparison.Ordinal);
        Assert.Contains("VersionSelector.SetVersions(detail.Files, _selectedFile?.Id, _preferredFileId, _selectedFile?.VersionId)", source, StringComparison.Ordinal);
        Assert.Contains("detail.DetailKind == MediaDetailKind.TvEpisode", source, StringComparison.Ordinal);
        Assert.DoesNotContain("VersionSelector.Visibility = Visibility.Collapsed", source, StringComparison.Ordinal);
        Assert.Contains("_selectedFile = e.File", source, StringComparison.Ordinal);
        Assert.Contains("_selectedVersionFiles = e.Files", source, StringComparison.Ordinal);
        Assert.Contains("PlayPlaylistAsync(queue, Math.Max(0, startIndex))", source, StringComparison.Ordinal);
        Assert.Contains("ApplySelectedFile()", source, StringComparison.Ordinal);
        Assert.DoesNotContain("VideoDetailVersionCards", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("VersionsSection", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("VersionCardsList", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("VideoVersionCardViewModel", source, StringComparison.Ordinal);
        Assert.DoesNotContain("RebuildOtherVersions", source, StringComparison.Ordinal);
        Assert.Contains("int decodeWidth = 1280", source, StringComparison.Ordinal);
        Assert.Contains("key.Replace('.', '/')", source, StringComparison.Ordinal);
        Assert.Contains("catch", source, StringComparison.Ordinal);
        Assert.Contains("return fallback", source, StringComparison.Ordinal);
        Assert.DoesNotContain("TrackSummaries", source, StringComparison.Ordinal);
        foreach (var breakpoint in new[] { "Compact", "Medium", "Expanded", "Wide" })
        {
            Assert.Contains($"MinBreakpoint=\"{breakpoint}\"", xaml, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("SwapChainPanel", xaml, StringComparison.Ordinal);

        var playerXaml = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "PlayerWindow.xaml"));
        Assert.DoesNotContain("MediaVersionSelector", playerXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Hierarchy_routes_episodes_related_videos_and_movie_versions_to_video_detail()
    {
        var detail = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaDetailPage.xaml.cs"));
        var collection = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaCollectionDetailPage.xaml.cs"));
        var category = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaCategoryPage.xaml.cs"));
        var route = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Navigation", "VideoDetailNavigationRoute.cs"));

        Assert.Contains("item.IsEpisode || item.IsRelatedVideo", detail, StringComparison.Ordinal);
        Assert.Contains("mediaFileId", detail, StringComparison.Ordinal);
        Assert.Contains("typeof(VideoDetailPage)", collection, StringComparison.Ordinal);
        Assert.Contains("MediaCollectionKind.MovieSeries", category, StringComparison.Ordinal);
        Assert.Contains("MediaCollectionKind.TvSeries", category, StringComparison.Ordinal);
        Assert.Contains("MediaCollectionKind.TvSeason", category, StringComparison.Ordinal);
        Assert.Contains("MediaDetailKind.TvEpisode or MediaDetailKind.Video", category, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaDetailKind.Video or MediaDetailKind.MusicVideo", category, StringComparison.Ordinal);
        Assert.Contains("Guid? MediaFileId", route, StringComparison.Ordinal);
        Assert.Contains("Guid? ReturnItemId", route, StringComparison.Ordinal);
    }

    [Fact]
    public void Related_videos_are_separate_from_versions_and_folded_from_the_video_library()
    {
        var detailXaml = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaDetailPage.xaml"));
        var detailCode = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaDetailPage.xaml.cs"));
        var library = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaLibraryPage.xaml.cs"));

        Assert.Contains("RelatedVideosSection", detailXaml, StringComparison.Ordinal);
        Assert.Contains("AddRelatedVideoButton", detailXaml, StringComparison.Ordinal);
        Assert.Contains("OrganizeRelatedVideoButton", detailXaml, StringComparison.Ordinal);
        Assert.Contains("ApplyRelatedVideos(detail)", detailCode, StringComparison.Ordinal);
        Assert.Contains("OpenRelatedVideoAsync", detailCode, StringComparison.Ordinal);
        Assert.Contains("MediaOrganizationNavigationRoute", detailCode, StringComparison.Ordinal);
        Assert.Contains("MediaRelatedVideoScope.UnrelatedOnly", library, StringComparison.Ordinal);
    }
}
