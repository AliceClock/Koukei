using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaImportDialogUiContractTests
{
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void Queue_summary_lives_in_the_header_and_preserves_accessible_wrapping_text(string language)
    {
        var document = LoadWindow();
        var header = document.Descendants().Single(element => element.Name.LocalName == "PageScaffold.TitleContent");
        foreach (var id in new[] { "MediaImportQueueTotals", "MediaImportQueueSummary", "MediaImportFileSummary" })
        {
            var text = Assert.Single(header.Descendants(), element => GetAttribute(element, "AutomationProperties.AutomationId") == id);
            Assert.Equal("TextBlock", text.Name.LocalName);
            Assert.Equal("Wrap", GetAttribute(text, "TextWrapping"));
            Assert.Equal(id == "MediaImportQueueTotals" ? "{StaticResource KoukeiBodyTextStyle}" : "{StaticResource KoukeiCaptionTextStyle}", GetAttribute(text, "Style"));
            Assert.Null(GetAttribute(text, "Height"));
        }
        var summary = header.Descendants().Single(element => GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportQueueSummary");
        Assert.Equal("Polite", GetAttribute(summary, "AutomationProperties.LiveSetting"));
        Assert.Equal("Collapsed", GetAttribute(summary.Parent!, "Visibility"));
        Assert.Equal("QueueSummary", GetAttribute(header.Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportQueueTotals").Parent!, "Name"));
        var footer = document.Descendants().Single(element => element.Name.LocalName == "PageScaffold.FooterActionsContent");
        Assert.Contains(footer.Descendants(), element => GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportCommit");
        Assert.DoesNotContain(document.Descendants(), element => element.Name.LocalName == "PageScaffold.StatusContent");

        var resources = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Strings", language, "Resources.resw"))
            .Root!.Elements("data").ToDictionary(element => (string)element.Attribute("name")!, element => (string)element.Element("value")!);
        Assert.Contains("{0}", resources["MediaImport_QueueTotals"], StringComparison.Ordinal);
        Assert.Contains("{1}", resources["MediaImport_QueueTotals"], StringComparison.Ordinal);
        foreach (var state in new[] { "Analyzing", "Adding", "Completed", "Ready", "Attention", "Ignored" })
            Assert.Contains("{0}", resources[$"MediaImport_Summary{state}"], StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(resources["MediaImport_QueueSummaryHelp"]));
        foreach (var key in new[] { "MediaImport_FileSummary", "MediaImport_ViewSelectionCount" })
            foreach (var placeholder in new[] { "{0}", "{1}", "{2}" })
                Assert.Contains(placeholder, resources[key], StringComparison.Ordinal);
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
        var session = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Koukei.Application", "Workspaces", "MediaImportSessionCoordinator.cs"));
        var data = File.ReadAllText(Path.Combine(
            RepositoryPaths.Root,
            "Koukei.Data",
            "Services",
            "MediaImportService.cs"));

        Assert.Contains("_preferredCategory is null || option.Category == _preferredCategory", window, StringComparison.Ordinal);
        Assert.Contains("editableMetadata && _preferredCategory is null", window, StringComparison.Ordinal);
        Assert.Contains("group.Category = pageCategory", window, StringComparison.Ordinal);
        Assert.Contains("group.Category != pageCategory", session, StringComparison.Ordinal);
        Assert.Contains("duplicate.category-conflict", data, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_workspace_uses_shared_scaffolding_semantic_commands_and_a_virtualized_queue()
    {
        var document = LoadWindow();
        var names = AttributeValues(document, "Name");
        var automationIds = AttributeValues(document, "AutomationProperties.AutomationId");

        Assert.Contains(document.Descendants(), element => element.Name.LocalName == "PageScaffold");
        Assert.Contains(document.Descendants(), element => element.Name.LocalName == "PageStatePresenter");
        Assert.Contains(document.Descendants(), element => element.Name.LocalName == "ItemsStackPanel");

        foreach (var expected in new[]
        {
            "MediaImportAddFiles", "MediaImportAddFolder", "MediaImportCandidateSearch",
            "MediaImportStatusFilter", "MediaImportQueue", "MediaImportEditor",
            "MediaImportMerge", "MediaImportSplit", "MediaImportRetry",
            "MediaImportIgnore", "MediaImportRestore", "MediaImportRemove", "MediaImportCommit",
            "MediaImportStop", "MediaImportOpenMetadataEditor"
        })
        {
            Assert.Contains(expected, automationIds);
        }

        Assert.Contains("ImportWorkspace", names);
    }

    [Fact]
    public void Import_window_enforces_a_dpi_aware_minimum_for_the_compact_workspace()
    {
        var ui = RepositoryPaths.UiProjectDirectory;
        var responsive = File.ReadAllText(Path.Combine(ui, "Helpers", "ResponsiveLayout.cs"));
        var window = File.ReadAllText(Path.Combine(ui, "MediaImportWindow.xaml.cs"));

        Assert.Contains("MediaImportWindowMinimumWidth = 560", responsive, StringComparison.Ordinal);
        Assert.Contains("MediaImportWindowMinimumHeight = 480", responsive, StringComparison.Ordinal);
        Assert.Contains("WindowRoot.XamlRoot?.RasterizationScale", window, StringComparison.Ordinal);
        Assert.Contains("presenter.PreferredMinimumWidth", window, StringComparison.Ordinal);
        Assert.Contains("presenter.PreferredMinimumHeight", window, StringComparison.Ordinal);
        Assert.Contains("WindowRoot.Loaded += WindowRoot_Loaded", window, StringComparison.Ordinal);
        Assert.Contains("clientSize.Width <= 0 || clientSize.Height <= 0", window, StringComparison.Ordinal);
        Assert.Contains("args.DidSizeChange", window, StringComparison.Ordinal);
        Assert.Contains("AppWindow.Changed += MediaImportWindow_AppWindowChanged", window, StringComparison.Ordinal);
        Assert.Contains("AppWindow.Changed -= MediaImportWindow_AppWindowChanged", window, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_empty_state_uses_the_presenters_centered_content_layout()
    {
        var emptyState = LoadWindow().Descendants().Single(element =>
            GetAttribute(element, "Uid") == "MediaImport_AnalysisEmpty");
        Assert.Equal("PageStatePresenter", emptyState.Name.LocalName);
        Assert.Contains(emptyState.Ancestors(), element => element.Name.LocalName == "PageScaffold.Body");
        Assert.Null(GetAttribute(emptyState, "StateContentMargin"));
        Assert.Null(GetAttribute(emptyState, "Margin"));

        var presenter = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "PageStatePresenter.xaml"));
        var stateContent = presenter.Descendants().Single(element =>
            GetAttribute(element, "Margin") == "{Binding StateContentMargin, ElementName=PresenterRoot}");
        Assert.Equal("Center", GetAttribute(stateContent, "HorizontalAlignment"));
        Assert.Equal("Center", GetAttribute(stateContent, "VerticalAlignment"));
    }

    [Fact]
    public void Import_buttons_reuse_main_window_command_styles_without_local_overrides()
    {
        var document = LoadWindow();
        var library = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "LibraryFamilyBar.xaml"));
        var mainPrimary = library.Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaLibraryAddMedia");
        var mainSecondary = library.Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaLibraryManageMedia");
        Assert.Equal("{StaticResource KoukeiPrimaryButtonStyle}", GetAttribute(mainPrimary, "Style"));
        Assert.Null(GetAttribute(mainSecondary, "Style"));

        foreach (var automationId in new[]
        {
            "MediaImportEmptyAddFolder", "MediaImportAddFolder", "MediaImportChooseTarget",
            "MediaImportProcessPending", "MediaImportRetryFailed", "MediaImportOpenMetadataEditor",
            "MediaImportStop"
        })
        {
            var button = document.Descendants().Single(element =>
                GetAttribute(element, "AutomationProperties.AutomationId") == automationId);
            Assert.Equal("Button", button.Name.LocalName);
            Assert.Equal(GetAttribute(mainSecondary, "Style"), GetAttribute(button, "Style"));
            Assert.False(string.IsNullOrWhiteSpace(GetAttribute(button, "Uid")));
        }

        foreach (var automationId in new[] { "MediaImportEmptyAddFiles", "MediaImportAddFiles", "MediaImportCommit" })
        {
            var button = document.Descendants().Single(element =>
                GetAttribute(element, "AutomationProperties.AutomationId") == automationId);
            Assert.Equal(GetAttribute(mainPrimary, "Style"), GetAttribute(button, "Style"));
        }

        var libraryPage = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaLibraryPage.xaml"));
        var sharedStyles = library.Descendants().Concat(libraryPage.Descendants())
            .Where(element => element.Name.LocalName == "Button")
            .Select(element => GetAttribute(element, "Style"))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var button in document.Descendants().Where(element => element.Name.LocalName == "Button"))
        {
            if (GetAttribute(button, "Uid") == "MediaImport_EditQueueItem")
                Assert.Equal("{StaticResource KoukeiWorkspaceRowButtonStyle}", GetAttribute(button, "Style"));
            else
                Assert.Contains(GetAttribute(button, "Style"), sharedStyles);
            Assert.DoesNotContain(button.Attributes(), attribute => attribute.Name.LocalName is
                "Background" or "Foreground" or "BorderBrush" or "CornerRadius" or "Template");
            Assert.DoesNotContain(button.Elements(), element => element.Name.LocalName is
                "Button.Style" or "Button.Template" or "Button.Resources");
        }
    }

    [Fact]
    public void Window_shortcuts_do_not_generate_a_tooltip_for_unrelated_controls()
    {
        var root = LoadWindow().Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportWindow");
        Assert.Equal("Hidden", GetAttribute(root, "KeyboardAcceleratorPlacementMode"));
        var accelerators = root.Descendants()
            .Where(element => element.Name.LocalName == "KeyboardAccelerator")
            .Select(element => (GetAttribute(element, "Key"), GetAttribute(element, "Modifiers")))
            .ToArray();
        Assert.Equal(new (string?, string?)[]
        {
            ("O", "Control"), ("O", "Control,Shift"), ("F", "Control"),
            ("Delete", null), ("Enter", "Control"), ("Escape", null)
        }, accelerators);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void Import_buttons_have_localized_tooltips_with_their_own_shortcuts(string language)
    {
        var document = LoadWindow();
        var resources = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory, "Strings", language, "Resources.resw"))
            .Root!.Elements("data")
            .ToDictionary(element => (string)element.Attribute("name")!, element => (string)element.Element("value")!);
        foreach (var button in document.Descendants().Where(element => element.Name.LocalName is "Button" or "MenuFlyoutItem"))
        {
            var uid = GetAttribute(button, "Uid");
            Assert.False(string.IsNullOrWhiteSpace(uid));
            Assert.True(resources.TryGetValue($"{uid}.ToolTipService.ToolTip", out var tooltip), $"Missing tooltip for {uid} in {language}");
            Assert.False(string.IsNullOrWhiteSpace(tooltip));
        }

        foreach (var (uid, shortcut) in new[]
        {
            ("MediaImport_AddFiles", "Ctrl+O"), ("MediaImport_ChooseFiles", "Ctrl+O"),
            ("MediaImport_AddFolder", "Ctrl+Shift+O"), ("MediaImport_ChooseFolder", "Ctrl+Shift+O"),
            ("MediaImport_CandidateSearch", "Ctrl+F"), ("MediaImport_Remove", "Delete"),
            ("MediaImport_BackToQueue", "Esc"), ("MediaImport_Commit", "Ctrl+Enter")
        })
        {
            Assert.EndsWith($"({shortcut})", resources[$"{uid}.ToolTipService.ToolTip"]);
        }

        Assert.DoesNotContain("MediaImport_Commit.Content", resources.Keys);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void Batch_actions_have_visible_labels_and_secondary_actions_live_in_one_menu(string language)
    {
        var document = LoadWindow();
        var resources = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory, "Strings", language, "Resources.resw"))
            .Root!.Elements("data")
            .ToDictionary(element => (string)element.Attribute("name")!, element => (string)element.Element("value")!);
        var batch = document.Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportBatchActions");
        var buttons = batch.Descendants().Where(element => element.Name.LocalName == "Button").ToArray();
        Assert.Equal(3, buttons.Length);
        foreach (var button in buttons)
        {
            Assert.Contains(button.Descendants(), element => element.Name.LocalName == "FontIcon");
            var label = Assert.Single(button.Elements().SelectMany(element => element.Elements()),
                element => element.Name.LocalName == "TextBlock");
            Assert.False(string.IsNullOrWhiteSpace(resources[$"{GetAttribute(label, "Uid")}.Text"]));
        }

        var menu = Assert.Single(batch.Descendants(), element => element.Name.LocalName == "MenuFlyout");
        Assert.Equal(new[] { "MediaImportMergeMenu", "MediaImportRetryMenu", "MediaImportAlbumBatch", "MediaImportIgnore", "MediaImportRestore", "MediaImportSplit", "MediaImportRemove" },
            menu.Elements().Where(element => element.Name.LocalName == "MenuFlyoutItem")
                .Select(element => GetAttribute(element, "AutomationProperties.AutomationId")));
        foreach (var item in menu.Elements().Where(element => element.Name.LocalName == "MenuFlyoutItem"))
        {
            var uid = GetAttribute(item, "Uid");
            var labelKey = uid is "MediaImport_Merge" or "MediaImport_Retry" ? uid + "Label.Text" : uid + ".Text";
            Assert.False(string.IsNullOrWhiteSpace(resources[labelKey]));
        }

        var count = batch.Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportSelectionCount");
        Assert.Equal("Polite", GetAttribute(count, "AutomationProperties.LiveSetting"));
        var commands = count.Parent!;
        Assert.Equal("Collapsed", GetAttribute(commands, "Visibility"));
        Assert.All(buttons, button => Assert.Equal("False", GetAttribute(button, "IsEnabled")));
        Assert.Contains("{0}", resources["MediaImport_SelectionCount"], StringComparison.Ordinal);
        Assert.Contains(language == "zh-CN" ? "全部可用项" : "all ready items", resources["MediaImport_CommitCount"], StringComparison.Ordinal);
        Assert.Contains(language == "zh-CN" ? "不删除源文件" : "without deleting source files", resources["MediaImport_Remove.ToolTipService.ToolTip"], StringComparison.Ordinal);
    }

    [Fact]
    public void Import_queue_separates_native_multi_selection_from_item_activation()
    {
        var queue = LoadWindow().Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportQueue");
        Assert.Equal("ListView", queue.Name.LocalName);
        Assert.Equal("Multiple", GetAttribute(queue, "SelectionMode"));
        Assert.Equal("False", GetAttribute(queue, "IsItemClickEnabled"));
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(queue, "KeyDown")));
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(queue, "SelectionChanged")));
        var editorButton = Assert.Single(queue.Descendants(), element => element.Name.LocalName == "Button");
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(editorButton, "Click")));
        Assert.Equal("{Binding Title}", GetAttribute(editorButton, "AutomationProperties.Name"));
        Assert.Contains(queue.Descendants(), element => element.Name.LocalName == "ItemsStackPanel");
    }

    [Fact]
    public void Import_toolbar_uses_full_width_command_slot_and_centered_controls()
    {
        var document = LoadWindow();
        var commandSlot = document.Descendants().Single(element =>
            element.Name.LocalName == "KoukeiMediaWorkspaceTemplate.ListContent");
        var toolbar = Assert.Single(commandSlot.Descendants(), element => GetAttribute(element, "Name") == "ToolbarRoot");
        Assert.Equal("Grid", toolbar.Name.LocalName);
        Assert.Equal("Stretch", GetAttribute(toolbar, "HorizontalAlignment"));
        foreach (var element in toolbar.Elements().Where(element => element.Name.LocalName is
            "StackPanel" or "Button" or "AutoSuggestBox" or "ComboBox"))
        {
            Assert.Equal("Center", GetAttribute(element, "VerticalAlignment"));
        }

        var search = toolbar.Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportCandidateSearch");
        Assert.Equal("Stretch", GetAttribute(search, "HorizontalAlignment"));
        Assert.Equal("2", GetAttribute(search, "Grid.Column"));
        var columns = toolbar.Elements().Single(element => element.Name.LocalName == "Grid.ColumnDefinitions").Elements().ToArray();
        Assert.Equal(new[] { "Auto", "*", "*", "Auto" }, columns.Select(column => GetAttribute(column, "Width")));
        Assert.Null(GetAttribute(search, "Width"));
        var filter = toolbar.Descendants().Single(element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportStatusFilter");
        Assert.Equal("{StaticResource KoukeiControlTargetSize}", GetAttribute(filter, "MinHeight"));
        Assert.Equal("Center", GetAttribute(filter, "VerticalContentAlignment"));
        Assert.Null(GetAttribute(filter, "Header"));

        foreach (var language in new[] { "zh-CN", "en-US" })
        {
            var resources = XDocument.Load(Path.Combine(
                RepositoryPaths.UiProjectDirectory, "Strings", language, "Resources.resw"))
                .Root!.Elements("data")
                .ToDictionary(element => (string)element.Attribute("name")!, element => (string?)element.Element("value"));
            var uid = GetAttribute(filter, "Uid");
            Assert.DoesNotContain($"{uid}.Header", resources.Keys);
            Assert.False(string.IsNullOrWhiteSpace(resources[$"{uid}.AutomationProperties.Name"]));
            Assert.False(string.IsNullOrWhiteSpace(resources[$"{uid}.ToolTipService.ToolTip"]));
        }
    }

    [Fact]
    public void Import_and_library_lists_share_native_row_feedback_and_artwork_geometry()
    {
        var library = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaLibraryPage.xaml"));
        var import = LoadWindow();
        var libraryList = library.Descendants().Single(element => GetAttribute(element, "Name") == "MediaList");
        var importList = import.Descendants().Single(element => GetAttribute(element, "AutomationProperties.AutomationId") == "MediaImportQueue");
        foreach (var list in new[] { libraryList, importList })
            Assert.Equal("{StaticResource KoukeiMediaListStyle}", GetAttribute(list, "Style"));

        var libraryTemplate = library.Descendants().Single(element => GetAttribute(element, "Key") == "ListItemTemplate");
        foreach (var template in new[] { libraryTemplate, importList })
        {
            Assert.Contains(template.Descendants(), element =>
                element.Name.LocalName == "Grid" && GetAttribute(element, "Style") == "{StaticResource KoukeiMediaListRowStyle}");
            Assert.Contains(template.Descendants(), element =>
                element.Name.LocalName == "Border" && GetAttribute(element, "Style") == "{StaticResource KoukeiMediaListArtworkStyle}");
        }

        var styles = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Resources", "ControlStyles.xaml"));
        var container = styles.Descendants().Single(element => GetAttribute(element, "Key") == "KoukeiMediaListItemStyle");
        Assert.Equal("{StaticResource DefaultListViewItemStyle}", GetAttribute(container, "BasedOn"));
        Assert.DoesNotContain(container.Elements(), element => GetAttribute(element, "Property") == "Template");
        Assert.Contains(container.Elements(), element => GetAttribute(element, "Property") == "UseSystemFocusVisuals" && GetAttribute(element, "Value") == "True");
        // The main library keeps range selection; the import queue keeps explicit batch checkboxes.
        Assert.Equal("Extended", GetAttribute(libraryList, "SelectionMode"));
        Assert.Equal("Multiple", GetAttribute(importList, "SelectionMode"));
    }

    [Fact]
    public void Import_and_library_search_and_source_commands_share_responsive_rules()
    {
        foreach (var file in new[] { "MediaImportWindow.xaml", Path.Combine("Pages", "MediaLibraryPage.xaml") })
        {
            var document = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, file));
            var search = Assert.Single(document.Descendants(), element => element.Name.LocalName == "AutoSuggestBox");
            Assert.Equal("{StaticResource KoukeiSearchBoxStyle}", GetAttribute(search, "Style"));
            var source = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, file + ".cs"));
            if (file == "MediaImportWindow.xaml")
            {
                var wizard = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "MediaImportWindow.Wizard.cs"));
                Assert.Contains("ToolbarRoot.ActualWidth", wizard, StringComparison.Ordinal);
                Assert.Contains("ImportWorkspace.Breakpoint = breakpoint", source, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains("ResponsiveLayout.GetHeaderCommandLayout(", source, StringComparison.Ordinal);
                Assert.Contains("headerCommands.ShowImportLabel", source, StringComparison.Ordinal);
            }
        }

        foreach (var id in new[] { "MediaImportAddFiles", "MediaImportAddFolder" })
        {
            var button = LoadWindow().Descendants().Single(element => GetAttribute(element, "AutomationProperties.AutomationId") == id);
            Assert.Equal("{StaticResource KoukeiControlTargetSize}", GetAttribute(button, "MinWidth"));
            Assert.False(string.IsNullOrWhiteSpace(GetAttribute(button, "Uid")));
        }
    }

    [Fact]
    public void Import_workspace_has_one_responsive_source_and_live_status_regions()
    {
        var document = LoadWindow();
        var xaml = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "MediaImportWindow.xaml"));
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "MediaImportWindow.xaml.cs"));
        var responsiveSource = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Helpers", "ResponsiveLayout.cs"));

        var root = document.Descendants().Single(element => GetAttribute(element, "Name") == "WindowRoot");
        Assert.Equal("WindowRoot_ResponsiveSizeChanged", GetAttribute(root, "SizeChanged"));
        Assert.Equal(2, Count(xaml, "SizeChanged="));
        Assert.Equal(1, Count(source, "WindowRoot_ResponsiveSizeChanged"));
        Assert.Contains("LiveSetting=\"Polite\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ImportEditor.IsCompact", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ModeSelector_SelectionChanged", source, StringComparison.Ordinal);
        Assert.Contains("CompactUpperBound = 640", responsiveSource, StringComparison.Ordinal);
        Assert.Contains("MediumUpperBound = 960", responsiveSource, StringComparison.Ordinal);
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

    private static HashSet<string> AttributeValues(XDocument document, string localName) => document
        .Descendants()
        .Attributes()
        .Where(attribute => attribute.Name.LocalName == localName)
        .Select(attribute => attribute.Value)
        .ToHashSet(StringComparer.Ordinal);

    private static int Count(string source, string value) =>
        (source.Length - source.Replace(value, string.Empty, StringComparison.Ordinal).Length) / value.Length;

    private static string? GetAttribute(XElement element, string localName) =>
        element.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == localName)?.Value;
}
