using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class AudioPlayerPageContractTests
{
    [Fact]
    public void Full_player_uses_navigation_and_shared_session_instead_of_another_overlay_or_clock()
    {
        var root = RepositoryPaths.UiProjectDirectory;
        var shell = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        var shellXaml = File.ReadAllText(Path.Combine(root, "MainWindow.xaml"));
        var page = File.ReadAllText(Path.Combine(root, "Pages/AudioPlayerPage.xaml.cs"));
        var session = File.ReadAllText(Path.Combine(root, "Services/AudioPlayerSession.cs"));
        Assert.DoesNotContain("AudioExpandedLayer", shellXaml);
        Assert.Contains("Navigate(typeof(AudioPlayerPage))", shell);
        Assert.Contains("RootFrame.Content is not AudioPlayerPage", shell);
        Assert.Contains("_audioSession.HasMedia", shell);
        Assert.DoesNotContain("CreateTimer", page);
        Assert.DoesNotContain("player.StateChanged", page);
        foreach (var eventName in new[] { "StateChanged", "MediaChanged", "PositionChanged" })
        {
            Assert.Contains($"_session.{eventName} +=", page);
            Assert.Contains($"_session.{eventName} -=", page);
        }
        Assert.Contains("if (_dispatcher is not null) return", session);
        Assert.Contains("player.StateChanged -=", session);
        Assert.Contains("version != MediaVersion", session);
        Assert.Contains("generation == _model.Generation", page);
    }

    [Fact]
    public void Lyrics_remain_virtualized_and_use_shared_page_controls()
    {
        var root = RepositoryPaths.UiProjectDirectory;
        var document = XDocument.Load(Path.Combine(root, "Pages/AudioPlayerPage.xaml"));
        var lyrics = document.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "LyricsList"));
        Assert.Equal("ListView", lyrics.Name.LocalName);
        Assert.DoesNotContain(lyrics.Ancestors(), a => a.Name.LocalName == "ScrollViewer");
        Assert.Contains(document.Descendants(), e => e.Name.LocalName == "PageScaffold");
        Assert.Contains(document.Descendants(), e => e.Name.LocalName == "PlayerSeekBar");
        Assert.Contains(document.Descendants(), e => e.Attributes().Any(a => a.Value.Contains("ActiveIndicatorVisibility")));

    }
}
