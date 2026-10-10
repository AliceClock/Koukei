using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using BusRole = Koukei.Application.Models.MediaFileRole;
using DataRole = Koukei.Data.Enums.MediaFileRole;

namespace Koukei.Application.Tests;

/// <summary>The 文件 section's attachment actions: add, change type and unlink, each undoable and never deleting files.</summary>
public sealed class ManagementAttachmentBusTests
{
    [Fact]
    public async Task Attachments_can_be_added_retyped_and_unlinked_without_touching_the_file()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("management-attachments");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>();
        var source = new MediaFile { Path = Path.Combine(temp.Path, "movie.mkv") };
        var movie = new Movie { Name = "Movie", Versions = [MediaVersion.ForFile(source.Id)] };
        db.AddRange(source, movie);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var first = Path.Combine(temp.Path, "movie.zh.srt");
        var second = Path.Combine(temp.Path, "movie.txt");
        await File.WriteAllTextAsync(first, "1", token);
        await File.WriteAllTextAsync(second, "2", token);

        // Adding keeps what is already linked, unlike replacing the one sidecar of a role.
        await bus.AddAttachmentAsync(await bus.GetAttachmentEditStateAsync(source.Id, token), BusRole.Subtitle, first, token);
        var stale = await bus.GetAttachmentEditStateAsync(source.Id, token);
        await bus.AddAttachmentAsync(await bus.GetAttachmentEditStateAsync(source.Id, token), BusRole.Other, second, token);
        var links = await db.FileAttachments.AsNoTracking().Where(link => link.OwnerFileId == source.Id).ToArrayAsync(token);
        Assert.Equal(2, links.Length);
        var other = await db.MediaFiles.AsNoTracking().SingleAsync(file => file.Path == Path.GetFullPath(second), token);

        var firstLink = links.Single(link => link.AttachmentFileId != other.Id);
        var beforeConflict = changes.Revision;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.RemoveAttachmentAsync(stale, firstLink.AttachmentFileId, token));
        Assert.Equal(2, await db.FileAttachments.CountAsync(token));
        Assert.Equal(beforeConflict, changes.Revision);
        var beforeRetype = changes.Revision;
        await bus.ChangeAttachmentRoleAsync(await bus.GetAttachmentEditStateAsync(source.Id, token), other.Id, BusRole.Subtitle, token);
        Assert.Equal(beforeRetype + 1, changes.Revision);
        Assert.Equal(DataRole.Subtitle, await db.FileAttachments.AsNoTracking()
            .Where(link => link.AttachmentFileId == other.Id).Select(link => link.Role).SingleAsync(token));

        // Choosing the role it already has is not a change.
        var unchanged = changes.Revision;
        await bus.ChangeAttachmentRoleAsync(await bus.GetAttachmentEditStateAsync(source.Id, token), other.Id, BusRole.Subtitle, token);
        Assert.Equal(unchanged, changes.Revision);

        await bus.RemoveAttachmentAsync(await bus.GetAttachmentEditStateAsync(source.Id, token), other.Id, token);
        Assert.Single(await db.FileAttachments.AsNoTracking().Where(link => link.OwnerFileId == source.Id).ToArrayAsync(token));
        Assert.True(File.Exists(second));
        Assert.True(await db.MediaFiles.AnyAsync(file => file.Id == other.Id, token));

        // Undo of an unlink is adding the same file back with its old role.
        await bus.AddAttachmentAsync(await bus.GetAttachmentEditStateAsync(source.Id, token), BusRole.Subtitle, second, token);
        Assert.Equal(2, await db.FileAttachments.CountAsync(link => link.OwnerFileId == source.Id, token));
    }

}
