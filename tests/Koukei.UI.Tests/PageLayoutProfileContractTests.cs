using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class PageLayoutProfileContractTests
{
    [Theory]
    [InlineData("Pages/HomePage.xaml", "Standard", "Content")]
    [InlineData("Pages/SettingsPage.xaml", "Workspace", "Content")]
    [InlineData("Pages/PlaylistsPage.xaml", "Workspace", "Horizontal")]
    [InlineData("Pages/MediaAttentionPage.xaml", "Workspace", "Content")]
    [InlineData("Pages/MediaOrganizationPage.xaml", "Workspace", "Horizontal")]
    [InlineData("Pages/MediaLibraryPage.xaml", "Workspace", "Horizontal")]
    [InlineData("Pages/PlaylistDetailPage.xaml", "Detail", "Horizontal")]
    [InlineData("Pages/MediaCollectionDetailPage.xaml", "Detail", "Horizontal")]
    [InlineData("Pages/VideoDetailPage.xaml", "Detail", "None")]
    [InlineData("Pages/MediaDetailPage.xaml", "Detail", "None")]
    [InlineData("MediaImportWindow.xaml", "Workspace", "Horizontal")]
    public void Page_profiles_match_their_reading_browsing_or_management_role(string file, string profile, string padding)
    {
        var document = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, file));
        var scaffold = Assert.Single(document.Descendants(), element => element.Name.LocalName == "PageScaffold");
        Assert.Equal(profile, (string?)scaffold.Attribute("LayoutProfile"));
        Assert.Equal(padding, (string?)scaffold.Attribute("BodyPaddingMode"));
        Assert.DoesNotContain(document.Descendants(), element => element.Name.LocalName == "AdaptiveTrigger");
        if (profile == "Detail")
        {
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            Assert.Equal("RootLayout", (string?)scaffold.Attribute(xaml + "Name"));
            Assert.Contains(scaffold.Elements(), element => element.Name.LocalName == "PageScaffold.Body");
            Assert.Contains(scaffold.Elements(), element => element.Name.LocalName == "PageScaffold.NoticeContent");
            Assert.DoesNotContain(document.Descendants().Attributes(), attribute => attribute.Value.Contains("KoukeiDetailContentMaxWidth", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Short_windows_scroll_the_header_without_wrapping_virtualized_bodies()
    {
        var scaffold = Read("Controls/PageScaffold.xaml");
        var source = Read("Controls/PageScaffold.xaml.cs");
        var header = Read("Controls/KoukeiPageHeader.xaml");
        Assert.DoesNotContain("<ScrollViewer", scaffold, StringComparison.Ordinal);
        Assert.Contains("HeaderScrollViewer", header, StringComparison.Ordinal);
        Assert.Contains("KoukeiPageBodyMinimumViewportHeight", source, StringComparison.Ordinal);
        Assert.Contains("ActualHeight - footerHeight - noticeHeight - bodyReserve", source, StringComparison.Ordinal);
        Assert.Contains("Chrome_SizeChanged", scaffold, StringComparison.Ordinal);
        Assert.Contains("UpdateHeaderHeight()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Capped_profiles_and_footers_follow_the_same_content_axis()
    {
        var source = Read("Controls/PageScaffold.xaml.cs");
        var capPosition = source.IndexOf("width = Math.Min(width, contentMaxWidth)", StringComparison.Ordinal);
        var resolvePosition = source.IndexOf("ResponsiveLayout.Resolve(width)", StringComparison.Ordinal);
        Assert.True(capPosition >= 0);
        Assert.True(resolvePosition >= 0);
        Assert.True(capPosition < resolvePosition);
        Assert.Contains("Header.SetPaddingOverride(pagePadding)", source, StringComparison.Ordinal);
        Assert.Contains("DefaultFooter.SetLayoutOverride(breakpoint, pagePadding)", source, StringComparison.Ordinal);
        Assert.Contains("customStatusBar.SetLayoutOverride(breakpoint, pagePadding)", source, StringComparison.Ordinal);
        Assert.Contains("CustomFooterHost.MaxWidth = contentMaxWidth", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Footer_actions_get_their_own_column_and_status_can_shrink()
    {
        var document = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Resources", "ControlStyles.xaml"));
        var grid = document.Descendants().Single(element =>
            element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "FooterLayout"));
        var columns = grid.Elements().Single(element => element.Name.LocalName == "Grid.ColumnDefinitions");
        Assert.Equal(new[] { "*", "Auto" }, columns.Elements().Select(element => (string?)element.Attribute("Width")));
        var source = Read("Controls/PageStatusBar.cs");
        Assert.Contains("_paddingOverride ??", source, StringComparison.Ordinal);
        Assert.Contains("Grid.SetColumnSpan(_statusPresenter, stackActions || !hasActions ? 2 : 1)", source, StringComparison.Ordinal);
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, file));
}
