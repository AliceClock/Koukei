using System;

namespace Koukei.UI.Navigation;

/// <summary>Opens a playable semantic video, optionally pinned to one physical version.</summary>
public sealed record VideoDetailNavigationRoute
{
    public VideoDetailNavigationRoute(
        Guid itemId,
        Guid? mediaFileId,
        MediaLibraryNavigationRoute libraryRoute,
        Guid? returnItemId = null)
    {
        if (itemId == Guid.Empty || mediaFileId == Guid.Empty || returnItemId == Guid.Empty)
            throw new ArgumentException("Video navigation IDs must be non-empty when supplied.");
        ItemId = itemId;
        MediaFileId = mediaFileId;
        LibraryRoute = libraryRoute ?? throw new ArgumentNullException(nameof(libraryRoute));
        ReturnItemId = returnItemId;
    }

    public Guid ItemId { get; }
    public Guid? MediaFileId { get; }
    public Guid? ReturnItemId { get; }
    public MediaLibraryNavigationRoute LibraryRoute { get; }
    public object OwnerRoute => LibraryRoute;

    public VideoDetailNavigationRoute WithFile(Guid mediaFileId) =>
        new(ItemId, mediaFileId, LibraryRoute, ReturnItemId);
}
