using System;
using System.Collections.Generic;
using System.Linq;
using Koukei.UI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Pages;

public sealed partial class SettingsPage
{
    // Only lightweight navigation state outlives the settings frame.
    internal sealed class NavigationState
    {
        internal string Category = nameof(GeneralPage);
        internal readonly Dictionary<string, double> Offsets = [];
        internal readonly HashSet<string> Expanded = [];
    }

    private readonly NavigationState Location = Shell?.SettingsLocation ?? new();
    private readonly Dictionary<string, NavigationViewItem> _categories = [];
    private StackPanel? _activePage;
    private SubtitleStyleEditor SubtitleEditor => (SubtitleStyleEditor)SubtitleStyleHost.Content;

    private void InitializeNavigation()
    {
        // Only the current category enters the live tree. Removing a category
        // unloads its player subscriptions without discarding its editing state.
        SectionHost.Children.Clear();
        void Add(StackPanel page, string key, string glyph)
        {
            var title = T(key);
            var item = new NavigationViewItem { Content = title, Icon = new FontIcon { Glyph = glyph }, Tag = page };
            AutomationProperties.SetName(item, title);
            AutomationProperties.SetAutomationId(item, "Nav" + page.Name);
            ToolTipService.SetToolTip(item, title);
            _categories.Add(page.Name, item);
            if (page == AboutPage) Categories.FooterMenuItems.Add(item);
            else Categories.MenuItems.Add(item);
            IndexCategory(page, title);
        }
        Add(GeneralPage, "OptionsGeneral/Text", "\uE713");
        Add(PlaybackPage, "PlayerSettings_PlaybackSection/Text", "\uE768");
        Add(VideoPage, "OptionsVideo/Text", "\uE714");
        Add(TracksPage, "SettingsTracks", "\uE7F0");
        Add(MusicPage, "OptionsMusic/Text", "\uE8D6");
        Add(OutputPage, "SettingsOutput", "\uE7F5");
        Add(InputPage, "SettingsInput/Text", "\uE765");
        Add(PrivacyPage, "SettingsStorage", "\uE72E");
        Add(AboutPage, "PlayerSettings_AboutSection/Text", "\uE946");
    }

    private void UpdateNavigationWidth()
    {
        var mode = ActualWidth >= 960 ? NavigationViewPaneDisplayMode.Left :
            ActualWidth >= 640 ? NavigationViewPaneDisplayMode.LeftCompact : NavigationViewPaneDisplayMode.LeftMinimal;
        CategoriesButton.Visibility = mode == NavigationViewPaneDisplayMode.Left ? Visibility.Collapsed : Visibility.Visible;
        if (Categories.PaneDisplayMode == mode) return;
        Categories.PaneDisplayMode = mode;
        Categories.IsPaneOpen = mode == NavigationViewPaneDisplayMode.Left;
    }

    private void Categories_Click(object sender, RoutedEventArgs args) => Categories.IsPaneOpen = !Categories.IsPaneOpen;

    private void Category_Changed(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_lifetime != null && args.SelectedItem is NavigationViewItem { Tag: StackPanel page })
            SelectCategory(page.Name);
    }

    private void RememberCategory()
    {
        if (_activePage == null) return;
        Location.Offsets[_activePage.Name] = SettingsScroll.VerticalOffset;
        foreach (var expander in _expanders.Where(pair => pair.Page == _activePage).Select(pair => pair.Section))
        {
            if (expander.IsExpanded) Location.Expanded.Add(expander.Name);
            else Location.Expanded.Remove(expander.Name);
        }
    }

    private void SelectCategory(string name, bool restoreScroll = true)
    {
        var item = _categories[name];
        var page = (StackPanel)item.Tag;
        if (Categories.PaneDisplayMode != NavigationViewPaneDisplayMode.Left) Categories.IsPaneOpen = false;
        if (_activePage == page) return;
        RememberCategory();
        _activePage = page;
        Location.Category = name;
        Categories.SelectedItem = item;
        SectionHost.Children.Clear();
        if (page == VideoPage && VideoOptionsHost.Content == null)
            VideoOptionsHost.Content = new VideoPlaybackOptionsControl
            {
                ApplyColor = color => RunAsync(() => ApplyOptionsAsync(o => o with { VideoColor = color }), "VideoOptions_ColorFailed")
            };
        if (page == OutputPage) OutputHost.Content ??= new AudioOutputControl();
        if (page == InputPage) ShowShortcutRows();
        if (page == PrivacyPage && _lifetime != null)
        {
            RefreshHistory();
            _ = RefreshCacheAsync(_lifetime.Token);
        }
        foreach (var (owner, section) in _expanders)
            if (owner == page && Location.Expanded.Contains(section.Name)) section.IsExpanded = true;
        SectionHost.Children.Add(page);
        if (restoreScroll)
        {
            SettingsScroll.UpdateLayout();
            SettingsScroll.ChangeView(null, Location.Offsets.GetValueOrDefault(name), null, true);
        }
    }

    private void SubtitleStyle_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (SubtitleStyleHost.Content != null) return;
        var editor = new SubtitleStyleEditor();
        editor.Apply = async display =>
        {
            await SaveOptionAsync(o => o.WithSubtitles(display));
            return _store.Current.DisplayOptions();
        };
        editor.Refresh(_store.Current.DisplayOptions());
        SubtitleStyleHost.Content = editor;
    }
}
