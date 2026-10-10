using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;

namespace Koukei.Application.Workspaces;

internal enum MediaManagementView { List, Item, Batch, Preview, Results, History, Undo }

/// <summary>Media is the default view; collections and files are the levels above and below it.</summary>
internal enum MediaManagementArea { Media, Collections, Files }

/// <summary>The file view starts with what needs attention; healthy and excluded files are opt-in.</summary>
internal enum ManagementFileFilter { Attention, Missing, Unlinked, Excluded, All }

internal static class ManagementSelectionCollector
{
    public static async Task CollectAsync(
        Func<string?, int, CancellationToken, Task<(IReadOnlyList<Guid> Ids, string? NextCursor)>> load,
        Action<IReadOnlyList<Guid>> accept,
        CancellationToken cancellationToken,
        int pageSize = 100)
    {
        string? cursor = null;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await load(cursor, pageSize, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            accept(page.Ids);
            cursor = page.NextCursor;
        } while (cursor is not null);
    }
}

/// <summary>
/// The editor target, batch selection and view state survive a restart; pending edits do not.
/// Edits live only in memory for the item (or batch) being edited: saving writes them, leaving asks first.
/// </summary>
internal sealed class MediaManagementSession
{
    public int Version { get; set; } = 1;
    public Guid? ActiveItemId { get; set; }
    public HashSet<Guid> CheckedIds { get; set; } = [];
    public List<Guid> BatchIds { get; set; } = [];
    [JsonIgnore]
    public Dictionary<Guid, ManagementMetadataDraft> MetadataDrafts { get; set; } = [];
    [JsonIgnore]
    public Dictionary<Guid, MediaOrganizationDraft> OrganizationDrafts { get; set; } = [];
    public MediaManagementView View { get; set; }
    public string Search { get; set; } = string.Empty;
    public MediaLibraryItemKind? Family { get; set; }
    public MediaLibraryCategory? Category { get; set; }
    public double ListOffset { get; set; }
    public int LoadedCount { get; set; }
    public Dictionary<Guid, double> EditorOffsets { get; set; } = [];
    public int Section { get; set; }
    public bool OnlySelected { get; set; }
    /// <summary>The 需处理 chip: only items with grouping conflicts. Exclusive with <see cref="OnlySelected"/>.</summary>
    public bool OnlyAttention { get; set; }
    public MediaManagementArea Area { get; set; }
    /// <summary>The file open in the file view; collections use <see cref="ActiveItemId"/> like media do.</summary>
    public Guid? ActiveFileId { get; set; }
    public MediaCollectionKind CollectionKind { get; set; } = MediaCollectionKind.TvSeries;
    public bool OnlyEmptyCollections { get; set; }
    public ManagementFileFilter FileFilter { get; set; }
    [JsonIgnore]
    public IEnumerable<Guid> EditingIds => View == MediaManagementView.Batch ? BatchIds : ActiveItemId is { } id ? [id] : [];
    public void BeginBatch() { BatchIds = CheckedIds.Order().ToList(); View = MediaManagementView.Batch; }
    public void Open(Guid id) { ActiveItemId = id; View = MediaManagementView.Item; }
    public void ApplyReceipt(IReadOnlyCollection<Guid> requestedIds, MediaOrganizationCommitResult result)
    {
        // Shared new structures can be referenced by hidden and conflicted drafts, too.
        foreach (var draft in OrganizationDrafts.Values)
            draft.ResolveTargets(result.CreatedTargets);
        var conflicts = result.Conflicts.Select(item => item.ItemId).ToHashSet();
        foreach (var id in requestedIds.Where(id => !conflicts.Contains(id)))
            OrganizationDrafts.Remove(id);
        foreach (var conflict in result.Conflicts)
            if (OrganizationDrafts.TryGetValue(conflict.ItemId, out var draft))
                draft.Error = conflict.ConflictMessage ?? conflict.ConflictKind.ToString();
    }
}

