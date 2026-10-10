using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaOrganizationUiContractTests
{
    [Fact]
    public void Organization_is_hosted_in_a_single_independent_window_instead_of_main_navigation()
    {
        var mainWindow = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "MainWindow.xaml"));
        var ids = mainWindow.Descendants().Attributes()
            .Where(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId")
            .Select(attribute => attribute.Value)
            .ToArray();

        Assert.DoesNotContain("NavMediaOrganization", ids);
        Assert.DoesNotContain("NavMediaOrganizationBadge", ids);
        Assert.DoesNotContain(mainWindow.Descendants().Attributes(), attribute =>
            attribute.Name.LocalName == "Tag" && attribute.Value == "media.organization");

        var window = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "MediaOrganizationWindow.xaml"));
        Assert.Contains(window.Root!.DescendantsAndSelf().Attributes(), attribute =>
            attribute.Name.LocalName == "AutomationProperties.AutomationId" &&
            attribute.Value == "MediaOrganizationWindow");
        Assert.Contains(window.Descendants(), element => element.Name.LocalName == "Frame");

        var source = ReadUi("MediaOrganizationWindow.xaml.cs");
        Assert.Contains("private static MediaOrganizationWindow? _current", source, StringComparison.Ordinal);
        Assert.Contains("OrganizationFrame.Navigate(typeof(MediaOrganizationPage)", source, StringComparison.Ordinal);
        Assert.Contains("window.Activate()", source, StringComparison.Ordinal);
        Assert.Contains("AppWindow.Closing += AppWindow_Closing", source, StringComparison.Ordinal);
        Assert.Contains("ConfirmNavigationAsync", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Workbench_exposes_a_compact_local_management_flow()
    {
        var page = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaOrganizationPage.xaml"));
        var ids = page.Root!.DescendantsAndSelf().Attributes()
            .Where(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId")
            .Select(attribute => attribute.Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var expected in new[]
        {
            "PageMediaOrganization",

            "MediaOrganizationFamilyFilter",
            "MediaOrganizationCategoryFilter",
            "MediaOrganizationSearch",
            "MediaOrganizationRefresh",
            "MediaOrganizationInbox",
            "MediaOrganizationSelectAllMatching",
            "MediaOrganizationCategoryEditor",
            "MediaOrganizationCollectionEditor",
            "MediaOrganizationApplyLocalSuggestion",
            "ManagementResolutionChoice",
            "MediaOrganizationSeasonEditor",
            "MediaOrganizationKeepCurrent",
            "MediaOrganizationKeepIndependent",
            "ManagementAddMedia",
            "MediaOrganizationHistory",
            "ManagementContext",
            "ManagementViewAll",
            "ManagementViewSelected",
            "ManagementViewAttention",
            "ManagementAttentionBar",
            "ManagementViewCount",
            "ManagementSelectionBar",
            "ManagementClearSelection",
            "ManagementPrevious",
            "ManagementPosition",
            "ManagementNext",
            "ManagementCloseEditor",
            "ManagementBreadcrumb",
            "ManagementItemAlert",
            "ManagementGroupingDiff",
            "ManagementAddImage",
            "ManagementImagesNotice",
            "ManagementSetDefaultVersion",
            "ManagementAddAttachment",
            "ManagementAttachmentsEmpty",
            "ManagementExternalIdList",
            "ManagementAddExternalId",
            "ManagementEditIdsAsText",
            "MediaOrganizationPreviewApply",
            "MetadataWorkbenchState",
            "MetadataWorkbenchTabs",
            "MetadataWorkbenchName",
            "MetadataWorkbenchOverview",
            "MetadataWorkbenchGenres",
            "MetadataWorkbenchExternalIds",
            "MetadataWorkbenchOrganizationTab",
            "MetadataWorkbenchLocks",
            "ManagementImagesTab",
            "ManagementArtworkList",
            "ManagementFilesTab",
            "ManagementRevealFile",
            "ManagementAttachmentList",
            "MetadataWorkbenchIdentify",
            "MetadataWorkbenchManageImages",
            "MetadataWorkbenchUpdateOnline",
            "MetadataWorkbenchRevert",
            "MetadataWorkbenchSave"
        })
        {
            Assert.Contains(expected, ids);
        }

        Assert.Contains(page.Descendants(), element => element.Name.LocalName == "ListView");
        Assert.DoesNotContain(page.Descendants(), element => element.Name.LocalName == "ItemsControl");
        Assert.DoesNotContain("MediaOrganizationAdvanced", ids);
        // The old overflow menu is gone: history and adding are header buttons, the selection has its own bar.
        Assert.DoesNotContain("ManagementMore", ids);
        Assert.DoesNotContain("MetadataWorkbenchSources", ids);
        Assert.DoesNotContain("MediaOrganizationConfidenceFilter", ids);
        Assert.DoesNotContain("MediaOrganizationIssueFilter", ids);
        Assert.DoesNotContain("MediaOrganizationSuggestionAlternatives", ids);
        Assert.DoesNotContain("MediaOrganizationEvidence", ids);

        var source = ReadUi("Pages", "MediaOrganizationPage.xaml");
        Assert.Contains("IsMultiSelectCheckBoxEnabled=\"True\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ItemClick=\"InboxList_ItemClick\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Workbench_preserves_drafts_and_uses_server_paging_preview_commit_and_undo()
    {
        var source = ReadUi("Pages", "MediaOrganizationPage.xaml.cs");

        Assert.Contains("NavigationCacheMode.Required", source, StringComparison.Ordinal);
        Assert.Contains("Dictionary<Guid, MediaOrganizationDraft>", source, StringComparison.Ordinal);
        Assert.Contains("SearchInboxAsync(query", source, StringComparison.Ordinal);
        Assert.Contains("CheckedIds", ReadUi("Services", "MediaManagementSession.cs"), StringComparison.Ordinal);
        Assert.Contains("_selectionCts", source, StringComparison.Ordinal);
        Assert.Contains("PreviewAsync(request)", source, StringComparison.Ordinal);
        Assert.Contains("CommitAsync(new MediaOrganizationCommitRequest", source, StringComparison.Ordinal);
        Assert.Contains("PreviewUndoAsync", source, StringComparison.Ordinal);
        Assert.Contains("UndoAsync", source, StringComparison.Ordinal);
        Assert.Contains("RefreshButton_Click", source, StringComparison.Ordinal);
        Assert.Contains("GetItemEditorAsync", source, StringComparison.Ordinal);
        Assert.Contains("IMediaManagementService", source, StringComparison.Ordinal);
        Assert.Contains("RefreshSuggestionsAsync", source, StringComparison.Ordinal);
        Assert.Contains("InboxList.IsEnabled = !blocked", ReadUi("Pages", "MediaOrganizationPage.Session.cs"), StringComparison.Ordinal);

        Assert.Contains("_isViewInitialized = true", source, StringComparison.Ordinal);
        Assert.Contains("if (!_isViewInitialized)", source, StringComparison.Ordinal);
        Assert.True(
            source.IndexOf("InitializeComponent();", StringComparison.Ordinal) <
            source.IndexOf("_isViewInitialized = true", StringComparison.Ordinal));
        Assert.True(
            source.IndexOf("if (!_isViewInitialized)", StringComparison.Ordinal) <
            source.IndexOf("MetadataSaveButton.IsEnabled", StringComparison.Ordinal));
        Assert.Contains("if (!evidenceRefreshed)", source, StringComparison.Ordinal);
        Assert.Contains("draft?.Rebase(source)", source, StringComparison.Ordinal);
        Assert.Contains("ShowMetadataWarnings(dialog.Result.Warnings, organizationRebased)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IncludeOnlineCandidates = true", source, StringComparison.Ordinal);
        Assert.Contains("IncludeOnlineCandidates = false", source, StringComparison.Ordinal);
        Assert.Contains("ExternalIds = draft.CollectionExternalIds", source, StringComparison.Ordinal);
        Assert.Contains("ExternalIds = draft.SeasonExternalIds", source, StringComparison.Ordinal);
        Assert.Contains("routeDraft.CollectionExistingId = preferredCollectionId", source, StringComparison.Ordinal);
        Assert.Contains("routeDraft.SeasonExistingId = preferredSeasonId", source, StringComparison.Ordinal);
        Assert.Contains("MarkDraft(item, routeDraft)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Workbench_uses_shared_metadata_services_and_four_responsive_breakpoints()
    {
        var page = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaOrganizationPage.xaml"));
        var source = ReadUi("Pages", "MediaOrganizationPage.xaml.cs");
        Assert.Contains(page.Descendants(), element => element.Name.LocalName == "KoukeiMediaWorkspaceTemplate");
        var session = ReadUi("Pages", "MediaOrganizationPage.Session.cs");
        Assert.Contains("OrganizationWorkspace.Breakpoint = RootLayout.Breakpoint", session, StringComparison.Ordinal);
        Assert.Contains(page.Descendants(), element => element.Name.LocalName == "PageStatePresenter");
        Assert.Contains("MetadataEditorMapper.FindChangedFields", source, StringComparison.Ordinal);
        Assert.Contains("new MetadataIdentifyDialog", source, StringComparison.Ordinal);
        Assert.Contains("new MetadataImageManagerDialog", source, StringComparison.Ordinal);
        Assert.Contains("IMetadataRefreshCoordinator", source, StringComparison.Ordinal);
        Assert.Contains("MetadataIdentityArtwork.Width", source, StringComparison.Ordinal);
        Assert.Contains("XamlRoot?.RasterizationScale", source, StringComparison.Ordinal);
        Assert.Contains("ConfirmMetadataTransitionAsync", source, StringComparison.Ordinal);
        Assert.Contains("IncludeResolved = true", source, StringComparison.Ordinal);
        Assert.Contains("IncludeAllPlayable = true", source, StringComparison.Ordinal);
        Assert.Contains("ItemIds = cursor is not null ? _inboxItemIds", source, StringComparison.Ordinal);
        Assert.DoesNotContain("OnlyDrafts", source, StringComparison.Ordinal);
        Assert.Contains("GetItemAsync(itemId)", source, StringComparison.Ordinal);
        Assert.Contains("draft?.Rebase(source)", source, StringComparison.Ordinal);
        Assert.Contains("IndexNumberTouched", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Workbench_serializes_loading_and_prevents_stale_or_destructive_transitions()
    {
        var page = ReadUi("Pages", "MediaOrganizationPage.xaml");
        var source = ReadUi("Pages", "MediaOrganizationPage.xaml.cs");
        var window = ReadUi("MediaOrganizationWindow.xaml.cs");

        Assert.Contains("Key=\"Escape\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("RevertAccelerator_Invoked", source, StringComparison.Ordinal);
        Assert.Contains("SemaphoreSlim _loadGate", source, StringComparison.Ordinal);
        Assert.Contains("generation != _loadGeneration", source, StringComparison.Ordinal);
        Assert.Contains("generation != _editorRefreshGeneration", source, StringComparison.Ordinal);
        Assert.Contains("generation != _metadataLoadGeneration", source, StringComparison.Ordinal);
        Assert.Contains("_isRestoringSelection", source, StringComparison.Ordinal);
        Assert.Contains("MetadataWorkbench_RefreshJobMissing", source, StringComparison.Ordinal);
        Assert.Contains("_pendingRoute = route", window, StringComparison.Ordinal);
        Assert.Contains("Navigate(pending)", window, StringComparison.Ordinal);
    }

    [Fact]
    public void Edits_are_saved_or_discarded_when_leaving_and_never_kept_as_drafts()
    {
        var model = ReadUi("Services", "MediaManagementSession.cs");
        var session = ReadUi("Pages", "MediaOrganizationPage.Session.cs");
        var source = ReadUi("Pages", "MediaOrganizationPage.xaml.cs");
        var page = ReadUi("Pages", "MediaOrganizationPage.xaml");

        // Pending edits stay in memory only.
        foreach (var removed in new[] { "MediaOrganizationClearDraft", "ManagementViewDrafts", "Management_RetryDraft", "DraftStatusTextBlock" })
            Assert.DoesNotContain(removed, page, StringComparison.Ordinal);

        // Every way out of an edited item asks first: another item, batch, back, and closing or navigating the window.
        foreach (var exit in new[] { "ManagementBatch_Click", "ManagementBack_Click" })
        {
            var start = session.IndexOf("private async void " + exit, StringComparison.Ordinal);
            Assert.True(start >= 0, exit);
            var body = session[start..session.IndexOf("\n    }", start, StringComparison.Ordinal)];
            Assert.Contains("ConfirmLeaveAsync()", body, StringComparison.Ordinal);
        }
        var layout = ReadUi("Pages", "MediaOrganizationPage.Layout.cs");
        var open = layout[layout.IndexOf("private async Task OpenItemAsync", StringComparison.Ordinal)..];
        Assert.Contains("ConfirmLeaveAsync()", open[..open.IndexOf("\n    }", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("await OpenItemAsync(item, keepSection: false);", session, StringComparison.Ordinal);
        Assert.Contains("await OpenItemAsync(Items[index], keepSection: true);", layout, StringComparison.Ordinal);
        Assert.Contains("return await ConfirmLeaveAsync() && await PersistManagementAsync();", source, StringComparison.Ordinal);

        // One service call commits metadata and grouping together; only a batch previews.
        Assert.Contains("await SaveItemAsync()", source, StringComparison.Ordinal);
        Assert.Contains("SaveMetadataAsync()", session, StringComparison.Ordinal);
        Assert.Contains("IMediaManagementService", ReadUi("Pages", "MediaOrganizationPage.xaml.cs"), StringComparison.Ordinal);
        Assert.Contains("PreviewApplyButton.Visibility = batch ? Visibility.Visible : Visibility.Collapsed;", layout, StringComparison.Ordinal);
        // Images and files are written right away, so their sections show no save button.
        Assert.Contains("MetadataSaveButton.Visibility = MetadataRevertButton.Visibility = item && !mediaSection", layout, StringComparison.Ordinal);
    }

    [Fact]
    public void Compact_workbench_stacks_dense_fields_and_keeps_external_ids_scrollable()
    {
        var page = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaOrganizationPage.xaml"));
        var source = ReadUi("Pages", "MediaOrganizationPage.xaml");

        var session = ReadUi("Pages", "MediaOrganizationPage.Session.cs");
        Assert.Contains("ArrangeColumns(MetadataTitleGrid, single);", session);
        Assert.Contains("ArrangeColumns(MetadataDateGrid, single);", session);
        Assert.Contains("ArrangeColumns(ManagementGroupingNumbers, single);", session);
        Assert.Contains("var single = MetadataTabs.IsCompact", session);
        var externalTab = page.Descendants()
            .Single(element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "AutomationProperties.AutomationId" &&
                attribute.Value == "MetadataWorkbenchExternalIdsTab"));
        Assert.Contains(externalTab.Descendants(), element => element.Name.LocalName == "ScrollViewer");
    }

    [Fact]
    public void Organization_analysis_is_local_only_until_online_management_is_added()
    {
        foreach (var source in new[]
        {
            ReadUi("Pages", "MediaOrganizationPage.xaml.cs"),
            ReadUi("Pages", "MediaLibraryPage.xaml.cs"),
            ReadUi("Pages", "MediaCollectionDetailPage.xaml.cs"),
            ReadUi("Services", "MediaOrganizationSuggestionCoordinator.cs")
        })
        {
            Assert.DoesNotContain("IncludeOnlineCandidates = true", source, StringComparison.Ordinal);
        }

        var page = ReadUi("Pages", "MediaOrganizationPage.xaml");
        Assert.DoesNotContain("MediaOrganizationSuggestionAlternatives", page, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaOrganizationEvidence", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Icon_and_label_buttons_take_their_name_from_automation_resources()
    {
        // These buttons hold an icon and a label, so a .Content resource would replace both with plain text.
        foreach (var language in new[] { "zh-CN", "en-US" })
        {
            var resources = XDocument.Load(Path.Combine(
                RepositoryPaths.UiProjectDirectory,
                "Strings",
                language,
                "Resources.resw"));
            var keys = resources.Root!
                .Elements("data")
                .Select(element => (string?)element.Attribute("name"))
                .Where(key => key is not null)
                .Cast<string>()
                .ToHashSet(StringComparer.Ordinal);

            foreach (var uid in new[]
            {
                "Management_AddMedia",
                "Management_HistoryButton",
                "Management_ClearSelectionButton",
                "Management_Back",
                "Management_SearchTargetsButton",
                "Management_AddImage",
                "Management_FindImagesOnline",
                "Management_RevealFile",
                "Management_AddAttachment",
                "Management_MetadataIdentifyButton",
                "Management_MetadataOnlineRefreshButton",
                "Management_AddExternalId"
            })
            {
                Assert.Contains(uid + ".AutomationProperties.Name", keys);
                Assert.DoesNotContain(uid + ".Content", keys);
            }
        }
    }

    [Fact]
    public void Organization_mutations_publish_shared_library_content_invalidation()
    {
        var app = ReadUi("App.xaml.cs");
        var library = ReadUi("Pages", "MediaLibraryPage.xaml.cs");
        var organization = ReadUi("Pages", "MediaOrganizationPage.xaml.cs");
        var metadata = ReadUi("Services", "MetadataRefreshCoordinator.cs");

        Assert.Contains("AddSingleton<MediaContentChangeNotifier>()", app, StringComparison.Ordinal);
        Assert.Contains("_contentChangeNotifier.Revision", library, StringComparison.Ordinal);
        Assert.Contains("_contentChangeNotifier.Publish()", library, StringComparison.Ordinal);
        var review = ReadUi("Pages", "MediaOrganizationPage.Review.cs");
        Assert.DoesNotContain("PublishMediaLibraryContentInvalidation", review, StringComparison.Ordinal);
        Assert.DoesNotContain("_contentChangeNotifier.Publish()", metadata, StringComparison.Ordinal);
        Assert.DoesNotContain("App.MainWindow", metadata, StringComparison.Ordinal);
        Assert.Contains("bus.CommitAsync", review, StringComparison.Ordinal);
        Assert.Contains("bus.UndoAsync", review, StringComparison.Ordinal);
        Assert.Contains("PreviewToken = undo.PreviewToken", review, StringComparison.Ordinal);
        Assert.Contains("ItemIds = undo.SelectedItemIds", review, StringComparison.Ordinal);
        Assert.DoesNotContain("PublishMediaLibraryContentInvalidation", organization, StringComparison.Ordinal);
    }

    [Fact]
    public void All_daily_organization_entries_route_to_the_workbench()
    {
        var library = ReadUi("Pages", "MediaLibraryPage.xaml.cs");
        var category = ReadUi("Pages", "MediaCategoryPage.xaml.cs");
        var collection = ReadUi("Pages", "MediaCollectionDetailPage.xaml.cs");

        Assert.Contains("OpenOrganizationWorkbench", library, StringComparison.Ordinal);
        Assert.Contains("MediaOrganizationWindow.Show", library, StringComparison.Ordinal);
        Assert.DoesNotContain("new MetadataEditorDialog", library, StringComparison.Ordinal);
        Assert.Contains("MediaOrganizationWindow.Show", collection, StringComparison.Ordinal);
        Assert.Contains("LibraryView", category, StringComparison.Ordinal);
        Assert.Contains("MediaOrganizationNavigationRoute", collection, StringComparison.Ordinal);
        Assert.Contains("preferredCollectionId", collection, StringComparison.Ordinal);
        Assert.Contains("preferredSeasonId", collection, StringComparison.Ordinal);
    }

    private static string ReadUi(params string[] segments)
    {
        var extracted = Path.Combine(RepositoryPaths.Root, "Koukei.Application", "Workspaces", segments.Last());
        var source = File.ReadAllText(File.Exists(extracted) ? extracted : segments.Aggregate(RepositoryPaths.UiProjectDirectory, Path.Combine));
        if (segments.Last() == "MediaOrganizationPage.xaml.cs")
            foreach (var part in new[] { "Session", "Review", "Targets" })
                source += File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaOrganizationPage." + part + ".cs"));
        return source;
    }
}
