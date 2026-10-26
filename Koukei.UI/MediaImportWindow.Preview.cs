using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Pages;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Koukei.UI;

/// <summary>
/// The add window shows media management over a preview library from the moment it opens: analysed media appears
/// there as it is read, and the library itself changes only when the person adds items from the preview.
/// </summary>
public sealed partial class MediaImportWindow
{
    private IImportWorkspace? _preview;
    private MediaPreviewSession? _previewSession;
    private bool _discardPreviewOnClose;
    private bool _previewAdding;
    private readonly List<Guid> _addedItemIds = [];
    private readonly HashSet<Guid> _newItemIds = [];

    private string PreviewDirectory => MediaPreviewLibrary.GetDirectory(
        Path.Combine(DataLocationHelper.UserDataLocation, "ImportPreviews"), DraftContext);

    private bool PreviewHasItems => _preview is { } preview && (preview.HasItems || preview.PendingVersionCount > 0);

    private async Task<IImportWorkspace> EnsurePreviewAsync()
    {
        if (_preview is not null) return _preview;
        var preview = await App.Services.GetRequiredService<IImportWorkspaceFactory>().OpenAsync(PreviewDirectory);
        _preview = preview;
        foreach (var id in preview.AddedItemIds) if (!_addedItemIds.Contains(id)) _addedItemIds.Add(id);
        _coordinator.Resources = preview.Services.GetRequiredService<IApplicationText>();
        _coordinator.CommitTarget = preview.Services.GetRequiredService<IServiceScopeFactory>();
        _coordinator.PrepareRequestAsync = preview.PrepareAsync;
        _coordinator.CommittedAsync = (request, result) => preview.RecordAsync(request, result);
        _coordinator.AllowIncompleteGrouping = true;
        _coordinator.PreviewBatchReadyAsync = WriteReadyToPreviewAsync;
        _coordinator.ValidateAll();
        return preview;
    }

    /// <summary>
    /// Writes what is analysed so far to the preview, so it appears while analysis goes on: ready media as media,
    /// and files that could not be read as unreadable files, as media management shows them.
    /// </summary>
    private async Task WriteReadyToPreviewAsync()
    {
        if (_preview is not { } preview || _closingDraft || _isClosed) return;
        var ready = _session.Groups.Where(group => group.CanCommit).Select(group => group.Id).ToArray();
        if (ready.Length > 0) await _coordinator.CommitReadyAsync(ready);
        var unreadable = await RegisterUnreadableFilesAsync(preview);
        if ((ready.Length > 0 || unreadable) && ContentFrame.Content is MediaOrganizationPage page) await page.ReloadPreviewAsync();
    }

    /// <summary>
    /// Files that could not be read go into the preview as files without media, with the reason: the 文件 view lists
    /// them under 需处理 and offers 重新分析 and 排除, as for the library. No placeholder media is created for them.
    /// </summary>
    private async Task<bool> RegisterUnreadableFilesAsync(IImportWorkspace preview)
    {
        var files = UnreadableGroups().SelectMany(group => group.Files.Where(file => file.NeedsAttention))
            .Where(file => !_registeredUnreadable.Contains(file.Path)).ToArray();
        if (files.Length == 0) return false;
        using var scope = preview.Services.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        foreach (var file in files)
        {
            var info = new FileInfo(file.Path);
            var registered = await bus.RegisterDiscoveredFileAsync(new MediaFileDiscovery
            {
                Path = file.Path,
                FileSize = info.Exists ? info.Length : null,
                FileCreatedAt = info.Exists ? info.CreationTimeUtc : null,
                FileModifiedAt = info.Exists ? info.LastWriteTimeUtc : null
            });
            await bus.SetFileProbeStatusAsync(registered.Id, MediaFileProbeStatus.Failed,
                file.ErrorMessage ?? GetString("Management_FileUnreadableBody", "The media information could not be read; the file may be damaged."));
            _registeredUnreadable.Add(file.Path);
        }
        return true;
    }

