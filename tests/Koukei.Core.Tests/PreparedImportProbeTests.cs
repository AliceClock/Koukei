using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PreparedImportProbeTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Missing_paths_and_shared_album_are_atomic_frozen_and_retryable(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var files = new MediaFileService(db); var confirmations = new ProbeConfirmationService(db); var albumId = Guid.NewGuid();
        var firstPath = temp.GetPath("first.flac"); var secondPath = temp.GetPath("second.flac");
        var streams = new List<MediaStreamProbeResult> { new() { Type = MediaStreamType.Audio, StreamIndex = 0, Codec = "original" } };
        var a = await confirmations.ReadImportAsync(new(firstPath, NewAlbumDraftId: albumId), token);
        var b = await confirmations.ReadImportAsync(new(secondPath, NewAlbumDraftId: albumId), token);
        using var first = await files.PrepareImportProbeAsync(a, new()
        {
            NewAlbumDraftId = albumId, NewAlbumName = "Album", Media = new() { Kind = MediaItemKind.Music, Name = "First" },
            File = new() { Path = firstPath, FileSize = 100, Streams = streams }
        }, ImportProbeDuplicatePolicy.Reject, token: token);
        using var second = await files.PrepareImportProbeAsync(b, new()
        {
            NewAlbumDraftId = albumId, NewAlbumName = "Album", Media = new() { Kind = MediaItemKind.Music, Name = "Second" },
            File = new() { Path = secondPath, FileSize = 200 }
        }, ImportProbeDuplicatePolicy.Reject, token: token);
        streams.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSecondImport BEFORE INSERT ON MediaItems WHEN NEW.Name = 'Second' BEGIN SELECT RAISE(ABORT, 'second import failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => files.CompletePreparedImportProbesAsync([first, second], token));
        Assert.Empty(await db.MediaFiles.ToListAsync(token)); Assert.Empty(await db.MediaItems.ToListAsync(token));
        Assert.Empty(await db.StorageRoots.ToListAsync(token)); Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSecondImport", token);
        var results = await files.CompletePreparedImportProbesAsync([first, second], token);
        Assert.Equal(new[] { "First", "Second" }, results.Select(x => x.Item!.Name)); Assert.All(results, x => Assert.True(x.HasChanges));
        Assert.All(results, x => Assert.False(x.Skipped)); Assert.Single(await db.MusicAlbums.ToListAsync(token));
        Assert.Equal(2, await db.MediaFiles.CountAsync(token)); Assert.Equal(2, await db.VersionParts.CountAsync(token));
        Assert.Equal("original", Assert.Single(await db.MediaStreams.ToListAsync(token)).Codec);
        Assert.All(await db.MediaMemberships.ToListAsync(token), x => Assert.Equal(albumId, x.ParentId));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.MediaFiles.ToListAsync(token)); Assert.Empty(await db.MediaItems.ToListAsync(token));
            Assert.Empty(await db.StorageRoots.ToListAsync(token)); Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }

    [Fact]
    public async Task Later_stale_path_is_rejected_before_any_registration_and_does_not_recapture()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var files = new MediaFileService(db); var confirmations = new ProbeConfirmationService(db);
        var a = temp.GetPath("a.mkv"); var b = temp.GetPath("b.mkv");
        using var first = await files.PrepareImportProbeAsync(await confirmations.ReadImportAsync(new(a), token), Movie(a), ImportProbeDuplicatePolicy.Reject, token: token);
        using var second = await files.PrepareImportProbeAsync(await confirmations.ReadImportAsync(new(b), token), Movie(b), ImportProbeDuplicatePolicy.Reject, token: token);
        var appeared = await files.UpsertAsync(new() { Path = b }, token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectAnyPreparedRegistration BEFORE INSERT ON MediaFiles BEGIN SELECT RAISE(ABORT, 'premature registration'); END", token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.CompletePreparedImportProbesAsync([first, second], token));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.CompletePreparedImportProbesAsync([first, second], token));
        Assert.Equal(appeared.Id, Assert.Single(await db.MediaFiles.ToListAsync(token)).Id); Assert.Empty(await db.MediaItems.ToListAsync(token));
        Assert.False(db.HasPendingChanges);
    }

    [Fact]
    public async Task Prepared_import_rejects_foreign_database_disposal_drafts_and_transaction_preparation()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateAsync(); await using var other = await TestDatabase.CreateAsync();
        var db = database.Context; var files = new MediaFileService(db); var path = temp.GetPath("a.mkv");
        var original = await new ProbeConfirmationService(db).ReadImportAsync(new(path), token);
        using var prepared = await files.PrepareImportProbeAsync(original, Movie(path), ImportProbeDuplicatePolicy.Reject, token: token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MediaFileService(other.Context).CompletePreparedImportProbesAsync([prepared], token));
        await using (var outer = await db.Database.BeginTransactionAsync(token))
            await Assert.ThrowsAsync<InvalidOperationException>(() => files.PrepareImportProbeAsync(original, Movie(path), ImportProbeDuplicatePolicy.Reject, token: token));
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.CompletePreparedImportProbesAsync([prepared], token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State); db.ChangeTracker.Clear();
        prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => files.CompletePreparedImportProbesAsync([prepared], token));
        Assert.Empty(await db.MediaFiles.ToListAsync(token)); Assert.Empty(await other.Context.MediaFiles.ToListAsync(token));
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(0)]
    public async Task Duplicate_policy_is_frozen_and_curated_nonmusic_is_not_reprobed(int policyValue)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var files = new MediaFileService(db); var path = temp.GetPath("movie.mkv");
        var policy = (ImportProbeDuplicatePolicy)policyValue;
        var file = await files.UpsertAsync(new() { Path = path, FileSize = 123 }, token);
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Curated" }; movie.SetDefaultFileId(file.Id);
        db.Add(movie); await db.SaveChangesAsync(token); var revision = movie.Revision; db.ChangeTracker.Clear();
        using var prepared = await files.PrepareImportProbeAsync(await new ProbeConfirmationService(db).ReadImportAsync(new(path), token),
            Movie(path), policy, token: token);
        if (policy == ImportProbeDuplicatePolicy.Reject)
            await Assert.ThrowsAsync<InvalidOperationException>(() => files.CompletePreparedImportProbesAsync([prepared], token));
        else
        {
            var result = Assert.Single(await files.CompletePreparedImportProbesAsync([prepared], token));
            Assert.False(result.HasChanges); Assert.Equal(policy == ImportProbeDuplicatePolicy.Skip, result.Skipped);
            if (policy == ImportProbeDuplicatePolicy.Reuse) { Assert.Equal(movie.Id, result.Item!.Id); Assert.Equal("Curated", result.Item.Name); }
        }
        Assert.Equal(123, await db.MediaFiles.Select(x => x.FileSize).SingleAsync(token));
        Assert.Equal(revision, await db.MediaItems.Select(x => x.Revision).SingleAsync(token));
        Assert.Single(await db.VersionParts.ToListAsync(token)); Assert.False(db.HasPendingChanges);
    }

    private static MediaProbeRequest Movie(string path) => new()
    {
        Media = new() { Kind = MediaItemKind.Movie, Name = "New" }, File = new() { Path = path, FileSize = 456 }
    };
}
