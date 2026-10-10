namespace Koukei.Data.Services;

internal sealed record ThumbnailWriteSnapshot(Guid Id, Guid? FileId, bool IsUserSelected, DateTimeOffset? DateModified);
internal sealed record PreparedThumbnailWrite(Guid ItemId, long ExpectedRevision, string DatabaseKey, Guid DatabaseId,
    ThumbnailWriteSnapshot? Thumbnail, PreparedArtworkInventory? Artwork);