    private readonly HashSet<string> _registeredUnreadable = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Shows media management over the preview: the same page as the media management window.</summary>
    private void ShowPreviewPage()
    {
        if (_isClosed || _isClosing || _preview is not { } preview || ContentFrame.Content is MediaOrganizationPage) return;
        _previewSession = new MediaPreviewSession(preview, this)
        {
            CommitAsync = CommitPreviewAsync,
            UndoAddAsync = UndoAddAsync,
            ShowInLibrary = ids => MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(itemIds: ids)),
            DiscardAsync = DiscardPreviewAsync,
            Finish = () => _ = SaveAndCloseAsync(),
            Sources = PreviewSources,
            AddSourcesAsync = AddSourcesFromPreviewAsync,
            ExpandSourceAsync = ExpandSourceFromPreviewAsync,
            RetrySourceAsync = RetrySourceFromPreviewAsync,
            StopAnalysis = () => { _wizard.Stop(); _coordinator.Stop(); },
            UnreadableCount = () => UnreadableGroups().Count(),
            RetryFileAsync = RetryFileAsync,
            ExcludeFile = ExcludeFile,
            RestoreFileAsync = RestoreFileAsync,
            IsStarting = IsStarting,
            RequiredPrimaryCategory = _primaryCategory,
            ContextText = ContextText,
            TypeOptions = _typeOptions,
            SelectedType = SelectedType,
            TypeLocked = TypeLocked,
            SelectType = SelectType,
            PendingSources = PendingSources,
            SetIncludeSubfolders = SetIncludeSubfolders,
            RemovePendingSource = RemovePendingSource,
            AnalyzePendingAsync = () => AnalyzeSourcesAsync(),
            SavedDraftsAsync = SavedDraftsAsync
        };
        if (_pendingMessage is { } message)
        {
            _pendingMessage = null;
            _previewSession.ShowMessage(message.Text, message.Severity);
        }
        var route = new MediaOrganizationNavigationRoute(
            _requestedFamily is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video ? _requestedFamily : null,
            _preferredCategory)
        { Preview = _previewSession };
        ContentFrame.Navigate(typeof(MediaOrganizationPage), route, new SuppressNavigationTransitionInfo());
        UpdatePreviewActivity();
    }

    /// <summary>Nothing has been analysed into this add yet: the page shows how to start.</summary>
    private bool IsStarting() => !_analyzingBatch && !_session.IsDiscovering && !PreviewHasItems && _addedItemIds.Count == 0 && !UnreadableGroups().Any();

    /// <summary>Tells the preview what the window is doing: analysing (with its progress) or nothing.</summary>
    private void UpdatePreviewActivity()
    {
        if (_previewSession is not { } session || _previewAdding) return;
        if (!_analyzingBatch && !_session.IsDiscovering) { session.SetActivity(null); return; }
        var found = _coordinator.BatchAddedCount;
        var read = _coordinator.BatchReadCount;
        var headline = _wizard.CurrentSource is { } current
            ? string.Format(CultureInfo.CurrentCulture, GetString("Preview_AnalyzingSourceFormat", "Analysing {0} ({1} / {2}) · Found {3} files, read {4}"),
                current.DisplayName, _wizard.BatchSourceIndex, _wizard.BatchSourceCount, found, read)
            : string.Format(CultureInfo.CurrentCulture, GetString("Preview_AnalyzingFormat", "Analysing · Found {0} files, read {1}"), found, read);
        session.SetActivity(new MediaPreviewActivity(MediaPreviewActivityKind.Analyzing, headline));
    }

    private IReadOnlyList<MediaPreviewSource> PreviewSources() => _wizard.Sources
        .Where(source => source.State != MediaImportSourceState.Pending)
        .Select(source => new MediaPreviewSource(source.DisplayName, source.Path, source.IsFolder, source.StatusText,
            source.CanExpand && !WizardBusy, source.CanSkip && !WizardBusy))
        .ToArray();

    private Task AddSourcesFromPreviewAsync(bool folder) =>
        PickAndAnalyzeAsync(folder ? MediaImportWindowStartMode.Folder : MediaImportWindowStartMode.Files, false);

    private async Task ExpandSourceFromPreviewAsync(MediaPreviewSource source)
    {
        if (WizardBusy || _wizard.Sources.FirstOrDefault(value => value.Path == source.Path) is not { } match || !_wizard.Expand(match)) return;
        ScheduleDraftSave();
        await AnalyzeSourcesAsync();
    }

    private async Task RetrySourceFromPreviewAsync(MediaPreviewSource source)
    {
        if (_wizard.Sources.FirstOrDefault(value => value.Path == source.Path) is { } match) await AnalyzeSourcesAsync(match);
    }

    /* ---- Files that could not be read: unreadable files in the preview ---- */

    /// <summary>Analysed media whose file could not be read, so it is in the preview only as an unreadable file.</summary>
    private IEnumerable<MediaImportGroupViewModel> UnreadableGroups() => _session.Groups.Where(group =>
        !group.IsIgnored && !group.IsPreparing && !group.CanCommit && group.Files.Any(file => file.NeedsAttention) &&
        group.Files.All(file => file.CommittedMediaItemId is null));

    private MediaImportGroupViewModel? GroupOf(string path) => _session.Groups.FirstOrDefault(group =>
        group.Files.Any(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)));

    /// <summary>重新分析 in the 文件 view: the add reads the file again, and media it can read now goes to the preview.</summary>
    private async Task RetryFileAsync(string path)
    {
        if (WizardBusy || GroupOf(path) is not { } group) return;
        try
        {
            await _coordinator.RetryAsync([group]);
            await WriteReadyToPreviewAsync();
            await SaveDraftSafelyAsync();
        }
        catch (Exception exception) { ShowMessage(exception.Message, InfoBarSeverity.Error); }
        finally { UpdateUi(); }
    }

    /// <summary>排除 in the 文件 view: the add leaves the file's media out as well.</summary>
    private void ExcludeFile(string path)
    {
        if (WizardBusy || GroupOf(path) is not { IsIgnored: false } group) return;
        _coordinator.Ignore([group]);
        ScheduleDraftSave();
        UpdateUi();
    }

    private async Task RestoreFileAsync(string path)
    {
        if (WizardBusy || GroupOf(path) is not { IsIgnored: true } group) return;
        await _coordinator.RestoreIgnoredAsync([group]);
        ScheduleDraftSave();
        UpdateUi();
    }

    /* ---- Adding the preview to the library ---- */

    private async Task<MediaPreviewCommitResult?> CommitPreviewAsync(IReadOnlyCollection<Guid> itemIds, bool addPendingVersions,
        IProgress<int>? progress, CancellationToken cancellationToken)
    {
        if (_preview is not { } preview) return null;
        var total = itemIds.Count + (addPendingVersions ? preview.PendingVersionCount : 0);
        var headline = GetString("Preview_AddingFormat", "Adding {0} / {1} · What is added is kept");
        _previewAdding = true;
        _previewSession?.SetActivity(new MediaPreviewActivity(MediaPreviewActivityKind.Adding,
            string.Format(CultureInfo.CurrentCulture, headline, 0, total), 0, Math.Max(1, total)));
        var report = new Progress<int>(done =>
        {
            progress?.Report(done);
            _previewSession?.SetActivity(new MediaPreviewActivity(MediaPreviewActivityKind.Adding,
                string.Format(CultureInfo.CurrentCulture, headline, done, total), done, Math.Max(1, total)));
        });
        try
        {
            var result = await preview.CommitAsync(itemIds, report, cancellationToken, addPendingVersions);
            foreach (var id in result.AddedItemIds.Where(id => !_addedItemIds.Contains(id))) _addedItemIds.Add(id);
            _newItemIds.UnionWith(result.NewItemIds);
            if (result.NewItemIds.Count > 0)
            {
                // Online information is looked up for new media once they are in the library, as a direct import did.
                try
                {
                    await App.Services.GetRequiredService<IMetadataRefreshCoordinator>().StartAsync(new MetadataRefreshRequest
                    {
                        ItemIds = result.NewItemIds, Trigger = MetadataRefreshTrigger.Import, AutomaticallyApplyHighConfidenceMatches = true,
                        Mode = MetadataApplyMode.FillMissing, ImagePolicy = MetadataImagePolicy.FillMissing
                    });
                }
                catch (Exception exception) { System.Diagnostics.Debug.WriteLine($"Metadata refresh could not start: {exception.Message}"); }
            }
            await SaveDraftSafelyAsync();
            return result;
        }
        finally
        {
            _previewAdding = false;
            _previewSession?.SetActivity(null);
            UpdatePreviewActivity();
        }
    }

    private async Task<int> UndoAddAsync(IReadOnlyCollection<Guid> itemIds)
    {
        if (_preview is not { } preview) return 0;
        var restored = await preview.UndoAsync(itemIds);
        foreach (var id in itemIds) { _addedItemIds.Remove(id); _newItemIds.Remove(id); }
        await SaveDraftSafelyAsync();
        return restored;
    }

    private async Task<bool> DiscardPreviewAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = WindowRoot.XamlRoot,
            Title = GetString("Preview_DiscardTitle", "Discard the preview?"),
            Content = GetString("Preview_DiscardDescription", "The analysed media and your changes here are removed. The library and the files on disk are not changed."),
            PrimaryButtonText = GetString("Preview_DiscardAction", "Discard"),
            CloseButtonText = GetString("Common_CancelButton/Content", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        _discardPreviewOnClose = true;
        if (await SaveAndCloseAsync(discard: true)) return true;
        _discardPreviewOnClose = false;
        return false;
    }

    /// <summary>Releases the preview when the window closes; an emptied or discarded preview is deleted.</summary>
    private void ReleasePreview()
    {
        if (_preview is not { } preview) return;
        _preview = null;
        var discard = _discardPreviewOnClose || !(preview.HasItems || preview.PendingVersionCount > 0);
        // Released off the UI thread, after the window's own teardown.
        _ = Task.Run(async () =>
        {
            try
            {
                if (discard) await preview.DiscardAsync();
                else await preview.DisposeAsync();
            }
            catch (Exception exception) { App.WriteStartupDiagnostic("The preview library could not be released.", exception); }
        });
    }

    /// <summary>What the window reports to its caller once it has worked through the preview.</summary>
    private DirectMediaImportResult CreatePreviewResult(bool wasCanceled) => new(
        wasCanceled, _newItemIds.Count, _addedItemIds.Count - _newItemIds.Count, 0, _addedItemIds.ToArray(), false);
}
