using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Pages;

/// <summary>
/// Page chrome that follows the 媒体管理 design: header status line, filter chips, selection bar,
/// the editor's position and path, field labels with source and lock, and a footer that only offers
/// what can be done in the current state.
/// </summary>
public sealed partial class MediaOrganizationPage
{
    /// <summary>Items with these issues are what the 需处理 chip and the header count.</summary>
    private static readonly MediaOrganizationIssueKind[] AttentionIssues = MediaAttentionCount.Issues;

    private int _unfilteredCount;
    private int _attentionCount;
    private int _countGeneration;

    private bool IsCompactLayout => RootLayout.Breakpoint == UiBreakpoint.Compact;
    private bool IsSplitLayout => RootLayout.Breakpoint >= UiBreakpoint.Expanded;

    /* ---- 页头 ---- */

    private void UpdateHeader()
    {
        var separator = Text("MediaImport_SummarySeparator", " · ");
        var scope = (CategoryFilter.SelectedItem as OrganizationEnumOption<MediaLibraryCategory?>) is { Value: not null } category
            ? category.DisplayName
            : (FamilyFilter.SelectedItem as OrganizationEnumOption<MediaLibraryItemKind?>) is { Value: not null } family
                ? family.DisplayName
                : Text("MediaOrganization_FilterAllFamilies", "All media");
        ManagementContextText.Text = (Preview is null ? Text("Management_ContextLibrary", "Media library") : Text("Preview_Context", "Preview library")) + separator + scope;
        ManagementTitleText.Text = Preview is null ? Text("Management_PageTitle", "Media management") : _route.Family switch
        {
            MediaLibraryItemKind.Video => Text("MediaImport_TitleVideo", "Add video"),
            MediaLibraryItemKind.Audio => Text("MediaImport_TitleAudio", "Add audio"),
            _ => Text("Preview_PageTitle", "Add media")
        };

        string summary;
        var warn = false;
        if (_selectionCts is not null)
        {
            summary = string.Format(CultureInfo.CurrentCulture, Text("Management_SelectionProgress", "Collecting matching items: {0} selected"), _selectedItemIds.Count);
        }
        else if (_management.Area == MediaManagementArea.Collections)
        {
            var empty = _collections.Count(IsEmptyCollection);
            summary = string.Format(CultureInfo.CurrentCulture, Text("Management_HeadlineCollections", "{0} collections"), _collections.Count);
            if (empty > 0)
            {
                warn = true;
                summary += separator + string.Format(CultureInfo.CurrentCulture, Text("Management_HeadlineAttention", "{0} need attention"), empty);
            }
        }
        else if (_management.Area == MediaManagementArea.Files)
        {
            var attentionFiles = _fileCounts.GetValueOrDefault(ManagementFileFilter.Attention);
            summary = string.Format(CultureInfo.CurrentCulture, Text("Management_HeadlineFiles", "{0} files"), _fileCounts.GetValueOrDefault(ManagementFileFilter.All));
            if (attentionFiles > 0)
            {
                warn = true;
                summary += separator + string.Format(CultureInfo.CurrentCulture, Text("Management_HeadlineAttention", "{0} need attention"), attentionFiles);
            }
        }
        else if (_management.View == MediaManagementView.Batch)
        {
            summary = string.Format(CultureInfo.CurrentCulture, Text("Management_HeadlineBatch", "Organizing {0} items"), _management.BatchIds.Count)
                + separator + Text("Management_HeadlineBatchScope", "Nothing is written to the library before the preview");
        }
        else
        {
            summary = string.Format(CultureInfo.CurrentCulture, Text("Management_HeadlineCount", "{0} media items"), _unfilteredCount);
            if (_attentionCount > 0)
            {
                warn = true;
                summary += separator + string.Format(CultureInfo.CurrentCulture, Text("Management_HeadlineAttention", "{0} need attention"), _attentionCount);
            }
        }
        // In the preview, work the add window is doing (analysing, adding) is the headline.
        if (Preview?.Activity is { } activity) { summary = activity.Headline; warn = false; }
        SummaryTextBlock.Text = summary;
        ManagementHeadlineWarning.Visibility = warn ? Visibility.Visible : Visibility.Collapsed;
        ManagementHeadlineGlyph.Visibility = warn ? Visibility.Collapsed : Visibility.Visible;

        // Narrow windows keep the icons; the names stay available as automation names and tooltips.
        var labels = IsCompactLayout ? Visibility.Collapsed : Visibility.Visible;
        ManagementAddMediaLabel.Visibility = HistoryButtonLabel.Visibility = labels;
        ManagementClearSelectionLabel.Visibility = ManagementAddImageLabel.Visibility = MetadataImagesButtonLabel.Visibility = labels;
    }

