using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Controls;
using Koukei.UI.Dialogs;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Koukei.UI;

/// <summary>A single-instance, modeless workspace for local media import.</summary>
public sealed partial class MediaImportWindow : Window
{
    private static MediaImportWindow? _current;
    private readonly TaskCompletionSource<DirectMediaImportResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ResourceLoader _resources = new();
    private readonly MediaImportSessionViewModel _session = new();
    private readonly HashSet<MediaFileArtwork> _realizedArtwork = [];
    private readonly MediaImportSessionCoordinator _coordinator;
    private readonly MediaLibraryItemKind _requestedFamily;
    private readonly MediaLibraryCategory? _preferredCategory;
    private readonly Guid? _playlistId;
    private readonly Guid? _relatedOwnerItemId;
    private bool _loadingEditor;
    private bool _isClosed;
    private bool _isClosing;
    private bool _isPickerOpen;
    private bool _allowClose;
    private bool _uiUpdateQueued;
    private long _lastSummaryAnnouncement;
    private bool _wasCanceled;
    private bool _openMetadataEditorAfterClose;
    private bool _returnFocusAfterClose;
    private bool _showEditor;

    private readonly Dictionary<Guid, double> _editorScrollOffsets = [];
    private readonly Dictionary<Guid, int> _editorSections = [];
    private double _queueScrollOffset;
    private UiBreakpoint _breakpoint = UiBreakpoint.Expanded;

    private MediaImportWindow(
        MediaLibraryItemKind requestedFamily,
        MediaLibraryCategory? preferredCategory,
        Guid? playlistId,
        Guid? relatedOwnerItemId)
    {
        _requestedFamily = requestedFamily;
        _preferredCategory = preferredCategory;
        _playlistId = playlistId;
        _relatedOwnerItemId = relatedOwnerItemId;
        _wizard = new MediaImportWizard(requestedFamily, preferredCategory);

        InitializeComponent();
        WindowOwnership.AttachToMainWindow(this);
        Title = WorkspaceTitle;
        AppWindow.Title = Title;
        ImportTitleBar.Title = Title;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(ImportTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        ApplyInitialWindowBounds();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
            presenter.IsResizable = true;
        }
        AppWindow.Changed += MediaImportWindow_AppWindowChanged;
        WindowRoot.Loaded += WindowRoot_Loaded;

        _coordinator = new MediaImportSessionCoordinator(
            _session,
            App.Services.GetRequiredService<LocalMediaImportProbeService>(),
            App.Services.GetRequiredService<IServiceScopeFactory>(),
            App.Services.GetRequiredService<MediaContentChangeNotifier>(),
            requestedFamily,
            preferredCategory,
            playlistId,
            relatedOwnerItemId,
            App.Services.GetRequiredService<IApplicationText>());

        WindowRoot.RequestedTheme = ThemeHelper.RootTheme;
        ThemeHelper.ThemeChanged += ThemeHelper_ThemeChanged;
        AppWindow.Closing += MediaImportWindow_Closing;
        Closed += MediaImportWindow_Closed;
        _session.PropertyChanged += Session_PropertyChanged;
        _session.Groups.CollectionChanged += Groups_CollectionChanged;
        GroupList.ItemsSource = _session.VisibleGroups;
        InitializeOptions();
        InitializeWizard();
        InitializeWorkflow();
        UpdateUi();
    }

    public static Task<DirectMediaImportResult> ShowAsync(
        MediaImportWindowStartMode startMode = MediaImportWindowStartMode.None,
        MediaLibraryItemKind family = MediaLibraryItemKind.Unknown,
        MediaLibraryCategory? defaultCategory = null,
        Guid? playlistId = null,
        Guid? relatedOwnerItemId = null)
    {
        var window = _current;
        if (window is null || window._isClosed)
        {
            window = new MediaImportWindow(family, defaultCategory, playlistId, relatedOwnerItemId);
            _current = window;
        }
        else if (!window.ContextMatches(family, defaultCategory, playlistId, relatedOwnerItemId))
        {
            return SwitchImportContextAsync(window, startMode, family, defaultCategory, playlistId, relatedOwnerItemId);
        }

        window.Activate();
        if (startMode != MediaImportWindowStartMode.None)
        {
            var captured = window;
            captured.DispatcherQueue.TryEnqueue(async () =>
            {
                if (!captured._isClosed)
                    await captured.PickAndAnalyzeAsync(startMode, closeEmptyAfterCancel: true);
            });
        }
        return window._completion.Task;
    }

    public static async Task<DirectMediaImportResult> ShowFolderScanAsync(string path)
    {
        path = Path.GetFullPath(path);
        if (_current is { _isClosed: false } previous &&
            !previous.ContextMatches(MediaLibraryItemKind.Unknown, null, null, null))
        {
            if (!await previous.SaveAndCloseAsync(returnFocusToMainWindow: false))
                return await previous._completion.Task;
        }
        var completion = ShowAsync();
        var window = _current!;
        await window.EnsureDraftRestoredAsync();
        if (window._isClosed) return await completion;
        if (window.WizardBusy || window._isPickerOpen || window._closingDraft)
        {
            window.ShowMessage(window.GetString("MediaImport_ScanBusy", "Finish or stop the current operation, then scan the folder again."), InfoBarSeverity.Warning);
            return await completion;
        }
        window.SaveCurrent();
        window._wizard.StageScanFolder(path);
        window.UpdateUi();
        window.ScheduleDraftSave();
        // The scan goes straight into the preview, like any other source.
        await window.AnalyzeSourcesAsync();
        return await completion;
    }

    private bool ContextMatches(
        MediaLibraryItemKind family,
        MediaLibraryCategory? category,
        Guid? playlistId,
        Guid? relatedOwnerId) =>
        _requestedFamily == family && _preferredCategory == category &&
        _playlistId == playlistId && _relatedOwnerItemId == relatedOwnerId;

    // In effective pixels; the helper scales to the display and keeps the window inside its work area.
    private void ApplyInitialWindowBounds() =>
        WindowOwnership.MoveAndResizeOnMainWindowDisplay(this, new SizeInt32(1200, 760));

