namespace Koukei.Application.Models;

public sealed record MetadataStudioSelection(string Name, Guid? StudioId = null, Guid? NewDraftId = null,
    string? ProviderKey = null, string? ResourceType = null, string? ExternalId = null, string? Disambiguation = null)
{
    public override string ToString() => Name;
}
