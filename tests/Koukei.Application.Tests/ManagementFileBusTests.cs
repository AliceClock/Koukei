using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DataAvailability = Koukei.Data.Enums.MediaFileAvailability;

namespace Koukei.Application.Tests;

/// <summary>The 文件 view: its filters, relocating a missing file and restoring an excluded one.</summary>
public sealed class ManagementFileBusTests
{
    private sealed record Fixture(ServiceProvider Provider, AsyncServiceScope Scope, KoukeiDbContext Db, TempDirectory Temp,
        MediaFile Linked, MediaFile Missing, MediaFile Unlinked, MediaFile Excluded) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Scope.DisposeAsync();
            await Provider.DisposeAsync();
            Temp.Dispose();
        }
    }

    private static async Task<Fixture> CreateAsync(string name, CancellationToken token)
    {
        var temp = new TempDirectory(name);
        var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        MediaFile File(string fileName, DataAvailability availability)
        {
            var path = Path.Combine(temp.Path, fileName);
            System.IO.File.WriteAllBytes(path, [1]);
            return new MediaFile { Path = path, FileName = fileName, Extension = Path.GetExtension(fileName), Availability = availability };
        }
        var linked = File("linked.mkv", DataAvailability.Available);
        var missing = File("missing.mkv", DataAvailability.Missing);
        var unlinked = File("stray-extra.mkv", DataAvailability.Available);
        var excluded = File("sample.mkv", DataAvailability.Excluded);
        db.AddRange(linked, missing, unlinked, excluded,
            new Movie { Name = "Linked", Versions = [MediaVersion.ForFile(linked.Id)] },
            new Movie { Name = "Missing", Versions = [MediaVersion.ForFile(missing.Id)] });
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        System.IO.File.Delete(missing.Path);
        return new Fixture(provider, scope, db, temp, linked, missing, unlinked, excluded);
    }

    [Fact]
    public async Task Filters_and_file_corrections_preserve_identity_and_scope()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreateAsync("management-files-filter", token);
        var bus = fixture.Scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        async Task<Guid[]> Ids(MediaFileSearchQuery query) => (await bus.SearchFilesAsync(query, token)).Items.Select(file => file.Id).ToArray();

        var attentionIds = await Ids(new MediaFileSearchQuery { NeedsAttention = true });
        Assert.Contains(fixture.Missing.Id, attentionIds);
        Assert.Contains(fixture.Unlinked.Id, attentionIds);
        Assert.DoesNotContain(fixture.Linked.Id, attentionIds);
        Assert.DoesNotContain(fixture.Excluded.Id, attentionIds);
        Assert.Equal([fixture.Missing.Id], await Ids(new MediaFileSearchQuery { Availability = MediaAvailability.Missing }));
        Assert.Equal([fixture.Excluded.Id], await Ids(new MediaFileSearchQuery { Availability = MediaAvailability.Excluded }));
        Assert.Equal([fixture.Unlinked.Id], await Ids(new MediaFileSearchQuery { SearchText = "stray" }));
        // A literal underscore or percent sign is searched as text, not as a wildcard.
        Assert.Empty(await Ids(new MediaFileSearchQuery { SearchText = "%" }));

        // Paging carries the filters, so a cursor from one filter cannot be used with another.
        var first = await bus.SearchFilesAsync(new MediaFileSearchQuery { NeedsAttention = true, Take = 1 }, token);
        Assert.NotNull(first.NextCursor);
        await Assert.ThrowsAsync<ArgumentException>(() => bus.SearchFilesAsync(new MediaFileSearchQuery { SearchText = "stray", Cursor = first.NextCursor, Take = 1 }, token));
        var attention = fixture.Scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
        var moved = Path.Combine(fixture.Temp.Path, "moved", "missing.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        await File.WriteAllBytesAsync(moved, [1, 2], token);

        // Another library file already uses this path.
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.RelocateFileAsync(fixture.Missing.Id, fixture.Linked.Path, token));
        await Assert.ThrowsAsync<FileNotFoundException>(() => bus.RelocateFileAsync(fixture.Missing.Id, Path.Combine(fixture.Temp.Path, "nowhere.mkv"), token));

        await bus.RelocateFileAsync(fixture.Missing.Id, moved, token);
        var relocated = await fixture.Db.MediaFiles.AsNoTracking().Include(file => file.StorageRoot).SingleAsync(file => file.Id == fixture.Missing.Id, token);
        Assert.Equal(Path.GetFullPath(moved), relocated.Path);
        Assert.Equal(DataAvailability.Available, relocated.Availability);
        Assert.Null(relocated.MissingSince);
        Assert.Equal(2, relocated.FileSize);
        // The link to its media item is kept.
        Assert.True(await fixture.Db.VersionParts.AnyAsync(part => part.FileId == fixture.Missing.Id, token));

        await attention.RestoreFilesAsync([fixture.Excluded.Id], token);
        Assert.Equal(DataAvailability.Available, await fixture.Db.MediaFiles.Where(file => file.Id == fixture.Excluded.Id).Select(file => file.Availability).SingleAsync(token));
        await attention.ExcludeFilesAsync([fixture.Excluded.Id], token);
        File.Delete(fixture.Excluded.Path);
        await attention.RestoreFilesAsync([fixture.Excluded.Id], token);
        Assert.Equal(DataAvailability.Missing, await fixture.Db.MediaFiles.Where(file => file.Id == fixture.Excluded.Id).Select(file => file.Availability).SingleAsync(token));
    }


}
