using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class UserMediaStateServiceTests
{
    [Fact]
    public async Task Default_playback_resumes_the_recorded_part_and_clear_returns_to_the_first_part()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var movie = new Movie { Name = "Two parts" };
        var firstPath = Path.GetFullPath("first.mkv"); var secondPath = Path.GetFullPath("second.mkv");
        var first = new MediaFile { Path = firstPath  };
        var second = new MediaFile { Path = secondPath  };
        var version = MediaVersion.ForFile(first.Id);
        var part = new VersionPart { FileId = second.Id, SortOrder = 1 };
        version.Parts.Add(part); movie.Versions.Add(version);
        db.AddRange(movie, first, second); await db.SaveChangesAsync();
        var state = new UserMediaStateService(db);
        Assert.Equal(0L, (await state.SetPartPlaybackPositionAsync(movie.Id, part.Id, TimeSpan.FromSeconds(-2))).PlaybackPositionTicks);
        await state.SetPartPlaybackPositionAsync(movie.Id, part.Id, TimeSpan.FromMinutes(12));
        db.ChangeTracker.Clear();
        var files = new MediaFileService(db);
        Assert.Equal(second.Id, (await files.SelectPlaybackFileAsync(movie.Id))!.Id);
        var playback = Assert.Single(await files.GetPlaybackItemsByPathsAsync([firstPath, secondPath]));
        Assert.Equal(part.Id, playback.VersionPartId);
        Assert.Equal(second.Id, playback.MediaFileId);
        var loaded = await db.Movies.SingleAsync();
        Assert.Equal(first.Id, loaded.GetDefaultFileId());
        Assert.Equal(TimeSpan.FromMinutes(12).Ticks, loaded.GetPlaybackPositionTicks());
        await state.SetPartPlaybackPositionAsync(movie.Id, part.Id, null);
        db.ChangeTracker.Clear();
        Assert.Equal(first.Id, (await files.SelectPlaybackFileAsync(movie.Id))!.Id);
        Assert.Null((await db.Movies.SingleAsync()).GetPlaybackPositionTicks());
    }

    [Fact]
    public async Task Shared_file_versions_keep_separate_resume_state_and_switching_parts_does_not_reuse_position()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var movie = new Movie { Name = "Multipart" };
        var shared = new MediaFile { Path = "shared.mkv"  };
        var next = new MediaFile { Path = "next.mkv"  };
        var first = MediaVersion.ForFile(shared.Id);
        first.Parts.Add(new VersionPart { FileId = next.Id, SortOrder = 1 });
        var second = MediaVersion.ForFile(shared.Id, false);
        movie.Versions.Add(first); movie.Versions.Add(second);
        db.AddRange(movie, shared, next); await db.SaveChangesAsync();
        var revision = movie.Revision;
        var service = new UserMediaStateService(db);
        await service.SetPartPlaybackPositionAsync(movie.Id, first.Parts.Single(part => part.SortOrder == 0).Id, TimeSpan.FromMinutes(10));
        await service.SetPartPlaybackPositionAsync(movie.Id, second.Parts.Single().Id, TimeSpan.FromMinutes(25));
        await service.RecordPartPlayedAsync(movie.Id, first.Parts.Single(part => part.SortOrder == 1).Id);
        db.ChangeTracker.Clear();
        var states = await service.GetManyVersionStatesAsync([first.Id, second.Id]);
        Assert.Null(states.Single(state => state.VersionId == first.Id).PlaybackPositionTicks);
        Assert.Equal(first.Parts.Single(part => part.SortOrder == 1).Id, states.Single(state => state.VersionId == first.Id).PartId);
        Assert.Equal(TimeSpan.FromMinutes(25).Ticks, states.Single(state => state.VersionId == second.Id).PlaybackPositionTicks);
        Assert.Equal(revision, (await db.Movies.SingleAsync()).Revision);
        db.UserMediaVersionStates.Single(state => state.VersionId == first.Id).PartId = second.Parts.Single().Id;
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task User_state_upserts_favorite_rating_and_play_history()
    {
        await using var database = await TestDatabase.CreateAsync();
        var item = new Movie { Name = "Movie" };
        database.Context.Movies.Add(item);
        await database.Context.SaveChangesAsync();
        var service = new UserMediaStateService(database.Context);

        Assert.True((await service.SetFavoriteAsync(item.Id, true)).IsFavorite);
        Assert.Equal(5, (await service.SetUserRatingAsync(item.Id, 5)).UserRating);
        Assert.Null((await service.SetUserRatingAsync(item.Id, 0)).UserRating);


        var playedAt = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        await service.RecordPlayedAsync(item.Id, playedAt: playedAt);
        var state = await service.RecordPlayedAsync(item.Id, playedAt: playedAt.AddMinutes(1));

        Assert.Equal(2, state.PlayCount);
        Assert.Equal(playedAt.AddMinutes(1), state.LastPlayedAt);

        Assert.Equal(item.Id, Assert.Single(await service.GetRecentlyOpenedAsync(10)).ItemId);
        Assert.True(await service.DeleteAsync(item.Id));
        Assert.False(await service.DeleteAsync(item.Id));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public async Task User_state_rejects_out_of_range_ratings(int rating)
    {
        await using var database = await TestDatabase.CreateAsync();
        var item = new Movie { Name = "Movie" };
        database.Context.Movies.Add(item);
        await database.Context.SaveChangesAsync();
        var service = new UserMediaStateService(database.Context);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => service.SetUserRatingAsync(item.Id, rating));
    }

    [Fact]
    public async Task User_state_rejects_unknown_items()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new UserMediaStateService(database.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SetFavoriteAsync(Guid.NewGuid(), true));
    }

    [Fact]
    public async Task File_versions_keep_independent_progress_and_update_media_aggregate()
    {
        await using var database = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Movie" };
        var theatrical = new MediaFile { Path = "C:\\movie.mkv" , FileName = "movie.mkv" };
        var extended = new MediaFile { Path = "C:\\movie-extended.mkv" , FileName = "movie-extended.mkv" };
        movie.ConfigureFileVersion(theatrical.Id, "Theatrical", null, 0);
        movie.ConfigureFileVersion(extended.Id, "Extended", null, 0);
        database.Context.AddRange(movie, theatrical, extended);
        await database.Context.SaveChangesAsync();
        var service = new UserMediaStateService(database.Context);

        await service.SetPartPlaybackPositionAsync(movie.Id, movie.Versions.Single(version => version.Parts.Any(part => part.FileId == theatrical.Id)).Parts.Single().Id, TimeSpan.FromMinutes(10));
        await service.RecordPartPlayedAsync(movie.Id, movie.Versions.Single(version => version.Parts.Any(part => part.FileId == extended.Id)).Parts.Single().Id, TimeSpan.FromMinutes(35), new DateTimeOffset(2026, 8, 19, 1, 0, 0, TimeSpan.Zero));

        var states = await service.GetManyVersionStatesAsync(movie.Versions.Select(version => version.Id).ToArray());
        Assert.Equal(TimeSpan.FromMinutes(10).Ticks, states.Single(state => state.VersionId == movie.Versions.Single(version => version.Parts.Any(part => part.FileId == theatrical.Id)).Id).PlaybackPositionTicks);
        Assert.Equal(TimeSpan.FromMinutes(35).Ticks, states.Single(state => state.VersionId == movie.Versions.Single(version => version.Parts.Any(part => part.FileId == extended.Id)).Id).PlaybackPositionTicks);
        Assert.Equal(1, states.Single(state => state.VersionId == movie.Versions.Single(version => version.Parts.Any(part => part.FileId == extended.Id)).Id).PlayCount);
        Assert.Equal(1, (await service.GetAsync(movie.Id))!.PlayCount);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetPartPlaybackPositionAsync(movie.Id, Guid.NewGuid(), TimeSpan.Zero));
    }
}
