using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaVersionStorageTests
{
    [Fact]
    public async Task Explicit_versions_share_a_file_without_sharing_part_identity_or_edits()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("shared-version-write.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" };
        var file = new MediaFile { Path = "shared.mkv"  };
        var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid();
        movie.ConfigureFileVersion(file.Id, "First", null, 0, firstId);
        movie.ConfigureFileVersion(file.Id, "Second", null, 2, secondId);
        db.AddRange(movie, file); await db.SaveChangesAsync();
        var originalPart = movie.Versions.Single(x => x.Id == firstId).Parts.Single().Id;
        var secondPart = movie.Versions.Single(x => x.Id == secondId).Parts.Single().Id;
        Assert.NotEqual(originalPart, secondPart);
        Assert.Throws<InvalidOperationException>(() => movie.ConfigureFileVersion(file.Id, "Ambiguous", null, 9));
        Assert.False(db.ChangeTracker.HasChanges());
        movie.ConfigureFileVersion(file.Id, "Updated", "Edition", 3, secondId);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var first = await db.MediaVersions.SingleAsync(x => x.Id == firstId);
        var second = await db.MediaVersions.SingleAsync(x => x.Id == secondId);
        Assert.Equal("First", first.Name);
        Assert.Equal(0, Assert.Single(first.Parts).SortOrder);
        Assert.Equal(originalPart, first.Parts.Single().Id);
        Assert.Equal("Updated", second.Name);
        Assert.Equal(3, Assert.Single(second.Parts).SortOrder);
        Assert.Equal(secondPart, second.Parts.Single().Id);
        Assert.Equal(file.Id, second.Parts.Single().FileId);
        Assert.Equal(1, await db.MediaFiles.CountAsync());

    }

    [Fact]
    public async Task Failed_default_switch_does_not_leak_pending_changes_into_a_later_save()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("failed-default.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("first.mkv"));
        var alternate = new MediaFile { Path = "alternate.mkv"  };
        movie.ConfigureFileVersion(alternate.Id, "Alternate", null, 0);
        db.AddRange(movie, alternate); await db.SaveChangesAsync();
        var original = movie.Versions.Single(x => x.IsDefault).Id;
        var other = movie.Versions.Single(x => !x.IsDefault).Id;
        var revision = movie.Revision;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailDefault BEFORE UPDATE ON MediaVersions WHEN NEW.IsDefault = 1 BEGIN SELECT RAISE(ABORT, 'injected failure'); END;");
        var service = new Koukei.Data.Services.MediaFileService(db);
        await Assert.ThrowsAsync<DbUpdateException>(() => service.SetDefaultVersionAsync(movie.Id, other, revision));
        Assert.False(db.ChangeTracker.HasChanges());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailDefault;");
        await db.SaveChangesAsync();
        Assert.Equal(original, (await db.MediaVersions.SingleAsync(x => x.IsDefault)).Id);
        Assert.Equal(revision, (await db.Movies.SingleAsync()).Revision);
        Assert.Equal(revision + 1, await service.SetDefaultVersionAsync(movie.Id, other, revision));
    }

    [Fact]
    public async Task Default_version_requires_the_read_revision_and_rejects_another_items_version()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("competition.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Same" }.WithMediaFile(temp.GetPath("first.mkv"));
        var other = new Movie { Name = "Same" }.WithMediaFile(temp.GetPath("other.mkv"));
        var alternate = new MediaFile { Path = "alternate.mkv"  };
        movie.ConfigureFileVersion(alternate.Id, "Same", null, 0);
        db.AddRange(movie, other, alternate); await db.SaveChangesAsync();
        var revision = movie.Revision;
        var original = movie.Versions.Single(version => version.IsDefault).Id;
        var alternative = movie.Versions.Single(version => !version.IsDefault).Id;
        var service = new Koukei.Data.Services.MediaFileService(db);
        Assert.Equal(revision + 1, await service.SetDefaultVersionAsync(movie.Id, alternative, revision));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SetDefaultVersionAsync(movie.Id, original, revision));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetDefaultVersionAsync(movie.Id, other.Versions.Single().Id, revision + 1));
        db.ChangeTracker.Clear();
        Assert.Equal(alternative, (await db.MediaVersions.SingleAsync(version => version.ItemId == movie.Id && version.IsDefault)).Id);
        Assert.Equal(revision + 1, (await db.Movies.SingleAsync(item => item.Id == movie.Id)).Revision);
    }

    [Fact]
    public async Task Removing_the_default_and_adding_a_replacement_is_atomic()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("replace.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        db.Add(movie); await db.SaveChangesAsync();
        var oldVersion = Assert.Single(movie.Versions);
        var replacement = new MediaFile { Path = "replacement.mkv"  };
        movie.RemoveVersionFile(movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().Id);
        movie.SetDefaultFileId(replacement.Id);
        db.Add(replacement); await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var saved = Assert.Single(await db.MediaVersions.ToListAsync());
        Assert.NotEqual(oldVersion.Id, saved.Id);
        Assert.True(saved.IsDefault);
        Assert.Equal(replacement.Id, Assert.Single(saved.Parts).FileId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Direct_part_edits_update_the_media_revision(bool asynchronous)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("revision.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        db.Add(movie); await db.SaveChangesAsync();
        var revision = movie.Revision;
        db.ChangeTracker.Clear();
        var part = await db.VersionParts.SingleAsync();
        part.SortOrder = 1;
        if (asynchronous) await db.SaveChangesAsync(); else db.SaveChanges();
        db.ChangeTracker.Clear();
        Assert.Equal(revision + 1, (await db.Movies.SingleAsync()).Revision);
    }

    [Fact]
    public async Task A_new_default_version_saves_without_a_second_media_update()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("versions.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER NoSecondMediaWrite BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'unexpected media update'); END");
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        db.Add(movie); await db.SaveChangesAsync();
        Assert.Equal(1, movie.Revision);
        var version = Assert.Single(await db.MediaVersions.AsNoTracking().ToListAsync());
        Assert.True(version.IsDefault);
        Assert.Equal(movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().Id, Assert.Single(version.Parts).FileId);
        Assert.Equal(movie.Id, version.ItemId);
    }

    [Fact]
    public async Task Same_named_versions_keep_distinct_identity_and_explicit_parts_share_a_version()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("parts.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" };
        var first = new MediaFile { Path = "first.mkv"  };
        var second = new MediaFile { Path = "second.mkv"  };
        var alternate = new MediaFile { Path = "alternate.mkv"  };
        var mainId = Guid.NewGuid(); var alternateId = Guid.NewGuid();
        movie.ConfigureFileVersion(first.Id, "Same", "Edition", 0, mainId);
        movie.ConfigureFileVersion(second.Id, "Same", "Edition", 1, mainId);
        movie.ConfigureFileVersion(alternate.Id, "Same", "Edition", 0, alternateId);
        db.AddRange(movie, first, second, alternate); await db.SaveChangesAsync();
        Assert.Equal(2, await db.MediaVersions.CountAsync());
        Assert.Equal(new[] { first.Id, second.Id }, (await db.MediaVersions.SingleAsync(x => x.Id == mainId)).Parts.OrderBy(x => x.SortOrder).Select(x => x.FileId));
        var identities = movie.Versions.Select(x => x.Id).Order().ToArray();
        movie.SetDefaultFileId(alternate.Id); await db.SaveChangesAsync();
        movie.SetDefaultFileId(first.Id); await db.SaveChangesAsync();
        Assert.Equal(mainId, (await db.MediaVersions.SingleAsync(x => x.IsDefault)).Id);
        Assert.Equal(identities, (await db.MediaVersions.Select(x => x.Id).ToListAsync()).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_default_switch_restores_the_previous_default_and_revision(bool outerTransaction)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("rollback.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        var other = new MediaFile { Path = "other.mkv"  };
        movie.ConfigureFileVersion(other.Id, "Other", null, null);
        db.AddRange(movie, other); await db.SaveChangesAsync();
        var before = movie.GetDefaultFileId(); var revision = movie.Revision;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectDefault BEFORE UPDATE OF IsDefault ON MediaVersions WHEN NEW.IsDefault = 1 BEGIN SELECT RAISE(ABORT, 'injected'); END");
        await using var transaction = outerTransaction ? await db.Database.BeginTransactionAsync() : null;
        movie.SetDefaultFileId(other.Id);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        if (transaction is not null) await transaction.CommitAsync();
        db.ChangeTracker.Clear();
        var restored = await db.Movies.SingleAsync();
        Assert.Equal(before, restored.GetDefaultFileId());
        Assert.Equal(revision, restored.Revision);
    }

    [Fact]
    public async Task Duplicate_part_positions_are_rejected_without_partial_file_or_version_writes()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("duplicate.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" };
        var first = new MediaFile { Path = "a.mkv"  };
        var second = new MediaFile { Path = "b.mkv"  };
        var versionId = Guid.NewGuid();
        movie.ConfigureFileVersion(first.Id, null, null, 0, versionId);
        movie.ConfigureFileVersion(second.Id, null, null, 0, versionId);
        db.AddRange(movie, first, second);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Empty(await db.MediaItems.AsNoTracking().ToListAsync());
        Assert.Empty(await db.MediaFiles.AsNoTracking().ToListAsync());
        Assert.Empty(await db.MediaVersions.AsNoTracking().ToListAsync());
    }
}
