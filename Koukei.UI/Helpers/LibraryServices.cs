using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
namespace Koukei.UI.Helpers;
/// <summary>Finds the explicit library context of the containing workspace.</summary>
internal static class LibraryServices
{
    private static readonly DependencyProperty ProviderProperty = DependencyProperty.RegisterAttached(
        "Provider", typeof(IServiceProvider), typeof(LibraryServices), new PropertyMetadata(null));
    public static void Set(DependencyObject element, IServiceProvider? services) => element.SetValue(ProviderProperty, services);
    public static IServiceProvider Get(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current.GetValue(ProviderProperty) is IServiceProvider services) return services;
        return App.Services;
    }
}
