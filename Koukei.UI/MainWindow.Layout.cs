using System;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private bool _layoutReady;
    private bool _narrowLayout;

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCaptionInset();
        UpdateLayoutMode();
    }

    // Reserve the system caption buttons' width (physical pixels) in layout units.
    private void UpdateCaptionInset()
    {
        if (Root.XamlRoot is not { RasterizationScale: > 0 } root) return;
        CaptionInsetColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / root.RasterizationScale);
    }
    private void LibraryTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => UpdateLayoutMode();
    private void Root_ActualThemeChanged(FrameworkElement sender, object args)
    {
        // The full player owns the caption colours while its controls fade in and out.
        if (_view != ShellView.Video) ApplyCaptionButtonTheme();
    }

    private void ApplyCaptionButtonTheme()
    {
        // High contrast keeps the system caption colours; otherwise follow the app's resolved theme.
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            AppWindow.TitleBar.ButtonForegroundColor = null;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = null;
            AppWindow.TitleBar.ButtonPressedForegroundColor = null;
            AppWindow.TitleBar.ButtonPressedBackgroundColor = null;
            AppWindow.TitleBar.ButtonHoverForegroundColor = null;
            AppWindow.TitleBar.ButtonHoverBackgroundColor = null;
            return;
        }

        TitleBarHelper.ApplySystemThemeToCaptionButtons(this, Root.ActualTheme == ElementTheme.Dark ? ElementTheme.Dark : ElementTheme.Light);
    }

    private void UpdateLayoutMode()
    {
        if (!_layoutReady) return;
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var narrow = Root.ActualWidth < ResponsiveLayout.MediumUpperBound;
        var compact = Root.ActualWidth < ResponsiveLayout.CompactUpperBound;
        // Preserve the active list when a resize turns the side-by-side panels into tabs.
        if (narrow && !_narrowLayout && Root.XamlRoot is { } xamlRoot)
        {
            _narrowLayout = true;
            var focused = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
            if (IsWithin(focused, QueuePanel)) LibraryTabs.SelectedItem = QueueTab;
            else if (IsWithin(focused, RecentPanel)) LibraryTabs.SelectedItem = RecentTab;
        }
        _narrowLayout = narrow;
        LibraryTabs.Visibility = ToVisibility(narrow);
        QueueColumn.Width = narrow ? new GridLength(0) : new GridLength((double)resources["KoukeiShellQueueWidth"]);
        Grid.SetColumn(QueuePanel, narrow ? 0 : 1);
        var queueSelected = LibraryTabs.SelectedItem == QueueTab;
        RecentPanel.Visibility = ToVisibility(!narrow || !queueSelected);
        QueuePanel.Visibility = ToVisibility(!narrow || queueSelected);
        PanelLayout.ColumnSpacing = narrow ? 0 : (double)resources["KoukeiSpace24"];
        RecentHeader.Visibility = QueueHeader.Visibility = ToVisibility(!narrow);
        Dashboard.Padding = (Thickness)resources[compact ? "KoukeiHomePagePaddingCompact" :
            Root.ActualWidth < ResponsiveLayout.ExpandedUpperBound ? "KoukeiHomePagePaddingMedium" : "KoukeiHomePagePadding"];
        NowPlayingLabel.Visibility = ToVisibility(!compact);
        OpenFilesLabel.Visibility = ToVisibility(!compact);
        UpdateHeroVisibility();
        UpdateVideoTileLayout();
    }

    /// <summary>
    /// The hero yields its room on short windows; the header's Open button is the page's
    /// primary action when there is no card. First run keeps only the welcome action.
    /// </summary>
    private void UpdateHeroVisibility()
    {
        if (!_layoutReady) return;
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var tallEnough = Root.ActualHeight <= 0 || Root.ActualHeight >= (double)resources["KoukeiHomeHeroMinimumWindowHeight"];
        var showHero = _heroAvailable && !_welcome && tallEnough;
        var compact = Root.ActualWidth < ResponsiveLayout.CompactUpperBound;
        DashboardHeader.Visibility = ToVisibility(!_welcome);
        Introduction.Visibility = ToVisibility(!compact && !showHero);
        ContinueCard.Visibility = ToVisibility(showHero);
        OpenFilesButton.Style = (Style)resources[showHero ? "KoukeiQuietActionButtonStyle" : "KoukeiPrimaryButtonStyle"];
        if (!showHero) return;
        var height = (double)resources[_narrowLayout ? "KoukeiHomeHeroArtworkHeightCompact" : "KoukeiHomeHeroArtworkHeight"];
        ContinueArtwork.Width = _heroIsAudio ? height :
            (double)resources[_narrowLayout ? "KoukeiHomeHeroArtworkWidthCompact" : "KoukeiHomeHeroArtworkWidth"];
        ContinueArtwork.Height = height;
        ContinueContent.Padding = (Thickness)resources[_narrowLayout ? "KoukeiHomeHeroPaddingCompact" : "KoukeiHomeHeroPadding"];
        ContinueInfo.ColumnSpacing = (double)resources[compact ? "KoukeiSpace12" : "KoukeiSpace16"];
        // Keep the original right-hand target while the visible disc stays 48 DIP.
        ContinueButton.Width = (double)resources[compact ? "KoukeiPrimaryPlaybackTargetSize" : "KoukeiHomePlaybackHitWidth"];
        ContinueTitle.FontFamily = (FontFamily)resources[_heroIsAudio ? "KoukeiHeadingFontFamily" : "KoukeiMediumFontFamily"];
        ContinueTitle.Style = (Style)resources[compact ? "KoukeiSectionTitleTextStyle" :
            _narrowLayout ? "KoukeiPageTitleTextStyle" : "KoukeiDisplayTextStyle"];
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject parent)
    {
        while (element is not null)
        {
            if (ReferenceEquals(element, parent)) return true;
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }
}
