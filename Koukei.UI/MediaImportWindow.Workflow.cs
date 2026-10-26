using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI;

/// <summary>
/// The draft of an unfinished add: what is restored when the window opens again, what is saved as work goes on,
/// and closing — which saves, or deletes the draft when nothing is left to add.
/// </summary>
public sealed partial class MediaImportWindow
{
    internal static async Task SaveCurrentDraftForShutdownAsync()
    {
        if (_current is { _isClosed: false } window && !await window.SaveAndCloseAsync(returnFocusToMainWindow: false))
            throw new IOException("The import draft could not be saved before shutdown.");
    }

    private readonly IMediaImportDraftStore _draftStore = new MediaImportDraftStore(Path.Combine(DataLocationHelper.UserDataLocation, "ImportDrafts"));
    private MediaImportContext DraftContext => new(_requestedFamily, _preferredCategory, _playlistId, _relatedOwnerItemId, _primaryCategory);
    private DispatcherQueueTimer? _draftTimer;
    private Task? _restoreTask;
    private bool _restoringDraft;
    private bool _draftReady;
    private bool _closingDraft;

    // Kept as they were restored, so a draft written by an older version keeps its list position.
    private double _queueScrollOffset;
    private readonly Dictionary<Guid, double> _editorScrollOffsets = [];

    private static async Task<DirectMediaImportResult> SwitchImportContextAsync(MediaImportWindow window,
        MediaImportWindowStartMode mode, MediaLibraryItemKind family, MediaLibraryCategory? category, Guid? playlistId, Guid? ownerId)
    {
        if (!await window.SaveAndCloseAsync(returnFocusToMainWindow: false)) return await window._completion.Task;
        return await ShowAsync(mode, family, category, playlistId, ownerId);
    }

    private void InitializeWorkflow()
    {
        _draftTimer = DispatcherQueue.CreateTimer();
        _draftTimer.Interval = TimeSpan.FromMilliseconds(500);
        _draftTimer.IsRepeating = false;
        _draftTimer.Tick += async (_, _) => await SaveDraftSafelyAsync();
        _coordinator.CheckpointAsync = PersistDraftAsync;
    }

    private Task EnsureDraftRestoredAsync() => _restoreTask ??= RestoreDraftAsync();

