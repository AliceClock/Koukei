using System.Text.RegularExpressions;
using Koukei.Application.Models;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaClassificationContractTests
{
    [Fact]
    public void Category_catalog_contains_the_ten_playable_categories_in_ui_order()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Koukei.Application", "Workspaces", "MediaLibraryCategoryCatalog.cs"));
        Assert.Equal(
            [
                MediaLibraryCategory.Music,
                MediaLibraryCategory.AudioBook,
                MediaLibraryCategory.RadioEpisode,
                MediaLibraryCategory.AudioRecording,
                MediaLibraryCategory.OtherAudio
            ],
            ReadCategoryArray(source, "AudioCategories"));
        Assert.Equal(
            [
                MediaLibraryCategory.Movie,
                MediaLibraryCategory.TvEpisode,
                MediaLibraryCategory.MusicVideo,
                MediaLibraryCategory.VideoRecording,
                MediaLibraryCategory.OtherVideo
            ],
            ReadCategoryArray(source, "VideoCategories"));
    }

    [Fact]
    public void Folder_and_playlist_imports_use_the_shared_file_first_pipeline()
    {
        var mediaLibrary = ReadUiFile("Pages", "MediaLibraryPage.xaml.cs");
        var playlist = ReadUiFile("Pages", "PlaylistDetailPage.xaml.cs");

        var folderEnumeration = mediaLibrary.IndexOf(
            "await foreach (var mediaPath",
            StringComparison.Ordinal);
        var folderImport = mediaLibrary.IndexOf(
            "var counts = await ImportMediaPathBatchAsync(",
            folderEnumeration,
            StringComparison.Ordinal);
        Assert.True(folderEnumeration >= 0 && folderImport > folderEnumeration);

        Assert.Contains("RegisterDiscoveredFileAsync(", playlist, StringComparison.Ordinal);
        Assert.Contains("CompleteDiscoveredFileAsync(", playlist, StringComparison.Ordinal);
        Assert.Contains("ProcessNowAsync(", playlist, StringComparison.Ordinal);

        var importStart = mediaLibrary.IndexOf(
            "private async Task<ImportCounts> ImportCandidatesAsync",
            StringComparison.Ordinal);
        var importEnd = mediaLibrary.IndexOf(
            "internal static async Task<MediaLibraryImportResult> ImportMediaItemsDirectAsync",
            importStart,
            StringComparison.Ordinal);
        var importPath = mediaLibrary[importStart..importEnd];
        Assert.Contains("RegisterDiscoveredFileAsync(", importPath, StringComparison.Ordinal);
        Assert.Contains("CompleteDiscoveredFileAsync(", importPath, StringComparison.Ordinal);
        Assert.Contains("ProcessNowAsync(", importPath, StringComparison.Ordinal);
        Assert.Contains("OpenOrganizationWorkbench", mediaLibrary, StringComparison.Ordinal);
        var importEditor = ReadUiFile("Dialogs", "MediaOrganizationImportEditorDialog.cs");
        foreach (var editorId in new[] { "MediaOrganizationImportCategoryEditor", "MediaOrganizationImportCollectionEditor",
            "MediaOrganizationImportSeasonEditor", "MediaOrganizationImportIndexNumber", "MediaOrganizationImportParentIndexNumber" })
            Assert.Contains(editorId, importEditor, StringComparison.Ordinal);
        Assert.Contains("CloneWithCategory", importEditor, StringComparison.Ordinal);
        Assert.DoesNotContain("CommitOrganizedImportAsync", playlist, StringComparison.Ordinal);
    }

    [Fact]
    public void Fully_failed_import_does_not_open_the_management_window()
    {
        var mediaLibrary = ReadUiFile("Pages", "MediaLibraryPage.xaml.cs");
        var importStart = mediaLibrary.IndexOf(
            "private async Task<ImportCounts> ImportCandidatesAsync",
            StringComparison.Ordinal);
        var importEnd = mediaLibrary.IndexOf(
            "internal static async Task<MediaLibraryImportResult> ImportMediaItemsDirectAsync",
            importStart,
            StringComparison.Ordinal);
        var importPath = mediaLibrary[importStart..importEnd];
        Assert.Contains("failedCount++;", importPath, StringComparison.Ordinal);
        Assert.Contains("if (createdItems.Count > 0)", importPath, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaOrganizationWindow.Show", importPath, StringComparison.Ordinal);
    }

    [Fact]
    public void Current_category_is_used_when_compatible_and_otherwise_normalized()
    {
        var mediaLibrary = ReadUiFile("Pages", "MediaLibraryPage.xaml.cs");
        Assert.Contains("MediaLibraryCategory? preferredCategory", mediaLibrary, StringComparison.Ordinal);
        Assert.Contains(
            "MediaLibraryCategoryCatalog.BelongsToFamily(category, item.Kind)",
            mediaLibrary,
            StringComparison.Ordinal);
        Assert.Contains("MediaLibraryCategoryCatalog.Normalize(", mediaLibrary, StringComparison.Ordinal);
    }

    private static string ReadUiFile(params string[] segments) => File.ReadAllText(
        segments.Aggregate(
            RepositoryPaths.UiProjectDirectory,
            Path.Combine));

    private static MediaLibraryCategory[] ReadCategoryArray(string source, string fieldName)
    {
        var initializer = Regex.Match(
            source,
            $@"private\s+static\s+readonly\s+MediaLibraryCategory\[\]\s+{fieldName}\s*=\s*\[(?<items>.*?)\];",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        Assert.True(initializer.Success, $"Category catalog field '{fieldName}' was not found.");

        return Regex.Matches(
                initializer.Groups["items"].Value,
                @"MediaLibraryCategory\.(?<name>[A-Za-z0-9_]+)",
                RegexOptions.CultureInvariant)
            .Select(match => Enum.Parse<MediaLibraryCategory>(match.Groups["name"].Value))
            .ToArray();
    }
}