    private void MediaImportWindow_AppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidPresenterChange || args.DidSizeChange)
        {
            ApplyMinimumWindowSize();
        }
    }

    private async void WindowRoot_Loaded(object sender, RoutedEventArgs e) { ApplyMinimumWindowSize(); await EnsureDraftRestoredAsync(); }

    private void ApplyMinimumWindowSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        var clientSize = AppWindow.ClientSize;
        if (clientSize.Width <= 0 || clientSize.Height <= 0)
        {
            return;
        }

        var rasterizationScale = WindowRoot.XamlRoot?.RasterizationScale ?? 1d;
        var nonClientWidth = Math.Max(0, AppWindow.Size.Width - clientSize.Width);
        var nonClientHeight = Math.Max(0, AppWindow.Size.Height - clientSize.Height);
        var minimumWidth = (int)Math.Ceiling(
            ResponsiveLayout.MediaImportWindowMinimumWidth * rasterizationScale) + nonClientWidth;
        var minimumHeight = (int)Math.Ceiling(
            ResponsiveLayout.MediaImportWindowMinimumHeight * rasterizationScale) + nonClientHeight;

        if (presenter.PreferredMinimumWidth != minimumWidth)
        {
            presenter.PreferredMinimumWidth = minimumWidth;
        }

        if (presenter.PreferredMinimumHeight != minimumHeight)
        {
            presenter.PreferredMinimumHeight = minimumHeight;
        }
    }

    private void InitializeOptions()
    {
        StatusFilter.ItemsSource = new[]
        {
            new DisplayOption<MediaImportGroupFilter>(MediaImportGroupFilter.All, GetString("MediaImport_FilterAll", "All statuses")),
            new DisplayOption<MediaImportGroupFilter>(MediaImportGroupFilter.Ready, GetString("MediaImport_FilterReady", "Ready")),
            new DisplayOption<MediaImportGroupFilter>(MediaImportGroupFilter.Attention, GetString("MediaImport_FilterAttention", "Needs attention")),
            new DisplayOption<MediaImportGroupFilter>(MediaImportGroupFilter.Completed, GetString("MediaImport_FilterCompleted", "Completed")),
            new DisplayOption<MediaImportGroupFilter>(MediaImportGroupFilter.Ignored, GetString("MediaImport_FilterIgnored", "Not adding")),
            new DisplayOption<MediaImportGroupFilter>(MediaImportGroupFilter.Added, GetString("MediaImport_ViewAdded", "Added this time"))
        };
        StatusFilter.SelectedIndex = 0;
        RelatedKindComboBox.ItemsSource = new[]
        {
            Related(MediaRelatedVideoKind.Trailer, "MediaImport_RelatedTrailer", "Trailer"),
            Related(MediaRelatedVideoKind.Teaser, "MediaImport_RelatedTeaser", "Teaser"),
            Related(MediaRelatedVideoKind.Featurette, "MediaImport_RelatedFeaturette", "Featurette"),
            Related(MediaRelatedVideoKind.BehindTheScenes, "MediaImport_RelatedBehindScenes", "Behind the scenes"),
            Related(MediaRelatedVideoKind.Interview, "MediaImport_RelatedInterview", "Interview"),
            Related(MediaRelatedVideoKind.DeletedScene, "MediaImport_RelatedDeletedScene", "Deleted scene"),
            Related(MediaRelatedVideoKind.Clip, "MediaImport_RelatedClip", "Clip"),
            Related(MediaRelatedVideoKind.Other, "MediaImport_RelatedOther", "Other")
        };
    }

    private DisplayOption<MediaRelatedVideoKind> Related(MediaRelatedVideoKind value, string key, string fallback) =>
        new(value, GetString(key, fallback));

    private async void AddFilesButton_Click(object sender, RoutedEventArgs e) =>
        await PickAndAnalyzeAsync(MediaImportWindowStartMode.Files, closeEmptyAfterCancel: false);

    private async void AddFolderButton_Click(object sender, RoutedEventArgs e) =>
        await PickAndAnalyzeAsync(MediaImportWindowStartMode.Folder, closeEmptyAfterCancel: false);

    /// <summary>Chosen sources are analysed right away: the window goes straight to the preview.</summary>
    private async Task PickAndAnalyzeAsync(MediaImportWindowStartMode mode, bool closeEmptyAfterCancel)
    {
        await StartPickerAsync(mode, closeEmptyAfterCancel);
        if (!_isClosed && !_closingDraft && _wizard.HasPendingSources) await AnalyzeSourcesAsync();
    }

    private async Task StartPickerAsync(MediaImportWindowStartMode mode, bool closeEmptyAfterCancel)
    {
        if (_isClosed || _isPickerOpen || WizardBusy) return;
        await EnsureDraftRestoredAsync();
        if (!_draftReady || _closingDraft || _session.IsDiscovering) return;
        _isPickerOpen = true;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            if (mode == MediaImportWindowStartMode.Files)
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List,
                    SuggestedStartLocation = _requestedFamily == MediaLibraryItemKind.Audio
                        ? PickerLocationId.MusicLibrary
                        : PickerLocationId.VideosLibrary
                };
                foreach (var extension in GetExtensions(_wizard.EffectiveFamily).OrderBy(value => value))
                    picker.FileTypeFilter.Add(extension);
                InitializePicker(picker);
                var files = await picker.PickMultipleFilesAsync();
                if (files is { Count: > 0 })
                    foreach (var file in files) StageSource(file.Path, false);
                else if (closeEmptyAfterCancel && !_session.HasItems && _wizard.Sources.Count == 0) CloseAsCanceled();
                return;
            }

            var folderPicker = new FolderPicker
            {
                SuggestedStartLocation = _requestedFamily == MediaLibraryItemKind.Audio
                    ? PickerLocationId.MusicLibrary
                    : PickerLocationId.VideosLibrary
            };
            folderPicker.FileTypeFilter.Add("*");
            InitializePicker(folderPicker);
            var folder = await folderPicker.PickSingleFolderAsync();
            if (folder is not null)
                StageSource(folder.Path, true);
            else if (closeEmptyAfterCancel && !_session.HasItems && _wizard.Sources.Count == 0)
                CloseAsCanceled();
        }
        catch (OperationCanceledException)
        {
            if (closeEmptyAfterCancel && !_session.HasItems && _wizard.Sources.Count == 0) CloseAsCanceled();
        }
        catch (Exception exception)
        {
            ShowMessage(string.Format(
                CultureInfo.CurrentCulture,
                GetString("MediaImport_AddFailed", "Could not add media: {0}"),
                exception.Message), InfoBarSeverity.Error);
        }
        finally
        {
            _isPickerOpen = false;
            if (!_isClosed) UpdateUi();
        }
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        if (_wizard.Step != MediaImportWizardStep.Review || _showEditor || WizardBusy || _wizard.HasPendingSources) return;
        SaveCurrent();
        if (_session.IsDiscovering || _session.PreparingCount > 0)
        {
            ShowMessage(GetString("MediaImport_WaitForAnalysis", "Wait for the current media analysis to finish."), InfoBarSeverity.Informational);
            return;
        }
        // Ready items go to the preview library first; nothing reaches the library until they are added there.
        if (_session.GetCommitScope().Count == 0 && PreviewHasItems) { ShowPreviewPage(); return; }
        await ShowPreviewAsync();
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        _wasCanceled = true;
        _wizard.Stop();
        _coordinator.Stop();
        ShowMessage(GetString("MediaImport_StopPending", "Stopping after the current file transaction finishes."), InfoBarSeverity.Informational);
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e) => await RetrySelectedAsync();

    private async Task RetrySelectedAsync()
    {
        if (!SelectionActions().CanRetry) return;
        SaveCurrent();
        var groups = SelectedGroups().Where(group => !group.IsIgnored && !group.IsPreparing).ToArray();
        await _coordinator.RetryAsync(groups);
        UpdateUi();
    }

    private async void RetryFailedButton_Click(object sender, RoutedEventArgs e)
    {
        await _coordinator.RetryAsync(_session.Groups.Where(group => group.NeedsAttention));
        foreach (var group in _session.Groups.Where(group => group.MetadataState is MediaImportMetadataState.Failed or MediaImportMetadataState.Interrupted))
        { group.MetadataState = MediaImportMetadataState.None; group.MetadataJobId = null; }
        await ScheduleMetadataAsync();
        UpdateUi();
    }

    private async void MergeButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectionActions().CanMerge)
            await ShowMergeDialogAsync(SelectedGroups().ToArray(), MediaImportMergeMode.SameVersion);
    }

    private async Task ShowMergeDialogAsync(
        IReadOnlyList<MediaImportGroupViewModel> groups,
        MediaImportMergeMode suggestedMode)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        if (groups.Count < 2)
        {
            ShowMessage(GetString("MediaImport_SelectMergeItems", "Select at least two compatible items to combine."), InfoBarSeverity.Informational);
            return;
        }
        if (groups.Select(group => group.DetectedKind).Distinct().Count() != 1)
        {
            ShowMessage(GetString("MediaImport_MergeFamilyMismatch", "Audio and video items cannot be combined."), InfoBarSeverity.Warning);
            return;
        }

        var sameVersion = new RadioButton
        {
            Content = GetString("MediaImport_MergeSameVersion", "One version with multiple parts"),
            IsChecked = suggestedMode == MediaImportMergeMode.SameVersion
        };
        var differentVersions = new RadioButton
        {
            Content = GetString("MediaImport_MergeDifferentVersions", "One media item with different versions"),
            IsChecked = suggestedMode == MediaImportMergeMode.DifferentVersions
        };
        var result = await new ContentDialog
        {
            XamlRoot = WindowRoot.XamlRoot,
            Title = GetString("MediaImport_MergeDialogTitle", "Combine selected media"),
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = GetString("MediaImport_MergeDescription", "Changes media grouping only; source files are not joined or modified."),
                        TextWrapping = TextWrapping.Wrap
                    },
                    sameVersion, differentVersions
                }
            },
            PrimaryButtonText = GetString("MediaImport_MergeConfirm", "Combine"),
            CloseButtonText = GetString("Common_CancelButton/Content", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        }.ShowAsync();
        if (result != ContentDialogResult.Primary) return;
        SaveCurrent();
        var merged = _coordinator.Merge(
            groups,
            differentVersions.IsChecked == true ? MediaImportMergeMode.DifferentVersions : MediaImportMergeMode.SameVersion);
        if (merged is not null)
        {
            GroupList.SelectedItems.Clear();
            GroupList.SelectedItem = merged;
            OpenGroupEditor(merged);
        }
        UpdateUi();
    }

    private async void SplitButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SelectionActions().CanSplit) return;
        if (GroupList.SelectedItem is not MediaImportGroupViewModel group) return;
        SaveCurrent();
        var created = _coordinator.Split(group);
        foreach (var item in created) await _coordinator.PrepareAlbumAsync(item);
        _coordinator.ValidateAll();
        GroupList.SelectedItem = created.FirstOrDefault();
        if (created.FirstOrDefault() is { } first) OpenGroupEditor(first);
        UpdateUi();
    }

    private async void AlbumBatch_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrent();
        var groups = SelectedGroups().Where(group => group.Category == MediaLibraryCategory.Music && !group.IsCompleted).ToArray();
        if (groups.Length == 0) return;
        var picker = new Koukei.UI.Controls.MediaCollectionTargetPicker();
        var first = groups[0];
        picker.SetTarget(first.ExistingAlbumId, first.NewAlbumDraftId, first.NewAlbumName ?? first.Album);
        var dialog = new ContentDialog
        {
            XamlRoot = WindowRoot.XamlRoot,
            Title = GetString("Album_BatchTitle", "Set album"),
            Content = new Koukei.UI.Controls.KoukeiDialogScaffold { Body = picker },
            PrimaryButtonText = GetString("Metadata_Common_Save", "Save"),
            CloseButtonText = GetString("Metadata_Common_Cancel", "Cancel"),
            IsPrimaryButtonEnabled = picker.IsValid,
            DefaultButton = ContentDialogButton.Primary
        };
        picker.TargetChanged += (_, _) => dialog.IsPrimaryButtonEnabled = picker.IsValid;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        using (_session.DeferRefresh())
        {
            foreach (var group in groups)
            {
                group.ExistingAlbumId = picker.ExistingId;
                group.NewAlbumDraftId = picker.DraftId;
                group.NewAlbumName = picker.DraftName;
                group.Album = picker.SelectedName;
                group.EditedFields.UnionWith(["Album", "AlbumTarget"]);
                _coordinator.ValidateGroup(group);
            }
        }
        if (_session.SelectedGroup is { } current) LoadCurrent(current);
    }

    private void IgnoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SelectionActions().CanIgnore) return;
        SaveCurrent();
        var groups = SelectedGroups().Where(group => !group.IsCompleted && !group.IsPreparing && !group.IsIgnored).ToArray();
        _coordinator.Ignore(groups);
        if (_session.SelectedGroup is { } selected && groups.Contains(selected)) LoadCurrent(selected);
        UpdateUi();
        RestoreQueueFocusIfSelectionCleared();
    }

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SelectionActions().CanRestore) return;
        var groups = SelectedGroups().Where(group => group.IsIgnored).ToArray();
        await _coordinator.RestoreIgnoredAsync(groups);
        if (_session.SelectedGroup is { } selected && groups.Contains(selected)) LoadCurrent(selected);
        UpdateUi();
        RestoreQueueFocusIfSelectionCleared();
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SelectionActions().CanRemove) return;
        _coordinator.Remove(SelectedGroups());
        UpdateUi();
        RestoreQueueFocusIfSelectionCleared();
    }

    private void RestoreQueueFocusIfSelectionCleared()
    {
        // A flyout must not return focus to the now-hidden batch commands.
        if (SelectedGroups().Any()) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed) return;
            if (_session.HasItems) GroupList.Focus(FocusState.Programmatic);
            else EmptyAddFilesButton.Focus(FocusState.Programmatic);
        });
    }

    private async void ReviewSuggestionButton_Click(object sender, RoutedEventArgs e)
    {
        var suggestion = _session.GroupingSuggestions.FirstOrDefault();
        if (suggestion is null) return;
        var groups = _session.Groups.Where(group => suggestion.GroupIds.Contains(group.Id)).ToArray();
        GroupList.SelectedItems.Clear();
        foreach (var group in groups) GroupList.SelectedItems.Add(group);
        await ShowMergeDialogAsync(groups, suggestion.SuggestedMode);
        _session.DismissSuggestion(suggestion);
        UpdateUi();
    }

    private void DismissSuggestionButton_Click(object sender, RoutedEventArgs e)
    {
        var suggestion = _session.GroupingSuggestions.FirstOrDefault();
        if (suggestion is not null) _session.DismissSuggestion(suggestion);
        UpdateUi();
    }

    private void GroupingSuggestionBar_CloseButtonClick(InfoBar sender, object args) =>
        DismissSuggestionButton_Click(sender, new RoutedEventArgs());

    private async void ChooseTargetButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrent();
        var group = _session.SelectedGroup;
        if (group is null) return;
        var mode = group.Intent == MediaImportIntent.Related
            ? MediaImportTargetPickerMode.RelatedOwner
            : MediaImportTargetPickerMode.Version;
        var dialog = new MediaImportTargetPickerDialog(mode, group.DetectedKind, group.Category)
        {
            XamlRoot = WindowRoot.XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || dialog.Selection is null) return;
        group.TargetItemId = dialog.Selection.Id;
        group.TargetDisplayName = dialog.Selection.Name;
        TargetTextBox.Text = dialog.Selection.Name;
        _coordinator.ValidateGroup(group);
        UpdateUi();
    }

    private async void ProcessPendingButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrent();
        _session.ResumePending();
        StatusFilter.SelectedIndex = 0;
        if (_wizard.HasPendingSources || _session.PreparingCount > 0) await AnalyzeSourcesAsync();
        UpdateUi();
    }

    private async void OpenMetadataEditorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator.AffectedItemIds.Count == 0) return;
        _openMetadataEditorAfterClose = true;
        if (!await SaveAndCloseAsync()) _openMetadataEditorAfterClose = false;
    }

    private void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_synchronizingSelection || _session.IsRefreshingView) return;
        foreach (var group in e.AddedItems.OfType<MediaImportGroupViewModel>()) _session.CheckedGroupIds.Add(group.Id);
        foreach (var group in e.RemovedItems.OfType<MediaImportGroupViewModel>()) _session.CheckedGroupIds.Remove(group.Id);
        ScheduleDraftSave(); UpdateUi();
    }

    private void QueueItemEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MediaImportGroupViewModel group }) return;
        OpenGroupEditor(group);
    }

    private void GroupList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Space remains native checkbox selection; Enter opens the focused row.
        if (e.Key != Windows.System.VirtualKey.Enter ||
            FocusManager.GetFocusedElement(WindowRoot.XamlRoot) is not ListViewItem { Content: MediaImportGroupViewModel group }) return;
        OpenGroupEditor(group);
        e.Handled = true;
    }

    private void OpenGroupEditor(MediaImportGroupViewModel group)
    {
        if (WizardBusy) return;
        _wizard.Step = MediaImportWizardStep.Review;
        if (_showEditor)
        {
            // Commit the focused editor before rebinding. A focused TextBox can
            // otherwise scroll its caret into view after the saved offset is restored.
            BackToQueueButton.Focus(FocusState.Programmatic);
            RememberEditorScroll();
        }
        else _queueScrollOffset = FindScrollViewer(GroupList)?.VerticalOffset ?? 0;
        SaveCurrent();
        _session.SelectedGroup = group;
        _showEditor = true;
        LoadCurrent(group);
        ImportEditor.SelectedIndex = group.IsImported ? AdvancedEditorSection : _editorSections.GetValueOrDefault(group.Id);
        UpdateUi();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || !_showEditor || !ReferenceEquals(_session.SelectedGroup, group)) return;
            EditorHost.UpdateLayout();
            ActiveEditorScrollViewer.ChangeView(null, _editorScrollOffsets.GetValueOrDefault(group.Id), null, disableAnimation: true);
            if (group.NeedsAttention) FocusImportIssue(group);
            else BackToQueueButton.Focus(FocusState.Keyboard);
        });
    }

    private ScrollViewer ActiveEditorScrollViewer => ImportEditor.CurrentScrollViewer ?? EditorScrollViewer;

    private void RememberEditorScroll()
    {
        if (_session.SelectedGroup is { } group)
        {
            _editorScrollOffsets[group.Id] = ActiveEditorScrollViewer.VerticalOffset;
            _editorSections[group.Id] = ImportEditor.SelectedIndex;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, index)) is { } child) return child;
        return null;
    }

    private void PreviousItemButton_Click(object sender, RoutedEventArgs e) => MoveEditor(-1);
    private void NextItemButton_Click(object sender, RoutedEventArgs e) => MoveEditor(1);

    private void MoveEditor(int offset)
    {
        if (_session.SelectedGroup is not { } group) return;
        var index = _session.VisibleGroups.IndexOf(group);
        var target = index + offset;
        if (index >= 0 && target >= 0 && target < _session.VisibleGroups.Count)
            OpenGroupEditor(_session.VisibleGroups[target]);
    }

    private void UpdateWorkspaceMode()
    {
        if (_session.SelectedGroup is null || !_session.Groups.Contains(_session.SelectedGroup)) _showEditor = false;
        var hasItems = _session.HasItems;
        ImportWorkspace.Breakpoint = _breakpoint;
        ImportWorkspace.ActiveView = _showEditor ? MediaWorkspaceView.Editor : MediaWorkspaceView.List;
        ToolbarRoot.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceGrid.RowSpacing = GroupingSuggestionBar.IsOpen ? (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace12"] : 0;
        var index = _session.SelectedGroup is { } selected ? _session.VisibleGroups.IndexOf(selected) : -1;
        PreviousItemButton.IsEnabled = index > 0;
        NextItemButton.IsEnabled = index >= 0 && index + 1 < _session.VisibleGroups.Count;
        EditorPositionText.Text = index >= 0
            ? string.Format(CultureInfo.CurrentCulture, GetString("MediaImport_EditorPosition", "{0} of {1}"), index + 1, _session.VisibleGroups.Count)
            : GetString("MediaImport_OutsideFilter", "Outside filter");
    }

    private void CollectionTargetChanged(object? sender, EventArgs e)
    {
        if (_loadingEditor) return;
        _session.SelectedGroup?.EditedFields.Add("CollectionName"); SaveCurrent(); UpdateUi();
    }

    private void AlbumTargetChanged(object? sender, EventArgs e)
    {
        if (_loadingEditor) return;
        if (_session.SelectedGroup is { NewAlbumDraftId: { } id } current && current.NewAlbumName != AlbumTargetPicker.DraftName &&
            AlbumTargetPicker.DraftId == id && _session.Groups.Any(g => g.Id != current.Id && g.NewAlbumDraftId == id))
            AlbumTargetPicker.SetTarget(null, Guid.NewGuid(), AlbumTargetPicker.DraftName);
        _session.SelectedGroup?.EditedFields.UnionWith(["AlbumTarget", "Album"]);
        SaveCurrent(); UpdateUi();
    }

    private void LoadCurrent(MediaImportGroupViewModel group)
    {
        if (_identifyItemId != group.ResultMediaItemId) ReleaseIdentify();
        _loadingEditor = true;
        try
        {
            EditingTitle.Text = group.Title;
            EditorArtwork.DataContext = group;
            EditingPath.Text = group.Files.FirstOrDefault()?.Path ?? string.Empty;
            ToolTipService.SetToolTip(EditingPath, EditingPath.Text);
            IntentComboBox.ItemsSource = CreateIntentOptions(group);
            IntentComboBox.SelectedItem = ((IEnumerable<DisplayOption<MediaImportIntent>>)IntentComboBox.ItemsSource)
                .FirstOrDefault(option => option.Value == group.Intent);
            var categories = MediaLibraryCategoryOption.CreateForFamily(group.DetectedKind)
                .Where(option => _preferredCategory is null || option.Category == _preferredCategory)
                .ToArray();
            CategoryComboBox.ItemsSource = categories;
            CategoryComboBox.SelectedItem = categories.FirstOrDefault(option => option.Category == group.Category);
            TitleTextBox.Text = group.Title;
            SetNumber(YearNumberBox, group.ProductionYear);
            ArtistTextBox.Text = group.Artist ?? string.Empty;
            AlbumArtistTextBox.Text = group.AlbumArtist ?? string.Empty;
            SetNumber(AlbumYearNumberBox, group.AlbumYear);
            AlbumTextBox.Text = group.Album ?? string.Empty;
            AlbumTargetPicker.SetTarget(group.ExistingAlbumId, group.NewAlbumDraftId, group.NewAlbumName ?? group.Album);
            AlbumTargetPicker.Visibility = group.Category == MediaLibraryCategory.Music ? Visibility.Visible : Visibility.Collapsed;
            AlbumTextBox.Visibility = group.Category == MediaLibraryCategory.Music ? Visibility.Collapsed : Visibility.Visible;
            SeriesTextBox.Text = group.CollectionName ?? string.Empty;
            CollectionTargetPicker.Kind = group.Category switch { MediaLibraryCategory.Movie => MediaCollectionKind.MovieSeries, MediaLibraryCategory.AudioBook => MediaCollectionKind.AudioBookSeries, MediaLibraryCategory.RadioEpisode => MediaCollectionKind.Radio, _ => MediaCollectionKind.TvSeries };
            CollectionTargetPicker.AllowNone = group.Category != MediaLibraryCategory.TvEpisode;
            CollectionTargetPicker.SetTarget(group.ExistingCollectionId, group.NewCollectionDraftId, group.CollectionName);
            SeasonNameTextBox.Text = group.SeasonName ?? string.Empty;
            SetNumber(SeasonNumberBox, group.ParentIndexNumber);
            SetNumber(EpisodeNumberBox, group.IndexNumber);
            TargetTextBox.Text = group.TargetDisplayName ?? string.Empty;
            RelatedKindComboBox.SelectedItem = ((IEnumerable<DisplayOption<MediaRelatedVideoKind>>)RelatedKindComboBox.ItemsSource)
                .FirstOrDefault(option => option.Value == group.RelatedVideoKind);
            VersionsList.ItemsSource = group.Versions;
            RefreshEditorVisibility(group);
            RefreshFileFacts(group);
            RefreshImportFiles(group);
            RefreshImportImages(group);
        }
        finally
        {
            _loadingEditor = false;
        }
    }

    private IReadOnlyList<DisplayOption<MediaImportIntent>> CreateIntentOptions(MediaImportGroupViewModel group)
    {
        if (_relatedOwnerItemId is not null)
            return [new(MediaImportIntent.Related, GetString("MediaImport_IntentRelated", "Related video"))];
        var options = new List<DisplayOption<MediaImportIntent>>
        {
            new(MediaImportIntent.New, GetString("MediaImport_IntentNew", "New media")),
            new(MediaImportIntent.Version, GetString("MediaImport_IntentVersion", "Version of existing media")),
            new(MediaImportIntent.Related, GetString("MediaImport_IntentRelated", "Related video")),
            new(MediaImportIntent.Ignore, GetString("MediaImport_IntentIgnore", "Ignore"))
        };
        if (group.Files.Any(file => file.ExistingMediaItemId is not null))
            options.Insert(1, new(MediaImportIntent.Existing, GetString("MediaImport_IntentExisting", "Use existing media")));
        return options;
    }

    private void SaveCurrent(bool applyIntent = true)
    {
        if (!_showEditor || _loadingEditor || _session.SelectedGroup is not { } group || group.IsImported ||
            _session.Phase == MediaImportSessionPhase.Committing) return;
        using (_session.DeferRefresh())
        {
            group.Title = TitleTextBox.Text.Trim();
            group.ProductionYear = ToNullableInt(YearNumberBox.Value);
            if (AudioFields.Visibility == Visibility.Visible) group.Artist = Normalize(ArtistTextBox.Text);
            if (AlbumArtistTextBox.Visibility == Visibility.Visible) group.AlbumArtist = Normalize(AlbumArtistTextBox.Text);
            if (AlbumYearNumberBox.Visibility == Visibility.Visible) group.AlbumYear = ToNullableInt(AlbumYearNumberBox.Value);
            if (AudioFields.Visibility == Visibility.Visible && (group.Category != MediaLibraryCategory.Music || group.EditedFields.Contains("AlbumTarget"))) group.Album = group.Category == MediaLibraryCategory.Music ? AlbumTargetPicker.SelectedName : Normalize(AlbumTextBox.Text);
            if (group.Category == MediaLibraryCategory.Music)
            {
                group.ExistingAlbumId = AlbumTargetPicker.ExistingId;
                group.NewAlbumDraftId = AlbumTargetPicker.DraftId;
                group.NewAlbumName = AlbumTargetPicker.DraftName;
            }
            if (SeriesTextBox.Visibility == Visibility.Visible && TvFields.Visibility == Visibility.Visible)
            {
                group.ExistingCollectionId = CollectionTargetPicker.ExistingId; group.NewCollectionDraftId = CollectionTargetPicker.DraftId;
                group.CollectionName = CollectionTargetPicker.SelectedName;
            }
            if (group.Category == MediaLibraryCategory.TvEpisode) group.SeasonName = Normalize(SeasonNameTextBox.Text);
            if (SeasonNumberBox.Visibility == Visibility.Visible && TvFields.Visibility == Visibility.Visible) group.ParentIndexNumber = ToNullableInt(SeasonNumberBox.Value);
            if (EpisodeNumberBox.Visibility == Visibility.Visible && TvFields.Visibility == Visibility.Visible) group.IndexNumber = ToNullableInt(EpisodeNumberBox.Value);
            if (applyIntent && IntentComboBox.SelectedItem is DisplayOption<MediaImportIntent> intent) group.Intent = intent.Value;
            if (_preferredCategory is { } pageCategory)
            {
                group.Category = pageCategory;
                group.CategoryDisplayName = MediaLibraryCategoryOption.CreateForFamily(group.DetectedKind)
                    .First(option => option.Category == pageCategory)
                    .DisplayName;
            }
            else if (CategoryComboBox.SelectedItem is MediaLibraryCategoryOption category)
            {
                group.Category = category.Category;
                group.CategoryDisplayName = category.DisplayName;
            }
            if (RelatedKindComboBox.SelectedItem is DisplayOption<MediaRelatedVideoKind> related)
                group.RelatedVideoKind = related.Value;
            foreach (var version in group.Versions) version.Refresh();
            _coordinator.ValidateGroup(group);
        }
        EditingTitle.Text = group.Title;
        RefreshEditorVisibility(group);
    }

    private void EditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingEditor) return;
        var field = ReferenceEquals(sender, TitleTextBox) ? "Title" : ReferenceEquals(sender, ArtistTextBox) ? "Artist" :
            ReferenceEquals(sender, AlbumTextBox) ? "Album" : ReferenceEquals(sender, AlbumArtistTextBox) ? "AlbumArtist" :
            ReferenceEquals(sender, SeriesTextBox) ? "CollectionName" : ReferenceEquals(sender, SeasonNameTextBox) ? "SeasonName" : null;
        if (field is not null && _session.SelectedGroup is { } edited)
        { edited.EditedFields.Add(field); edited.FieldSources[field] = "user"; }
        SaveCurrent();
        if (field == "AlbumArtist") DetachEditedAlbumDraft();
        if (field == "Album" && _session.SelectedGroup is { } albumChanged)
        {
            albumChanged.ExistingAlbumId = null; albumChanged.NewAlbumDraftId = null;
            albumChanged.NewAlbumName = null; albumChanged.AlbumIdentity = null;
            albumChanged.EditedFields.Remove("AlbumTarget");
        }
        UpdateUi();
    }
    private void EditorNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loadingEditor) return;
        var field = ReferenceEquals(sender, AlbumYearNumberBox) ? "AlbumYear" : ReferenceEquals(sender, YearNumberBox) ? "ProductionYear" : ReferenceEquals(sender, SeasonNumberBox) ? "ParentIndexNumber" : "IndexNumber";
        if (_session.SelectedGroup is { } edited) { edited.EditedFields.Add(field); edited.FieldSources[field] = "user"; }
        SaveCurrent();
        if (field == "AlbumYear") DetachEditedAlbumDraft();
        UpdateUi();
    }
    private void DetachEditedAlbumDraft()
    {
        if (_session.SelectedGroup is not { NewAlbumDraftId: not null } group ||
            group.EditedFields.Contains("AlbumTarget") && !_session.Groups.Any(g => g.Id != group.Id && g.NewAlbumDraftId == group.NewAlbumDraftId)) return;
        group.NewAlbumDraftId = Guid.NewGuid(); group.AlbumIdentity = null; group.EditedFields.Add("AlbumTarget");
        AlbumTargetPicker.SetTarget(null, group.NewAlbumDraftId, group.NewAlbumName);
    }
    private async void EditorSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingEditor) return;
        if (ReferenceEquals(sender, CategoryComboBox) && _session.SelectedGroup is { } changed)
        {
            SaveCurrent();
            if (changed.Files.FirstOrDefault() is { } file) MediaImportLocalPrefill.Apply(changed, file);
            try { await _coordinator.PrepareAlbumAsync(changed); }
            catch (Exception exception) { ShowMessage(GetString("ImportLocal_AlbumLookupFailed", "Could not check existing albums. Choose an album or retry analysis.") + " " + exception.Message, InfoBarSeverity.Warning); }
            _coordinator.ValidateGroup(changed);
            if (_session.SelectedGroup == changed) LoadCurrent(changed);
            UpdateUi(); return;
        }
        if (ReferenceEquals(sender, IntentComboBox) &&
            _session.SelectedGroup is { } group &&
            IntentComboBox.SelectedItem is DisplayOption<MediaImportIntent> intent &&
            intent.Value != group.Intent)
        {
            SaveCurrent(applyIntent: false);
            if (intent.Value == MediaImportIntent.Ignore)
                _coordinator.Ignore([group]);
            else if (group.IsIgnored)
                await _coordinator.RestoreIgnoredAsync([group], intent.Value);
            else
                group.Intent = intent.Value;
            LoadCurrent(group);
        }
        else
        {
            SaveCurrent();
        }
        UpdateUi();
    }

    private void RefreshEditorVisibility(MediaImportGroupViewModel group)
    {
        AlbumTargetPicker.Visibility = group.Category == MediaLibraryCategory.Music ? Visibility.Visible : Visibility.Collapsed;
        AlbumTextBox.Visibility = group.Category == MediaLibraryCategory.Music ? Visibility.Collapsed : Visibility.Visible;
        var locked = group.IsImported || group.IsPreparing || _session.Phase == MediaImportSessionPhase.Committing;
        EditorInputHost.IsEnabled = !WizardBusy;
        ImportEditor.Sections[0].IsEnabled = !locked;
        ImportEditor.Sections[1].IsEnabled = !locked;
        ImportImagesSection.IsEnabled = !locked;
        if (group.IsImported) ImportEditor.SelectedIndex = AdvancedEditorSection;

        EditorStateText.Text = locked
            ? group.IsImported ? GetString("MediaImport_EditorImported", "Added to the library")
                : GetString("MediaImport_StatusImporting", "Importing")
            : GetString("MediaImport_EditorDraft", "Edits are kept in this import queue until you add the media.");
        AudioFields.Visibility = group.DetectedKind == MediaLibraryItemKind.Audio ? Visibility.Visible : Visibility.Collapsed;
        var category = group.Category;
        TvFields.Visibility = category is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.Music or MediaLibraryCategory.AudioBook or MediaLibraryCategory.RadioEpisode or MediaLibraryCategory.Movie ? Visibility.Visible : Visibility.Collapsed;
        AlbumArtistTextBox.Visibility = category == MediaLibraryCategory.Music ? Visibility.Visible : Visibility.Collapsed;
        AlbumYearNumberBox.Visibility = category == MediaLibraryCategory.Music ? Visibility.Visible : Visibility.Collapsed;
        AlbumArtistTextBox.IsReadOnly = true;
        AlbumYearNumberBox.IsEnabled = group.ExistingAlbumId is null;
        SeriesTextBox.Visibility = category == MediaLibraryCategory.Music ? Visibility.Collapsed : Visibility.Visible;
        CollectionTargetPicker.Visibility = SeriesTextBox.Visibility;
        SeasonNameTextBox.Visibility = category == MediaLibraryCategory.TvEpisode ? Visibility.Visible : Visibility.Collapsed;
        SeasonNumberBox.Visibility = category is MediaLibraryCategory.Music or MediaLibraryCategory.TvEpisode or MediaLibraryCategory.RadioEpisode ? Visibility.Visible : Visibility.Collapsed;
        EpisodeNumberBox.Visibility = category == MediaLibraryCategory.Movie ? Visibility.Collapsed : Visibility.Visible;
        SeriesTextBox.Header = GetString("ImportLocal_Collection", "Series / collection");
        SeasonNumberBox.Header = category == MediaLibraryCategory.Music ? GetString("ImportLocal_Disc", "Disc number") : GetString("ImportLocal_Season", "Season number");
        EpisodeNumberBox.Header = GetString(category == MediaLibraryCategory.Music ? "ImportLocal_Track" : category == MediaLibraryCategory.AudioBook ? "ImportLocal_Volume" : "ImportLocal_Episode", "Number");
        ImportEditor_FormLayoutChanged(this, EventArgs.Empty);
        TargetFields.Visibility = group.Intent is MediaImportIntent.Version or MediaImportIntent.Related
            ? Visibility.Visible
            : Visibility.Collapsed;
        RelatedKindComboBox.Visibility = group.Intent == MediaImportIntent.Related ? Visibility.Visible : Visibility.Collapsed;
        var editableMetadata = group.Intent is not MediaImportIntent.Existing and not MediaImportIntent.Ignore;
        IntentComboBox.IsEnabled = !locked && !group.IsPreparing;
        CategoryComboBox.IsEnabled = editableMetadata && _preferredCategory is null;
        TitleTextBox.IsEnabled = editableMetadata;
        YearNumberBox.IsEnabled = editableMetadata;
        ValidationInfoBar.Message = group.ValidationMessage ?? string.Empty;
        ValidationInfoBar.IsOpen = !string.IsNullOrWhiteSpace(group.ValidationMessage);
        ValidationInfoBar.Visibility = ValidationInfoBar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        if (group.Intent is MediaImportIntent.Version or MediaImportIntent.Related ||
            !string.IsNullOrWhiteSpace(group.ValidationMessage)) AdvancedImportExpander.IsExpanded = true;
    }

    private void RefreshFileFacts(MediaImportGroupViewModel group)
    {
        var probes = group.Files.Where(file => file.Probe is not null).Select(file => file.Probe!).ToArray();
        if (probes.Length == 0)
        {
            FactsFormatText.Text = GetString("MediaImport_FactsUnavailable", "Media information is not available.");
            FactsTrackText.Text = string.Empty;
            FactsAttachmentText.Text = string.Empty;
            LocalMetadataIssuesPanel.Visibility = Visibility.Collapsed;
            return;
        }
        var first = probes[0];
        FactsFormatText.Text = string.Format(
            CultureInfo.CurrentCulture,
            GetString("MediaImport_FactsFormat", "{0} · {1} files · {2}"),
            first.ContainerFormat ?? Path.GetExtension(group.Files[0].Path),
            probes.Length,
            FormatDuration(first.Duration));
        FactsTrackText.Text = string.Format(
            CultureInfo.CurrentCulture,
            GetString("MediaImport_FactsTracks", "{0} tracks · {1}"),
            probes.Sum(probe => probe.Streams.Count),
            first.Width is { } width && first.Height is { } height ? $"{width} × {height}" : GetString("MediaImport_AudioOnly", "Audio"));
        var localIssues = group.Files.SelectMany(file => file.LocalMetadata?.Issues ?? []).ToArray();
        LocalMetadataIssues.Text = localIssues.Length == 0 ? string.Empty : GetString("ImportLocal_ReadWarning", "Some local metadata could not be read; importing is still available.") + "\n" + string.Join("\n", localIssues.Select(i => i.Path + ": " + i.Detail));
        LocalMetadataIssuesPanel.Visibility = localIssues.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        FactsAttachmentText.Text = string.Format(
            CultureInfo.CurrentCulture,
            GetString("MediaImport_FactsAttachments", "{0} sidecar files"),
            probes.Sum(probe => probe.Attachments.Count));
    }

    private void CandidateSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            _session.SearchText = sender.Text;
            UpdateUi();
        }
    }

    private void StatusFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StatusFilter.SelectedItem is DisplayOption<MediaImportGroupFilter> option)
        {
            _session.Filter = option.Value;
            UpdateUi();
        }
    }

    private void WindowRoot_ResponsiveSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Use one window breakpoint for the workspace and its navigation.
        _breakpoint = ResponsiveLayout.Resolve(e.NewSize.Width);
        ApplyResponsiveLayout(_breakpoint);
    }

    private void ApplyResponsiveLayout(UiBreakpoint breakpoint)
    {
        ImportWorkspace.Breakpoint = breakpoint;
        UpdateFooterLayout();
        ImportList_SizeChanged(this, null!);
        ImportEditor_FormLayoutChanged(this, EventArgs.Empty);
    }

    private void ImportEditor_FormLayoutChanged(object? sender, EventArgs e)
    {
        if (ImportEditor is null || ArtistTextBox is null) return;
        var compact = ImportEditor.IsCompact;
        Grid.SetRow(CategoryComboBox, 1); Grid.SetColumn(CategoryComboBox, 0); Grid.SetColumnSpan(CategoryComboBox, 2);
        if (compact)
        {
            Grid.SetColumnSpan(ArtistTextBox, 2);
            Grid.SetRow(AlbumField, 1); Grid.SetColumn(AlbumField, 0); Grid.SetColumnSpan(AlbumField, 2);
            Grid.SetRow(SeasonNameTextBox, 0); Grid.SetColumn(SeasonNameTextBox, 0); Grid.SetColumnSpan(SeasonNameTextBox, 3);
            Grid.SetRow(SeasonNumberBox, 1); Grid.SetColumn(SeasonNumberBox, 0); Grid.SetColumnSpan(SeasonNumberBox, 3);
            Grid.SetRow(EpisodeNumberBox, 2); Grid.SetColumn(EpisodeNumberBox, 0); Grid.SetColumnSpan(EpisodeNumberBox, 3);
        }
        else
        {
            Grid.SetColumnSpan(ArtistTextBox, 1);
            Grid.SetRow(AlbumField, 0); Grid.SetColumn(AlbumField, 1); Grid.SetColumnSpan(AlbumField, 1);
            Grid.SetRow(SeasonNameTextBox, 0); Grid.SetColumn(SeasonNameTextBox, 0); Grid.SetColumnSpan(SeasonNameTextBox, 1);
            Grid.SetRow(SeasonNumberBox, 0); Grid.SetColumn(SeasonNumberBox, 1); Grid.SetColumnSpan(SeasonNumberBox, 1);
            Grid.SetRow(EpisodeNumberBox, 0); Grid.SetColumn(EpisodeNumberBox, 2); Grid.SetColumnSpan(EpisodeNumberBox, 1);
        }
        var fields = new FrameworkElement[] { SeasonNameTextBox, SeasonNumberBox, EpisodeNumberBox }
            .Where(field => field.Visibility == Visibility.Visible).ToArray();
        for (var i = 0; i < fields.Length; i++)
        {
            Grid.SetRow(fields[i], compact ? i : 0);
            Grid.SetColumn(fields[i], compact ? 0 : i);
            Grid.SetColumnSpan(fields[i], compact || fields.Length == 1 ? 3 : 1);
        }
        for (var i = 0; i < TvNumberGrid.ColumnDefinitions.Count; i++)
            TvNumberGrid.ColumnDefinitions[i].Width = !compact && i >= fields.Length ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        var rows = compact ? Math.Max(1, fields.Length) : 1;
        while (TvNumberGrid.RowDefinitions.Count > rows) TvNumberGrid.RowDefinitions.RemoveAt(TvNumberGrid.RowDefinitions.Count - 1);
        while (TvNumberGrid.RowDefinitions.Count < rows) TvNumberGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    }

    private void UpdateFooterLayout()
    {
        var padding = ResponsiveLayout.GetPagePadding(_breakpoint);
        FooterCommands.MaxWidth = Math.Max(0, WindowRoot.ActualWidth - padding.Left - padding.Right);
        FooterActionHost.MaxWidth = FooterCommands.MaxWidth;
        UpdateWizardLayout();
    }

    private void FocusImportIssue(MediaImportGroupViewModel group)
    {
        Control target = string.IsNullOrWhiteSpace(group.Title) ? TitleTextBox
            : group.Category == MediaLibraryCategory.TvEpisode && !CollectionTargetPicker.IsValid ? CollectionTargetPicker
            : group.Category == MediaLibraryCategory.TvEpisode && group.ParentIndexNumber is null or < 0 ? SeasonNumberBox
            : group.Category == MediaLibraryCategory.TvEpisode && group.IndexNumber is null or < 1 ? EpisodeNumberBox
            : group.Intent is MediaImportIntent.Version or MediaImportIntent.Related && group.TargetItemId is null ? ChooseTargetButton
            : group.Category == MediaLibraryCategory.Music && !AlbumTargetPicker.IsValid ? AlbumTargetPicker
            : CategoryComboBox;
        if (ReferenceEquals(target, ChooseTargetButton)) AdvancedImportExpander.IsExpanded = true;
        ImportEditor.FocusField(ReferenceEquals(target, ChooseTargetButton) ? 1 : 0, target);
    }

    private void BackToQueueButton_Click(object sender, RoutedEventArgs e)
    {
        RememberEditorScroll();
        SaveCurrent();
        _showEditor = false;
        UpdateUi();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || _showEditor) return;
            ImportWorkspace.UpdateLayout();
            FindScrollViewer(GroupList)?.ChangeView(null, _queueScrollOffset, null, disableAnimation: true);
            if (_session.SelectedGroup is { } group && GroupList.ContainerFromItem(group) is Control container)
                container.Focus(FocusState.Keyboard);
            else WorkflowMoreButton.Focus(FocusState.Keyboard);
        });
    }

    private void UpdateUi()
    {
        if (_restoringDraft || !_wizardInitialized) return;
        var hasItems = _session.HasItems;
        WorkspacePresenter.State = hasItems || _session.IsDiscovering ? PageViewState.Content : PageViewState.Empty;
        QueueStatePresenter.Visibility = hasItems && _session.VisibleGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GroupList.Visibility = _session.VisibleGroups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var suggestion = _session.GroupingSuggestions.FirstOrDefault();
        GroupingSuggestionBar.IsOpen = suggestion is not null;
        if (suggestion is not null)
        {
            GroupingSuggestionBar.Message = string.Format(
                CultureInfo.CurrentCulture,
                GetString(suggestion.Reason, "{0} items may belong together. Review before combining."),
                suggestion.GroupIds.Count);
        }

        UpdateWorkspaceMode();
        UpdateQueueSummary();
        ImportButton.Content = string.Format(
            CultureInfo.CurrentCulture,
            GetString("MediaImport_ImportCount", "Import {0} items"),
            _session.GetCommitScope().Count);
        AutomationProperties.SetName(ImportButton, ImportButton.Content.ToString());
        ImportButton.IsEnabled = _draftReady && !_closingDraft && !_session.IsDiscovering && _session.GetCommitScope().Count > 0 && _session.PreparingCount == 0 && _session.Phase != MediaImportSessionPhase.Committing;
        ImportButton.Visibility = hasItems && _session.Phase is not MediaImportSessionPhase.Completed and not MediaImportSessionPhase.Committing ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Visibility = _session.Phase == MediaImportSessionPhase.Committing ? Visibility.Visible : Visibility.Collapsed;
        ProcessPendingButton.Visibility = _session.Phase == MediaImportSessionPhase.Completed && _session.HasPendingWork ? Visibility.Visible : Visibility.Collapsed;
        var showingResults = _session.Phase == MediaImportSessionPhase.Completed;
        RetryFailedButton.Visibility = showingResults && _session.Groups.Any(group => group.Files.Any(file => file.State == MediaImportFileState.Failed) || group.MetadataState is MediaImportMetadataState.Failed or MediaImportMetadataState.Interrupted) ? Visibility.Visible : Visibility.Collapsed;
        OpenMetadataEditorButton.Visibility = showingResults && _coordinator.AffectedItemIds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateFooterLayout();

        var actions = SelectionActions();
        var hasSelection = actions.Count > 0;
        GroupCommands.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        BatchSelectionHint.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
        var viewCount = string.Format(CultureInfo.CurrentCulture,
            GetString("MediaImport_ViewCount", "Showing {0} of {1} items"), _session.VisibleGroups.Count, _session.Groups.Count);
        BatchSelectionHint.Text = viewCount + GetString("MediaImport_SummarySeparator", " · ") +
            GetString("MediaImport_BatchSelectionHint/Text", "Check items for batch actions");
        SelectionCountText.Text = string.Format(CultureInfo.CurrentCulture,
            GetString("MediaImport_ViewSelectionCount", "Showing {0} of {1} items · {2} selected"),
            _session.VisibleGroups.Count, _session.Groups.Count, actions.Count);
        UpdateWorkflowUi();
        foreach (var element in new UIElement[] { SelectionCountText, MergeButton, RetryButton, BatchMoreButton })
            AutomationProperties.SetAccessibilityView(element, hasSelection ? AccessibilityView.Content : AccessibilityView.Raw);
        MergeButton.IsEnabled = actions.CanMerge;
        AlbumBatchMenuItem.IsEnabled = !WizardBusy && SelectedGroups().Any(group => group.Category == MediaLibraryCategory.Music && !group.IsCompleted);
        SplitMenuItem.IsEnabled = actions.CanSplit;
        RetryButton.IsEnabled = actions.CanRetry;
        IgnoreMenuItem.IsEnabled = actions.CanIgnore;
        RestoreMenuItem.IsEnabled = actions.CanRestore;
        RemoveMenuItem.IsEnabled = actions.CanRemove;
        var canEdit = _session.Phase != MediaImportSessionPhase.Committing;
        AddFilesButton.IsEnabled = canEdit && !_session.IsDiscovering;
        AddFolderButton.IsEnabled = canEdit && !_session.IsDiscovering;
        BatchMoreButton.IsEnabled = canEdit && hasSelection;
        if (!BatchMoreButton.IsEnabled) BatchMoreButton.Flyout.Hide();

        if (_session.SelectedGroup is { } group) RefreshEditorVisibility(group);
        if (!string.IsNullOrWhiteSpace(_session.Notice))
        {
            using var noticeFeedback = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar, "ImportSessionNotice");
            ShowMessage(_session.Notice, InfoBarSeverity.Informational);
            _session.Notice = null;
        }
        UpdateWizardUi();
        UpdatePreviewCommand();
    }

    private IEnumerable<MediaImportGroupViewModel> SelectedGroups() =>
        _session.Groups.Where(group => _session.CheckedGroupIds.Contains(group.Id));

    private void UpdateQueueSummary()
    {
        var statistics = MediaImportSessionStatistics.Create(_session.VisibleGroups);
        var isFiltered = _session.Filter != MediaImportGroupFilter.All || !string.IsNullOrWhiteSpace(_session.SearchText);
        var visibility = _session.HasItems && !_showEditor ? Visibility.Visible : Visibility.Collapsed;
        QueueSummary.Visibility = visibility;
        QueueTotalsText.Text = string.Format(CultureInfo.CurrentCulture,
            isFiltered
                ? GetString("MediaImport_FilteredQueueTotals", "Filtered results: {0} media items · {1} files")
                : GetString("MediaImport_QueueTotals", "Whole queue: {0} media items · {1} files"),
            statistics.ItemCount, statistics.FileCount);

        var segments = new List<string>();
        if (_session.Filter is MediaImportGroupFilter.All or MediaImportGroupFilter.Ready)
            AddCount("MediaImport_SummaryReady", "Ready {0}", statistics.ReadyCount, alwaysShow: true);
        if (_session.Filter is MediaImportGroupFilter.All or MediaImportGroupFilter.Attention)
            AddCount("MediaImport_SummaryAttention", "Needs attention {0}", _session.VisibleGroups.Count(group => group.NeedsAttention || group.MetadataNeedsAttention), alwaysShow: true);
        if (_session.Filter is MediaImportGroupFilter.All or MediaImportGroupFilter.Completed)
            AddCount("MediaImport_SummaryCompleted", "Completed {0}", statistics.CompletedCount, alwaysShow: true);
        if (_session.Filter == MediaImportGroupFilter.All)
        {
            AddCount("MediaImport_SummaryAnalyzing", "Analyzing {0}", statistics.PreparingCount);
            AddCount("MediaImport_SummaryAdding", "Adding {0}", statistics.ImportingCount);
        }
        if (_session.Filter is MediaImportGroupFilter.All or MediaImportGroupFilter.Ignored)
            AddCount("MediaImport_SummaryIgnored", "Not adding {0}", statistics.IgnoredCount,
                alwaysShow: _session.Filter == MediaImportGroupFilter.Ignored);
        SummaryText.Text = string.Format(GetString("MediaImport_CompactTotals", "{0} items · {1}"), statistics.ItemCount,
            string.Join(GetString("MediaImport_SummarySeparator", " · "), segments));
        QueueTotalsText.Visibility = Visibility.Collapsed;
        FileSummaryText.Visibility = Visibility.Collapsed;
        FileSummaryText.Text = string.Format(CultureInfo.CurrentCulture,
            GetString("MediaImport_FileSummary", "Files: {0} added · {1} failed · {2} with warnings"),
            statistics.AddedFileCount, statistics.FailedFileCount, statistics.WarningFileCount);
        var accessibleSummary = string.Join(GetString("MediaImport_SummarySeparator", " · "),
            new[] { QueueTotalsText.Text, SummaryText.Text,
                FileSummaryText.Visibility == Visibility.Visible ? FileSummaryText.Text : null }.Where(text => text is not null));
        var summaryChanged = AutomationProperties.GetName(SummaryText) != accessibleSummary;
        AutomationProperties.SetName(SummaryText, accessibleSummary);
        if (summaryChanged && visibility == Visibility.Visible &&
            (!WizardBusy || Environment.TickCount64 - _lastSummaryAnnouncement >= 1000))
        {
            FrameworkElementAutomationPeer.FromElement(SummaryText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            _lastSummaryAnnouncement = Environment.TickCount64;
        }

        var detail = string.Format(CultureInfo.CurrentCulture,
            GetString("MediaImport_QueueSummaryHelp", "Statistics follow search and status filters, independent of selection. A media item may contain multiple files; it completes when all files are added. Files added: {0}; failed: {1}; with warnings: {2}. Warnings may overlap other file results."),
            statistics.AddedFileCount, statistics.FailedFileCount, statistics.WarningFileCount);
        AutomationProperties.SetHelpText(QueueTotalsText, detail);
        AutomationProperties.SetHelpText(SummaryText, detail);
        AutomationProperties.SetHelpText(FileSummaryText, detail);
        ToolTipService.SetToolTip(QueueTotalsText, detail);
        ToolTipService.SetToolTip(QueueSummary, detail);
        void AddCount(string key, string fallback, int count, bool alwaysShow = false)
        {
            if (alwaysShow || count > 0) segments.Add(string.Format(CultureInfo.CurrentCulture, GetString(key, fallback), count));
        }
    }

    private MediaImportSelectionActions SelectionActions() =>
        MediaImportSelectionActions.Create(SelectedGroups(), WizardBusy ? MediaImportSessionPhase.Committing : _session.Phase);

    private void WindowRoot_DragOver(object sender, DragEventArgs e)
    {
        // Media management in the preview takes its own drops (attachments); anywhere else adds sources.
        if (e.Handled || WizardBusy || _isPickerOpen || _closingDraft) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        SetDropHighlight(true);
        e.DragUIOverride.Caption = GetString("MediaImport_DropCaption", "Add to the import workspace");
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private void WindowRoot_DragLeave(object sender, DragEventArgs e) => SetDropHighlight(false);

    private async void WindowRoot_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        if (e.Handled) return;
        await EnsureDraftRestoredAsync();
        if (!_draftReady || WizardBusy || _isPickerOpen || _closingDraft) return;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            var storageItems = await e.DataView.GetStorageItemsAsync();
            var files = storageItems.OfType<StorageFile>().Select(file => file.Path).ToArray();
            foreach (var path in files) StageSource(path, false);
            foreach (var folder in storageItems.OfType<StorageFolder>())
                StageSource(folder.Path, true);
        }
        catch (Exception exception)
        {
            ShowMessage(exception.Message, InfoBarSeverity.Error);
        }
        UpdateUi();
        // Dropped sources are analysed straight away; the window goes on to the preview.
        if (_wizard.HasPendingSources) await AnalyzeSourcesAsync();
    }

    private void OpenFiles_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { if (_showPreview) return; args.Handled = true; _ = PickAndAnalyzeAsync(MediaImportWindowStartMode.Files, false); }
    private void OpenFolder_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { if (_showPreview) return; args.Handled = true; _ = PickAndAnalyzeAsync(MediaImportWindowStartMode.Folder, false); }
    private void FocusSearch_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // In the preview, shortcuts belong to media management.
        if (_showPreview || !_session.HasItems) return;
        if (WizardBusy) return;
        NavigateWizard(MediaImportWizardStep.Review);
        if (_showEditor) BackToQueueButton_Click(BackToQueueButton, null!);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed) CandidateSearchBox.Focus(FocusState.Keyboard);
        });
        args.Handled = true;
    }
    private void Remove_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_showPreview || FocusManager.GetFocusedElement(WindowRoot.XamlRoot) is TextBox or AutoSuggestBox or NumberBox) return;
        if (_wizard.Step == MediaImportWizardStep.Review && !_showEditor && SelectionActions().CanRemove) { RemoveButton_Click(RemoveMenuItem, null!); args.Handled = true; }
    }
    private void Commit_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { if (!_showPreview && !_showEditor && ImportButton.IsEnabled) { ImportButton_Click(ImportButton, null!); args.Handled = true; } }
    private void Escape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_showPreview) return;
        if (BatchMoreButton.Flyout.IsOpen)
        {
            BatchMoreButton.Flyout.Hide();
            args.Handled = true;
            return;
        }
        if (SourcesExpander.IsExpanded && _displayedReview)
        {
            SourcesExpander.IsExpanded = false;
            SourcesExpander.Focus(FocusState.Keyboard);
        }
        else if (_showEditor && _wizard.Step == MediaImportWizardStep.Review) BackToQueueButton_Click(BackToQueueButton, null!);
        else RequestClose();
        args.Handled = true;
    }

    private void RequestClose() => _ = SaveAndCloseAsync();

    private void CloseAsCanceled()
    {
        _wasCanceled = true;
        CloseImmediately();
    }

    private void CloseImmediately(bool returnFocusToMainWindow = true)
    {
        _returnFocusAfterClose |= returnFocusToMainWindow;
        if (_isClosed || _isClosing) return;
        _isClosing = true;
        _allowClose = true;
        // Unload the preview's media management while the window still exists, rather than during its teardown.
        if (PreviewFrame.Content is not null)
        {
            PreviewFrame.Visibility = Visibility.Collapsed;
            PreviewFrame.Content = null;
        }
        Close();
    }

    private void MediaImportWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose || _isClosed) return;
        args.Cancel = true;
        // SaveAndCloseAsync can complete synchronously (for example, an empty
        // draft). Let the canceled native Closing event unwind before Close()
        // is allowed to destroy the window.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_isClosing) RequestClose();
        });
    }

    private void MediaImportWindow_Closed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _isClosing = true;
        _draftTimer?.Stop();
        App.Services.GetRequiredService<IMetadataRefreshCoordinator>().JobChanged -= MetadataJobChanged;
        ReleaseIdentify();
        ReleaseWizard();
        ThemeHelper.ThemeChanged -= ThemeHelper_ThemeChanged;
        AppWindow.Changed -= MediaImportWindow_AppWindowChanged;
        WindowRoot.Loaded -= WindowRoot_Loaded;
        AppWindow.Closing -= MediaImportWindow_Closing;
        Closed -= MediaImportWindow_Closed;
        _session.PropertyChanged -= Session_PropertyChanged;
        _session.Groups.CollectionChanged -= Groups_CollectionChanged;
        foreach (var artwork in _realizedArtwork) artwork.CancelPendingLoad();
        _realizedArtwork.Clear();
        _coordinator.Dispose();
        var usedPreview = _preview is not null;
        var previewPending = PreviewHasItems;
        ReleasePreview();
        _completion.TrySetResult(usedPreview
            ? CreatePreviewResult(_wasCanceled || previewPending || _wizard.HasPendingSources)
            : _coordinator.CreateResult(
                _wasCanceled || _session.HasPendingWork || _wizard.HasPendingSources,
                _openMetadataEditorAfterClose));
        if (ReferenceEquals(_current, this)) _current = null;
        if (_returnFocusAfterClose) WindowOwnership.ReturnFocusToMainWindow();
    }

    private void ThemeHelper_ThemeChanged(object? sender, AppThemeChangedEventArgs args)
    {
        if (!_isClosed) DispatcherQueue.TryEnqueue(() => WindowRoot.RequestedTheme = args.RequestedTheme);
    }

    private void ImportArtwork_Loaded(object sender, RoutedEventArgs args)
    {
        if (sender is MediaFileArtwork artwork) _realizedArtwork.Add(artwork);
    }

    private void ImportArtwork_Unloaded(object sender, RoutedEventArgs args)
    {
        if (sender is MediaFileArtwork artwork) _realizedArtwork.Remove(artwork);
    }

    private void Session_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        ScheduleDraftSave();
        QueueUiUpdate();
    }

    private void Groups_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleDraftSave();
        QueueUiUpdate();
    }

    private void QueueUiUpdate()
    {
        if (_isClosed || _isClosing || _uiUpdateQueued) return;
        _uiUpdateQueued = true;
        if (DispatcherQueue.TryEnqueue(() =>
            {
                _uiUpdateQueued = false;
                if (!_isClosed && !_isClosing) UpdateUi();
            }))
            return;

        _uiUpdateQueued = false;
    }

    private void ShowMessage(string message, InfoBarSeverity severity, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(StatusInfoBar, null, message, severity, operation: operation);
    }

    private void InitializePicker(object picker)
    {
        var handle = WindowNative.GetWindowHandle(this);
        if (handle == IntPtr.Zero) throw new InvalidOperationException(GetString("MediaImport_WindowHandleUnavailable", "The import window is not ready."));
        InitializeWithWindow.Initialize(picker, handle);
    }

    private string GetString(string key, string fallback)
    {
        try
        {
            var value = _resources.GetString(key);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch
        {
            return fallback;
        }
    }

    private static IReadOnlySet<string> GetExtensions(MediaLibraryItemKind family) => family switch
    {
        MediaLibraryItemKind.Audio => MediaImportFileTypes.AudioExtensions,
        MediaLibraryItemKind.Video => MediaImportFileTypes.VideoExtensions,
        _ => MediaImportFileTypes.All
    };

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static int? ToNullableInt(double value) => double.IsNaN(value) ? null : (int)value;
    private static void SetNumber(NumberBox box, int? value) => box.Value = value ?? double.NaN;
    private static string FormatDuration(TimeSpan? duration) => duration is null
        ? "—"
        : duration.Value.TotalHours >= 1
            ? duration.Value.ToString(@"h\:mm\:ss", CultureInfo.CurrentCulture)
            : duration.Value.ToString(@"m\:ss", CultureInfo.CurrentCulture);
}

public enum MediaImportWindowStartMode { None, Files, Folder }

internal sealed record DisplayOption<T>(T Value, string DisplayName);


