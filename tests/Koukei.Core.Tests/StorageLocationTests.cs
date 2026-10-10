using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class StorageLocationTests
{
    [Theory]
    [InlineData("../outside.mkv")]
    [InlineData("folder/../../outside.mkv")]
    [InlineData("C:\\outside.mkv")]
    [InlineData("/outside.mkv")]
    [InlineData("")]
    public async Task Database_rejects_escaping_relative_paths(string relative)
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var file = new MediaFile { Path = Path.Combine(Path.GetTempPath(), "movie.mkv") };
        db.Add(file); await db.SaveChangesAsync();
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE MediaFiles SET RelativePath={relative},NormalizedRelativePath={relative.ToUpperInvariant()} WHERE Id={file.Id}"));
        db.ChangeTracker.Clear();
        Assert.EndsWith("movie.mkv", (await db.MediaFiles.SingleAsync()).Path);
    }

    [Fact]
    public async Task Overlapping_roots_cannot_register_the_same_physical_path_twice()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var file = new MediaFile { Path = temp.GetPath("movie.mkv") };
        db.Add(file); await db.SaveChangesAsync();
        var nested = new StorageRoot { Path = temp.GetPath(".") };
        db.Add(nested); await db.SaveChangesAsync();
        var duplicate = new MediaFile { StorageRoot = nested, StorageRootId = nested.Id,
            RelativePath = "movie.mkv", NormalizedRelativePath = "MOVIE.MKV" };
        db.Add(duplicate);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(file.Id, (await db.MediaFiles.SingleAsync()).Id);
    }

    [Fact]
    public async Task Baseline_upgrade_preserves_file_ids_parts_attachments_and_search()
    {
        using var temp = new TempDirectory();
        await using var db = SqliteTestDatabase.CreateContext(temp.GetPath("upgrade.db"));
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20260928154756_RebuiltDatabaseBaseline");
        var movie = new Movie { Name = "Existing" };
        db.Add(movie); await db.SaveChangesAsync();
        var fileId = Guid.NewGuid(); var subtitleId = Guid.NewGuid();
        var versionId = Guid.NewGuid(); var partId = Guid.NewGuid(); var attachmentId = Guid.NewGuid();
        var path = temp.GetPath("中文影片.mkv");
        var subtitlePath = temp.GetPath("字幕.srt");
        if (OperatingSystem.IsWindows()) subtitlePath = char.ToLowerInvariant(subtitlePath[0]) + subtitlePath[1..];
        foreach (var file in new[] { (fileId, path), (subtitleId, subtitlePath) })
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO MediaFiles(Id,ContentRevision,Role,Path,NormalizedPath,FileName,DateDiscovered,ProbeStatus,SourceType,Availability)
                VALUES({file.Item1},7,0,{file.Item2},{PathNormalizer.Normalize(file.Item2)},{Path.GetFileName(file.Item2)},0,0,0,0)
                """);
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MediaVersions(Id,ItemId,IsDefault) VALUES({versionId},{movie.Id},1)");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO VersionParts(Id,VersionId,FileId,SortOrder,AssociationSource,AssociationConfidence) VALUES({partId},{versionId},{fileId},0,0,0)");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO FileAttachments(Id,OwnerFileId,AttachmentFileId,Role,SortOrder) VALUES({attachmentId},{fileId},{subtitleId},1,0)");
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        var saved = await db.MediaFiles.SingleAsync(f => f.Id == fileId);
        Assert.Equal(path, saved.Path);
        Assert.Equal(7, saved.ContentRevision);
        Assert.False(Path.IsPathRooted(saved.RelativePath));
        Assert.Equal(fileId, (await db.VersionParts.SingleAsync(p => p.Id == partId)).FileId);
        Assert.Equal(subtitleId, (await db.FileAttachments.SingleAsync(a => a.Id == attachmentId)).AttachmentFileId);
        Assert.Contains(fileId, await SqliteSearchIndex.Match(db, "MediaFiles", "中文影片").ToArrayAsync());
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(temp.GetPath("upgrade.db"))).IsValid);
    }

    [Fact]
    public async Task Root_relocation_updates_paths_and_search_without_changing_file_identity_or_content()
    {
        using var temp = new TempDirectory();
        var database = temp.GetPath("locations.db");
        await SqliteTestDatabase.EnsureReadyAsync(database);
        await using var db = SqliteTestDatabase.CreateContext(database);
        var root = new StorageRoot { Path = temp.GetPath("old-root") };
        db.Add(root); await db.SaveChangesAsync();
        var file = new MediaFile { Path = Path.Combine(root.Path, "film.mkv") };
        db.Add(file); await db.SaveChangesAsync();
        var contentRevision = file.ContentRevision;
        await using var competing = SqliteTestDatabase.CreateContext(database);
        var stale = await competing.StorageRoots.SingleAsync();
        root.Path = temp.GetPath("relocated-root"); await db.SaveChangesAsync();
        Assert.Equal(2, root.Revision);
        stale.Path = temp.GetPath("stale-root");
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => competing.SaveChangesAsync());
        db.ChangeTracker.Clear();
        var saved = await db.MediaFiles.SingleAsync();
        Assert.Equal(file.Id, saved.Id); Assert.Equal(contentRevision, saved.ContentRevision);
        Assert.Equal(Path.Combine(root.Path, "film.mkv"), saved.Path);
        Assert.Empty(await SqliteSearchIndex.Match(db, "MediaFiles", "old-root").ToArrayAsync());
        Assert.Equal([file.Id], await SqliteSearchIndex.Match(db, "MediaFiles", "relocated-root").ToArrayAsync());
    }
}
