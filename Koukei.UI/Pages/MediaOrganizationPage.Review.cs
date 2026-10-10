using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Pages;

public sealed partial class MediaOrganizationPage
{
    private enum ManagementReviewKind { None, Grouping, Suggestions, History, Undo, Results }
    private ManagementReviewKind _reviewKind;
    private MediaManagementView _beforeReviewView;
    private List<ManagementReviewRow> _reviewRows = [];
    private MediaOrganizationPreviewRequest? _reviewRequest;
    private MediaOrganizationPreviewResult? _reviewPreview;
    private MediaOrganizationUndoPreview? _reviewUndo;
    private string? _reviewFingerprint;
    private Dictionary<Guid, MediaOrganizationSuggestion> _reviewSuggestions = [];
    private string? _historyCursor;
    private CancellationTokenSource? _historyCts;
    public ObservableCollection<ManagementReviewRow> ManagementReviewRows { get; } = [];

    private void ShowManagementReview(ManagementReviewKind kind, string title, IEnumerable<ManagementReviewRow> rows, string? action = null)
    {
        if (_reviewKind == ManagementReviewKind.None) _beforeReviewView = _management.View;
        _reviewKind = kind;
        _management.View = kind == ManagementReviewKind.History ? MediaManagementView.History : kind == ManagementReviewKind.Results ? MediaManagementView.Results : MediaManagementView.Preview;
        _reviewRows = rows.ToList();
        Koukei.UI.Controls.InfoBarFeedback.Clear(StatusInfoBar);
        ManagementReviewTitle.Text = title;
        ManagementReviewSearch.Text = string.Empty;
        ManagementReviewApply.Content = action ?? string.Empty;
        ManagementReviewApply.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        ManagementReviewApply.IsEnabled = action is not null;
        ManagementReviewMore.Visibility = kind == ManagementReviewKind.History && _historyCursor is not null ? Visibility.Visible : Visibility.Collapsed;
        FilterManagementReview(); UpdateManagementUi();
        DispatcherQueue.TryEnqueue(() => ManagementReviewBack.Focus(FocusState.Keyboard));
    }

