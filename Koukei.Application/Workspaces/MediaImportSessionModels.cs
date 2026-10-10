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
namespace Koukei.Application.Workspaces;

internal enum MediaImportSessionPhase { Empty, Preparing, Committing, Completed }
internal enum MediaImportFileState { Pending, Probing, Ready, Existing, Importing, Imported, Ignored, Failed }
internal enum MediaImportIntent { New, Existing, Version, Related, Ignore }
internal enum MediaImportGroupFilter { All, Ready, Attention, Completed, Ignored, Added }
public enum MediaImportMetadataState { None, Pending, Running, Completed, Review, Failed, Unavailable, KeptLocal, Interrupted }
internal enum MediaImportMergeMode { SameVersion, DifferentVersions }

internal sealed record MediaImportSelectionActions(
    int Count, bool CanMerge, bool CanSplit, bool CanRetry, bool CanIgnore, bool CanRestore, bool CanRemove)
{
    public static MediaImportSelectionActions Create(
        IEnumerable<MediaImportGroupViewModel> groups, MediaImportSessionPhase phase)
    {
        var selected = groups.Distinct().ToArray();
        var canEdit = phase != MediaImportSessionPhase.Committing;
        var canRegroup = canEdit && selected.All(group =>
            !group.IsCompleted && !group.IsPreparing && !group.Files.Any(file => file.IsCommitted));
        return new(
            selected.Length,
            canRegroup && selected.Length > 1 && selected.Select(group => group.DetectedKind).Distinct().Count() == 1,
            canRegroup && selected.Length == 1 && selected[0].FileCount > 1,
            canEdit && selected.Any(group => !group.IsIgnored && !group.IsPreparing && group.Files.Any(file => file.State == MediaImportFileState.Failed)),
            canEdit && selected.Any(group => !group.IsCompleted && !group.IsPreparing && !group.IsIgnored),
            canEdit && selected.Any(group => group.IsIgnored),
            canEdit && selected.Any(group => !group.IsCompleted || group.IsIgnored));
    }
}

internal sealed class MediaImportPathRegistry
{
    private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExcludedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool TryAdd(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = Normalize(path);
        return !ExcludedPaths.Contains(normalized) && _paths.Add(normalized);
    }

    public bool Remove(string path) => _paths.Remove(Normalize(path));
    public void Exclude(string path) { var normalized = Normalize(path); ExcludedPaths.Add(normalized); _paths.Remove(normalized); }
    public bool Reinclude(string path) => ExcludedPaths.Remove(Normalize(path));

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
}

internal sealed class MediaImportFileViewModel(string path) : ObservableObject
{
    private MediaImportFileState _state = MediaImportFileState.Pending;
    private string _statusText = string.Empty;
    private int? _partIndex;
    private int _revision;

    public Guid Id { get; init; } = Guid.NewGuid();
    public MediaImportCommitStatus? CommitStatus { get; set; }
    public long? FingerprintLength { get; set; }
    public DateTime? FingerprintModifiedUtc { get; set; }
    public string Path { get; } = path;
    public string FileName { get; } = System.IO.Path.GetFileName(path);
    public MediaLibraryItemKind DetectedKind { get; set; }
    public ImportLocalMetadata? LocalMetadata { get; set; }
    public Dictionary<string, string?> UserValues { get; set; } = [];
    public MediaFileProbeResult? Probe { get; set; }
    public Guid? ExistingMediaItemId { get; set; }
    public Guid? CommittedMediaItemId { get; set; }
    public IReadOnlyList<MediaImportIssue> Warnings { get; set; } = [];
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }

    public MediaImportFileState State => _state;
    public string StatusText => _statusText;
    public int Revision => _revision;

    public int? PartIndex
    {
        get => _partIndex;
        set
        {
            if (Set(ref _partIndex, value)) OnPropertyChanged(nameof(PartText));
        }
    }

    public string PartText
    {
        get => PartIndex?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        set => PartIndex = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var part) && part >= 0
            ? part
            : null;
    }

    public bool IsCommitted => State == MediaImportFileState.Imported;
    public bool CanCommit => State is MediaImportFileState.Ready or MediaImportFileState.Existing;
    public bool NeedsAttention => State == MediaImportFileState.Failed;

    public string StatusGlyph => State switch
    {
        MediaImportFileState.Pending => "\uE823",
        MediaImportFileState.Probing or MediaImportFileState.Importing => "\uE895",
        MediaImportFileState.Ready or MediaImportFileState.Imported => "\uE73E",
        MediaImportFileState.Existing => "\uE8B7",
        MediaImportFileState.Ignored => "\uE711",
        MediaImportFileState.Failed => "\uEA39",
        _ => "\uE823"
    };

    public void SetState(MediaImportFileState state, string statusText)
    {
        var stateChanged = Set(ref _state, state, nameof(State));
        var statusChanged = Set(ref _statusText, statusText, nameof(StatusText));
        if (!stateChanged && !statusChanged) return;

        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(IsCommitted));
        OnPropertyChanged(nameof(CanCommit));
        OnPropertyChanged(nameof(NeedsAttention));
        _revision++;
        OnPropertyChanged(nameof(Revision));
    }
}

