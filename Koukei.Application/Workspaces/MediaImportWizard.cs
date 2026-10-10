using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Workspaces;

namespace Koukei.Application.Workspaces;

internal enum MediaImportWizardStep { Type, Sources, Review }
internal enum MediaImportSourceState { Pending, Analyzing, Interrupted, Completed, Failed, Skipped }

internal sealed class MediaImportWizardSource : ObservableObject
{
    private bool _includeSubdirectories;
    private MediaImportSourceState _state;
    private string _statusText = string.Empty;
    private bool _hasStarted;
    public string Path { get; set; } = string.Empty;
    public bool IsFolder { get; set; }
    public bool OnlyNewFiles { get; set; }
    public bool IncludeSubdirectories { get => _includeSubdirectories; set { if (Set(ref _includeSubdirectories, value)) NotifyActions(); } }
    public bool HasStarted { get => _hasStarted; set { if (Set(ref _hasStarted, value)) NotifyActions(); } }
    public string DisplayName => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
    public string ParentPath => System.IO.Path.GetDirectoryName(Path) ?? Path;
    public string KindGlyph => IsFolder ? "" : "";
    public MediaImportSourceState State
    {
        get => _state;
        set { if (Set(ref _state, value)) NotifyActions(); }
    }
    public bool CanRemove => !HasStarted && State == MediaImportSourceState.Pending;
    public bool CanSkip => State is MediaImportSourceState.Failed or MediaImportSourceState.Interrupted;
    public bool CanChangeRecursion => IsFolder && CanRemove;
    public bool CanExpand => IsFolder && HasStarted && !IncludeSubdirectories && State != MediaImportSourceState.Analyzing;
    public bool ContainsPath(string path)
    {
        var candidate = NormalizePath(path);
        var root = NormalizePath(Path);
        if (!IsFolder) return string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase);
        return IncludeSubdirectories
            ? candidate.StartsWith(System.IO.Path.EndsInDirectorySeparator(root) ? root : root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            : string.Equals(System.IO.Path.GetDirectoryName(candidate), root, StringComparison.OrdinalIgnoreCase);
    }
    internal static string NormalizePath(string path) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
    private void NotifyActions()
    {
        OnPropertyChanged(nameof(CanRemove)); OnPropertyChanged(nameof(CanChangeRecursion));
        OnPropertyChanged(nameof(CanSkip)); OnPropertyChanged(nameof(CanExpand));
    }
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string? ErrorMessage { get; set; }
    public override string ToString() => Path;
    public MediaImportWizardSource Capture() => new()
    {
        Path = Path, IsFolder = IsFolder, IncludeSubdirectories = IncludeSubdirectories, OnlyNewFiles = OnlyNewFiles,
        State = State, ErrorMessage = ErrorMessage, HasStarted = HasStarted
    };
}

/// <summary>Stages sources without touching the file system. Only AnalyzeAsync starts discovery.</summary>
internal sealed class MediaImportWizard
{
    private readonly MediaLibraryItemKind _family;
    private readonly MediaLibraryCategory? _lockedCategory;
    private bool _stopRequested;
    public MediaImportWizard(MediaLibraryItemKind family, MediaLibraryCategory? lockedCategory)
    {
        _family = family;
        _lockedCategory = lockedCategory;
        Category = lockedCategory;
        Step = MediaImportWizardStep.Sources;
    }

    public ObservableCollection<MediaImportWizardSource> Sources { get; } = [];
    public MediaImportWizardStep Step { get; set; }
    public MediaLibraryCategory? Category { get; private set; }
    public bool HasAnalyzed { get; private set; }
    public bool IsBusy { get; private set; }
    public bool IsStopRequested => _stopRequested;
    public MediaImportWizardSource? CurrentSource { get; private set; }
    public int BatchSourceIndex { get; private set; }
    public int BatchSourceCount { get; private set; }
    public bool CanSelectType => !HasAnalyzed && !IsBusy && _lockedCategory is null;
    public bool HasPendingSources => Sources.Any(source => source.State is not (MediaImportSourceState.Completed or MediaImportSourceState.Skipped));
    public MediaLibraryItemKind EffectiveFamily => Category is { } category
        ? MediaLibraryCategoryCatalog.GetFamily(category) : _family;

    public bool SelectType(MediaLibraryCategory? category)
    {
        if (!CanSelectType || category is { } value &&
            (MediaLibraryCategoryCatalog.GetFamily(value) == MediaLibraryItemKind.Unknown ||
             _family != MediaLibraryItemKind.Unknown && !MediaLibraryCategoryCatalog.BelongsToFamily(value, _family))) return false;
        Category = category;
        return true;
    }

