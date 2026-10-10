using System;

namespace Koukei.UI.Navigation;

/// <summary>
/// Identifies a persisted album, series, season, or show while retaining the
/// global category that owns the detail page.
/// </summary>
public sealed record MediaCollectionNavigationRoute
{
    public MediaCollectionNavigationRoute(
        Guid collectionId,
        MediaLibraryNavigationRoute libraryRoute)
    {
        if (collectionId == Guid.Empty)
        {
            throw new ArgumentException("A collection id is required.", nameof(collectionId));
        }

        CollectionId = collectionId;
        LibraryRoute = libraryRoute ?? throw new ArgumentNullException(nameof(libraryRoute));
    }

    public Guid CollectionId { get; }

    public MediaLibraryNavigationRoute LibraryRoute { get; }

    public object OwnerRoute => LibraryRoute;

    public MediaCollectionNavigationRoute WithCollection(Guid collectionId) =>
        new(collectionId, LibraryRoute);

    public MediaCollectionAddItemsNavigationRoute AddItems(
        Guid collectionId,
        Guid? seasonId = null) =>
        new(LibraryRoute, collectionId, seasonId);
}

/// <summary>
/// Opens the media tab for selecting members while retaining the collection
/// that should be preselected by the assignment dialog and its navigation owner.
/// </summary>
public sealed record MediaCollectionAddItemsNavigationRoute
{
    public MediaCollectionAddItemsNavigationRoute(
        MediaLibraryNavigationRoute libraryRoute,
        Guid collectionId,
        Guid? seasonId = null)
    {
        LibraryRoute = libraryRoute ?? throw new ArgumentNullException(nameof(libraryRoute));
        if (collectionId == Guid.Empty)
        {
            throw new ArgumentException("A collection id is required.", nameof(collectionId));
        }

        if (seasonId == Guid.Empty)
        {
            throw new ArgumentException("A season id must be non-empty when supplied.", nameof(seasonId));
        }

        CollectionId = collectionId;
        SeasonId = seasonId;
    }

    public MediaLibraryNavigationRoute LibraryRoute { get; }

    public object OwnerRoute => LibraryRoute;

    public Guid CollectionId { get; }

    public Guid? SeasonId { get; }
}
