using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class DetailLayoutArchitectureContractTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("MediaCollectionDetailPage.xaml", "MemberList")]
    [InlineData("PlaylistDetailPage.xaml", "ItemList")]
    public void Member_lists_keep_a_bounded_body_and_independent_footer(string file, string listName)
    {
        var page = Load("Pages", file);
        var list = page.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == listName);
        Assert.Equal("ListView", list.Name.LocalName);
        Assert.Contains(list.Ancestors(), element => element.Name.LocalName == "PageScaffold.Body");
        Assert.DoesNotContain(list.Ancestors(), element => element.Name.LocalName is "ScrollViewer" or "StackPanel");
        Assert.Contains(page.Descendants(), element => element.Name.LocalName == "PageScaffold.FooterContent");
    }

    [Fact]
    public void Cinematic_content_uses_workspace_gutters_and_the_parent_breakpoint()
    {
        var template = Load("Controls", "KoukeiMediaDetailTemplate.xaml");
        foreach (var name in new[] { "DetailContentAxis" })
        {
            var axis = template.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == name);
            Assert.Null(axis.Attribute("MaxWidth"));
            Assert.Equal("{StaticResource KoukeiPagePadding}", (string?)axis.Attribute("Padding"));
        }
        Assert.DoesNotContain(template.Descendants(), element => element.Name.LocalName is "PageScaffold" or "AdaptiveTrigger");
        var page = Load("Pages", "MediaDetailPage.xaml");
        var host = page.Descendants().Single(element => element.Name.LocalName == "KoukeiMediaDetailTemplate");
        Assert.Equal("{x:Bind RootLayout.Breakpoint, Mode=OneWay}", (string?)host.Attribute("Breakpoint"));
    }

    private static XDocument Load(string directory, string file) =>
        XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, directory, file));
}
