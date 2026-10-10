using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed record MediaRelationValue(Guid Id, Guid SourceId, Guid TargetId, MediaRelationKind Kind, int SortOrder);
