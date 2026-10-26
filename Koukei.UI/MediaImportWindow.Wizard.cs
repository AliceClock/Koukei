using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Dialogs;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI;

/// <summary>
/// What is added and how: the import type (导入为), the sources, and analysing them. The page shows all of it;
/// the window keeps the wizard that registers sources and reads them.
/// </summary>
public sealed partial class MediaImportWindow
{
    private readonly MediaImportWizard _wizard;
    private bool _wizardInitialized;
    private readonly HashSet<MediaImportWizardSource> _observedSources = [];
    private IReadOnlyList<MediaPreviewTypeOption> _typeOptions = Array.Empty<MediaPreviewTypeOption>();
    private bool _analyzingBatch;

    private bool WizardBusy => _analyzingBatch || _wizard.IsBusy || _session.IsDiscovering ||
        _session.Groups.Any(group => group.Files.Any(file => file.State == MediaImportFileState.Probing)) ||
        _session.Phase == MediaImportSessionPhase.Committing;

    private void InitializeWizard()
    {
        _typeOptions = MediaWorkspaceCatalog.Categories(true).Select(option => new MediaPreviewTypeOption(null, option.Name, string.Empty, option.Key)).ToArray();
        _wizard.Sources.CollectionChanged += WizardSources_CollectionChanged;
        _wizardInitialized = true;
    }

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

    /// <summary>Where the media goes besides the library, when the window was opened for a playlist or an item.</summary>
    private string? ContextText => _playlistId is not null
        ? GetString("MediaImport_ContextPlaylist", "Media added here is also added to the current playlist.")
        : _relatedOwnerItemId is not null
            ? GetString("MediaImport_ContextRelated", "Videos added here are linked to the current movie or season.")
            : null;

    private MediaPreviewTypeOption? SelectedType() => _typeOptions.FirstOrDefault(option => option.PrimaryCategory == _coordinator.PrimaryCategory);

    private string? TypeLocked() => _wizard.CanSelectType ? null
        : GetString(_preferredCategory is not null ? "MediaImport_EntryTypeLocked" : "MediaImport_TypeLocked/Text", "The default category is set.");

    private void SelectType(MediaPreviewTypeOption option)
    {
        if (WizardBusy || _primaryCategory is not null) return;
        _coordinator.PrimaryCategory = option.PrimaryCategory;
        _wizard.SelectType(null);
        ScheduleDraftSave();
        QueueUiUpdate();
    }

    /// <summary>Sources registered but not analysed: only sources left from an earlier session wait like this.</summary>
    private IReadOnlyList<MediaPreviewPendingSource> PendingSources() => _wizard.Sources
        .Where(source => source.State == MediaImportSourceState.Pending)
        .Select(source => new MediaPreviewPendingSource(source.DisplayName, source.Path, source.IsFolder, source.IncludeSubdirectories,
            source.CanChangeRecursion, source.CanRemove))
        .ToArray();

    private void SetIncludeSubfolders(MediaPreviewPendingSource pending, bool include)
    {
        if (_wizard.Sources.FirstOrDefault(source => source.Path == pending.Path) is not { CanChangeRecursion: true } match) return;
        match.IncludeSubdirectories = include;
        ScheduleDraftSave();
        QueueUiUpdate();
    }

    private void RemovePendingSource(MediaPreviewPendingSource pending)
    {
        if (WizardBusy || _wizard.Sources.FirstOrDefault(source => source.Path == pending.Path) is not { } match || !_wizard.Remove(match)) return;
        ScheduleDraftSave();
        QueueUiUpdate();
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
        QueueUiUpdate();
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

    private void StageSource(string path, bool isFolder)
    {
        if (!isFolder && !MediaImportFileTypes.All.Contains(Path.GetExtension(path)))
        {
            ShowMessage(GetString("MediaImport_UnsupportedSource", "Choose a supported audio or video file."), InfoBarSeverity.Warning);
            return;
        }
        if (!isFolder && _coordinator.ReincludeFile(path)) _wizard.RequeueFile(path);
        else _wizard.Stage(path, isFolder);
        QueueUiUpdate();
        ScheduleDraftSave();
    }

    private async Task AnalyzeSourcesAsync(MediaImportWizardSource? onlySource = null)
    {
        if (WizardBusy || _isPickerOpen || !_draftReady || _closingDraft) return;
        _coordinator.SetDiscoveryCategory(_wizard.Category);
        _analyzingBatch = true;
        _session.ResumePending();
        _coordinator.BeginDiscoveryBatch();
        try
        {
            // Analysis runs in the preview library: analysed media appears there source by source.
            await EnsurePreviewAsync();
            UpdatePreviewActivity();
            await _wizard.AnalyzeAsync(async source =>
            {
                UpdatePreviewActivity();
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
            // What was analysed stays in the preview, also after stopping; what could not be read is listed there too.
            if (!_isClosed && !_closingDraft)
            {
                try { await WriteReadyToPreviewAsync(); }
                catch (Exception exception) { ShowMessage(exception.Message, InfoBarSeverity.Error); }
            }
            await SaveDraftSafelyAsync();
            if (_wizard.Sources.Any(source => source.State == MediaImportSourceState.Failed))
                ShowMessage(GetString("Preview_SourcesNeedAttention", "Some sources could not be read. Retry them from Sources."), InfoBarSeverity.Warning);
            else if (_wizard.Sources.Any(source => source.State == MediaImportSourceState.Interrupted))
                ShowMessage(GetString("Preview_SourcesPaused", "Analysis stopped. What was analysed stays here; continue from Sources."), InfoBarSeverity.Informational);
            else if (!PreviewHasItems && !UnreadableGroups().Any() && _addedItemIds.Count == 0 && _wizard.HasAnalyzed)
                ShowMessage(GetString("Preview_NothingFound", "No audio or video that can be added was found in these sources."), InfoBarSeverity.Informational);
            UpdateUi();
        }
    }

    private void ReleaseWizard()
    {
        _wizard.Sources.CollectionChanged -= WizardSources_CollectionChanged;
        foreach (var source in _observedSources) source.PropertyChanged -= WizardSource_Changed;
        _observedSources.Clear();
    }
}
