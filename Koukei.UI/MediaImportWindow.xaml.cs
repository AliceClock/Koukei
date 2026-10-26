using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Koukei.UI;

/// <summary>
/// A single-instance, modeless window for adding local media. It has the same frame and page as media management:
/// the page works on this add's preview library from the moment the window opens, and the window supplies what
/// belongs to adding — choosing and dropping sources, analysing them, and keeping the draft.
/// </summary>
public sealed partial class MediaImportWindow : Window
{
    private static MediaImportWindow? _current;
    private readonly TaskCompletionSource<DirectMediaImportResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ResourceLoader _resources = new();
    private readonly MediaImportSessionViewModel _session = new();
    private readonly MediaImportSessionCoordinator _coordinator;
    private readonly MediaLibraryItemKind _requestedFamily;
    private readonly MediaLibraryCategory? _preferredCategory;
    private readonly string? _primaryCategory;
    private readonly Guid? _playlistId;
    private readonly Guid? _relatedOwnerItemId;
    private bool _isClosed;
    private bool _isClosing;
    private bool _isPickerOpen;
    private bool _allowClose;
    private bool _uiUpdateQueued;
    private bool _wasCanceled;
    private bool _returnFocusAfterClose;

    private MediaImportWindow(
        MediaLibraryItemKind requestedFamily,
        MediaLibraryCategory? preferredCategory,
        Guid? playlistId,
        Guid? relatedOwnerItemId, string? primaryCategory = null)
    {
        _primaryCategory = primaryCategory;
        _requestedFamily = requestedFamily;
        _preferredCategory = preferredCategory;
        _playlistId = playlistId;
        _relatedOwnerItemId = relatedOwnerItemId;
        _wizard = new MediaImportWizard(requestedFamily, preferredCategory);

        InitializeComponent();
        MediaWorkspaceWindowFrame.Apply(this, ImportTitleBar, WorkspaceTitle);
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
        _coordinator.PrimaryCategory = primaryCategory;
        _coordinator.RequiredPrimaryCategory = primaryCategory;
        InitializeWizard();
        InitializeWorkflow();
    }

    public static Task<DirectMediaImportResult> ShowAsync(
        MediaImportWindowStartMode startMode = MediaImportWindowStartMode.None,
        MediaLibraryItemKind family = MediaLibraryItemKind.Unknown,
        MediaLibraryCategory? defaultCategory = null,
        Guid? playlistId = null,
        Guid? relatedOwnerItemId = null, string? primaryCategory = null)
    {
        var window = _current;
        if (window is null || window._isClosed)
        {
            window = new MediaImportWindow(family, defaultCategory, playlistId, relatedOwnerItemId, primaryCategory);
            _current = window;
        }
        else if (!window.ContextMatches(family, defaultCategory, playlistId, relatedOwnerItemId) || window._primaryCategory != primaryCategory)
        {
            return SwitchPrimaryImportAsync(window, startMode, family, defaultCategory, playlistId, relatedOwnerItemId, primaryCategory);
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

    private static async Task<DirectMediaImportResult> SwitchPrimaryImportAsync(MediaImportWindow previous, MediaImportWindowStartMode mode,
        MediaLibraryItemKind family, MediaLibraryCategory? category, Guid? playlist, Guid? owner, string? primary)
    {
        if (!await previous.SaveAndCloseAsync(returnFocusToMainWindow: false)) return await previous._completion.Task;
        return await ShowAsync(mode, family, category, playlist, owner, primary);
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
        window._wizard.StageScanFolder(path);
        window.QueueUiUpdate();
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

    private void MediaImportWindow_AppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidPresenterChange || args.DidSizeChange) ApplyMinimumWindowSize();
    }

    private async void WindowRoot_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyMinimumWindowSize();
        await EnsureDraftRestoredAsync();
    }

    private void ApplyMinimumWindowSize() => MediaWorkspaceWindowFrame.ApplyMinimumSize(this, WindowRoot);

