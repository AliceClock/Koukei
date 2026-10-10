namespace Koukei.Application.Models;

public enum MediaDeletionOperation
{
    LibraryRecords,
    CollectionStructure,
    Playlists,
    CollectionMembership,
    PlaylistMembership,
    ClearPlaylist
}

public sealed record MediaDeletionRequest
{
    public MediaDeletionOperation Operation { get; init; }
    public IReadOnlyList<Guid> Ids { get; init; } = [];
    public Guid? OwnerId { get; init; }
}

public sealed record MediaDeletionPreview
{
    public required string Token { get; init; }
    public int MediaCount { get; init; }
    public int CollectionCount { get; init; }
    public int PlaylistCount { get; init; }
    public int MembershipCount { get; init; }
    public int PreservedMediaCount { get; init; }
    public int FileCount { get; init; }
}

public sealed record MediaDeletionResult(IReadOnlyList<Guid> DeletedMediaIds, int AffectedCount);

public sealed class MediaDeletionChangedException() : InvalidOperationException("Deletion scope changed. Preview and confirm again.");
