using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class AudioLyricsPreferenceBoundaryBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Persistence_failure_retries_without_committing_outer_work_or_other_drafts(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("lyrics-preference-boundary");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var file = new MediaFile { Path = Path.Combine(temp.Path, "audio.wav") };
        var audio = new Koukei.Data.Entities.Audio.Audio { Name = "Audio", Versions = [MediaVersion.ForFile(file.Id)] };
        db.AddRange(audio, file); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IAudioLyricsPreferencesBus>();
        var request = new AudioLyricsPreferences(Path.Combine(temp.Path, "chosen.lrc"), 500);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectLyricsBus BEFORE INSERT ON UserMediaFileStates BEGIN SELECT RAISE(ABORT, 'lyrics failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.SaveAsync(file.Id, request, token));
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(new(), await bus.GetAsync(file.Id, token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectLyricsBus", token);
        await bus.SaveAsync(file.Id, request, token); Assert.Equal(request, await bus.GetAsync(file.Id, token));
        Assert.Equal(audio.Revision, await db.MediaItems.Where(x => x.Id == audio.Id).Select(x => x.Revision).SingleAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(new(), await bus.GetAsync(file.Id, token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        var persisted = await bus.GetAsync(file.Id, token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.SaveAsync(file.Id, new(null, -500), token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State);
        Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == draft.Id, token));
        Assert.Equal(persisted, await bus.GetAsync(file.Id, token));
    }
}
