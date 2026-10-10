using System.Buffers.Binary;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed partial class KoukeiDesignLanguageContractTests
{
    private static readonly XNamespace XamlNamespace =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void App_loads_the_brand_theme_before_shared_control_styles()
    {
        var app = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "App.xaml"));
        var themeIndex = app.IndexOf("Themes/Koukei.Theme.xaml", StringComparison.Ordinal);
        var stylesIndex = app.IndexOf("Resources/ControlStyles.xaml", StringComparison.Ordinal);

        Assert.True(themeIndex >= 0);
        Assert.True(stylesIndex > themeIndex);
    }

    [Fact]
    public void Theme_dictionaries_are_key_compatible_and_high_contrast_gradients_are_solid()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Themes",
            "Koukei.Theme.xaml"));
        var dictionaries = document
            .Descendants()
            .Where(element => element.Name.LocalName == "ResourceDictionary")
            .Where(element => element.Attribute(XamlNamespace + "Key") is not null)
            .ToDictionary(
                element => element.Attribute(XamlNamespace + "Key")!.Value,
                element => element.Elements()
                    .Select(child => child.Attribute(XamlNamespace + "Key")?.Value)
                    .Where(key => key is not null)
                    .Cast<string>()
                    .ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal);

        var expectedThemes = new[] { "Light", "Dark", "HighContrast", "Default" };
        Assert.All(expectedThemes, theme => Assert.True(dictionaries.ContainsKey(theme)));
        Assert.All(expectedThemes.Skip(1), theme =>
            Assert.True(
                dictionaries["Light"].SetEquals(dictionaries[theme]),
                $"{theme} must expose the same theme resources as Light."));
        Assert.DoesNotContain(
            document.Descendants(),
            element => element.Name.LocalName == "StaticResource"
                && element.Ancestors().Any(ancestor =>
                    ancestor.Name.LocalName == "ResourceDictionary"
                    && expectedThemes.Contains(
                        (string?)ancestor.Attribute(XamlNamespace + "Key"),
                        StringComparer.Ordinal)));

        var highContrast = document
            .Descendants()
            .Single(element => element.Name.LocalName == "ResourceDictionary"
                && (string?)element.Attribute(XamlNamespace + "Key") == "HighContrast");
        foreach (var key in new[] { "KoukeiBrandGradientBrush", "KoukeiHorizonGradientBrush" })
        {
            var resource = highContrast.Elements().Single(element =>
                (string?)element.Attribute(XamlNamespace + "Key") == key);
            Assert.Equal("SolidColorBrush", resource.Name.LocalName);
        }
    }

    [Fact]
    public void Primary_button_states_keep_brand_colors_and_do_not_change_geometry()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory, "Resources", "ControlStyles.xaml"));
        var style = document.Descendants().Single(element =>
            (string?)element.Attribute(XamlNamespace + "Key") == "KoukeiPrimaryButtonStyle");
        var states = style.Descendants()
            .Where(element => element.Name.LocalName == "VisualState")
            .ToDictionary(element => (string)element.Attribute(XamlNamespace + "Name")!);

        Assert.Equal(new[] { "Disabled", "Normal", "PointerOver", "Pressed" }, states.Keys.Order());
        foreach (var (name, brush) in new[]
        {
            ("PointerOver", "KoukeiAccentHoverBrush"),
            ("Pressed", "KoukeiAccentPressedBrush")
        })
        {
            var setters = states[name].Descendants()
                .Where(element => element.Name.LocalName == "Setter")
                .ToDictionary(element => (string)element.Attribute("Target")!, element => (string)element.Attribute("Value")!);
            Assert.Equal($"{{ThemeResource {brush}}}", setters["ContentPresenter.Background"]);
            Assert.Equal($"{{ThemeResource {brush}}}", setters["ContentPresenter.BorderBrush"]);
            Assert.Equal("{ThemeResource KoukeiTextOnAccentBrush}", setters["ContentPresenter.Foreground"]);
        }

        Assert.All(states.Values.SelectMany(state => state.Descendants()).Where(element => element.Name.LocalName == "Setter"), setter =>
            Assert.Contains((string?)setter.Attribute("Target"), new[]
            {
                "ContentPresenter.Background", "ContentPresenter.BorderBrush", "ContentPresenter.Foreground"
            }));
        Assert.Contains(style.Elements(), setter =>
            (string?)setter.Attribute("Property") == "UseSystemFocusVisuals" && (string?)setter.Attribute("Value") == "True");
    }

    [Fact]
    public void Canonical_geometry_typography_and_brand_gradients_match_the_contract()
    {
        var theme = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Themes",
            "Koukei.Theme.xaml"));

        Assert.Contains("<CornerRadius x:Key=\"KoukeiRadiusSmall\">6</CornerRadius>", theme, StringComparison.Ordinal);
        Assert.Contains("<CornerRadius x:Key=\"KoukeiRadiusControl\">10</CornerRadius>", theme, StringComparison.Ordinal);
        Assert.Contains("<CornerRadius x:Key=\"KoukeiRadiusCard\">12</CornerRadius>", theme, StringComparison.Ordinal);
        Assert.Contains("<CornerRadius x:Key=\"KoukeiRadiusHero\">18</CornerRadius>", theme, StringComparison.Ordinal);
        Assert.Contains("<Thickness x:Key=\"KoukeiPagePadding\">20,20,20,24</Thickness>", theme, StringComparison.Ordinal);
        Assert.Contains("<Thickness x:Key=\"KoukeiPagePaddingCompact\">20,20,20,24</Thickness>", theme, StringComparison.Ordinal);
        Assert.Contains("<Thickness x:Key=\"KoukeiPagePaddingMedium\">20,20,20,24</Thickness>", theme, StringComparison.Ordinal);
        Assert.Contains("<Thickness x:Key=\"KoukeiPagePaddingWide\">20,20,20,24</Thickness>", theme, StringComparison.Ordinal);
        Assert.Contains("#FF79A7B1", theme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#FF7897BF", theme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#FF9488B2", theme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#FFE5D0AD", theme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#FFD6C2D1", theme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#FF9BAEC9", theme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#FF718CAF", theme, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Grid_track_sizes_only_reference_grid_length_tokens()
    {
        // XAML compilation accepts a mistyped StaticResource; WinUI only rejects it at load time.
        var theme = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Themes", "Koukei.Theme.xaml"));
        var tokenTypes = theme.Root!.Elements()
            .Where(element => element.Attribute(XamlNamespace + "Key") is not null)
            .ToDictionary(element => element.Attribute(XamlNamespace + "Key")!.Value, element => element.Name.LocalName, StringComparer.Ordinal);
        var violations = Directory
            .EnumerateFiles(RepositoryPaths.UiProjectDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                           !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(file => XDocument.Load(file).Descendants()
                .Where(element => element.Name.LocalName is "ColumnDefinition" or "RowDefinition")
                .SelectMany(element => element.Attributes().Where(attribute => attribute.Name.LocalName is "Width" or "Height"))
                .Select(attribute => (file, match: Regex.Match(attribute.Value, @"^\{StaticResource (\w+)\}$")))
                .Where(item => item.match.Success &&
                    tokenTypes.TryGetValue(item.match.Groups[1].Value, out var type) && type != "GridLength")
                .Select(item => $"{Path.GetFileName(item.file)}: {item.match.Groups[1].Value}"))
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Page_xaml_has_no_inline_colors()
    {
        var pagesDirectory = Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages");
        var violations = Directory
            .EnumerateFiles(pagesDirectory, "*.xaml", SearchOption.TopDirectoryOnly)
            .SelectMany(file => File.ReadLines(file)
                .Select((line, index) => (file, line, lineNumber: index + 1)))
            .Where(item => HexColor().IsMatch(item.line) || NamedColor().IsMatch(item.line))
            .Select(item => $"{Path.GetFileName(item.file)}:{item.lineNumber}: {item.line.Trim()}")
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Shared_component_contracts_expose_layered_artwork_state_slots_and_progress_brush()
    {
        var layeredArtwork = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "LayeredArtwork.xaml.cs"));
        var pageStatePresenter = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "PageStatePresenter.xaml.cs"));
        var seekBar = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "PlayerSeekBar.xaml.cs"));

        Assert.All(new[] { "FrontSource", "MiddleSource", "BackSource", "AccessibleName" },
            property => Assert.Contains(property, layeredArtwork, StringComparison.Ordinal));
        Assert.All(new[] { "Illustration", "PrimaryAction", "SecondaryAction", "StateContentMargin" },
            property => Assert.Contains(property, pageStatePresenter, StringComparison.Ordinal));
        Assert.Contains("ProgressBrushProperty", seekBar, StringComparison.Ordinal);
    }

    [Fact]
    public void Standard_content_pages_share_the_responsive_page_header_contract()
    {
        var headerCode = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "KoukeiPageHeader.xaml.cs"));
        Assert.All(
            new[]
            {
                "TitleContentProperty",
                "PrimaryCommandsContentProperty",
                "UtilityCommandsContentProperty",
                "OptionsContentProperty",
                "SupplementalContentProperty",
                "ResponsiveLayout.Resolve(width)",
                "UiBreakpoint.Compact or UiBreakpoint.Medium",
            },
            contract => Assert.Contains(contract, headerCode, StringComparison.Ordinal));

        var standardPages = new[]
        {
            "HomePage.xaml",
            "MediaLibraryPage.xaml",
            "PlaylistsPage.xaml",
            "PlaylistDetailPage.xaml",
            "MediaAttentionPage.xaml",
            "MediaOrganizationPage.xaml",
        };
        Assert.All(standardPages, page =>
        {
            var xaml = File.ReadAllText(Path.Combine(
                RepositoryPaths.UiProjectDirectory,
                "Pages",
                page));
            Assert.Contains("<controls:PageScaffold", xaml, StringComparison.Ordinal);
        });

        foreach (var page in new[]
                 {
                     "MediaLibraryPage.xaml",
                     "PlaylistsPage.xaml",
                     "PlaylistDetailPage.xaml",
                 })
        {
            var xaml = File.ReadAllText(Path.Combine(
                RepositoryPaths.UiProjectDirectory,
                "Pages",
                page));
            Assert.Contains("Style=\"{StaticResource KoukeiSearchBoxStyle}\"", xaml, StringComparison.Ordinal);
            Assert.Contains("Style=\"{StaticResource KoukeiSortButtonStyle}\"", xaml, StringComparison.Ordinal);
        }

        var posterBody = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml"));
        Assert.DoesNotContain("<controls:PageScaffold", posterBody, StringComparison.Ordinal);
        Assert.DoesNotContain("KoukeiSearchBoxStyle", posterBody, StringComparison.Ordinal);
        Assert.DoesNotContain("KoukeiSortButtonStyle", posterBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Page_status_presenters_keep_feedback_and_actions_without_footer_chrome()
    {
        var footerCode = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Controls",
            "PageStatusBar.cs"));
        Assert.All(
            new[]
            {
                "StatusContentProperty",
                "ActionsContentProperty",
                "UseResponsivePaddingProperty",
            },
            contract => Assert.Contains(contract, footerCode, StringComparison.Ordinal));

        var stylesPath = Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Resources",
            "ControlStyles.xaml");
        var styles = File.ReadAllText(stylesPath);
        Assert.Contains("Content=\"{TemplateBinding StatusContent}\"", styles, StringComparison.Ordinal);
        Assert.Contains("Content=\"{TemplateBinding ActionsContent}\"", styles, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"StatusPresenter\"", styles, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ActionsPresenter\"", styles, StringComparison.Ordinal);
        Assert.Contains("UpdateSlotLayout", footerCode, StringComparison.Ordinal);
        Assert.Contains("ResponsiveLayout.CompactUpperBound", footerCode, StringComparison.Ordinal);
        Assert.Contains("Grid.SetRow(_actionsPresenter", footerCode, StringComparison.Ordinal);

        var stylesDocument = XDocument.Load(stylesPath);
        var statusStyle = stylesDocument.Descendants().Single(element =>
            element.Name.LocalName == "Style" &&
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Key" && attribute.Value == "KoukeiPageStatusBarStyle"));
        var statusStyleSetters = statusStyle.Elements()
            .Where(element => element.Name.LocalName == "Setter")
            .ToArray();
        Assert.DoesNotContain(statusStyleSetters, setter =>
            setter.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Property" &&
                attribute.Value is "Background" or "BorderBrush" or "BorderThickness"));
        var statusTemplate = statusStyle.Descendants().Single(element =>
            element.Name.LocalName == "ControlTemplate");
        Assert.Equal("Grid", statusTemplate.Elements().Single().Name.LocalName);
        var statusPresenter = statusTemplate.Descendants().Single(element =>
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name" && attribute.Value == "StatusPresenter"));
        Assert.Equal("0", statusPresenter.Attributes().Single(attribute =>
            attribute.Name.LocalName == "Grid.Column").Value);
        Assert.Equal("Center", statusPresenter.Attributes().Single(attribute =>
            attribute.Name.LocalName == "HorizontalAlignment").Value);
        Assert.Equal("Center", statusPresenter.Attributes().Single(attribute =>
            attribute.Name.LocalName == "HorizontalContentAlignment").Value);

        foreach (var page in new[]
                 {
                     "MediaLibraryPage.xaml",
                     "PlaylistsPage.xaml",
                     "PlaylistDetailPage.xaml",
                     "MediaAttentionPage.xaml",
                     "MediaOrganizationPage.xaml",
                 })
        {
            var pageDocument = XDocument.Load(Path.Combine(
                RepositoryPaths.UiProjectDirectory,
                "Pages",
                page));
            var statusPresenterControl = pageDocument.Descendants().Single(element =>
                element.Name.LocalName == "PageStatusBar");
            Assert.Equal(
                "{StaticResource KoukeiPageStatusBarStyle}",
                statusPresenterControl.Attributes().Single(attribute =>
                    attribute.Name.LocalName == "Style").Value);
            Assert.DoesNotContain(statusPresenterControl.Attributes(), attribute =>
                attribute.Name.LocalName is "Background" or "BorderBrush" or "BorderThickness");
        }

        var posterDocument = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml"));
        Assert.DoesNotContain(posterDocument.Descendants(), element =>
            element.Name.LocalName == "PageStatusBar");
        var posterGrid = posterDocument.Descendants().Single(element =>
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name" && attribute.Value == "PosterGrid"));
        var gridHeader = posterGrid.Elements().Single(element =>
            element.Name.LocalName == "GridView.Header");
        var gridFooter = posterGrid.Elements().Single(element =>
            element.Name.LocalName == "GridView.Footer");
        Assert.Contains(gridHeader.Descendants(), element =>
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name" && attribute.Value == "ErrorInfoBar"));
        Assert.Contains(gridFooter.Descendants(), element =>
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name" && attribute.Value == "LoadMoreButton"));
        Assert.DoesNotContain(posterDocument.Descendants(), element =>
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Name" && attribute.Value is "ContentTopRegion" or "PosterFooter"));

        var categoryHost = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaCategoryPage.xaml"));
        Assert.Contains("MediaLibraryPage", categoryHost, StringComparison.Ordinal);
        Assert.DoesNotContain("PosterMediaLibraryView", categoryHost, StringComparison.Ordinal);
        Assert.DoesNotContain("controls:PageScaffold", categoryHost, StringComparison.Ordinal);
        Assert.DoesNotContain("controls:PageStatusBar", categoryHost, StringComparison.Ordinal);

        var mediaLibrary = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml"));
        Assert.Contains("PosterMediaLibraryView", mediaLibrary, StringComparison.Ordinal);

        var attentionPage = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaAttentionPage.xaml"));
        Assert.Contains("VisualState x:Name=\"CompactAttentionFooter\"", attentionPage, StringComparison.Ordinal);
        Assert.Contains("RetryButton.(Grid.Row)", attentionPage, StringComparison.Ordinal);
    }

    [Fact]
    public void Search_inputs_use_autosuggestbox_and_the_shared_search_style()
    {
        var xamlFiles = Directory.EnumerateFiles(
            RepositoryPaths.UiProjectDirectory,
            "*.xaml",
            SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(RepositoryPaths.UiProjectDirectory, file)
                .Split(Path.DirectorySeparatorChar)
                .Any(segment => segment is "obj" or "bin"));
        var autoSuggestBoxes = new List<string>();
        var unsupportedSearchTextBoxes = new List<string>();

        foreach (var file in xamlFiles)
        {
            var xaml = File.ReadAllText(file);
            autoSuggestBoxes.AddRange(Regex.Matches(
                    xaml,
                    "<AutoSuggestBox\\b[^>]*>",
                    RegexOptions.Singleline)
                .Select(match => $"{Path.GetRelativePath(RepositoryPaths.UiProjectDirectory, file)}: {match.Value}"));
            unsupportedSearchTextBoxes.AddRange(Regex.Matches(
                    xaml,
                    "<TextBox\\b[^>]*(?:x:Name|AutomationProperties\\.AutomationId)=\\\"[^\\\"]*(?:Search|Query)[^\\\"]*\\\"[^>]*>",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline)
                .Select(match => $"{Path.GetRelativePath(RepositoryPaths.UiProjectDirectory, file)}: {match.Value}"));
        }

        Assert.NotEmpty(autoSuggestBoxes);
        Assert.Empty(unsupportedSearchTextBoxes);
        Assert.All(autoSuggestBoxes, declaration =>
            Assert.Contains(
                "Style=\"{StaticResource KoukeiSearchBoxStyle}\"",
                declaration,
                StringComparison.Ordinal));

        var styles = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Resources",
            "ControlStyles.xaml"));
        Assert.Contains("x:Key=\"KoukeiSearchInputTextBoxStyle\"", styles, StringComparison.Ordinal);
        Assert.Contains("BasedOn=\"{StaticResource AutoSuggestBoxTextBoxStyle}\"", styles, StringComparison.Ordinal);
        Assert.Contains("Property=\"TextAlignment\" Value=\"Left\"", styles, StringComparison.Ordinal);
        Assert.Contains("Property=\"HorizontalContentAlignment\" Value=\"Left\"", styles, StringComparison.Ordinal);
        Assert.Contains("Property=\"TextBoxStyle\" Value=\"{StaticResource KoukeiSearchInputTextBoxStyle}\"", styles, StringComparison.Ordinal);
        Assert.Contains("Property=\"CornerRadius\" Value=\"{StaticResource KoukeiRadiusControl}\"", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void Standard_library_pages_fill_the_content_area_with_consistent_card_density()
    {
        var cinematicXaml = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "PosterMediaLibraryView.xaml"));
        Assert.Contains("x:Name=\"RootLayout\"", cinematicXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"ContentRegion\"", cinematicXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PageScaffold.", cinematicXaml, StringComparison.Ordinal);

        var mediaLibraryXaml = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml"));
        Assert.Contains("LayoutProfile=\"Workspace\"", mediaLibraryXaml, StringComparison.Ordinal);
        Assert.Contains("<local:PosterMediaLibraryView", mediaLibraryXaml, StringComparison.Ordinal);
        Assert.Contains("<controls:MediaLibraryViewHost", mediaLibraryXaml, StringComparison.Ordinal);
        Assert.True(
            mediaLibraryXaml.IndexOf("<controls:PageScaffold.Body>", StringComparison.Ordinal) <
            mediaLibraryXaml.IndexOf("<controls:MediaLibraryViewHost", StringComparison.Ordinal));

        var mediaLibrarySource = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));
        Assert.Contains("GridItemPreferredWidth = 220", mediaLibrarySource, StringComparison.Ordinal);
        Assert.Contains("GridItemMaximumWidth = 240", mediaLibrarySource, StringComparison.Ordinal);
        Assert.Contains("GridItemChromeHeight = 36", mediaLibrarySource, StringComparison.Ordinal);
        Assert.Contains("CategoryCardPreferredWidth = 220", mediaLibrarySource, StringComparison.Ordinal);
        Assert.Contains("AdaptiveGridLayout.Calculate", mediaLibrarySource, StringComparison.Ordinal);
        Assert.Contains("MediaLibraryViewKind.Album => _gridCardWidth", mediaLibrarySource, StringComparison.Ordinal);
        Assert.Contains("MediaLibraryViewKind.Bookshelf => _gridCardWidth * 1.5", mediaLibrarySource, StringComparison.Ordinal);
        Assert.Contains("MediaLibraryViewKind.Tile => _gridCardWidth * 9 / 16", mediaLibrarySource, StringComparison.Ordinal);

        var responsiveLayout = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Helpers",
            "ResponsiveLayout.cs"));
        Assert.Contains("GetPagePaddingResourceKey", responsiveLayout, StringComparison.Ordinal);
        Assert.Contains("KoukeiPagePaddingWide", responsiveLayout, StringComparison.Ordinal);
    }

    [Fact]
    public void Package_artwork_has_the_required_dimensions_and_alpha_channel()
    {
        var expected = new Dictionary<string, (int Width, int Height)>(StringComparer.Ordinal)
        {
            ["Square44x44Logo.targetsize-24_altform-unplated.png"] = (24, 24),
            ["LockScreenLogo.scale-200.png"] = (48, 48),
            ["StoreLogo.png"] = (50, 50),
            ["Square44x44Logo.scale-200.png"] = (88, 88),
            ["Square150x150Logo.scale-200.png"] = (300, 300),
            ["Wide310x150Logo.scale-200.png"] = (620, 300),
            ["SplashScreen.scale-200.png"] = (1240, 600),
        };

        foreach (var (name, dimensions) in expected)
        {
            var png = File.ReadAllBytes(Path.Combine(RepositoryPaths.UiProjectDirectory, "Assets", name));
            Assert.True(png.Length > 32, $"{name} is empty or still a placeholder.");
            Assert.Equal(dimensions.Width, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
            Assert.Equal(dimensions.Height, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
            Assert.Equal(6, png[25]); // PNG truecolor with alpha.
        }
    }

    [GeneratedRegex("#[0-9A-Fa-f]{6,8}")]
    private static partial Regex HexColor();

    [GeneratedRegex("(?:Background|Foreground|BorderBrush)=\"(?:White|Black)\"")]
    private static partial Regex NamedColor();
}
