using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI
{
    public sealed partial class MainWindow
    {
        internal async Task VerifySettingsNavigationAsync()
        {
            await UntilAsync(() => Root.ActualWidth > 0, "root ready");
            await SetTestSizeAsync(1280, 800);
            ShowSettings();
            await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings loaded");
            var page = (Pages.SettingsPage)SettingsFrame.Content;
            await page.CheckNavigationAsync(this);
            ReturnFromSettings();
            await Task.Delay(250);
            ShowSettings();
            await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings reopened");
            await ((Pages.SettingsPage)SettingsFrame.Content).CheckRestoredAsync();
            ReturnFromSettings();
            Check(_view == ShellView.Home, "return targets home");
        }
    }
}

namespace Koukei.UI.Pages
{
    public sealed partial class SettingsPage
    {
        internal async Task VisitAsync(string name)
        {
            Categories.SelectedItem = _categories[name];
            await UntilAsync(() => _activePage?.Name == name && _activePage.IsLoaded && _activePage.ActualWidth > 0,
                "visit " + name);
            await Task.Delay(170);
        }

        internal async Task CheckNavigationAsync(MainWindow host)
        {
            await VisitAsync(nameof(GeneralPage));
            Check(_categories.Count == 9 && OutputHost.Content == null && SubtitleStyleHost.Content == null &&
                _shortcutRows.Count == 0, "nine categories and deferred editors");
            Check(AutomationProperties.GetName(PrefRestoreQueue).Length > 0 &&
                PrefLanguage.ActualWidth > 0, "custom row exposes editor name and language selection");
            await host.CaptureShellAsync("general");
            foreach (var category in _categories.Keys)
            {
                await VisitAsync(category);
                Check(SectionHost.Children.Count == 1 && _activePage!.Name == category &&
                    SettingsScroll.ScrollableWidth < 1, category + " has one active panel");
                if (category == nameof(VideoPage) || category == nameof(OutputPage))
                    await host.CaptureShellAsync(category);
            }
            Suggest("Koukei-No-Such-Setting");
            Check(_matches.Length == 0 && SettingsSearch.Items.Count == 1, "no-result search feedback");
            Suggest(T("OptUpscale/Header").ToLowerInvariant());
            Check(_matches.Length > 0 && _matches[0].Section == RenderAdvancedSection, "localized search ranks option first");
            Reveal(_matches[0]);
            await UntilAsync(() => _activePage == VideoPage && PrefUpscale.IsLoaded && PrefUpscale.ActualWidth > 0,
                "search reveals nested setting");
            await Task.Delay(440);
            Check(PrefUpscale.FocusState == FocusState.Keyboard, "search focuses advanced renderer");
            await host.CaptureShellAsync("search-result");
            Suggest(T("SubFonts/Header"));
            Reveal(_matches.First(hit => hit.Child == "Fonts"));
            Suggest("");
            await UntilAsync(() => SubtitleStyleSection.IsExpanded && SubtitleStyleHost.Content is FrameworkElement { IsLoaded: true },
                "search opens deferred subtitle style");
            await Task.Delay(420);
            var fonts = (FrameworkElement)SubtitleEditor.FindName("Fonts");
            var top = fonts.TransformToVisual(SettingsScroll).TransformPoint(new Windows.Foundation.Point()).Y;
            await host.CaptureShellAsync("search-font");
            Check(top >= 0 && top + fonts.ActualHeight <= SettingsScroll.ActualHeight,
                $"search reveals font input in viewport (Y {top}, scroll {SettingsScroll.VerticalOffset}/{SettingsScroll.ScrollableHeight})");
            await VisitAsync(nameof(GeneralPage));
            foreach (var (width, height) in new[] { (1920,1080), (1280,620), (760,620), (480,520) })
            {
                await host.SetTestSizeAsync(width, height);
                var mode = width >= 960 ? NavigationViewPaneDisplayMode.Left :
                    width >= 640 ? NavigationViewPaneDisplayMode.LeftCompact : NavigationViewPaneDisplayMode.LeftMinimal;
                Check(Categories.PaneDisplayMode == mode && SettingsScroll.ScrollableWidth < 1 &&
                    PrefLanguage.ActualWidth > 0 && SectionHost.ActualWidth <= 880, $"navigation fits {width} x {height}");
                await host.CaptureShellAsync("general-" + width);
            }
            Categories_Click(CategoriesButton, null!);
            await Task.Delay(420);
            Check(Categories.IsPaneOpen, "narrow navigation opens");
            await host.CaptureShellAsync("narrow-pane");
            await VisitAsync(nameof(PrivacyPage));
            Check(!Categories.IsPaneOpen, "narrow navigation closes after selection");
            await VisitAsync(nameof(VideoPage));
            Check(RenderAdvancedSection.IsExpanded, "advanced group stays expanded");
            await VisitAsync(nameof(TracksPage));
            Check(SubtitleStyleSection.IsExpanded, "subtitle style stays expanded");
            SubtitleStyleSection.IsExpanded = false;
            await VisitAsync(nameof(GeneralPage));
            Reveal(_index.Single(hit => hit.Child == "Fonts"));
            await Task.Delay(520);
            top = fonts.TransformToVisual(SettingsScroll).TransformPoint(new Windows.Foundation.Point()).Y;
            await host.CaptureShellAsync("subtitle-narrow");
            Check(top >= 0 && top + fonts.ActualHeight <= SettingsScroll.ActualHeight,
                $"narrow font result visible (Y {top}, scroll {SettingsScroll.VerticalOffset}/{SettingsScroll.ScrollableHeight})");
            var policy = (ComboBox)SubtitleEditor.FindName("AssPolicy");
            Check(policy.Focus(FocusState.Keyboard) && SettingsScroll.BringIntoViewOnFocusChange,
                "native keyboard scrolling resumes after a search");
            await UntilAsync(() => policy.TransformToVisual(SettingsScroll).TransformPoint(new Windows.Foundation.Point()).Y
                + policy.ActualHeight <= SettingsScroll.ActualHeight + 1, "subsequent focus scrolls into view");
            await CheckLyricReadingSettingsAsync(host);
            await CheckDesktopLyricsSettingsAsync(host);
            await VisitAsync(nameof(InputPage));
            SettingsScroll.ChangeView(null, 180, null, true);
            await UntilAsync(() => SettingsScroll.VerticalOffset > 160, "input scrolls");
            await VisitAsync(nameof(GeneralPage));
            await VisitAsync(nameof(InputPage));
            await CheckRestoredAsync();
        }

