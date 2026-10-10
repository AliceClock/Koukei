using System.Runtime.CompilerServices;
using Koukei.Data.Services;
namespace Koukei.Application.Services;

internal sealed class FolderScanBus(MediaFileService files) : IFolderScanBus
{
    public async IAsyncEnumerable<string> ScanAsync(string path, bool includeSubdirectories,
        IReadOnlySet<string> extensions, bool onlyNewFiles = false,
        Action<FolderScanIssue>? reportIssue = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var batch = new List<string>(60);
        await foreach (var candidate in new FolderScanEnumerator().EnumerateAsync(
            path, includeSubdirectories, extensions, reportIssue, cancellationToken))
        {
            if (!onlyNewFiles) { yield return candidate; continue; }
            batch.Add(candidate);
            if (batch.Count < 60) continue;
            var known = await files.GetRegisteredPathsAsync(batch, cancellationToken);
            foreach (var value in batch) { cancellationToken.ThrowIfCancellationRequested(); if (!known.Contains(value)) yield return value; }
            batch.Clear();
        }
        if (batch.Count == 0) yield break;
        var remaining = await files.GetRegisteredPathsAsync(batch, cancellationToken);
        foreach (var value in batch) { cancellationToken.ThrowIfCancellationRequested(); if (!remaining.Contains(value)) yield return value; }
    }
}
