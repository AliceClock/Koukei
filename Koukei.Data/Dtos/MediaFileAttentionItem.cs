using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed record MediaFileAttentionItem(
    Guid Id, string FileName, string Path, MediaFileProbeStatus ProbeStatus,
    string? ProbeError, string? ProbeErrorCode, string? ProbeEvidenceJson,
    DateTimeOffset? LastProbeAt, DateTimeOffset DateDiscovered);
