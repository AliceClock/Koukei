using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Pages;

public sealed partial class MediaOrganizationPage
{
    private MediaManagementSession _management = new();
    private readonly Dictionary<Guid, MediaOrganizationItemViewModel> _itemCache = [];
    private MediaManagementDraftStore _managementStore = new(Path.Combine(DataLocationHelper.UserDataLocation,
        "ManagementDrafts", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(DataLocationHelper.DatabasePath)))) + ".json"));
    private DispatcherQueueTimer? _draftTimer;
    private CancellationTokenSource? _selectionCts;
    private CancellationTokenSource? _searchCts;
    private bool _managementReady;
    private bool _capturingManagement;
    private bool _updatingManagementUi;
    /// <summary>Set while the page is out of the visual tree, as when its window closes; it stops reacting to control changes.</summary>
    private bool _detached;
    private bool ManagementWriteBusy => _isOperationBusy || _isMetadataBusy || _isMetadataRefreshBusy;

    private Dictionary<string, TextBox> MetadataTextInputs() => new()
    {
        ["Name"] = MetadataNameTextBox, ["OriginalTitle"] = MetadataOriginalTitleTextBox, ["SortName"] = MetadataSortNameTextBox,
        ["Overview"] = MetadataOverviewTextBox, ["Tagline"] = MetadataTaglineTextBox, ["OfficialRating"] = MetadataOfficialRatingTextBox,
        ["Artist"] = MetadataArtistTextBox, ["Genres"] = MetadataGenresTextBox,
        ["Tags"] = MetadataTagsTextBox, ["ExternalIds"] = MetadataExternalIdsTextBox
    };
    private Dictionary<string, NumberBox> MetadataNumberInputs() => new()
    { ["ProductionYear"] = MetadataProductionYearNumberBox };

    private async Task RestoreManagementAsync()
    {
        if (_managementReady) return;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            if (await _managementStore.LoadAsync() is { } saved)
            {
                _management = saved;
                if (_route.IsGlobalInbox)
                {
                    _isUpdatingControls = true;
                    SearchBox.Text = saved.Search;
                    FamilyFilter.SelectedItem = ((IEnumerable<OrganizationEnumOption<MediaLibraryItemKind?>>)FamilyFilter.ItemsSource).FirstOrDefault(x => x.Value == saved.Family);
                    RebuildCategoryFilter(saved.Family);
                    CategoryFilter.SelectedItem = ((IEnumerable<OrganizationEnumOption<MediaLibraryCategory?>>)CategoryFilter.ItemsSource).FirstOrDefault(x => x.Value == saved.Category);
                    _filtersInitialized = true;
                    _isUpdatingControls = false;
                }
            }
        }
        catch (Exception error)
        {
            // Only view state is stored, so an unreadable file just means starting from the default view.
            _management = new();
            System.Diagnostics.Debug.WriteLine($"Management view state could not be restored: {error.Message}");
        }
        _managementReady = true;
        // Like the item editor, an open file is not reopened after a restart.
        _management.ActiveFileId = null;
        // A saved batch of one reopens as that item, so its images, files and advanced tabs are available.
        if (_management.View == MediaManagementView.Batch && _management.BatchIds.Count == 1) _management.Open(_management.BatchIds[0]);
        MetadataTabs.SelectedIndex = Math.Clamp(_management.Section, 0, 3);
        InitializeCollectionKinds();
        _isUpdatingControls = true;
        ManagementAreaSwitch.SelectedItem = AreaItem(_management.Area);
        _isUpdatingControls = false;
        if (_management.Area == MediaManagementArea.Collections) _ = LoadCollectionsAsync();
        if (_management.Area == MediaManagementArea.Files) _ = LoadFilesAsync(true);
        _draftTimer = DispatcherQueue.CreateTimer();
        _draftTimer.Interval = TimeSpan.FromMilliseconds(400);
        _draftTimer.IsRepeating = false;
        _draftTimer.Tick += async (_, _) => await PersistManagementAsync();
        foreach (var input in MetadataNumberInputs().Values)
        {
            input.ValidationMode = NumberBoxValidationMode.Disabled;
            input.RegisterPropertyChangedCallback(NumberBox.TextProperty, (_, _) => { if (!_isPopulatingMetadata) SetMetadataDirty(true); });
        }
        foreach (var input in new[] { IndexNumberBox, ParentIndexNumberBox, NewSeasonNumberBox })
        {
            input.ValidationMode = NumberBoxValidationMode.Disabled;
            // A NumberBox can reformat its text during measure; record the edit after layout, and only a real change.
            input.RegisterPropertyChangedCallback(NumberBox.TextProperty, (_, _) => _ = !_detached && DispatcherQueue.TryEnqueue(() =>
            {
                if (_detached || _isUpdatingControls || ManagementWriteBusy) return;
                var field = input == IndexNumberBox ? "IndexNumber" : input == ParentIndexNumberBox ? "ParentIndexNumber" : "SeasonIndexNumber";
                foreach (var item in SelectedItems())
                {
                    if (!_drafts.TryGetValue(item.ItemId, out var existing) || !existing.RawNumbers.TryGetValue(field, out _))
                    {
                        int? current = field switch
                        {
                            "IndexNumber" => item.Source.IndexNumber,
                            "ParentIndexNumber" => item.Source.ParentIndexNumber,
                            _ => null
                        };
                        var text = input.Text?.Trim() ?? string.Empty;
                        if (text.Length == 0 ? current is null : int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var typed) && typed == current)
                            continue;
                    }
                    var draft = GetOrCreateDraft(item);
                    draft.RawNumbers[field] = input.Text ?? string.Empty;
                    if (field == "IndexNumber") draft.IndexNumberTouched = true;
                    if (field == "ParentIndexNumber") draft.ParentIndexNumberTouched = true;
                    MarkDraft(item, draft);
                }
            }));
        }
        Loaded += (_, _) => { _detached = false; UpdateManagementUi(); RestoreListPosition(); };
        RootLayout.SizeChanged += (_, _) => UpdateManagementUi();
        UpdateManagementUi();
    }

    private void CaptureMetadataBuffer()
    {
        if (_isPopulatingMetadata || _capturingManagement || _metadataEditor is null || !_isMetadataDirty) return;
        _capturingManagement = true;
        try
        {
            var draft = _management.MetadataDrafts.GetValueOrDefault(_metadataEditor.ItemId) ?? new ManagementMetadataDraft { Baseline = _metadataEditor };
            foreach (var (field, input) in MetadataTextInputs()) draft.Values[field] = input.Text;
            draft.Values["Studios"] = System.Text.Json.JsonSerializer.Serialize(MetadataStudiosTextBox.Selections);
            foreach (var (field, input) in MetadataNumberInputs()) draft.Values[field] = input.Text;
            draft.Values["PremiereDate"] = MetadataPremiereDatePicker.Date?.ToString("O", CultureInfo.InvariantCulture) ?? "";
            draft.Values["ReleaseDate"] = MetadataReleaseDatePicker.Date?.ToString("O", CultureInfo.InvariantCulture) ?? "";
            foreach (var field in MetadataFieldLocks) draft.Values["Lock_" + field.Field] = field.IsLocked.ToString();
            draft.LockChangedFields = MetadataLockChangedFieldsCheckBox.IsChecked == true;
            if (draft.HasChanges) _management.MetadataDrafts[_metadataEditor.ItemId] = draft;
            else
            {
                _management.MetadataDrafts.Remove(_metadataEditor.ItemId);
                SetMetadataDirty(false);
            }
        }
        finally { _capturingManagement = false; }
    }

    private void RestoreMetadataBuffer(MetadataItemEditor latest)
    {
        if (!_management.MetadataDrafts.TryGetValue(latest.ItemId, out var draft)) return;
        draft.Reconcile(latest);
        if (!draft.HasChanges) { _management.MetadataDrafts.Remove(latest.ItemId); return; }
        _isPopulatingMetadata = true;
        try
        {
            foreach (var (field, input) in MetadataTextInputs()) if (draft.Values.TryGetValue(field, out var value)) input.Text = value;
            if (draft.Values.TryGetValue("Studios", out var studios)) MetadataStudiosTextBox.SetSelections(System.Text.Json.JsonSerializer.Deserialize<MetadataStudioSelection[]>(studios) ?? []);
            foreach (var (field, input) in MetadataNumberInputs()) if (draft.Values.TryGetValue(field, out var value)) input.Text = value;
            if (draft.Values.TryGetValue("PremiereDate", out var premiere)) MetadataPremiereDatePicker.Date = DateTimeOffset.TryParse(premiere, out var date) ? date : null;
            if (draft.Values.TryGetValue("ReleaseDate", out var release)) MetadataReleaseDatePicker.Date = DateTimeOffset.TryParse(release, out var releaseDate) ? releaseDate : null;
            foreach (var field in MetadataFieldLocks) if (draft.Values.TryGetValue("Lock_" + field.Field, out var value)) field.IsLocked = bool.Parse(value);
            MetadataLockChangedFieldsCheckBox.IsChecked = draft.LockChangedFields;
        }
        finally { _isPopulatingMetadata = false; }
        SetMetadataDirty(true);
    }

    private void ScheduleManagementSave()
    {
        if (!_managementReady || _isPopulatingMetadata || _isUpdatingControls) return;
        _draftTimer?.Stop(); _draftTimer?.Start();
    }

    private async Task<bool> PersistManagementAsync()
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Observe(StatusInfoBar);
        if (!_managementReady) return true;
        _draftTimer?.Stop();
        CaptureMetadataBuffer();
        _management.Search = SearchBox.Text;
        _management.LoadedCount = Items.Count;
        _management.Family = (FamilyFilter.SelectedItem as OrganizationEnumOption<MediaLibraryItemKind?>)?.Value;
        _management.Category = (CategoryFilter.SelectedItem as OrganizationEnumOption<MediaLibraryCategory?>)?.Value;
        if (FindManagementScroll(InboxList) is { } list && list.ScrollableHeight > 0) _management.ListOffset = list.VerticalOffset;
        RememberEditorPosition();
        try
        {
            await _managementStore.SaveAsync(_management);
            Koukei.UI.Controls.InfoBarFeedback.Resolve(StatusInfoBar, nameof(PersistManagementAsync));
            UpdateManagementUi(); return true;
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_DraftSaveFailed", "Draft could not be saved. Keep this window open and retry."), error.Message, InfoBarSeverity.Error);
            return false;
        }
    }

    private async Task HydrateEditingItemsAsync()
    {
        if (Services is null) return;
        if (_management.Area == MediaManagementArea.Collections)
        {
            // A collection is not an inbox item; the editor uses one built from the collection's detail.
            if (_management.ActiveItemId is { } collectionId && !_itemCache.ContainsKey(collectionId)) await EnsureCollectionItemAsync(collectionId);
            return;
        }
        var ids = _management.EditingIds.Where(id => !_itemCache.ContainsKey(id)).ToArray();
        if (ids.Length == 0) return;
        using var scope = Services.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        foreach (var batch in ids.Chunk(PageSize))
        {
            var result = await bus.SearchInboxAsync(new MediaOrganizationQuery { ItemIds = batch, IncludeAllPlayable = true, IncludeResolved = true, Take = PageSize });
            foreach (var item in result.Items) _itemCache[item.ItemId] = new(item, CategoryName);
        }
    }

    private async void OrganizationItemEdit_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || sender is not FrameworkElement { DataContext: MediaOrganizationItemViewModel item }) return;
        await OpenItemAsync(item, keepSection: false);
    }
    private async void ManagementBatch_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || _selectionCts is not null) return;
        // One ticked item opens on its own, with its images, files and advanced tabs.
        if (_management.CheckedIds.Count == 1 && Items.FirstOrDefault(item => _management.CheckedIds.Contains(item.ItemId)) is { } only)
        {
            await OpenItemAsync(only, keepSection: false);
            return;
        }
        if (!await ConfirmLeaveAsync() || !await PersistManagementAsync()) return;
        _management.BeginBatch();
        await RefreshEditorAsync(); MetadataTabs.SelectedItem = MetadataBasicTab; UpdateManagementUi();
        CategoryEditor.Focus(FocusState.Keyboard);
    }
    private async void ManagementBack_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || !await ConfirmLeaveAsync() || !await PersistManagementAsync()) return;
        _management.View = MediaManagementView.List;
        _management.ActiveFileId = null;
        UpdateManagementUi(); RestoreListPosition();
        (_management.Area switch
        {
            MediaManagementArea.Collections => (Control)ManagementCollectionList,
            MediaManagementArea.Files => ManagementFileList,
            _ => InboxList
        }).Focus(FocusState.Keyboard);
    }

    /// <summary>The open item has edits that exist only in this window: information, category or grouping.</summary>
    private bool ActiveItemHasChanges =>
        _management.View == MediaManagementView.Item && _management.ActiveItemId is { } id &&
        (_isMetadataDirty || _management.MetadataDrafts.ContainsKey(id) || _drafts.ContainsKey(id));

    private bool BatchHasChanges =>
        _management.View == MediaManagementView.Batch && _management.BatchIds.Any(_drafts.ContainsKey);

    /// <summary>
    /// Edits are not kept as drafts, so leaving an item with changes asks once: save, don't save, or stay.
    /// A batch setting is only applied through its preview, so leaving it asks whether to discard.
    /// </summary>
    private async Task<bool> ConfirmLeaveAsync()
    {
        if (XamlRoot is null) return true;
        CaptureMetadataBuffer();
        if (ActiveItemHasChanges)
        {
            var name = _management.ActiveItemId is { } activeId ? _itemCache.GetValueOrDefault(activeId)?.Name : null;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = string.Format(CultureInfo.CurrentCulture, Text("Management_LeaveTitle", "Save changes to \"{0}\"?"), name ?? MetadataNameTextBox.Text),
                Content = Text("Management_LeaveContent", "Your changes have not been saved. If you don't save, they will be lost."),
                PrimaryButtonText = Text("Management_LeaveSave", "Save"),
                SecondaryButtonText = Text("Management_LeaveDiscard", "Don't save"),
                CloseButtonText = Text("Metadata_Common_Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            switch (await dialog.ShowAsync())
            {
                case ContentDialogResult.Primary: return await SaveItemAsync();
                case ContentDialogResult.Secondary: DiscardEditingChanges(); return true;
                default: return false;
            }
        }
        if (BatchHasChanges)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = Text("Management_DiscardBatchTitle", "Discard this batch setting?"),
                Content = Text("Management_DiscardBatchContent", "The category and grouping you set have not been applied. They will be discarded when you leave."),
                PrimaryButtonText = Text("Management_DiscardBatchAction", "Discard"),
                CloseButtonText = Text("Metadata_Common_Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
            DiscardEditingChanges();
        }
        return true;
    }

    private void DiscardEditingChanges()
    {
        foreach (var id in _management.EditingIds.ToArray())
        {
            _management.MetadataDrafts.Remove(id);
            if (_drafts.Remove(id)) _itemCache.GetValueOrDefault(id)?.ClearDraft();
        }
        if (_metadataEditor is not null && SelectedItems().SingleOrDefault(item => item.ItemId == _metadataEditor.ItemId) is { } selected)
            PopulateMetadataEditor(_metadataEditor, _metadataDetail, selected);
        SetMetadataDirty(false);
        UpdateDraftStatus();
    }

    /// <summary>One save for the open item: information first, then its category and grouping.</summary>
    private async Task<bool> SaveItemAsync()
    {
        if (_management.View != MediaManagementView.Item || _management.ActiveItemId is not { } id) return false;
        return await SaveMetadataAsync();
    }

    private async Task<bool> CommitItemGroupingAsync(Guid itemId)
    {
        if (Services is null || ManagementWriteBusy) return false;
        SetBusy(true);
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            await RefreshGroupingBaselinesAsync();
            var full = BuildPreviewRequest();
            var assignments = full.Assignments.Where(assignment => assignment.ItemId == itemId).ToArray();
            if (assignments.Length == 0) return true;
            // Only the new collections and seasons this item refers to are part of its save.
            var referenced = assignments
                .SelectMany(assignment => new[] { assignment.CollectionTarget?.DraftKey, assignment.SeasonTarget?.DraftKey })
                .Where(key => key is not null).ToHashSet(StringComparer.Ordinal);
            var request = new MediaOrganizationPreviewRequest
            {
                Assignments = assignments,
                DraftTargets = full.DraftTargets.Where(target => referenced.Contains(target.DraftKey)).ToArray(),
                Description = full.Description
            };
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            var preview = await bus.PreviewAsync(request);
            if (preview.Items.FirstOrDefault(item => item.ItemId == itemId) is { IsValid: false } invalid)
            {
                var message = OrganizationConflictText(invalid.ConflictMessage ?? invalid.ConflictKind.ToString());
                if (_drafts.TryGetValue(itemId, out var draft)) draft.Error = message;
                MetadataTabs.SelectedItem = MetadataBasicTab;
                ShowStatus(Text("Management_GroupingNotSaved", "Category and grouping were not saved"), message, InfoBarSeverity.Warning);
                UpdateManagementUi();
                return false;
            }
            var result = await bus.CommitAsync(new MediaOrganizationCommitRequest { PreviewToken = preview.PreviewToken, PreviewRequest = request });
            _management.ApplyReceipt([itemId], result);
            if (result.Conflicts.FirstOrDefault(conflict => conflict.ItemId == itemId) is { } conflict)
            {
                ShowStatus(Text("Management_GroupingNotSaved", "Category and grouping were not saved"),
                    OrganizationConflictText(conflict.ConflictMessage ?? conflict.ConflictKind.ToString()), InfoBarSeverity.Warning);
                UpdateManagementUi();
                return false;
            }
            _itemCache.GetValueOrDefault(itemId)?.ClearDraft();
            ShowStatus(Text("Management_ItemSaved", "Saved. You can undo this in History."), null, InfoBarSeverity.Success);
            try { await ReconcileAffectedMetadataAsync([itemId]); }
            catch (Exception error) { ShowStatus(Text("Management_RefreshAfterSave", "Changes were saved. Refresh to reload library data."), error.Message, InfoBarSeverity.Warning); }
            return true;
        }
        catch (Exception error)
        {
            ShowStatus(Text("MediaOrganization_CommitFailed", "Changes were not saved"), error.Message, InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            SetBusy(false);
            UpdateDraftStatus();
        }
    }
    private void ManagementEscape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ManagementWriteBusy) return;
        args.Handled = true;
        if (_reviewKind != ManagementReviewKind.None) ManagementReviewBack_Click(sender, null!);
        else if (IsFileEditing) ManagementFileClose_Click(sender, null!);
        else ManagementBack_Click(sender, null!);
    }
    private async void ManagementClearFilters_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || _selectionCts is not null || !await PersistManagementAsync()) return;
        _searchCts?.Cancel();
        _isUpdatingControls = true;
        try
        {
            SearchBox.Text = string.Empty;
            FamilyFilter.SelectedIndex = 0;
            RebuildCategoryFilter(null);
            SelectAllMatchingCheckBox.IsChecked = false;
        }
        finally { _isUpdatingControls = false; }
        _management.OnlySelected = false;
        _management.OnlyAttention = false;
        _restrictToRouteItems = false;
        await LoadPageAsync(true);
        await RefreshEditorAsync();
        UpdateManagementUi();
        DispatcherQueue.TryEnqueue(() => SearchBox.Focus(FocusState.Keyboard));
    }

    private int ActiveFlyoutFilterCount =>
        ((FamilyFilter.SelectedItem as OrganizationEnumOption<MediaLibraryItemKind?>)?.Value is null ? 0 : 1) +
        ((CategoryFilter.SelectedItem as OrganizationEnumOption<MediaLibraryCategory?>)?.Value is null ? 0 : 1);

    private bool HasActiveListFilters => ActiveFlyoutFilterCount > 0 || !string.IsNullOrWhiteSpace(SearchBox.Text) ||
        _management.OnlySelected || _management.OnlyAttention;

    private void UpdateFilterIndicator()
    {
        var count = ActiveFlyoutFilterCount;
        ManagementFilterBadge.Value = count;
        ManagementFilterBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(ManagementFilterButton, count > 0
            ? string.Format(Text("Management_ActiveFilters", "{0} filters applied"), count)
            : string.Empty);
    }

    private string DescribeManagementScope(int hidden)
    {
        // Zero counts are noise; the selection count stays so the footer is never empty.
        var separator = Text("MediaImport_SummarySeparator", " · ");
        var segments = new List<string> { string.Format(Text("Management_ScopeSelected", "{0} selected"), _selectedItemIds.Count) };
        if (hidden > 0) segments.Add(string.Format(Text("Management_ScopeHidden", "{0} outside this view"), hidden));
        return string.Join(separator, segments);
    }

    private void ManagementClearSelection_Click(object sender, RoutedEventArgs e)
    { _selectedItemIds.Clear(); RestoreVisibleSelection(); UpdateManagementUi(); ScheduleManagementSave(); }
    private void ManagementStopSelection_Click(object sender, RoutedEventArgs e) => _selectionCts?.Cancel();

    private void UpdateManagementUi()
    {
        if (!_managementReady || !_isViewInitialized || _updatingManagementUi || _detached) return;
        _updatingManagementUi = true;
        try
        {
            UpdatePreviewBanner();
            var visible = Items.Select(item => item.ItemId).ToHashSet();
            var hidden = _selectedItemIds.Count(id => !visible.Contains(id));
            ManagementBatchButton.Content = string.Format(Text("Management_BatchCount", "Organize {0} selected items"), _selectedItemIds.Count);
            ManagementBatchButton.IsEnabled = _selectedItemIds.Count > 0 && !ManagementWriteBusy && _selectionCts is null;
            ManagementClearSelectionButton.IsEnabled = _selectedItemIds.Count > 0 && !ManagementWriteBusy;
            ManagementConflictButton.IsEnabled = !ManagementWriteBusy;
            MetadataDirtyBadge.Visibility = ActiveItemHasChanges ? Visibility.Visible : Visibility.Collapsed;
            PreviewApplyButton.Content = string.Format(Text("Management_PreviewCount", "Preview {0} grouping changes"), _drafts.Count);
            ManagementConflictButton.Visibility = _metadataItemId is { } id && _management.MetadataDrafts.TryGetValue(id, out var draft) && draft.Conflicts.Count > 0
                || SelectedItems().Any(item => _drafts.TryGetValue(item.ItemId, out var organization) && (organization.Conflicts.Count > 0 || organization.Error is not null))
                ? Visibility.Visible : Visibility.Collapsed;
            var blocked = ManagementWriteBusy || _isLoading || _selectionCts is not null;
            InboxList.IsEnabled = !blocked;
            FamilyFilter.IsEnabled = CategoryFilter.IsEnabled = SearchBox.IsEnabled = !blocked;
            SelectAllMatchingCheckBox.IsEnabled = !blocked;
            ManagementBackButton.IsEnabled = ManagementCloseEditorButton.IsEnabled = !blocked;
            ManagementAddMediaButton.IsEnabled = !ManagementWriteBusy;
            MetadataStudiosTextBox.IsEnabled = !ManagementWriteBusy;
            foreach (var input in MetadataTextInputs().Values) input.IsReadOnly = ManagementWriteBusy;
            foreach (var input in MetadataNumberInputs().Values) input.IsEnabled = !ManagementWriteBusy;
            UpdateRowStates();
            UpdateChips();
            UpdateSelectionRow(hidden);
            UpdateFilterIndicator();
            UpdateHeader();
            UpdateAreaSwitch();
            UpdateManagementLayout();
            UpdateEditorChrome();
            UpdateFooter();
            UpdatePreviewFooter();
            UpdatePreviewPanels();
        }
        finally { _updatingManagementUi = false; }
    }

    private void UpdateManagementLayout()
    {
        var editor = _management.Area == MediaManagementArea.Files ? IsFileEditing : _management.View != MediaManagementView.List;
        ManagementListHost.Visibility = Visibility.Visible;
        OrganizationInboxPanel.Visibility = _management.Area == MediaManagementArea.Media ? Visibility.Visible : Visibility.Collapsed;
        ManagementCollectionsPanel.Visibility = _management.Area == MediaManagementArea.Collections ? Visibility.Visible : Visibility.Collapsed;
        ManagementFilesPanel.Visibility = _management.Area == MediaManagementArea.Files ? Visibility.Visible : Visibility.Collapsed;
        FileEditorTabs.Visibility = IsFileEditing ? Visibility.Visible : Visibility.Collapsed;
        MetadataStatePresenter.Visibility = IsFileEditing ? Visibility.Collapsed : Visibility.Visible;
        var reviewing = _reviewKind != ManagementReviewKind.None;
        // The add window's start and held-back panels also take the whole workspace.
        var full = reviewing || CurrentPreviewPanel() != PreviewPanel.None;
        OrganizationWorkspace.Breakpoint = RootLayout.Breakpoint;
        OrganizationWorkspace.ActiveView = full ? MediaWorkspaceView.Full : editor ? MediaWorkspaceView.Editor : MediaWorkspaceView.List;
        MetadataTabs.IsEnabled = !ManagementWriteBusy;
        ManagementFormLayout_Changed(this, EventArgs.Empty);
        ManagementReviewBack.IsEnabled = ManagementReviewApply.IsEnabled = !ManagementWriteBusy;
        ManagementReviewList.IsEnabled = !ManagementWriteBusy;
        ManagementReviewSearch.IsEnabled = !ManagementWriteBusy;
        ManagementReviewMore.IsEnabled = !ManagementWriteBusy;
        ManagementCollectionEditorSearch.IsEnabled = CollectionEditor.IsEnabled && !ManagementWriteBusy;
        ManagementCollectionEditorSearch.Visibility = CollectionEditor.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ManagementSeasonEditorSearch.Visibility = SeasonEditor.Visibility;
        ManagementSeasonEditorSearch.IsEnabled = (CollectionEditor.SelectedItem as OrganizationTargetOption)?.ExistingId is not null && !ManagementWriteBusy;
        var errors = SelectedItems().Where(item => _drafts.ContainsKey(item.ItemId)).Select(item => _drafts[item.ItemId])
            .Select(draft => draft.Error ?? (draft.Conflicts.Count > 0 ? Text("Management_GroupNeedsResolution", "Resolve grouping conflicts before applying.") : null)).Where(error => error is not null).Distinct().ToArray();
        ManagementGroupingValidation.IsOpen = errors.Length > 0;
        ManagementGroupingValidation.Message = string.Join(Environment.NewLine, errors);
    }

    private void ManagementSection_Changed(object? sender, EventArgs e)
    {
        if (!_managementReady) return;
        if (IsCollectionEditing && MetadataTabs.SelectedIndex == 2) _ = LoadMembersAsync();
        if (_management.View == MediaManagementView.Batch && MetadataTabs.SelectedIndex != 0)
        { MetadataTabs.SelectedIndex = 0; return; }
        _management.Section = MetadataTabs.SelectedIndex;
        UpdateManagementUi(); ScheduleManagementSave();
    }

    private void ManagementFormLayout_Changed(object? sender, EventArgs e)
    {
        if (MetadataTitleGrid is null) return;
        var single = MetadataTabs.IsCompact;
        ArrangeColumns(MetadataTitleGrid, single);
        ArrangeColumns(MetadataDateGrid, single);
        ManagementSeasonField.Visibility = SeasonEditor.Visibility;
        ArrangeColumns(ManagementGroupingNumbers, single);
    }

    private void ManagementSearchFieldHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = Math.Min(SearchBox.MaxWidth, Math.Max(0, e.NewSize.Width));
        if (SearchBox.Width != width) SearchBox.Width = width;
    }

    private async void ManagementSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_managementReady || _isUpdatingControls || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _searchCts?.Cancel();
        _loadCts?.Cancel();
        using var request = new CancellationTokenSource(); _searchCts = request;
        try
        {
            await Task.Delay(300, request.Token);
            if (!await PersistManagementAsync() || request.IsCancellationRequested) return;
            await LoadPageAsync(true);
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(_searchCts, request)) _searchCts = null; }
    }

    private async void ManagementResolveConflicts_Click(object sender, RoutedEventArgs e)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        if (_metadataItemId is { } id && _management.MetadataDrafts.TryGetValue(id, out var metadata) && metadata.Conflicts.Count > 0)
            await ResolveMetadataConflictsAsync(metadata);
        foreach (var item in SelectedItems())
        {
            if (!_drafts.TryGetValue(item.ItemId, out var draft) || draft.Conflicts.Count == 0 && draft.Error is null) continue;
            if (draft.Conflicts.Count == 0)
            {
                MetadataTabs.SelectedItem = MetadataBasicTab;
                ShowStatus(Text("Management_Conflict", "Needs review"), draft.Error, InfoBarSeverity.Warning);
                IndexNumberBox.StartBringIntoView(); IndexNumberBox.Focus(FocusState.Keyboard);
                continue;
            }
            using var scope = Services!.CreateScope();
            var latest = await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>().GetItemAsync(item.ItemId);
            if (latest is null) continue;
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = item.Name,
                Content = Text("Management_GroupConflict", "Library data changed. Keep your proposed grouping against the latest data, or use the library value?"),
                PrimaryButtonText = Text("Management_KeepLocal", "Keep my changes"), SecondaryButtonText = Text("Management_UseLatest", "Use library value"),
                CloseButtonText = Text("Metadata_Common_Cancel", "Cancel") };
            var answer = await dialog.ShowAsync();
            if (answer == ContentDialogResult.None) break;
            if (answer == ContentDialogResult.Secondary) _drafts.Remove(item.ItemId);
            else { draft.Conflicts.Clear(); draft.Error = null; draft.Baseline = latest; draft.ExpectedRevision = latest.Revision; draft.ExpectedEvidenceFingerprint = latest.EvidenceFingerprint; }
            item.RefreshSource(latest, CategoryName);
        }
        await RefreshEditorAsync(); await PersistManagementAsync();
    }

    private async Task ResolveMetadataConflictsAsync(ManagementMetadataDraft draft)
    {
        CaptureMetadataBuffer();
        foreach (var field in draft.Conflicts.ToArray())
        {
            var name = field.StartsWith("Lock_", StringComparison.Ordinal) ? field[5..] : field;
            var title = Enum.TryParse<MetadataField>(name, out var metadataField) ? MetadataFieldName(metadataField) : Text("Management_TypeChanged", "Media type changed");
            var latest = ManagementMetadataDraft.Snapshot(draft.Baseline).GetValueOrDefault(field, draft.Baseline.Kind.ToString());
            var content = string.Format(Text("Management_FieldConflict", "Your edit: {0}\nLibrary value: {1}"), draft.Values.GetValueOrDefault(field, ""), latest);
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = field == "Kind" ? null : Text("Management_KeepLocal", "Keep my changes"),
                SecondaryButtonText = Text("Management_UseLatest", "Use library value"), CloseButtonText = Text("Metadata_Common_Cancel", "Cancel") };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None) break;
            if (field == "Kind") { draft.Values = ManagementMetadataDraft.Snapshot(draft.Baseline); draft.Conflicts.Clear(); break; }
            draft.Resolve(field, result == ContentDialogResult.Primary);
        }
        if (_metadataEditor?.ItemId == draft.Baseline.ItemId)
        {
            _metadataEditor = draft.Baseline;
            RestoreMetadataBuffer(draft.Baseline);
        }
        UpdateManagementUi(); await PersistManagementAsync();
    }

    private void FocusMetadataError(Exception error)
    {
        FrameworkElement target = string.IsNullOrWhiteSpace(MetadataNameTextBox.Text) ? MetadataNameTextBox
            : error is FormatException ? MetadataExternalIdsTextBox : MetadataNumberInputs().Values.FirstOrDefault(input => !string.IsNullOrWhiteSpace(input.Text) && (!int.TryParse(input.Text, out var value) || value < 0)) ?? MetadataProductionYearNumberBox;
        if (target == MetadataExternalIdsTextBox) MetadataTabs.SelectedItem = MetadataExternalIdsTab;
        else MetadataTabs.SelectedItem = MetadataBasicTab;
        ManagementValidation.Message = error.Message;
        ManagementValidation.IsOpen = true;
        target.StartBringIntoView();
        if (target is Control control) control.Focus(FocusState.Keyboard);
        AutomationProperties.SetHelpText(target, error.Message);
    }

    private int? ReadManagementInteger(NumberBox input)
    {
        if (string.IsNullOrWhiteSpace(input.Text)) return null;
        if (int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) && value >= 0) return value;
        input.StartBringIntoView(); input.Focus(FocusState.Keyboard);
        throw new InvalidOperationException(Text("Management_NumberInvalid", "Enter a valid non-negative whole number. Incomplete input is retained in your draft."));
    }

    private bool ReadDraftNumbers(MediaOrganizationDraft draft)
    {
        foreach (var (field, raw) in draft.RawNumbers)
        {
            int? value = null;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed) || parsed < 0)
                { draft.Error = Text("Management_NumberInvalid", "Enter a valid non-negative whole number."); return false; }
                value = parsed;
            }
            if (field == "IndexNumber") draft.IndexNumber = value;
            else if (field == "ParentIndexNumber") draft.ParentIndexNumber = value;
            else if (field == "SeasonIndexNumber") draft.SeasonIndexNumber = value;
        }
        return true;
    }

    private async Task ReconcileAffectedMetadataAsync(IEnumerable<Guid> ids)
    {
        CaptureMetadataBuffer();
        using var scope = Services!.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        foreach (var id in ids.Distinct())
        {
            if (_management.MetadataDrafts.TryGetValue(id, out var draft) && await bus.GetItemEditorAsync(id) is { } latest)
            { draft.Reconcile(latest); if (!draft.HasChanges) _management.MetadataDrafts.Remove(id); }
            if (await organization.GetItemAsync(id) is { } source) RebaseOrganizationSource(source);
        }
        if (_metadataItemId is not null) { _metadataEditor = null; await RefreshMetadataEditorAsync(SelectedItems()); }
        await PersistManagementAsync();
    }

    private static ScrollViewer? FindManagementScroll(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindManagementScroll(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
    private void RememberEditorPosition()
    {
        if (_management.ActiveItemId is { } id && MetadataTabs.CurrentScrollViewer is { } viewer)
            _management.EditorOffsets[id] = viewer.VerticalOffset;
    }
    private void RestoreListPosition() => DispatcherQueue.TryEnqueue(() => FindManagementScroll(InboxList)?.ChangeView(null, _management.ListOffset, null, true));
    private void RestoreEditorPosition() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_management.ActiveItemId is { } id)
            MetadataTabs.CurrentScrollViewer?.ChangeView(null, _management.EditorOffsets.GetValueOrDefault(id), null, true);
    });
}

