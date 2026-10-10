using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaCategoryOverviewContractTests
{
    [Fact]
    public void Shell_owns_the_media_command_breakpoint_for_navigation_page_and_player()
    {
        var mainWindow = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "MainWindow.xaml"));
        var navigationView = mainWindow.Descendants().Single(element =>
            GetAttribute(element, "Name") == "NavigationViewControl");
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(navigationView, "SizeChanged")));

        var audioPlayerBar = mainWindow.Descendants().Single(element =>
            GetAttribute(element, "Name") == "AudioPlayerBar");
        Assert.Null(GetAttribute(audioPlayerBar, "SizeChanged"));

        var mainWindowSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "MainWindow.xaml.cs"));
        Assert.Contains(
            "CompactModeThresholdWidth = ResponsiveLayout.CompactUpperBound",
            mainWindowSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "ExpandedModeThresholdWidth = ResponsiveLayout.MediumUpperBound",
            mainWindowSource,
            StringComparison.Ordinal);
        Assert.Contains("UpdateShellResponsiveLayout", mainWindowSource, StringComparison.Ordinal);
        Assert.Contains("mediaPage.SetHostResponsiveWidth", mainWindowSource, StringComparison.Ordinal);

        var categorySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml.cs"));
        Assert.Contains("LibraryView.SetHostResponsiveWidth", categorySource, StringComparison.Ordinal);
    }

    [Fact]
    public void Media_library_empty_states_use_family_specific_icons()
    {
        var libraryDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml"));
        var emptyStateIcon = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "EmptyStateIcon");
        Assert.Equal("\uE8B2", GetAttribute(emptyStateIcon, "Glyph"));

        var librarySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));
        Assert.Contains("EmptyStateIcon.Glyph = _libraryKind == MediaLibraryItemKind.Audio", librarySource, StringComparison.Ordinal);
        Assert.Contains("? \"\\uE8D6\"", librarySource, StringComparison.Ordinal);
        Assert.Contains(": \"\\uE8B2\"", librarySource, StringComparison.Ordinal);

        var posterDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml"));
        var illustration = posterDocument.Descendants().Single(element =>
            element.Name.LocalName == "PageStatePresenter.Illustration");
        var posterIcon = Assert.Single(illustration.Elements(), element =>
            element.Name.LocalName == "FontIcon");
        Assert.Equal("\uE8B2", GetAttribute(posterIcon, "Glyph"));
    }

    [Fact]
    public void All_media_pages_share_filter_tabs_and_statistics_while_movie_and_tv_use_the_poster_body()
    {
        var categoryDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml"));
        Assert.Single(categoryDocument.Descendants(), element =>
            element.Name.LocalName == "MediaLibraryPage");
        Assert.DoesNotContain("PosterMediaLibraryView", categoryDocument.ToString(), StringComparison.Ordinal);

        var cinematicDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml"));
        var libraryDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml"));
        var automationIds = new[] { cinematicDocument, libraryDocument }
            .SelectMany(document => document.Descendants())
            .Attributes()
            .Where(attribute => attribute.Name.LocalName.Equals(
                "AutomationProperties.AutomationId",
                StringComparison.Ordinal))
            .Select(attribute => attribute.Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("CinematicMediaLibrary", automationIds);
        Assert.Contains("MediaLibraryFilterButton", automationIds);
        Assert.Contains("CinematicMediaPosterGrid", automationIds);
        Assert.Contains("CinematicFacetFilter", automationIds);
        Assert.Contains("CinematicStylePicker", automationIds);
        Assert.Contains("CinematicTagPickerButton", automationIds);
        Assert.Contains("CinematicTagPicker", automationIds);
        Assert.Contains("CinematicAllView", automationIds);
        Assert.Contains("CinematicFavoritesView", automationIds);
        Assert.Contains("CinematicTagsView", automationIds);
        Assert.Contains("CinematicStylesView", automationIds);

        var cinematicRoot = cinematicDocument.Root!;
        Assert.Equal("{ThemeResource KoukeiCanvasBrush}", GetAttribute(cinematicRoot, "Background"));
        var headerTabs = Assert.Single(libraryDocument.Descendants(), element =>
            element.Name.LocalName == "SelectorBar" &&
            GetAttribute(element, "Name") == "HeaderTabs");
        // The filter tabs are the hidden source of truth behind the 筛选 button.
        Assert.Equal("Collapsed", GetAttribute(headerTabs, "Visibility"));
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(headerTabs, "SelectionChanged")));
        Assert.Equal(
            ["AllTab", "FavoritesTab", "StylesTab", "TagsTab"],
            headerTabs.Elements()
                .Where(element => element.Name.LocalName == "SelectorBarItem")
                .Select(element => GetAttribute(element, "Name")));
        Assert.Equal("全部", ReadLocalizedValue("zh-CN", "Cinematic_AllTab.Text"));
        Assert.Equal("收藏", ReadLocalizedValue("zh-CN", "Cinematic_FavoritesTab.Text"));
        Assert.Equal("标签", ReadLocalizedValue("zh-CN", "Cinematic_TagsTab.Text"));
        Assert.Equal("风格", ReadLocalizedValue("zh-CN", "Cinematic_StylesTab.Text"));
        Assert.Equal("All", ReadLocalizedValue("en-US", "Cinematic_AllTab.Text"));
        Assert.Equal("Favorites", ReadLocalizedValue("en-US", "Cinematic_FavoritesTab.Text"));
        Assert.Equal("Tags", ReadLocalizedValue("en-US", "Cinematic_TagsTab.Text"));
        Assert.Equal("Styles", ReadLocalizedValue("en-US", "Cinematic_StylesTab.Text"));
        var filterButton = Assert.Single(libraryDocument.Descendants(), element =>
            GetAttribute(element, "AutomationProperties.AutomationId") == "MediaLibraryFilterButton");
        Assert.Equal(
            ["CinematicAllView", "CinematicFavoritesView", "CinematicStylesView", "CinematicTagsView"],
            filterButton.Descendants()
                .Where(element => element.Name.LocalName == "RadioMenuFlyoutItem")
                .Select(element => GetAttribute(element, "AutomationProperties.AutomationId")));

        var facetFilterSurface = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "FacetFilterSurface");
        Assert.Equal(
            "StackPanel",
            facetFilterSurface.Parent!.Name.LocalName);
        Assert.Equal("Collapsed", GetAttribute(facetFilterSurface, "Visibility"));
        Assert.Equal("{ThemeResource KoukeiSurfaceSecondaryBrush}", GetAttribute(facetFilterSurface, "Background"));
        Assert.Equal("{ThemeResource KoukeiStrokeBrush}", GetAttribute(facetFilterSurface, "BorderBrush"));
        var stylePicker = facetFilterSurface.Descendants().Single(element =>
            GetAttribute(element, "Name") == "StylePicker");
        Assert.Equal("280", GetAttribute(stylePicker, "Width"));
        Assert.Equal("{x:Bind FacetOptions, Mode=OneWay}", GetAttribute(stylePicker, "ItemsSource"));
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(stylePicker, "SelectionChanged")));
        var tagPickerButton = facetFilterSurface.Descendants().Single(element =>
            GetAttribute(element, "Name") == "TagPickerButton");
        Assert.Equal("280", GetAttribute(tagPickerButton, "Width"));
        var tagPicker = tagPickerButton.Descendants().Single(element =>
            GetAttribute(element, "Name") == "TagPicker");
        Assert.Equal("Multiple", GetAttribute(tagPicker, "SelectionMode"));
        Assert.Equal("True", GetAttribute(tagPicker, "IsMultiSelectCheckBoxEnabled"));
        Assert.Equal("{x:Bind FacetOptions, Mode=OneWay}", GetAttribute(tagPicker, "ItemsSource"));
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(tagPicker, "SelectionChanged")));
        var clearTagsButton = tagPickerButton.Descendants().Single(element =>
            GetAttribute(element, "Name") == "ClearTagsButton");
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(clearTagsButton, "Click")));
        var rootLayout = cinematicDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "RootLayout");
        Assert.Equal("Grid", rootLayout.Name.LocalName);
        Assert.Null(GetAttribute(rootLayout, "RowSpacing"));
        Assert.Null(GetAttribute(rootLayout, "ResponsiveLayoutChanged"));
        Assert.DoesNotContain(cinematicDocument.Descendants(), element =>
            element.Name.LocalName == "PageScaffold");
        var scaffold = Assert.Single(libraryDocument.Descendants(), element =>
            element.Name.LocalName == "PageScaffold");
        Assert.Equal("Horizontal", GetAttribute(scaffold, "BodyPaddingMode"));
        var scaffoldBody = Assert.Single(scaffold.Elements(), element =>
            element.Name.LocalName == "PageScaffold.Body");
        var viewHost = Assert.Single(scaffoldBody.Elements(), element =>
            element.Name.LocalName == "MediaLibraryViewHost");
        Assert.Contains(viewHost.Elements(), element =>
            element.Name.LocalName == "PosterMediaLibraryView" &&
            GetAttribute(element, "Name") == "PosterLibraryView");
        var librarySearchBox = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "SearchBox");
        Assert.Equal("{StaticResource KoukeiSearchBoxStyle}", GetAttribute(librarySearchBox, "Style"));
        Assert.Null(GetAttribute(librarySearchBox, "Width"));
        Assert.DoesNotContain(cinematicDocument.Descendants(), element =>
            element.Name.LocalName == "AutoSuggestBox");
        var sortButton = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "SortButton");
        Assert.Equal("{StaticResource KoukeiSortButtonStyle}", GetAttribute(sortButton, "Style"));
        Assert.DoesNotContain(cinematicDocument.Descendants(), element =>
            GetAttribute(element, "Name") == "PosterFooter");
        var posterGrid = cinematicDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "PosterGrid");
        var gridFooter = posterGrid.Elements().Single(element =>
            element.Name.LocalName == "GridView.Footer");
        var loadMoreButton = gridFooter.Descendants().Single(element =>
            GetAttribute(element, "Name") == "LoadMoreButton");
        Assert.Equal("LoadMoreButton", GetAttribute(loadMoreButton, "Name"));
        Assert.Equal("Center", GetAttribute(loadMoreButton, "HorizontalAlignment"));
        Assert.DoesNotContain(cinematicDocument.Descendants(), element =>
            GetAttribute(element, "Name") == "RangeText");
        var sharedStatusBar = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "FooterStatusBar");
        Assert.Equal(
            "MediaLibraryStatistics",
            GetAttribute(sharedStatusBar, "AutomationProperties.AutomationId"));
        Assert.Equal("StackPanel", sharedStatusBar.Parent?.Name.LocalName);
        Assert.Equal(
            "PageScaffold.SupplementalContent",
            sharedStatusBar.Parent?.Parent?.Name.LocalName);
        Assert.Same(sharedStatusBar, sharedStatusBar.Parent?.Elements().First());
        Assert.DoesNotContain(cinematicDocument.Descendants(), element =>
            GetAttribute(element, "Name") == "ContentTopRegion");
        var gridHeader = posterGrid.Elements().Single(element =>
            element.Name.LocalName == "GridView.Header");
        Assert.Contains(gridHeader.Descendants(), element =>
            GetAttribute(element, "Name") == "ErrorInfoBar");
        var statePresenter = cinematicDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "StatePresenter");
        Assert.Same(rootLayout, statePresenter.Parent);
        Assert.Null(GetAttribute(statePresenter, "Grid.Row"));
        Assert.DoesNotContain(cinematicDocument.Descendants(), element =>
            element.Name.LocalName == "PageStatusBar");
        Assert.DoesNotContain(libraryDocument.Descendants(), element =>
            GetAttribute(element, "Name") is "StatisticsPanel" or "TotalCountText" or "SelectedCountText");
        var standardContentRegion = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "ContentRegion");
        Assert.Null(GetAttribute(standardContentRegion, "Margin"));
        var selectionActionBar = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "SelectionActionBar");
        Assert.Same(standardContentRegion, selectionActionBar.Parent);
        Assert.Equal("0", GetAttribute(selectionActionBar, "Grid.Row"));

        var headerCommandsRow = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "HeaderCommandsRow");
        var headerActions = headerCommandsRow.Descendants().Single(element =>
            GetAttribute(element, "Name") == "PrimaryCommands");
        Assert.Equal(
            ["AddMediaButton", "ManageMediaButton", "RefreshButton", "UnassignedFilesButton"],
            headerActions.Elements().Select(element => GetAttribute(element, "Name")));
        var manageButton = headerActions.Elements().Single(element =>
            GetAttribute(element, "Name") == "ManageMediaButton");
        Assert.Null(GetAttribute(manageButton, "Visibility"));
        var deleteButton = libraryDocument.Descendants().Single(element =>
            GetAttribute(element, "Name") == "DeleteSelectedButton");
        Assert.Same(selectionActionBar, deleteButton.Parent);
        var importButton = headerActions.Elements().Single(element =>
            GetAttribute(element, "Name") == "AddMediaButton");
        Assert.Equal("{StaticResource KoukeiControlTargetSize}", GetAttribute(importButton, "MinWidth"));
        Assert.Contains(importButton.Descendants(), element =>
            GetAttribute(element, "Name") == "AddMediaButtonLabel");
        Assert.Null(GetAttribute(headerActions, "Grid.Column"));

        var searchAndSortActions = headerCommandsRow.Descendants().Single(element =>
            GetAttribute(element, "Name") == "SearchAndSortPanel");
        Assert.Equal("1", GetAttribute(searchAndSortActions, "Grid.Column"));
        Assert.Equal(
            ["SearchFieldHost", "SortButton", "FilterButton"],
            searchAndSortActions.Elements().Where(element => !element.Name.LocalName.Contains('.')).Select(element => GetAttribute(element, "Name")));
        Assert.Equal("SearchFieldHost", GetAttribute(librarySearchBox.Parent!, "Name"));
        Assert.Same(searchAndSortActions, librarySearchBox.Parent!.Parent);

        Assert.Equal("Stretch", GetAttribute(headerCommandsRow, "HorizontalAlignment"));
        Assert.Null(GetAttribute(headerCommandsRow, "MinWidth"));

        var librarySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));
        Assert.Contains("ResponsiveLayout.GetHeaderCommandLayout", librarySource, StringComparison.Ordinal);
        Assert.Contains("AddMediaButtonLabel.Visibility = headerCommands.ShowImportLabel", librarySource, StringComparison.Ordinal);
        Assert.Contains("ConfigurePosterNavigationRoute", librarySource, StringComparison.Ordinal);
        Assert.Contains("PosterLibraryView.SetSearchText", librarySource, StringComparison.Ordinal);
        Assert.Contains("PosterLibraryView.SetSort", librarySource, StringComparison.Ordinal);
        Assert.Contains("PosterLibraryView.SetFilter", librarySource, StringComparison.Ordinal);
        Assert.Contains("OnlyFavorite = _activeFilterTab", librarySource, StringComparison.Ordinal);
        Assert.Contains("TagNames = _tagNames", librarySource, StringComparison.Ordinal);
        Assert.Contains("GetTagFacetsAsync", librarySource, StringComparison.Ordinal);
        Assert.Contains("GetGenreFacetsAsync", librarySource, StringComparison.Ordinal);
        Assert.Contains("TagPicker.SelectedItems", librarySource, StringComparison.Ordinal);
        Assert.Contains("ClearTagsButton_Click", librarySource, StringComparison.Ordinal);
        Assert.Contains("PosterLibraryView.ResultSummaryChanged", librarySource, StringComparison.Ordinal);
        Assert.Contains("SetMediaStatistics", librarySource, StringComparison.Ordinal);
        Assert.Contains("SetMediaStatistics(e.TotalCount)", librarySource, StringComparison.Ordinal);
        Assert.Contains("LibraryPage_CategoryOverviewCount", librarySource, StringComparison.Ordinal);
        Assert.DoesNotContain("Common_PageStatus_Empty", librarySource, StringComparison.Ordinal);
        Assert.DoesNotContain("Common_PageStatus_Summary", librarySource, StringComparison.Ordinal);
        Assert.Contains("\"CinematicMediaSearchBox\"", librarySource, StringComparison.Ordinal);
        Assert.Contains("\"CinematicMediaSortButton\"", librarySource, StringComparison.Ordinal);

        var cinematicSource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml.cs"));
        AssertOverviewHeaderAndFooter(libraryDocument, librarySource, cinematicSource);
        Assert.Contains("ImportRequested", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaImportDialogService", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("SearchBox", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("SortButton", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("GetTagFacetsAsync", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("GetGenreFacetsAsync", cinematicSource, StringComparison.Ordinal);
        Assert.Contains("TagNames = request.TagNames", cinematicSource, StringComparison.Ordinal);
        Assert.Contains("GenreName = request.GenreName", cinematicSource, StringComparison.Ordinal);
        Assert.Contains("ResultSummaryChanged", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("TagPicker.SelectedItems", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("ClearTagsButton_Click", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Common_PageStatus_Empty", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Common_PageStatus_Summary", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Cinematic_CountZero", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Cinematic_CountFormat", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("GenresTab", cinematicSource, StringComparison.Ordinal);
        Assert.DoesNotContain("HeaderCommandsScroller", cinematicDocument.ToString(), StringComparison.Ordinal);
        var posterStatePresenter = cinematicDocument.Descendants().Single(element =>
            element.Name.LocalName == "PageStatePresenter");
        Assert.Equal(
            "{StaticResource KoukeiMediaStateLiftMargin}",
            GetAttribute(posterStatePresenter, "StateContentMargin"));
        foreach (var statePanelName in new[] { "EmptyStatePanel", "NoResultsPanel", "InitialErrorPanel" })
        {
            var statePanel = libraryDocument.Descendants().Single(element =>
                GetAttribute(element, "Name") == statePanelName);
            Assert.Equal("PageStatePresenter", statePanel.Name.LocalName);
            Assert.Equal(
                "{StaticResource KoukeiMediaStateLiftMargin}",
                GetAttribute(statePanel, "StateContentMargin"));
        }
        Assert.DoesNotContain(cinematicDocument.Descendants(), element =>
            GetAttribute(element, "Name") == "ContentRegion");
    }

    [Fact]
    public void Cinematic_poster_cards_expose_favorite_action_and_the_standard_context_menu_contract()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var template = document.Descendants().Single(element =>
            element.Name.LocalName == "DataTemplate" &&
            (string?)element.Attribute(x + "Key") == "PosterCardTemplate");
        var posterShell = template.Descendants().Single(element =>
            GetAttribute(element, "Name") == "PosterShell");
        Assert.Equal("{x:Bind PosterHeight, Mode=OneWay}", GetAttribute(posterShell, "Height"));
        Assert.Equal(
            "{StaticResource KoukeiCardArtworkStyle}",
            GetAttribute(posterShell, "Style"));
        var posterCardLayout = template.Descendants().Single(element =>
            GetAttribute(element, "Name") == "PosterCardLayout");
        Assert.Equal("Grid", posterCardLayout.Name.LocalName);
        var posterInfoRegion = template.Descendants().Single(element =>
            GetAttribute(element, "Name") == "PosterInfoRegion");
        Assert.Null(posterInfoRegion.Attribute("Height"));
        Assert.Equal("{StaticResource KoukeiMediaCardInfoStyle}", GetAttribute(posterInfoRegion, "Style"));
        Assert.Equal("Transparent", GetAttribute(posterInfoRegion, "Background"));
        var title = posterInfoRegion.Elements().Single(element =>
            element.Name.LocalName == "TextBlock" &&
            GetAttribute(element, "Text") == "{x:Bind Name, Mode=OneWay}");
        Assert.Equal("{StaticResource KoukeiMediaCardTitleStyle}", GetAttribute(title, "Style"));
        var year = posterInfoRegion.Elements().Single(element =>
            element.Name.LocalName == "TextBlock" &&
            GetAttribute(element, "Text") == "{x:Bind YearText, Mode=OneWay}");
        Assert.Equal("{StaticResource KoukeiMediaCardCaptionStyle}", GetAttribute(year, "Style"));
        var menu = Assert.Single(template.Descendants(), element =>
            element.Name.LocalName == "MenuFlyout");
        var children = menu.Elements().ToArray();

        var favoriteButton = template.Descendants().Single(element =>
            GetAttribute(element, "Name") == "PosterFavoriteButton");
        Assert.Equal("Right", GetAttribute(favoriteButton, "HorizontalAlignment"));
        Assert.Equal("Top", GetAttribute(favoriteButton, "VerticalAlignment"));
        Assert.Equal("36", GetAttribute(favoriteButton, "Width"));
        Assert.Equal("36", GetAttribute(favoriteButton, "Height"));
        Assert.Equal("36", GetAttribute(favoriteButton, "MinWidth"));
        Assert.Equal("36", GetAttribute(favoriteButton, "MinHeight"));
        Assert.Equal("6", GetAttribute(favoriteButton, "Padding"));
        Assert.Equal("CardFavoriteButton_Click", GetAttribute(favoriteButton, "Click"));
        Assert.Equal(
            "{StaticResource KoukeiOnImageIconButtonStyle}",
            GetAttribute(favoriteButton, "Style"));
        Assert.Equal(
            "{StaticResource KoukeiRadiusControl}",
            GetAttribute(favoriteButton, "CornerRadius"));
        var favoriteIcon = Assert.Single(favoriteButton.Elements(), element =>
            element.Name.LocalName == "FontIcon");
        Assert.Equal("16", GetAttribute(favoriteIcon, "FontSize"));
        Assert.Equal(
            "{x:Bind FavoriteActionText, Mode=OneWay}",
            GetAttribute(favoriteButton, "AutomationProperties.Name"));
        var posterActions = template.Descendants().Single(element =>
            GetAttribute(element, "Name") == "PosterActions");
        Assert.DoesNotContain(posterActions.Descendants(), element =>
            GetAttribute(element, "Click") == "CardFavoriteButton_Click");
        Assert.DoesNotContain(template.Descendants(), element =>
            GetAttribute(element, "Text") == "{x:Bind StatusText, Mode=OneWay}");
        var source = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml.cs"));
        Assert.DoesNotContain("StatusText", source, StringComparison.Ordinal);
        Assert.DoesNotContain("✓", source, StringComparison.Ordinal);

        var styles = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Resources",
            "ControlStyles.xaml"));
        var posterCardStyle = styles.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            (string?)element.Attribute(x + "Key") == "KoukeiLibraryCardStyle");
        Assert.Contains(posterCardStyle.Elements(), element =>
            GetAttribute(element, "Property") == "BorderThickness" &&
            GetAttribute(element, "Value") == "0");
        Assert.Contains(posterCardStyle.Elements(), element =>
            GetAttribute(element, "Property") == "Background" &&
            GetAttribute(element, "Value") == "Transparent");

        Assert.Equal(
            ["MenuFlyoutItem", "MenuFlyoutItem", "MenuFlyoutItem", "MenuFlyoutSeparator", "MenuFlyoutItem", "MenuFlyoutSubItem", "MenuFlyoutSeparator", "MenuFlyoutItem"],
            children.Select(element => element.Name.LocalName));
        Assert.Equal(
            ["CinematicContextPlay", "CinematicContextDetails", "CinematicContextAddToQueue", "CinematicContextFavorite", "CinematicContextMetadata", "CinematicContextDelete"],
            children.Where(element => element.Name.LocalName != "MenuFlyoutSeparator")
                .Select(GetAutomationId));
        Assert.Equal("{x:Bind IsPlayable, Mode=OneWay}", GetAttribute(children[0], "IsEnabled"));
        Assert.All(children.Where(element => element.Name.LocalName == "MenuFlyoutItem"), element =>
        {
            Assert.False(string.IsNullOrWhiteSpace(GetAttribute(element, "Click")));
            Assert.Equal("{x:Bind}", GetAttribute(element, "Tag"));
        });

        var metadataIds = children[5].Elements()
            .Where(element => element.Name.LocalName == "MenuFlyoutItem")
            .Select(GetAutomationId);
        Assert.Equal(
            ["CinematicContextIdentifyMetadata", "CinematicContextUpdateOnlineMetadata", "CinematicContextManagePeople", "CinematicContextEditMetadata", "CinematicContextManageImages"],
            metadataIds);
        var menuUids = menu.DescendantsAndSelf()
            .Select(element => (string?)element.Attribute(x + "Uid"))
            .Where(value => value is not null)
            .Cast<string>()
            .ToArray();
        Assert.Contains("LibraryPage_MenuFlyout_Delete", menuUids);
        Assert.DoesNotContain(menuUids, value => value.Contains("Properties", StringComparison.OrdinalIgnoreCase));

        var deleteItem = children[^1];
        Assert.Equal("CardDeleteMenuFlyoutItem_Click", GetAttribute(deleteItem, "Click"));
        Assert.Equal("{x:Bind}", GetAttribute(deleteItem, "Tag"));
        var deleteIcon = Assert.Single(deleteItem.Descendants(), element =>
            element.Name.LocalName == "FontIcon");
        Assert.Equal("{ThemeResource SystemFillColorCriticalBrush}", GetAttribute(deleteIcon, "Foreground"));

        Assert.Contains("CardDeleteMenuFlyoutItem_Click", source, StringComparison.Ordinal);
        Assert.Contains("GetRequiredService<IMediaLibraryBus>()", source, StringComparison.Ordinal);
        Assert.Contains("GetRequiredService<IMediaCollectionBus>()", source, StringComparison.Ordinal);
        Assert.Contains("MediaDeletionCoordinator.ConfirmAndDeleteAsync", source, StringComparison.Ordinal);
        Assert.Contains("MediaDeletionOperation.CollectionStructure : MediaDeletionOperation.LibraryRecords", source, StringComparison.Ordinal);
        var deletionSource = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Services", "MediaDeletionCoordinator.cs"));
        Assert.Contains("DefaultButton = ContentDialogButton.Close", deletionSource, StringComparison.Ordinal);
    }

    private static void AssertOverviewHeaderAndFooter(XDocument document, string source, string posterSource)
    {
        var automationIds = document.Descendants().Attributes()
            .Where(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId")
            .Select(attribute => attribute.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var id in new[] { "MediaCategoryGrid", "BackToMediaCategories", "LibrarySearchBox", "MediaLibraryEmptyState" })
            Assert.Contains(id, automationIds);
        var root = document.Descendants().Single(element => GetAttribute(element, "Name") == "RootLayout");
        Assert.False(string.IsNullOrWhiteSpace(GetAttribute(root, "ResponsiveLayoutChanged")));
        Assert.Null(GetAttribute(root, "SizeChanged"));
        Assert.Equal("{StaticResource KoukeiSpace4}", GetAttribute(root, "SupplementalContentSpacing"));
        var search = document.Descendants().Single(element => GetAttribute(element, "Name") == "SearchBox");
        Assert.Equal("Right", GetAttribute(search, "HorizontalAlignment"));
        Assert.Equal("{StaticResource KoukeiLibrarySearchMaxWidth}", GetAttribute(search, "MaxWidth"));
        Assert.Contains("ResponsiveLayout.ResolveMediaContent", source, StringComparison.Ordinal);
        Assert.Contains("RootLayout.SetBreakpointOverride", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SetHostResponsiveWidth", posterSource, StringComparison.Ordinal);
        Assert.Contains("PageScaffold.UtilityCommandsContent", document.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("HeaderCommandsScroller", document.ToString(), StringComparison.Ordinal);
        var sharedHeader = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "KoukeiPageHeader.xaml"));
        var scroller = sharedHeader.Descendants().Single(element => GetAttribute(element, "Name") == "UtilityCommandsScroller");
        Assert.Equal("Stretch", GetAttribute(scroller, "HorizontalContentAlignment"));
        Assert.Equal("0", GetAttribute(scroller, "HorizontalAnchorRatio"));
        Assert.Equal("Disabled", GetAttribute(scroller, "HorizontalScrollMode"));
        var footer = document.Descendants().Single(element => GetAttribute(element, "Name") == "FooterStatusBar");
        Assert.Equal("False", GetAttribute(footer, "UseResponsivePadding"));
        Assert.Equal("0", GetAttribute(footer, "Padding"));
        Assert.Equal("{StaticResource KoukeiSpace24}", GetAttribute(footer, "MinHeight"));
    }

    private static string? GetAutomationId(XElement element) =>
        GetAttribute(element, "AutomationProperties.AutomationId");

    private static string ReadLocalizedValue(string culture, string key)
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Strings",
            culture,
            "Resources.resw"));
        return document.Root!
            .Elements("data")
            .Single(element => (string?)element.Attribute("name") == key)
            .Element("value")!
            .Value;
    }

    private static string? GetAttribute(XElement element, string localName) =>
        element.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == localName)?.Value;

}
