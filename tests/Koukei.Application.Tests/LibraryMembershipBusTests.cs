using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Document.Book;
using Koukei.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class LibraryMembershipBusTests
{
    [Fact]
    public async Task Import_contract_and_cursor_preserve_distinct_works_without_loading_file_graphs()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("inclusion-import");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var library = new MediaLibrary { Name = "Library" };
        db.Add(library); await db.SaveChangesAsync(token);
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var memberships = scope.ServiceProvider.GetRequiredService<ILibraryMembershipBus>();
        for (var i = 0; i < 3; i++)
        {
            var revision = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision), token);
            var result = await imports.CommitPreparedAsync(new Koukei.Application.Models.MediaImportCommitRequest
            {
                LibraryId = library.Id, ExpectedLibraryRevision = revision,
                DetectedKind = Koukei.Application.Models.MediaLibraryItemKind.Video,
                Category = Koukei.Application.Models.MediaLibraryCategory.Movie, Title = "Same",
                File = new Koukei.Application.Models.MediaFileProbeResult { Path = Path.Combine(directory.Path, $"{i}.mkv"), Extension = ".mkv" }
            }, token);
            Assert.Equal(Koukei.Application.Models.MediaImportCommitStatus.Imported, result.Status);
        }
        db.ChangeTracker.Clear();
        var first = await memberships.GetItemsAsync(library.Id, take: 2, cancellationToken: token);
        var second = await memberships.GetItemsAsync(library.Id, first.NextCursor, 2, token);
        Assert.Equal(2, first.Items.Count);
        Assert.Single(second.Items);
        Assert.Null(second.NextCursor);
        Assert.Equal(3, first.Items.Concat(second.Items).Select(x => x.Id).Distinct().Count());
        Assert.Empty(db.ChangeTracker.Entries());
        var preflight = await imports.PreflightAsync(new Koukei.Application.Models.MediaImportPreflightRequest
        {
            LibraryId = library.Id, Paths = [Path.Combine(directory.Path, "0.mkv")]
        }, token);
        Assert.NotNull(Assert.Single(preflight.Matches).MediaItemId);
        var outside = await imports.PreflightAsync(new Koukei.Application.Models.MediaImportPreflightRequest
        {
            LibraryId = Guid.NewGuid(), Paths = [Path.Combine(directory.Path, "0.mkv")]
        }, token);
        Assert.Null(Assert.Single(outside.Matches).MediaItemId);
        var libraryPage = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().SearchAsync(
            new Koukei.Application.Models.MediaLibraryQuery { LibraryId = library.Id, Take = 60 }, token);
        Assert.Equal(3, libraryPage.TotalCount);
        Assert.Equal(first.Items.Concat(second.Items).Select(x => x.Id).Order(), libraryPage.Items.Select(x => x.Id).Order());
        var managedPage = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().SearchAsync(
            new Koukei.Application.Models.MediaLibraryQuery { OnlyManaged = true, Take = 60 }, token);
        Assert.Equal(3, managedPage.TotalCount);
        await Assert.ThrowsAsync<ArgumentException>(() => memberships.GetItemsAsync(Guid.NewGuid(), first.NextCursor, cancellationToken: token));
    }

}