    public bool Stage(string path, bool isFolder)
    {
        if (IsBusy) return false;
        var normalized = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        if (Sources.Any(source => string.Equals(source.Path, normalized, StringComparison.OrdinalIgnoreCase))) return false;
        Sources.Add(new() { Path = normalized, IsFolder = isFolder });
        Step = MediaImportWizardStep.Sources;
        return true;
    }

    public void StageScanFolder(string path)
    {
        var normalized = MediaImportWizardSource.NormalizePath(path);
        var source = Sources.FirstOrDefault(value => value.IsFolder &&
            string.Equals(value.Path, normalized, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            source = new MediaImportWizardSource { Path = normalized, IsFolder = true };
            Sources.Add(source);
        }
        source.OnlyNewFiles = true;
        source.IncludeSubdirectories = true;
        source.State = MediaImportSourceState.Pending;
        source.ErrorMessage = null;
        source.HasStarted = false;
        Step = MediaImportWizardStep.Sources;
    }

    public bool Remove(MediaImportWizardSource source) => !IsBusy && source.CanRemove && Sources.Remove(source);
    public bool Expand(MediaImportWizardSource source)
    {
        if (IsBusy || !Sources.Contains(source) || !source.CanExpand) return false;
        source.IncludeSubdirectories = true;
        source.ErrorMessage = null;
        source.State = MediaImportSourceState.Pending;
        return true;
    }
    public void RequeueFile(string path)
    {
        if (IsBusy) return;
        var source = Sources.FirstOrDefault(value => !value.IsFolder && value.ContainsPath(path));
        if (source is null) Stage(path, false);
        else { source.ErrorMessage = null; source.State = MediaImportSourceState.Pending; Step = MediaImportWizardStep.Sources; }
    }
    public bool Skip(MediaImportWizardSource source)
    {
        if (IsBusy || !Sources.Contains(source) || !source.CanSkip) return false;
        source.ErrorMessage = null;
        source.State = MediaImportSourceState.Skipped;
        return true;
    }
    public void Stop() => _stopRequested = true;

    public async Task AnalyzeAsync(Func<MediaImportWizardSource, Task<bool>> analyze, Func<Task> checkpoint,
        MediaImportWizardSource? onlySource = null)
    {
        if (IsBusy) return;
        IsBusy = true;
        _stopRequested = false;
        Step = MediaImportWizardStep.Review;
        HasAnalyzed = true;
        try
        {
            var batch = Sources.Where(source => (onlySource is null || source == onlySource) &&
                source.State is not (MediaImportSourceState.Completed or MediaImportSourceState.Skipped)).ToArray();
            BatchSourceCount = batch.Length;
            BatchSourceIndex = 0;
            foreach (var source in batch)
            {
                if (_stopRequested) break;
                CurrentSource = source;
                BatchSourceIndex++;
                source.HasStarted = true;
                source.State = MediaImportSourceState.Analyzing;
                source.ErrorMessage = null;
                try
                {
                    // Persist ownership before discovery, so recovery never treats a partly processed source as removable.
                    await checkpoint();
                    if (_stopRequested) { source.State = MediaImportSourceState.Interrupted; break; }
                    try
                    {
                        source.State = await analyze(source) ? MediaImportSourceState.Completed : MediaImportSourceState.Interrupted;
                    }
                    catch (OperationCanceledException) { source.State = MediaImportSourceState.Interrupted; }
                    catch (Exception exception) { source.ErrorMessage = exception.Message; source.State = MediaImportSourceState.Failed; }
                    await checkpoint();
                }
                finally
                {
                    if (source.State == MediaImportSourceState.Analyzing) source.State = MediaImportSourceState.Interrupted;
                }
                if (source.State == MediaImportSourceState.Interrupted) break;
            }
        }
        finally { IsBusy = false; CurrentSource = null; }
    }

    public void Restore(MediaImportDraft draft)
    {
        Category = _lockedCategory ?? draft.WizardCategory;
        if (Category is { } category && (_family != MediaLibraryItemKind.Unknown &&
            !MediaLibraryCategoryCatalog.BelongsToFamily(category, _family))) Category = _lockedCategory;
        Sources.Clear();
        foreach (var source in draft.WizardSources)
        {
            var restored = source.Capture();
            restored.HasStarted |= restored.State != MediaImportSourceState.Pending;
            if (restored.State == MediaImportSourceState.Analyzing) restored.State = MediaImportSourceState.Interrupted;
            Sources.Add(restored);
        }
        HasAnalyzed = draft.WizardHasAnalyzed || draft.Groups.Count > 0 || Sources.Any(source => !source.CanRemove);
        Step = draft.WizardStep;
        // Type is retained only as a legacy serialized value; classification now lives with sources.
        if (!Enum.IsDefined(Step) || Step == MediaImportWizardStep.Type) Step = MediaImportWizardStep.Sources;
    }
}
