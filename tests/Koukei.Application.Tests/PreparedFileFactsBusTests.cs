using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class PreparedFileFactsBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Stale_later_file_is_rejected_before_first_write_without_refreshing_original(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("stale-file-facts");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var a = new MediaFile { Path = Path.Combine(temp.Path, "a.mkv"), FileSize = 100 };
        var b = new MediaFile { Path = Path.Combine(temp.Path, "b.mkv"), FileSize = 200 };
        var movie = new Movie { Name = "Movie", Versions = [new() { IsDefault = true,
            Parts = [new() { File = a, SortOrder = 0 }, new() { File = b, SortOrder = 1 }] }] };
        db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var updates = new List<MediaFileProbeUpdate>
        {
            new() { OriginalConfirmation = await bus.ReadProbeConfirmationAsync(a.Id, movie.Id, cancellationToken: token), MediaItemId = movie.Id, ProbeResult = new() { Path = a.Path, FileSize = 101 } },
            new() { OriginalConfirmation = await bus.ReadProbeConfirmationAsync(b.Id, movie.Id, cancellationToken: token), MediaItemId = movie.Id, ProbeResult = new() { Path = b.Path, FileSize = 201 } }
        };
        using var prepared = await bus.PrepareFileFactsAsync(updates, token); updates.Clear();
        Assert.Equal(new[] { a.Id, b.Id }, prepared.FileIds);
        var changed = await db.MediaFiles.SingleAsync(x => x.Id == b.Id, token); changed.FileSize = 300;
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        // If the first write ran before confirming the second file, this trigger
        // would produce DbUpdateException instead of the expected stale-state error.
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPrematureFactWrite BEFORE UPDATE ON MediaFiles WHEN OLD.FileSize = 100 BEGIN SELECT RAISE(ABORT, 'premature first write'); END", token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.RefreshPreparedFileFactsAsync(prepared, token));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.RefreshPreparedFileFactsAsync(prepared, token));
        Assert.Equal(100, await db.MediaFiles.Where(x => x.Id == a.Id).Select(x => x.FileSize).SingleAsync(token));
        Assert.Equal(300, await db.MediaFiles.Where(x => x.Id == b.Id).Select(x => x.FileSize).SingleAsync(token));
        Assert.Equal(0, changes.Revision); Assert.False(db.HasPendingChanges);
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => bus.RefreshPreparedFileFactsAsync(prepared, token));
        if (outer is not null) await outer.RollbackAsync(token);
    }

    [Fact]
    public async Task Frozen_batch_preserves_streams_and_rejects_drafts_outer_preparation_and_foreign_database()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("frozen-file-facts");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var file = new MediaFile { Path = Path.Combine(temp.Path, "movie.mkv"), FileSize = 100 };
        var movie = new Movie { Name = "Manual" }; movie.SetDefaultFileId(file.Id);
        db.AddRange(file, movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var streams = new List<MediaStreamProbeResult> { new() { Kind = MediaLibraryStreamKind.Video, StreamIndex = 0, Codec = "original" } };
        var updates = new List<MediaFileProbeUpdate> { new()
        {
            OriginalConfirmation = await bus.ReadProbeConfirmationAsync(file.Id, movie.Id, cancellationToken: token),
            MediaItemId = movie.Id, ProbeResult = new() { Path = file.Path, FileSize = 101, Streams = streams }
        } };
        using var prepared = await bus.PrepareFileFactsAsync(updates, token);
        streams.Clear();
        await using (var outer = await db.Database.BeginTransactionAsync(token))
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PrepareFileFactsAsync(updates, token));
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PrepareFileFactsAsync(updates, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.RefreshPreparedFileFactsAsync(prepared, token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State); db.ChangeTracker.Clear();
        await using var foreignServices = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "foreign", "db.sqlite")).BuildServiceProvider();
        await using var foreignScope = foreignServices.CreateAsyncScope();
        await foreignScope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => foreignScope.ServiceProvider.GetRequiredService<IMediaFileBus>().RefreshPreparedFileFactsAsync(prepared, token));
        await bus.RefreshPreparedFileFactsAsync(prepared, token);
        Assert.Equal("original", (await db.MediaStreams.SingleAsync(token)).Codec);
        Assert.Equal(101, (await db.MediaFiles.SingleAsync(token)).FileSize);
        Assert.Equal("Manual", (await db.MediaItems.SingleAsync(token)).Name);
        Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == draft.Id, token));
        Assert.Equal(1, services.GetRequiredService<MediaContentChangeNotifier>().Revision);
    }
}