internal sealed class MediaImportVersionViewModel : ObservableObject
{
    private string? _editionName;
    private string? _versionLabel;

    public Guid Id { get; init; } = Guid.NewGuid();
    public ObservableCollection<MediaImportFileViewModel> Files { get; } = [];
    public string? EditionName
    {
        get => _editionName;
        set { if (Set(ref _editionName, value)) OnPropertyChanged(nameof(DisplayName)); }
    }
    public string? VersionLabel
    {
        get => _versionLabel;
        set { if (Set(ref _versionLabel, value)) OnPropertyChanged(nameof(DisplayName)); }
    }
    public string DisplayName => string.IsNullOrWhiteSpace(EditionName)
        ? string.IsNullOrWhiteSpace(VersionLabel) ? string.Empty : VersionLabel
        : string.IsNullOrWhiteSpace(VersionLabel) ? EditionName : $"{EditionName} · {VersionLabel}";

    public void Refresh() => OnPropertyChanged(nameof(DisplayName));
}

internal sealed class MediaImportGroupViewModel : ObservableObject
{
    private string _title = string.Empty;
    private MediaLibraryCategory _category;
    private string _categoryDisplayName = string.Empty;
    private string? _artist;
    private string? _album;
    private string? _collectionName;
    private string? _seasonName;
    private int? _productionYear;
    private int? _indexNumber;
    private int? _parentIndexNumber;
    private MediaImportIntent _intent;
    private MediaImportIntent _lastNonIgnoreIntent = MediaImportIntent.New;
    private Guid? _targetItemId;
    private string? _targetDisplayName;
    private MediaRelatedVideoKind _relatedVideoKind = MediaRelatedVideoKind.Other;
    private string? _validationMessage;
    private string _statusText = string.Empty;
    private int _aggregateRevision;

    public Guid Id { get; init; } = Guid.NewGuid();
    private MediaImportMetadataState _metadataState;
    private string _metadataText = string.Empty;
    public MediaImportMetadataState MetadataState { get => _metadataState; set { if (Set(ref _metadataState, value)) OnPropertyChanged(nameof(MetadataNeedsAttention)); } }
    public string MetadataText { get => _metadataText; set => Set(ref _metadataText, value); }
    public Guid? MetadataJobId { get; set; }
    public bool IsNewMedia { get; set; }
    public bool MetadataNeedsAttention => MetadataState is MediaImportMetadataState.Review or MediaImportMetadataState.Failed or MediaImportMetadataState.Interrupted;
    public ObservableCollection<MediaImportVersionViewModel> Versions { get; } = [];
    public MediaLibraryItemKind DetectedKind { get; set; }
    public Guid? ResultMediaItemId { get; set; }
    /// <summary>Images picked in the 图片 tab, by kind. An empty path keeps a folder image out.</summary>
    public Dictionary<MediaArtworkKind, string> Images { get; set; } = [];
    public bool ImagesApplied { get; set; }

