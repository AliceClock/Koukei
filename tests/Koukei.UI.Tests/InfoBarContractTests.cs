using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class InfoBarContractTests
{
    [Fact]
    public void Every_existing_notice_declares_its_display_semantics_and_uses_the_shared_style()
    {
        var paths = Directory.EnumerateFiles(RepositoryPaths.UiProjectDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));
        var bars = paths.SelectMany(path => XDocument.Load(path).Descendants().Where(element => element.Name.LocalName == "InfoBar")).ToArray();
        Assert.NotEmpty(bars);
        foreach (var bar in bars)
        {
            Assert.Equal("{StaticResource KoukeiInfoBarStyle}", bar.Attribute("Style")?.Value);
            var kind = bar.Attributes().Single(attribute => attribute.Name.LocalName == "InfoBarFeedback.Kind").Value;
            Assert.Contains(kind, new[] { "Feedback", "Condition", "Progress", "Confirmation", "Suggestion" });
            if (kind == "Progress") Assert.Equal("False", bar.Attribute("IsClosable")?.Value);
            Assert.Null(bar.Attribute("Height"));
        }
    }

    [Fact]
    public void Shared_style_preserves_the_native_template_severity_colors_and_high_contrast_border()
    {
        var styles = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Resources", "ControlStyles.xaml"));
        var style = styles.Descendants().Single(element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Key" && attribute.Value == "KoukeiInfoBarStyle"));
        var setters = style.Elements().Select(element => element.Attribute("Property")?.Value).ToArray();
        Assert.DoesNotContain("Template", setters);
        Assert.DoesNotContain("Background", setters);
        Assert.DoesNotContain("BorderThickness", setters);
        Assert.Contains("CornerRadius", setters);
        Assert.Contains("controls:InfoBarFeedback.IsEnabled", setters);
    }

    [Fact]
    public void Single_notice_scaffolds_bind_visibility_but_import_keeps_its_other_status_content()
    {
        foreach (var file in new[] { "Pages/MediaOrganizationPage.xaml", "Dialogs/MetadataEditorDialog.xaml", "Dialogs/MetadataImageManagerDialog.xaml" })
        {
            var document = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, file));
            var slot = document.Descendants().Single(element => element.Name.LocalName.EndsWith(".NoticeContent", StringComparison.Ordinal));
            Assert.Equal("{Binding IsOpen, ElementName=StatusInfoBar}", slot.Parent!.Attribute("IsNoticeVisible")?.Value);
        }
        var import = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "MediaImportWindow.xaml"));
        var notice = import.Descendants().Single(element => element.Name.LocalName == "PageScaffold.NoticeContent");
        Assert.Contains(notice.Descendants(), element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "SourceAttentionHost"));
        Assert.Contains(notice.Descendants(), element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "ImportResultSummary"));
        Assert.Null(notice.Parent!.Attribute("IsNoticeVisible"));
    }
}
