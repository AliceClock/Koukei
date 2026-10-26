using Koukei.Application.Workspaces;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Channels;
using Koukei.Application.Models;
using Koukei.Metadata.Local;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Workspaces;

internal sealed class MediaImportSessionCoordinator : IDisposable
{
    private readonly MediaImportSessionViewModel _session;
    private readonly ILocalMediaImportProbe _probe;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MediaContentChangeNotifier _changes;

    private IApplicationText _resources;
    public IApplicationText Resources { set => _resources = value ?? throw new ArgumentNullException(nameof(value)); }
    private readonly MediaLibraryItemKind _requestedFamily;
    private readonly MediaLibraryCategory? _preferredCategory;
    private readonly Guid? _playlistId;
    private readonly Guid? _lockedRelatedOwnerId;
    private readonly MediaImportPathRegistry _knownPaths = new();
    public HashSet<string> ExcludedPaths => _knownPaths.ExcludedPaths;
    public bool ReincludeFile(string path) => _knownPaths.Reinclude(path);
    private readonly HashSet<Guid> _batchReadIds = [];
    public int BatchAddedCount { get; private set; }
    public int BatchReadCount => _batchReadIds.Count;
    public IReadOnlyList<FolderScanIssue> SourceIssues { get; private set; } = [];
    public void BeginDiscoveryBatch() { ResetOperationCancellation(); BatchAddedCount = 0; _batchReadIds.Clear(); SourceIssues = []; }
    private readonly HashSet<Guid> _affectedItemIds = [];
    private CancellationTokenSource _operationCancellation = new();
    private bool _disposed;

    public MediaImportSessionCoordinator(
        MediaImportSessionViewModel session,
        ILocalMediaImportProbe probe,
        IServiceScopeFactory scopeFactory,
        MediaContentChangeNotifier changes,
        MediaLibraryItemKind requestedFamily,
        MediaLibraryCategory? preferredCategory,
        Guid? playlistId,
        Guid? lockedRelatedOwnerId, IApplicationText resources)
    {
        _resources = resources;
        _session = session;
        _probe = probe;
        _scopeFactory = scopeFactory;
        _changes = changes;
        _requestedFamily = requestedFamily;
        _preferredCategory = preferredCategory;
        _playlistId = playlistId;
        _lockedRelatedOwnerId = lockedRelatedOwnerId;
    }

    /// <summary>
    /// Where commits are written. The add window points this at its preview library, so analysed media can be
    /// managed before anything reaches the real library; lookups and duplicate checks still read the library.
    /// </summary>
    public string? PrimaryCategory { get; set; }
    public string? RequiredPrimaryCategory { get; set; }
    public IServiceScopeFactory? CommitTarget { get; set; }

    /// <summary>Rewrites each commit request for <see cref="CommitTarget"/>; null leaves that file for later.</summary>
    public Func<MediaImportCommitRequest, CancellationToken, Task<MediaImportCommitRequest?>>? PrepareRequestAsync { get; set; }

    /// <summary>Reports each written file with the request the import window originally built for it.</summary>
    public Func<MediaImportCommitRequest, MediaImportCommitResult, Task>? CommittedAsync { get; set; }

    /// <summary>
    /// The preview library accepts episodes without a series and tracks without an album; it keeps them
    /// ungrouped and flags them, so they are completed in media management instead of blocking analysis.
    /// </summary>
    public bool AllowIncompleteGrouping { get; set; }

    private IServiceScopeFactory WriteScopes => CommitTarget ?? _scopeFactory;

    public int ImportedCount { get; private set; }
    public int ExistingCount { get; private set; }
    public int SkippedCount { get; private set; }
    public IReadOnlyList<Guid> AffectedItemIds => _affectedItemIds.ToArray();

    private bool HasActiveOperation => _session.IsDiscovering ||
        _session.Phase == MediaImportSessionPhase.Committing ||
        _session.Groups.Any(group => group.Files.Any(file => file.State == MediaImportFileState.Probing));

    public List<MediaImportSourceDraft> Sources { get; } = [];
    public bool IsStopRequested => _operationCancellation.IsCancellationRequested;
    private MediaLibraryCategory? _discoveryCategory;
    private MediaLibraryItemKind DiscoveryFamily => _requestedFamily != MediaLibraryItemKind.Unknown
        ? _requestedFamily : _discoveryCategory is { } category
            ? MediaLibraryCategoryCatalog.GetFamily(category) : MediaLibraryItemKind.Unknown;

    public void SetDiscoveryCategory(MediaLibraryCategory? category)
    {
        if (HasActiveOperation) throw new InvalidOperationException("Discovery is already running.");
        _discoveryCategory = _preferredCategory ?? category;
    }
    public Func<Task>? CheckpointAsync { get; set; }
    public Func<Task>? PreviewBatchReadyAsync { get; set; }
    private readonly SemaphoreSlim _previewFlush = new(1, 1);
    private int _previewCompleted;
    private long _lastPreviewFlush = Stopwatch.GetTimestamp();
    private async Task FlushPreviewAsync(bool force = false)
    {
        if (PreviewBatchReadyAsync is null) return;
        await _previewFlush.WaitAsync();
        try {
            if (!force && (_previewCompleted == 0 || (_previewCompleted < 32 && Stopwatch.GetElapsedTime(_lastPreviewFlush) < TimeSpan.FromMilliseconds(250)))) return;
            _previewCompleted = 0;
            _lastPreviewFlush = Stopwatch.GetTimestamp();
            await PreviewBatchReadyAsync();
            if (CheckpointAsync is not null) await CheckpointAsync();
        } finally { _previewFlush.Release(); }
    }

    private async Task FlushPreviewPeriodicallyAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try { while (await timer.WaitForNextTickAsync(token)) await FlushPreviewAsync(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private IReadOnlyList<(MediaImportGroupViewModel Group, MediaImportFileViewModel File)> AddBatch(IReadOnlyList<string> paths)
    {
        var added = new List<(MediaImportGroupViewModel, MediaImportFileViewModel)>();
        using (_session.DeferRefresh())
        foreach (var rawPath in paths.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            string path;
            try { path = Path.GetFullPath(rawPath.Trim()); }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            { _session.Notice = GetString("MediaImport_InvalidPath", "A selected path is invalid."); continue; }
            if (!MediaImportFileTypes.All.Contains(Path.GetExtension(path)) || ExcludedPaths.Contains(path) || !_knownPaths.TryAdd(path)) continue;
            var file = new MediaImportFileViewModel(path);
            var version = new MediaImportVersionViewModel();
            version.Files.Add(file);
            var group = new MediaImportGroupViewModel { Title = Path.GetFileNameWithoutExtension(path) };
            group.AttachVersion(version);
            _session.Add(group);
            added.Add((group, file));
            BatchAddedCount++;
        }
        return added;
    }

    public Task AddPathsAsync(IEnumerable<string> paths) => DiscoverAsync(EnumeratePathsAsync(paths));

    private static async IAsyncEnumerable<string> EnumeratePathsAsync(IEnumerable<string> paths)
    {
        foreach (var path in paths) { yield return path; await Task.Yield(); }
    }

    private async Task DiscoverAsync(IAsyncEnumerable<string> paths)
    {
        ThrowIfDisposed();
        if (HasActiveOperation) return;
        ResetOperationCancellation();
        _session.IsDiscovering = true;
        using var timerCancellation = new CancellationTokenSource();
        var flushTask = FlushPreviewPeriodicallyAsync(timerCancellation.Token);
        try
        {
            await MediaImportDiscoveryPipeline.RunAsync(paths, AddBatch,
                (item, token) => ProbeAsync(item.Group, item.File, token), _operationCancellation.Token);
        }
        catch (OperationCanceledException) when (_operationCancellation.IsCancellationRequested) { }
        finally { timerCancellation.Cancel(); try { await flushTask; } finally { _session.IsDiscovering = false; ValidateAll(); await FlushPreviewAsync(force: true); } }
    }

    public async Task<int> AddFolderAsync(string folderPath, bool includeSubdirectories, bool onlyNewFiles = false)
    {
        if (HasActiveOperation) return 0;
        var source = Sources.FirstOrDefault(value => SamePath(value.Path, folderPath)) ??
            new MediaImportSourceDraft { Path = folderPath, IncludeSubdirectories = includeSubdirectories };
        if (!Sources.Contains(source)) Sources.Add(source);
        source.IncludeSubdirectories = includeSubdirectories;
        source.OnlyNewFiles = onlyNewFiles;
        source.Completed = false;
        var issues = new System.Collections.Concurrent.ConcurrentQueue<FolderScanIssue>();
        var before = _session.Groups.Count;
        if (CheckpointAsync is not null) await CheckpointAsync();
        using var scanScope = _scopeFactory.CreateScope();
        await DiscoverAsync(scanScope.ServiceProvider.GetRequiredService<IFolderScanBus>().ScanAsync(
            folderPath, includeSubdirectories, GetExtensions(DiscoveryFamily), onlyNewFiles, issues.Enqueue));
        source.Completed = !_operationCancellation.IsCancellationRequested;
        SourceIssues = issues.ToArray();
        if (SourceIssues.Any(issue => issue.Code is not ("ReparsePointSkipped" or "HiddenDirectorySkipped")))
            source.Completed = false;
        if (!issues.IsEmpty)
            _session.Notice = string.Format(CultureInfo.CurrentCulture,
                GetString("MediaImport_EnumerationIssues", "Skipped {0} inaccessible locations."), issues.Count);
        return _session.Groups.Count - before;
    }

    public async Task RestoreAsync(MediaImportDraft draft)
    {
        ExcludedPaths.UnionWith(draft.ExcludedPaths);
        foreach (var saved in draft.Sources)
        {
            var wizardSource = draft.WizardSources.FirstOrDefault(source => SamePath(source.Path, saved.Path));
            if (wizardSource is null) continue;
            saved.IncludeSubdirectories = wizardSource.IncludeSubdirectories;
            saved.OnlyNewFiles = wizardSource.OnlyNewFiles;
            saved.Completed = wizardSource.State is MediaImportSourceState.Completed or MediaImportSourceState.Skipped;
        }
        Sources.AddRange(draft.Sources);
        var savedFiles = draft.Groups.SelectMany(group => group.Versions).SelectMany(version => version.Files).ToDictionary(file => file.Id);
        foreach (var saved in draft.Groups)
        {
            var group = saved.Restore();
            group.CategoryDisplayName = CategoryName(group.Category, group.DetectedKind);
            _session.Add(group);
            foreach (var file in group.Files) _knownPaths.TryAdd(file.Path);
        }
        var preflight = await PreflightAsync(_session.Groups.SelectMany(group => group.Files).Select(file => file.Path).ToArray(), CancellationToken.None);
        foreach (var group in _session.Groups)
        {
            foreach (var file in group.Files)
            {
                var saved = savedFiles[file.Id];
                var match = preflight.Matches.FirstOrDefault(value => SamePath(value.Path, file.Path) && value.MediaItemId is not null);
                file.ExistingMediaItemId = match?.MediaItemId;
                var fingerprint = await Task.Run(() =>
                {
                    try
                    {
                        var info = new FileInfo(file.Path);
                        return (Exists: info.Exists, Matches: info.Exists && info.Length == saved.Length && info.LastWriteTimeUtc == saved.ModifiedUtc);
                    }
                    catch (IOException) { return (Exists: false, Matches: false); }
                    catch (UnauthorizedAccessException) { return (Exists: false, Matches: false); }
                });
                var disposition = MediaImportDraftReconciler.Evaluate(saved, match?.MediaItemId,
                    fingerprint.Exists, fingerprint.Matches,
                    group.ResultMediaItemId ?? (group.Intent == MediaImportIntent.Version ? group.TargetItemId : null));
                switch (disposition)
                {
                    case MediaImportRestoreDisposition.Committed:
                        RecordAffected(file, match!.MediaItemId);
                        group.ResultMediaItemId = match.MediaItemId;
                        file.SetState(MediaImportFileState.Imported, GetString("MediaImport_StatusImported", "Imported"));
                        var recoveredNewMedia = saved.State == MediaImportFileState.Importing &&
                            saved.ExistingId is null && group.ResultMediaItemId is not null &&
                            group.Intent is MediaImportIntent.New or MediaImportIntent.Related;
                        file.CommitStatus ??= recoveredNewMedia ? MediaImportCommitStatus.Imported : MediaImportCommitStatus.Existing;
                        group.IsNewMedia |= recoveredNewMedia;
                        break;
                    case MediaImportRestoreDisposition.MissingItem:
                    case MediaImportRestoreDisposition.ChangedOwner:
                    case MediaImportRestoreDisposition.MissingSource:
                        file.CommittedMediaItemId = null;
                        file.CommitStatus = null;
                        file.ErrorCode = "restore." + disposition;
                        file.ErrorMessage = GetString("MediaImport_Restore" + disposition, "The file or its library target has changed. Review before continuing.");
                        file.SetState(MediaImportFileState.Failed, file.ErrorMessage);
                        if (disposition == MediaImportRestoreDisposition.MissingItem) group.ResultMediaItemId = null;
                        break;
                    case MediaImportRestoreDisposition.Reprobe:
                        file.SetState(MediaImportFileState.Pending, GetString("MediaImport_RestoreRecheck", "Read the file again to continue."));
                        break;
                    case MediaImportRestoreDisposition.Ready:
                    case MediaImportRestoreDisposition.Existing:
                        file.SetState(disposition == MediaImportRestoreDisposition.Ready ? MediaImportFileState.Ready : MediaImportFileState.Existing,
                            GetString("MediaImport_StateReady", "Ready"));
                        break;
                }
            }
            if (group.TargetItemId is { } target && (group.Intent is MediaImportIntent.Version or MediaImportIntent.Related))
            {
                using var scope = _scopeFactory.CreateScope();
                if (await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(target) is null)
                { group.TargetItemId = null; group.TargetDisplayName = null; }
            }
            // A recovered receipt never starts network work until the user continues.
            if (!group.IsCompleted) await PrepareAlbumAsync(group);
            if (group.IsNewMedia && group.MetadataJobId is null && group.MetadataState == MediaImportMetadataState.None)
                group.MetadataState = MediaImportMetadataState.Interrupted;
            group.RefreshAggregate();
        }
        ImportedCount = _session.Groups.SelectMany(group => group.Files).Count(file => file.CommitStatus == MediaImportCommitStatus.Imported);
        ExistingCount = _session.Groups.SelectMany(group => group.Files).Count(file => file.CommitStatus == MediaImportCommitStatus.Existing);
        _session.CheckedGroupIds.UnionWith(draft.CheckedIds.Where(id => _session.Groups.Any(group => group.Id == id)));
        ValidateAll();
    }

    public async Task ResumeDiscoveryAsync()
    {
        if (HasActiveOperation) return;
        ResetOperationCancellation();
        foreach (var source in Sources.Where(source => !source.Completed).ToArray())
        {
            await AddFolderAsync(source.Path, source.IncludeSubdirectories, source.OnlyNewFiles);
            if (_operationCancellation.IsCancellationRequested) return;
        }
        await ResumePendingFilesAsync();
    }

    public async Task ResumePendingFilesAsync(MediaImportWizardSource? source = null)
    {
        if (HasActiveOperation) return;
        ResetOperationCancellation();
        _session.IsDiscovering = true;
        try
        {
        foreach (var group in _session.Groups.ToArray())
        foreach (var file in group.Files.Where(file => file.State == MediaImportFileState.Pending).ToArray())
        {
            if (source is not null && !source.ContainsPath(file.Path)) continue;
            if (_operationCancellation.IsCancellationRequested) return;
            await ProbeAsync(group, file, _operationCancellation.Token, preserveUserValues: group.DetectedKind != MediaLibraryItemKind.Unknown);
        }
        ValidateAll();
        }
        finally { _session.IsDiscovering = false; }
    }

    public async Task RetryAsync(IEnumerable<MediaImportGroupViewModel> groups)
    {
        if (HasActiveOperation) return;
        ResetOperationCancellation();
        _session.ResumePending();
        foreach (var group in groups.Distinct().ToArray())
        {
            foreach (var file in group.Files.Where(file =>
                         (file.State is MediaImportFileState.Failed or MediaImportFileState.Pending) && !file.IsCommitted))
            {
                await ProbeAsync(group, file, _operationCancellation.Token, preserveUserValues: file.Probe is not null);
            }
        }
        ValidateAll();
    }

    public MediaImportGroupViewModel? Merge(
        IReadOnlyList<MediaImportGroupViewModel> groups,
        MediaImportMergeMode mode)
    {
        var source = groups.Where(group => _session.Groups.Contains(group) && !group.IsCompleted).Distinct().ToArray();
        if (source.Length < 2 || mode == MediaImportMergeMode.SameVersion && source.Select(group => group.DetectedKind).Distinct().Count() != 1) return null;
        var target = source[0];
        foreach (var group in source) MediaImportLocalPrefill.CaptureUserValues(group);
        if (mode == MediaImportMergeMode.SameVersion)
        {
            var version = target.Versions.First();
            foreach (var group in source.Skip(1))
            {
                foreach (var otherVersion in group.Versions.ToArray())
                {
                    var files = otherVersion.Files.ToArray();
                    group.DetachVersion(otherVersion);
                    foreach (var file in files) target.AddFile(version, file);
                }
                _session.Remove(group);
            }
            var part = 1;
            foreach (var file in version.Files) file.PartIndex = part++;
        }
        else
        {
            foreach (var group in source.Skip(1))
            {
                foreach (var version in group.Versions.ToArray())
                {
                    group.DetachVersion(version);
                    if (string.IsNullOrWhiteSpace(version.EditionName) && string.IsNullOrWhiteSpace(version.VersionLabel))
                    {
                        version.VersionLabel = group.Title;
                    }
                    target.AttachVersion(version);
                }
                _session.Remove(group);
            }
        }
        target.RefreshAggregate();
        _session.SelectedGroup = target;
        ValidateAll();
        return target;
    }

    public IReadOnlyList<MediaImportGroupViewModel> Split(MediaImportGroupViewModel group)
    {
        var files = group.Files.ToArray();
        if (files.Length < 2 || group.IsCompleted) return [];
        foreach (var version in group.Versions.ToArray()) group.DetachVersion(version);
        _session.Remove(group);
        var result = new List<MediaImportGroupViewModel>();
        foreach (var file in files)
        {
            var version = new MediaImportVersionViewModel();
            version.Files.Add(file);
            var created = new MediaImportGroupViewModel
            {
                Title = Path.GetFileNameWithoutExtension(file.FileName),
                DetectedKind = file.DetectedKind,
                Category = group.Category,
                IsPrimaryCategoryFromMetadata = group.IsPrimaryCategoryFromMetadata, PrimaryCategory = group.PrimaryCategory, ContentForm = group.ContentForm,
                CategoryDisplayName = group.CategoryDisplayName,
                Artist = group.Artist,
                Album = group.Album,
                ExistingAlbumId = group.ExistingAlbumId,
                NewAlbumDraftId = group.NewAlbumDraftId,
                NewAlbumName = group.NewAlbumName,
                Intent = file.ExistingMediaItemId is null ? MediaImportIntent.New : MediaImportIntent.Existing
            };
            created.AttachVersion(version);
            MediaImportLocalPrefill.Apply(created, file);
            MediaImportLocalPrefill.RestoreUserValues(created, file.UserValues);
            foreach (var field in group.EditedFields)
            {
                var property = typeof(MediaImportGroupViewModel).GetProperty(field);
                if (property?.CanWrite == true) property.SetValue(created, property.GetValue(group));
            }
            created.EditedFields.UnionWith(group.EditedFields);
            if (group.EditedFields.Contains("CollectionName"))
            { created.ExistingCollectionId = group.ExistingCollectionId; created.NewCollectionDraftId = group.NewCollectionDraftId; }
            if (group.EditedFields.Contains("AlbumTarget"))
            { created.ExistingAlbumId = group.ExistingAlbumId; created.NewAlbumDraftId = group.NewAlbumDraftId; created.NewAlbumName = group.NewAlbumName; }
            else if (!created.EditedFields.Contains("AlbumTarget") && (created.Album != group.Album || created.AlbumArtist != group.AlbumArtist || !MediaImportLocalPrefill.Compatible(created.AlbumYear, group.AlbumYear)))
            { created.ExistingAlbumId = null; created.NewAlbumDraftId = null; created.NewAlbumName = null; }
            created.AlbumIdentity = group.AlbumIdentity;
            _session.Add(created);
            result.Add(created);
        }
        ValidateAll();
        return result;
    }

    public void Ignore(IEnumerable<MediaImportGroupViewModel> groups)
    {
        foreach (var group in groups)
        {
            group.MarkIgnored(GetString("MediaImport_StatusIgnored", "Ignored"));
        }
        ValidateAll();
    }

    public async Task RestoreIgnoredAsync(
        IEnumerable<MediaImportGroupViewModel> groups,
        MediaImportIntent? intent = null)
    {
        if (HasActiveOperation) return;
        ResetOperationCancellation();
        _session.ResumePending();
        var pending = new List<(MediaImportGroupViewModel Group, MediaImportFileViewModel File)>();
        foreach (var group in groups.Where(group => group.IsIgnored).Distinct().ToArray())
        {
            var restoredPending = group.RestoreIgnored(
                intent ?? group.LastNonIgnoreIntent,
                GetString("MediaImport_StatusPreparing", "Analyzing"),
                GetString("MediaImport_StateReady", "Ready"),
                GetString("MediaImport_StatusExisting", "Already in library"));
            pending.AddRange(restoredPending.Select(file => (group, file)));
        }

        foreach (var (group, file) in pending)
            await ProbeAsync(group, file, _operationCancellation.Token);
        ValidateAll();
    }

    public void Remove(IEnumerable<MediaImportGroupViewModel> groups)
    {
        foreach (var group in groups.Where(group => !group.IsCompleted || group.IsIgnored).Distinct().ToArray())
        {
            foreach (var file in group.Files)
            {
                _knownPaths.Exclude(file.Path);
            }
            _session.Remove(group);
        }
    }

    public async Task CommitReadyAsync(IReadOnlyCollection<Guid> groupIds)
    {
        ThrowIfDisposed();
        var incremental = CommitTarget is not null && _session.IsDiscovering;
        if (!incremental && (HasActiveOperation || _session.PreparingCount > 0)) return;
        if (!incremental) ResetOperationCancellation();
        ValidateAll();
        ArgumentNullException.ThrowIfNull(groupIds);
        var requestedIds = groupIds.ToHashSet();
        var plan = _session.Groups.Where(group => group.CanCommit && requestedIds.Contains(group.Id)).ToArray();
        if (plan.Length == 0) return;

        using var notifications = _changes.DeferNotifications();
        _session.Phase = MediaImportSessionPhase.Committing;
        try
        {
            await RefreshPreflightAsync(plan, _operationCancellation.Token);
            ValidateAll();
            plan = plan.Where(group => group.CanCommit).ToArray();
            if (plan.Length == 0) return;
            var commitPlan = BuildCommitPlan(plan);
            if (CheckpointAsync is not null) await CheckpointAsync();

            foreach (var group in commitPlan.Groups)
            {
                if (_operationCancellation.IsCancellationRequested) break;
                await CommitGroupAsync(group, _operationCancellation.Token);
            }
        }
        finally
        {
            ValidateAll();
            _session.MarkCommitFinished();
        }
    }

    public void Stop()
    {
        if (!_operationCancellation.IsCancellationRequested) _operationCancellation.Cancel();
    }

    public DirectMediaImportResult CreateResult(bool wasCanceled, bool openMetadataEditor) => new(
        wasCanceled,
        ImportedCount,
        ExistingCount,
        SkippedCount,
        AffectedItemIds,
        openMetadataEditor)
    {
        Items = _session.Groups.Select(group => new MediaImportItemResult(
            group.Id, group.ResultMediaItemId, group.IsNewMedia,
            group.Files.Count(file => file.CommitStatus == MediaImportCommitStatus.Imported),
            group.Files.Count(file => file.CommitStatus == MediaImportCommitStatus.Existing),
            group.Files.Count(file => file.State == MediaImportFileState.Failed), group.MetadataState)).ToArray()
    };

    public void ValidateAll()
    {
        using (_session.DeferRefresh())
        {
            foreach (var group in _session.Groups) UpdateValidation(group);
            _session.Refresh();
        }
    }

    public void ValidateGroup(MediaImportGroupViewModel group)
    {
        using (_session.DeferRefresh())
        {
            UpdateValidation(group);
            _session.Refresh();
        }
    }

    private void UpdateValidation(MediaImportGroupViewModel group)
    {
        group.SetValidation(Validate(group));
        if (group.IsIgnored)
            group.SetStatusText(GetString("MediaImport_StatusIgnored", "Ignored"));
        else if (group.IsCompleted)
            group.SetStatusText(GetString("MediaImport_StateCompleted", "Completed"));
        else if (group.NeedsAttention)
            group.SetStatusText(GetString("MediaImport_StateAttention", "Needs attention"));
        else if (group.IsPreparing)
            group.SetStatusText(GetString("MediaImport_StatusPreparing", "Analyzing"));
        else
            group.SetStatusText(GetString("MediaImport_StateReady", "Ready"));
    }

    private async Task ProbeAsync(
        MediaImportGroupViewModel group,
        MediaImportFileViewModel file,
        CancellationToken cancellationToken,
        bool preserveUserValues = false)
    {
        file.SetState(MediaImportFileState.Probing, GetString("MediaImport_StatusProbing", "Reading media information"));
        try
        {
            var result = await _probe.ProbeAsync(file.Path, cancellationToken);
            if (DiscoveryFamily != MediaLibraryItemKind.Unknown && result.DetectedKind != DiscoveryFamily)
                throw new InvalidDataException(GetString("MediaImport_WrongFamily", "The file does not match this library."));
            var category = (_preferredCategory ?? _discoveryCategory) is { } preferred &&
                           MediaLibraryCategoryCatalog.BelongsToFamily(preferred, result.DetectedKind)
                ? preferred
                : MediaLibraryCategoryCatalog.GetDefaultCategory(result.DetectedKind);
            file.DetectedKind = result.DetectedKind;
            file.Probe = result.File;
            file.LocalMetadata = result.LocalMetadata;
            if (!preserveUserValues) { group.PrimaryCategory = result.LocalMetadata.PrimaryCategory; group.IsPrimaryCategoryFromMetadata = group.PrimaryCategory is not null; group.ContentForm = result.LocalMetadata.ContentForm; }
            file.Warnings = result.LocalMetadata.Issues.Select(issue => new MediaImportIssue
            { Code = "metadata.local.read", Path = issue.Path, Message = GetString("ImportLocal_ReadWarning", "Some local metadata could not be read; importing is still available.") }).ToArray();
            file.FingerprintLength = result.File.FileSize;
            file.FingerprintModifiedUtc = result.File.LastModified?.UtcDateTime;
            if (!preserveUserValues)
            {
                group.DetectedKind = result.DetectedKind;
                group.Category = category;
                group.CategoryDisplayName = CategoryName(category, result.DetectedKind);
            }
            if (group.Files.FirstOrDefault()?.Id == file.Id) MediaImportLocalPrefill.Apply(group, file);
            await PrepareAlbumAsync(group, cancellationToken);
            var preflight = await PreflightAsync(
                [result.File.Path, .. result.File.Attachments.Select(attachment => attachment.Path)],
                cancellationToken);
            var primary = preflight.Matches.FirstOrDefault(match => SamePath(match.Path, result.File.Path));
            file.ExistingMediaItemId = primary?.MediaItemId;
            if (preserveUserValues) { }
            else if (_lockedRelatedOwnerId is { } relatedOwner)
            {
                group.Intent = MediaImportIntent.Related;
                group.TargetItemId = relatedOwner;
            }
            else
            {
                group.Intent = file.ExistingMediaItemId is null ? MediaImportIntent.New : MediaImportIntent.Existing;
                group.TargetItemId = file.ExistingMediaItemId;
            }
            file.SetState(
                file.ExistingMediaItemId is null ? MediaImportFileState.Ready : MediaImportFileState.Existing,
                file.ExistingMediaItemId is null
                    ? GetString("MediaImport_StateReady", "Ready")
                    : GetString("MediaImport_StatusExisting", "Already in library"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            file.SetState(MediaImportFileState.Pending, GetString("MediaImport_StatusStopped", "Stopped"));
        }
        catch (Exception exception)
        {
            file.ErrorCode = "probe.failed";
            file.ErrorMessage = exception.Message;
            file.SetState(MediaImportFileState.Failed, LocalizeError(file.ErrorCode, exception.Message));
        }
        if (file.State is not (MediaImportFileState.Pending or MediaImportFileState.Probing)) _batchReadIds.Add(file.Id);
        group.RefreshAggregate();
        _session.Refresh();
        _previewCompleted++;
        await FlushPreviewAsync();
    }

    public Task PrepareAlbumAsync(MediaImportGroupViewModel group, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (group.Category == MediaLibraryCategory.Music && !group.EditedFields.Contains("AlbumTarget") &&
            group.ExistingAlbumId is null && group.NewAlbumDraftId is null && !string.IsNullOrWhiteSpace(group.Album))
            MediaImportLocalPrefill.ResolveAlbum(group, _session.Groups);
        return Task.CompletedTask;
    }

    private async Task RefreshPreflightAsync(
        IReadOnlyList<MediaImportGroupViewModel> groups,
        CancellationToken cancellationToken)
    {
        var files = groups.SelectMany(group => group.Files).Where(file => file.Probe is not null && !file.IsCommitted).ToArray();
        var preflight = await PreflightAsync(files.Select(file => file.Path).ToArray(), cancellationToken);
        foreach (var file in files)
        {
            var match = preflight.Matches.FirstOrDefault(value => SamePath(value.Path, file.Path));
            if (match?.MediaItemId is not { } mediaItemId) continue;
            file.ExistingMediaItemId = mediaItemId;
            if (file.State == MediaImportFileState.Ready)
                file.SetState(MediaImportFileState.Existing, GetString("MediaImport_StatusExisting", "Already in library"));
            var group = groups.First(value => value.Files.Contains(file));
            if (group.Intent == MediaImportIntent.New)
            {
                group.Intent = MediaImportIntent.Existing;
                group.TargetItemId = mediaItemId;
            }
        }
    }

    private static MediaImportCommitPlan BuildCommitPlan(IEnumerable<MediaImportGroupViewModel> groups) => new(
        groups.Select(group => new MediaImportGroupCommitPlan(
            group.Id,
            group.Intent,
            group.Category,
            group.Title.Trim(),
            Normalize(group.Artist),
            Normalize(group.Album),
            group.ExistingAlbumId,
            group.NewAlbumDraftId,
            Normalize(group.NewAlbumName),
            Normalize(group.CollectionName),
            Normalize(group.SeasonName),
            group.ProductionYear,
            group.IndexNumber,
            group.ParentIndexNumber,
            group.TargetItemId,
            group.RelatedVideoKind,
            group.Versions.Select(version => new MediaImportVersionCommitPlan(
                version.Id,
                Normalize(version.EditionName),
                Normalize(version.VersionLabel),
                version.Files
                    .Where(file => file.CanCommit && file.Probe is not null)
                    .Select(file => new MediaImportFileCommitPlan(
                        file.Id,
                        version.Id,
                        file.DetectedKind,
                        file.Probe!,
                        file.ExistingMediaItemId,
                        file.PartIndex))
                    .ToImmutableArray()))
                .Where(version => !version.Files.IsDefaultOrEmpty)
                .ToImmutableArray(), group.AlbumArtist, group.AlbumYear, group.ExistingCollectionId, group.NewCollectionDraftId,
                group.EpisodeNumberText, group.EpisodeType, group.AirsBeforeSeasonNumber, group.AirsBeforeEpisodeNumber, group.AirsAfterSeasonNumber, group.AirsAfterEpisodeNumber))
            .ToImmutableArray());

    private async Task CommitGroupAsync(MediaImportGroupCommitPlan plan, CancellationToken cancellationToken)
    {
        var group = _session.Groups.FirstOrDefault(value => value.Id == plan.GroupId);
        if (group is null) return;
        Guid? mediaItemId = group.ResultMediaItemId ?? plan.TargetItemId;
        var firstPending = group.ResultMediaItemId is null;
        foreach (var versionPlan in plan.Versions)
        {
            var version = group.Versions.FirstOrDefault(value => value.Id == versionPlan.VersionId);
            if (version is null) continue;
            version.Refresh();
            foreach (var filePlan in versionPlan.Files)
            {
                var file = version.Files.FirstOrDefault(value => value.Id == filePlan.FileId);
                if (file is null || !file.CanCommit) continue;
                cancellationToken.ThrowIfCancellationRequested();
                file.SetState(MediaImportFileState.Importing, GetString("MediaImport_StatusImporting", "Importing"));
                if (CheckpointAsync is not null) await CheckpointAsync();
                try
                {
                    var resolution = firstPending
                        ? plan.Intent switch
                        {
                            MediaImportIntent.Existing => MediaImportDuplicateResolution.UseExisting,
                            MediaImportIntent.Version => MediaImportDuplicateResolution.AttachAsVersion,
                            _ when filePlan.ExistingMediaItemId is not null => MediaImportDuplicateResolution.UseExisting,
                            _ => MediaImportDuplicateResolution.CreateNew
                        }
                        : MediaImportDuplicateResolution.AttachAsVersion;
                    var target = resolution == MediaImportDuplicateResolution.AttachAsVersion
                        ? mediaItemId ?? plan.TargetItemId
                        : filePlan.ExistingMediaItemId;
                    var request = new MediaImportCommitRequest
                    {
                        DetectedKind = filePlan.DetectedKind,
                        PrimaryCategory = PrimaryCategory ?? group.PrimaryCategory, ContentForm = group.ContentForm,
                        IsPrimaryCategoryFromMetadata = PrimaryCategory is null && group.IsPrimaryCategoryFromMetadata, RequiredPrimaryCategory = RequiredPrimaryCategory,
                        Category = plan.Category,
                        Title = plan.Title,
                        Artist = plan.Artist,
                        Album = plan.Album,
                        ExistingAlbumId = plan.ExistingAlbumId,
                        NewAlbumDraftId = plan.NewAlbumDraftId,
                        NewAlbumName = plan.NewAlbumName,
                        NewAlbumArtist = plan.AlbumArtist, NewAlbumYear = plan.AlbumYear,
                        CollectionName = plan.CollectionName,
                        ExistingCollectionId = plan.ExistingCollectionId, NewCollectionDraftId = plan.NewCollectionDraftId,
                        SeasonName = plan.SeasonName,
                        ProductionYear = plan.ProductionYear,
                        IndexNumber = plan.IndexNumber,
                        ParentIndexNumber = plan.ParentIndexNumber,
                        EpisodeNumberText = plan.EpisodeNumberText,
                        EpisodeType = plan.EpisodeType,
                        AirsBeforeSeasonNumber = plan.AirsBeforeSeasonNumber,
                        AirsBeforeEpisodeNumber = plan.AirsBeforeEpisodeNumber,
                        AirsAfterSeasonNumber = plan.AirsAfterSeasonNumber,
                        AirsAfterEpisodeNumber = plan.AirsAfterEpisodeNumber,
                        PlaylistId = _playlistId,
                        DuplicateResolution = resolution,
                        ExistingMediaItemId = target,
                        VersionLabel = versionPlan.VersionLabel,
                        VersionDraftId = versionPlan.VersionId,
                        EditionName = versionPlan.EditionName,
                        PartIndex = filePlan.PartIndex,
                        RelatedOwnerItemId = firstPending && plan.Intent == MediaImportIntent.Related ? plan.TargetItemId : null,
                        RelatedVideoKind = firstPending && plan.Intent == MediaImportIntent.Related ? plan.RelatedVideoKind : null,
                        File = filePlan.Probe
                    };
                    var prepared = PrepareRequestAsync is null ? request : await PrepareRequestAsync(request, cancellationToken);
                    var result = prepared is null
                        ? new MediaImportCommitResult { Status = MediaImportCommitStatus.Skipped }
                        : await CommitAsync(prepared, cancellationToken);
                    if (prepared is not null && CommittedAsync is not null) await CommittedAsync(request, result);
                    file.Warnings = file.Warnings.Where(w => w.Code == "metadata.local.read").Concat(result.Warnings.Select(warning => warning.Code.StartsWith("CreditAssociation_", StringComparison.Ordinal)
                        ? new MediaImportIssue { Code = warning.Code, Path = warning.Path, Message = GetString(warning.Code.Replace("CreditAssociation_", "Association_"), warning.Message) }
                        : warning)).ToArray();
                    file.CommitStatus = result.Status;
                    switch (result.Status)
                    {
                        case MediaImportCommitStatus.Imported:
                            ImportedCount++;
                            if (firstPending && (plan.Intent is MediaImportIntent.New or MediaImportIntent.Related) && filePlan.ExistingMediaItemId is null) group.IsNewMedia = true;
                            mediaItemId = result.MediaItemId ?? mediaItemId;
                            RecordAffected(file, mediaItemId);
                            file.SetState(MediaImportFileState.Imported, FormatSuccess(result.Warnings));
                            await EnsureVideoThumbnailAsync(file, mediaItemId, cancellationToken);
                            break;
                        case MediaImportCommitStatus.Existing:
                            ExistingCount++;
                            mediaItemId = result.MediaItemId ?? mediaItemId;
                            RecordAffected(file, mediaItemId);
                            file.SetState(MediaImportFileState.Imported, GetString("MediaImport_StatusReused", "Existing media reused"));
                            await EnsureVideoThumbnailAsync(file, mediaItemId, cancellationToken);
                            break;
                        case MediaImportCommitStatus.Skipped:
                            SkippedCount++;
                            file.SetState(MediaImportFileState.Ignored, GetString("MediaImport_StatusIgnored", "Ignored"));
                            break;
                        default:
                            file.ErrorCode = result.ErrorCode ?? "import.failed";
                            file.ErrorMessage = result.ErrorMessage ?? GetString("MediaImport_UnexpectedError", "Import failed.");
                            file.SetState(MediaImportFileState.Failed, LocalizeError(file.ErrorCode, file.ErrorMessage));
                            break;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    if (!file.IsCommitted)
                        file.SetState(MediaImportFileState.Ready, GetString("MediaImport_StatusStopped", "Stopped"));
                    return;
                }
                catch (Exception exception)
                {
                    file.ErrorCode = "import.unexpected";
                    file.ErrorMessage = exception.Message;
                    file.SetState(MediaImportFileState.Failed, LocalizeError(file.ErrorCode, exception.Message));
                }
                firstPending = false;
                group.ResultMediaItemId = mediaItemId;
                if (CheckpointAsync is not null) await CheckpointAsync();
                group.RefreshAggregate();
                _session.Refresh();
                if (mediaItemId is null) return;
            }
        }
        if (mediaItemId is { } itemId && itemId != Guid.Empty && !group.ImagesApplied && MediaImportImages.AppliesTo(plan.Intent) &&
            group.Files.Any(file => file.State == MediaImportFileState.Imported))
            await ApplyImagesAsync(group, itemId, cancellationToken);
    }

    /// <summary>Saves the 图片 tab's pictures once the media exists. A failure leaves the import itself in place.</summary>
    private async Task ApplyImagesAsync(MediaImportGroupViewModel group, Guid itemId, CancellationToken cancellationToken)
    {
        try
        {
            var images = await MediaImportImages.ResolveAsync(group, cancellationToken);
            if (images.Count > 0)
            {
                using var scope = WriteScopes.CreateScope();
                var bus = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
                foreach (var (kind, path) in images)
                    if (File.Exists(path)) await bus.SetItemImageAsync(itemId, kind, path, cancellationToken);
            }
            group.ImagesApplied = true;
            if (CheckpointAsync is not null) await CheckpointAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The media is already committed; the images can still be set in media management.
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Failed to save the chosen images for '{group.Title}': {exception.Message}");
        }
    }

    private async Task EnsureVideoThumbnailAsync(
        MediaImportFileViewModel file,
        Guid? mediaItemId,
        CancellationToken cancellationToken)
    {
        if (file.DetectedKind != MediaLibraryItemKind.Video || mediaItemId is not { } itemId || itemId == Guid.Empty) return;
        try
        {
            using var scope = WriteScopes.CreateScope();
            var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(itemId, cancellationToken);
            var existing = detail?.Artwork.FirstOrDefault(artwork => artwork.Kind == MediaArtworkKind.Thumbnail)?.Path;
            if (!string.IsNullOrWhiteSpace(existing) && File.Exists(existing)) return;
            var thumbnail = await _resources.CreateVideoThumbnailAsync(file.Path, cancellationToken);
            if (string.IsNullOrWhiteSpace(thumbnail)) return;
            await scope.ServiceProvider.GetRequiredService<IMediaFileBus>()
                .SetThumbnailFileAsync(itemId, thumbnail, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The database commit is already terminal. Post-processing cancellation must not roll it back.
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Failed to create an imported video thumbnail for '{file.Path}': {exception.Message}");
        }
    }

    private string? Validate(MediaImportGroupViewModel group)
    {
        if (group.Intent == MediaImportIntent.Ignore || group.IsCompleted) return null;
        if (group.Files.Any(file => file.State == MediaImportFileState.Failed))
            return GetString("MediaImport_ValidationProbeFailed", "Retry or remove the failed file.");
        if (group.IsPreparing) return null;
        if (string.IsNullOrWhiteSpace(group.Title))
            return GetString("MediaImport_ValidationTitle", "Enter a title.");
        if (!MediaLibraryCategoryCatalog.BelongsToFamily(group.Category, group.DetectedKind))
            return GetString("MediaImport_ValidationCategory", "Choose a category compatible with the file.");
        if (_preferredCategory is { } pageCategory && group.Category != pageCategory)
            return GetString("MediaImport_ValidationPageCategory", "This page only accepts its own media category.");
        if (group.Category == MediaLibraryCategory.TvEpisode && !AllowIncompleteGrouping &&
            ((group.ExistingCollectionId is null && (group.NewCollectionDraftId is null || string.IsNullOrWhiteSpace(group.CollectionName))) || group.ParentIndexNumber is null or < 0 || (group.IndexNumber is < 0 || group.IndexNumber is null && string.IsNullOrWhiteSpace(group.EpisodeNumberText))))
            return GetString("MediaImport_ValidationEpisode", "Enter the series, season number, and episode number.");
        if (group.Category == MediaLibraryCategory.Music && !AllowIncompleteGrouping && group.ExistingAlbumId is null &&
            (group.NewAlbumDraftId is null || string.IsNullOrWhiteSpace(group.NewAlbumName)))
            return GetString("Album_Required", "Choose an album or enter a new album name.");
        if (group.ProductionYear is < 1 or > 9999)
            return GetString("MediaImport_ValidationYear", "Enter a year from 1 to 9999.");
        if (group.Intent is MediaImportIntent.Version or MediaImportIntent.Related && group.TargetItemId is null)
            return GetString("MediaImport_ValidationTarget", "Choose a compatible target.");
        if (group.Intent == MediaImportIntent.Existing && group.Files.All(file => file.ExistingMediaItemId is null))
            return GetString("MediaImport_ValidationExisting", "The existing media match is no longer available.");
        if (group.Versions.SelectMany(version => version.Files).Any(file => file.PartIndex is < 0))
            return GetString("MediaImport_ValidationPart", "Part numbers cannot be negative.");
        return null;
    }

    private async Task<MediaImportPreflight> PreflightAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMediaImportBus>()
            .PreflightAsync(new MediaImportPreflightRequest { Paths = paths }, cancellationToken);
    }

    private async Task<MediaImportCommitResult> CommitAsync(MediaImportCommitRequest request, CancellationToken cancellationToken)
    {
        using var scope = WriteScopes.CreateScope();
        // The import service confirms the targets it writes to; read them in the same scope just before writing.
        request = await MediaImportConfirmation.ConfirmAsync(scope.ServiceProvider.GetRequiredService<IMediaImportBus>(), request, cancellationToken);
        return await scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>().CreateMediaAsync(request, cancellationToken);
    }

    private void RecordAffected(MediaImportFileViewModel file, Guid? mediaItemId)
    {
        file.CommittedMediaItemId = mediaItemId;
        if (mediaItemId is { } id && id != Guid.Empty) _affectedItemIds.Add(id);
    }

    private string FormatSuccess(IReadOnlyList<MediaImportIssue> warnings) => warnings.Count == 0
        ? GetString("MediaImport_StatusImported", "Imported")
        : string.Format(CultureInfo.CurrentCulture, GetString("MediaImport_StatusImportedWarnings", "Imported · {0} warnings"), warnings.Count);

    private string LocalizeError(string code, string fallback)
    {
        var key = $"MediaImport_Error_{code.Replace('.', '_').Replace('-', '_')}";
        return GetString(key, fallback);
    }

    private string CategoryName(MediaLibraryCategory category, MediaLibraryItemKind family) =>
        _resources.CategoryName(category, family);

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

    private static bool SamePath(string first, string second) => NormalizePath(first) == NormalizePath(second);
    private static string NormalizePath(string path) => Path.GetFullPath(path.Trim()).ToUpperInvariant();
    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void ResetOperationCancellation()
    {
        if (!_operationCancellation.IsCancellationRequested) return;
        _operationCancellation.Dispose();
        _operationCancellation = new CancellationTokenSource();
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _operationCancellation.Cancel();
        _operationCancellation.Dispose();
    }
}