    public string Title { get => _title; set => Set(ref _title, value); }
    public MediaLibraryCategory Category { get => _category; set => Set(ref _category, value); }
    public string CategoryDisplayName { get => _categoryDisplayName; set => Set(ref _categoryDisplayName, value); }
    public string? Artist { get => _artist; set => Set(ref _artist, value); }
    public string? Album { get => _album; set => Set(ref _album, value); }
    public Guid? ExistingAlbumId { get; set; }
    public Guid? NewAlbumDraftId { get; set; }
    public string? NewAlbumName { get; set; }
    public string? AlbumArtist { get; set; }
    public int? AlbumYear { get; set; }
    public string? AlbumIdentity { get; set; }
    public HashSet<string> EditedFields { get; set; } = [];
    public Dictionary<string, string> FieldSources { get; set; } = [];
    public Guid? ExistingCollectionId { get; set; }
    public Guid? NewCollectionDraftId { get; set; }
    public string? CollectionName { get => _collectionName; set => Set(ref _collectionName, value); }
    public string? SeasonName { get => _seasonName; set => Set(ref _seasonName, value); }
    public int? ProductionYear { get => _productionYear; set => Set(ref _productionYear, value); }
    public int? IndexNumber { get => _indexNumber; set => Set(ref _indexNumber, value); }
    public int? ParentIndexNumber { get => _parentIndexNumber; set => Set(ref _parentIndexNumber, value); }
    public MediaImportIntent Intent
    {
        get => _intent;
        set
        {
            if (value != MediaImportIntent.Ignore) _lastNonIgnoreIntent = value;
            if (Set(ref _intent, value)) RefreshAggregate();
        }
    }
    public MediaImportIntent LastNonIgnoreIntent => _lastNonIgnoreIntent;
    public Guid? TargetItemId { get => _targetItemId; set => Set(ref _targetItemId, value); }
    public string? TargetDisplayName { get => _targetDisplayName; set => Set(ref _targetDisplayName, value); }
    public MediaRelatedVideoKind RelatedVideoKind { get => _relatedVideoKind; set => Set(ref _relatedVideoKind, value); }
    public string? ValidationMessage => _validationMessage;
    public string StatusText => _statusText;
    public int AggregateRevision => _aggregateRevision;

    public IReadOnlyList<MediaImportFileViewModel> Files => Versions.SelectMany(version => version.Files).ToArray();
    public int FileCount => Files.Count;
    public bool IsCompleted => Files.Count > 0 && Files.All(file => file.State is MediaImportFileState.Imported or MediaImportFileState.Ignored);
    public bool IsIgnored => Intent == MediaImportIntent.Ignore && Files.Any(file => file.State == MediaImportFileState.Ignored);
    public bool IsImported => Files.Count > 0 && Files.All(file => file.State == MediaImportFileState.Imported);
    public bool IsPreparing => Files.Any(file => file.State is MediaImportFileState.Pending or MediaImportFileState.Probing);
    public bool NeedsAttention => Files.Any(file => file.NeedsAttention) || ValidationMessage is not null;
    public bool CanCommit => Intent != MediaImportIntent.Ignore &&
        !NeedsAttention && !IsPreparing && Files.Any(file => file.CanCommit);
    public string FileCountText => FileCount.ToString(CultureInfo.CurrentCulture);
    public string DisplayFileName => Files.FirstOrDefault()?.FileName ?? string.Empty;
    public string DisplayPath => Files.FirstOrDefault()?.Path ?? string.Empty;
    public string ReviewDescription => Category == MediaLibraryCategory.TvEpisode
        ? $"{CategoryDisplayName} · {CollectionName} · S{ParentIndexNumber:00} E{IndexNumber:00}" : CategoryDisplayName;
    public string ReviewStatus => ValidationMessage ?? Files.FirstOrDefault(file => file.NeedsAttention)?.StatusText ??
        (Intent == MediaImportIntent.Existing ? Files.FirstOrDefault()?.StatusText ?? StatusText : StatusText);
    public string TypeGlyph => DetectedKind switch
    {
        MediaLibraryItemKind.Video => "\uE714",
        MediaLibraryItemKind.Audio => "\uE8D6",
        _ => "\uE7C3"
    };
    public string StatusGlyph => IsIgnored ? "\uE711" : IsCompleted ? "\uE73E" : NeedsAttention ? "\uEA39" : IsPreparing ? "\uE895" : "\uE823";