        private async Task CheckLyricReadingSettingsAsync(MainWindow host)
        {
            Suggest(T("OptLyricSpacing/Header"));
            Check(_matches.Length > 0 && _matches[0].Section == LyricsReadingSection,
                "localized settings search indexes nested lyric controls");
            Reveal(_matches[0]);
            Suggest("");
            await UntilAsync(() => _activePage == MusicPage && LyricsReadingSection.IsExpanded &&
                PrefLyricSpacing.FocusState == FocusState.Keyboard, "search opens lyric reading settings and focuses spacing");
            await Task.Delay(420);
            var top = PrefLyricSpacing.TransformToVisual(SettingsScroll).TransformPoint(new Windows.Foundation.Point()).Y;
            Check(top >= 0 && top + PrefLyricSpacing.ActualHeight <= SettingsScroll.ActualHeight + 1 &&
                SettingsScroll.ScrollableWidth < 1 && AutomationProperties.GetName(PrefLyricSpacing) == T("OptLyricSpacing/Header"),
                "narrow lyric controls fit the viewport and have an accessible name");
            await host.CaptureShellAsync("settings-lyric-reading");
            PrefLyricSpacing.SelectedIndex = 3;
            await UntilAsync(() => _store.Current.LyricSpacing == 12, "extra spacing saved");
            PrefHighlightLyricWords.IsOn = false;
            await UntilAsync(() => !_store.Current.HighlightLyricWords, "word highlighting disabled");
            Check(PrefSmoothLyricScrolling.IsOn &&
                AutomationProperties.GetName(PrefSmoothLyricScrolling) == T("OptSmoothLyricScrolling/Header"),
                "smooth scrolling defaults on and has a localized name");
            PrefSmoothLyricScrolling.IsOn = false;
            await UntilAsync(() => !_store.Current.SmoothLyricScrolling, "smooth lyric scrolling disabled");
            await ResetGroupAsync("Music");
            Check(PrefLyricSpacing.SelectedIndex == 0 && PrefHighlightLyricWords.IsOn &&
                PrefSmoothLyricScrolling.IsOn && _store.Current.SmoothLyricScrolling &&
                _store.Current.LyricSpacing == 0 && _store.Current.HighlightLyricWords,
                "music reset restores lyric reading options and controls");
        }

