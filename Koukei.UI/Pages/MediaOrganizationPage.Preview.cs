using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Pages;

/// <summary>
/// Media management over the add window's preview library: the same views and edits, plus a banner that says
/// nothing has been written yet, the add window's sources and progress, and adding the result or throwing it away.
/// Items that still need attention are not added; they stay in the preview.
/// </summary>
public sealed partial class MediaOrganizationPage
{
    private MediaPreviewSession? Preview => _route.Preview;

    private IServiceProvider? Services => Preview?.Library.Services ?? App.Services;

    private bool _previewCommitting;
    private bool _previewActivitySubscribed;
    private CancellationTokenSource? _previewCommitCts;
    private MediaPreviewCommitResult? _previewResult;

    /// <summary>Preview items needing attention: grouping conflicts, and episodes or tracks still waiting for their series or album.</summary>
    private IReadOnlyCollection<Guid>? _previewAttentionIds;

    private async Task<IReadOnlyCollection<Guid>> ReadPreviewAttentionAsync(IMediaOrganizationBus bus, CancellationToken cancellationToken = default)
    {
        var ids = new HashSet<Guid>();
        string? cursor = null;
        do {
            var conflicts = await bus.SearchInboxAsync(new MediaOrganizationQuery {
                IssueKinds = AttentionIssues.Where(i => i != MediaOrganizationIssueKind.UnconfirmedCategory).ToArray(), IncludeResolved = true, IncludeAllPlayable = true, Take = 256, Cursor = cursor
            }, cancellationToken);
            ids.UnionWith(conflicts.Items.Select(item => item.ItemId));
            cursor = conflicts.NextCursor;
        } while (cursor is not null);
        if (Preview?.Library.IncompleteItemIds is { Count: > 0 } incomplete) {
            cursor = null;
            do {
                var waiting = await bus.SearchInboxAsync(new MediaOrganizationQuery {
                    ItemIds = incomplete, Categories = [MediaLibraryCategory.OtherVideo, MediaLibraryCategory.OtherAudio],
                    IncludeResolved = true, IncludeAllPlayable = true, Take = 256, Cursor = cursor
                }, cancellationToken);
                ids.UnionWith(waiting.Items.Select(item => item.ItemId));
                cursor = waiting.NextCursor;
            } while (cursor is not null);
        }
        _previewAttentionIds = ids.Count == 0 ? [Guid.Empty] : ids.ToArray();
        return _previewAttentionIds;
    }

    /// <summary>Why a preview item still needs information before it is added, or null.</summary>
    private string? PreviewReason(MediaOrganizationItemViewModel item) =>
        Preview?.Library.MissingInformation(item.ItemId, item.Source.Category, Text);

    private string? PreviewCategoryLabel(MediaOrganizationInboxItem item) =>
        Preview?.Library.IntendedCategory(item.ItemId) is { } category && item.Category is MediaLibraryCategory.OtherVideo or MediaLibraryCategory.OtherAudio
            ? CategoryName(category) : null;

    /// <summary>Where a grouped preview item goes when added: into a new series or album, or one already in the library.</summary>
    private string? PreviewCollectionLabel(MediaOrganizationInboxItem item) =>
        Preview is not { } preview || item.CollectionId is not { } collectionId || string.IsNullOrWhiteSpace(item.CollectionName)
            ? null
            : string.Format(CultureInfo.CurrentCulture, preview.Library.IsExistingCollection(collectionId)
                ? Text("Preview_CollectionExistingFormat", "{0} (joins existing)")
                : Text("Preview_CollectionNewFormat", "{0} (new)"), item.CollectionName);

    /// <summary>The same for a collection row in the 集合 view.</summary>
    private string? PreviewCollectionTag(Guid collectionId) =>
        Preview is not { } preview ? null
            : preview.Library.IsExistingCollection(collectionId) ? Text("Preview_CollectionExisting", "Joins existing")
            : Text("Preview_CollectionNew", "New");

