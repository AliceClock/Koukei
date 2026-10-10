using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Metadata.Local;

namespace Koukei.Application.Workspaces;

internal sealed record MediaImportContext(MediaLibraryItemKind Family, MediaLibraryCategory? Category, Guid? PlaylistId, Guid? RelatedOwnerId);
internal sealed class MediaImportSourceDraft
{
    public string Path { get; set; } = string.Empty;
    public bool IncludeSubdirectories { get; set; }
    public bool OnlyNewFiles { get; set; }
    public bool Completed { get; set; }
}
internal sealed class MediaImportDraft
{
    public int Version { get; set; } = 5;
    public List<Guid> AddedItemIds { get; set; } = [];
    public HashSet<Guid> NewItemIds { get; set; } = [];
    public HashSet<string> ExcludedPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public MediaImportWizardStep WizardStep { get; set; }
    public MediaLibraryCategory? WizardCategory { get; set; }
    public bool WizardHasAnalyzed { get; set; }
    public List<MediaImportWizardSource> WizardSources { get; set; } = [];
    public required MediaImportContext Context { get; set; }
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<MediaImportSourceDraft> Sources { get; set; } = [];
    public List<MediaImportGroupDraft> Groups { get; set; } = [];
    public HashSet<Guid> CheckedIds { get; set; } = [];
    public string Search { get; set; } = string.Empty;
    public MediaImportGroupFilter Filter { get; set; }
    public Guid? CurrentId { get; set; }
    public bool ShowEditor { get; set; }
    public double QueueOffset { get; set; }
    public Dictionary<Guid, double> EditorOffsets { get; set; } = [];
}
internal sealed class MediaImportGroupDraft
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public MediaLibraryItemKind Kind { get; set; }
    public MediaLibraryCategory Category { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public Guid? ExistingAlbumId { get; set; }
    public Guid? NewAlbumDraftId { get; set; }
    public string? NewAlbumName { get; set; }
    public string? AlbumArtist { get; set; }
    public int? AlbumYear { get; set; }
    public string? AlbumIdentity { get; set; }
    public HashSet<string> EditedFields { get; set; } = [];
    public Dictionary<string, string> FieldSources { get; set; } = [];
    public string? CollectionName { get; set; }
    public Guid? ExistingCollectionId { get; set; }
    public Guid? NewCollectionDraftId { get; set; }
    public string? SeasonName { get; set; }
    public int? Year { get; set; }
    public int? Season { get; set; }
    public int? Episode { get; set; }
    public MediaImportIntent Intent { get; set; }
    public MediaImportIntent LastIntent { get; set; }
    public Guid? TargetId { get; set; }
    public string? TargetName { get; set; }
    public MediaRelatedVideoKind RelatedKind { get; set; }
    public Guid? ResultId { get; set; }
    public bool IsNewMedia { get; set; }
    public MediaImportMetadataState MetadataState { get; set; }
    public Guid? MetadataJobId { get; set; }
    public Dictionary<MediaArtworkKind, string> Images { get; set; } = [];
    public bool ImagesApplied { get; set; }
    public List<MediaImportVersionDraft> Versions { get; set; } = [];

    public static MediaImportGroupDraft Capture(MediaImportGroupViewModel group) => new()
    {
        AlbumArtist = group.AlbumArtist, AlbumYear = group.AlbumYear, AlbumIdentity = group.AlbumIdentity,
        EditedFields = new(group.EditedFields), FieldSources = new(group.FieldSources),
        Id = group.Id, Title = group.Title, Kind = group.DetectedKind, Category = group.Category,
        ExistingAlbumId = group.ExistingAlbumId, NewAlbumDraftId = group.NewAlbumDraftId, NewAlbumName = group.NewAlbumName,
        Artist = group.Artist, Album = group.Album, CollectionName = group.CollectionName, SeasonName = group.SeasonName,
        ExistingCollectionId = group.ExistingCollectionId, NewCollectionDraftId = group.NewCollectionDraftId,
        Year = group.ProductionYear, Season = group.ParentIndexNumber, Episode = group.IndexNumber,
        Intent = group.Intent, LastIntent = group.LastNonIgnoreIntent, TargetId = group.TargetItemId,
        TargetName = group.TargetDisplayName, RelatedKind = group.RelatedVideoKind, ResultId = group.ResultMediaItemId,
        IsNewMedia = group.IsNewMedia, MetadataState = group.MetadataState, MetadataJobId = group.MetadataJobId,
        Images = new(group.Images), ImagesApplied = group.ImagesApplied,
        Versions = group.Versions.Select(version => new MediaImportVersionDraft
        {
            Id = version.Id, Edition = version.EditionName, Label = version.VersionLabel,
            Files = version.Files.Select(MediaImportFileDraft.Capture).ToList()
        }).ToList()
    };

    public MediaImportGroupViewModel Restore()
    {
        var group = new MediaImportGroupViewModel
        {
            AlbumArtist = AlbumArtist, AlbumYear = AlbumYear, AlbumIdentity = AlbumIdentity,
            EditedFields = new(EditedFields), FieldSources = new(FieldSources),
            Id = Id, Title = Title, DetectedKind = Kind, Category = Category, Artist = Artist, Album = Album,
            ExistingAlbumId = ExistingAlbumId, NewAlbumDraftId = NewAlbumDraftId, NewAlbumName = NewAlbumName,
            CollectionName = CollectionName, SeasonName = SeasonName, ProductionYear = Year,
            ExistingCollectionId = ExistingCollectionId, NewCollectionDraftId = NewCollectionDraftId,
            ParentIndexNumber = Season, IndexNumber = Episode, Intent = LastIntent, TargetItemId = TargetId,
            TargetDisplayName = TargetName, RelatedVideoKind = RelatedKind, ResultMediaItemId = ResultId,
            IsNewMedia = IsNewMedia, MetadataState = MetadataState, MetadataJobId = MetadataJobId,
            Images = new(Images ?? []), ImagesApplied = ImagesApplied
        };
        group.Intent = Intent;
        foreach (var saved in Versions)
        {
            var version = new MediaImportVersionViewModel { Id = saved.Id, EditionName = saved.Edition, VersionLabel = saved.Label };
            foreach (var value in saved.Files)
            {
                var file = new MediaImportFileViewModel(value.Path)
                {
                    Id = value.Id, PartIndex = value.Part, Probe = value.Probe, LocalMetadata = value.LocalMetadata, UserValues = new(value.UserValues), DetectedKind = Kind,
                    CommittedMediaItemId = value.CommittedId, ExistingMediaItemId = value.ExistingId,
                    FingerprintLength = value.Length, FingerprintModifiedUtc = value.ModifiedUtc,
                    CommitStatus = value.CommitStatus, ErrorCode = value.ErrorCode, ErrorMessage = value.ErrorMessage,
                    Warnings = value.Warnings
                };
                file.SetState(value.State is MediaImportFileState.Probing or MediaImportFileState.Importing
                    ? MediaImportFileState.Pending : value.State, string.Empty);
                version.Files.Add(file);
            }
            group.AttachVersion(version);
        }
        return group;
    }
}
internal sealed class MediaImportVersionDraft
{
    public Guid Id { get; set; }
    public string? Edition { get; set; }
    public string? Label { get; set; }
    public List<MediaImportFileDraft> Files { get; set; } = [];
}
internal sealed class MediaImportFileDraft
{
    public Guid Id { get; set; }
    public string Path { get; set; } = string.Empty;
    public long? Length { get; set; }
    public DateTime? ModifiedUtc { get; set; }
    public int? Part { get; set; }
    public MediaImportFileState State { get; set; }
    public MediaImportCommitStatus? CommitStatus { get; set; }
    public Guid? CommittedId { get; set; }
    public Guid? ExistingId { get; set; }
    public ImportLocalMetadata? LocalMetadata { get; set; }
    public Dictionary<string, string?> UserValues { get; set; } = [];
    public MediaFileProbeResult? Probe { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public IReadOnlyList<MediaImportIssue> Warnings { get; set; } = [];
    public static MediaImportFileDraft Capture(MediaImportFileViewModel file)
    {
        return new() { Id = file.Id, Path = file.Path, Length = file.FingerprintLength, ModifiedUtc = file.FingerprintModifiedUtc, Part = file.PartIndex,
            State = file.State, CommitStatus = file.CommitStatus, CommittedId = file.CommittedMediaItemId,
            ExistingId = file.ExistingMediaItemId, Probe = file.Probe, LocalMetadata = file.LocalMetadata, UserValues = new(file.UserValues), ErrorCode = file.ErrorCode, ErrorMessage = file.ErrorMessage, Warnings = file.Warnings };
    }
}

internal interface IMediaImportDraftStore
{
    Task SaveAsync(MediaImportDraft draft);
    Task<MediaImportDraft?> LoadAsync(MediaImportContext context);
    Task<IReadOnlyList<MediaImportDraft>> ListAsync();
    Task DeleteAsync(MediaImportContext context);
}

internal enum MediaImportRestoreDisposition { Ignored, Committed, MissingItem, MissingSource, ChangedOwner, Reprobe, Failed, Ready, Existing }

internal static class MediaImportDraftReconciler
{
    public static MediaImportRestoreDisposition Evaluate(MediaImportFileDraft saved, Guid? matchedItemId,
        bool sourceExists, bool fingerprintMatches, Guid? expectedOwner = null)
    {
        if (saved.State == MediaImportFileState.Ignored) return MediaImportRestoreDisposition.Ignored;
        var expected = saved.CommittedId ?? expectedOwner ?? saved.ExistingId;
        if (expected is not null && matchedItemId is not null && expected != matchedItemId)
            return MediaImportRestoreDisposition.ChangedOwner;
        if (matchedItemId is not null && saved.State is MediaImportFileState.Imported or MediaImportFileState.Importing)
            return MediaImportRestoreDisposition.Committed;
        if (saved.State == MediaImportFileState.Imported) return MediaImportRestoreDisposition.MissingItem;
        if (!sourceExists) return MediaImportRestoreDisposition.MissingSource;
        if (!fingerprintMatches || saved.Probe is null) return MediaImportRestoreDisposition.Reprobe;
        if (saved.State == MediaImportFileState.Failed) return MediaImportRestoreDisposition.Failed;
        return matchedItemId is null ? MediaImportRestoreDisposition.Ready : MediaImportRestoreDisposition.Existing;
    }
}

internal sealed class MediaImportDraftStore(string directory) : IMediaImportDraftStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string GetPath(MediaImportContext context) => System.IO.Path.Combine(directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(context)))) + ".json");

    public async Task SaveAsync(MediaImportDraft draft)
    {
        await _gate.WaitAsync();
        try
        {
            var json = await Task.Run(() => JsonSerializer.Serialize(draft));
            Directory.CreateDirectory(directory);
            var path = GetPath(draft.Context);
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, json);
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path);
        }
        finally { _gate.Release(); }
    }

    private static async Task<MediaImportDraft> ReadAsync(string path)
    {
        var draft = JsonSerializer.Deserialize<MediaImportDraft>(await File.ReadAllTextAsync(path))
            ?? throw new InvalidDataException("Empty import draft.");
        if (draft.Version is not (1 or 2 or 3 or 4 or 5)) throw new NotSupportedException("Unsupported import draft version.");
        if (draft.Version < 4)
            foreach (var group in draft.Groups)
                group.EditedFields.UnionWith(MediaImportLocalPrefill.Fields.Where(f => f is not ("AlbumArtist" or "AlbumYear") && (f != "AlbumTarget" || group.ExistingAlbumId is not null || group.NewAlbumDraftId is not null)));
        if (draft.Version == 1)
        {
            draft.WizardCategory = draft.Context.Category;
            draft.WizardHasAnalyzed = draft.Groups.Count > 0 || draft.Sources.Count > 0;
            draft.WizardStep = draft.Groups.Count > 0 ? MediaImportWizardStep.Review : MediaImportWizardStep.Sources;
            draft.WizardSources = draft.Sources.Select(source => new MediaImportWizardSource
            {
                Path = source.Path, IsFolder = true, IncludeSubdirectories = source.IncludeSubdirectories,
                State = source.Completed ? MediaImportSourceState.Completed : MediaImportSourceState.Interrupted
            }).ToList();
            draft.Version = 2;
        }
        if (draft.Version == 2)
        {
            foreach (var source in draft.WizardSources)
                source.HasStarted = source.State != MediaImportSourceState.Pending;
            draft.Version = 3;
        }
        draft.ExcludedPaths = new(draft.ExcludedPaths.Select(MediaImportWizardSource.NormalizePath), StringComparer.OrdinalIgnoreCase);
        draft.Version = 5;
        return draft;
    }

    public async Task<MediaImportDraft?> LoadAsync(MediaImportContext context)
    {
        await _gate.WaitAsync();
        try
        {
            var path = GetPath(context);
            if (!File.Exists(path)) return null;
            try
            {
                var draft = await ReadAsync(path);
                if (draft.Context != context) throw new InvalidDataException("Import draft context does not match.");
                return draft;
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException)
            {
                if (!File.Exists(path + ".bak")) throw;
                var backup = await ReadAsync(path + ".bak");
                if (backup.Context != context) throw new InvalidDataException("Import draft backup context does not match.");
                return backup;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MediaImportDraft>> ListAsync()
    {
        var result = new List<MediaImportDraft>();
        if (!Directory.Exists(directory)) return result;
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            try { result.Add(await ReadAsync(path)); }
            catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException or NotSupportedException) { }
        }
        return result.OrderByDescending(draft => draft.SavedAt).ToArray();
    }

    public async Task DeleteAsync(MediaImportContext context)
    {
        await _gate.WaitAsync();
        try
        {
            var path = GetPath(context);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
        finally { _gate.Release(); }
    }
}