internal sealed class ManagementMetadataDraft
{
    public MetadataItemEditor Baseline { get; set; } = new();
    public Dictionary<string, string> Values { get; set; } = [];
    public HashSet<string> Conflicts { get; set; } = [];
    public bool LockChangedFields { get; set; } = true;
    [JsonIgnore]
    public bool HasChanges
    {
        get
        {
            var baseline = Snapshot(Baseline);
            return Conflicts.Count > 0 || Values.Any(pair => !baseline.TryGetValue(pair.Key, out var value) || value != pair.Value);
        }
    }
    public void Reconcile(MetadataItemEditor latest)
    {
        var before = Snapshot(Baseline);
        var after = Snapshot(latest);
        foreach (var (field, current) in after)
        {
            var original = before.GetValueOrDefault(field, string.Empty);
            var edited = Values.GetValueOrDefault(field, original);
            if (edited == current) Conflicts.Remove(field);
            else if (edited == original && !Conflicts.Contains(field)) Values[field] = current;
            else if (original != current) Conflicts.Add(field);
        }
        if (latest.Kind != Baseline.Kind && HasChanges) Conflicts.Add("Kind");
        Baseline = latest;
    }
    public void Resolve(string field, bool useLocal)
    {
        if (!useLocal && Snapshot(Baseline).TryGetValue(field, out var latest)) Values[field] = latest;
        Conflicts.Remove(field);
    }
    public static Dictionary<string, string> Snapshot(MetadataItemEditor item)
    {
        string Number(int? value) => value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        var values = new Dictionary<string, string>
        {
            ["Name"] = item.Name, ["OriginalTitle"] = item.OriginalTitle ?? "", ["SortName"] = item.SortName ?? "",
            ["Overview"] = item.Overview ?? "", ["Tagline"] = item.Tagline ?? "", ["OfficialRating"] = item.OfficialRating ?? "",
            ["ProductionYear"] = Number(item.ProductionYear), ["IndexNumber"] = Number(item.IndexNumber), ["ParentIndexNumber"] = Number(item.ParentIndexNumber),
            ["PremiereDate"] = item.PremiereDate?.ToString("O", CultureInfo.InvariantCulture) ?? "", ["ReleaseDate"] = item.ReleaseDate?.ToString("O", CultureInfo.InvariantCulture) ?? "",
            ["Artist"] = item.Artist ?? "", ["Album"] = item.Album ?? "", ["Genres"] = string.Join(", ", item.Genres),
            ["Tags"] = string.Join(", ", item.Tags), ["Studios"] = JsonSerializer.Serialize(item.Studios),
            ["ExternalIds"] = string.Join(Environment.NewLine, item.ExternalIds.Select(value => $"{value.ProviderKey}={value.Value}"))
        };
        foreach (var field in Enum.GetValues<MetadataField>()) values["Lock_" + field] = item.LockedFields.Contains(field).ToString();
        return values;
    }
}

