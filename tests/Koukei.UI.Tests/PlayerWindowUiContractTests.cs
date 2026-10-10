using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class PlayerWindowUiContractTests
{
    [Fact]
    public void Video_canvas_is_rendered_behind_the_swap_chain_panel()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "PlayerWindow.xaml"));

        var swapChainPanel = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "SwapChainPanel" &&
                (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "VideoPanel");

        Assert.Null(swapChainPanel.Attribute("Background"));
        Assert.Contains(
            document.Descendants().Where(element => element.Name.LocalName == "Grid"),
            element => (string?)element.Attribute("Background") ==
                "{ThemeResource KoukeiVideoCanvasBrush}");
    }
}
