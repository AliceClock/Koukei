using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Dialogs;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI;

public sealed partial class MediaImportWindow
{
    private readonly MediaImportWizard _wizard;
    private bool _selectingType;
    private bool _wizardInitialized;
    private bool _displayedReview;
    private readonly HashSet<MediaImportWizardSource> _observedSources = [];
    private sealed record WizardTypeOption(MediaLibraryCategory? Category, string DisplayName, string Glyph, string Description = "");
    private IReadOnlyList<WizardTypeOption> _typeOptions = Array.Empty<WizardTypeOption>();
    private bool _analyzingBatch;

    private bool WizardBusy => _analyzingBatch || _wizard.IsBusy || _session.IsDiscovering ||
        _session.Groups.Any(group => group.Files.Any(file => file.State == MediaImportFileState.Probing)) ||
        _session.Phase == MediaImportSessionPhase.Committing;

    private void InitializeWizard()
    {
        _selectingType = true;
        var categories = new[] { MediaLibraryItemKind.Video, MediaLibraryItemKind.Audio }
            .Where(family => _requestedFamily == MediaLibraryItemKind.Unknown || family == _requestedFamily)
            .SelectMany(MediaLibraryCategoryOption.CreateForFamily).ToArray();
        var common = new List<WizardTypeOption>();
        foreach (var category in new[] { MediaLibraryCategory.Movie, MediaLibraryCategory.TvEpisode, MediaLibraryCategory.Music })
        {
            if (categories.FirstOrDefault(option => option.Category == category) is { } option)
                common.Add(new(category, option.DisplayName, TypeGlyph(category), GetString("MediaImport_TypeHint" + category, "Review classification before importing.")));
        }
        var mixedHint = _requestedFamily switch
        {
            MediaLibraryItemKind.Audio => "MediaImport_MixedAudioHint",
            MediaLibraryItemKind.Video => "MediaImport_MixedVideoHint",
            _ => "MediaImport_MixedHint"
        };
        common.Add(new(null, MixedTypeName, "\uE8B1", GetString(mixedHint, "Uses default categories; review them before importing.")));

        _typeOptions = common.Concat(categories.Where(option => !common.Any(value => value.Category == option.Category))
            .Select(option => new WizardTypeOption(option.Category, option.DisplayName, TypeGlyph(option.Category),
                GetString("MediaImport_TypeHintOther", "Use this default category; individual items can be changed during review.")))).ToArray();
        TypeChoices.ItemsSource = _typeOptions;
        SourceList.ItemsSource = _wizard.Sources;
        ImportBody.SizeChanged += (_, _) => UpdateWizardLayout();
        _wizard.Sources.CollectionChanged += WizardSources_CollectionChanged;
        SyncTypeSelection();
        _wizardInitialized = true;
    }

    private static string TypeGlyph(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Movie => "\uE8B2",
        MediaLibraryCategory.TvEpisode => "\uE714",
        MediaLibraryCategory.Music => "\uE8D6",
        _ => MediaLibraryCategoryCatalog.GetFamily(category) == MediaLibraryItemKind.Audio ? "\uE189" : "\uE714"
    };
    private string MixedTypeName => GetString(_requestedFamily switch
    {
        MediaLibraryItemKind.Audio => "MediaImport_MixedAudio",
        MediaLibraryItemKind.Video => "MediaImport_MixedVideo",
        _ => "MediaImport_Mixed"
    }, "Mixed audio and video");
    /// <summary>添加视频 / 添加音频 for a family entry; 添加媒体 when the window serves both.</summary>
    private string WorkspaceTitle => _requestedFamily switch
    {
        MediaLibraryItemKind.Video => GetString("MediaImport_TitleVideo", "Add video"),
        MediaLibraryItemKind.Audio => GetString("MediaImport_TitleAudio", "Add audio"),
        _ => GetString("MediaImport_WindowTitle", "Add media")
    };