    public void MarkIgnored(string statusText)
    {
        Intent = MediaImportIntent.Ignore;
        foreach (var file in Files.Where(file => !file.IsCommitted))
            file.SetState(MediaImportFileState.Ignored, statusText);
        RefreshAggregate();
    }

    public IReadOnlyList<MediaImportFileViewModel> RestoreIgnored(
        MediaImportIntent intent,
        string pendingText,
        string readyText,
        string existingText)
    {
        Intent = intent == MediaImportIntent.Ignore ? LastNonIgnoreIntent : intent;
        var pending = new List<MediaImportFileViewModel>();
        foreach (var file in Files.Where(file => file.State == MediaImportFileState.Ignored))
        {
            if (file.Probe is null)
            {
                file.SetState(MediaImportFileState.Pending, pendingText);
                pending.Add(file);
            }
            else if (file.ExistingMediaItemId is not null)
            {
                file.SetState(MediaImportFileState.Existing, existingText);
            }
            else
            {
                file.SetState(MediaImportFileState.Ready, readyText);
            }
        }
        RefreshAggregate();
        return pending;
    }

    public void AttachVersion(MediaImportVersionViewModel version)
    {
        Versions.Add(version);
        version.PropertyChanged += Version_PropertyChanged;
        foreach (var file in version.Files) file.PropertyChanged += File_PropertyChanged;
        RefreshAggregate();
    }

    public void AddFile(MediaImportVersionViewModel version, MediaImportFileViewModel file)
    {
        version.Files.Add(file);
        file.PropertyChanged += File_PropertyChanged;
        RefreshAggregate();
    }

    public void DetachVersion(MediaImportVersionViewModel version)
    {
        foreach (var file in version.Files) file.PropertyChanged -= File_PropertyChanged;
        version.PropertyChanged -= Version_PropertyChanged;
        Versions.Remove(version);
        RefreshAggregate();
    }

    public void SetValidation(string? value)
    {
        if (Set(ref _validationMessage, value, nameof(ValidationMessage))) RefreshAggregate();
    }

    public void SetStatusText(string value)
    {
        if (Set(ref _statusText, value, nameof(StatusText))) RefreshAggregate();
    }

    public void RefreshAggregate()
    {
        OnPropertyChanged(nameof(ReviewDescription));
        OnPropertyChanged(nameof(ReviewStatus));
        OnPropertyChanged(nameof(Files));
        OnPropertyChanged(nameof(FileCount));
        OnPropertyChanged(nameof(FileCountText));
        OnPropertyChanged(nameof(DisplayFileName));
        OnPropertyChanged(nameof(DisplayPath));
        OnPropertyChanged(nameof(DetectedKind));
        OnPropertyChanged(nameof(TypeGlyph));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(IsIgnored));
        OnPropertyChanged(nameof(IsImported));
        OnPropertyChanged(nameof(IsPreparing));
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(CanCommit));
        OnPropertyChanged(nameof(StatusGlyph));
        _aggregateRevision++;
        OnPropertyChanged(nameof(AggregateRevision));
    }

    private void Version_PropertyChanged(object? sender, PropertyChangedEventArgs e) => RefreshAggregate();

    private void File_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MediaImportFileViewModel.Revision) or nameof(MediaImportFileViewModel.PartIndex)) RefreshAggregate();
    }
}

internal sealed record MediaImportGroupingSuggestion(
    IReadOnlyList<Guid> GroupIds,
    MediaImportMergeMode SuggestedMode,
    string Title,
    string Reason);

