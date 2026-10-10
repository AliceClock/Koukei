using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class FileAttachmentTests
{
    private static MediaFile File(string name) => new() { Path = name  };
    private static FileAttachment Link(MediaFile owner, MediaFile attachment) => new()
    {
        OwnerFileId = owner.Id, AttachmentFileId = attachment.Id, Role = MediaFileRole.Subtitle
    };

    [Fact]
    public async Task Shared_attachment_survives_unlink_and_owner_deletion()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("shared.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var first = File("first.mkv"); var second = File("second.mkv"); var subtitle = File("subtitle.srt");
        db.AddRange(first, second, subtitle); await db.SaveChangesAsync();
        var firstLink = Link(first, subtitle); var secondLink = Link(second, subtitle);
        db.AddRange(firstLink, secondLink); await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var saved = await db.FileAttachments.SingleAsync(x => x.Id == firstLink.Id);
        saved.SortOrder = 4; await db.SaveChangesAsync();
        Assert.Equal(firstLink.Id, saved.Id);
        db.Remove(saved); await db.SaveChangesAsync();
        Assert.True(await db.MediaFiles.AnyAsync(x => x.Id == subtitle.Id));
        await db.MediaFiles.IgnoreAutoIncludes().Where(x => x.Id == second.Id).ExecuteDeleteAsync();
        Assert.Empty(await db.FileAttachments.ToListAsync());
        Assert.True(await db.MediaFiles.AnyAsync(x => x.Id == subtitle.Id));
    }

    [Theory]
    [InlineData("self")]
    [InlineData("duplicate")]
    [InlineData("negative-order")]
    [InlineData("playable-role")]
    [InlineData("missing-file")]
    [InlineData("cycle")]
    public async Task Database_rejects_invalid_edges(string invalid)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("invalid.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var a = File("a"); var b = File("b"); var c = File("c");
        db.AddRange(a, b, c); await db.SaveChangesAsync();
        db.AddRange(Link(a, b), Link(b, c)); await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var edge = invalid == "cycle" ? Link(c, a) : Link(a, c);
        if (invalid == "self") edge.AttachmentFileId = a.Id;
        if (invalid == "duplicate") edge.AttachmentFileId = b.Id;
        if (invalid == "negative-order") edge.SortOrder = -1;
        if (invalid == "playable-role") edge.Role = MediaFileRole.Playable;
        if (invalid == "missing-file") edge.AttachmentFileId = Guid.NewGuid();
        db.Add(edge);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(2, await db.FileAttachments.CountAsync());
    }

    [Fact]
    public async Task Update_cannot_create_cycle_and_referenced_file_cannot_be_deleted()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("update.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var a = File("a"); var b = File("b"); var c = File("c"); var d = File("d");
        db.AddRange(a, b, c, d); await db.SaveChangesAsync();
        var end = Link(c, d);
        db.AddRange(Link(a, b), Link(b, c), end); await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var saved = await db.FileAttachments.SingleAsync(x => x.Id == end.Id);
        saved.AttachmentFileId = a.Id;
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.MediaFiles.IgnoreAutoIncludes().Where(x => x.Id == d.Id).ExecuteDeleteAsync());
    }
}
