using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using AudioItem = Koukei.Data.Entities.Audio.Audio;

namespace Koukei.Core.Tests;

public sealed class OrganizationImportInventoryTests
{
    [Theory]
    [InlineData("revision", false)] [InlineData("revision", true)]
    [InlineData("availability", false)] [InlineData("availability", true)]
    [InlineData("storage", false)] [InlineData("storage", true)]
    [InlineData("discovery", false)] [InlineData("discovery", true)]
    [InlineData("library", false)] [InlineData("library", true)]
    [InlineData("root", false)] [InlineData("root", true)]
    [InlineData("delete", false)] [InlineData("delete", true)]
    [InlineData("attachments", false)] [InlineData("attachments", true)]
    [InlineData("appeared", false)] [InlineData("appeared", true)]
    public async Task Confirmed_inventory_changes_reject_old_token_and_keep_prior_work(string changed, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory(); var path = directory.GetPath("song.flac");
        var library = new MediaLibrary { Name = "Library" };
        var second = new MediaLibrary { Name = "Other" };
        var root = new MediaLibraryRoot { MediaLibrary = library, Name = "Root", Path = directory.Path };
        db.AddRange(library, second, root);
        var file = new MediaFile { Path = path, Container = "original", Availability = MediaFileAvailability.Available,
            Discovery = new() { Library = library, Root = root } };
        if (changed != "appeared") db.Add(file);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var item = new AudioItem { Name = "Imported" }.WithMediaFile(path, container: "flac");
        var request = new MediaOrganizationImportPreviewRequest { Items = [item.ToProbeRequest()],
            Organization = new() { Assignments = [new() { ItemId = item.Id, TargetKind = MediaItemKind.AudioRecording }] } };
        var service = new MediaOrganizationService(db); var preview = await service.PreviewImportAsync(request);
        Assert.Equal(1, preview.ValidCount);
        switch (changed)
        {
            case "revision":
                await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.ContentRevision, y => y.ContentRevision + 1)
                    .SetProperty(y => y.Container, "newer")); break;
            case "availability":
                await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Availability, MediaFileAvailability.Missing)); break;
            case "storage":
                await db.StorageRoots.Where(x => x.Id == file.StorageRootId).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1)); break;
            case "discovery":
                await db.Set<FileDiscoveryState>().Where(x => x.FileId == file.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.LibraryId, second.Id)); break;
            case "library":
                await db.MediaLibraries.Where(x => x.Id == library.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1)); break;
            case "root":
                await db.MediaLibraryRoots.Where(x => x.Id == root.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.IsEnabled, false)); break;
            case "delete":
                await db.MediaFiles.IgnoreAutoIncludes().Where(x => x.Id == file.Id).ExecuteDeleteAsync(); break;
            case "appeared":
                db.Attach(library); db.Attach(root); db.Add(file); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); break;
            case "attachments":
                var subtitle = new MediaFile { Path = directory.GetPath("song.srt") }; db.Add(subtitle);
                db.FileAttachments.Add(new() { OwnerFileId = file.Id, AttachmentFile = subtitle, Role = MediaFileRole.Subtitle });
                await db.SaveChangesAsync(); db.ChangeTracker.Clear(); break;
        }
        var filesBefore = await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.ContentRevision, x.Container, x.Availability }).ToListAsync();
        var attachmentsBefore = await db.FileAttachments.CountAsync();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CommitImportAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }));
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.Empty(db.ChangeTracker.Entries());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Empty(await db.MediaItems.IgnoreAutoIncludes().ToListAsync()); Assert.Empty(await db.VersionParts.ToListAsync());
        Assert.Empty(await db.MediaOrganizationOperations.ToListAsync());
        Assert.Equal(filesBefore, await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.ContentRevision, x.Container, x.Availability }).ToListAsync());
        Assert.Equal(attachmentsBefore, await db.FileAttachments.CountAsync());
        var fresh = await service.PreviewImportAsync(request); Assert.NotEqual(preview.PreviewToken, fresh.PreviewToken);
        var freshRequest = new MediaOrganizationImportCommitRequest { PreviewRequest = request, PreviewToken = fresh.PreviewToken };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_inventory BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.CommitImportAsync(freshRequest));
        Assert.Equal(filesBefore, await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.ContentRevision, x.Container, x.Availability }).ToListAsync());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_inventory");
        Assert.Equal(1, (await service.CommitImportAsync(freshRequest)).CommittedCount);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            Assert.Empty(await db.MediaItems.IgnoreAutoIncludes().ToListAsync()); Assert.Empty(await db.VersionParts.ToListAsync());
            Assert.Equal(filesBefore, await db.MediaFiles.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.ContentRevision, x.Container, x.Availability }).ToListAsync());
        }
    }
}

