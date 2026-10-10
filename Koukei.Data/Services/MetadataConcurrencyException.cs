namespace Koukei.Data.Services;

internal sealed class MetadataConcurrencyException(Guid itemId) : InvalidOperationException(
    $"Media item '{itemId}' changed after its metadata preview was created.")
{
    public Guid ItemId { get; } = itemId;
}
