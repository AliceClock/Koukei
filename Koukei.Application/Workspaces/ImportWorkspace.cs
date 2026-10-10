using Koukei.Application.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Workspaces;

public interface IImportWorkspaceFactory
{
    Task<IImportWorkspace> OpenAsync(string directory, CancellationToken cancellationToken = default);
}

public interface IImportWorkspace : IAsyncDisposable
{
    LibraryContext Context { get; }
    string Directory { get; }
    ServiceProvider Services { get; }
    event EventHandler? Changed;
    int Count { get; }
    bool HasItems { get; }
    int PendingVersionCount { get; }
    IReadOnlyList<MediaImportCommitRequest> PendingOperations { get; }
    IReadOnlyList<Guid> ItemIds { get; }
    IReadOnlyList<Guid> AddedItemIds { get; }
    IReadOnlyCollection<Guid> IncompleteItemIds { get; }
    MediaLibraryCategory? IntendedCategory(Guid itemId);
    bool IsExistingCollection(Guid collectionId);
    string? MissingInformation(Guid itemId, MediaLibraryCategory category, Func<string, string, string> text);
    Task<MediaImportCommitRequest?> PrepareAsync(MediaImportCommitRequest request, CancellationToken cancellationToken);
    Task RecordAsync(MediaImportCommitRequest request, MediaImportCommitResult result, CancellationToken cancellationToken = default);
    Task SyncItemsAsync(CancellationToken cancellationToken = default);
    Task<MediaPreviewCommitResult> CommitAsync(IReadOnlyCollection<Guid>? itemIds = null, IProgress<int>? progress = null,
        CancellationToken cancellationToken = default, bool? addPendingVersions = null);
    Task<int> UndoAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
    Task DiscardAsync();
}

public sealed class ImportWorkspaceFactory(IServiceProvider library, Func<string, ServiceProvider> createServices) : IImportWorkspaceFactory
{
    public async Task<IImportWorkspace> OpenAsync(string directory, CancellationToken cancellationToken = default) =>
        await MediaPreviewLibrary.OpenAsync(directory, library, createServices, cancellationToken);
}