    /// <summary>What adding would add now: checked items, or everything, without the items that need attention.</summary>
    private (IReadOnlyList<Guid> Ids, int Attention, bool Selection) PreviewScope()
    {
        if (Preview is not { } preview) return ([], 0, false);
        var attention = (_previewAttentionIds ?? []).ToHashSet();
        var items = preview.Library.ItemIds;
        var selection = _selectedItemIds.Count > 0;
        var candidates = selection ? items.Where(_selectedItemIds.Contains) : items;
        return (candidates.Where(id => !attention.Contains(id)).ToArray(), items.Count(attention.Contains), selection);
    }

    private void UpdatePreviewBanner()
    {
        if (Preview is not { } preview)
        {
            PreviewBanner.Visibility = PreviewSourcesButton.Visibility = PreviewStopButton.Visibility = PreviewFooterCommitButton.Visibility = Visibility.Collapsed;
            return;
        }
        if (!_previewActivitySubscribed)
        {
            _previewActivitySubscribed = true;
            preview.ActivityChanged += (_, _) => DispatcherQueue.TryEnqueue(() => { if (!_detached) UpdateManagementUi(); });
            OnPreviewAttached(preview);
        }

        // The header is media management's (添加媒体…, 历史与撤销) with the add's sources beside them.
        PreviewBanner.Visibility = Visibility.Visible;
        PreviewSourcesButton.Visibility = Visibility.Visible;
        PreviewSourcesLabel.Text = string.Format(CultureInfo.CurrentCulture, Text("Preview_SourcesFormat", "Sources · {0}"), preview.Sources().Count);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PreviewSourcesButton, PreviewSourcesLabel.Text);

        var activity = preview.Activity;
        var analyzing = activity?.Kind == MediaPreviewActivityKind.Analyzing;
        var adding = activity?.Kind == MediaPreviewActivityKind.Adding || _previewCommitting;
        var (ready, attention, selection) = PreviewScope();
        var pending = selection ? 0 : preview.Library.PendingVersionCount;
        var count = ready.Count + pending;
        var empty = preview.Library.Count == 0 && preview.Library.PendingVersionCount == 0 && !analyzing;
        var onlyAttention = !empty && count == 0 && !selection && !analyzing && !adding;

        PreviewBannerTitle.Text = empty
            ? Text("Preview_DoneTitle", "Everything has been added to the library")
            : Text("Preview_Title", "Preview · Nothing has been written to the library yet");
        var lines = new List<string>();
        if (_previewResult is { AddedItemIds.Count: > 0 } result && !adding)
            lines.Add(string.Format(CultureInfo.CurrentCulture, Text("Preview_CommittedFormat", "Added {0} items to the library"), result.AddedItemIds.Count));
        if (empty) lines.Add(Text("Preview_DoneDetail", "You can close this window, or add more sources."));
        else if (onlyAttention)
            lines.Add(string.Format(CultureInfo.CurrentCulture, Text("Preview_AttentionLeftFormat", "The {0} items that need attention stay in the preview; add them once they are fixed."), attention));
        else if (attention > 0)
            lines.Add(string.Format(CultureInfo.CurrentCulture, Text("Preview_AttentionStaysFormat", "{0} items need attention and stay in the preview"), attention));
        else lines.Add(Text("Preview_Detail", "Organize the analysed media here first. Adding writes it to the library; discarding leaves the library unchanged."));
        if (preview.UnreadableCount() is > 0 and var unreadable)
            lines.Add(string.Format(CultureInfo.CurrentCulture, Text("Preview_HeldBackFormat", "{0} files could not be read; they are in Files"), unreadable));
        PreviewBannerDetail.Text = string.Join(Environment.NewLine, lines);
        // A narrow window keeps only the banner's title and its command, as in the design.
        PreviewBannerDetail.Visibility = IsCompactLayout ? Visibility.Collapsed : Visibility.Visible;
        PreviewBannerGlyph.Glyph = empty || _previewResult is not null && !adding ? "" : "";