    private async void ManagementAddMedia_Click(object sender, RoutedEventArgs e)
    {
        // In the add window the same button adds sources to this add: files or a folder, analysed straight away.
        if (Preview is { } preview)
        {
            var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
            var busy = preview.Activity is not null;
            var files = new MenuFlyoutItem { Text = Text("Preview_AddFiles", "Add files…"), Icon = new FontIcon { Glyph = "" }, IsEnabled = !busy };
            files.Click += async (_, _) => await preview.AddSourcesAsync(false);
            var folder = new MenuFlyoutItem { Text = Text("Preview_AddFolder", "Add folder…"), Icon = new FontIcon { Glyph = "" }, IsEnabled = !busy };
            folder.Click += async (_, _) => await preview.AddSourcesAsync(true);
            menu.Items.Add(files);
            menu.Items.Add(folder);
            menu.ShowAt(ManagementAddMediaButton);
            return;
        }
        if (Services is null || XamlRoot is null) return;
        try
        {
            var family = (FamilyFilter.SelectedItem as OrganizationEnumOption<MediaLibraryItemKind?>)?.Value ?? MediaLibraryItemKind.Unknown;
            var category = (CategoryFilter.SelectedItem as OrganizationEnumOption<MediaLibraryCategory?>)?.Value;
            var result = await Services.GetRequiredService<MediaImportDialogService>().OpenAsync(XamlRoot, family, category);
            if (result.HasChanges && !ManagementWriteBusy) await LoadPageAsync(true);
        }
        catch (Exception error)
        {
            ShowStatus(Text("LibraryPage_FailedToAddFilesDialog_Title", "Failed to add files"), error.Message, InfoBarSeverity.Error);
        }
    }

    /* ---- 筛选与数量 ---- */

    private async void ManagementChip_Click(object sender, RoutedEventArgs e)
    {
        var mode = (sender as FrameworkElement)?.Tag as string;
        if (ManagementWriteBusy || _selectionCts is not null || !await PersistManagementAsync()) { UpdateManagementUi(); return; }
        _management.OnlySelected = mode == "Selected";
        _management.OnlyAttention = mode == "Attention";
        _restrictToRouteItems = false;
        await LoadPageAsync(true);
        UpdateManagementUi();
    }

