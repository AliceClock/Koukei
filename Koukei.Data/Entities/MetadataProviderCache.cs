namespace Koukei.Data.Entities;

public sealed class MetadataProviderCache
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string ProviderKey { get; set; } = string.Empty;

    public string RequestKey { get; set; } = string.Empty;

    public string Culture { get; set; } = string.Empty;

    public string PayloadJson { get; set; } = string.Empty;

    public string? ETag { get; set; }

    public DateTimeOffset? ResponseLastModified { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? FailureUntil { get; set; }

    public DateTimeOffset DateModified { get; set; } = DateTimeOffset.UtcNow;
}