        var busy = adding || ManagementWriteBusy || _selectionCts is not null;
        PreviewCommitButton.Content = analyzing
            ? Text("Preview_CommitAfterAnalysis", "Add after analysis")
            : selection
                ? string.Format(CultureInfo.CurrentCulture, Text("Preview_CommitSelectedFormat", "Add {0} selected"), count)
                : string.Format(CultureInfo.CurrentCulture, Text("Preview_CommitAllFormat", "Add {0} to the library"), count);
        PreviewCommitButton.IsEnabled = !busy && !analyzing && count > 0;
        PreviewCommitButton.Visibility = empty || onlyAttention ? Visibility.Collapsed : Visibility.Visible;
        PreviewFinishButton.Visibility = empty || onlyAttention ? Visibility.Visible : Visibility.Collapsed;
        PreviewDiscardButton.Visibility = empty || IsCompactLayout ? Visibility.Collapsed : Visibility.Visible;
        PreviewDiscardButton.IsEnabled = !busy && !analyzing;
        PreviewUndoAddButton.Visibility = PreviewViewAddedButton.Visibility =
            _previewResult is { AddedItemIds.Count: > 0 } && !adding ? Visibility.Visible : Visibility.Collapsed;
        PreviewUndoAddButton.IsEnabled = PreviewViewAddedButton.IsEnabled = !busy && !analyzing;
        PreviewHeldBackButton.Visibility = preview.UnreadableCount() > 0 && !analyzing && _management.Area != MediaManagementArea.Files
            ? Visibility.Visible : Visibility.Collapsed;

