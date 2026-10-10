using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class UserStateWriteBoundaryTests
{
    [Theory]
    [InlineData("favorite", false)] [InlineData("favorite", true)]
    [InlineData("rating", false)] [InlineData("rating", true)]
    [InlineData("position", false)] [InlineData("position", true)]
    [InlineData("played", false)] [InlineData("played", true)]
    [InlineData("part-played", false)] [InlineData("part-played", true)]
    [InlineData("delete", false)] [InlineData("delete", true)]
    public async Task Failed_state_save_restores_aggregate_and_version_and_retries(string operation, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var file = new MediaFile { Path = Path.GetFullPath("state-test.mkv") };
        var version = MediaVersion.ForFile(file.Id); var item = new Movie { Name = "State", Versions = [version] };
        db.AddRange(item, file); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var service = new UserMediaStateService(db); var partId = version.Parts.Single().Id;
        await service.SetPartPlaybackPositionAsync(item.Id, partId, TimeSpan.FromSeconds(10), token);
        var state = (await service.GetAsync(item.Id, token))!;
        var versionState = Assert.Single(await service.GetManyVersionStatesAsync([version.Id], token));
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var trigger = operation == "delete"
            ? "CREATE TRIGGER RejectUserState BEFORE DELETE ON UserMediaStates BEGIN SELECT RAISE(ABORT, 'state failure'); END"
            : "CREATE TRIGGER RejectUserState BEFORE UPDATE ON UserMediaStates BEGIN SELECT RAISE(ABORT, 'state failure'); END";
        await db.Database.ExecuteSqlRawAsync(trigger, token);
        async Task Save()
        {
            switch (operation)
            {
                case "favorite": await service.SetFavoriteAsync(item.Id, true, token); break;
                case "rating": await service.SetUserRatingAsync(item.Id, 4, token); break;
                case "position": await service.SetPartPlaybackPositionAsync(item.Id, partId, TimeSpan.FromMinutes(5), token); break;
                case "played": await service.RecordPlayedAsync(item.Id, cancellationToken: token); break;
                case "part-played": await service.RecordPartPlayedAsync(item.Id, partId, TimeSpan.FromMinutes(5), cancellationToken: token); break;
                default: await service.DeleteAsync(item.Id, token); break;
            }
        }
        var error = await Assert.ThrowsAsync<DbUpdateException>(Save); Assert.Contains("state failure", error.ToString());
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        var restored = (await service.GetAsync(item.Id, token))!;
        Assert.Equal((state.IsFavorite, state.UserRating, state.PlayCount, state.LastPlayedAt, state.LastOpenedAt),
            (restored.IsFavorite, restored.UserRating, restored.PlayCount, restored.LastPlayedAt, restored.LastOpenedAt));
        var restoredVersion = Assert.Single(await service.GetManyVersionStatesAsync([version.Id], token));
        Assert.Equal((versionState.PartId, versionState.PlaybackPositionTicks, versionState.PlayCount, versionState.LastPlayedAt, versionState.LastOpenedAt, versionState.DateModified),
            (restoredVersion.PartId, restoredVersion.PlaybackPositionTicks, restoredVersion.PlayCount, restoredVersion.LastPlayedAt, restoredVersion.LastOpenedAt, restoredVersion.DateModified));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectUserState", token); await Save();
        Assert.Equal(item.Revision, await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync(token));
        var saved = await service.GetAsync(item.Id, token);
        switch (operation)
        {
            case "favorite": Assert.True(saved!.IsFavorite); break;
            case "rating": Assert.Equal(4, saved!.UserRating); break;
            case "position": Assert.Equal(TimeSpan.FromMinutes(5).Ticks, Assert.Single(await service.GetManyVersionStatesAsync([version.Id], token)).PlaybackPositionTicks); break;
            case "delete": Assert.Null(saved); break;
            default: Assert.Equal(1, saved!.PlayCount); break;
        }
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            var rolledBack = (await service.GetAsync(item.Id, token))!;
            Assert.Equal((state.IsFavorite, state.UserRating, state.PlayCount, state.LastPlayedAt, state.LastOpenedAt),
                (rolledBack.IsFavorite, rolledBack.UserRating, rolledBack.PlayCount, rolledBack.LastPlayedAt, rolledBack.LastOpenedAt));
        }
    }

    [Fact]
    public async Task All_state_writers_retain_unrelated_drafts()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var item = new Movie { Name = "Draft" }; db.Add(item); await db.SaveChangesAsync(token);
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        var service = new UserMediaStateService(db);
        foreach (var operation in new[] { "favorite", "rating", "position", "played", "part-played", "delete" })
        {
            async Task Save()
            {
                switch (operation)
                {
                    case "favorite": await service.SetFavoriteAsync(item.Id, true, token); break;
                    case "rating": await service.SetUserRatingAsync(item.Id, 4, token); break;
                    case "position": await service.SetPartPlaybackPositionAsync(item.Id, Guid.NewGuid(), TimeSpan.Zero, token); break;
                    case "played": await service.RecordPlayedAsync(item.Id, cancellationToken: token); break;
                    case "part-played": await service.RecordPartPlayedAsync(item.Id, Guid.NewGuid(), cancellationToken: token); break;
                    default: await service.DeleteAsync(item.Id, token); break;
                }
            }
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(Save); Assert.Contains("pending edits", failure.Message);
            Assert.Equal(EntityState.Added, db.Entry(draft).State);
            Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == draft.Id, token));
            Assert.Empty(await db.UserMediaStates.AsNoTracking().ToArrayAsync(token));
        }
    }
}
