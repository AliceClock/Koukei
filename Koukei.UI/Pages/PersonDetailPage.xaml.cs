using System;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Koukei.UI.Pages;

public sealed partial class PersonDetailPage : Page
{
    public PersonDetailPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Disabled;
    }
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var route = e.Parameter as PersonDetailNavigationRoute ?? throw new ArgumentException("A credit detail route is required.", nameof(e));
        Koukei.UI.Helpers.LibraryServices.Set(this, route.Services);
        View.Activate(route.PersonId, route.State, Frame);
    }
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        View.Deactivate();
        base.OnNavigatedFrom(e);
    }
}
