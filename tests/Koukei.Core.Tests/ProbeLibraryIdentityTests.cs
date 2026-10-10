using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ProbeLibraryIdentityTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task Discovery_and_probe_never_insert_formal_inclusion_until_explicitly_confirmed(bool provisional, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("discovery-inclusion.db"));
        await db.Database.MigrateAsync(token);
        var library = new MediaLibrary { Name = "Movies", ItemKind = MediaItemKind.Movie };
        var root = new MediaLibraryRoot { MediaLibrary = library, Path = temp.Path };
        db.Add(root); await db.SaveChangesAsync(token);
        var libraryRevision = library.Revision;
        var files = new MediaFileService(db);
        var file = await files.UpsertAsync(new() { Path = temp.GetPath("movie.mkv"), LibraryRootId = root.Id }, token);
        var item = provisional ? await files.EnsureProvisionalMediaAsync(file.Id, token) : null;
        var id = item?.Id;
        var initialRevision = item?.Revision;
        using var prepared = await files.PrepareProbeFixtureAsync(file.Id, new()
        {
            Media = new() { Kind = MediaItemKind.Movie, Name = "Observed" },
            File = new() { Path = file.Path, Container = "matroska" }
        }, token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" };
        db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectImplicitInclusion BEFORE INSERT ON LibraryMembership BEGIN SELECT RAISE(ABORT, 'implicit inclusion'); END", token);
        item = await files.CompletePreparedProbeAsync(prepared, token);
        if (id is not null) Assert.Equal(id, item.Id);
        Assert.Empty(await db.LibraryMemberships.ToArrayAsync(token));
        Assert.Equal(libraryRevision, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        var savedFile = await db.MediaFiles.AsNoTracking().SingleAsync(token);
        Assert.Equal(file.Id, savedFile.Id);
        Assert.Equal(root.Id, savedFile.Discovery?.RootId);
        Assert.Equal(library.Id, savedFile.Discovery?.LibraryId);
        Assert.Empty((await new MediaLibraryService(db).SearchAsync(new() { LibraryId = library.Id }, token)).Items);
        Assert.Equal(item.Id, Assert.Single((await new MediaLibraryService(db).SearchAsync(new() { OnlyUnmanaged = true }, token)).Items).Id);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectImplicitInclusion", token);
        db.ChangeTracker.Clear();
        var inclusion = new LibraryMembershipStore(db);
        var confirmed = await inclusion.ReadAsync(library.Id, item.Id, token);
        Assert.False(confirmed.Included);
        await inclusion.SetIncludedAsync(library.Id, item.Id, true, confirmed.LibraryRevision, confirmed.ItemRevision, token);
        Assert.Equal(library.Id, (await db.LibraryMemberships.SingleAsync(token)).LibraryId);
        Assert.Equal(libraryRevision + 1, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(confirmed.ItemRevision + 1, await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            if (id is null) Assert.Empty(await db.MediaItems.ToArrayAsync(token));
            else
            {
                var restored = await db.MediaItems.SingleAsync(token);
                Assert.Equal(id, restored.Id);
                Assert.Equal(initialRevision, restored.Revision);
            }
            Assert.Empty(await db.LibraryMemberships.ToArrayAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            Assert.Equal(libraryRevision, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.Equal(file.Id, (await db.MediaFiles.SingleAsync(token)).Id);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Discovery_source_does_not_restrict_new_work_or_override_explicit_existing_identity(bool existingWork, bool shared)
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var discovered = new MediaLibrary { Name = "Videos", ItemKind = MediaItemKind.Video };
        var curated = new MediaLibrary { Name = "Movies", ItemKind = MediaItemKind.Movie };
        var root = new MediaLibraryRoot { MediaLibrary = discovered, Path = temp.GetPath("videos") };
        db.AddRange(root, curated); await db.SaveChangesAsync();
        var service = new MediaFileService(db);
        var file = await service.UpsertAsync(new()
        {
            Path = Path.Combine(root.Path, "shared.mkv"), MediaLibraryId = discovered.Id,
            LibraryRootId = root.Id, Container = "before"
        });
        var movie = new Movie { Name = "Curated", IdentificationStatus = MediaIdentificationStatus.Identified,
            LibraryMemberships = [new() { LibraryId = curated.Id }] };
        if (existingWork)
        {
            movie.SetDefaultFileId(file.Id);
            db.Add(movie); await db.SaveChangesAsync();
        }
        var other = new Koukei.Data.Entities.Video.Video { Name = "Other identity",
            LibraryMemberships = [new() { LibraryId = discovered.Id }] };
        if (shared)
        {
            other.SetDefaultFileId(file.Id);
            db.Add(other); await db.SaveChangesAsync();
        }
        db.ChangeTracker.Clear();
        var request = new MediaProbeRequest
        {
            MediaItemId = existingWork ? movie.Id : null,
            Media = new() { Kind = MediaItemKind.Movie, Name = "Observed name" },
            File = new()
            {
                Path = file.Path, Container = "after",
                Attachments = [new() { Path = temp.GetPath("outside-scan-root/subtitle.srt"), Role = MediaFileRole.Subtitle }]
            }
        };
        if (!existingWork)
        {
            var created = await service.CompleteProbeFixtureAsync(file.Id, request);
            Assert.Equal(MediaItemKind.Movie, created.Kind);
            Assert.Equal("Observed name", created.Name);
            Assert.Single(await db.MediaItems.ToListAsync());
            Assert.Empty(await db.LibraryMemberships.ToListAsync());
            Assert.Single(await db.FileAttachments.ToListAsync());
            var saved = await db.MediaFiles.SingleAsync(value => value.Id == file.Id);
            Assert.Equal("after", saved.Container);
            Assert.Equal(discovered.Id, saved.Discovery?.LibraryId);
            Assert.Equal(root.Id, saved.Discovery?.RootId);
            return;
        }
        var updated = await service.CompleteProbeFixtureAsync(file.Id, request);
        Assert.Equal(movie.Id, updated.Id);
        Assert.Equal("Curated", updated.Name);
        Assert.Equal([curated.Id], await db.LibraryMemberships.Where(link => link.ItemId == movie.Id).Select(link => link.LibraryId).ToArrayAsync());
        db.ChangeTracker.Clear();
        var stored = await db.MediaFiles.SingleAsync(value => value.Id == file.Id);
        Assert.Equal(discovered.Id, stored.Discovery?.LibraryId);
        Assert.Equal(root.Id, stored.Discovery?.RootId);
        Assert.Equal("after", stored.Container);
        var attachment = await db.FileAttachments.Include(link => link.AttachmentFile).SingleAsync();
        Assert.Equal(file.Id, attachment.OwnerFileId);
        Assert.Null(attachment.AttachmentFile.Discovery?.LibraryId);
        Assert.Null(attachment.AttachmentFile.Discovery?.RootId);
        var owners = (await service.GetOwnershipAsync([attachment.AttachmentFileId]))[attachment.AttachmentFileId];
        Assert.Equal(shared ? (Guid?)null : movie.Id, owners.UniqueMediaItemId);
        Assert.Equal([MediaFileRole.Subtitle], owners.Roles);
        if (shared)
        {
            Assert.Equal("Other identity", (await db.MediaItems.SingleAsync(value => value.Id == other.Id)).Name);
            Assert.Equal([discovered.Id], await db.LibraryMemberships.Where(link => link.ItemId == other.Id).Select(link => link.LibraryId).ToArrayAsync());
        }
    }
}
