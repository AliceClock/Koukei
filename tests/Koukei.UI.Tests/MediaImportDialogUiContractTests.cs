using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaImportDialogUiContractTests
{
    [Fact]
    public void Import_window_is_the_management_frame_over_its_preview_library()
    {
        var import = LoadWindow();
        var management = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "MediaOrganizationWindow.xaml"));
        foreach (var document in new[] { import, management })
        {
            var root = document.Descendants().Single(element => GetAttribute(element, "Name") == "WindowRoot");
            Assert.Equal("Grid", root.Name.LocalName);
            var children = root.Elements().Where(element => !element.Name.LocalName.Contains('.')).Select(element => element.Name.LocalName).ToArray();
            // Both windows are the title bar and one frame showing media management; nothing else.
            Assert.Equal(new[] { "TitleBar", "Frame" }, children);
            Assert.Contains(document.Descendants(), element =>
                element.Name.LocalName == "SvgImageSource" && GetAttribute(element, "UriSource") == "ms-appx:///Assets/Koukei-icon.svg");
            Assert.DoesNotContain(document.Descendants(), element => element.Name.LocalName is "PageScaffold" or "PageStatePresenter" or "ListView");
        }

        var preview = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "MediaImportWindow.Preview.cs"));
        var workflow = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "MediaImportWindow.Workflow.cs"));
        Assert.Contains("ContentFrame.Navigate(typeof(MediaOrganizationPage), route", preview, StringComparison.Ordinal);
        Assert.Contains("{ Preview = _previewSession }", preview, StringComparison.Ordinal);
        // The preview opens with the window, so the page is there from the start rather than after analysis.
        Assert.Contains("await EnsurePreviewAsync();", workflow, StringComparison.Ordinal);
        Assert.Contains("ShowPreviewPage();", workflow, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(RepositoryPaths.UiProjectDirectory, "MediaImportWindow.Assets.cs")));
    }

    [Fact]
    public void Starting_an_add_lives_in_the_shared_page_template()
    {
        var page = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaOrganizationPage.xaml"));
        var full = page.Descendants().Single(element => element.Name.LocalName == "KoukeiMediaWorkspaceTemplate.FullContent");
        var start = Assert.Single(full.Descendants(), element => GetAttribute(element, "Name") == "PreviewStartPanel");
        foreach (var id in new[] { "MediaImportTypeChoices", "MediaImportDropZone", "MediaImportEmptyStageFolder", "MediaImportEmptyStageFiles", "MediaImportSources", "MediaImportNextStep" })
            Assert.Contains(start.Descendants(), element => GetAttribute(element, "AutomationProperties.AutomationId") == id);
        Assert.Equal("{StaticResource KoukeiImportStagingMaxWidth}", GetAttribute(start.Elements().Single(), "MaxWidth"));
        Assert.Contains(full.Descendants(), element => GetAttribute(element, "Name") == "ManagementReviewPanel");

        var source = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaOrganizationPage.PreviewStart.cs"));
        var layout = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaOrganizationPage.Session.cs"));
        Assert.Contains("preview.IsStarting()", source, StringComparison.Ordinal);
        Assert.Contains("CurrentPreviewPanel() != PreviewPanel.None", layout, StringComparison.Ordinal);
        // A short window keeps the type and pickers in view by dropping the illustration, not by shrinking text.
        Assert.Contains("KoukeiImportCompactDropBodyHeight", source, StringComparison.Ordinal);

        foreach (var language in new[] { "zh-CN", "en-US" })
        {
            var resources = Resources(language);
            foreach (var uid in new[] { "MediaImport_ChooseFolder", "MediaImport_ChooseFiles" })
                Assert.False(string.IsNullOrWhiteSpace(resources[$"{uid}.ToolTipService.ToolTip"]));
            Assert.EndsWith("(Ctrl+O)", resources["MediaImport_ChooseFiles.ToolTipService.ToolTip"]);
            Assert.EndsWith("(Ctrl+Shift+O)", resources["MediaImport_ChooseFolder.ToolTipService.ToolTip"]);
            foreach (var key in new[] { "Preview_HeldBackFormat", "MediaImport_AnalyzeSources" })
                Assert.Contains("{0}", resources[key], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_preview_library_is_media_management_in_every_view_including_unreadable_files()
    {
        var ui = RepositoryPaths.UiProjectDirectory;
        var page = XDocument.Load(Path.Combine(ui, "Pages", "MediaOrganizationPage.xaml"));
        // No add-only panels besides the start: what was read is handled in the same views as the library.
        Assert.DoesNotContain(page.Descendants(), element => GetAttribute(element, "Name") is "PreviewHeldBackPanel" or "PreviewHeldBackList");

        var window = File.ReadAllText(Path.Combine(ui, "MediaImportWindow.Preview.cs"));
        // Unreadable files go into the preview as files without media, so the 文件 view lists them under 需处理.
        Assert.Contains("RegisterDiscoveredFileAsync(new MediaFileDiscovery", window, StringComparison.Ordinal);
        Assert.Contains("SetFileProbeStatusAsync(registered.Id, MediaFileProbeStatus.Failed", window, StringComparison.Ordinal);

        var files = File.ReadAllText(Path.Combine(ui, "Pages", "MediaOrganizationPage.FileView.cs"));
        Assert.Contains("preview.RetryFileAsync(file.Path)", files, StringComparison.Ordinal);
        Assert.Contains("Preview?.ExcludeFile(file.Path)", files, StringComparison.Ordinal);
        Assert.Contains("preview.RestoreFileAsync(file.Path)", files, StringComparison.Ordinal);

        // The header keeps media management's commands; the add only adds its 来源 beside them.
        var preview = File.ReadAllText(Path.Combine(ui, "Pages", "MediaOrganizationPage.Preview.cs"));
        Assert.DoesNotContain("ManagementAddMediaButton.Visibility = Visibility.Collapsed", preview, StringComparison.Ordinal);
        Assert.Contains("_management.FileFilter = ManagementFileFilter.Attention", preview, StringComparison.Ordinal);
        var layout = File.ReadAllText(Path.Combine(ui, "Pages", "MediaOrganizationPage.Layout.cs"));
        Assert.Contains("menu.ShowAt(ManagementAddMediaButton)", layout, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_is_a_single_modeless_workspace_and_direct_entry_points_open_their_picker()
    {
        var ui = RepositoryPaths.UiProjectDirectory;
        var service = File.ReadAllText(Path.Combine(ui, "Services", "MediaImportDialogService.cs"));
        var window = File.ReadAllText(Path.Combine(ui, "MediaImportWindow.xaml.cs"));

        Assert.Contains("MediaImportWindowStartMode.Files", service, StringComparison.Ordinal);
        Assert.Contains("MediaImportWindowStartMode.Folder", service, StringComparison.Ordinal);
        Assert.Contains("_current", window, StringComparison.Ordinal);
        Assert.Contains("Activate();", window, StringComparison.Ordinal);
    }

    [Fact]
    public void A_category_page_locks_the_import_workspace_to_its_own_category()
    {
        var ui = RepositoryPaths.UiProjectDirectory;
        var window = File.ReadAllText(Path.Combine(ui, "MediaImportWindow.xaml.cs"));
        var wizard = File.ReadAllText(Path.Combine(ui, "MediaImportWindow.Wizard.cs"));
        var session = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Koukei.Application", "Workspaces", "MediaImportSessionCoordinator.cs"));
        var data = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Koukei.Data", "Services", "MediaImportService.cs"));

        Assert.Contains("new MediaImportWizard(requestedFamily, preferredCategory)", window, StringComparison.Ordinal);
        Assert.Contains("_preferredCategory is not null ? \"MediaImport_EntryTypeLocked\"", wizard, StringComparison.Ordinal);
        Assert.Contains("group.Category != pageCategory", session, StringComparison.Ordinal);
        Assert.Contains("duplicate.category-conflict", data, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_and_management_windows_share_one_dpi_aware_window_frame()
    {
        var ui = RepositoryPaths.UiProjectDirectory;
        var responsive = File.ReadAllText(Path.Combine(ui, "Helpers", "ResponsiveLayout.cs"));
        var frame = File.ReadAllText(Path.Combine(ui, "Helpers", "MediaWorkspaceWindowFrame.cs"));
        var window = File.ReadAllText(Path.Combine(ui, "MediaImportWindow.xaml.cs"));
        var management = File.ReadAllText(Path.Combine(ui, "MediaOrganizationWindow.xaml.cs"));

        Assert.Contains("MediaWorkspaceWindowWidth = 1200", responsive, StringComparison.Ordinal);
        Assert.Contains("MediaWorkspaceWindowHeight = 760", responsive, StringComparison.Ordinal);
        Assert.Contains("MediaWorkspaceWindowMinimumWidth = 560", responsive, StringComparison.Ordinal);
        Assert.Contains("MediaWorkspaceWindowMinimumHeight = 480", responsive, StringComparison.Ordinal);
        Assert.Contains("root.XamlRoot?.RasterizationScale", frame, StringComparison.Ordinal);
        Assert.Contains("presenter.PreferredMinimumWidth", frame, StringComparison.Ordinal);
        Assert.Contains("presenter.PreferredMinimumHeight", frame, StringComparison.Ordinal);
        Assert.Contains("clientSize.Width <= 0 || clientSize.Height <= 0", frame, StringComparison.Ordinal);
        Assert.Contains("TitleBarHeightOption.Tall", frame, StringComparison.Ordinal);

        foreach (var source in new[] { window, management })
        {
            Assert.Contains("MediaWorkspaceWindowFrame.Apply(this,", source, StringComparison.Ordinal);
            Assert.Contains("MediaWorkspaceWindowFrame.ApplyMinimumSize(this, WindowRoot)", source, StringComparison.Ordinal);
            Assert.Contains("args.DidSizeChange", source, StringComparison.Ordinal);
            Assert.DoesNotContain("new SizeInt32(", source, StringComparison.Ordinal);
        }

        Assert.Contains("WindowRoot.Loaded += WindowRoot_Loaded", window, StringComparison.Ordinal);
        Assert.Contains("AppWindow.Changed += MediaImportWindow_AppWindowChanged", window, StringComparison.Ordinal);
        Assert.Contains("AppWindow.Changed -= MediaImportWindow_AppWindowChanged", window, StringComparison.Ordinal);
    }

    [Fact]
    public void Window_shortcuts_only_open_the_pickers_and_leave_the_rest_to_the_page()
    {
        var root = LoadWindow().Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportWindow");
        Assert.Equal("Hidden", GetAttribute(root, "KeyboardAcceleratorPlacementMode"));
        Assert.Equal("True", GetAttribute(root, "AllowDrop"));
        var accelerators = root.Descendants()
            .Where(element => element.Name.LocalName == "KeyboardAccelerator")
            .Select(element => (GetAttribute(element, "Key"), GetAttribute(element, "Modifiers")))
            .ToArray();
        Assert.Equal(new (string?, string?)[] { ("O", "Control"), ("O", "Control,Shift") }, accelerators);
    }

    [Fact]
    public void Import_session_uses_immutable_plans_and_thumbnail_postprocessing_cannot_revert_success()
    {
        var session = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Koukei.Application", "Workspaces", "MediaImportSessionCoordinator.cs"));

        Assert.Contains("record MediaImportCommitPlan(ImmutableArray", File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Koukei.Application", "Workspaces", "MediaImportSessionModels.cs")), StringComparison.Ordinal);
        Assert.Contains("BuildCommitPlan", session, StringComparison.Ordinal);
        Assert.Contains("firstPending = group.ResultMediaItemId is null", session, StringComparison.Ordinal);
        Assert.Contains("file.SetState(MediaImportFileState.Imported", session, StringComparison.Ordinal);
        Assert.Contains("await EnsureVideoThumbnailAsync", session, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaArtworkKind.Poster", session, StringComparison.Ordinal);
    }

    [Fact]
    public void Relationship_picker_enforces_category_compatible_versions_and_movie_or_season_related_targets()
    {
        var ui = RepositoryPaths.UiProjectDirectory;
        var picker = XDocument.Load(Path.Combine(ui, "Dialogs", "MediaImportTargetPickerDialog.xaml"));
        var automationIds = AttributeValues(picker, "AutomationProperties.AutomationId");
        Assert.Contains("MediaImportTargetPickerDialog", automationIds);
        Assert.Contains("MediaImportTargetPickerSearch", automationIds);
        Assert.Contains("MediaImportTargetPickerResults", automationIds);

        var pickerSource = File.ReadAllText(Path.Combine(ui, "Dialogs", "MediaImportTargetPickerDialog.xaml.cs"));
        Assert.Contains("Category = _category", pickerSource, StringComparison.Ordinal);
        Assert.Contains("MediaLibraryCategory.Movie", pickerSource, StringComparison.Ordinal);
        Assert.Contains("MediaCollectionKind.TvSeason", pickerSource, StringComparison.Ordinal);
    }

    private static XDocument LoadWindow() => XDocument.Load(Path.Combine(
        RepositoryPaths.UiProjectDirectory,
        "MediaImportWindow.xaml"));

    private static Dictionary<string, string> Resources(string language) => XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory, "Strings", language, "Resources.resw"))
        .Root!.Elements("data")
        .ToDictionary(element => (string)element.Attribute("name")!, element => (string)element.Element("value")!);

    private static HashSet<string> AttributeValues(XDocument document, string localName) => document
        .Descendants()
        .Attributes()
        .Where(attribute => attribute.Name.LocalName == localName)
        .Select(attribute => attribute.Value)
        .ToHashSet(StringComparer.Ordinal);

    private static string? GetAttribute(XElement element, string localName) =>
        element.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == localName)?.Value;
}
