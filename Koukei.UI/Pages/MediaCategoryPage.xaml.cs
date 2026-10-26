using System;
using Koukei.Application.Models;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace Koukei.UI.Pages;

public sealed partial class MediaCategoryPage : Page, IShellPageBarProvider
{
    public MediaCategoryPage()
    {
        InitializeComponent();
        LibraryView.StructureCreated += LibraryView_StructureCreated;
        LibraryView.ItemDetailsRequested += LibraryView_ItemDetailsRequested;
        LibraryView.PosterDetailsRequested += LibraryView_PosterDetailsRequested;
        NavigationCacheMode = NavigationCacheMode.Disabled;
    }

    public MediaLibraryNavigationRoute? Route { get; private set; }

    public object? OwnerRoute => Route;

    /// <summary>Category tabs and page commands, shown by the shell above the content card.</summary>
    public FrameworkElement? ShellPageBar { get; private set; }

    internal void SetHostResponsiveWidth(double availableWidth) =>
        LibraryView.SetHostResponsiveWidth(availableWidth);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var addItemsRoute = e.Parameter as MediaCollectionAddItemsNavigationRoute;
        var route = e.Parameter as MediaLibraryNavigationRoute ?? addItemsRoute?.LibraryRoute;
        if (route is null)
        {
            throw new ArgumentException(
                "A category navigation route is required.",
                nameof(e));
        }

        Route = route;
        if (route.PrimaryCategory is not null)
        {
            var bar = new MediaWorkspaceBar(route);
            bar.RouteRequested += (_, target) => Frame.Navigate(typeof(MediaCategoryPage), target);
            bar.AddRequested += (_, _) => LibraryView.RequestImport();
            bar.ManageRequested += (_, _) => MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute() { PrimaryCategory = route.PrimaryCategory, ContentForm = TabContentForm(route) });
            bar.AttentionRequested += (_, _) => MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute() { PrimaryCategory = route.PrimaryCategory, OnlyAttention = true });
            ShellPageBar = bar;
            LibraryView.UseShellBar();
        }
        else if (addItemsRoute is null && route.Category is { } category)
        {
            var bar = new LibraryFamilyBar(route.Family);
            bar.Select(category);
            bar.TabRequested += (_, target) => FamilyTabs.Open(Frame, route.Family, target);
            bar.AddRequested += (_, _) => LibraryView.RequestImport();
            bar.ManageRequested += (_, _) => LibraryView.RequestManage();
            bar.AttentionRequested += (_, _) => MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(route.Family) { OnlyAttention = true });
            ShellPageBar = bar;
            LibraryView.UseShellBar();
        }

        LibraryView.ConfigureCategoryNavigationRoute(
            route,
            allowPosterView: addItemsRoute is null);

        LibraryView.ConfigurePreferredCollectionTarget(
            addItemsRoute?.CollectionId,
            addItemsRoute?.SeasonId);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        LibraryView.Deactivate();
        base.OnNavigatedFrom(e);
    }

    private void LibraryView_StructureCreated(
        object? sender,
        MediaStructureCreatedEventArgs e)
    {
        if (OwnerRoute is null)
        {
            return;
        }

        NavigateToCollection(CreateCollectionNavigationRoute(e.StructureId), e.Kind);
    }

    private void NavigateToCollection(
        MediaCollectionNavigationRoute collectionRoute,
        MediaCollectionKind kind)
    {
        if (kind is MediaCollectionKind.MovieSeries or
            MediaCollectionKind.TvSeries or
            MediaCollectionKind.TvSeason)
        {
            Frame.Navigate(
                typeof(MediaDetailPage),
                new MediaDetailNavigationRoute(
                    collectionRoute.CollectionId,
                    collectionRoute));
            return;
        }

        Frame.Navigate(typeof(MediaCollectionDetailPage), collectionRoute);
    }

    private void LibraryView_ItemDetailsRequested(
        object? sender,
        MediaItemDetailsRequestedEventArgs e)
    {
        if (Route is null)
        {
            return;
        }

        if (e.Category is MediaLibraryCategory.TvEpisode or
            MediaLibraryCategory.OtherVideo or
            MediaLibraryCategory.VideoRecording)
        {
            Frame.Navigate(
                typeof(VideoDetailPage),
                new VideoDetailNavigationRoute(e.ItemId, null, Route));
        }
        else
        {
            Frame.Navigate(
                typeof(MediaDetailPage),
                new MediaDetailNavigationRoute(e.ItemId, Route));
        }
    }

    private void LibraryView_PosterDetailsRequested(
        object? sender,
        PosterMediaDetailsRequestedEventArgs e)
    {
        if (e.DetailKind == MediaDetailKind.MusicAlbum || e.IsCollection && e.DetailKind == MediaDetailKind.Unknown)
        {
            Frame.Navigate(typeof(MediaCollectionDetailPage), CreateCollectionNavigationRoute(e.Id));
            return;
        }

        if (e.DetailKind is MediaDetailKind.MovieSeries or MediaDetailKind.TvSeries)
        {
            var collectionRoute = CreateCollectionNavigationRoute(e.Id);
            Frame.Navigate(
                typeof(MediaDetailPage),
                new MediaDetailNavigationRoute(e.Id, collectionRoute));
            return;
        }

        if (e.DetailKind is MediaDetailKind.TvEpisode or MediaDetailKind.Video)
        {
            if (Route is not null)
            {
                Frame.Navigate(
                    typeof(VideoDetailPage),
                    new VideoDetailNavigationRoute(e.Id, null, Route));
            }
        }
        else if (Route is not null)
        {
            Frame.Navigate(
                typeof(MediaDetailPage),
                new MediaDetailNavigationRoute(e.Id, Route));
        }
    }

    /// <summary>Media management filters by one content form; tabs that span none ("Other") open the whole category.</summary>
    private static string? TabContentForm(MediaLibraryNavigationRoute route) =>
        route.Tab is null ? null : MediaCategoryTabs.Resolve(route.PrimaryCategory!, route.Tab).ContentForms is [var form] ? form : null;

    private MediaCollectionNavigationRoute CreateCollectionNavigationRoute(
        Guid collectionId)
    {
        return new MediaCollectionNavigationRoute(
            collectionId,
            Route ?? throw new InvalidOperationException(
                "The category route is unavailable."));
    }
}