    /// <summary>Chosen sources are analysed right away; what is read appears in the preview as it goes.</summary>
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
        var nothingYet = !_session.HasItems && _wizard.Sources.Count == 0 && !PreviewHasItems;
        try
        {
            if (mode == MediaImportWindowStartMode.Files)
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List,
                    SuggestedStartLocation = _requestedFamily == MediaLibraryItemKind.Audio ? PickerLocationId.MusicLibrary : PickerLocationId.VideosLibrary
                };
                foreach (var extension in GetExtensions(_wizard.EffectiveFamily).OrderBy(value => value))
                    picker.FileTypeFilter.Add(extension);
                InitializePicker(picker);
                var files = await picker.PickMultipleFilesAsync();
                if (files is { Count: > 0 })
                    foreach (var file in files) StageSource(file.Path, false);
                else if (closeEmptyAfterCancel && nothingYet) CloseAsCanceled();
                return;
            }

            var folderPicker = new FolderPicker
            {
                SuggestedStartLocation = _requestedFamily == MediaLibraryItemKind.Audio ? PickerLocationId.MusicLibrary : PickerLocationId.VideosLibrary
            };
            folderPicker.FileTypeFilter.Add("*");
            InitializePicker(folderPicker);
            var folder = await folderPicker.PickSingleFolderAsync();
            if (folder is not null) StageSource(folder.Path, true);
            else if (closeEmptyAfterCancel && nothingYet) CloseAsCanceled();
        }
        catch (OperationCanceledException)
        {
            if (closeEmptyAfterCancel && nothingYet) CloseAsCanceled();
        }
        catch (Exception exception)
        {
            ShowMessage(string.Format(CultureInfo.CurrentCulture, GetString("MediaImport_AddFailed", "Could not add media: {0}"), exception.Message), InfoBarSeverity.Error);
        }
        finally
        {
            _isPickerOpen = false;
            if (!_isClosed) QueueUiUpdate();
        }
    }

    private void WindowRoot_DragOver(object sender, DragEventArgs e)
    {
        // The page takes its own drops (attachments); anywhere else adds sources.
        if (e.Handled || WizardBusy || _isPickerOpen || _closingDraft) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        _previewSession?.SetDropTarget(true);
        e.DragUIOverride.Caption = GetString("MediaImport_DropCaption", "Add to the import workspace");
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private void WindowRoot_DragLeave(object sender, DragEventArgs e) => _previewSession?.SetDropTarget(false);

    private async void WindowRoot_Drop(object sender, DragEventArgs e)
    {
        _previewSession?.SetDropTarget(false);
        if (e.Handled) return;
        await EnsureDraftRestoredAsync();
        if (!_draftReady || WizardBusy || _isPickerOpen || _closingDraft) return;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        try
        {
            var storageItems = await e.DataView.GetStorageItemsAsync();
            foreach (var path in storageItems.OfType<StorageFile>().Select(file => file.Path)) StageSource(path, false);
            foreach (var folder in storageItems.OfType<StorageFolder>()) StageSource(folder.Path, true);
        }
        catch (Exception exception)
        {
            ShowMessage(exception.Message, InfoBarSeverity.Error);
        }
        // Dropped sources are analysed straight away.
        if (_wizard.HasPendingSources) await AnalyzeSourcesAsync();
    }

    private void OpenFiles_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = PickAndAnalyzeAsync(MediaImportWindowStartMode.Files, false);
    }

    private void OpenFolder_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = PickAndAnalyzeAsync(MediaImportWindowStartMode.Folder, false);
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
        // Unload media management while the window still exists, rather than during its teardown.
        if (ContentFrame.Content is not null)
        {
            ContentFrame.Visibility = Visibility.Collapsed;
            ContentFrame.Content = null;
        }
        Close();
    }

    private void MediaImportWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose || _isClosed) return;
        args.Cancel = true;
        // SaveAndCloseAsync can complete synchronously (for example, an empty draft). Let the canceled native
        // Closing event unwind before Close() is allowed to destroy the window.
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
        ReleaseWizard();
        ThemeHelper.ThemeChanged -= ThemeHelper_ThemeChanged;
        AppWindow.Changed -= MediaImportWindow_AppWindowChanged;
        WindowRoot.Loaded -= WindowRoot_Loaded;
        AppWindow.Closing -= MediaImportWindow_Closing;
        Closed -= MediaImportWindow_Closed;
        _session.PropertyChanged -= Session_PropertyChanged;
        _session.Groups.CollectionChanged -= Groups_CollectionChanged;
        _coordinator.Dispose();
        var previewPending = PreviewHasItems;
        ReleasePreview();
        _completion.TrySetResult(CreatePreviewResult(_wasCanceled || previewPending || _wizard.HasPendingSources));
        if (ReferenceEquals(_current, this)) _current = null;
        if (_returnFocusAfterClose) WindowOwnership.ReturnFocusToMainWindow();
    }

    private void ThemeHelper_ThemeChanged(object? sender, AppThemeChangedEventArgs args)
    {
        if (!_isClosed) DispatcherQueue.TryEnqueue(() => WindowRoot.RequestedTheme = args.RequestedTheme);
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

    /// <summary>Tells the page that sources, progress or held-back media changed; coalesced to one update.</summary>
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

    private void UpdateUi()
    {
        if (_restoringDraft || !_wizardInitialized) return;
        if (!string.IsNullOrWhiteSpace(_session.Notice))
        {
            ShowMessage(_session.Notice, InfoBarSeverity.Informational);
            _session.Notice = null;
        }
        UpdatePreviewActivity();
        _previewSession?.NotifyChanged();
    }

    /// <summary>Messages from the window's work appear in the page's notice area.</summary>
    private void ShowMessage(string message, InfoBarSeverity severity)
    {
        if (_previewSession is { } session) session.ShowMessage(message, severity);
        else _pendingMessage = (message, severity);
    }

    private (string Text, InfoBarSeverity Severity)? _pendingMessage;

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

    private static System.Collections.Generic.IReadOnlySet<string> GetExtensions(MediaLibraryItemKind family) => family switch
    {
        MediaLibraryItemKind.Audio => MediaImportFileTypes.AudioExtensions,
        MediaLibraryItemKind.Video => MediaImportFileTypes.VideoExtensions,
        _ => MediaImportFileTypes.All
    };
}

public enum MediaImportWindowStartMode { None, Files, Folder }