    private void FilterManagementReview()
    {
        if (ManagementReviewSearch is null) return;
        var search = ManagementReviewSearch.Text.Trim();
        ManagementReviewRows.Clear();
        foreach (var row in _reviewRows.Where(row => search.Length == 0 || (row.Title + row.Before + row.After + row.Detail).Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            ManagementReviewRows.Add(row);
        ManagementReviewCount.Text = string.Format(Text("Management_ReviewCount", "Showing {0} of {1}. Search does not change the apply scope."), ManagementReviewRows.Count, _reviewRows.Count);
    }

    private void ManagementReviewSearch_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e) => FilterManagementReview();

    private void ManagementReviewBack_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy) return;
        _reviewKind = ManagementReviewKind.None; _management.View = _beforeReviewView;
        _reviewRequest = null; _reviewPreview = null; _reviewUndo = null;
        UpdateManagementUi(); RestoreEditorPosition(); ScheduleManagementSave();
        DispatcherQueue.TryEnqueue(() => (_management.View == MediaManagementView.List ? (Control)InboxList : ManagementBackButton).Focus(FocusState.Keyboard));
    }

    private async Task RefreshGroupingBaselinesAsync()
    {
        using var scope = Services!.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        foreach (var batch in _drafts.Keys.ToArray().Chunk(PageSize))
        {
            var page = await bus.SearchInboxAsync(new() { ItemIds = batch, IncludeResolved = true, IncludeAllPlayable = true, Take = PageSize });
            foreach (var item in page.Items)
            {
                if (_drafts.TryGetValue(item.ItemId, out var draft)) draft.Rebase(item);
                if (_itemCache.TryGetValue(item.ItemId, out var cached)) cached.RefreshSource(item, CategoryName);
                else _itemCache[item.ItemId] = new(item, CategoryName);
            }
        }
    }

    private async Task OpenGroupingReviewAsync()
    {
        if (Services is null || ManagementWriteBusy || _selectionCts is not null || !await PersistManagementAsync()) return;
        SetBusy(true);
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            await RefreshGroupingBaselinesAsync();
            var request = BuildPreviewRequest();
            if (request.Assignments.Count == 0) return;
            using var scope = Services.CreateScope();
            var preview = await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>().PreviewAsync(request);
            foreach (var item in preview.Items.Where(item => item.IsValid))
                if (_drafts.TryGetValue(item.ItemId, out var draft)) draft.Error = null;
            _reviewRequest = request; _reviewPreview = preview; _reviewFingerprint = JsonSerializer.Serialize(request);
            ShowManagementReview(ManagementReviewKind.Grouping,
                string.Format(Text("MediaOrganization_PreviewSummary", "{0} ready · {1} conflicts"), preview.ValidCount, preview.ConflictCount),
                preview.Items.Select(ReviewRow), preview.ValidCount > 0 ? string.Format(Text("Management_ApplyCount", "Apply {0} valid changes"), preview.ValidCount) : null);
            await PersistManagementAsync();
        }
        catch (Exception error) { ShowStatus(Text("MediaOrganization_CommitFailed", "Changes could not be prepared"), error.Message, InfoBarSeverity.Error); }
        finally { SetBusy(false); }
    }

    private ManagementReviewRow ReviewRow(MediaOrganizationPreviewItem item) => new()
    {
        Id = item.ItemId,
        Title = _itemCache.GetValueOrDefault(item.ItemId)?.Name ?? _drafts.GetValueOrDefault(item.ItemId)?.Baseline?.Name ?? item.ItemId.ToString(),
        Before = string.Format(Text("Management_Before", "Before: {0}"), DescribeReviewValues(item.CurrentCategory, item.CurrentCollectionName, item.CurrentSeasonName, item.CurrentIndexNumber, item.CurrentParentIndexNumber)),
        After = string.Format(Text("Management_After", "After: {0}"), DescribeReviewValues(item.TargetCategory, item.TargetCollectionName, item.TargetSeasonName, item.TargetIndexNumber, item.TargetParentIndexNumber)),
        Detail = item.IsValid ? string.Join(" · ", item.Changes) : OrganizationConflictText(
            _drafts.GetValueOrDefault(item.ItemId)?.Error ?? item.ConflictMessage ?? item.ConflictKind.ToString()),
        Status = item.IsValid ? Text("Management_Ready", "Ready") : Text("Management_Conflict", "Needs review"),
        IsAttention = !item.IsValid
    };

    private string OrganizationConflictText(string message) => message == "organization.undo.related-types"
        ? Text("MediaOrganization_UndoRelatedTypes", "Undo the related works together to restore compatible media types.")
        : message;

    private string DescribeReviewValues(MediaLibraryCategory category, string? collection, string? season, int? index, int? parent) =>
        string.Join(" · ", new[] { CategoryName(category), collection, season,
            index is null ? null : MetadataFieldName(MetadataField.IndexNumber) + " " + index,
            parent is null ? null : MetadataFieldName(MetadataField.ParentIndexNumber) + " " + parent }.Where(value => !string.IsNullOrWhiteSpace(value)));

    private async void ManagementReviewApply_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || Services is null) return;
        if (_reviewKind == ManagementReviewKind.Suggestions)
        {
            foreach (var (id, suggestion) in _reviewSuggestions)
                if (_itemCache.TryGetValue(id, out var item)) ApplyLocalSuggestion(item, suggestion);
            ManagementReviewBack_Click(sender, e); await RefreshEditorAsync(); await PersistManagementAsync(); return;
        }
        var request = _reviewRequest; var preview = _reviewPreview; var undo = _reviewUndo;
        if (_reviewKind == ManagementReviewKind.Grouping && (request is null || preview is null || _reviewFingerprint != JsonSerializer.Serialize(BuildPreviewRequest())))
        {
            ManagementReviewApply.IsEnabled = false;
            ShowStatus(Text("Management_StalePreview", "Drafts changed. Return and preview again."), null, InfoBarSeverity.Warning); return;
        }
        if (_reviewKind != ManagementReviewKind.Grouping && _reviewKind != ManagementReviewKind.Undo) return;
        SetBusy(true);
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            var ids = undo?.RevertibleItemIds.ToArray() ?? request!.Assignments.Select(item => item.ItemId).ToArray();
            var result = undo is not null
                ? await bus.UndoAsync(new MediaOrganizationUndoRequest { PreviewToken = undo.PreviewToken, OperationId = undo.OperationId, ItemIds = undo.SelectedItemIds, Description = Text("MediaOrganization_UndoDescription", "Undo media organization") })
                : await bus.CommitAsync(new MediaOrganizationCommitRequest { PreviewToken = preview!.PreviewToken, PreviewRequest = request! });
            if (undo is null) _management.ApplyReceipt(ids, result);
            // Persist receipts before any optional follow-up read can fail.
            await PersistManagementAsync();
            var conflicts = result.Conflicts.ToDictionary(item => item.ItemId);
            var rows = ids.Union(conflicts.Keys).Select(id => conflicts.TryGetValue(id, out var failed) ? ReviewRow(failed) : new ManagementReviewRow
            { Id = id, Title = _itemCache.GetValueOrDefault(id)?.Name ?? id.ToString(), Status = Text("Management_Saved", "Saved"), Detail = Text("Management_OperationSucceeded", "Applied successfully") }).ToArray();
            ShowManagementReview(ManagementReviewKind.Results, string.Format(Text("Management_ResultCount", "{0} succeeded · {1} unfinished"), result.CommittedCount, result.ExcludedCount), rows);
            try { await ReconcileAffectedMetadataAsync(ids); await LoadPageAsync(true); }
            catch (Exception error) { ShowStatus(Text("Management_RefreshAfterSave", "Changes were saved. Refresh to reload library data."), error.Message, InfoBarSeverity.Warning); }
        }
        catch (Exception error) { ShowStatus(Text("MediaOrganization_CommitFailed", "Changes were not saved"), error.Message, InfoBarSeverity.Error); }
        finally { SetBusy(false); }
    }

    private async void ManagementReviewItem_Click(object sender, RoutedEventArgs e)
    {
        if (ManagementWriteBusy || sender is not FrameworkElement { DataContext: ManagementReviewRow row }) return;
        if (row.IsStructure) return;
        if (_reviewKind == ManagementReviewKind.History) { await OpenUndoReviewAsync(row.Id); return; }
        ManagementReviewBack_Click(sender, e);
        if (!await ConfirmLeaveAsync()) return;
        _management.Open(row.Id); await RefreshEditorAsync(); MetadataTabs.SelectedItem = MetadataBasicTab; UpdateManagementUi();
        CategoryEditor.Focus(FocusState.Keyboard);
    }

    private async Task OpenHistoryAsync(bool more = false)
    {
        if (more && _historyCursor is null) return;
        if (ManagementWriteBusy || Services is null || !await PersistManagementAsync()) return;
        if (!more) { _historyCursor = null; ManagementReviewMore.Visibility = Visibility.Collapsed; }
        using var cancellation = _historyCts = new CancellationTokenSource();
        var token = cancellation.Token;
        SetBusy(true);
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            using var scope = Services.CreateScope();
            var history = await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>().GetHistoryAsync(new() { Cursor = more ? _historyCursor : null, Take = 50 }, token);
            token.ThrowIfCancellationRequested();
            if (!IsLoaded) return;
            _historyCursor = history.NextCursor;
            var rows = history.Items.Select(item => new ManagementReviewRow { Id = item.Id, IsStructure = item.Kind == MediaOrganizationOperationKind.Undo,
                StatusGlyph = item.Kind == MediaOrganizationOperationKind.Undo ? "" : "",
                Title = item.DateCreated.ToString("g", CultureInfo.CurrentCulture), Detail = item.Description ?? string.Empty,
                Status = string.Format(Text("Management_ResultCount", "{0} succeeded · {1} unfinished"), item.AppliedCount, item.ExcludedCount) });
            ShowManagementReview(ManagementReviewKind.History, Text("Management_HistoryScope", "Grouping history · information edits are not included"), more ? _reviewRows.Concat(rows).ToArray() : rows);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { ShowStatus(Text("MediaOrganization_UndoFailed", "History could not be loaded"), error.Message, InfoBarSeverity.Error); }
        finally { if (ReferenceEquals(_historyCts, cancellation)) _historyCts = null; SetBusy(false); }
    }
    private async void ManagementReviewMore_Click(object sender, RoutedEventArgs e) => await OpenHistoryAsync(true);

    private async Task OpenUndoReviewAsync(Guid operationId)
    {
        SetBusy(true);
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            using var scope = Services!.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            var preview = await bus.PreviewUndoAsync(operationId);
            var rows = new List<ManagementReviewRow>();
            foreach (var ids in preview.RevertibleItemIds.Chunk(PageSize))
            {
                var page = await bus.SearchInboxAsync(new() { ItemIds = ids, IncludeAllPlayable = true, IncludeResolved = true, Take = PageSize });
                foreach (var item in page.Items) { _itemCache[item.ItemId] = new(item, CategoryName); rows.Add(new() { Id = item.ItemId, Title = item.Name, Status = Text("Management_CanRestore", "Can restore"), StatusGlyph = "" }); }
            }
            rows.AddRange(preview.Conflicts.Select(ReviewRow));
            var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            foreach (var id in preview.DeletableStructureIds.Union(preview.RetainedStructureIds))
            {
                var collection = await collections.GetAsync(id);
                rows.Add(new() { Id = id, IsStructure = true, Title = collection?.Name ?? id.ToString(), StatusGlyph = "",
                    Status = preview.DeletableStructureIds.Contains(id) ? Text("Management_RemoveStructure", "Remove the structure created by this operation") : Text("Management_KeepStructure", "Keep this structure because it is still in use") });
            }
            _reviewUndo = preview;
            ShowManagementReview(ManagementReviewKind.Undo, Text("MediaOrganization_UndoTitle", "Undo organization operation"), rows,
                preview.RevertibleItemIds.Count > 0 ? string.Format(Text("Management_RestoreCount", "Restore {0} items"), preview.RevertibleItemIds.Count) : null);
        }
        catch (Exception error) { ShowStatus(Text("MediaOrganization_UndoFailed", "Undo could not be prepared"), error.Message, InfoBarSeverity.Error); }
        finally { SetBusy(false); }
    }

    private void OpenSuggestionsReview()
    {
        _reviewSuggestions = SelectedItems().Select(item => (item, suggestion: GetLocalSuggestion(item))).Where(pair => pair.suggestion is not null).ToDictionary(pair => pair.item.ItemId, pair => pair.suggestion!);
        ShowManagementReview(ManagementReviewKind.Suggestions, Text("Management_SuggestionReview", "Review local suggestions"), _reviewSuggestions.Select(pair => new ManagementReviewRow
        {
            Id = pair.Key, Title = _itemCache[pair.Key].Name, Before = string.Format(Text("Management_Before", "Before: {0}"), _itemCache[pair.Key].CurrentDescription),
            After = string.Format(Text("Management_After", "After: {0}"), DescribeReviewValues(pair.Value.TargetCategory, pair.Value.CollectionName, pair.Value.SeasonName, pair.Value.IndexNumber, pair.Value.ParentIndexNumber)),
            Detail = pair.Value.Reason, Status = Text("Management_Suggestion", "Suggestion"), StatusGlyph = ""
        }), _reviewSuggestions.Count > 0 ? string.Format(Text("Management_AddDraftCount", "Add {0} suggestions to drafts"), _reviewSuggestions.Count) : null);
    }
}

public sealed class ManagementReviewRow
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Before { get; set; } = string.Empty;
    public string After { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string StatusGlyph { get; set; } = "";
    public bool IsAttention { get; set; }
    public bool IsStructure { get; set; }
    public string AutomationName => string.IsNullOrEmpty(Status) ? Title : $"{Title}; {Status}";
    public Visibility NormalStatusVisibility => !IsAttention && !string.IsNullOrEmpty(Status) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AttentionStatusVisibility => IsAttention ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ChangeVisibility => string.IsNullOrEmpty(Before) && string.IsNullOrEmpty(After) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BeforeVisibility => string.IsNullOrEmpty(Before) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AfterVisibility => string.IsNullOrEmpty(After) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DetailVisibility => string.IsNullOrEmpty(Detail) ? Visibility.Collapsed : Visibility.Visible;
}
