using System.Collections.Concurrent;
using Koukei.Data.Services;
using Koukei.Metadata.Local;

namespace Koukei.Application.Services;

internal sealed class LocalMetadataExportBus(MediaNfoExportStore exports, MetadataStore metadata, NfoMetadataWriter writer)
    : ILocalMetadataExportBus
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

    public Task<LocalMetadataExportResult> FlushAsync(CancellationToken cancellationToken = default) =>
        FlushCoreAsync(null, cancellationToken);

    internal Task<LocalMetadataExportResult> FlushItemAsync(Guid itemId, CancellationToken token) => FlushCoreAsync(itemId, token);

    private async Task<LocalMetadataExportResult> FlushCoreAsync(Guid? itemId, CancellationToken token)
    {
        exports.RequireCommittedContext();
        var gate = Gates.GetOrAdd(exports.DatabaseKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var pending = await exports.ReadAsync(itemId, token).ConfigureAwait(false);
            var count = 0; var warnings = new List<string>();
            foreach (var group in pending.GroupBy(x => x.ItemId))
            {
                token.ThrowIfCancellationRequested();
                var ids = group.Select(x => x.Id).ToArray();
                foreach (var id in ids) await exports.MarkAttemptAsync(id, token).ConfigureAwait(false);
                try
                {
                    var snapshot = await metadata.GetItemSnapshotAsync(group.Key, token).ConfigureAwait(false);
                    if (snapshot is not null)
                    {
                        if (string.IsNullOrWhiteSpace(snapshot.Path)) throw new IOException("The media has no local NFO destination.");
                        var path = NfoPathResolver.GetCandidates(snapshot.Path, MetadataBusMapper.ToCoreKind(snapshot.ItemKind)).First();
                        // Read transaction has ended. Export only committed metadata; a later request remains queued.
                        exports.RequireCommittedContext();
                        await writer.WriteAsync(path, MetadataBusMapper.ToCurrentDocument(snapshot),
                            new NfoWriteOptions(Enabled: true, CreateBackup: true), token).ConfigureAwait(false);
                        count++;
                    }
                    await exports.CompleteAsync(ids, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    warnings.Add($"Metadata was saved, but the local NFO could not be written: {error.Message}");
                }
            }
            return new(count, warnings);
        }
        finally { gate.Release(); }
    }
}
