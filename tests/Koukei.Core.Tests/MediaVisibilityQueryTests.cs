using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class MediaVisibilityQueryTests
{
    [Fact]
    public async Task Default_visibility_retains_fileless_missing_and_mixed_works_but_hides_fully_excluded_works()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("visibility.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var excluded = new MediaFile { Path = temp.GetPath("excluded.mkv"), Availability = MediaFileAvailability.Excluded };
        var missing = new MediaFile { Path = temp.GetPath("missing.mkv"), Availability = MediaFileAvailability.Missing };
        var available = new MediaFile { Path = temp.GetPath("available.mkv"), Availability = MediaFileAvailability.Available };
        var fileless = new Movie { Name = "No versions" };
        var emptyVersion = new Movie { Name = "Empty version", Versions = [new()] };
        var hidden = new Movie { Name = "Only-hidden-target", Versions = [MediaVersion.ForFile(excluded.Id)] };
        var mixed = new Movie { Name = "Mixed", Versions = [MediaVersion.ForFile(excluded.Id), MediaVersion.ForFile(available.Id, false)] };
        var absent = new Movie { Name = "Missing", Versions = [MediaVersion.ForFile(missing.Id)] };
        var mixedMissing = new Movie { Name = "Excluded and missing", Versions = [MediaVersion.ForFile(excluded.Id), MediaVersion.ForFile(missing.Id, false)] };
        db.AddRange(excluded, missing, available, fileless, emptyVersion, hidden, mixed, absent, mixedMissing);
        var stateIds = new List<Guid>();
        foreach (var availability in new[] { -1, 0, 1, 2, 4 })
        {
            var file = new MediaFile { Path = temp.GetPath($"state-{availability}.mkv"), Availability = (MediaFileAvailability)availability };
            var item = new Movie { Name = $"State {availability}", Versions = [MediaVersion.ForFile(file.Id)] };
            db.AddRange(file, item); stateIds.Add(item.Id);
        }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        var visible = await service.SearchAsync(new());
        Assert.Equal(5 + stateIds.Count, visible.TotalCount);
        Assert.Equal(new[] { fileless.Id, emptyVersion.Id, mixed.Id, absent.Id, mixedMissing.Id }.Concat(stateIds).Order(), visible.Items.Select(item => item.Id).Order());
        var paged = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await service.SearchAsync(new() { Cursor = cursor, Take = 2 });
            Assert.Equal(visible.TotalCount, page.TotalCount);
            paged.AddRange(page.Items.Select(item => item.Id));
            cursor = page.NextCursor;
            Assert.True(paged.Count <= visible.TotalCount);
        } while (cursor is not null);
        Assert.Equal(visible.Items.Select(item => item.Id), paged);
        var excludedOnly = await service.SearchAsync(new() { Availability = MediaItemAvailability.Excluded });
        Assert.Equal(new[] { hidden.Id, mixed.Id, mixedMissing.Id }.Order(), excludedOnly.Items.Select(item => item.Id).Order());
        var empty = await service.SearchAsync(new() { SearchText = "Only-hidden-target" });
        Assert.Equal(0, empty.TotalCount); Assert.Empty(empty.Items); Assert.Null(empty.NextCursor);
    }
}
