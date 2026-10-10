namespace Koukei.Application.Models;

public enum MediaRelationKind { AudioAdaptation = 0, MusicVideo = 1 }
public sealed record MediaRelation(Guid Id, Guid SourceId, Guid TargetId, MediaRelationKind Kind, int SortOrder);
public sealed record RelatedMediaIdentity(Guid Id, string Name, long Revision);
public sealed record MediaRelationState(IReadOnlyList<MediaRelation> Relations, IReadOnlyList<RelatedMediaIdentity> Items);
public sealed record MediaRelationSave(Guid ItemId, IReadOnlyList<MediaRelation> Relations, IReadOnlyDictionary<Guid, long> ExpectedRevisions);
public sealed class MediaRelationConflictException() : InvalidOperationException("MediaRelationRevisionConflict");
