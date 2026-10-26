using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class UiContractTests
{
    private static readonly XNamespace XamlNamespace =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void Media_add_buttons_share_the_same_label_accessibility_and_plus_icon()
    {
        foreach (var (file, count) in new[] { ("MediaLibraryPage.xaml", 2), ("PosterMediaLibraryView.xaml", 1) })
        {
            var document = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", file));
            var buttons = document.Descendants().Where(element =>
                element.Name.LocalName == "Button" &&
                (string?)element.Attribute(XamlNamespace + "Uid") == "LibraryPage_AddMediaButton").ToArray();

            Assert.Equal(count, buttons.Length);
            Assert.All(buttons, button =>
            {
                var icon = Assert.Single(button.Descendants(), element => element.Name.LocalName == "FontIcon");
                Assert.Equal("\uE710", (string?)icon.Attribute("Glyph"));
                Assert.Contains(button.Descendants(), element =>
                    element.Name.LocalName == "TextBlock" &&
                    (string?)element.Attribute(XamlNamespace + "Uid") == "LibraryPage_AddMediaButtonText");
            });
        }
    }

    [Theory]
    [InlineData("zh-CN", "添加媒体")]
    [InlineData("en-US", "Add media")]
    public void Media_add_entry_points_and_window_titles_use_one_term(string language, string expected)
    {
        var entries = LoadResourceEntries(language).ToDictionary(entry => entry.Key, entry => entry.Value);
        foreach (var key in new[]
        {
            "LibraryPage_AddMediaButtonText.Text",
            "LibraryPage_AddMediaButton.AutomationProperties.Name",
            "MediaImport_WindowTitle",
            "MediaImport_WorkspaceTitle.Text"
        })
        {
            Assert.Equal(expected, entries[key]);
        }
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void Family_add_buttons_and_their_windows_use_the_same_title(string language)
    {
        var entries = LoadResourceEntries(language).ToDictionary(entry => entry.Key, entry => entry.Value);
        Assert.Equal(entries["LibraryBar_AddVideo"], entries["MediaImport_TitleVideo"]);
        Assert.Equal(entries["LibraryBar_AddAudio"], entries["MediaImport_TitleAudio"]);
        Assert.DoesNotContain("MediaImport_ContextCategoryFormat", entries.Keys);
    }

    [Fact]
    public void Media_empty_states_show_localized_titles_and_descriptions()
    {
        var library = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaLibraryPage.xaml"));
        var state = library.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "MediaLibraryEmptyState");
        Assert.Equal("PageStatePresenter", state.Name.LocalName);
        Assert.Equal("LibraryPage_EmptyState", (string?)state.Attribute(XamlNamespace + "Uid"));
        Assert.Equal("Empty", (string?)state.Attribute("State"));
        var presenter = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Controls", "PageStatePresenter.xaml"));
        Assert.All(presenter.Descendants().Where(element => element.Name.LocalName == "TextBlock"), text =>
        {
            Assert.Equal("Wrap", (string?)text.Attribute("TextWrapping"));
            Assert.Equal("Center", (string?)text.Attribute("TextAlignment"));
        });

        // An add with no sources yet says what to do in the shared page: a titled drop zone with a description.
        var page = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages", "MediaOrganizationPage.xaml"));
        var start = page.Descendants().Single(element => (string?)element.Attribute(XamlNamespace + "Name") == "PreviewStartPanel");
        foreach (var uid in new[] { "MediaImport_DropTitle", "MediaImport_DropNote" })
            Assert.Contains(start.Descendants(), element => (string?)element.Attribute(XamlNamespace + "Uid") == uid);
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void Media_empty_state_copy_provides_guidance_in_both_languages(string language)
    {
        var entries = LoadResourceEntries(language).ToDictionary(entry => entry.Key, entry => entry.Value);
        foreach (var (title, description) in new[]
        {
            ("LibraryPage_EmptyState.Title", "LibraryPage_EmptyState.Description"),
            ("Cinematic_EmptyMovieTitle", "Cinematic_EmptyMovieDescription"),
            ("Cinematic_EmptyTvTitle", "Cinematic_EmptyTvDescription"),
            ("MediaImport_AnalysisEmpty.Title", "MediaImport_AnalysisEmpty.Description")
        })
        {
            Assert.False(string.IsNullOrWhiteSpace(entries[title]));
            Assert.False(string.IsNullOrWhiteSpace(entries[description]));
            Assert.NotEqual(entries[title], entries[description]);
            if (title != "MediaImport_AnalysisEmpty.Title")
            {
                Assert.Contains(entries["LibraryPage_AddMediaButtonText.Text"], entries[description], StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Resources_are_complete_unique_and_resolve_xaml_and_runtime_requests()
    {
        var resources = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var language in new[] { "en-US", "zh-CN" })
        {
            var entries = LoadResourceEntries(language);
            Assert.NotEmpty(entries);
            Assert.All(entries, entry =>
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Key), $"{language} has an empty resource key.");
                Assert.False(string.IsNullOrWhiteSpace(entry.Value), $"{language} resource '{entry.Key}' has an empty value.");
            });
            Assert.Empty(entries.GroupBy(entry => entry.Key, StringComparer.Ordinal)
                .Where(group => group.Count() > 1).Select(group => group.Key));
            var keys = entries.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
            Assert.Empty(keys.Where(key => !key.Contains('.') && keys.Any(other => other.StartsWith(key + ".", StringComparison.Ordinal))));
            resources.Add(language, keys);
        }
        Assert.Equal(resources["en-US"].Order(StringComparer.Ordinal), resources["zh-CN"].Order(StringComparer.Ordinal));

        var uids = GetSourceXamlFiles().SelectMany(file => XDocument.Load(file).Root!.DescendantsAndSelf()
            .Select(element => (string?)element.Attribute(XamlNamespace + "Uid"))
            .OfType<string>().Where(uid => !string.IsNullOrWhiteSpace(uid)).Select(uid => (File: file, Uid: uid))).ToArray();
        Assert.NotEmpty(uids);
        var pages = Path.Combine(RepositoryPaths.UiProjectDirectory, "Pages");
        var runtimeFiles = Directory.EnumerateFiles(pages, "MediaOrganizationPage*.cs")
            .Append(Path.Combine(pages, "MediaDetailPage.xaml.cs"));
        var runtimeKeys = new List<(string File, string Key)>();
        foreach (var file in runtimeFiles)
        {
            var pattern = Path.GetFileName(file).StartsWith("MediaOrganizationPage", StringComparison.Ordinal)
                ? @"(?<![\w.])Text\(""([A-Za-z0-9_]+)""" : @"GetResourceString\(\s*""([^""]+)""";
            runtimeKeys.AddRange(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), pattern)
                .Select(match => (file, match.Groups[1].Value)));
            runtimeKeys.AddRange(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"MediaWorkspaceCatalog.Text\(""([A-Za-z0-9_]+)""")
                .Select(match => (file, "Workspace_" + match.Groups[1].Value)));
        }
        Assert.NotEmpty(runtimeKeys);
        foreach (var (language, keys) in resources)
        {
            foreach (var (file, uid) in uids)
                Assert.True(HasResourceForUid(keys, uid), $"{language}: {file} is missing x:Uid '{uid}'.");
            foreach (var (file, key) in runtimeKeys)
                Assert.True(keys.Contains(key), $"{language}: {file} is missing plain resource '{key}'.");
        }
    }

    [Fact]
    public void Primary_navigation_and_pages_expose_stable_automation_ids()
    {
        var expectedByFile = new Dictionary<string, string[]>
        {
            ["MainWindow.xaml"] =
            [
                "AppShell",
                "PrimaryNavigation",
                "NavHome",
                "NavVideoLibrary",
                "NavAudioLibrary",
                "ShellPageBar"
            ],
            ["Controls/LibraryFamilyBar.xaml"] =
            [
                "LibraryCategoryTabs",
                "LibraryAttentionLink",
                "MediaLibraryAddMedia",
                "MediaLibraryManageMedia"
            ],
            ["Controls/MediaWorkspaceBar.xaml"] = ["Workspace_attention", "Workspace_manage", "Workspace_add"],
            ["Pages/HomePage.xaml"] = ["PageHome", "HomeOpenFiles"],
            ["Pages/MediaLibraryPage.xaml"] =
                [
                    "PageMediaLibrary",
                    "LibrarySearchBox",
                    "MediaLibraryDeleteSelected",
                    "MediaLibraryFilterButton"
                ],
            ["Pages/PlaylistsPage.xaml"] = ["PagePlaylists", "CreatePlaylist"],
            ["Pages/SettingsPage.xaml"] = ["PageSettings", "ThemeSelector"],
            ["MediaOrganizationWindow.xaml"] = ["MediaOrganizationWindow"]
        };

        foreach (var (relativePath, expectedIds) in expectedByFile)
        {
            var document = XDocument.Load(Path.Combine(
                RepositoryPaths.UiProjectDirectory,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));
            var actualIds = document
                .Descendants()
                .Attributes()
                .Where(attribute =>
                    attribute.Name.LocalName.Equals(
                        "AutomationProperties.AutomationId",
                        StringComparison.Ordinal))
                .Select(attribute => attribute.Value)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var expectedId in expectedIds)
            {
                Assert.Contains(expectedId, actualIds);
            }
        }

        var mediaLibraryCode = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));
        Assert.Contains("\"PageVideoLibrary\"", mediaLibraryCode, StringComparison.Ordinal);
        Assert.Contains("\"PageAudioLibrary\"", mediaLibraryCode, StringComparison.Ordinal);

        var mainWindowCode = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "MainWindow.xaml.cs"));
        Assert.Contains("\"NavSettings\"", mainWindowCode, StringComparison.Ordinal);
    }

    [Fact]
    public void Explicit_automation_ids_are_nonempty_and_globally_unique()
    {
        var ids = GetSourceXamlFiles()
            .Select(XDocument.Load)
            .SelectMany(document => document.Descendants().Attributes())
            .Where(attribute => attribute.Name.LocalName.Equals(
                "AutomationProperties.AutomationId",
                StringComparison.Ordinal))
            .Select(attribute => attribute.Value)
            .ToArray();

        Assert.NotEmpty(ids);
        Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace(id)));

        var duplicateIds = ids
            .GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.Empty(duplicateIds);
    }

    private static string[] GetSourceXamlFiles() => Directory
        .EnumerateFiles(RepositoryPaths.UiProjectDirectory, "*.xaml", SearchOption.AllDirectories)
        .Where(path =>
            !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
            !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static (string Key, string Value)[] LoadResourceEntries(string language)
    {
        var resourcePath = Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Strings",
            language,
            "Resources.resw");
        return XDocument.Load(resourcePath)
            .Root!
            .Elements("data")
            .Select(element => (
                Key: (string?)element.Attribute("name") ?? string.Empty,
                Value: element.Element("value")?.Value ?? string.Empty))
            .ToArray();
    }

    private static bool HasResourceForUid(IEnumerable<string> keys, string uid) =>
        keys.Any(key =>
            key.Equals(uid, StringComparison.Ordinal) ||
            key.StartsWith(uid + ".", StringComparison.Ordinal));
}
