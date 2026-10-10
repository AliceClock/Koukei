namespace Koukei.Application.Services;

/// <summary>Read-only directory discovery, without probing or media creation.</summary>
public interface IFolderScanBus
{
    IAsyncEnumerable<string> ScanAsync(string path, bool includeSubdirectories,
        IReadOnlySet<string> extensions, bool onlyNewFiles = false,
        Action<FolderScanIssue>? reportIssue = null, CancellationToken cancellationToken = default);
}
