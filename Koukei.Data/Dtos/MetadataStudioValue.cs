namespace Koukei.Data.Dtos;

public sealed record MetadataStudioValue(string Name, Guid? StudioId = null, Guid? NewDraftId = null,
    string? ProviderKey = null, string? ResourceType = null, string? ExternalId = null,
    string? Disambiguation = null, Guid? LocalDatabaseId = null);