internal sealed record MediaImportFileCommitPlan(
    Guid FileId,
    Guid VersionId,
    MediaLibraryItemKind DetectedKind,
    MediaFileProbeResult Probe,
    Guid? ExistingMediaItemId,
    int? PartIndex);

internal sealed record MediaImportVersionCommitPlan(
    Guid VersionId,
    string? EditionName,
    string? VersionLabel,
    ImmutableArray<MediaImportFileCommitPlan> Files);

internal sealed record MediaImportGroupCommitPlan(
    Guid GroupId,
    MediaImportIntent Intent,
    MediaLibraryCategory Category,
    string Title,
    string? Artist,
    string? Album,
    Guid? ExistingAlbumId,
    Guid? NewAlbumDraftId,
    string? NewAlbumName,
    string? CollectionName,
    string? SeasonName,
    int? ProductionYear,
    int? IndexNumber,
    int? ParentIndexNumber,
    Guid? TargetItemId,
    MediaRelatedVideoKind RelatedVideoKind,
    ImmutableArray<MediaImportVersionCommitPlan> Versions,
    string? AlbumArtist = null, int? AlbumYear = null, Guid? ExistingCollectionId = null, Guid? NewCollectionDraftId = null);

internal sealed record MediaImportCommitPlan(ImmutableArray<MediaImportGroupCommitPlan> Groups);

internal sealed partial class MediaImportGroupingAdvisor
{
    [GeneratedRegex(@"(?ix)\bS(?<season>\d{1,3})E(?<episode>\d{1,4})\b")]
    private static partial Regex EpisodePattern();

    [GeneratedRegex(@"(?x)[\[\(](?<episode>\d{1,3})[\]\)]")]
    private static partial Regex BracketEpisodePattern();

    [GeneratedRegex(@"(?ix)\b(?:cd|disc|disk|part|pt)[ ._-]*\d{1,2}\b")]
    private static partial Regex PartPattern();