    private string SelectedTypeName => _typeOptions.FirstOrDefault(option => option.Category == _wizard.Category)?.DisplayName ?? MixedTypeName;


    private void ViewSource_Click(object sender, RoutedEventArgs args)
    {
        NavigateWizard(MediaImportWizardStep.Sources);
        if (sender is FrameworkElement { DataContext: MediaImportWizardSource source }) SourceList.ScrollIntoView(source);
    }
    private void FileStatistics_Click(object sender, RoutedEventArgs args)
    {
        ShowMessage(QueueTotalsText.Text + Environment.NewLine + FileSummaryText.Text + Environment.NewLine +
            AutomationProperties.GetHelpText(SummaryText), InfoBarSeverity.Informational);
    }
    private void ExpandSource_Click(object sender, RoutedEventArgs args)
    {
        if (WizardBusy || sender is not FrameworkElement { DataContext: MediaImportWizardSource source } || !_wizard.Expand(source)) return;
        ScheduleDraftSave(); UpdateUi(); WizardNextButton.Focus(FocusState.Keyboard);
    }
    private async void RetrySource_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: MediaImportWizardSource source }) await AnalyzeSourcesAsync(source);
    }

    private void SyncTypeSelection()
    {
        _selectingType = true;
        try { TypeChoices.SelectedItem = _typeOptions.FirstOrDefault(option => option.Category == _wizard.Category); }
        finally { _selectingType = false; }
    }

    private void TypeChoices_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_selectingType || _coordinator is null || sender is not ComboBox { SelectedItem: WizardTypeOption option }) return;
        _wizard.SelectType(option.Category);
        SyncTypeSelection();
        ScheduleDraftSave();
        UpdateUi();
    }

    private void WizardSources_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    {
        foreach (var source in _observedSources.Where(source => !_wizard.Sources.Contains(source)).ToArray())
        { source.PropertyChanged -= WizardSource_Changed; _observedSources.Remove(source); }
        foreach (var source in _wizard.Sources)
        {
            if (_observedSources.Add(source)) source.PropertyChanged += WizardSource_Changed;
            UpdateSourceStatus(source);
        }
        ScheduleDraftSave();
    }

    private void WizardSource_Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MediaImportWizardSource.StatusText)) return;
        if (sender is MediaImportWizardSource source) UpdateSourceStatus(source);
        ScheduleDraftSave();
        QueueUiUpdate();
    }

    private void UpdateSourceStatus(MediaImportWizardSource source) => source.StatusText =
        GetString("MediaImport_Source" + source.State, source.State.ToString()) +
        (string.IsNullOrWhiteSpace(source.ErrorMessage) ? string.Empty : " · " + source.ErrorMessage);

    private void RemoveSource_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: MediaImportWizardSource source } && _wizard.Remove(source))
        {
            ScheduleDraftSave();
            UpdateUi();
            (_wizard.Sources.Count == 0 ? EmptyStageFolderButton : StageFolderButton).Focus(FocusState.Keyboard);
        }
    }

    private void SkipSource_Click(object sender, RoutedEventArgs args)
    {
        if (WizardBusy || sender is not FrameworkElement { DataContext: MediaImportWizardSource source } || !_wizard.Skip(source)) return;
        // Skip only future enumeration. Candidates and successful receipts remain in the queue.
        foreach (var discovered in _coordinator.Sources.Where(value => string.Equals(value.Path, source.Path, StringComparison.OrdinalIgnoreCase)))
            discovered.Completed = true;
        ScheduleDraftSave();
        UpdateUi();
        (_wizard.Step == MediaImportWizardStep.Sources ? WizardNextButton : WorkflowMoreButton).Focus(FocusState.Keyboard);
    }

    private void StageSource(string path, bool isFolder)
    {
        if (!isFolder && !MediaImportFileTypes.All.Contains(Path.GetExtension(path)))
        {
            ShowMessage(GetString("MediaImport_UnsupportedSource", "Choose a supported audio or video file."), InfoBarSeverity.Warning);
            return;
        }
        SaveCurrent();
        if (!isFolder && _coordinator.ReincludeFile(path)) _wizard.RequeueFile(path);
        else _wizard.Stage(path, isFolder);
        UpdateUi();
        ScheduleDraftSave();
    }

    private void NavigateWizard(MediaImportWizardStep step)
    {
        if (WizardBusy || _isPickerOpen || _closingDraft) return;
        SaveCurrent();
        if (_showEditor) RememberEditorScroll();
        UpdateUi();
        SourcesExpander.IsExpanded = step == MediaImportWizardStep.Sources;
        ScheduleDraftSave();
    }

    private async void WizardNext_Click(object sender, RoutedEventArgs args)
    {
        if (_wizard.HasPendingSources || _session.PreparingCount > 0) await AnalyzeSourcesAsync();
        else NavigateWizard(MediaImportWizardStep.Review);
    }

    private async Task AnalyzeSourcesAsync(MediaImportWizardSource? onlySource = null)
    {
        if (WizardBusy || _isPickerOpen || !_draftReady || _closingDraft) return;
        SaveCurrent();
        if (_showEditor) RememberEditorScroll();
        _coordinator.SetDiscoveryCategory(_wizard.Category);
        if (StatusInfoBar.Severity == InfoBarSeverity.Informational) StatusInfoBar.IsOpen = false;
        _showEditor = false;
        SourcesExpander.IsExpanded = false;
        _analyzingBatch = true;
        _session.ResumePending();
        _coordinator.BeginDiscoveryBatch();
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            // Analysis runs in the preview library: analysed media appears there source by source.
            await BeginPreviewAnalysisAsync();
            await _wizard.AnalyzeAsync(async source =>
            {
                UpdateUi();
                if (source.IsFolder)
                {
                    if (!Directory.Exists(source.Path)) throw new DirectoryNotFoundException(GetString("MediaImport_SourceMissing", "Source is missing or unavailable."));
                    await _coordinator.AddFolderAsync(source.Path, source.IncludeSubdirectories, source.OnlyNewFiles);
                    if (!_coordinator.IsStopRequested && !_wizard.IsStopRequested)
                        await _coordinator.ResumePendingFilesAsync(source);
                    var errors = _coordinator.SourceIssues.Where(issue => issue.Code is not ("ReparsePointSkipped" or "HiddenDirectorySkipped")).ToArray();
                    if (errors.Length > 0 && !_coordinator.IsStopRequested)
                        throw new IOException(string.Format(GetString("MediaImport_SourceReadErrors", "{0} locations could not be read: {1}"), errors.Length, errors[0].Path));
                }
                else
                {
                    if (!File.Exists(source.Path)) throw new FileNotFoundException(GetString("MediaImport_SourceMissing", "Source is missing or unavailable."));
                    await _coordinator.AddPathsAsync([source.Path]);
                    if (!_coordinator.IsStopRequested && !_wizard.IsStopRequested)
                        await _coordinator.ResumePendingFilesAsync(source);
                }
                if (!_coordinator.IsStopRequested) await WriteReadyToPreviewAsync();
                UpdatePreviewActivity();
                return !_coordinator.IsStopRequested;
            }, PersistDraftAsync, onlySource);
            if (!_wizard.IsStopRequested && !_coordinator.IsStopRequested && onlySource is null && _session.PreparingCount > 0)
                await _coordinator.ResumePendingFilesAsync();
        }
        catch (Exception exception) { ShowMessage(exception.Message, InfoBarSeverity.Error); }
        finally
        {
            _analyzingBatch = false;
            await SaveDraftSafelyAsync();
            var complete = !_wizard.IsStopRequested && !_coordinator.IsStopRequested && !_wizard.HasPendingSources && _session.PreparingCount == 0;
            if (!(StatusInfoBar.IsOpen && StatusInfoBar.Severity == InfoBarSeverity.Error) &&
                _wizard.Sources.Any(source => source.State == MediaImportSourceState.Failed))
                ShowMessage(GetString("MediaImport_SourcesNeedAttention", "Some sources could not be read. Return to Add sources to retry or skip them."), InfoBarSeverity.Warning);
            else if (!(StatusInfoBar.IsOpen && StatusInfoBar.Severity == InfoBarSeverity.Error) &&
                _wizard.Sources.Any(source => source.State == MediaImportSourceState.Interrupted))
                ShowMessage(GetString("MediaImport_SourcesPaused", "Analysis paused. Continue when ready; existing candidates have been kept."), InfoBarSeverity.Informational);
            UpdateUi();
            // What was analysed stays in the preview, also after stopping; files that could not be read stay in the list.
            if (!_isClosed && !_closingDraft) await ShowPreviewAsync();
            if (!complete && !_showPreview && !_isClosed && !_closingDraft) WorkflowMoreButton.Focus(FocusState.Keyboard);
        }
    }

    private async void WizardDone_Click(object sender, RoutedEventArgs args) => await SaveAndCloseAsync();

    /// <summary>
    /// Before analysis: where the media goes (context), the one-line status, the pending sources and what the
    /// footer says. Chosen sources are analysed right away; only sources left from an earlier session or a
    /// paused analysis wait here for “开始分析”.
    /// </summary>
    private void UpdateStaging(bool review, int remaining)
    {
        var context = _playlistId is not null ? GetString("MediaImport_ContextPlaylist", "Media added here is also added to the current playlist.")
            : _relatedOwnerItemId is not null ? GetString("MediaImport_ContextRelated", "Videos added here are linked to the current movie or season.")
            : null;
        SelectedTypeSummary.Text = context ?? string.Empty;
        SelectedTypeSummary.Visibility = review || context is null ? Visibility.Collapsed : Visibility.Visible;
        // With no sources yet the drop zone itself says what to do.
        StagingHeadline.Visibility = review || _wizard.Sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        StagingHeadlineText.Text = _wizard.Sources.Count == 0
            ? GetString("MediaImport_HeadlineEmpty", "Drop files or folders here, or choose sources")
            : _wizard.CanSelectType
                ? string.Format(CultureInfo.CurrentCulture, GetString("MediaImport_HeadlinePendingTypeFormat", "{0} sources waiting for analysis · Choose the import type first"), remaining)
                : string.Format(CultureInfo.CurrentCulture, GetString("MediaImport_HeadlinePendingFormat", "{0} sources waiting for analysis"), remaining);
        PendingSourcesSection.Visibility = _wizard.Sources.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PendingSourcesCount.Text = _wizard.Sources.Count.ToString(CultureInfo.CurrentCulture);
        if (!review)
        {
            CommitScopeText.Visibility = _breakpoint == UiBreakpoint.Compact ? Visibility.Collapsed : Visibility.Visible;
            CommitScopeText.Text = _wizard.Sources.Count == 0
                ? GetString("MediaImport_ScopeNoSources", "After adding sources, nothing is read until you start the analysis.")
                : GetString("MediaImport_ScopeBeforeAnalysis", "Analysis only reads file information; it writes nothing to the library and does not change files.");
        }
    }

    /// <summary>Lights up the drop zone while files are dragged over the window.</summary>
    private void SetDropHighlight(bool on)
    {
        DropZoneOutline.Stroke = (Brush)Microsoft.UI.Xaml.Application.Current.Resources[on ? "KoukeiAccentBrush" : "KoukeiStrokeStrongBrush"];
        DropZoneOutline.Fill = (Brush)Microsoft.UI.Xaml.Application.Current.Resources[on ? "KoukeiAccentSoftBrush" : "KoukeiSurfaceBrush"];
    }

    private void UpdateWizardUi()
    {
        var review = _wizard.HasAnalyzed || _session.HasItems;
        _wizard.Step = review ? MediaImportWizardStep.Review : MediaImportWizardStep.Sources;
        var busy = WizardBusy || _isPickerOpen || _closingDraft || !_draftReady;
        var queue = review && !_showEditor;
        var remaining = _wizard.Sources.Count(source => source.State is not (MediaImportSourceState.Completed or MediaImportSourceState.Skipped));
        var awaiting = remaining > 0 || _session.PreparingCount > 0;
        WorkspacePresenter.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
        StagingScroller.Visibility = review ? Visibility.Collapsed : Visibility.Visible;
        if (review && !_displayedReview) SourcesExpander.IsExpanded = false;
        _displayedReview = review;
        ImportBody.RowSpacing = review ? (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace8"] : 0;
        SourcesExpander.IsEnabled = !busy;
        SourceSummaryText.Text = string.Format(GetString("MediaImport_SourceSummary", "Sources: {0} · {1}"), _wizard.Sources.Count, SelectedTypeName);
        TypeChoices.Visibility = _wizard.CanSelectType ? Visibility.Visible : Visibility.Collapsed;
        TypeChoices.IsEnabled = !busy;
        TypeLockedText.Visibility = !_wizard.CanSelectType ? Visibility.Visible : Visibility.Collapsed;
        TypeLockedText.Text = GetString(_preferredCategory is not null ? "MediaImport_EntryTypeLocked" : "MediaImport_TypeLocked/Text", "The default category is set.");
        TypeDescriptionText.Visibility = _wizard.CanSelectType ? Visibility.Visible : Visibility.Collapsed;
        TypeDescriptionText.Text = (_typeOptions.FirstOrDefault(option => option.Category == _wizard.Category))?.Description ?? string.Empty;
        SelectedTypeSummary.Text = string.Format(GetString("MediaImport_DefaultType", "Default type: {0}"), SelectedTypeName);
        SelectedTypeSummary.Visibility = Visibility.Collapsed;
        StageFolderButton.IsEnabled = StageFilesButton.IsEnabled = SourceList.IsEnabled = SourceAttentionList.IsEnabled = !busy;
        RetryFailedButton.IsEnabled = ProcessPendingButton.IsEnabled = OpenMetadataEditorButton.IsEnabled = !busy;
        EditorInputHost.IsEnabled &= !busy;
        SourcesEmptyState.Visibility = _wizard.Sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StageCommands.Visibility = _wizard.Sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateStaging(review, remaining);
        EmptyStageFolderButton.IsEnabled = EmptyStageFilesButton.IsEnabled = !busy;
        WizardNextButton.Visibility = !_showEditor && !busy && awaiting ? Visibility.Visible : Visibility.Collapsed;
        WizardNextButton.IsEnabled = !busy && (_wizard.Sources.Count > 0 || _session.HasItems);
        WizardNextButton.Content = remaining > 0 ? string.Format(GetString("MediaImport_AnalyzeSources", "Analyze {0} sources"), remaining)
            : _session.PreparingCount > 0 ? GetString("MediaImport_ReadPending", "Read discovered files")
            : _wizard.HasAnalyzed ? GetString("MediaImport_ViewReview", "Review results") : GetString("MediaImport_StartAnalysis", "Analyze sources");
        var showingResults = _session.Phase == MediaImportSessionPhase.Completed && !awaiting;
        WizardDoneButton.Visibility = queue && !busy && (showingResults || !awaiting && !_session.HasItems) ? Visibility.Visible : Visibility.Collapsed;
        FinishEditButton.Visibility = review && _showEditor ? Visibility.Visible : Visibility.Collapsed;
        FinishEditButton.IsEnabled = !busy;
        if (!queue)
        {
            QueueSummary.Visibility = ImportButton.Visibility = Visibility.Collapsed;
            ImportResultSummary.Visibility = ProcessPendingButton.Visibility = RetryFailedButton.Visibility = OpenMetadataEditorButton.Visibility = Visibility.Collapsed;
        }
        ImportButton.IsEnabled &= queue && !busy && !awaiting;
        if (queue && awaiting) ImportButton.Visibility = Visibility.Collapsed;
        if (queue && awaiting && !busy)
        {
            ProcessPendingButton.Visibility = Visibility.Collapsed;
            ProcessPendingButton.Content = remaining > 0 ? GetString("MediaImport_ContinueAnalysis", "Continue analysis") : GetString("MediaImport_ReadPending", "Read discovered files");
            ProcessPendingButton.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiPrimaryButtonStyle"];
        }
        else
        {
            ProcessPendingButton.Content = GetString("MediaImport_ProcessPending/Content", "Process remaining items");
            ProcessPendingButton.Style = null;
        }
        var errors = _wizard.Sources.Where(source => source.CanSkip).ToArray();
        if (SourceAttentionList.ItemsSource is not IEnumerable<MediaImportWizardSource> shown || !shown.SequenceEqual(errors)) SourceAttentionList.ItemsSource = errors;
        SourceAttentionHost.Visibility = queue && !busy && errors.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DiscoveryProgressText.Visibility = queue && _analyzingBatch ? Visibility.Visible : Visibility.Collapsed;
        DiscoveryProgressText.Text = _wizard.CurrentSource is { } current
            ? string.Format(GetString("MediaImport_BatchProgress", "Source {0}/{1}: {2} · Added {3} · Read {4}"), _wizard.BatchSourceIndex, _wizard.BatchSourceCount, current.DisplayName, _coordinator.BatchAddedCount, _coordinator.BatchReadCount)
            : string.Format(GetString("MediaImport_ReadProgress", "Read {0} discovered files"), _coordinator.BatchReadCount);
        ToolTipService.SetToolTip(DiscoveryProgressText, _wizard.CurrentSource?.Path);
        var phaseKey = _session.Phase == MediaImportSessionPhase.Committing ? "Importing"
            : _analyzingBatch ? "Analyzing" : errors.Any(source => source.State == MediaImportSourceState.Failed) ? "SourceAttention"
            : awaiting ? (_wizard.Sources.Any(source => source.State == MediaImportSourceState.Interrupted) ? "Paused" : "Pending") : showingResults ? "Results" : "Ready";
        var phaseText = GetString("MediaImport_Phase" + phaseKey, phaseKey);
        if (ReviewPhaseText.Text != phaseText)
        {
            ReviewPhaseText.Text = phaseText;
            if (queue) FrameworkElementAutomationPeer.FromElement(ReviewPhaseText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        ReviewPhaseText.Visibility = queue && (awaiting || WizardBusy || showingResults) ? Visibility.Visible : Visibility.Collapsed;
        CommitScopeText.Visibility = review && !showingResults && !WizardBusy ? Visibility.Visible : Visibility.Collapsed;
        var scope = _session.GetCommitScope();
        CommitScopeText.Text = _showEditor ? GetString("MediaImport_EditingScope", "Editing this item · Finish to return to the queue") : awaiting ? GetString("MediaImport_ScopeBlocked", "Finish or skip the remaining source analysis before importing.")
            : scope.Count == 0 ? GetString("MediaImport_ScopeEmpty", "No ready items in this scope. Review the issues or adjust the selection.")
            : string.Format(GetString(_session.CheckedGroupIds.Count > 0 ? "MediaImport_ScopeSelected" : "MediaImport_ScopeAll", "Will import {0} ready items"), scope.Count);
        var hidden = _session.CheckedGroupIds.Count(id => !_session.VisibleGroups.Any(group => group.Id == id));
        if (!_showEditor && !awaiting && hidden > 0) CommitScopeText.Text += string.Format(GetString("MediaImport_HiddenSelection", " · {0} selected outside this view"), hidden);
        StopButton.Visibility = WizardBusy ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Content = GetString(_session.Phase == MediaImportSessionPhase.Committing ? "MediaImport_StopImport" : "MediaImport_StopAnalysis", "Stop");
        WorkflowMoreButton.IsEnabled = !busy;
        FileStatisticsMenu.Visibility = queue && _session.HasItems ? Visibility.Visible : Visibility.Collapsed;
        EmptyAddFilesButton.IsEnabled = EmptyAddFolderButton.IsEnabled = EmptyReviewSourcesButton.IsEnabled = AddFilesButton.IsEnabled = AddFolderButton.IsEnabled = !busy;
        UpdateWizardLayout();
    }

    private void UpdateWizardLayout()
    {
        WizardStepTitle.Text = WorkspaceTitle;
        if (ImportBody.ActualHeight > 0)
        {
            var allowance = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiImportSourceHeaderAllowance"];
            var available = Math.Max(0, ImportBody.ActualHeight - allowance);
            StagingScroller.MaxHeight = available + allowance;
        }
        // The column before analysis is centred and no wider than the design allows.
        if (ImportBody.ActualWidth > 0)
        {
            SourcesPage.Width = Math.Min((double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiImportStagingMaxWidth"], ImportBody.ActualWidth);
        }
        // A short window keeps the type and the pickers in view: the drop zone loses its illustration.
        if (ImportBody.ActualHeight > 0)
        {
            var resources = Microsoft.UI.Xaml.Application.Current.Resources;
            var shortBody = ImportBody.ActualHeight < (double)resources["KoukeiImportCompactDropBodyHeight"];
            DropArtwork.Visibility = shortBody ? Visibility.Collapsed : Visibility.Visible;
            SourcesEmptyState.Padding = (Thickness)resources[shortBody ? "KoukeiImportCompactDropPadding" : "KoukeiImportDropPadding"];
        }
        EditorIdentity.Visibility = _breakpoint == UiBreakpoint.Compact ? Visibility.Collapsed : Visibility.Visible;
        ImportList_SizeChanged(this, null!);
    }

    private void ImportList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ToolbarRoot is null || CandidateSearchBox is null) return;
        var compact = ToolbarRoot.ActualWidth < (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceFormTwoColumnWidth"];
        MergeButton.Visibility = RetryButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactMergeMenu.Visibility = CompactRetryMenu.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        CompactMergeMenu.IsEnabled = MergeButton.IsEnabled;
        CompactRetryMenu.IsEnabled = RetryButton.IsEnabled;
        CompactMergeMenu.Text = GetString("MediaImport_MergeLabel/Text", "Combine…");
        CompactRetryMenu.Text = GetString("MediaImport_RetryLabel/Text", "Analyze again");
        var narrowList = ToolbarRoot.ActualWidth < (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiWorkspaceToolbarStackWidth"];
        SearchColumn.MinWidth = 0;
        SearchColumn.MaxWidth = double.PositiveInfinity;
        Grid.SetColumn(StatusFilter, narrowList ? 1 : 3);
        Grid.SetRow(CandidateSearchBox, narrowList ? 1 : 0);
        Grid.SetRow(BatchCommandHost, narrowList ? 2 : 1);
        Grid.SetColumn(CandidateSearchBox, narrowList ? 0 : compact ? 1 : 2);
        Grid.SetColumnSpan(CandidateSearchBox, narrowList ? 4 : compact ? 2 : 1);
        AddFolderButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        AddFilesButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactSourceButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        CompactSourceButton.IsEnabled = !WizardBusy && !_isPickerOpen && !_closingDraft;
    }
    private void ReleaseWizard()
    {
        _wizard.Sources.CollectionChanged -= WizardSources_CollectionChanged;
        foreach (var source in _observedSources) source.PropertyChanged -= WizardSource_Changed;
        _observedSources.Clear();
    }
}
