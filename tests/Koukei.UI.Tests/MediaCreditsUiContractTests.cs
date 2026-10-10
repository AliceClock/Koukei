using System.Xml.Linq;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaCreditsUiContractTests
{
    [Theory]
    [InlineData(MediaCreditWorkFamily.Video, MediaLibraryCategory.Movie, MediaCollectionKind.Unknown, CreditWorkPageKind.Media)]
    [InlineData(MediaCreditWorkFamily.Video, MediaLibraryCategory.TvEpisode, MediaCollectionKind.Unknown, CreditWorkPageKind.Video)]
    [InlineData(MediaCreditWorkFamily.Video, MediaLibraryCategory.TvEpisode, MediaCollectionKind.TvSeries, CreditWorkPageKind.Media)]
    [InlineData(MediaCreditWorkFamily.Audio, MediaLibraryCategory.Music, MediaCollectionKind.MusicAlbum, CreditWorkPageKind.Collection)]
    [InlineData(MediaCreditWorkFamily.Audio, MediaLibraryCategory.AudioBook, MediaCollectionKind.AudioBookSeries, CreditWorkPageKind.Collection)]
    [InlineData(MediaCreditWorkFamily.Audio, MediaLibraryCategory.Music, MediaCollectionKind.Unknown, CreditWorkPageKind.Media)]
    public void Works_use_existing_detail_destinations(MediaCreditWorkFamily family, MediaLibraryCategory category, MediaCollectionKind collection, CreditWorkPageKind page)
    {
        var id = Guid.NewGuid();
        var destination = MediaCreditWorkNavigation.Resolve(new() { Id = id, Family = family, Category = category, CollectionKind = collection, CanOpenDetails = true });
        Assert.NotNull(destination);
        Assert.Equal(page, destination.Page);
        Assert.Equal(id, destination.Id);
    }

    [Fact]
    public void Unsupported_types_do_not_create_broken_routes()
    {
        Assert.Null(MediaCreditWorkNavigation.Resolve(new() { Id = Guid.NewGuid(), Family = MediaCreditWorkFamily.Images }));
        Assert.Null(MediaCreditWorkNavigation.Resolve(new() { Id = Guid.NewGuid(), Family = MediaCreditWorkFamily.Other }));
        Assert.Null(MediaCreditWorkNavigation.Resolve(new() { Family = MediaCreditWorkFamily.Video, CanOpenDetails = true }));
    }

    [Fact]
    public void Credit_details_remain_accessible_without_directory_pages_and_keep_two_axis_virtualization()
    {
        var shell = Load("MainWindow.xaml");
        foreach (var id in new[] { "NavPeople", "NavStudios" })
            Assert.DoesNotContain(shell.Descendants(), node => (string?)node.Attribute("AutomationProperties.AutomationId") == id);
        foreach (var name in new[] { "PeoplePage", "StudiosPage" })
        {
            Assert.False(File.Exists(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", name + ".xaml")));
        }
        var page = Load("Pages", "PersonDetailPage.xaml");
        Assert.NotNull(page.Root!.Attribute("AutomationProperties.AutomationId"));
        Assert.Single(page.Descendants(), node => node.Name.LocalName == "MediaCreditsView");
        var mediaDetail = Load("Pages", "MediaDetailPage.xaml");
        Assert.Contains(mediaDetail.Descendants(), node => (string?)node.Attribute("ItemClick") == "Credit_ItemClick");
        Assert.Contains(mediaDetail.Descendants(), node => (string?)node.Attribute("Click") == "StudioLink_Click");
        Assert.Single(Load("Pages", "StudioDetailPage.xaml").Descendants(), node => node.Name.LocalName == "MediaCreditsView");
        var view = Load("Controls", "MediaCreditsView.xaml");
        var list = Assert.Single(view.Descendants(), node => node.Name.LocalName == "ListView");
        Assert.Single(list.Descendants(), node => node.Name.LocalName == "ItemsStackPanel");
        var shelf = Load("Controls", "MediaCreditShelf.xaml");
        var grid = Assert.Single(shelf.Descendants(), node => node.Name.LocalName == "GridView");
        Assert.DoesNotContain(grid.Ancestors(), node => node.Name.LocalName == "ScrollViewer");
        var panel = Assert.Single(grid.Descendants(), node => node.Name.LocalName == "ItemsWrapGrid");
        Assert.Equal("Vertical", (string?)panel.Attribute("Orientation"));
        Assert.Equal("1", (string?)panel.Attribute("MaximumRowsOrColumns"));
        Assert.Equal("Disabled", (string?)grid.Attribute("ScrollViewer.VerticalScrollMode"));
        var hero = Load("Controls", "KoukeiCinematicHero.xaml");
        Assert.DoesNotContain(hero.Descendants(), node => node.Name.LocalName == "ScrollViewer");
        Assert.Single(Load("Controls", "KoukeiMediaDetailTemplate.xaml").Descendants(), node => node.Name.LocalName == "KoukeiCinematicHero");
        Assert.Contains(view.Descendants(), node => node.Name.LocalName == "PageStatePresenter" && node.Attribute("RetryRequested") is not null);
        foreach (var locale in new[] { "en-US", "zh-CN" })
        {
            var resources = Load("Strings", locale, "Resources.resw").Descendants("data").ToDictionary(node => (string)node.Attribute("name")!, node => node.Element("value")!.Value);
            foreach (var role in Enum.GetValues<MediaCreditRole>()) Assert.False(string.IsNullOrWhiteSpace(resources["Credits_Role_" + role]));
            foreach (var uid in view.Descendants().Attributes().Where(attribute => attribute.Name.LocalName == "Uid").Select(attribute => attribute.Value))
                Assert.Contains(resources, pair => pair.Key.StartsWith(uid + ".", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(pair.Value));
        }
    }

    private static XDocument Load(params string[] path) => XDocument.Load(Path.Combine(new[] { RepositoryPaths.UiProjectDirectory }.Concat(path).ToArray()));
}
