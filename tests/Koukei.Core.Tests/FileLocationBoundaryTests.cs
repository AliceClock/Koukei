using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class FileLocationBoundaryTests
{
    [Fact]
    public void Relative_locations_require_a_file_below_the_root_without_touching_disk()
    {
        using var temp = new TempDirectory();
        var root = temp.GetPath("media");
        Assert.True(PathNormalizer.TryGetRelativeFilePath(root, Path.Combine(root, "nested", "movie.mkv"), out var relative));
        Assert.Equal(Path.Combine("nested", "movie.mkv"), relative);
        Assert.False(Directory.Exists(root));
        Assert.False(PathNormalizer.TryGetRelativeFilePath(root, root, out _));
        Assert.False(PathNormalizer.TryGetRelativeFilePath(root, temp.GetPath("media-other/movie.mkv"), out _));
        Assert.False(PathNormalizer.TryGetRelativeFilePath(root, Path.Combine(root, "..", "outside.mkv"), out _));
        Assert.False(PathNormalizer.TryGetRelativeFilePath("relative", temp.GetPath("movie.mkv"), out _));
        Assert.False(PathNormalizer.TryGetRelativeFilePath(root, "relative.mkv", out _));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(PathNormalizer.TryGetRelativeFilePath(@"C:\Media", @"c:\MEDIA\nested\file.mkv", out _));
            Assert.False(PathNormalizer.TryGetRelativeFilePath(@"C:\Media", @"D:\Media\file.mkv", out _));
            Assert.True(PathNormalizer.TryGetRelativeFilePath(@"\\server\share\media", @"\\server\share\media\file.mkv", out _));
            Assert.False(PathNormalizer.TryGetRelativeFilePath(@"\\server\share\media", @"\\server\other\media\file.mkv", out _));
        }
    }

    [Fact]
    public async Task Registration_rejects_outside_root_before_new_or_existing_file_is_changed()
    {
        using var temp = new TempDirectory();
        var database = temp.GetPath("test.db"); await SqliteTestDatabase.EnsureReadyAsync(database);
        await using var db = SqliteTestDatabase.CreateContext(database);
        var library = new MediaLibrary { Name = "Library" };
        var root = new MediaLibraryRoot { Name = "Root", Path = temp.GetPath("media"), MediaLibrary = library };
        db.Add(root); await db.SaveChangesAsync();
        var service = new MediaFileService(db);
        var file = await service.UpsertAsync(new() { Path = Path.Combine(root.Path, "original.mkv"), LibraryRootId = root.Id });
        var original = file.Path;
        foreach (var id in new Guid?[] { null, file.Id })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpsertAsync(new()
            { Id = id, Path = temp.GetPath("media-other/rejected.mkv"), LibraryRootId = root.Id }));
            Assert.False(db.ChangeTracker.HasChanges());
        }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var saved = Assert.Single(await db.MediaFiles.ToListAsync());
        Assert.Equal(original, saved.Path); Assert.Equal(root.Id, saved.Discovery?.RootId);
        var unassigned = await service.UpsertAsync(new() { Path = temp.GetPath("outside/allowed.mkv") });
        Assert.Null(unassigned.Discovery?.RootId);
    }
}
