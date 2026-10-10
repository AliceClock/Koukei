using Koukei.Data.Dtos;
using Koukei.Data.Entities;

namespace Koukei.Data.Services;

internal enum ImportProbeDuplicatePolicy { Reject, Skip, Reuse }

internal sealed record PreparedImportProbeResult(MediaItem? Item, bool HasChanges, bool Skipped);

/// <summary>Original path confirmation and frozen facts; preparation precedes the write transaction.</summary>
internal sealed class PreparedImportProbeWrite(ImportProbeConfirmation confirmation, MediaProbeRequest request,
    ImportProbeDuplicatePolicy duplicatePolicy, string assetRoot, string[] inventoryPaths,
    string inventoryFingerprint, IDisposable? resources) : IDisposable
{
    internal ImportProbeConfirmation Confirmation { get; } = confirmation;
    internal MediaProbeRequest Request { get; } = request;
    internal ImportProbeDuplicatePolicy DuplicatePolicy { get; } = duplicatePolicy;
    internal string AssetRoot { get; } = assetRoot;
    internal string[] InventoryPaths { get; } = inventoryPaths;
    internal string InventoryFingerprint { get; } = inventoryFingerprint;
    private readonly PreparedProbeResourceLease _resources = new(request, resources);
    internal IDisposable Acquire() => _resources.Acquire();
    public void Dispose() => _resources.Dispose();
}
