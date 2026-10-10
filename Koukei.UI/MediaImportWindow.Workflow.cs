using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Dialogs;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI;

public sealed partial class MediaImportWindow
{
    internal static async Task SaveCurrentDraftForShutdownAsync() {
        if (_current is { _isClosed: false } window && !await window.SaveAndCloseAsync(returnFocusToMainWindow: false))
            throw new IOException("The import draft could not be saved before shutdown.");
    }

    private void UpdateWorkflowUi()
    {
        var files = _session.Groups.SelectMany(group => group.Files).ToArray();
        DiscoveryProgressText.Visibility = _session.IsDiscovering || _session.PreparingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        DiscoveryProgressText.Text = string.Format(GetString("MediaImport_DiscoveryProgress", "Found {0} files · Read {1}"),
            files.Length, files.Count(file => file.State is not MediaImportFileState.Pending and not MediaImportFileState.Probing));
        ImportResultSummary.Visibility = files.Any(file => file.IsCommitted) && !_showEditor ? Visibility.Visible : Visibility.Collapsed;
        ImportResultText.Text = string.Format(GetString("MediaImport_ResultSummary", "Added {0} · Reused {1} · Failed {2} · Metadata pending {3}"),
            files.Count(file => file.CommitStatus == MediaImportCommitStatus.Imported),
            files.Count(file => file.CommitStatus == MediaImportCommitStatus.Existing),
            files.Count(file => file.State == MediaImportFileState.Failed),
            _session.Groups.Count(group => group.MetadataNeedsAttention || group.MetadataState is MediaImportMetadataState.Pending or MediaImportMetadataState.Running));
        var hidden = SelectedGroups().Count(group => !_session.VisibleGroups.Contains(group));
        if (hidden > 0) SelectionCountText.Text += string.Format(GetString("MediaImport_HiddenSelection", " · {0} selected outside this view"), hidden);
        StopButton.Visibility = _session.IsDiscovering || _session.Phase == MediaImportSessionPhase.Committing ? Visibility.Visible : Visibility.Collapsed;
        MetadataActions.Visibility = _showEditor && _session.SelectedGroup?.ResultMediaItemId is not null ? Visibility.Visible : Visibility.Collapsed;
        MetadataStateText.Text = _session.SelectedGroup is { } current ? string.IsNullOrWhiteSpace(current.MetadataText) ? MetadataLabel(current.MetadataState) : current.MetadataText : string.Empty;
        ReviewMetadataButton.IsEnabled = !_identifyLoading && _session.SelectedGroup?.MetadataState is not MediaImportMetadataState.Pending and not MediaImportMetadataState.Running &&
            (_session.SelectedGroup?.MetadataJobId is not { } activeJob || !_runningMetadataJobs.Contains(activeJob));
        KeepLocalButton.IsEnabled = ReviewMetadataButton.IsEnabled;
    }

    private void OpenResult_Click(object sender, RoutedEventArgs e)
    {
        if (_session.SelectedGroup is not { ResultMediaItemId: { } id } group || App.MainWindow is not MainWindow main) return;
        main.Navigate(typeof(Pages.MediaDetailPage), new Navigation.MediaDetailNavigationRoute(id,
            new Navigation.MediaLibraryNavigationRoute(group.DetectedKind, group.Category)));
        main.Activate();
    }
    private readonly IMediaImportDraftStore _draftStore = new MediaImportDraftStore(Path.Combine(DataLocationHelper.UserDataLocation, "ImportDrafts"));
    private MediaImportContext DraftContext => new(_requestedFamily, _preferredCategory, _playlistId, _relatedOwnerItemId);
    private DispatcherQueueTimer? _draftTimer;
    private Task? _restoreTask;
    private bool _capturingDraft;

