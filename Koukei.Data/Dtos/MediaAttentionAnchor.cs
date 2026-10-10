namespace Koukei.Data.Dtos;

// Shared ordering across the file (1) and organization (2) sources.
public sealed record MediaAttentionAnchor(DateTimeOffset DateCreated, string NameKey, int Group, Guid Id);