        PreviewProgress.Visibility = activity is not null ? Visibility.Visible : Visibility.Collapsed;
        PreviewProgress.IsIndeterminate = activity is { Value: null };
        if (activity is { Value: { } value })
        {
            PreviewProgress.Maximum = activity.Maximum;
            PreviewProgress.Value = value;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PreviewProgress, activity?.Headline ?? string.Empty);
    }

    /// <summary>The footer in the preview: what adding covers, and stopping work in progress.</summary>
    private void UpdatePreviewFooter()
    {
        if (Preview is not { } preview) return;
        var activity = preview.Activity;
        PreviewStopButton.Visibility = activity is not null ? Visibility.Visible : Visibility.Collapsed;
        PreviewStopButton.Content = activity?.Kind == MediaPreviewActivityKind.Adding
            ? Text("Preview_StopAdding", "Stop adding")
            : Text("Preview_StopAnalysis", "Stop analysis");
        // Organizing checked items is the secondary command here; adding them is the primary one.
        ManagementBatchButton.Style = null;
        var editing = _management.View != MediaManagementView.List || IsFileEditing;
        var (ready, attention, selection) = PreviewScope();
        var count = ready.Count + (selection ? 0 : preview.Library.PendingVersionCount);
        PreviewFooterCommitButton.Visibility = activity is null && !editing && count > 0 && _management.Area == MediaManagementArea.Media
            ? Visibility.Visible : Visibility.Collapsed;
        PreviewFooterCommitButton.Content = selection
            ? string.Format(CultureInfo.CurrentCulture, Text("Preview_CommitSelectedToLibraryFormat", "Add {0} selected to the library"), count)
            : string.Format(CultureInfo.CurrentCulture, Text("Preview_CommitAllFormat", "Add {0} to the library"), count);
        PreviewFooterCommitButton.IsEnabled = PreviewCommitButton.IsEnabled;

        if (activity is not null)
            ManagementScopeText.Text = IsCompactLayout ? string.Empty : activity.Kind == MediaPreviewActivityKind.Adding
                ? Text("Preview_ScopeAdding", "You can stop at any time; what is added is kept.")
                : Text("Preview_ScopeAnalyzing", "Analysis only reads files and writes nothing to the library; items that have appeared can be organized now.");
        else if (!editing && _management.Area == MediaManagementArea.Media && !IsCompactLayout)
            ManagementScopeText.Text = selection
                ? string.Format(CultureInfo.CurrentCulture, Text("Preview_ScopeSelectedFormat", "{0} selected, {1} of them can be added"), _selectedItemIds.Count, ready.Count)
                : attention > 0
                    ? string.Format(CultureInfo.CurrentCulture, Text("Preview_ScopeListFormat", "Preview library · {0} media items, {1} need attention (they stay in the preview)"),
                        preview.Library.Count, attention)
                    : string.Format(CultureInfo.CurrentCulture, Text("Preview_ScopeListAllReadyFormat", "Preview library · {0} media items, all ready to add"), preview.Library.Count);
    }

    private async void PreviewCommit_Click(object sender, RoutedEventArgs e)
    {
        if (Preview is not { } preview || _previewCommitting || preview.Activity is not null) return;
        // Edits still open in the editor are applied or dropped first, as when leaving an item.
        if (!await ConfirmNavigationAsync()) return;
        var (ids, _, selection) = PreviewScope();
        if (ids.Count == 0 && (selection || preview.Library.PendingVersionCount == 0)) return;
        _previewCommitting = true;
        _previewCommitCts = new CancellationTokenSource();
        UpdateManagementUi();
        try
        {
            var result = await preview.CommitAsync(ids, !selection, null, _previewCommitCts.Token);
            if (result is null) return;
            _selectedItemIds.Clear();
            _previewResult = result;
            // Added items leave the preview, so whatever was open returns to the list.
            _management.View = MediaManagementView.List;
            _management.ActiveFileId = null;
            if (result.FailedPreviewIds.Count > 0 || result.Warnings.Count > 0)
                ShowStatus(string.Format(CultureInfo.CurrentCulture, Text("Preview_CommitFailedFormat", "{0} could not be added and stay here"), result.FailedPreviewIds.Count),
                    result.Warnings.FirstOrDefault(), InfoBarSeverity.Warning);
            else if (result.Canceled)
                ShowStatus(Text("Preview_CommitStopped", "Adding stopped; what was added is kept"), null, InfoBarSeverity.Informational);
            await preview.Library.SyncItemsAsync();
            await LoadPageAsync(true);
        }
        catch (Exception error)
        {
            ShowStatus(Text("Preview_CommitFailed", "Could not add to the library"), error.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _previewCommitting = false;
            _previewCommitCts.Dispose();
            _previewCommitCts = null;
            UpdateManagementUi();
        }
    }

    private void PreviewStop_Click(object sender, RoutedEventArgs e)
    {
        if (Preview is not { } preview) return;
        if (preview.Activity?.Kind == MediaPreviewActivityKind.Adding) _previewCommitCts?.Cancel();
        else preview.StopAnalysis();
    }

    private async void PreviewUndoAdd_Click(object sender, RoutedEventArgs e)
    {
        if (Preview is not { } preview || _previewResult is not { } result || ManagementWriteBusy) return;
        SetBusy(true);
        try
        {
            var restored = await preview.UndoAddAsync(result.AddedItemIds);
            _previewResult = null;
            ShowStatus(string.Format(CultureInfo.CurrentCulture, Text("Preview_UndoneFormat", "{0} items are back in the preview"), restored), null, InfoBarSeverity.Success);
            await LoadPageAsync(true);
        }
        catch (Exception error)
        {
            ShowStatus(Text("Preview_UndoFailed", "The add could not be undone"), error.Message, InfoBarSeverity.Error);
        }
        finally { SetBusy(false); UpdateManagementUi(); }
    }

    private void PreviewViewAdded_Click(object sender, RoutedEventArgs e)
    {
        if (_previewResult is { AddedItemIds.Count: > 0 } result) Preview?.ShowInLibrary(result.AddedItemIds);
    }

    /// <summary>Files that could not be read are in the 文件 view under 需处理, as in media management.</summary>
    private async void PreviewHeldBack_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || !await ConfirmLeaveAsync() || !await PersistManagementAsync()) return;
        _management.Area = MediaManagementArea.Files;
        _management.View = MediaManagementView.List;
        _management.ActiveFileId = null;
        _management.FileFilter = ManagementFileFilter.Attention;
        _isUpdatingControls = true;
        ManagementAreaSwitch.SelectedItem = AreaItem(_management.Area);
        _isUpdatingControls = false;
        UpdateManagementUi();
        await LoadFilesAsync(true);
        ScheduleManagementSave();
    }

    private async void PreviewDiscard_Click(object sender, RoutedEventArgs e)
    {
        if (Preview is not { } preview || _previewCommitting) return;
        await preview.DiscardAsync();
    }

    private void PreviewFinish_Click(object sender, RoutedEventArgs e) => Preview?.Finish();

    /// <summary>The 来源 menu: each source with what can be done to it, and adding more.</summary>
    private void PreviewSourcesMenu_Opening(object sender, object e)
    {
        if (Preview is not { } preview) return;
        PreviewSourcesMenu.Items.Clear();
        foreach (var source in preview.Sources())
        {
            var label = source.Name + Text("MediaImport_SummarySeparator", " · ") + source.Status;
            if (source.CanExpand || source.CanRetry)
            {
                var sub = new MenuFlyoutSubItem { Text = label, Icon = new FontIcon { Glyph = source.IsFolder ? "" : "" } };
                ToolTipService.SetToolTip(sub, source.Path);
                if (source.CanExpand)
                {
                    var expand = new MenuFlyoutItem { Text = Text("Preview_SourceExpand", "Scan subfolders too") };
                    expand.Click += async (_, _) => await preview.ExpandSourceAsync(source);
                    sub.Items.Add(expand);
                }
                if (source.CanRetry)
                {
                    var retry = new MenuFlyoutItem { Text = Text("Preview_SourceRetry", "Analyse again") };
                    retry.Click += async (_, _) => await preview.RetrySourceAsync(source);
                    sub.Items.Add(retry);
                }
                PreviewSourcesMenu.Items.Add(sub);
            }
            else
            {
                var item = new MenuFlyoutItem { Text = label, IsEnabled = false, Icon = new FontIcon { Glyph = source.IsFolder ? "" : "" } };
                ToolTipService.SetToolTip(item, source.Path);
                PreviewSourcesMenu.Items.Add(item);
            }
        }
        foreach (var operation in preview.Library.PendingOperations) {
            var action = Text(operation.DuplicateResolution == MediaImportDuplicateResolution.UseExisting ? "Preview_ReuseOperation" : "Preview_VersionOperation", "Pending library operation");
            var row = new MenuFlyoutItem { Text = action + " · " + operation.Title, IsEnabled = false };
            ToolTipService.SetToolTip(row, operation.File.Path);
            PreviewSourcesMenu.Items.Add(row);
        }
        if (PreviewSourcesMenu.Items.Count > 0) PreviewSourcesMenu.Items.Add(new MenuFlyoutSeparator());
        var busy = preview.Activity is not null;
        var files = new MenuFlyoutItem { Text = Text("Preview_AddFiles", "Add files…"), Icon = new FontIcon { Glyph = "" }, IsEnabled = !busy };
        files.Click += async (_, _) => await preview.AddSourcesAsync(false);
        var folder = new MenuFlyoutItem { Text = Text("Preview_AddFolder", "Add folder…"), Icon = new FontIcon { Glyph = "" }, IsEnabled = !busy };
        folder.Click += async (_, _) => await preview.AddSourcesAsync(true);
        PreviewSourcesMenu.Items.Add(files);
        PreviewSourcesMenu.Items.Add(folder);
        PreviewSourcesMenu.Items.Add(new MenuFlyoutItem
        {
            Text = Text("Preview_SourcesDropHint", "You can also drop files or folders here; they are analysed straight away."), IsEnabled = false
        });
        _ = AddSavedDraftsAsync(preview);
    }

    /// <summary>Unfinished adds for other entries, at the end of the 来源 menu; opening one closes this add first.</summary>
    private async Task AddSavedDraftsAsync(MediaPreviewSession preview)
    {
        IReadOnlyList<MediaPreviewDraft> drafts;
        try { drafts = await preview.SavedDraftsAsync(); }
        catch (Exception error) { ShowStatus(Text("Preview_SavedDraftsFailed", "Saved adds could not be read"), error.Message, InfoBarSeverity.Warning); return; }
        if (drafts.Count == 0 || _detached) return;
        var sub = new MenuFlyoutSubItem { Text = Text("Preview_SavedDrafts", "Other unfinished adds"), Icon = new FontIcon { Glyph = "" } };
        foreach (var draft in drafts)
        {
            var item = new MenuFlyoutItem { Text = draft.Title };
            item.Click += (_, _) => draft.Open();
            sub.Items.Add(item);
        }
        PreviewSourcesMenu.Items.Add(new MenuFlyoutSeparator());
        PreviewSourcesMenu.Items.Add(sub);
    }

    /// <summary>The add window wrote more items to the preview; show them.</summary>
    internal async Task ReloadPreviewAsync()
    {
        if (!_hasLoaded || ManagementWriteBusy || _previewCommitting) return;
        if (Preview is { } preview) await preview.Library.SyncItemsAsync();
        await LoadPageAsync(true);
        UpdateManagementUi();
    }
}
