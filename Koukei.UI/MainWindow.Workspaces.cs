using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, NavigationViewItem> _workspaces = [];
    private long _workspaceRefresh;
    private NavigationViewItem? _allPlaylists;
    private void InitializeMediaWorkspaces()
    {
        _allPlaylists = new NavigationViewItem { Content = MediaWorkspaceCatalog.Text("playlists"), Icon = new FontIcon { Glyph = "\uE8F1" }, Tag = "all-playlists" };
        AutomationProperties.SetAutomationId(_allPlaylists, "NavAllPlaylists");
        VideoLibrary.Visibility = Visibility.Collapsed;
        AudioLibrary.Visibility = Visibility.Collapsed;
        foreach (var key in PrimaryMediaCategories.All)
        {
            var item = new NavigationViewItem { Content = MediaWorkspaceCatalog.Text(key), Tag = key,
                Icon = new FontIcon { Glyph = key switch { "music" => "\uE8D6", "film_tv" => "\uE8B2", "radio_podcasts" => "\uE720", "voice_sound" => "\uE767", "sports" => "\uE7C1", "performances" => "\uE716", "learning" => "\uE7BE", _ => "\uE8A9" } } };
            AutomationProperties.SetAutomationId(item, "NavMedia_" + key);
            _workspaces.Add(key, item);
        }
        MediaNavigationPreferences.Changed += MediaNavigationChanged;
        var notifier = App.Services.GetRequiredService<MediaContentChangeNotifier>();
        notifier.Changed += MediaNavigationChanged;
        Closed += (_, _) => { MediaNavigationPreferences.Changed -= MediaNavigationChanged; notifier.Changed -= MediaNavigationChanged; _workspaceRefresh++; };
        _ = RefreshMediaWorkspacesAsync();
    }
    private void MediaNavigationChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() => _ = RefreshMediaWorkspacesAsync());
    private async System.Threading.Tasks.Task RefreshMediaWorkspacesAsync()
    {
        var revision = ++_workspaceRefresh;
        var preferences = MediaNavigationPreferences.Load();
        var counts = new Dictionary<string, int>();
        if (preferences.HideEmpty && App.DataInitializationException is null)
        {
            try
            {
                using var scope = App.Services.CreateScope();
                var bus = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
                foreach (var key in preferences.Order)
                    counts[key] = (await bus.SearchAsync(new MediaLibraryQuery { PrimaryCategory = key, PlayableOnly = true, Take = 1 })).TotalCount;
            }
            catch (Exception error) { App.WriteStartupDiagnostic("Workspace counts failed", error); }
        }
        if (revision != _workspaceRefresh) return;
        foreach (var item in _workspaces.Values) NavigationViewControl.MenuItems.Remove(item);
        NavigationViewControl.MenuItems.Remove(_allPlaylists);
        var index = 1;
        foreach (var key in preferences.Order)
            if (!preferences.Hidden.Contains(key) && (!preferences.HideEmpty || !counts.TryGetValue(key, out var count) || count > 0))
                NavigationViewControl.MenuItems.Insert(index++, _workspaces[key]);
        // Playlists mix every category, so they follow the categories instead of sitting among them.
        NavigationViewControl.MenuItems.Insert(index, _allPlaylists);
        if (RootFrame.Content is MediaCategoryPage { Route.PrimaryCategory: { } current } && !NavigationViewControl.MenuItems.Contains(_workspaces[current]))
            Navigate(typeof(HomePage));
    }
}
