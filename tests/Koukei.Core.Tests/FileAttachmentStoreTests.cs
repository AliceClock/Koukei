using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class FileAttachmentStoreTests
{
    [Fact]
    public async Task Attachment_validation_and_removal_cross_batch_boundaries()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("batches.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        var ownerId = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().Id;
        var files = Enumerable.Range(0, 405).Select(index => new MediaFile
            { Path = $"{index}.srt"  }).ToArray();
        db.Add(movie); db.AddRange(files); await db.SaveChangesAsync();
        var store = new FileAttachmentStore(db);
        var initial = await store.ReadAsync(ownerId);
        var values = files.Select((file, index) => new FileAttachmentValue(Guid.NewGuid(), file.Id, MediaFileRole.Subtitle, index)).ToArray();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.SaveAsync(ownerId,
            values.Append(new(Guid.NewGuid(), Guid.NewGuid(), MediaFileRole.Subtitle, 406)).ToArray(), initial.MediaRevisions));
        Assert.Empty((await store.ReadAsync(ownerId)).Attachments);
        await store.SaveAsync(ownerId, values, initial.MediaRevisions);
        var saved = await store.ReadAsync(ownerId);
        Assert.Equal(405, saved.Attachments.Count);
        await store.SaveAsync(ownerId, [], saved.MediaRevisions);
        Assert.Empty((await store.ReadAsync(ownerId)).Attachments);
        Assert.Equal(406, await db.MediaFiles.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Role_swap_and_reorder_are_atomic_and_keep_relationship_ids(bool outerTransaction)
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("swap.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        var ownerId = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().Id;
        var shared = new MediaFile { Path = "shared.txt"  };
        var retained = new MediaFile { Path = "retained.txt"  };
        db.AddRange(movie, shared, retained); await db.SaveChangesAsync();
        var store = new FileAttachmentStore(db);
        var initial = await store.ReadAsync(ownerId);
        FileAttachmentValue[] values = [new(Guid.NewGuid(), shared.Id, MediaFileRole.Subtitle, 0),
            new(Guid.NewGuid(), shared.Id, MediaFileRole.Lyrics, 1), new(Guid.NewGuid(), retained.Id, MediaFileRole.Other, 2)];
        await store.SaveAsync(ownerId, values, initial.MediaRevisions);
        var before = await store.ReadAsync(ownerId);
        FileAttachmentValue[] swapped = [values[0] with { Role = MediaFileRole.Lyrics },
            values[1] with { Role = MediaFileRole.Subtitle }, values[2] with { SortOrder = 0 }];
        await using var transaction = outerTransaction ? await db.Database.BeginTransactionAsync() : null;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSwap BEFORE INSERT ON FileAttachments BEGIN SELECT RAISE(ABORT, 'injected insert failure'); END;");
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => store.SaveAsync(ownerId, swapped, before.MediaRevisions));
        var failed = await store.ReadAsync(ownerId);
        Assert.Equal(before.Attachments, failed.Attachments);
        Assert.Equal(before.MediaRevisions, failed.MediaRevisions);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSwap;");
        await store.SaveAsync(ownerId, swapped, before.MediaRevisions);
        if (transaction is not null) await transaction.CommitAsync();
        var saved = await store.ReadAsync(ownerId);
        Assert.Equal(swapped.OrderBy(value => value.Id), saved.Attachments.OrderBy(value => value.Id));
        Assert.Equal(before.MediaRevisions[movie.Id] + 1, saved.MediaRevisions[movie.Id]);
        Assert.Equal(3, await db.MediaFiles.CountAsync());
    }

    [Fact]
    public async Task Complete_attachment_save_rejects_playable_files_without_removing_existing_links()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("playable-sidecar.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        var other = new Movie { Name = "Other" }.WithMediaFile(temp.GetPath("other.mkv"));
        db.AddRange(movie, other); await db.SaveChangesAsync();
        var ownerId = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().Id;
        var playableId = other.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().Id;
        var store = new FileAttachmentStore(db);
        var initial = await store.ReadAsync(ownerId);
        await store.RegisterSidecarAsync(initial, MediaFileRole.Subtitle, temp.GetPath("original.srt"));
        var before = await store.ReadAsync(ownerId);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(ownerId,
            [new(Guid.NewGuid(), playableId, MediaFileRole.Other, 0)], before.MediaRevisions));
        var after = await store.ReadAsync(ownerId);
        Assert.Equal(before.Attachments, after.Attachments);
        Assert.Equal(before.MediaRevisions, after.MediaRevisions);
        Assert.Equal(2, await db.VersionParts.CountAsync());
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Theory]
    [InlineData(MediaFileRole.Subtitle)]
    [InlineData(MediaFileRole.Lyrics)]
    [InlineData(MediaFileRole.Metadata)]
    [InlineData(MediaFileRole.Other)]
    public async Task Discovered_sidecars_append_without_replacing_and_repeated_registration_preserves_revision(MediaFileRole role)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("discovery.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        db.Add(movie); await db.SaveChangesAsync();
        var owner = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().Id;
        var store = new FileAttachmentStore(db);
        var initial = await store.ReadAsync(owner);
        var first = await store.RegisterSidecarAsync(initial, role, temp.GetPath("first.srt"));
        var one = await store.ReadAsync(owner);
        await store.RegisterSidecarAsync(one, role, temp.GetPath("second.srt"));
        var two = await store.ReadAsync(owner);
        Assert.Equal(2, two.Attachments.Count);
        Assert.Equal(Assert.Single(one.Attachments), two.Attachments.Single(x => x.AttachmentFileId == first));
        Assert.Equal(first, await store.RegisterSidecarAsync(two, role, temp.GetPath("first.srt")));
        var repeated = await store.ReadAsync(owner);
        Assert.Equal(two.Attachments, repeated.Attachments);
        Assert.Equal(two.MediaRevisions, repeated.MediaRevisions);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.RegisterSidecarAsync(initial,
            role, temp.GetPath("stale.srt")));
        Assert.False(await db.MediaFiles.AnyAsync(x => x.Path == temp.GetPath("stale.srt")));
    }

    [Fact]
    public async Task Replacing_a_sidecar_is_atomic_on_conflict_and_preserves_other_roles_and_shared_files()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("sidecar.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        db.Add(movie); await db.SaveChangesAsync();
        var ownerId = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single().Id;
        var store = new FileAttachmentStore(db);
        var original = await store.ReadAsync(ownerId);
        await store.SetSidecarAsync(original, MediaFileRole.Subtitle, temp.GetPath("first.srt"));
        var subtitleState = await store.ReadAsync(ownerId);
        var oldSubtitleId = Assert.Single(subtitleState.Attachments).AttachmentFileId;
        await store.SetSidecarAsync(subtitleState, MediaFileRole.Lyrics, temp.GetPath("lyrics.lrc"));
        var before = await store.ReadAsync(ownerId);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.SetSidecarAsync(original,
            MediaFileRole.Subtitle, temp.GetPath("rejected.srt")));
        Assert.False(await db.MediaFiles.AnyAsync(x => x.Path == temp.GetPath("rejected.srt")));
        Assert.Equal(before.Attachments, (await store.ReadAsync(ownerId)).Attachments);
        await store.SetSidecarAsync(before, MediaFileRole.Subtitle, temp.GetPath("second.srt"));
        var after = await store.ReadAsync(ownerId);
        Assert.Equal(2, after.Attachments.Count);
        Assert.Equal(before.Attachments.Single(x => x.Role == MediaFileRole.Lyrics), after.Attachments.Single(x => x.Role == MediaFileRole.Lyrics));
        Assert.True(await db.MediaFiles.AnyAsync(x => x.Id == oldSubtitleId));
        await store.SetSidecarAsync(after, MediaFileRole.Subtitle, null);
        Assert.Equal(MediaFileRole.Lyrics, Assert.Single((await store.ReadAsync(ownerId)).Attachments).Role);
        Assert.Equal(4, await db.MediaFiles.CountAsync());
    }

    [Fact]
    public async Task Playback_uses_relation_order_and_role_instead_of_physical_file_role()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("projection.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        var owner = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single();
        var first = new MediaFile { Path = "first.srt" , };
        var second = new MediaFile { Path = "second.lrc" , };
        db.AddRange(movie, first, second); await db.SaveChangesAsync();
        var store = new FileAttachmentStore(db);
        var state = await store.ReadAsync(owner.Id);
        await store.SaveAsync(owner.Id,
            [new(Guid.NewGuid(), first.Id, MediaFileRole.Subtitle, 2), new(Guid.NewGuid(), second.Id, MediaFileRole.Lyrics, 1)],
            state.MediaRevisions);
        var playback = Assert.Single(await new MediaFileService(db).GetPlaybackItemsByPathsAsync([owner.Path]));
        Assert.Equal(new[] { second.Id, first.Id }, playback.Attachments.Select(x => x.Id));
        Assert.Equal(new[] { MediaFileRole.Lyrics, MediaFileRole.Subtitle }, playback.Attachments.Select(x => x.Role));
    }

    [Fact]
    public async Task Shared_owner_updates_all_media_revisions_and_retains_relation_identity_on_reorder()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("shared.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "First" }.WithMediaFile(temp.GetPath("movie.mkv"));
        var owner = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single();
        var other = new Movie { Name = "Second", Versions = [MediaVersion.ForFile(owner.Id)] };
        var subtitle = new MediaFile { Path = "sub.srt"  };
        db.AddRange(movie, other, subtitle); await db.SaveChangesAsync();
        var store = new FileAttachmentStore(db);
        var state = await store.ReadAsync(owner.Id);
        Assert.Equal(2, state.MediaRevisions.Count);
        var value = new FileAttachmentValue(Guid.NewGuid(), subtitle.Id, MediaFileRole.Subtitle, 0);
        await store.SaveAsync(owner.Id, [value], state.MediaRevisions);
        var saved = await store.ReadAsync(owner.Id);
        Assert.All(state.MediaRevisions, previous => Assert.Equal(previous.Value + 1, saved.MediaRevisions[previous.Key]));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.SaveAsync(owner.Id, [], state.MediaRevisions));
        Assert.Equal(value, Assert.Single((await store.ReadAsync(owner.Id)).Attachments));
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectRelationDelete BEFORE DELETE ON FileAttachments BEGIN SELECT RAISE(ABORT, 'reorder must not delete relations'); END;");
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectRelationInsert BEFORE INSERT ON FileAttachments BEGIN SELECT RAISE(ABORT, 'reorder must not insert relations'); END;");
        await store.SaveAsync(owner.Id, [value with { SortOrder = 3 }], saved.MediaRevisions);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectRelationDelete;");
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectRelationInsert;");
        var reordered = await store.ReadAsync(owner.Id);
        Assert.Equal(value.Id, Assert.Single(reordered.Attachments).Id);
        await store.SaveAsync(owner.Id, reordered.Attachments, reordered.MediaRevisions);
        Assert.Equal(reordered.MediaRevisions.OrderBy(x => x.Key), (await store.ReadAsync(owner.Id)).MediaRevisions.OrderBy(x => x.Key));
        await store.SaveAsync(owner.Id, [], reordered.MediaRevisions);
        Assert.True(await db.MediaFiles.AnyAsync(x => x.Id == subtitle.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_save_rolls_back_removed_relations_and_owner_revisions(bool outerTransaction)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("failure.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        var owner = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single();
        var subtitle = new MediaFile { Path = "sub.srt"  };
        db.AddRange(movie, subtitle); await db.SaveChangesAsync();
        var store = new FileAttachmentStore(db); var initial = await store.ReadAsync(owner.Id);
        var value = new FileAttachmentValue(Guid.NewGuid(), subtitle.Id, MediaFileRole.Subtitle, 0);
        await store.SaveAsync(owner.Id, [value], initial.MediaRevisions);
        var state = await store.ReadAsync(owner.Id);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailAttachmentRevision BEFORE UPDATE OF Revision ON MediaItems BEGIN SELECT RAISE(ABORT, 'injected failure'); END");
        await using var transaction = outerTransaction ? await db.Database.BeginTransactionAsync() : null;
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => store.SaveAsync(owner.Id, [], state.MediaRevisions));
        var restored = await store.ReadAsync(owner.Id);
        Assert.Equal(value, Assert.Single(restored.Attachments));
        Assert.Equal(state.MediaRevisions.OrderBy(x => x.Key), restored.MediaRevisions.OrderBy(x => x.Key));
        if (transaction is not null) await transaction.CommitAsync();
    }

    [Fact]
    public async Task Deleted_attachment_and_new_owner_invalidate_a_draft_without_partial_changes()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("draft.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" }.WithMediaFile(temp.GetPath("movie.mkv"));
        var owner = movie.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single();
        var subtitle = new MediaFile { Path = "sub.srt"  };
        db.AddRange(movie, subtitle); await db.SaveChangesAsync();
        var store = new FileAttachmentStore(db); var state = await store.ReadAsync(owner.Id);
        db.Add(new Movie { Name = "New owner", Versions = [MediaVersion.ForFile(owner.Id)] });
        await db.SaveChangesAsync();
        var value = new FileAttachmentValue(Guid.NewGuid(), subtitle.Id, MediaFileRole.Subtitle, 0);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.SaveAsync(owner.Id, [value], state.MediaRevisions));
        await db.MediaFiles.IgnoreAutoIncludes().Where(x => x.Id == subtitle.Id).ExecuteDeleteAsync();
        var latest = await store.ReadAsync(owner.Id);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.SaveAsync(owner.Id, [value], latest.MediaRevisions));
        Assert.Empty(await db.FileAttachments.ToListAsync());
    }
}
