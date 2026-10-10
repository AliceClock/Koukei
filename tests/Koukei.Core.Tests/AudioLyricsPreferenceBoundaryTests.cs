using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using AudioEntity = Koukei.Data.Entities.Audio.Audio;

namespace Koukei.Core.Tests;

public sealed class AudioLyricsPreferenceBoundaryTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Insert_or_update_failure_cleans_state_and_preserves_outer_work(bool borrow, bool existing)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var file = new MediaFile { Path = Path.GetFullPath("lyrics.wav") }; var audio = new AudioEntity { Name = "Audio", Versions = [MediaVersion.ForFile(file.Id)] };
        db.AddRange(file, audio); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var store = new AudioLyricsPreferenceStore(db);
        var initial = new AudioLyricsPreferenceValue(null, existing ? 100 : 0);
        if (existing) await store.SaveAsync(file.Id, initial, token);
        var before = await db.UserMediaFileStates.AsNoTracking().Select(x => new { x.MediaFileId, x.PreferredLyricsPath, x.LyricsOffsetMilliseconds, x.DateModified }).ToArrayAsync(token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var trigger = existing
            ? "CREATE TRIGGER RejectLyrics BEFORE UPDATE ON UserMediaFileStates BEGIN SELECT RAISE(ABORT, 'lyrics failure'); END"
            : "CREATE TRIGGER RejectLyrics BEFORE INSERT ON UserMediaFileStates BEGIN SELECT RAISE(ABORT, 'lyrics failure'); END";
        await db.Database.ExecuteSqlRawAsync(trigger, token);
        var request = new AudioLyricsPreferenceValue(Path.GetFullPath("selected.lrc"), 500);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => store.SaveAsync(file.Id, request, token)); Assert.Contains("lyrics failure", error.ToString());
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(before, await db.UserMediaFileStates.AsNoTracking().Select(x => new { x.MediaFileId, x.PreferredLyricsPath, x.LyricsOffsetMilliseconds, x.DateModified }).ToArrayAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectLyrics", token);
        await store.SaveAsync(file.Id, request, token); Assert.Equal(request, await store.GetAsync(file.Id, token));
        Assert.Equal(audio.Revision, await db.MediaItems.Where(x => x.Id == audio.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(file.ContentRevision, await db.MediaFiles.Where(x => x.Id == file.Id).Select(x => x.ContentRevision).SingleAsync(token));
        var savedAt = await db.UserMediaFileStates.Select(x => x.DateModified).SingleAsync(token);
        await store.SaveAsync(file.Id, request, token);
        Assert.Equal(savedAt, await db.UserMediaFileStates.Select(x => x.DateModified).SingleAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(initial, await store.GetAsync(file.Id, token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }

    [Fact]
    public async Task Saving_retains_an_unrelated_draft_and_reading_does_not_save_it()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var file = new MediaFile { Path = Path.GetFullPath("draft-lyrics.wav") }; db.AddRange(file, new AudioEntity { Versions = [MediaVersion.ForFile(file.Id)] });
        await db.SaveChangesAsync(token);
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft); var store = new AudioLyricsPreferenceStore(db);
        Assert.Equal(new(), await store.GetAsync(file.Id, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(file.Id, new(null, 100), token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State);
        Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == draft.Id, token));
        Assert.Empty(await db.UserMediaFileStates.AsNoTracking().ToArrayAsync(token));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Both_audio_validation_and_preference_read_share_a_transaction(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var file = new MediaFile { Path = Path.GetFullPath("read-lyrics.wav") }; db.AddRange(file, new AudioEntity { Versions = [MediaVersion.ForFile(file.Id)] });
        await db.SaveChangesAsync(token);
        var observer = new ReadTransactions();
        await using var audited = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(db.Database.GetDbConnection()).AddInterceptors(observer).Options);
        await using var outer = borrow ? await audited.Database.BeginTransactionAsync(token) : null;
        Assert.Equal(new(), await new AudioLyricsPreferenceStore(audited).GetAsync(file.Id, token));
        Assert.Equal(2, observer.Reads.Count); Assert.Same(observer.Reads[0], observer.Reads[1]);
        Assert.Same(outer, audited.Database.CurrentTransaction);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Unknown_or_non_audio_file_is_rejected_without_state(bool nonAudio)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken); var db = database.Context;
        var file = new MediaFile { Path = Path.GetFullPath("video-lyrics.mkv") };
        if (nonAudio) { db.AddRange(file, new Koukei.Data.Entities.Video.Movie.Movie { Versions = [MediaVersion.ForFile(file.Id)] }); await db.SaveChangesAsync(token); }
        var store = new AudioLyricsPreferenceStore(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetAsync(file.Id, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(file.Id, new(), token));
        Assert.False(db.HasPendingChanges); Assert.Empty(await db.UserMediaFileStates.AsNoTracking().ToArrayAsync(token));
    }

    [Theory]
    [InlineData(-30001)] [InlineData(30001)]
    public async Task Offset_validation_does_not_create_state(int offset)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new AudioLyricsPreferenceStore(database.Context).SaveAsync(Guid.NewGuid(), new(null, offset), token));
        Assert.Empty(await database.Context.UserMediaFileStates.AsNoTracking().ToArrayAsync(token));
    }

    private sealed class ReadTransactions : DbCommandInterceptor
    {
        public List<DbTransaction> Reads { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)) Reads.Add(Assert.IsAssignableFrom<DbTransaction>(command.Transaction));
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
