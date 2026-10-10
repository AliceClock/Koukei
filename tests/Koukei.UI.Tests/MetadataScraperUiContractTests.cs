using System.Reflection;
using System.Xml.Linq;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MetadataScraperUiContractTests
{
    private static readonly IReadOnlyDictionary<string, string> MetadataMenuCommands =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LibraryPage_MenuFlyout_RefreshMetadata"] = "RefreshMetadataMenuFlyoutItem_Click",
            ["LibraryPage_MenuFlyout_IdentifyMetadata"] = "IdentifyMetadataMenuFlyoutItem_Click",
            ["LibraryPage_MenuFlyout_UpdateOnlineMetadata"] = "UpdateOnlineMetadataMenuFlyoutItem_Click",
            ["Association_ManageMenu"] = "ManagePeopleMenu_Click",
            ["LibraryPage_MenuFlyout_EditMetadata"] = "EditMetadataMenuFlyoutItem_Click",
            ["LibraryPage_MenuFlyout_ManageImages"] = "ManageMetadataImagesMenuFlyoutItem_Click"
        };

    [Fact]
    public void Grid_and_list_items_expose_the_same_metadata_and_people_commands()
    {
        var document = ReadUiXaml("Pages", "MediaLibraryPage.xaml");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        foreach (var templateKey in new[] { "GridItemTemplate", "ListItemTemplate" })
        {
            var template = Assert.Single(document.Descendants(), element =>
                element.Name.LocalName == "DataTemplate" &&
                (string?)element.Attribute(x + "Key") == templateKey);
            var submenu = Assert.Single(template.Descendants(), element =>
                element.Name.LocalName == "MenuFlyoutSubItem" &&
                (string?)element.Attribute(x + "Uid") == "LibraryPage_MenuFlyout_Metadata");
            var commands = submenu.Elements()
                .Where(element => element.Name.LocalName == "MenuFlyoutItem")
                .ToDictionary(
                    element => (string?)element.Attribute(x + "Uid") ??
                        ((string?)element.Attribute("Text") == "{x:Bind ManagePeopleText}" ? "Association_ManageMenu" : throw new InvalidOperationException("Missing command label")),
                    element => (string)element.Attribute("Click")!,
                    StringComparer.Ordinal);

            Assert.Equal(MetadataMenuCommands.Count, commands.Count);
            foreach (var expected in MetadataMenuCommands)
            {
                Assert.True(commands.TryGetValue(expected.Key, out var clickHandler));
                Assert.Equal(expected.Value, clickHandler);
            }
        }
    }

    [Fact]
    public void Technical_refresh_is_named_as_rereading_file_information()
    {
        var chinese = ReadLocalizedValue(
            "zh-CN",
            "LibraryPage_MenuFlyout_RefreshMetadata.Text");
        var english = ReadLocalizedValue(
            "en-US",
            "LibraryPage_MenuFlyout_RefreshMetadata.Text");

        Assert.Equal("重新读取文件信息", chinese);
        Assert.Equal("Reread file information", english);
        Assert.DoesNotContain("在线", chinese, StringComparison.Ordinal);
        Assert.DoesNotContain("online", english, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Metadata_dialogs_publish_stable_automation_contracts()
    {
        AssertAutomationIds(ReadUiXaml("Dialogs", "MetadataIdentifyDialog.xaml"), "MetadataIdentifyDialog");
        AssertAutomationIds(
            ReadUiXaml("Dialogs", "MetadataIdentifyView.xaml"),
            "MetadataIdentifyQuery",
            "MetadataIdentifyExternalIds",
            "MetadataIdentifyYear",
            "MetadataIdentifyProvider",
            "MetadataIdentifySearch",
            "MetadataApplyMode",
            "MetadataImagePolicy",
            "MetadataOverwriteLocked",
            "MetadataApplyStructure",
            "MetadataCandidateList",
            "MetadataChangeList",
            "MetadataImageList",
            "MetadataIdentifyProgress");

        AssertAutomationIds(
            ReadUiXaml("Dialogs", "MetadataEditorDialog.xaml"),
            "MetadataEditorDialog",
            "MetadataEditorName",
            "MetadataEditorOverview",
            "MetadataEditorGenres",
            "MetadataEditorExternalIds",
            "MetadataEditorLockChanged",
            "MetadataEditorLocks");

        AssertAutomationIds(
            ReadUiXaml("Dialogs", "MetadataImageManagerDialog.xaml"),
            "MetadataImageManagerDialog",
            "MetadataImageManagerStatus",
            "MetadataImageManagerSource",
            "MetadataImageManagerImages");

    }

    [Fact]
    public void Identify_and_editor_require_explicit_opt_in_and_cannot_apply_structure()
    {
        var identify = ReadUiXaml("Dialogs", "MetadataIdentifyView.xaml");
        var identifySource = ReadUiFile("Dialogs", "MetadataIdentifyView.xaml.cs");
        var editor = ReadUiXaml("Dialogs", "MetadataEditorDialog.xaml");
        var imageManagerSource = ReadUiFile("Dialogs", "MetadataImageManagerDialog.xaml.cs");

        Assert.Equal(
            ["FillMissing", "UpdateIdentified", "ReplaceSelected"],
            GetComboBoxTags(identify, "MetadataApplyMode"));
        Assert.Equal(
            ["KeepExisting", "FillMissing", "ReplaceSelected"],
            GetComboBoxTags(identify, "MetadataImagePolicy"));

        var overwriteLocked = GetElementByAutomationId(identify, "MetadataOverwriteLocked");
        var applyStructure = GetElementByAutomationId(identify, "MetadataApplyStructure");
        Assert.Null(overwriteLocked.Attribute("IsChecked"));
        Assert.Equal("Collapsed", (string?)applyStructure.Attribute("Visibility"));
        Assert.Contains("ApplyModeComboBox.SelectedIndex = 0", identifySource, StringComparison.Ordinal);
        Assert.Contains("ImagePolicyComboBox.SelectedIndex = 1", identifySource, StringComparison.Ordinal);
        Assert.Contains("ExternalIds = externalIds", identifySource, StringComparison.Ordinal);
        Assert.Contains("Use provider=value", identifySource, StringComparison.Ordinal);
        Assert.Contains(
            "OverwriteLockedFields = OverwriteLockedCheckBox.IsChecked == true",
            identifySource,
            StringComparison.Ordinal);
        Assert.Contains(
            "Structural candidates are read-only metadata evidence",
            identifySource,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "ApplyStructureSuggestions =",
            identifySource,
            StringComparison.Ordinal);

        var lockChanged = GetElementByAutomationId(editor, "MetadataEditorLockChanged");
        Assert.Equal("True", (string?)lockChanged.Attribute("IsChecked"));
        Assert.Contains(
            "SelectedFields = new HashSet<MetadataField> { MetadataField.Images }",
            imageManagerSource,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Collection_detail_supports_identify_update_and_explicit_child_refresh()
    {
        var document = ReadUiXaml("Pages", "MediaCollectionDetailPage.xaml");
        var source = ReadUiFile("Pages", "MediaCollectionDetailPage.xaml.cs");

        AssertAutomationIds(
            document,
            "MediaCollectionIdentifyMetadata",
            "MediaCollectionUpdateMetadata",
            "MediaCollectionMetadataMore");
        Assert.Contains("new MetadataIdentifyDialog(", source, StringComparison.Ordinal);
        Assert.Contains("CollectionId = detail.Id", source, StringComparison.Ordinal);
        Assert.Contains("IncludeChildren = includeChildren.IsChecked == true", source, StringComparison.Ordinal);
        Assert.Contains("IsChecked = true", source, StringComparison.Ordinal);
        Assert.Contains("Mode = MetadataApplyMode.UpdateIdentified", source, StringComparison.Ordinal);
        Assert.Contains("ImagePolicy = MetadataImagePolicy.FillMissing", source, StringComparison.Ordinal);
        Assert.Contains("AutomaticallyApplyExactMatches = true", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Bus_contract_exposes_interactive_and_background_metadata_workflows()
    {
        var scraperMethods = typeof(IMetadataScraperBus)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var method in new[]
        {
            "GetProvidersAsync",
            "SearchAsync",
            "PreviewAsync",
            "ApplyAsync",
            "GetItemEditorAsync",
            "SaveItemEditorAsync",
            "GetJobsAsync",
            "GetJobAsync",
            "CompleteJobItemReviewAsync"
        })
        {
            Assert.Contains(method, scraperMethods);
        }

        var controllerMethods = typeof(IMetadataRefreshController)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("StartAsync", controllerMethods);
        Assert.Contains("CancelAsync", controllerMethods);

        Assert.Equal(typeof(MetadataApplyPreview),
            typeof(MetadataApplyRequest).GetProperty(nameof(MetadataApplyRequest.Preview))!.PropertyType);
        Assert.NotNull(typeof(MetadataRefreshRequest).GetProperty(nameof(MetadataRefreshRequest.IncludeChildren)));
        Assert.NotNull(typeof(MetadataApplyRequest).GetProperty(nameof(MetadataApplyRequest.OverwriteLockedFields)));
        Assert.Null(typeof(MetadataApplyRequest).GetProperty("ApplyStructureSuggestions"));
    }

    private static XDocument ReadUiXaml(params string[] segments) =>
        XDocument.Load(GetUiPath(segments));

    private static string ReadUiFile(params string[] segments) =>
        File.ReadAllText(GetUiPath(segments));

    private static string GetUiPath(IEnumerable<string> segments) => segments.Aggregate(
        RepositoryPaths.UiProjectDirectory,
        static (current, segment) => Path.Combine(current, segment));

    private static void AssertAutomationIds(XDocument document, params string[] expectedIds)
    {
        var actualIds = document.Root!.DescendantsAndSelf()
            .Attributes()
            .Where(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId")
            .Select(attribute => attribute.Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.All(expectedIds, id => Assert.Contains(id, actualIds));
    }

    private static XElement GetElementByAutomationId(XDocument document, string automationId) =>
        Assert.Single(document.Root!.DescendantsAndSelf(), element => element.Attributes().Any(attribute =>
            attribute.Name.LocalName == "AutomationProperties.AutomationId" &&
            attribute.Value == automationId));

    private static string[] GetComboBoxTags(XDocument document, string automationId) =>
        GetElementByAutomationId(document, automationId)
            .Elements()
            .Where(element => element.Name.LocalName == "ComboBoxItem")
            .Select(element => (string)element.Attribute("Tag")!)
            .ToArray();

    private static string ReadLocalizedValue(string culture, string key)
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Strings",
            culture,
            "Resources.resw"));
        var data = Assert.Single(document.Descendants("data"), element =>
            (string?)element.Attribute("name") == key);
        return Assert.IsType<string>(data.Element("value")?.Value);
    }
}
