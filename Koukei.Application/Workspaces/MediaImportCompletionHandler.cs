using Koukei.Application.Services;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Koukei.Application.Workspaces;

/// <summary>Dispatches a modeless session's result once, even with multiple callers.</summary>
internal sealed class MediaImportCompletionHandler
{
    private readonly ConditionalWeakTable<Task<DirectMediaImportResult>, Lazy<Task<DirectMediaImportResult>>> _handled = new();

    public Task<DirectMediaImportResult> HandleAsync(
        Task<DirectMediaImportResult> completion,
        Action<IReadOnlyList<Guid>> openMetadataEditor) =>
        _handled.GetValue(completion, task => new(() => CompleteAsync(task, openMetadataEditor))).Value;

    private static async Task<DirectMediaImportResult> CompleteAsync(
        Task<DirectMediaImportResult> completion,
        Action<IReadOnlyList<Guid>> openMetadataEditor)
    {
        var result = await completion;
        if (result.OpenMetadataEditorRequested && result.AffectedItemIds.Count > 0)
        {
            openMetadataEditor(result.AffectedItemIds);
        }
        return result;
    }
}

public sealed record DirectMediaImportResult(
    bool WasCanceled,
    int ImportedCount,
    int ExistingCount,
    int SkippedCount,
    IReadOnlyList<Guid> AffectedItemIds,
    bool OpenMetadataEditorRequested)
{
    public IReadOnlyList<MediaImportItemResult> Items { get; init; } = [];
    public static DirectMediaImportResult Canceled { get; } = new(true, 0, 0, 0, [], false);

    public bool HasChanges => ImportedCount > 0 || ExistingCount > 0;
}

public sealed record MediaImportItemResult(Guid QueueGroupId, Guid? MediaItemId, bool IsNewMedia,
    int AddedFileCount, int ReusedFileCount, int FailedFileCount, MediaImportMetadataState MetadataState);