    [GeneratedRegex(@"(?ix)\b(?:2160p|1080p|720p|4k|uhd|bluray|web[- .]?dl|x26[45]|hevc|av1)\b")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex SeparatorPattern();

    [GeneratedRegex(@"[\s._-]+")]
    private static partial Regex SeriesSeparatorPattern();

    public IReadOnlyList<MediaImportGroupingSuggestion> Suggest(IReadOnlyList<MediaImportGroupViewModel> groups)
    {
        var candidates = groups
            .Where(group => !group.IsCompleted && group.Files.Count == 1 && group.DetectedKind != MediaLibraryItemKind.Unknown)
            .Select(group => new { Group = group, Key = CreateKey(group) })
            .Where(value => value.Key.Length > 0)
            .GroupBy(value => $"{(int)value.Group.DetectedKind}:{value.Key}", StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group =>
            {
                var values = group.ToArray();
                var names = values.Select(value => value.Group.Files[0].FileName).ToArray();
                var sameEpisode = names.All(name => EpisodePattern().IsMatch(name));
                var hasParts = names.All(name => PartPattern().IsMatch(name));
                return new MediaImportGroupingSuggestion(
                    values.Select(value => value.Group.Id).ToArray(),
                    hasParts && !sameEpisode ? MediaImportMergeMode.SameVersion : MediaImportMergeMode.DifferentVersions,
                    values[0].Group.Title,
                    sameEpisode
                        ? "MediaImport_GroupSuggestionEpisode"
                        : "MediaImport_GroupSuggestionName");
            })
            .ToArray();
        return candidates;
    }

    public static bool TryParseEpisode(string path, out string seriesName, out int season, out int episode)
    {
        var fileName = Path.GetFileNameWithoutExtension(path);
        var match = EpisodePattern().Match(fileName);
        if (match.Success &&
            int.TryParse(match.Groups["season"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out season) &&
            int.TryParse(match.Groups["episode"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out episode))
        {
            seriesName = SeriesSeparatorPattern().Replace(fileName[..match.Index], " ").Trim();
            return seriesName.Length > 0 && episode > 0;
        }

        // Bracketed episode numbers are common in local TV/anime releases. A
        // purely numeric 1-3 digit token is deliberately conservative: it does
        // not mistake years or resolution markers such as [2024] or [1080p] for
        // an episode. With no explicit season marker, use the first season.
        match = BracketEpisodePattern().Match(fileName);
        if (!match.Success ||
            !int.TryParse(match.Groups["episode"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out episode) ||
            episode <= 0)
        {
            seriesName = string.Empty;
            season = 0;
            episode = 0;
            return false;
        }

        season = 1;
        seriesName = SeriesSeparatorPattern().Replace(fileName[..match.Index], " ").Trim();
        return seriesName.Length > 0;
    }

    private static string CreateKey(MediaImportGroupViewModel group)
    {
        var fileName = Path.GetFileNameWithoutExtension(group.Files[0].FileName);
        var episode = EpisodePattern().Match(fileName);
        if (episode.Success)
        {
            var prefix = fileName[..episode.Index];
            return $"{Normalize(prefix)}:s{episode.Groups["season"].Value}:e{episode.Groups["episode"].Value}";
        }

        var withoutVariants = VersionPattern().Replace(PartPattern().Replace(fileName, " "), " ");
        return Normalize(withoutVariants);
    }

    private static string Normalize(string value) => SeparatorPattern().Replace(value, string.Empty).ToUpperInvariant();
}

/// <summary>Whole-queue counts. Every group belongs to exactly one displayed state.</summary>
internal sealed record MediaImportSessionStatistics(
    int ItemCount, int FileCount, int ReadyCount, int AttentionCount, int PreparingCount,
    int ImportingCount, int CompletedCount, int IgnoredCount, int AddedFileCount, int FailedFileCount, int WarningFileCount)
{
    public static MediaImportSessionStatistics Create(IEnumerable<MediaImportGroupViewModel> groups)
    {
        var items = 0;
        var files = 0;
        var ready = 0;
        var attention = 0;
        var preparing = 0;
        var importing = 0;
        var completed = 0;
        var ignored = 0;
        var addedFiles = 0;
        var failedFiles = 0;
        var warningFiles = 0;
        foreach (var group in groups)
        {
            items++;
            var members = group.Files;
            files += members.Count;
            addedFiles += members.Count(file => file.IsCommitted);
            failedFiles += members.Count(file => file.NeedsAttention);
            warningFiles += members.Count(file => file.Warnings.Count > 0);

            // Ignore wins over stale validation; partial success is not a completed media item.
            if (group.IsIgnored || (group.IsCompleted && !group.IsImported)) ignored++;
            else if (group.IsImported) completed++;
            else if (members.Any(file => file.State == MediaImportFileState.Importing)) importing++;
            else if (group.IsPreparing) preparing++;
            else if (group.CanCommit) ready++;
            else attention++;
        }
        return new(items, files, ready, attention, preparing, importing, completed, ignored, addedFiles, failedFiles, warningFiles);
    }
}

internal sealed class MediaImportSessionViewModel : ObservableObject
{
    private bool _discovering;
    public bool IsDiscovering { get => _discovering; set { if (Set(ref _discovering, value)) Refresh(); } }
    public HashSet<Guid> CheckedGroupIds { get; } = [];
    public IReadOnlyList<MediaImportGroupViewModel> GetCommitScope() => Groups
        .Where(group => (CheckedGroupIds.Count == 0 || CheckedGroupIds.Contains(group.Id)) && group.CanCommit).ToArray();
    private readonly MediaImportGroupingAdvisor _groupingAdvisor = new();
    private readonly HashSet<string> _dismissedSuggestionKeys = new(StringComparer.Ordinal);
    private MediaImportSessionPhase _phase;
    private bool _hasCommitResults;
    private string _searchText = string.Empty;
    private MediaImportGroupFilter _filter;
    private MediaImportGroupViewModel? _selectedGroup;
    private string? _notice;
    private int _refreshDeferralDepth;
    private bool _refreshPending;
    private bool _discoveryRefreshQueued;
    private long _lastDiscoveryRefresh;

    public ObservableCollection<MediaImportGroupViewModel> Groups { get; } = [];
    public ObservableCollection<MediaImportGroupViewModel> VisibleGroups { get; } = [];
    public ObservableCollection<MediaImportGroupingSuggestion> GroupingSuggestions { get; } = [];

    public MediaImportSessionPhase Phase { get => _phase; set => Set(ref _phase, value); }
    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) RefreshVisibleGroups(); } }
    public MediaImportGroupFilter Filter { get => _filter; set { if (Set(ref _filter, value)) RefreshVisibleGroups(); } }
    public MediaImportGroupViewModel? SelectedGroup { get => _selectedGroup; set => Set(ref _selectedGroup, value); }
    public string? Notice { get => _notice; set => Set(ref _notice, value); }

    public bool HasItems => Groups.Count > 0;
    public bool IsBusy => IsDiscovering || Phase == MediaImportSessionPhase.Committing || Groups.Any(group => group.IsPreparing);
    public bool HasPendingWork => Groups.Any(group => !group.IsCompleted && group.Intent != MediaImportIntent.Ignore);
    public int ReadyCount => Groups.Count(group => group.CanCommit);
    public int AttentionCount => Groups.Count(group => group.NeedsAttention);
    public int PreparingCount => Groups.Count(group => group.IsPreparing);
    public int CompletedCount => Groups.Count(group => group.IsCompleted);
    public MediaImportSessionStatistics Statistics => MediaImportSessionStatistics.Create(Groups);
    public bool HasCommitResults => _hasCommitResults;

    public void Add(MediaImportGroupViewModel group)
    {
        _hasCommitResults = false;
        group.PropertyChanged += Group_PropertyChanged;
        Groups.Add(group);
        Refresh();
    }

    public void Remove(MediaImportGroupViewModel group)
    {
        group.PropertyChanged -= Group_PropertyChanged;
        Groups.Remove(group);
        CheckedGroupIds.Remove(group.Id);
        if (ReferenceEquals(SelectedGroup, group)) SelectedGroup = null;
        Refresh();
    }

    public void Refresh()
    {
        if (_refreshDeferralDepth > 0)
        {
            _refreshPending = true;
            return;
        }

        if (IsDiscovering && Environment.TickCount64 - _lastDiscoveryRefresh < 100)
        {
            if (!_discoveryRefreshQueued) _ = RefreshDiscoveryAsync();
            return;
        }
        RefreshCore();
    }

    private async Task RefreshDiscoveryAsync()
    {
        _discoveryRefreshQueued = true;
        await Task.Delay(100);
        _discoveryRefreshQueued = false;
        if (IsDiscovering) Refresh();
    }

    public IDisposable DeferRefresh()
    {
        _refreshDeferralDepth++;
        return new RefreshDeferral(this);
    }

    private void RefreshCore()
    {
        _lastDiscoveryRefresh = Environment.TickCount64;
        Phase = Groups.Count == 0
            ? MediaImportSessionPhase.Empty
            : Phase == MediaImportSessionPhase.Committing
                ? Phase
                : _hasCommitResults
                    ? MediaImportSessionPhase.Completed
                : Groups.All(group => group.IsCompleted || group.Intent == MediaImportIntent.Ignore)
                    ? MediaImportSessionPhase.Completed
                    : MediaImportSessionPhase.Preparing;
        RefreshVisibleGroups();
        RefreshSuggestions();
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(HasPendingWork));
        OnPropertyChanged(nameof(ReadyCount));
        OnPropertyChanged(nameof(AttentionCount));
        OnPropertyChanged(nameof(PreparingCount));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(Statistics));
        OnPropertyChanged(nameof(HasCommitResults));
    }

    public bool IsRefreshingView { get; private set; }
    public void RefreshVisibleGroups()
    {
        var source = Groups.Where(group =>
            (string.IsNullOrWhiteSpace(SearchText) ||
             group.Title.Contains(SearchText, StringComparison.CurrentCultureIgnoreCase) ||
             group.Files.Any(file => file.FileName.Contains(SearchText, StringComparison.CurrentCultureIgnoreCase))) &&
            Filter switch
            {
                MediaImportGroupFilter.Ready => group.CanCommit,
                MediaImportGroupFilter.Attention => group.NeedsAttention || group.MetadataNeedsAttention,
                MediaImportGroupFilter.Added => group.IsNewMedia && group.ResultMediaItemId is not null,
                MediaImportGroupFilter.Completed => group.IsCompleted && !group.IsIgnored,
                MediaImportGroupFilter.Ignored => group.IsIgnored,
                _ => true
            }).ToArray();
        if (VisibleGroups.SequenceEqual(source)) return;
        IsRefreshingView = true;
        try
        {
        // Preserve containers, focus and selection while discovery appends rows.
        var wanted = source.ToHashSet();
        for (var index = VisibleGroups.Count - 1; index >= 0; index--)
            if (!wanted.Contains(VisibleGroups[index])) VisibleGroups.RemoveAt(index);
        for (var index = 0; index < source.Length; index++)
            if (index >= VisibleGroups.Count || !ReferenceEquals(VisibleGroups[index], source[index]))
            {
                var previous = VisibleGroups.IndexOf(source[index]);
                if (previous >= 0) VisibleGroups.Move(previous, index);
                else VisibleGroups.Insert(index, source[index]);
            }
        }
        finally { IsRefreshingView = false; }
    }

    public void RefreshSuggestions()
    {
        var suggestions = _groupingAdvisor.Suggest(Groups)
            .Where(value => !_dismissedSuggestionKeys.Contains(SuggestionKey(value)))
            .ToArray();
        if (GroupingSuggestions.Count == suggestions.Length &&
            GroupingSuggestions.Zip(suggestions).All(pair => SuggestionsEqual(pair.First, pair.Second)))
            return;

        GroupingSuggestions.Clear();
        foreach (var suggestion in suggestions) GroupingSuggestions.Add(suggestion);
    }

    public void DismissSuggestion(MediaImportGroupingSuggestion suggestion)
    {
        _dismissedSuggestionKeys.Add(SuggestionKey(suggestion));
        GroupingSuggestions.Remove(suggestion);
    }

    public void MarkCommitFinished()
    {
        _hasCommitResults = true;
        if (Phase == MediaImportSessionPhase.Committing)
            Phase = Groups.Count == 0 ? MediaImportSessionPhase.Empty : MediaImportSessionPhase.Completed;
        Refresh();
    }

    public void ResumePending()
    {
        _hasCommitResults = false;
        Refresh();
    }

    private static string SuggestionKey(MediaImportGroupingSuggestion suggestion) =>
        $"{(int)suggestion.SuggestedMode}:{string.Join(',', suggestion.GroupIds.Order())}";

    private static bool SuggestionsEqual(MediaImportGroupingSuggestion first, MediaImportGroupingSuggestion second) =>
        first.SuggestedMode == second.SuggestedMode &&
        first.Title == second.Title &&
        first.Reason == second.Reason &&
        first.GroupIds.SequenceEqual(second.GroupIds);

    private void Group_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MediaImportGroupViewModel.AggregateRevision) or nameof(MediaImportGroupViewModel.MetadataState) or nameof(MediaImportGroupViewModel.MetadataText)) Refresh();
    }

    private void EndRefreshDeferral()
    {
        if (_refreshDeferralDepth == 0) return;
        _refreshDeferralDepth--;
        if (_refreshDeferralDepth > 0 || !_refreshPending) return;
        _refreshPending = false;
        Refresh();
    }

    private sealed class RefreshDeferral(MediaImportSessionViewModel owner) : IDisposable
    {
        private MediaImportSessionViewModel? _owner = owner;

        public void Dispose()
        {
            var current = _owner;
            _owner = null;
            current?.EndRefreshDeferral();
        }
    }
}



internal abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

