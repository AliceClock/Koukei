using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Koukei.Application.Workspaces;

/// <summary>Enumerates off-thread; batches and two workers retain the caller's UI context.</summary>
internal static class MediaImportDiscoveryPipeline
{
    public static async Task RunAsync<T>(
        IAsyncEnumerable<string> source,
        Func<IReadOnlyList<string>, IReadOnlyList<T>> addBatch,
        Func<T, CancellationToken, Task> probe,
        CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = stop.Token;
        var paths = Channel.CreateBounded<string>(128);
        var pending = Channel.CreateBounded<T>(64);
        var producer = Task.Run(async () =>
        {
            try
            {
                await foreach (var path in source.WithCancellation(token).ConfigureAwait(false))
                    await paths.Writer.WriteAsync(path, token).ConfigureAwait(false);
                paths.Writer.TryComplete();
            }
            catch (Exception exception) { paths.Writer.TryComplete(exception); }
        }, CancellationToken.None);
        async Task WorkerAsync()
        {
            await foreach (var item in pending.Reader.ReadAllAsync(token))
                await probe(item, token);
        }
        var workers = Task.WhenAll(WorkerAsync(), WorkerAsync());
        try
        {
            while (await paths.Reader.WaitToReadAsync(token))
            {
                // The first result is visible immediately; subsequent batches are coalesced.
                var batch = new List<string>(32);
                while (batch.Count < 32 && paths.Reader.TryRead(out var path)) batch.Add(path);
                foreach (var item in addBatch(batch)) await pending.Writer.WriteAsync(item, token);
                if (!paths.Reader.Completion.IsCompleted) await Task.Delay(100, token);
            }
            pending.Writer.TryComplete();
            await workers;
        }
        finally
        {
            stop.Cancel();
            pending.Writer.TryComplete();
            await producer;
            try { await workers; } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }
}
