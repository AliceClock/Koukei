using System;
using Koukei.Application.Models;
using Koukei.UI.Navigation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Koukei.UI.Pages;

public sealed partial class StudioDetailPage : Page
{
    public StudioDetailPage() { InitializeComponent(); NavigationCacheMode = NavigationCacheMode.Disabled; }
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var route = e.Parameter as StudioDetailNavigationRoute ?? throw new ArgumentException("A studio detail route is required.");
        Koukei.UI.Helpers.LibraryServices.Set(this, route.Services);
        View.Activate(new CreditTarget(CreditEntityKind.Studio, route.StudioId), route.State, Frame);
    }
    protected override void OnNavigatedFrom(NavigationEventArgs e) { View.Deactivate(); base.OnNavigatedFrom(e); }
}