        private async Task CheckDesktopLyricsSettingsAsync(MainWindow host)
        {
            Check(!PrefDesktopLyrics.IsOn && !DesktopLyricsSection.IsExpanded && PrefDesktopLyricsFont.ItemsSource == null,
                "desktop lyrics start off with a deferred font list");
            Suggest(T("OptDesktopLyricsLocked/Header"));
            Check(_matches.Length > 0 && _matches[0].Section == DesktopLyricsSection,
                "localized search locates the desktop lyrics lock setting");
            Reveal(_matches[0]);
            Suggest("");
            await UntilAsync(() => DesktopLyricsSection.IsExpanded && PrefDesktopLyricsLocked.FocusState == FocusState.Keyboard &&
                PrefDesktopLyricsFont.SelectedItem is string, "desktop lyric controls loaded on demand");
            await Task.Delay(420);
            Check(AutomationProperties.GetHelpText(PrefDesktopLyricsLocked) == T("OptDesktopLyricsLocked/Description") &&
                AutomationProperties.GetName(PrefDesktopLyricsFont) == T("OptDesktopLyricsFont/Header") &&
                SettingsScroll.ScrollableWidth < 1, "desktop lyrics controls fit and explain how to unlock");
            await host.CaptureShellAsync("settings-desktop-lyrics");
            PrefDesktopLyrics.IsOn = true;
            await UntilAsync(() => _store.Current.DesktopLyrics.Enabled, "desktop lyrics enabled");
            PrefDesktopLyricsMode.SelectedIndex = 2;
            await UntilAsync(() => _store.Current.DesktopLyrics.Mode == 2, "bilingual desktop mode saved");
            PrefDesktopLyricsFontSize.Value = 48;
            await UntilAsync(() => _store.Current.DesktopLyrics.FontSize == 48, "desktop font size saved");
            PrefDesktopLyricsWidth.Value = 960;
            await UntilAsync(() => _store.Current.DesktopLyrics.Width == 960, "desktop lyric width saved");
            await _store.UpdateAsync(o => o with { DesktopLyrics = o.DesktopLyrics with { Locked = true, Color = "#FFE080" } });
            await UntilAsync(() => PrefDesktopLyricsLocked.IsOn && DesktopLyricsColorText.Text == "#FFE080",
                "external changes reach visible desktop settings");
            PrefDesktopLyricsLocked.IsOn = false;
            await UntilAsync(() => !_store.Current.DesktopLyrics.Locked, "unlock desktop lyrics from settings");
            await _store.UpdateAsync(o => o with { LyricSpacing = 4 });
            await ResetGroupAsync("DesktopLyrics");
            Check(!_store.Current.DesktopLyrics.Enabled && PrefDesktopLyricsFontSize.Value == 32 &&
                PrefDesktopLyricsWidth.Value == 840 && PrefDesktopLyricsMode.SelectedIndex == 1 &&
                DesktopLyricsColorText.Text == "#FFFFFF" && _store.Current.LyricSpacing == 4,
                "desktop lyrics reset leaves page lyrics untouched");
            await ResetGroupAsync("Music");
        }

        internal async Task CheckRestoredAsync()
        {
            await UntilAsync(() => _activePage == InputPage && SettingsScroll.VerticalOffset > 160,
                "selected category and position restored");
            Check(Math.Abs(SettingsScroll.VerticalOffset - 180) < 2, "input scroll offset restored within 2 DIP");
        }
    }
}
