using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class CreditConcurrentWriterTests
{
    [Fact]
    public async Task Independent_editors_commit_one_complete_draft_without_losing_person_leaks()
    {
        using var directory = new TempDirectory();
        var path = directory.GetPath("competing.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        var movie = new Movie { Name = "Contended work" };
        await using (var seed = SqliteTestDatabase.CreateContext(path))
        {
            await seed.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
            seed.Add(movie);
            await seed.SaveChangesAsync();
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readers = 0;
        async Task<(Guid PersonId, bool Saved)> EditAsync()
        {
            await using var db = SqliteTestDatabase.CreateContext(path);
            var store = new MediaCreditAssociationStore(db);
            var personId = Guid.NewGuid();
            CreditAssociationEditor editor;
            try
            {
                editor = await store.ReadAsync(movie.Id, token);
                Assert.Equal(movie.Revision, editor.Revision);
                if (Interlocked.Increment(ref readers) == 2) ready.TrySetResult();
                await ready.Task.WaitAsync(token);
            }
            catch (Exception error) { ready.TrySetException(error); throw; }
            try
            {
                await store.SaveAsync(movie.Id, editor.Revision,
                    [new(personId, "Same name", RoleKind.Actor, "Lead", "Stage name"),
                     new(personId, "Same name", RoleKind.Director, "Direction")], token);
                return (personId, true);
            }
            catch (CreditAssociationException error) when (error.Code == "Conflict")
            {
                return (personId, false);
            }
        }
        var outcomes = await Task.WhenAll(Task.Run(EditAsync, token), Task.Run(EditAsync, token)).WaitAsync(token);
        var winner = Assert.Single(outcomes, result => result.Saved);
        var loser = Assert.Single(outcomes, result => !result.Saved);
        await using var check = SqliteTestDatabase.CreateContext(path);
        var saved = await new MediaCreditAssociationStore(check).ReadAsync(movie.Id, token);
        Assert.Equal(movie.Revision + 1, saved.Revision);
        Assert.Equal(2, saved.Credits.Count);
        Assert.All(saved.Credits, credit => Assert.Equal(winner.PersonId, credit.PersonId));
        Assert.Equal("Stage name", saved.Credits.Single(credit => credit.Role == RoleKind.Actor).CreditedAs);
        Assert.Equal(winner.PersonId, (await check.People.SingleAsync(token)).Id);
        Assert.False(await check.People.AnyAsync(person => person.Id == loser.PersonId, token));
        Assert.Equal(MetadataField.People, (await check.MediaMetadataFieldLocks.SingleAsync(token)).Field);
        Assert.Equal(MetadataSourceKind.User, (await check.MediaMetadataFieldSources.SingleAsync(token)).SourceKind);
    }
}