    private bool _restoringDraft;
    private bool _draftReady;
    private bool _closingDraft;
    private bool _synchronizingSelection;
    private readonly HashSet<Guid> _runningMetadataJobs = [];
    private bool _refreshingMetadata;
    private bool _metadataRefreshRequested;
    private bool _schedulingMetadata;
    private bool _identifyLoading;
    private Guid? _identifyItemId;
    private IServiceScope? _identifyScope;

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
        App.Services.GetRequiredService<IMetadataRefreshCoordinator>().JobChanged += MetadataJobChanged;
        _session.VisibleGroups.CollectionChanged += (_, _) => SynchronizeCheckedRows();
    }

    private Task EnsureDraftRestoredAsync() => _restoreTask ??= RestoreDraftAsync();

    private async Task RestoreDraftAsync()
    {
        _restoringDraft = true;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            var draft = await _draftStore.LoadAsync(DraftContext);
            if (draft is not null)
            {
                _addedItemIds.AddRange(draft.AddedItemIds.Where(id => !_addedItemIds.Contains(id)));
                _newItemIds.UnionWith(draft.NewItemIds);
                _wizard.Restore(draft);
                SyncTypeSelection();
                _coordinator.SetDiscoveryCategory(_wizard.Category);
                await _coordinator.RestoreAsync(draft);
                _session.SearchText = draft.Search;
                _session.Filter = draft.Filter;
                CandidateSearchBox.Text = draft.Search;
                StatusFilter.SelectedIndex = (int)draft.Filter;
                _session.SelectedGroup = _session.Groups.FirstOrDefault(group => group.Id == draft.CurrentId);
                _showEditor = draft.ShowEditor && _session.SelectedGroup is not null;

                _queueScrollOffset = draft.QueueOffset;
                foreach (var pair in draft.EditorOffsets) _editorScrollOffsets[pair.Key] = pair.Value;
                if (_session.SelectedGroup is { } restoredGroup) LoadCurrent(restoredGroup);
                SynchronizeCheckedRows();
                ShowMessage(GetString("MediaImport_DraftRestored", "Draft restored. Continue when ready."), InfoBarSeverity.Informational);
            }
            _draftReady = true;
            await RestorePreviewAsync();
            await RefreshMetadataAsync();
            UpdateUi();
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed) return;
                ImportWorkspace.UpdateLayout();
                UpdateUi();
                ImportWorkspace.UpdateLayout();
                if (_showEditor && _session.SelectedGroup is { } group)
                    ActiveEditorScrollViewer.ChangeView(null, _editorScrollOffsets.GetValueOrDefault(group.Id), null, true);
                else FindScrollViewer(GroupList)?.ChangeView(null, _queueScrollOffset, null, true);

            });
        }
        catch (Exception exception)
        {
            ShowMessage(GetString("MediaImport_DraftLoadFailed", "Could not restore the draft. The saved file has been preserved.") + " " + exception.Message, InfoBarSeverity.Error);
        }
        finally { _restoringDraft = false; UpdateUi(); }
    }

    private void ScheduleDraftSave()
    {
        if (!_draftReady || _restoringDraft || _capturingDraft || _closingDraft || _isClosed) return;
        _draftTimer?.Stop(); _draftTimer?.Start();
    }

    private MediaImportDraft CaptureDraft()
    {
        SaveCurrent();
        if (_showEditor && _session.SelectedGroup is { } selected)
            _editorScrollOffsets[selected.Id] = ActiveEditorScrollViewer.VerticalOffset;
        else if (FindScrollViewer(GroupList) is { } scroll) _queueScrollOffset = scroll.VerticalOffset;
        return new()
        {
            AddedItemIds = _addedItemIds.ToList(), NewItemIds = _newItemIds.ToHashSet(),
            WizardStep = _wizard.Step, WizardCategory = _wizard.Category,
            WizardHasAnalyzed = _wizard.HasAnalyzed,
            WizardSources = _wizard.Sources.Select(source => source.Capture()).ToList(),
            ExcludedPaths = new(_coordinator.ExcludedPaths, StringComparer.OrdinalIgnoreCase),
            Context = DraftContext, Sources = _coordinator.Sources.Select(source => new MediaImportSourceDraft
            { Path = source.Path, IncludeSubdirectories = source.IncludeSubdirectories, OnlyNewFiles = source.OnlyNewFiles, Completed = source.Completed }).ToList(),
            Groups = _session.Groups.Select(MediaImportGroupDraft.Capture).ToList(),
            CheckedIds = _session.CheckedGroupIds.ToHashSet(), Search = _session.SearchText, Filter = _session.Filter,
            CurrentId = _session.SelectedGroup?.Id, ShowEditor = _showEditor, QueueOffset = _queueScrollOffset,
            EditorOffsets = new(_editorScrollOffsets)
        };
    }

    private async Task PersistDraftAsync()
    {
        if (!_draftReady || _restoringDraft) return;
        _draftTimer?.Stop();
        MediaImportDraft draft;
        _capturingDraft = true;
        try { draft = CaptureDraft(); } finally { _capturingDraft = false; }
        if (draft.Groups.Count > 0 || draft.WizardSources.Count > 0 || draft.ExcludedPaths.Count > 0 || draft.Sources.Any(source => !source.Completed)) await _draftStore.SaveAsync(draft);
        else await _draftStore.DeleteAsync(DraftContext);
    }

    private async Task SaveDraftSafelyAsync()
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Observe(StatusInfoBar);
        try
        {
            await PersistDraftAsync();
            Koukei.UI.Controls.InfoBarFeedback.Resolve(StatusInfoBar, nameof(SaveDraftSafelyAsync));
        }
        catch (Exception exception) { ShowMessage(GetString("MediaImport_DraftSaveFailed", "Draft could not be saved. Retry before closing.") + " " + exception.Message, InfoBarSeverity.Error); }
    }

    private async Task<bool> SaveAndCloseAsync(bool discard = false, bool returnFocusToMainWindow = true)
    {
        if (_closingDraft) return false;
        // Edits open in the preview's media management are saved or dropped first, as when leaving an item.
        if (!discard && PreviewFrame.Content is Pages.MediaOrganizationPage previewPage && !await previewPage.ConfirmNavigationAsync()) return false;
        _closingDraft = true;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            await EnsureDraftRestoredAsync();
            _wizard.Stop();
            _coordinator.Stop();
            while (_analyzingBatch || _wizard.IsBusy || _session.IsDiscovering || _session.Phase == MediaImportSessionPhase.Committing ||
                   _session.Groups.Any(group => group.Files.Any(file => file.State == MediaImportFileState.Probing)))
                await Task.Delay(50);
            while (_schedulingMetadata) await Task.Delay(50);
            await ScheduleMetadataAsync();
            if (!_draftReady && !discard) throw new InvalidDataException(GetString("MediaImport_DraftLoadFailed", "The saved draft could not be loaded."));
            if (discard || (!PreviewHasItems && _coordinator.ExcludedPaths.Count == 0 && !_session.HasPendingWork && !_wizard.HasPendingSources && !_coordinator.Sources.Any(source => !source.Completed) &&
                !_session.Groups.Any(group => group.MetadataNeedsAttention || group.MetadataState is MediaImportMetadataState.Pending or MediaImportMetadataState.Running)))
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

    private void SynchronizeCheckedRows()
    {
        _synchronizingSelection = true;
        try
        {
            foreach (var group in _session.VisibleGroups)
            {
                if (_session.CheckedGroupIds.Contains(group.Id))
                { if (!GroupList.SelectedItems.Contains(group)) GroupList.SelectedItems.Add(group); }
                else GroupList.SelectedItems.Remove(group);
            }
        }
        finally { _synchronizingSelection = false; }
    }

    private void MetadataJobChanged(object? sender, Guid jobId)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (!_isClosed && _session.Groups.Any(group => group.MetadataJobId == jobId)) await RefreshMetadataAsync();
        });
    }

    private async Task ScheduleMetadataAsync()
    {
        // Items in the preview are not in the library; their information is looked up once they are added.
        if (_schedulingMetadata || _preview is not null) return;
        var groups = _session.Groups.Where(group => group.IsNewMedia && group.ResultMediaItemId is not null && group.MetadataState == MediaImportMetadataState.None).ToArray();
        if (groups.Length == 0) return;
        _schedulingMetadata = true;
        try
        {
            foreach (var group in groups) group.MetadataState = MediaImportMetadataState.Pending;
            await PersistDraftAsync();
            var jobId = await App.Services.GetRequiredService<IMetadataRefreshCoordinator>().StartAsync(new MetadataRefreshRequest
            {
                ItemIds = groups.Select(group => group.ResultMediaItemId!.Value).Distinct().ToArray(),
                Trigger = MetadataRefreshTrigger.Import, AutomaticallyApplyHighConfidenceMatches = true,
                Mode = MetadataApplyMode.FillMissing, ImagePolicy = MetadataImagePolicy.FillMissing
            });
            foreach (var group in groups) group.MetadataJobId = jobId;
            await PersistDraftAsync();
            await RefreshMetadataAsync();
        }
        catch (Exception exception)
        {
            foreach (var group in groups) { group.MetadataState = MediaImportMetadataState.Failed; group.MetadataText = exception.Message; }
            await SaveDraftSafelyAsync();
        }
        finally { _schedulingMetadata = false; UpdateUi(); }
    }

    private async Task RefreshMetadataAsync()
    {
        if (_refreshingMetadata) { _metadataRefreshRequested = true; return; }
        _refreshingMetadata = true;
        try
        {
            do
            {
                _metadataRefreshRequested = false;
                using var scope = App.Services.CreateScope();
                var bus = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
                foreach (var id in _session.Groups.Select(group => group.MetadataJobId).OfType<Guid>().Distinct())
                {
                    var job = await bus.GetJobAsync(id);
                    if (job?.Status is MetadataJobStatus.Pending or MetadataJobStatus.Running) _runningMetadataJobs.Add(id);
                    else _runningMetadataJobs.Remove(id);
                    if (_isClosed) return;
                    foreach (var group in _session.Groups.Where(group => group.MetadataJobId == id))
                    {
                        if (group.MetadataState == MediaImportMetadataState.KeptLocal) continue;
                        var item = job?.Items.FirstOrDefault(item => item.ItemId == group.ResultMediaItemId);
                        group.MetadataState = item?.Status switch
                        {
                            MetadataJobItemStatus.Completed => MediaImportMetadataState.Completed,
                            MetadataJobItemStatus.AwaitingConfirmation => MediaImportMetadataState.Review,
                            MetadataJobItemStatus.Failed => MediaImportMetadataState.Failed,
                            MetadataJobItemStatus.Skipped => MediaImportMetadataState.Unavailable,
                            _ when job?.Status is MetadataJobStatus.Pending or MetadataJobStatus.Running => MediaImportMetadataState.Running,
                            _ => MediaImportMetadataState.Interrupted
                        };
                        group.MetadataText = item?.OutcomeCode is { } code
                            ? GetString("MediaImport_MetadataReason" + code, MetadataLabel(group.MetadataState))
                            : MetadataLabel(group.MetadataState);
                    }
                }
                foreach (var group in _session.Groups.Where(group => group.MetadataJobId is null && group.MetadataState == MediaImportMetadataState.Pending))
                { group.MetadataState = MediaImportMetadataState.Interrupted; group.MetadataText = MetadataLabel(group.MetadataState); }
                _session.Refresh();
            } while (_metadataRefreshRequested);
            ScheduleDraftSave();
            UpdateUi();
        }
        catch (Exception exception) { ShowMessage(exception.Message, InfoBarSeverity.Warning); }
        finally { _refreshingMetadata = false; }
    }

    private string MetadataLabel(MediaImportMetadataState state) => GetString("MediaImport_Metadata" + state, state.ToString());

    private async void ContinueWorkflow_Click(object sender, RoutedEventArgs e)
    {
        if (WizardBusy) return;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            NavigateWizard(MediaImportWizardStep.Review);
            if (_wizard.HasPendingSources)
            {
                await AnalyzeSourcesAsync();
                if (_coordinator.IsStopRequested) return;
            }
            if (!_wizard.HasPendingSources && _session.PreparingCount > 0) await AnalyzeSourcesAsync();
            foreach (var group in _session.Groups.Where(group => group.MetadataState is MediaImportMetadataState.Failed or MediaImportMetadataState.Interrupted))
            { group.MetadataState = MediaImportMetadataState.None; group.MetadataJobId = null; }
            await ScheduleMetadataAsync();
        }
        catch (Exception exception) { ShowMessage(exception.Message, InfoBarSeverity.Error); }
        finally { UpdateUi(); await SaveDraftSafelyAsync(); }
    }

    private async void DiscardDraft_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog { XamlRoot = WindowRoot.XamlRoot,
            Title = GetString("MediaImport_DiscardTitle", "Discard unfinished import?"),
            Content = GetString("MediaImport_DiscardDescription", "Imported items remain in the library."),
            PrimaryButtonText = GetString("MediaImport_DiscardAction", "Discard"),
            CloseButtonText = GetString("Common_CancelButton/Content", "Cancel") };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await SaveAndCloseAsync(discard: true);
    }

    private void ResultFilter_Click(object sender, RoutedEventArgs e)
    {
        if (_showEditor) BackToQueueButton_Click(BackToQueueButton, null!);
        CandidateSearchBox.Text = string.Empty; _session.SearchText = string.Empty;
        StatusFilter.SelectedIndex = ReferenceEquals(sender, ViewAddedButton) ? (int)MediaImportGroupFilter.Added : (int)MediaImportGroupFilter.Attention;
        UpdateUi();
    }

    private async void ReviewMetadata_Click(object sender, RoutedEventArgs e)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);

        try
        {
        if (_session.SelectedGroup is not { ResultMediaItemId: { } itemId } group) return;
        if (_identifyLoading || _identifyItemId == itemId) return;
        ReleaseIdentify();
        _identifyLoading = true;
        _identifyScope = App.Services.CreateScope();
        var bus = _identifyScope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var editor = await bus.GetItemEditorAsync(itemId);
        if (_isClosed || _session.SelectedGroup != group) { ReleaseIdentify(); return; }
        _identifyItemId = itemId;
        var view = new MetadataIdentifyView(bus, itemId, editor?.Name ?? group.Title, group.ProductionYear);
        view.Applied += async (_, result) =>
        {
            try
            {
            using var reviewScope = App.Services.CreateScope();
            if (group.MetadataJobId is { } jobId)
                await reviewScope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().CompleteJobItemReviewAsync(jobId, itemId, result);
            group.MetadataState = MediaImportMetadataState.Completed;
            group.MetadataText = MetadataLabel(group.MetadataState);
            App.Services.GetRequiredService<MediaContentChangeNotifier>().Publish();
            if (!_isClosed) { _session.Refresh(); AdvanceAfterMetadataReview(group); await SaveDraftSafelyAsync(); UpdateUi(); }
            }
            catch (Exception exception) { if (!_isClosed) ShowMessage(exception.Message, InfoBarSeverity.Error); }
        };
        view.Loaded += (_, _) => view.StartBringIntoView(new BringIntoViewOptions
        {
            AnimationDesired = false, VerticalAlignmentRatio = 0
        });
        MetadataReviewHost.Content = view;
        MetadataReviewHost.Visibility = Visibility.Visible;
        }
        catch (Exception exception) { if (!_isClosed) ShowMessage(exception.Message, InfoBarSeverity.Error); }
        finally { _identifyLoading = false; if (!_isClosed) UpdateUi(); }
    }

    private void ReleaseIdentify()
    {
        var view = MetadataReviewHost.Content as MetadataIdentifyView;
        var scope = _identifyScope;
        _identifyItemId = null; _identifyScope = null;
        view?.CancelPendingWork();
        MetadataReviewHost.Content = null; MetadataReviewHost.Visibility = Visibility.Collapsed;
        _ = DisposeIdentifyAsync(view, scope);
    }

    private async Task DisposeIdentifyAsync(MetadataIdentifyView? view, IServiceScope? scope)
    {
        while (_identifyLoading || view?.IsWorking == true) await Task.Delay(30);
        scope?.Dispose();
    }

    private void AdvanceAfterMetadataReview(MediaImportGroupViewModel reviewed)
    {
        if (_session.Filter != MediaImportGroupFilter.Attention || _session.SelectedGroup != reviewed) return;
        var next = _session.VisibleGroups.FirstOrDefault(group => group.Id != reviewed.Id && (group.NeedsAttention || group.MetadataNeedsAttention));
        if (next is not null) OpenGroupEditor(next);
        else BackToQueueButton_Click(BackToQueueButton, null!);
    }

    private async void KeepLocal_Click(object sender, RoutedEventArgs e)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);

        try
        {
        if (_session.SelectedGroup is not { ResultMediaItemId: { } itemId } group) return;
        using var scope = App.Services.CreateScope();
        if (group.MetadataJobId is { } id)
            await scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().CompleteJobItemReviewAsync(id, itemId,
                new MetadataApplyResult { ItemId = itemId });
        group.MetadataState = MediaImportMetadataState.KeptLocal;
        group.MetadataText = MetadataLabel(group.MetadataState);
        ReleaseIdentify(); _session.Refresh(); AdvanceAfterMetadataReview(group); await SaveDraftSafelyAsync(); UpdateUi();
        }
        catch (Exception exception) { if (!_isClosed) ShowMessage(exception.Message, InfoBarSeverity.Error); }
    }

    private async void SavedDrafts_Click(object sender, RoutedEventArgs e)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);

        try
        {
        var menu = new MenuFlyout();
        foreach (var draft in await _draftStore.ListAsync())
        {
            var option = new MenuFlyoutItem { Text = $"{draft.Groups.FirstOrDefault()?.Title ?? draft.Context.Family.ToString()} · {draft.Groups.Count} · {draft.SavedAt:g}" };
            option.Click += async (_, _) =>
            {
                if (!await SaveAndCloseAsync()) return;
                _ = ShowAsync(MediaImportWindowStartMode.None, draft.Context.Family, draft.Context.Category, draft.Context.PlaylistId, draft.Context.RelatedOwnerId);
            };
            menu.Items.Add(option);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = GetString("MediaImport_NoDrafts", "No saved drafts"), IsEnabled = false });
        menu.ShowAt(WorkflowMoreButton);
        }
        catch (Exception exception) { if (!_isClosed) ShowMessage(exception.Message, InfoBarSeverity.Error); }
    }
}
