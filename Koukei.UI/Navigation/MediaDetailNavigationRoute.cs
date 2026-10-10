using System;

namespace Koukei.UI.Navigation;

/// <summary>
/// Opens a cinematic media detail while retaining the media library that owns
/// the navigation selection. Collection routes also provide the existing
/// management surface for a series or season.
/// </summary>
public sealed record MediaDetailNavigationRoute
{
    public MediaDetailNavigationRoute(Guid itemId, MediaLibraryNavigationRoute libraryRoute)
    {
        ValidateItemId(itemId);
        ItemId = itemId;
        LibraryRoute = libraryRoute ?? throw new ArgumentNullException(nameof(libraryRoute));
    }

    public MediaDetailNavigationRoute(
        Guid itemId,
        MediaCollectionNavigationRoute collectionRoute)
    {
        ValidateItemId(itemId);
        ItemId = itemId;
        CollectionRoute = collectionRoute ?? throw new ArgumentNullException(nameof(collectionRoute));
        LibraryRoute = collectionRoute.LibraryRoute;
    }

    public Guid ItemId { get; }

    public MediaLibraryNavigationRoute LibraryRoute { get; }

    public MediaCollectionNavigationRoute? CollectionRoute { get; }

    public object OwnerRoute => LibraryRoute;

    public MediaDetailNavigationRoute WithItem(Guid itemId) => new(itemId, LibraryRoute);

    private static void ValidateItemId(Guid itemId)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("A media item id is required.", nameof(itemId));
        }
    }
}
