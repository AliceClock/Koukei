namespace Koukei.Metadata.Models;

public sealed record MetadataStudio(string Name, Guid? LocalStudioId = null, Guid? NewDraftId = null,
    string? ProviderKey = null, string? ResourceType = null, string? ExternalId = null,
    string? Disambiguation = null, Guid? LocalDatabaseId = null)
{
    public override string ToString() => Name;
}