    /// <summary>
    /// Restores the draft, then opens the preview library and shows media management over it. A draft from before
    /// the preview existed has its analysed media written to the preview, so it continues in the same page.
    /// </summary>
    private async Task RestoreDraftAsync()
    {
        _restoringDraft = true;
        try
        {
            var draft = await _draftStore.LoadAsync(DraftContext);
            if (draft is not null) _coordinator.PrimaryCategory = _primaryCategory ?? draft.WizardPrimaryCategory;
            if (draft is not null)
            {
                _addedItemIds.AddRange(draft.AddedItemIds.Where(id => !_addedItemIds.Contains(id)));
                _newItemIds.UnionWith(draft.NewItemIds);
                _wizard.Restore(draft);
                _coordinator.SetDiscoveryCategory(_wizard.Category);
                await _coordinator.RestoreAsync(draft);
                _session.SearchText = draft.Search;
                _session.Filter = draft.Filter;
                _session.SelectedGroup = _session.Groups.FirstOrDefault(group => group.Id == draft.CurrentId);
                _queueScrollOffset = draft.QueueOffset;
                foreach (var pair in draft.EditorOffsets) _editorScrollOffsets[pair.Key] = pair.Value;
            }
            _draftReady = true;
            await EnsurePreviewAsync();
            // Ready media and unreadable files from the draft are written to the preview, so every view shows them.
            await WriteReadyToPreviewAsync();
            if (draft is not null && (PreviewHasItems || _wizard.Sources.Count > 0))
                ShowMessage(GetString("MediaImport_DraftRestored", "Draft restored. Continue when ready."), InfoBarSeverity.Informational);
        }
        catch (Exception exception)
        {
            _draftReady = true;
            ShowMessage(GetString("MediaImport_DraftLoadFailed", "Could not restore the draft. The saved file has been preserved.") + " " + exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _restoringDraft = false;
            ShowPreviewPage();
            UpdateUi();
        }
    }

    private void ScheduleDraftSave()
    {
        if (!_draftReady || _restoringDraft || _closingDraft || _isClosed) return;
        _draftTimer?.Stop();
        _draftTimer?.Start();
    }

    private MediaImportDraft CaptureDraft() => new()
    {
        AddedItemIds = _addedItemIds.ToList(), NewItemIds = _newItemIds.ToHashSet(),
        WizardStep = _wizard.HasAnalyzed ? MediaImportWizardStep.Review : MediaImportWizardStep.Sources,
        WizardPrimaryCategory = _coordinator.PrimaryCategory,
        WizardCategory = _wizard.Category,
        WizardHasAnalyzed = _wizard.HasAnalyzed,
        WizardSources = _wizard.Sources.Select(source => source.Capture()).ToList(),
        ExcludedPaths = new(_coordinator.ExcludedPaths, StringComparer.OrdinalIgnoreCase),
        Context = DraftContext,
        Sources = _coordinator.Sources.Select(source => new MediaImportSourceDraft
        { Path = source.Path, IncludeSubdirectories = source.IncludeSubdirectories, OnlyNewFiles = source.OnlyNewFiles, Completed = source.Completed }).ToList(),
        Groups = _session.Groups.Select(MediaImportGroupDraft.Capture).ToList(),
        CheckedIds = _session.CheckedGroupIds.ToHashSet(), Search = _session.SearchText, Filter = _session.Filter,
        CurrentId = _session.SelectedGroup?.Id, ShowEditor = false, QueueOffset = _queueScrollOffset,
        EditorOffsets = new(_editorScrollOffsets)
    };

    private async Task PersistDraftAsync()
    {
        if (!_draftReady || _restoringDraft) return;
        _draftTimer?.Stop();
        var draft = CaptureDraft();
        if (draft.Groups.Count > 0 || draft.WizardSources.Count > 0 || draft.ExcludedPaths.Count > 0 || draft.Sources.Any(source => !source.Completed))
            await _draftStore.SaveAsync(draft);
        else await _draftStore.DeleteAsync(DraftContext);
    }

    private async Task SaveDraftSafelyAsync()
    {
        try { await PersistDraftAsync(); }
        catch (Exception exception) { ShowMessage(GetString("MediaImport_DraftSaveFailed", "Draft could not be saved. Retry before closing.") + " " + exception.Message, InfoBarSeverity.Error); }
    }

    private async Task<bool> SaveAndCloseAsync(bool discard = false, bool returnFocusToMainWindow = true)
    {
        if (_closingDraft) return false;
        // Edits open in media management are saved or dropped first, as when leaving an item.
        if (!discard && ContentFrame.Content is Pages.MediaOrganizationPage page && !await page.ConfirmNavigationAsync()) return false;
        _closingDraft = true;
        try
        {
            await EnsureDraftRestoredAsync();
            _wizard.Stop();
            _coordinator.Stop();
            while (_analyzingBatch || _wizard.IsBusy || _session.IsDiscovering || _session.Phase == MediaImportSessionPhase.Committing ||
                   _session.Groups.Any(group => group.Files.Any(file => file.State == MediaImportFileState.Probing)))
                await Task.Delay(50);
            if (!_draftReady && !discard) throw new InvalidDataException(GetString("MediaImport_DraftLoadFailed", "The saved draft could not be loaded."));
            if (discard || (!PreviewHasItems && !UnreadableGroups().Any() && _coordinator.ExcludedPaths.Count == 0 && !_session.HasPendingWork &&
                            !_wizard.HasPendingSources && !_coordinator.Sources.Any(source => !source.Completed)))
            {
                _draftTimer?.Stop();
                await _draftStore.DeleteAsync(DraftContext);
            }
            else await PersistDraftAsync();
            CloseImmediately(returnFocusToMainWindow);
            return true;
        }
        catch (Exception exception)
        {
            ShowMessage(GetString("MediaImport_DraftSaveFailed", "Draft could not be saved. Retry before closing.") + " " + exception.Message, InfoBarSeverity.Error);
            return false;
        }
        finally { _closingDraft = false; }
    }

    /// <summary>Unfinished adds saved for other entries; opening one saves this add and closes the window first.</summary>
    private async Task<IReadOnlyList<MediaPreviewDraft>> SavedDraftsAsync()
    {
        var drafts = new List<MediaPreviewDraft>();
        foreach (var draft in await _draftStore.ListAsync())
        {
            if (draft.Context == DraftContext) continue;
            var title = $"{draft.Groups.FirstOrDefault()?.Title ?? draft.Context.Family.ToString()} · {draft.Groups.Count} · {draft.SavedAt:g}";
            drafts.Add(new MediaPreviewDraft(title, () => _ = OpenDraftAsync(draft.Context)));
        }
        return drafts;
    }

    private async Task OpenDraftAsync(MediaImportContext context)
    {
        if (!await SaveAndCloseAsync()) return;
        _ = ShowAsync(MediaImportWindowStartMode.None, context.Family, context.Category, context.PlaylistId, context.RelatedOwnerId);
    }
}
