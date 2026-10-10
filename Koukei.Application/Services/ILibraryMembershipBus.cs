namespace Koukei.Application.Services;

public sealed record LibraryInclusionState(Guid LibraryId, Guid ItemId, bool Included,
    long LibraryRevision, long ItemRevision);

public sealed record LibraryIncludedWork(Guid Id, string Name, long Revision);
public sealed record LibraryInclusionCursor(Guid LibraryId, string Name, Guid ItemId);
public sealed record LibraryInclusionPage(IReadOnlyList<LibraryIncludedWork> Items, LibraryInclusionCursor? NextCursor);

public sealed class LibraryInclusionConflictException() : InvalidOperationException("The library or media item changed after it was read.");

/// <summary>Explicit sharing of an existing work; removing inclusion never deletes the work.</summary>
public interface ILibraryMembershipBus
{
    Task<LibraryInclusionPage> GetItemsAsync(Guid libraryId, LibraryInclusionCursor? cursor = null,
        int take = 60, CancellationToken cancellationToken = default);
    Task<LibraryInclusionState> GetAsync(Guid libraryId, Guid itemId, CancellationToken cancellationToken = default);
    Task SetIncludedAsync(LibraryInclusionState expected, bool included, CancellationToken cancellationToken = default);
}
