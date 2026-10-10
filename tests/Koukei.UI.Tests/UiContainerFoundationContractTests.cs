using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class UiContainerFoundationContractTests
{
    [Fact]
    public void Page_scaffold_exposes_the_canonical_slots_without_implicit_scrolling()
    {
        var controls = Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls");
        var xaml = File.ReadAllText(Path.Combine(controls, "PageScaffold.xaml"));
        var code = File.ReadAllText(Path.Combine(controls, "PageScaffold.xaml.cs"));

        foreach (var slot in new[]
                 {
                     "TitleContent", "PrimaryCommandsContent", "UtilityCommandsContent",
                     "OptionsContent", "SupplementalContent", "NoticeContent", "Body",
                     "StatusContent", "FooterActionsContent", "FooterContent", "OverlayContent"
                 })
        {
            Assert.Contains($"{slot}Property", code, StringComparison.Ordinal);
        }

        Assert.Contains("PageLayoutProfile", code, StringComparison.Ordinal);
        Assert.Contains("PageBodyPaddingMode", code, StringComparison.Ordinal);
        Assert.Contains("PageBodyPaddingMode.Horizontal", code, StringComparison.Ordinal);
        Assert.Contains("new Thickness(pagePadding.Left, 0, pagePadding.Right, 0)", code, StringComparison.Ordinal);
        Assert.Contains("SupplementalContentSpacingProperty", code, StringComparison.Ordinal);
        Assert.Contains("BreakpointProperty", code, StringComparison.Ordinal);
        Assert.Contains("ResponsiveLayoutChanged", code, StringComparison.Ordinal);
        Assert.Contains("PageLayoutProfile.Workspace", code, StringComparison.Ordinal);
        Assert.Contains("Header.SetPaddingOverride", code, StringComparison.Ordinal);
        Assert.Contains("hostBreakpoint < breakpoint", code, StringComparison.Ordinal);
        Assert.DoesNotContain("TitleProperty", code, StringComparison.Ordinal);
        Assert.DoesNotContain("ContentMaxWidthProperty", code, StringComparison.Ordinal);
        Assert.DoesNotContain("PagePaddingProperty", code, StringComparison.Ordinal);
        Assert.DoesNotContain("<ScrollViewer", xaml, StringComparison.Ordinal);
        Assert.Contains("Grid.RowSpan=\"4\"", xaml, StringComparison.Ordinal);
        Assert.Contains("VerticalContentAlignment=\"Stretch\"", xaml, StringComparison.Ordinal);

        var document = XDocument.Parse(xaml);
        var scaffoldGrid = document.Descendants().Single(element =>
            element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "LayoutRoot"));
        var rows = scaffoldGrid.Descendants().First(element => element.Name.LocalName == "Grid.RowDefinitions").Elements().ToArray();
        Assert.Equal(new[] { "Auto", "Auto", "*", "Auto" }, rows.Select(row => row.Attribute("Height")?.Value));

        var footer = document.Descendants().Single(element =>
            element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "DefaultFooter"));
        Assert.Same(scaffoldGrid, footer.Parent);
    }

    [Fact]
    public void Layout_profiles_and_responsive_padding_are_theme_backed()
    {
        var theme = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Themes", "Koukei.Theme.xaml"));
        foreach (var contract in new[]
                 {
                     "KoukeiPageContentMaxWidth\">1600", "KoukeiReadingContentMaxWidth\">840",
                     "KoukeiDetailContentMaxWidth\">1280", "KoukeiStateContentMaxWidth\">520",
                     "KoukeiDialogCompactMaxWidth\">620", "KoukeiDialogStandardMaxWidth\">840",
                     "KoukeiDialogWideMaxWidth\">960", "KoukeiPagePaddingCompact",
                     "KoukeiPagePaddingMedium", "KoukeiPagePaddingWide",
                     "KoukeiWorkspaceStatusBarPadding",
                     "KoukeiPageBodyStartMargin", "KoukeiMediaStateLiftMargin"
                 })
        {
            Assert.Contains(contract, theme, StringComparison.Ordinal);
        }

        var responsive = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Helpers", "ResponsiveLayout.cs"));
        Assert.Contains("CompactUpperBound = 640", responsive, StringComparison.Ordinal);
        Assert.Contains("MediaContentCompactUpperBound = 480", responsive, StringComparison.Ordinal);
        Assert.Contains("MediumUpperBound = 960", responsive, StringComparison.Ordinal);
        Assert.Contains("ExpandedUpperBound = 1280", responsive, StringComparison.Ordinal);
        Assert.Contains("MainWindowMinimumWidth = MediaContentCompactUpperBound", responsive, StringComparison.Ordinal);
        Assert.Contains("MainWindowMinimumHeight = 520", responsive, StringComparison.Ordinal);
        Assert.Contains("GetHeaderCommandLayout", responsive, StringComparison.Ordinal);
        Assert.Contains("ResolveMediaContent", responsive, StringComparison.Ordinal);
        Assert.Contains("breakpoint == UiBreakpoint.Compact", responsive, StringComparison.Ordinal);
        Assert.Contains("SearchWidth: 180, ShowSortLabel: false, ShowImportLabel: false", responsive, StringComparison.Ordinal);
        Assert.Contains("SearchWidth: 280, ShowSortLabel: true, ShowImportLabel: true", responsive, StringComparison.Ordinal);
        Assert.Contains("GetPagePaddingResourceKey", responsive, StringComparison.Ordinal);
        Assert.DoesNotContain("new Thickness(16)", responsive, StringComparison.Ordinal);
        Assert.DoesNotContain("new Thickness(24)", responsive, StringComparison.Ordinal);
        Assert.DoesNotContain("new Thickness(32)", responsive, StringComparison.Ordinal);

        var header = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "KoukeiPageHeader.xaml.cs"));
        var headerXaml = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "KoukeiPageHeader.xaml"));
        Assert.Contains("_breakpointOverride ?? ResponsiveLayout.Resolve(width)", header, StringComparison.Ordinal);
        Assert.Contains("SetPaddingOverride", header, StringComparison.Ordinal);
        Assert.Contains("SupplementalContentSpacingProperty", header, StringComparison.Ordinal);
        Assert.Contains("Padding=\"{Binding Padding, ElementName=HeaderRoot}\"", headerXaml, StringComparison.Ordinal);

        var mainWindow = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "MainWindow.xaml.cs"));
        Assert.Contains("ApplyMinimumWindowSize", mainWindow, StringComparison.Ordinal);
        Assert.Contains("MainRoot.XamlRoot?.RasterizationScale", mainWindow, StringComparison.Ordinal);
        Assert.Contains("AppWindow.ClientSize", mainWindow, StringComparison.Ordinal);
        Assert.Contains("WindowPresenter.PreferredMinimumWidth", mainWindow, StringComparison.Ordinal);
        Assert.Contains("WindowPresenter.PreferredMinimumHeight", mainWindow, StringComparison.Ordinal);

        var statusBar = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "PageStatusBar.cs"));
        var styles = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Resources", "ControlStyles.xaml"));
        Assert.Contains("ContentMaxWidthProperty", statusBar, StringComparison.Ordinal);
        Assert.Contains("StackActionsOnCompactProperty", statusBar, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.GetAutomationId(this)", statusBar, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetAutomationId(_statusText", statusBar, StringComparison.Ordinal);
        Assert.Contains("MaxWidth=\"{TemplateBinding ContentMaxWidth}\"", styles, StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_toolbar_section_dialog_and_media_card_controls_are_present()
    {
        var controls = Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls");
        var toolbar = File.ReadAllText(Path.Combine(controls, "KoukeiPageToolbar.xaml.cs"));
        var section = File.ReadAllText(Path.Combine(controls, "KoukeiSectionHeader.xaml.cs"));
        var dialog = File.ReadAllText(Path.Combine(controls, "KoukeiDialogScaffold.xaml.cs"));
        var mediaCard = File.ReadAllText(Path.Combine(controls, "KoukeiMediaCard.xaml.cs"));
        var mediaCardXaml = File.ReadAllText(Path.Combine(controls, "KoukeiMediaCard.xaml"));

        Assert.All(new[] { "SearchContent", "FilterContent", "SortContent", "TrailingContent" },
            slot => Assert.Contains($"{slot}Property", toolbar, StringComparison.Ordinal));
        Assert.Contains("new GridLength(breakpoint == UiBreakpoint.Medium ? 240 : 320)", toolbar, StringComparison.Ordinal);
        Assert.All(new[] { "TitleContent", "SubtitleContent", "ActionsContent" },
            slot => Assert.Contains($"{slot}Property", section, StringComparison.Ordinal));
        Assert.Contains("DialogLayoutProfile", dialog, StringComparison.Ordinal);
        Assert.Contains("KoukeiDialogWideMaxWidth", dialog, StringComparison.Ordinal);
        Assert.Contains("AnimateTo(-2, 1.015, 120)", mediaCard, StringComparison.Ordinal);
        Assert.Contains("AnimateTo(0, 0.99, 80)", mediaCard, StringComparison.Ordinal);
        Assert.Contains("MotionHelper.AnimationsEnabled", mediaCard, StringComparison.Ordinal);
        Assert.Contains("SelectionSignal", mediaCardXaml, StringComparison.Ordinal);
        Assert.Contains("KoukeiAccentBrush", mediaCard, StringComparison.Ordinal);
    }

    [Fact]
    public void Dialogs_use_the_shared_dialog_scaffold_without_fixed_minimum_widths()
    {
        foreach (var dialogName in new[]
                 {
                     "MediaCollectionPickerDialog.xaml", "MediaImportTargetPickerDialog.xaml",
                     "MetadataEditorDialog.xaml", "MetadataIdentifyDialog.xaml",
                     "MetadataImageManagerDialog.xaml"
                 })
        {
            var xaml = File.ReadAllText(Path.Combine(RepositoryPaths.UiProjectDirectory, "Dialogs", dialogName));
            Assert.Contains("KoukeiDialogScaffold", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("MinWidth=\"600\"", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("MinWidth=\"620\"", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("MinWidth=\"680\"", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("MinWidth=\"760\"", xaml, StringComparison.Ordinal);
        }
    }
}
