using Koukei.Application.Models;
using Koukei.UI.Navigation;

namespace Koukei.UI.Tests;

public sealed class PrimaryWorkspaceRouteTests
{
    [Theory]
    [InlineData("film_tv")]
    [InlineData("sports")]
    [InlineData("performances")]
    [InlineData("music")]
    [InlineData("radio_podcasts")]
    [InlineData("voice_sound")]
    [InlineData("learning")]
    [InlineData("general")]
    public void Stable_routes_roundtrip_every_tab_of_the_workspace(string category)
    {
        foreach (var tab in MediaCategoryTabs.For(category))
        {
            var route = new MediaLibraryNavigationRoute(category, tab.Key, MediaLibraryItemKind.Video);
            Assert.True(MediaLibraryNavigationRoute.TryParse(route.NavigationKey, out var restored));
            Assert.Equal(route, restored);
            Assert.Equal(tab.Key, restored.Tab);
            Assert.Null(route.Category);
            Assert.Equal(MediaLibraryItemKind.Unknown, route.Family);
        }
        Assert.Equal(MediaCategoryTabs.For(category)[0].Key, new MediaLibraryNavigationRoute(category).Tab);
    }

    [Theory]
    [InlineData("media.film_tv.all..False", "movie")]
    [InlineData("media.performances.stage_performance..False", "theatre")]
    [InlineData("media.voice_sound.reading.Audio.False", "audiobook")]
    [InlineData("media.music.music_video..False", "music_video")]
    public void Older_route_keys_open_a_current_tab(string key, string tab)
    {
        Assert.True(MediaLibraryNavigationRoute.TryParse(key, out var route));
        Assert.Equal(tab, route.Tab);
    }

    [Fact]
    public void Pending_is_workflow_state_and_not_a_category()
    {
        var route = new MediaLibraryNavigationRoute("music", onlyUnclassified: true);
        Assert.True(MediaLibraryNavigationRoute.TryParse(route.NavigationKey, out var restored));
        Assert.True(restored.OnlyUnclassified); Assert.Null(restored.Tab); Assert.Equal(8, PrimaryMediaCategories.All.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => new MediaLibraryNavigationRoute("pending"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MediaLibraryNavigationRoute("music", medium: MediaLibraryItemKind.Image));
    }
    [Fact]
    public void Detail_selection_respects_medium_default_version_and_its_own_resume_part()
    {
        var audio = Guid.NewGuid(); var video = Guid.NewGuid();
        MediaFileSummary File(Guid version, MediaLibraryItemKind medium, int part, bool preferred = false, TimeSpan? progress = null) => new()
        {
            Id = Guid.NewGuid(), VersionId = version, VersionPartId = Guid.NewGuid(), PartIndex = part,
            MediaClass = medium, Role = MediaFileRole.Playable, IsPreferred = preferred, PlaybackPosition = progress,
            Availability = MediaAvailability.Missing
        };
        var a = File(audio, MediaLibraryItemKind.Audio, 0, true, TimeSpan.FromMinutes(5));
        var v0 = File(video, MediaLibraryItemKind.Video, 0);
        var v1 = File(video, MediaLibraryItemKind.Video, 1, progress: TimeSpan.FromSeconds(30));
        var detail = new MediaItemDetail { Files = [v0, v1, a] };
        Assert.Same(a, Koukei.UI.Helpers.MediaVersionChoice.Select(detail));
        Assert.Same(v1, Koukei.UI.Helpers.MediaVersionChoice.Select(detail, MediaLibraryItemKind.Video));
        var videoOnly = new MediaItemDetail { Files = [v0, a], PlaybackPosition = TimeSpan.FromMinutes(5) };
        Assert.Same(v0, Koukei.UI.Helpers.MediaVersionChoice.Select(videoOnly, MediaLibraryItemKind.Video));
        Assert.Null(Koukei.UI.Helpers.MediaVersionChoice.Select(videoOnly, MediaLibraryItemKind.Video)!.PlaybackPosition);
    }

}
