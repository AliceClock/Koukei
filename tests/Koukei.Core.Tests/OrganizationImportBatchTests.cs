using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using AudioItem = Koukei.Data.Entities.Audio.Audio;

namespace Koukei.Core.Tests;

public sealed class OrganizationImportBatchTests
{
    [Fact]
    public async Task Import_prefetches_discovered_files_and_ownership_in_batches_and_retries_atomically()
    {
        using var directory = new TempDirectory();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new AdoptionObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var discovered = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var files = Enumerable.Range(0, 401).Select(i => new MediaFile
        {
            Path = directory.GetPath("file-" + i + ".flac"), DateDiscovered = discovered,
            FileSize = 1000 + i, Hash = "hash-" + i, FileIdentity = "identity-" + i,
            Container = "old", FileModifiedAt = discovered
        }).ToArray();
        foreach (var file in files) file.MediaStreams.Add(new AudioStreamInfo { MediaFile = file, Codec = "old", SampleRate = 32000 });
        db.AddRange(files);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var paths = files.Select(file => file.Path).Append(directory.GetPath("new.flac")).ToArray();
        var items = paths.Select((path, i) => new AudioItem { Name = "Track " + i }.WithMediaFile(path, container: "flac")).ToArray();
        foreach (var item in items) item.PrimaryFile().MediaStreams.Add(new AudioStreamInfo
            { MediaFile = item.PrimaryFile(), Codec = "flac", SampleRate = 48000 });
        var request = new MediaOrganizationImportPreviewRequest
        {
            Items = items.Select(item => item.ToProbeRequest()).ToArray(),
            Organization = new()
            {
                Assignments = items.Select(item => new MediaOrganizationAssignment
                    { ItemId = item.Id, TargetKind = MediaItemKind.AudioRecording }).ToArray()
            }
        };
        var service = new MediaOrganizationService(db);
        var preview = await service.PreviewImportAsync(request);
        Assert.Equal(402, preview.ValidCount);
        observer.Reset(failSecondOwnership: true);
        await Assert.ThrowsAsync<InjectedFailure>(() => service.CommitImportAsync(new()
            { PreviewRequest = request, PreviewToken = preview.PreviewToken }));
        observer.Reset();
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(0, await db.MediaItems.IgnoreAutoIncludes().CountAsync());
        Assert.Equal(0, await db.VersionParts.CountAsync());
        Assert.Equal(401, await db.MediaFiles.CountAsync());
        Assert.All(await db.MediaFiles.AsNoTracking().ToListAsync(), file =>
        {
            Assert.Equal("old", file.Container);
            Assert.Equal(discovered, file.DateDiscovered);
        });
        observer.Reset();
        var result = await service.CommitImportAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        Assert.Equal(402, result.CommittedCount);
        Assert.Equal(8, observer.FileReads);
        Assert.Equal(2, observer.OwnershipReads);
        db.ChangeTracker.Clear();
        Assert.Equal(402, await db.MediaFiles.CountAsync());
        var parts = await db.VersionParts.AsNoTracking().Select(part => new { part.Version.ItemId, part.FileId })
            .ToDictionaryAsync(part => part.ItemId);
        var persistedFiles = await db.MediaFiles.AsNoTracking().Include(file => file.MediaStreams).ToDictionaryAsync(file => file.Id);
        Assert.Equal(402, parts.Count);
        for (var i = 0; i < files.Length; i++)
        {
            var adopted = persistedFiles[parts[items[i].Id].FileId];
            Assert.Equal(files[i].Id, adopted.Id);
            Assert.Equal(discovered, adopted.DateDiscovered);
            Assert.Equal(1000 + i, adopted.FileSize);
            Assert.Equal("hash-" + i, adopted.Hash);
            Assert.Equal("identity-" + i, adopted.FileIdentity);
            Assert.Equal(discovered, adopted.FileModifiedAt);
            Assert.Equal(paths[i], adopted.Path);
            var stream = Assert.IsType<AudioStreamInfo>(Assert.Single(adopted.MediaStreams));
            Assert.Equal("flac", stream.Codec);
            Assert.Equal(48000, stream.SampleRate);
        }
        Assert.DoesNotContain(parts[items[^1].Id].FileId, files.Select(file => file.Id));
        Assert.Equal(402, await db.MediaOrganizationEvidences.CountAsync());
    }
    private sealed class InjectedFailure : Exception;
    private sealed class AdoptionObserver : DbCommandInterceptor
    {
        public int FileReads;
        public int OwnershipReads;
        private bool failSecondOwnership;
        public void Reset(bool failSecondOwnership = false)
        { FileReads = 0; OwnershipReads = 0; this.failSecondOwnership = failSecondOwnership; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("Koukei import: discovered file batch", StringComparison.Ordinal)) FileReads++;
            if (command.CommandText.Contains("Koukei import: discovered ownership batch", StringComparison.Ordinal))
            {
                OwnershipReads++;
                if (failSecondOwnership && OwnershipReads == 2) throw new InjectedFailure();
            }
            return ValueTask.FromResult(result);
        }
    }
}