internal sealed class MediaOrganizationDraft
{
    public Dictionary<string, string> RawNumbers { get; set; } = [];
    public MediaOrganizationInboxItem? Baseline { get; set; }
    public string ExpectedRevision { get; set; } = string.Empty;
    public string? ExpectedEvidenceFingerprint { get; set; }
    public MediaLibraryCategory TargetCategory { get; set; }
    public Guid? CollectionExistingId { get; set; }
    public string? CollectionDraftKey { get; set; }
    public string? CollectionDraftName { get; set; }
    public IReadOnlyList<MetadataExternalId> CollectionExternalIds { get; set; } = [];
    public Guid? SeasonExistingId { get; set; }
    public string? SeasonDraftKey { get; set; }
    public string? SeasonDraftName { get; set; }
    public IReadOnlyList<MetadataExternalId> SeasonExternalIds { get; set; } = [];
    public int? SeasonIndexNumber { get; set; }
    public int? IndexNumber { get; set; }
    public int? ParentIndexNumber { get; set; }
    public bool IndexNumberTouched { get; set; }
    public bool ParentIndexNumberTouched { get; set; }
    public MediaOrganizationResolutionKind Resolution { get; set; } = MediaOrganizationResolutionKind.Applied;
    public HashSet<string> Conflicts { get; set; } = [];
    public string? Error { get; set; }
    public static MediaOrganizationDraft From(MediaOrganizationInboxItem item) => new()
    {
        Baseline = item, ExpectedRevision = item.Revision, ExpectedEvidenceFingerprint = item.EvidenceFingerprint,
        TargetCategory = item.Category, CollectionExistingId = item.CollectionId, SeasonExistingId = item.SeasonId,
        IndexNumber = item.IndexNumber, ParentIndexNumber = item.ParentIndexNumber
    };
    public void Rebase(MediaOrganizationInboxItem item)
    {
        if (Baseline is { } original)
        {
            TargetCategory = Merge("Category", original.Category, TargetCategory, item.Category);
            CollectionExistingId = Merge("Collection", original.CollectionId, CollectionExistingId, item.CollectionId, CollectionDraftKey is not null);
            SeasonExistingId = Merge("Season", original.SeasonId, SeasonExistingId, item.SeasonId, SeasonDraftKey is not null);
            IndexNumber = Merge("IndexNumber", original.IndexNumber, IndexNumber, item.IndexNumber);
            ParentIndexNumber = Merge("ParentIndexNumber", original.ParentIndexNumber, ParentIndexNumber, item.ParentIndexNumber);
        }
        Baseline = item;
        if (Conflicts.Count == 0)
        {
            ExpectedRevision = item.Revision;
            ExpectedEvidenceFingerprint = item.EvidenceFingerprint;
        }
    }
    private T Merge<T>(string field, T original, T local, T latest, bool newTarget = false)
    {
        if (!newTarget && EqualityComparer<T>.Default.Equals(local, latest)) { Conflicts.Remove(field); return local; }
        if (!newTarget && !Conflicts.Contains(field) && EqualityComparer<T>.Default.Equals(local, original)) return latest;
        if (!EqualityComparer<T>.Default.Equals(original, latest)) Conflicts.Add(field);
        return local;
    }
    public void ResolveTargets(IReadOnlyDictionary<string, Guid> targets)
    {
        if (CollectionDraftKey is { } collection && targets.TryGetValue(collection, out var collectionId))
        { CollectionExistingId = collectionId; CollectionDraftKey = null; }
        if (SeasonDraftKey is { } season && targets.TryGetValue(season, out var seasonId))
        { SeasonExistingId = seasonId; SeasonDraftKey = null; }
    }
    public void ClearTargets()
    {
        CollectionExistingId = null; CollectionDraftKey = null; CollectionDraftName = null; CollectionExternalIds = [];
        SeasonExistingId = null; SeasonDraftKey = null; SeasonDraftName = null; SeasonExternalIds = []; SeasonIndexNumber = null;
    }
}

internal sealed class MediaManagementDraftStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new MetadataFieldSetConverter() } };
    private readonly SemaphoreSlim _gate = new(1, 1);
    public async Task SaveAsync(MediaManagementSession session)
    {
        // Capture before awaiting so the write always represents one UI-thread snapshot.
        var json = JsonSerializer.Serialize(session, JsonOptions);
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path + ".tmp", json);
            if (File.Exists(path)) File.Replace(path + ".tmp", path, path + ".bak");
            else File.Move(path + ".tmp", path);
        }
        finally { _gate.Release(); }
    }
    public async Task<MediaManagementSession?> LoadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(path)) return null;
            try { return await ReadAsync(path); }
            catch (JsonException) when (File.Exists(path + ".bak")) { return await ReadAsync(path + ".bak"); }
        }
        finally { _gate.Release(); }
    }
    private static async Task<MediaManagementSession> ReadAsync(string file)
    {
        var session = JsonSerializer.Deserialize<MediaManagementSession>(await File.ReadAllTextAsync(file), JsonOptions) ?? throw new JsonException("Empty management draft");
        if (session.Version != 1) throw new InvalidDataException("Unsupported management draft version");
        if (session.View is MediaManagementView.Preview or MediaManagementView.Results or MediaManagementView.History or MediaManagementView.Undo)
            session.View = MediaManagementView.List;
        return session;
    }
    private sealed class MetadataFieldSetConverter : JsonConverter<IReadOnlySet<MetadataField>>
    {
        public override IReadOnlySet<MetadataField> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<HashSet<MetadataField>>(ref reader, options) ?? [];
        public override void Write(Utf8JsonWriter writer, IReadOnlySet<MetadataField> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToArray(), options);
    }
}

