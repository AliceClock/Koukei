using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaWorkspaceTemplateContractTests
{
    [Theory]
    [InlineData("MediaImportWindow.xaml", "ImportWorkspace", "ImportEditor", 5)]
    [InlineData("Pages/MediaOrganizationPage.xaml", "OrganizationWorkspace", "MetadataTabs", 4)]
    public void Hosts_keep_native_fields_and_virtualized_lists_in_shared_slots(string path, string workspaceName, string editorName, int sectionCount)
    {
        var document = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, path));
        var workspace = Assert.Single(document.Descendants(), node => Name(node) == workspaceName);
        Assert.Equal("KoukeiMediaWorkspaceTemplate", workspace.Name.LocalName);
        var list = Assert.Single(workspace.Elements(), node => node.Name.LocalName.EndsWith(".ListContent"));
        Assert.Contains(list.Descendants(), node => node.Name.LocalName == "ItemsStackPanel");
        Assert.DoesNotContain(list.Descendants(), node => node.Name.LocalName == "ScrollViewer");
        var editor = Assert.Single(workspace.Descendants(), node => Name(node) == editorName);
        Assert.Equal("KoukeiMediaEditorTemplate", editor.Name.LocalName);
        var sections = Assert.Single(editor.Elements(), node => node.Name.LocalName.EndsWith(".Sections"));
        Assert.Equal(sectionCount, sections.Elements().Count());
        Assert.All(sections.Elements(), section =>
        {
            Assert.Equal("MediaEditorSection", section.Name.LocalName);
            Assert.Contains(section.Elements(), node => node.Name.LocalName == "ScrollViewer");
        });
    }

    [Fact]
    public void Shared_layout_uses_native_controls_without_owning_business_actions()
    {
        var controls = Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls");
        var workspace = File.ReadAllText(Path.Combine(controls, "KoukeiMediaWorkspaceTemplate.xaml.cs"));
        var editor = File.ReadAllText(Path.Combine(controls, "KoukeiMediaEditorTemplate.xaml"));
        Assert.Contains("Breakpoint >= UiBreakpoint.Expanded", workspace);
        Assert.Contains("KoukeiWorkspaceListWidth", workspace);
        Assert.Contains("SelectorBar", editor);
        Assert.DoesNotContain("TabView", editor);
        Assert.Contains("ComboBox", editor);
        Assert.DoesNotContain("Commit", workspace);
        Assert.DoesNotContain("Save", workspace);
        Assert.DoesNotContain("ScrollViewer", File.ReadAllText(Path.Combine(controls, "KoukeiMediaWorkspaceTemplate.xaml")));
    }

    private static string? Name(XElement element) => element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Name")?.Value;
}
