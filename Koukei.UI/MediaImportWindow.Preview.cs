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
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Koukei.UI;

/// <summary>
/// Once analysis starts the add window shows media management over a preview library: analysed media appears
/// there as it is read, and the library itself changes only when the person adds items from the preview.
/// </summary>
public sealed partial class MediaImportWindow
{
    private IImportWorkspace? _preview;
    private MediaPreviewSession? _previewSession;
    private bool _showPreview;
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
        _coordinator.CommitTarget = preview.Services.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>();
        _coordinator.PrepareRequestAsync = preview.PrepareAsync;
        _coordinator.CommittedAsync = (request, result) => preview.RecordAsync(request, result);
        _coordinator.AllowIncompleteGrouping = true;
        _coordinator.PreviewBatchReadyAsync = WriteReadyToPreviewAsync;
        _coordinator.ValidateAll();
        return preview;
    }

    /// <summary>A preview left by an earlier session of this add window opens with its draft.</summary>
    private async Task RestorePreviewAsync()
    {
        if (!MediaPreviewLibrary.Exists(PreviewDirectory)) return;
        try
        {
            await EnsurePreviewAsync();
            if (PreviewHasItems) ShowPreviewPage();
        }
        catch (Exception exception) { ShowMessage(exception.Message, InfoBarSeverity.Error); }
    }

    /// <summary>Analysis runs in the preview: switch to it as soon as analysis starts.</summary>
    private async Task BeginPreviewAnalysisAsync()
    {
        await EnsurePreviewAsync();
        ShowPreviewPage();
        UpdatePreviewActivity();
    }

    /// <summary>Writes the items that are ready so far to the preview, so they appear while analysis goes on.</summary>
    private async Task WriteReadyToPreviewAsync()
    {
        if (_preview is null || _closingDraft || _isClosed) return;
        var ready = _session.Groups.Where(group => group.CanCommit).Select(group => group.Id).ToArray();
        if (ready.Length == 0) return;
        await _coordinator.CommitReadyAsync(ready);
        if (PreviewFrame.Content is MediaOrganizationPage page) await page.ReloadPreviewAsync();
    }

    /// <summary>Writes every ready item to the preview library and shows it in media management.</summary>
    private async Task ShowPreviewAsync()
    {
        if (_closingDraft || _isClosed) return;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            await EnsurePreviewAsync();
            var ready = _session.Groups.Where(group => group.CanCommit).Select(group => group.Id).ToArray();
            if (ready.Length > 0) await _coordinator.CommitReadyAsync(ready);
            await SaveDraftSafelyAsync();
            if (_closingDraft || _isClosed) return;
            if (PreviewHasItems || _showPreview) ShowPreviewPage();
            else if (ready.Length > 0)
                ShowMessage(GetString("Preview_NothingWritten", "None of the analysed items could be placed in the preview. Check them in the list."), InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { ShowMessage(exception.Message, InfoBarSeverity.Error); }
        finally { UpdateUi(); }
    }

    private void ShowPreviewPage()
    {
        if (_preview is not { } preview) return;
        if (PreviewFrame.Content is MediaOrganizationPage page) _ = page.ReloadPreviewAsync();
        else
        {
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
                HeldBackCount = () => _session.Groups.Count(group => !group.IsIgnored && group.Files.All(file => file.CommittedMediaItemId is null)),
                ShowHeldBack = ShowQueue
            };
            var route = new MediaOrganizationNavigationRoute(
                _requestedFamily is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video ? _requestedFamily : null,
                _preferredCategory)
            { Preview = _previewSession };
            PreviewFrame.Navigate(typeof(MediaOrganizationPage), route, new SuppressNavigationTransitionInfo());
        }
        _showPreview = true;
        UpdatePreviewVisibility();
    }

    /// <summary>Shows the add window's own list, where files that could not be read are retried or removed.</summary>
    private void ShowQueue()
    {
        _showPreview = false;
        UpdatePreviewVisibility();
        NavigateWizard(MediaImportWizardStep.Review);
        UpdateUi();
    }

    private void UpdatePreviewVisibility()
    {
        ImportScaffold.Visibility = _showPreview ? Visibility.Collapsed : Visibility.Visible;
        PreviewFrame.Visibility = _showPreview ? Visibility.Visible : Visibility.Collapsed;
    }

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

    /// <summary>In the queue, the commit button sends ready items to the preview, or returns to it.</summary>
    private void UpdatePreviewCommand()
    {
        var scope = _session.GetCommitScope().Count;
        if (scope == 0 && PreviewHasItems)
        {
            ImportButton.Content = string.Format(CultureInfo.CurrentCulture,
                GetString("Preview_ReturnFormat", "Back to the preview · {0} items"), _preview!.Count);
            ImportButton.IsEnabled = !WizardBusy && !_closingDraft;
            ImportButton.Visibility = Visibility.Visible;
        }
        else
            ImportButton.Content = string.Format(CultureInfo.CurrentCulture,
                GetString("Preview_OrganizeFormat", "Organize {0} items"), scope);
        AutomationProperties.SetName(ImportButton, ImportButton.Content?.ToString());
        UpdatePreviewActivity();
    }

    private IReadOnlyList<MediaPreviewSource> PreviewSources() => _wizard.Sources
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
        wasCanceled, _newItemIds.Count, _addedItemIds.Count - _newItemIds.Count, 0, _addedItemIds.ToArray(), _openMetadataEditorAfterClose);
}
