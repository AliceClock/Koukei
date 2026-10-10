using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class SearchIndexTests
{
    [Fact]
    public async Task Path_search_uses_all_version_owners_and_explicit_metadata_documents()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("path-search.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var first = new Movie { Name = "First" }; var second = new Movie { Name = "Second" };
        var documentOwner = new Movie { Name = "Third" };
        var file = new MediaFile { Path = temp.GetPath("shared-search-evidence.mkv") };
        first.Versions.Add(MediaVersion.ForFile(file.Id));
        second.Versions.Add(MediaVersion.ForFile(file.Id));
        documentOwner.MetadataDocument = new() { File = new() { Path = temp.GetPath("document-search-evidence.nfo") } };
        db.AddRange(first, second, documentOwner, file); await db.SaveChangesAsync();
        var library = new MediaLibraryService(db);
        Assert.Equal(new[] { first.Id, second.Id }.Order(),
            (await library.SearchAsync(new() { SearchText = "shared-search-evidence" })).Items.Select(item => item.Id).Order());
        Assert.Equal(documentOwner.Id, Assert.Single((await library.SearchAsync(new() { SearchText = "document-search-evidence" })).Items).Id);
        await new MediaFileService(db).DetachFileAsync(first.Id, file.Id, first.Revision);
        Assert.Equal(second.Id, Assert.Single((await library.SearchAsync(new() { SearchText = "shared-search-evidence" })).Items).Id);
    }

    [Fact]
    public async Task Search_handles_unicode_short_names_literal_wildcards_and_database_updates()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("search.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var shortName = new Movie { Name = "光景" };
        var accented = new Movie { Name = "École ABC" };
        var wildcard = new Movie { Name = "100%_real" };
        var person = new Person { Name = "王一" };
        db.AddRange(shortName, accented, wildcard, person); await db.SaveChangesAsync();
        var library = new MediaLibraryService(db);
        Assert.Equal(shortName.Id, Assert.Single((await library.SearchAsync(new() { SearchText = "景" })).Items).Id);
        Assert.Equal(accented.Id, Assert.Single((await library.SearchAsync(new() { SearchText = "école" })).Items).Id);
        Assert.Equal(accented.Id, Assert.Single((await library.SearchAsync(new() { SearchText = "ＡＢＣ" })).Items).Id);
        Assert.Equal(wildcard.Id, Assert.Single((await library.SearchAsync(new() { SearchText = "%_" })).Items).Id);
        Assert.Single((await new MediaCreditAssociationStore(db).SearchAsync("王", null, 60, default)).Items);
        await db.Movies.Where(x => x.Id == accented.Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Name, "Renamed"));
        Assert.Empty((await library.SearchAsync(new() { SearchText = "école" })).Items);
        Assert.Single((await library.SearchAsync(new() { SearchText = "Renamed" })).Items);
        // Bulk mutations target the table, without the read-only ancestry projection.
        await db.Movies.IgnoreAutoIncludes().Where(x => x.Id == accented.Id).ExecuteDeleteAsync();
        Assert.Empty((await library.SearchAsync(new() { SearchText = "Renamed" })).Items);
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
    }
}