    private async void ManagementAttentionAction_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || !await PersistManagementAsync()) return;
        _management.OnlySelected = false;
        _management.OnlyAttention = true;
        await LoadPageAsync(true);
        if (Items.FirstOrDefault() is { } first) await OpenItemAsync(first, keepSection: false);
        UpdateManagementUi();
    }

    /// <summary>Counts for the header and chips; they describe the current search and type filter, not the chip.</summary>
    private async Task RefreshManagementCountsAsync()
    {
        if (Services is null) return;
        var generation = ++_countGeneration;
        try
        {
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            var query = CreateQuery(null, 1);
            var chipFree = new MediaOrganizationQuery
            {
                SearchText = query.SearchText, Family = query.Family, Categories = query.Categories,
                    PrimaryCategory = query.PrimaryCategory, ContentForm = query.ContentForm, OnlyUnclassified = query.OnlyUnclassified,
                IncludeResolved = true, IncludeAllPlayable = true, Take = 1
            };
            var all = _management.OnlySelected || _management.OnlyAttention ? (await bus.SearchInboxAsync(chipFree)).TotalCount : _totalCount;
            var attention = _management.OnlyAttention ? _totalCount : Preview is not null
                ? (await bus.SearchInboxAsync(new MediaOrganizationQuery
                {
                    SearchText = query.SearchText, Family = query.Family, Categories = query.Categories,
                    PrimaryCategory = query.PrimaryCategory, ContentForm = query.ContentForm, OnlyUnclassified = query.OnlyUnclassified,
                    ItemIds = await ReadPreviewAttentionAsync(bus), IncludeResolved = true, IncludeAllPlayable = true, Take = 1
                })).TotalCount
                : (await bus.SearchInboxAsync(new MediaOrganizationQuery
                {
                    SearchText = query.SearchText, Family = query.Family, Categories = query.Categories,
                    PrimaryCategory = query.PrimaryCategory, ContentForm = query.ContentForm, OnlyUnclassified = query.OnlyUnclassified,
                    IssueKinds = AttentionIssues, IncludeResolved = true, IncludeAllPlayable = true, Take = 1
                })).TotalCount;
            var pending = (await bus.SearchInboxAsync(new MediaOrganizationQuery
            {
                SearchText = query.SearchText, Family = query.Family, OnlyUnclassified = true,
                IncludeResolved = true, IncludeAllPlayable = true, Take = 1
            })).TotalCount;
            if (generation != _countGeneration) return;
            OnlyPrimaryPending.Content = string.Format(CultureInfo.CurrentCulture, MediaWorkspaceCatalog.Text("pending_count"), pending);
            _unfilteredCount = all;
            _attentionCount = attention;
            UpdateManagementUi();
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"Management counts could not be refreshed: {error.Message}");
        }
    }

    private void UpdateChips()
    {
        var mode = _management.OnlySelected ? "Selected" : _management.OnlyAttention ? "Attention" : "All";
        ManagementAllChip.IsChecked = mode == "All";
        ManagementSelectedViewButton.IsChecked = mode == "Selected";
        ManagementAttentionChip.IsChecked = mode == "Attention";
        ManagementAllCount.Text = _unfilteredCount.ToString(CultureInfo.CurrentCulture);
        ManagementSelectedCount.Text = _selectedItemIds.Count.ToString(CultureInfo.CurrentCulture);
        ManagementAttentionCount.Text = _attentionCount.ToString(CultureInfo.CurrentCulture);
        ManagementAttentionChipGlyph.Visibility = _attentionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ManagementSelectedViewButton.Visibility = _selectedItemIds.Count > 0 || _management.OnlySelected ? Visibility.Visible : Visibility.Collapsed;
        var blocked = ManagementWriteBusy || _isLoading || _selectionCts is not null;
        ManagementAllChip.IsEnabled = ManagementSelectedViewButton.IsEnabled = ManagementAttentionChip.IsEnabled = !blocked;

        ManagementAttentionBar.IsOpen = _attentionCount > 0 && !_management.OnlyAttention && _selectedItemIds.Count == 0 &&
            _management.View == MediaManagementView.List && !IsCompactLayout;
        // A closed InfoBar still keeps its margin, so the row is removed while there is nothing to say.
        ManagementAttentionBar.Visibility = ManagementAttentionBar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        var chipName = Text("Management_ChipNameFormat", "{0}, {1} items");
        AutomationProperties.SetName(ManagementAllChip, string.Format(CultureInfo.CurrentCulture, chipName, Text("Management_ChipAllName", "All"), _unfilteredCount));
        AutomationProperties.SetName(ManagementSelectedViewButton, string.Format(CultureInfo.CurrentCulture, chipName, Text("Management_ChipSelectedName", "Checked"), _selectedItemIds.Count));
        AutomationProperties.SetName(ManagementAttentionChip, string.Format(CultureInfo.CurrentCulture, chipName, Text("Management_ChipAttentionName", "Needs attention"), _attentionCount));
        ManagementAttentionBar.Title = string.Format(CultureInfo.CurrentCulture, Text("Management_HeadlineAttention", "{0} need attention"), _attentionCount);
        ManagementAttentionBar.Message = Text("Management_AttentionBody", "Their grouping conflicts with their collection. Other items are not affected.");
    }

    private void UpdateSelectionRow(int hidden)
    {
        var selecting = _selectedItemIds.Count > 0 || _selectionCts is not null;
        ManagementSelectionBar.Visibility = selecting ? Visibility.Visible : Visibility.Collapsed;
        ManagementViewRow.Visibility = selecting ? Visibility.Collapsed : Visibility.Visible;
        ManagementSelectionText.Text = _selectionCts is not null
            ? string.Format(CultureInfo.CurrentCulture, Text("Management_SelectionProgress", "Collecting matching items: {0} selected"), _selectedItemIds.Count)
            : DescribeManagementScope(hidden);
        ManagementViewCountText.Text = string.Format(CultureInfo.CurrentCulture, Text("Management_ViewCountFormat", "· Showing {0} of {1}"), Items.Count, _totalCount);
        ManagementSelectionStopButton.Visibility = _selectionCts is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Row status: conflicts first, then unsaved work; saved items have no tag.</summary>
    private void UpdateRowStates()
    {
        var conflictText = Text("Management_Conflict", "Needs attention");
        var unsavedText = Text("Management_Unsaved", "Unsaved");
        foreach (var item in Items)
        {
            var hasDraft = _drafts.TryGetValue(item.ItemId, out var grouping);
            var metadataConflict = _management.MetadataDrafts.TryGetValue(item.ItemId, out var metadata) && metadata.Conflicts.Count > 0;
            var reason = grouping?.Error
                ?? (grouping?.Conflicts.Count > 0 ? Text("Management_GroupNeedsResolution", "The category and grouping conflict with the library.") : null)
                ?? (metadataConflict ? Text("Management_MetadataChangedElsewhere", "This item was changed elsewhere.") : null)
                ?? IssueReason(item.Source)
                ?? PreviewReason(item);
            if (reason is not null)
                item.SetManagementState(conflictText, attention: true, reason);
            else if (hasDraft || metadata is not null || item.ItemId == _metadataItemId && _isMetadataDirty)
                item.SetManagementState(unsavedText, attention: false, string.Empty);
            else
                item.SetManagementState(string.Empty, attention: false, string.Empty);
        }
    }

    private string? IssueReason(MediaOrganizationInboxItem source) =>
        source.Issues.Contains(MediaOrganizationIssueKind.CollectionScopeConflict)
            ? Text("Management_IssueScopeConflict", "It is grouped into a collection from another library.")
            : source.Issues.Contains(MediaOrganizationIssueKind.StructureConflict)
                ? Text("Management_IssueStructureConflict", "Its collection or season structure conflicts with another item.")
                : null;

    /* ---- 编辑区：位置、路径、身份 ---- */

    private void UpdateEditorChrome()
    {
        var item = _management.View == MediaManagementView.Item && _management.ActiveItemId is { } id ? _itemCache.GetValueOrDefault(id) : null;
        ManagementFileBackButton.Visibility = IsSplitLayout ? Visibility.Collapsed : Visibility.Visible;
        ManagementFileCloseButton.Visibility = IsSplitLayout ? Visibility.Visible : Visibility.Collapsed;
        ManagementBackButton.Visibility = IsSplitLayout ? Visibility.Collapsed : Visibility.Visible;
        ManagementCloseEditorButton.Visibility = IsSplitLayout ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(ManagementItemStepper, IsSplitLayout ? 0 : 2);
        ManagementItemStepper.Visibility = item is null || _management.Area != MediaManagementArea.Media ? Visibility.Collapsed : Visibility.Visible;
        var index = item is null ? -1 : Items.IndexOf(item);
        ManagementPositionText.Text = index < 0 ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, Text("Management_PositionFormat", "{0} / {1}"), index + 1, _totalCount);
        ManagementPreviousButton.IsEnabled = index > 0 && !ManagementWriteBusy;
        ManagementNextButton.IsEnabled = index >= 0 && (index < Items.Count - 1 || _inboxCursor is not null) && !ManagementWriteBusy;

        if (item is null)
        {
            ManagementBreadcrumb.Visibility = Visibility.Collapsed;
            ManagementItemAttentionTag.Visibility = Visibility.Collapsed;
            return;
        }
        var source = item.Source;
        var path = new List<(string Text, Func<Task>? Go)>();
        if (source.CollectionId is { } collectionId && !string.IsNullOrWhiteSpace(source.CollectionName))
            path.Add((source.CollectionName!, () => OpenCollectionAsync(collectionId)));
        else if (!IsCollectionEditing)
            path.Add((Text("Management_NotGrouped", "Not grouped yet"), null));
        if (source.SeasonId is { } seasonId && !string.IsNullOrWhiteSpace(source.SeasonName))
            path.Add((source.SeasonName!, () => OpenCollectionAsync(seasonId)));
        path.Add((item.Name, null));
        BuildBreadcrumb(ManagementBreadcrumb, path);
        ManagementBreadcrumb.Visibility = Visibility.Visible;
        ManagementItemAttentionTag.Visibility = item.AttentionStatusVisibility;
        var wide = source.Family == MediaLibraryItemKind.Video;
        MetadataIdentityArtwork.Width = (double)Microsoft.UI.Xaml.Application.Current.Resources[wide ? "KoukeiManagementIdentityArtworkWidth" : "KoukeiManagementIdentityArtworkHeight"];
        MetadataIdentityArtwork.Visibility = IsCompactLayout ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// In a short window the cover and title give way to the form; the path row above still names the item.
    /// Without this the fixed rows above the sections would push the form under the footer.
    /// </summary>
    private void OrganizationEditor_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateIdentityBlock();

    private void UpdateIdentityBlock() => ManagementIdentityBlock.Visibility =
        OrganizationEditor.ActualHeight >= (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiManagementIdentityMinEditorHeight"]
            ? Visibility.Visible : Visibility.Collapsed;

    private async void ManagementPrevious_Click(object sender, RoutedEventArgs e) => await StepItemAsync(-1);

    private async void ManagementNext_Click(object sender, RoutedEventArgs e) => await StepItemAsync(1);

    /// <summary>Moving to a neighbor keeps the open section, so images or files can be checked item by item.</summary>
    private async Task StepItemAsync(int offset)
    {
        if (ManagementWriteBusy || _management.ActiveItemId is not { } id || _itemCache.GetValueOrDefault(id) is not { } current) return;
        var index = Items.IndexOf(current) + offset;
        if (index >= Items.Count && _inboxCursor is not null) await LoadPageAsync(false);
        if (index < 0 || index >= Items.Count) return;
        await OpenItemAsync(Items[index], keepSection: true);
    }

    private async Task OpenItemAsync(MediaOrganizationItemViewModel item, bool keepSection)
    {
        var reopening = _management.View == MediaManagementView.Item && _management.ActiveItemId == item.ItemId;
        if (!reopening && !await ConfirmLeaveAsync()) return;
        if (!await PersistManagementAsync()) return;
        _management.Open(item.ItemId);
        if (!keepSection) MetadataTabs.SelectedItem = MetadataBasicTab;
        await RefreshEditorAsync(); UpdateManagementUi(); RestoreEditorPosition();
        InboxList.ScrollIntoView(item);
        if (!keepSection) MetadataNameTextBox.Focus(FocusState.Keyboard);
    }

    private void ManagementItemAlertAction_Click(object sender, RoutedEventArgs e) => MetadataTabs.SelectedItem = ManagementFilesTab;

    /* ---- 视图：媒体 / 集合 / 文件 ---- */

    private SelectorBarItem AreaItem(MediaManagementArea area) => area switch
    {
        MediaManagementArea.Collections => ManagementCollectionsArea,
        MediaManagementArea.Files => ManagementFilesArea,
        _ => ManagementMediaArea
    };

    private async void ManagementArea_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_isUpdatingControls || !_managementReady) return;
        var area = ReferenceEquals(sender.SelectedItem, ManagementCollectionsArea) ? MediaManagementArea.Collections
            : ReferenceEquals(sender.SelectedItem, ManagementFilesArea) ? MediaManagementArea.Files : MediaManagementArea.Media;
        if (area == _management.Area) return;
        // Switching views leaves the open object, so unsaved edits are asked about first.
        if (ManagementWriteBusy || !await ConfirmLeaveAsync() || !await PersistManagementAsync())
        {
            _isUpdatingControls = true;
            sender.SelectedItem = AreaItem(_management.Area);
            _isUpdatingControls = false;
            return;
        }
        _management.Area = area;
        _management.View = MediaManagementView.List;
        _management.ActiveFileId = null;
        UpdateManagementUi();
        if (area == MediaManagementArea.Collections && !_collectionsLoaded) await LoadCollectionsAsync();
        if (area == MediaManagementArea.Files && !_filesLoaded) await LoadFilesAsync(true);
        ScheduleManagementSave();
    }

    private void UpdateAreaSwitch()
    {
        var attention = Text("Management_AreaAttentionFormat", "{0} · {1} need attention");
        ManagementMediaArea.Text = string.Format(CultureInfo.CurrentCulture, Text("Management_AreaMediaFormat", "Media {0}"), _unfilteredCount);
        var emptyCollections = _collections.Count(IsEmptyCollection);
        ManagementCollectionsArea.Text = _collectionsLoaded
            ? string.Format(CultureInfo.CurrentCulture, Text("Management_AreaCollectionsFormat", "Collections {0}"), _collections.Count)
            : Text("Management_AreaCollections", "Collections");
        var fileAttention = _fileCounts.GetValueOrDefault(ManagementFileFilter.Attention);
        ManagementFilesArea.Text = _filesLoaded
            ? string.Format(CultureInfo.CurrentCulture, Text("Management_AreaFilesFormat", "Files {0}"), _fileCounts.GetValueOrDefault(ManagementFileFilter.All))
            : Text("Management_AreaFiles", "Files");
        // Replace the icon only when the state changes: a new icon re-measures the header, and the
        // header's size change runs this update again.
        SetAttentionIcon(ManagementCollectionsArea, emptyCollections > 0);
        SetAttentionIcon(ManagementFilesArea, fileAttention > 0);
        AutomationProperties.SetHelpText(ManagementCollectionsArea, emptyCollections > 0 ? string.Format(CultureInfo.CurrentCulture, attention, ManagementCollectionsArea.Text, emptyCollections) : string.Empty);
        AutomationProperties.SetHelpText(ManagementFilesArea, fileAttention > 0 ? string.Format(CultureInfo.CurrentCulture, attention, ManagementFilesArea.Text, fileAttention) : string.Empty);
    }

    private static void SetAttentionIcon(SelectorBarItem item, bool attention)
    {
        if (attention == item.Icon is not null) return;
        item.Icon = attention ? new FontIcon { Glyph = "\uE7BA", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAttentionGlyphStyle"] } : null;
    }

    /* ---- 路径：点上一层直接跳过去 ---- */

    private void BuildBreadcrumb(StackPanel host, IEnumerable<(string Text, Func<Task>? Go)> parts)
    {
        host.Children.Clear();
        var names = new List<string>();
        foreach (var (text, go) in parts)
        {
            if (host.Children.Count > 0)
                host.Children.Add(new TextBlock { Text = "›", Margin = (Thickness)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiManagementCrumbSeparatorMargin"], VerticalAlignment = VerticalAlignment.Center, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiCaptionTextStyle"] });
            names.Add(text);
            if (go is null)
            {
                host.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiCaptionTextStyle"] });
                continue;
            }
            var link = new HyperlinkButton { Content = text, Padding = (Thickness)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiManagementCrumbLinkPadding"] };
            AutomationProperties.SetName(link, string.Format(CultureInfo.CurrentCulture, Text("Management_GoToFormat", "Go to {0}"), text));
            link.Click += async (_, _) => await go();
            host.Children.Add(link);
        }
        AutomationProperties.SetName(host, string.Format(CultureInfo.CurrentCulture, Text("Management_BreadcrumbName", "Location: {0}"), string.Join(", ", names)));
    }

    /// <summary>A missing media file is the one problem the 信息 section cannot fix, so it points to 文件.</summary>
    private void UpdateItemAlert(MediaItemDetail? detail)
    {
        var missing = detail?.Files.Any(file => file.Role == MediaFileRole.Playable && file.Availability == MediaAvailability.Missing) == true;
        ManagementItemAlert.IsOpen = missing;
        ManagementItemAlert.Title = Text("Management_FileMissingTitle", "Media file not found");
        ManagementItemAlert.Message = Text("Management_FileMissingBody", "It may have been moved or deleted.");
    }

    /* ---- 页脚：只放当前能做的事 ---- */

    private void UpdateFooter()
    {
        var reviewing = _reviewKind != ManagementReviewKind.None;
        MetadataFooterStatusBar.Visibility = reviewing ? Visibility.Collapsed : Visibility.Visible;
        var item = _management.View == MediaManagementView.Item && _management.ActiveItemId is not null && _management.Area != MediaManagementArea.Files;
        var batch = _management.View == MediaManagementView.Batch && _management.Area == MediaManagementArea.Media;
        var mediaSection = item && MetadataTabs.SelectedIndex is 1 or 2;
        if (_management.Area == MediaManagementArea.Files)
        {
            ManagementBatchButton.Visibility = PreviewApplyButton.Visibility = MetadataSaveButton.Visibility = MetadataRevertButton.Visibility = Visibility.Collapsed;
            ManagementScopeText.Text = IsFileEditing
                ? Text("Management_ScopeFile", "File changes apply right away and can be undone · excluding or unlinking never deletes files")
                : IsCompactLayout ? string.Empty : Text("Management_ScopeFiles", "Select a file to fix it; most file work is easier from a media item's Files section.");
            return;
        }
        if (_management.Area == MediaManagementArea.Collections && !item)
        {
            ManagementBatchButton.Visibility = PreviewApplyButton.Visibility = MetadataSaveButton.Visibility = MetadataRevertButton.Visibility = Visibility.Collapsed;
            ManagementScopeText.Text = IsCompactLayout ? string.Empty : Text("Management_ScopeCollections", "Select a collection to edit it; merging and deleting are under its Members section.");
            return;
        }
        ManagementBatchButton.Visibility = !item && !batch && _selectedItemIds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewApplyButton.Visibility = batch ? Visibility.Visible : Visibility.Collapsed;
        MetadataSaveButton.Visibility = MetadataRevertButton.Visibility = item && !mediaSection ? Visibility.Visible : Visibility.Collapsed;
        // In the add window, edits go to the preview library, not to the library.
        ManagementScopeText.Text = item && Preview is not null
            ? mediaSection ? Text("Preview_ScopeMedia", "Image and file changes are written to the preview right away and can be undone. Removing or unlinking never deletes files.")
                : ActiveItemHasChanges ? Text("Preview_ScopeItemDirty", "Unsaved changes · saving writes them to the preview")
                    : Text("Preview_ScopeItem", "Saving writes to the preview; nothing reaches the library until you add it")
            : item
            ? mediaSection ? Text("Management_ScopeMedia", "Image and file changes are written right away and can be undone. Removing or unlinking never deletes files.")
                : ActiveItemHasChanges ? Text("Management_ScopeItemDirty", "Unsaved changes · saving writes them to the library; you can undo in History")
                    : Text("Management_ScopeItem", "Saving writes to the library right away, including category and grouping")
            : batch ? string.Format(CultureInfo.CurrentCulture, Text("Management_ScopeBatch", "{0} items · nothing is written before the preview; leaving discards it"), _management.BatchIds.Count)
            : _selectedItemIds.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Text("Management_ScopeSelectedBatch", "{0} selected · a batch only changes category and grouping, with a preview first"), _selectedItemIds.Count)
            : IsCompactLayout ? string.Empty
            : Text("Management_ScopeIdle", "Select an item to edit it; check items to organize their category and grouping together.");
    }

    /* ---- 字段标签：名称 · 来源 · 锁定 ---- */

    private IEnumerable<(FrameworkElement Control, MetadataField Field, string Label)> MetadataFieldControls() =>
    [
        (MetadataNameTextBox, MetadataField.Name, Text("MetadataField_Name", "Name")),
        (MetadataOriginalTitleTextBox, MetadataField.OriginalTitle, Text("MetadataField_OriginalTitle", "Original title")),
        (MetadataSortNameTextBox, MetadataField.SortName, Text("MetadataField_SortName", "Sort name")),
        (MetadataOverviewTextBox, MetadataField.Overview, Text("MetadataField_Overview", "Overview")),
        (MetadataTaglineTextBox, MetadataField.Tagline, Text("MetadataField_Tagline", "Tagline")),
        (MetadataOfficialRatingTextBox, MetadataField.OfficialRating, Text("MetadataField_OfficialRating", "Content rating")),
        (MetadataProductionYearNumberBox, MetadataField.ProductionYear, Text("MetadataField_ProductionYear", "Year")),
        (MetadataPremiereDatePicker, MetadataField.PremiereDate, Text("MetadataField_PremiereDate", "Premiere date")),
        (MetadataReleaseDatePicker, MetadataField.ReleaseDate, Text("MetadataField_ReleaseDate", "Release date")),
        (MetadataArtistTextBox, MetadataField.Artist, Text("MetadataField_Artist", "Artist")),
        (MetadataGenresTextBox, MetadataField.Genres, Text("Management_LabelGenres", "Genres")),
        (MetadataTagsTextBox, MetadataField.Tags, Text("Management_LabelTags", "Tags"))
    ];

    private void UpdateFieldHeaders()
    {
        var locks = MetadataFieldLocks.ToDictionary(item => item.Field);
        var lockedText = Text("Management_FieldLocked", "Locked: online updates do not change it");
        foreach (var (control, field, label) in MetadataFieldControls())
        {
            var state = locks.GetValueOrDefault(field);
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace8"] };
            header.Children.Add(new TextBlock { Text = label });
            if (!string.IsNullOrEmpty(state?.Source))
                header.Children.Add(new TextBlock { Text = state.Source, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiCaptionTextStyle"], VerticalAlignment = VerticalAlignment.Center });
            if (state?.IsLocked == true)
            {
                var glyph = new FontIcon { Glyph = "", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiStatusGlyphStyle"], VerticalAlignment = VerticalAlignment.Center };
                ToolTipService.SetToolTip(glyph, lockedText);
                header.Children.Add(glyph);
            }
            switch (control)
            {
                case TextBox box: box.Header = header; break;
                case NumberBox number: number.Header = header; break;
                case CalendarDatePicker picker: picker.Header = header; break;
            }
            // The header is decorative markup, so the plain label, source and lock are spoken explicitly.
            AutomationProperties.SetName(control, label);
            AutomationProperties.SetHelpText(control, string.Join("; ", new[]
            {
                string.IsNullOrEmpty(state?.Source) ? null : string.Format(CultureInfo.CurrentCulture, Text("Management_FieldSourceFormat", "Source: {0}"), state.Source),
                state?.IsLocked == true ? lockedText : null
            }.Where(value => value is not null)));
        }
    }

    /* ---- 分类与归属 ---- */

    private void UpdateGroupingCard(IReadOnlyList<MediaOrganizationItemViewModel> selected)
    {
        var single = selected.Count == 1 && _management.View != MediaManagementView.Batch ? selected[0] : null;
        var draft = single is not null && _drafts.TryGetValue(single.ItemId, out var value) ? value : null;
        ManagementGroupingModifiedTag.Visibility = draft is not null ? Visibility.Visible : Visibility.Collapsed;
        var changed = single is not null && draft is not null && single.CurrentDescription != single.DisplayDescription;
        ManagementGroupingDiff.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        if (changed)
        {
            ManagementGroupingBefore.Text = single!.CurrentDescription;
            ManagementGroupingAfter.Text = single.DisplayDescription;
        }

        var suggestions = selected.Select(item => (item, suggestion: GetLocalSuggestion(item))).Where(pair => pair.suggestion is not null).ToArray();
        ManagementSuggestionBar.IsOpen = suggestions.Length > 0;
        ManagementSuggestionBar.Message = suggestions.Length switch
        {
            0 => string.Empty,
            1 when single is not null => DescribeSuggestion(suggestions[0].suggestion!),
            _ => string.Format(CultureInfo.CurrentCulture, Text("Management_SuggestionCountFormat", "{0} items have local suggestions"), suggestions.Length)
        };
        ManagementSeasonField.Visibility = SeasonEditor.Visibility;
        ArrangeColumns(ManagementGroupingNumbers, MetadataTabs.IsCompact);
    }

    private string DescribeSuggestion(MediaOrganizationSuggestion suggestion) => string.Join(Text("MediaImport_SummarySeparator", " · "), new[]
    {
        CategoryName(suggestion.TargetCategory), suggestion.CollectionName, suggestion.SeasonName,
        suggestion.IndexNumber is { } index ? string.Format(CultureInfo.CurrentCulture, Text("Management_SuggestionIndexFormat", "#{0}"), index) : null
    }.Where(value => !string.IsNullOrWhiteSpace(value)));

    /// <summary>Names follow the category: a TV episode has a series, season and episode; a track has an album, disc and track.</summary>
    private void SetGroupingLabels(MediaLibraryCategory? category)
    {
        (string Collection, string Parent, string Index) labels = category switch
        {
            MediaLibraryCategory.TvEpisode => (Text("Management_LabelSeries", "Series"), Text("Management_LabelSeasonNumber", "Season number"), Text("Management_LabelEpisodeNumber", "Episode number")),
            MediaLibraryCategory.Music => (Text("Management_LabelAlbum", "Album"), Text("Management_LabelDiscNumber", "Disc"), Text("Management_LabelTrackNumber", "Track number")),
            MediaLibraryCategory.AudioBook => (Text("Management_LabelBookSeries", "Series"), Text("Management_LabelVolumeNumber", "Volume"), Text("Management_LabelChapterNumber", "Chapter number")),
            MediaLibraryCategory.RadioEpisode => (Text("Management_LabelShow", "Show"), Text("Management_LabelVolumeNumber", "Volume"), Text("Management_LabelIssueNumber", "Episode number")),
            _ => (Text("Management_LabelCollection", "Album, series or show"), Text("Management_LabelParentNumber", "Disc or season number"), Text("Management_LabelIndexNumber", "Track or episode number"))
        };
        CollectionEditor.Header = labels.Collection;
        ParentIndexNumberBox.Header = labels.Parent;
        IndexNumberBox.Header = labels.Index;
        SeasonEditor.Header = Text("Management_LabelSeason", "Season");
        var clear = Text("Management_ClearFieldFormat", "Clear {0}");
        foreach (var (button, label) in new[] { (ManagementClearParentNumber, labels.Parent), (ManagementClearIndexNumber, labels.Index) })
        {
            var name = string.Format(CultureInfo.CurrentCulture, clear, label);
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
        }
    }

    /* ---- 外部 ID ---- */

    private void SyncExternalIdRows()
    {
        ManagementExternalIds.Clear();
        var remove = Text("Management_RemoveIdFormat", "Remove {0} ID");
        foreach (var line in MetadataExternalIdsTextBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0) continue;
            var provider = line[..separator].Trim();
            ManagementExternalIds.Add(new ManagementExternalIdViewModel(provider, line[(separator + 1)..].Trim(),
                string.Format(CultureInfo.CurrentCulture, remove, provider)));
        }
        ManagementExternalIdList.Visibility = ManagementExternalIds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ManagementExternalIdsEmptyText.Visibility = ManagementExternalIds.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ManagementRemoveExternalId_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ManagementExternalIdViewModel row }) return;
        var lines = MetadataExternalIdsTextBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.Trim().StartsWith(row.Provider + "=", StringComparison.OrdinalIgnoreCase));
        MetadataExternalIdsTextBox.Text = string.Join(Environment.NewLine, lines);
    }

    private void ManagementAddExternalId_Click(object sender, RoutedEventArgs e)
    {
        var provider = ManagementNewIdProvider.Text.Trim();
        var value = ManagementNewIdValue.Text.Trim();
        if (provider.Length == 0 || value.Length == 0) return;
        var lines = MetadataExternalIdsTextBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.Trim().StartsWith(provider + "=", StringComparison.OrdinalIgnoreCase))
            .Append($"{provider}={value}");
        MetadataExternalIdsTextBox.Text = string.Join(Environment.NewLine, lines);
        ManagementNewIdProvider.Text = ManagementNewIdValue.Text = string.Empty;
        ManagementAddExternalIdFlyout.Hide();
    }

    private void ManagementExternalIdTextToggle_Click(object sender, RoutedEventArgs e) =>
        ManagementExternalIdTextPanel.Visibility = ManagementExternalIdTextToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    /* ---- 布局 ---- */

    /// <summary>Lays visible children side by side, or one per row when the editor is narrow.</summary>
    private static void ArrangeColumns(Grid grid, bool single)
    {
        var children = grid.Children.OfType<FrameworkElement>().Where(child => child.Visibility == Visibility.Visible).ToArray();
        // Already in shape: leave the definitions alone, since this also runs while layout is in progress.
        if (grid.ColumnDefinitions.Count == (single ? 1 : children.Length) && grid.RowDefinitions.Count == (single ? children.Length : 1) &&
            children.Select((child, index) => Grid.GetRow(child) == (single ? index : 0) && Grid.GetColumn(child) == (single ? 0 : index)).All(placed => placed))
            return;
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var index = 0; index < (single ? 1 : children.Length); index++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var index = 0; index < (single ? children.Length : 1); index++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var index = 0; index < children.Length; index++)
        {
            Grid.SetRow(children[index], single ? index : 0);
            Grid.SetColumn(children[index], single ? 0 : index);
        }
    }
}
