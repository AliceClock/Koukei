using System;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Koukei.UI.Pages;

namespace Koukei.UI.Navigation;

public sealed record PersonDetailNavigationRoute
{
    public PersonDetailNavigationRoute(Guid personId, MediaLibraryNavigationRoute libraryRoute)
    {
        if (personId == Guid.Empty) throw new ArgumentException("A person ID is required.", nameof(personId));
        PersonId = personId;
        LibraryRoute = libraryRoute ?? throw new ArgumentNullException(nameof(libraryRoute));
    }
    public IServiceProvider? Services { get; init; }
    public Guid PersonId { get; }
    public MediaLibraryNavigationRoute LibraryRoute { get; }
    internal MediaCreditsViewState State { get; } = new();
}

public sealed record MediaCreditWorkDestination(Type PageType, object Route);

public sealed record StudioDetailNavigationRoute
{
    public StudioDetailNavigationRoute(Guid studioId, MediaLibraryNavigationRoute libraryRoute)
    {
        if (studioId == Guid.Empty) throw new ArgumentException("A studio ID is required.", nameof(studioId));
        StudioId = studioId; LibraryRoute = libraryRoute ?? throw new ArgumentNullException(nameof(libraryRoute));
    }
    public IServiceProvider? Services { get; init; }
    public Guid StudioId { get; }
    public MediaLibraryNavigationRoute LibraryRoute { get; }
    internal MediaCreditsViewState State { get; } = new();
}

public static class MediaCreditNavigation
{
    public static MediaCreditWorkDestination? Resolve(MediaCreditWork work)
    {
        if (MediaCreditWorkNavigation.Resolve(work) is not { } target) return null;
        var library = new MediaLibraryNavigationRoute(target.Family, target.Category);
        if (work.CollectionKind != MediaCollectionKind.Unknown)
        {
            var collection = new MediaCollectionNavigationRoute(work.Id, library);
            return target.Page == CreditWorkPageKind.Media
                ? new(typeof(MediaDetailPage), new MediaDetailNavigationRoute(work.Id, collection))
                : new(typeof(MediaCollectionDetailPage), collection);
        }
        return target.Page == CreditWorkPageKind.Video
            ? new(typeof(VideoDetailPage), new VideoDetailNavigationRoute(work.Id, null, library))
            : new(typeof(MediaDetailPage), new MediaDetailNavigationRoute(work.Id, library));
    }
}
