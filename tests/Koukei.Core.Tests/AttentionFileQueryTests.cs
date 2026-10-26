using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class AttentionFileQueryTests
{
    [Fact]
    public async Task Shared_anchor_keeps_group_ties_and_survives_deletion_without_offset_or_recount()
    {
        using var temp = new TempDirectory(); var capture = new Capture();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(SqliteTestDatabase.CreateConnectionString(temp.GetPath("anchors.db")))
            .AddInterceptors(capture).Options);
        await db.Database.MigrateAsync();
        var movie = new Koukei.Data.Entities.Video.Video { Name = "same" };
        db.Add(movie); await db.SaveChangesAsync();
        var stamp = movie.DateLastSaved ?? DateTimeOffset.MinValue;
        var file = new MediaFile { Path = temp.GetPath("same"), FileName = "same", LastProbeAt = stamp, ProbeStatus = MediaFileProbeStatus.Failed };
        db.Add(file); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var files = new MediaFileService(db); var organization = new MediaOrganizationService(db);
        var anchor = new MediaAttentionAnchor(stamp, "SAME", 1, file.Id);
        capture.Commands.Clear();
        Assert.Empty((await files.SearchAttentionAsync(null, 60, after: anchor, knownTotal: 1)).Items);
        Assert.Equal(movie.Id, Assert.Single((await organization.SearchAttentionAsync(null, 60, after: anchor, knownTotal: 1)).Items).ItemId);
        Assert.All(capture.Commands, sql => { Assert.DoesNotContain("OFFSET", sql); Assert.DoesNotContain("COUNT(*)", sql); });
        await db.MediaFiles.IgnoreAutoIncludes().Where(row => row.Id == file.Id).ExecuteDeleteAsync();
        Assert.Equal(movie.Id, Assert.Single((await organization.SearchAttentionAsync(null, 60, after: anchor, knownTotal: 1)).Items).ItemId);
        var organizationAnchor = anchor with { Group = 2, Id = movie.Id };
        Assert.Empty((await organization.SearchAttentionAsync(null, 60, after: organizationAnchor, knownTotal: 1)).Items);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => files.SearchAttentionAsync(null, 0));
    }

    [Fact]
    public async Task Organization_attention_counts_without_materializing_and_searches_only_primary_file()
    {
        using var temp = new TempDirectory(); var capture = new Capture();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(SqliteTestDatabase.CreateConnectionString(temp.GetPath("organization.db")))
            .AddInterceptors(capture).Options);
        await db.Database.MigrateAsync();
        var main = new MediaFile { Path = temp.GetPath("作品/primary.mkv") };
        var alternate = new MediaFile { Path = temp.GetPath("alternate.mkv") };
        var generic = new Koukei.Data.Entities.Video.Video { Name = "ＡＢＣ", Versions = [MediaVersion.ForFile(main.Id), MediaVersion.ForFile(alternate.Id, false)] };
        var independent = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Independent" };
        var suggested = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Suggested" };
        var resolved = new Koukei.Data.Entities.Video.Video { Name = "Resolved", PrimaryCategory = "general", PrimaryCategoryOrigin = PrimaryCategoryOrigin.User };
        db.AddRange(main, alternate, generic, independent, suggested, resolved);
        db.MediaOrganizationSuggestions.AddRange(
            new() { Item = independent, SortOrder = 0, Confidence = MediaOrganizationConfidence.None },
            new() { Item = independent, SortOrder = 1, Confidence = MediaOrganizationConfidence.High },
            new() { Item = suggested, SortOrder = 0, Confidence = MediaOrganizationConfidence.Low });
        db.MediaOrganizationResolutions.Add(new() { Item = resolved, Kind = MediaOrganizationResolutionKind.KeepIndependent, DateModified = DateTimeOffset.UtcNow.AddDays(1) });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear(); capture.Commands.Clear(); capture.Files = 0;
        var service = new MediaOrganizationService(db);
        Assert.Equal(2, await service.CountAttentionAsync(null));
        Assert.Single(capture.Commands); Assert.Equal(0, capture.Files);
        Assert.Contains("COUNT(*)", capture.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await service.CountAttentionAsync("abc"));
        Assert.Equal(1, await service.CountAttentionAsync("作品"));
        Assert.Equal(0, await service.CountAttentionAsync("alternate"));
        capture.Commands.Clear(); capture.Files = 0;
        var first = await service.SearchAttentionAsync(null, 1);
        var last = first.Items.Single();
        var second = await service.SearchAttentionAsync(null, 1, after: new(last.DateLastSaved ?? DateTimeOffset.MinValue,
            SqliteSearchIndex.Normalize(last.Name), 2, last.ItemId));
        Assert.Equal(2, first.TotalCount); Assert.Equal(2, second.TotalCount);
        Assert.Equal(new[] { generic.Id, suggested.Id }.Order(), first.Items.Concat(second.Items).Select(item => item.ItemId).Order());
        Assert.Equal(0, capture.Files);
        Assert.Equal(6, capture.Commands.Count);
        Assert.All(capture.Commands, sql =>
        {
            Assert.DoesNotContain("Overview", sql);
            Assert.DoesNotContain("ItemPeople", sql);
            Assert.DoesNotContain("MediaStreams", sql);
            Assert.DoesNotContain("MediaFileMetadataSnapshots", sql);
        });
        var projected = first.Items.Concat(second.Items).Single(item => item.ItemId == suggested.Id);
        Assert.Equal(MediaOrganizationConfidence.Low, projected.Confidence);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Attention_search_counts_in_sql_and_materializes_only_the_requested_page()
    {
        using var temp = new TempDirectory();
        var capture = new Capture();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(SqliteTestDatabase.CreateConnectionString(temp.GetPath("attention.db")))
            .AddInterceptors(capture).Options);
        await db.Database.MigrateAsync();
        var files = Enumerable.Range(0, 241).Select(i => new MediaFile
        {
            Id = Guid.Parse($"00000000-0000-0000-0000-{i + 1:D12}"),
            Path = temp.GetPath($"作品/{i}/ＡＢＣ.mkv"), FileName = "ＡＢＣ.mkv",
            ProbeStatus = MediaFileProbeStatus.Failed,
            DateDiscovered = DateTimeOffset.UnixEpoch.AddDays(i), LastProbeAt = DateTimeOffset.UnixEpoch
        }).ToArray();
        db.AddRange(files);
        db.Add(new MediaFile { Path = temp.GetPath("excluded/ＡＢＣ.mkv"), ProbeStatus = MediaFileProbeStatus.Failed, Availability = MediaFileAvailability.Excluded });
        db.Add(new MediaFile { Path = temp.GetPath("pending/ＡＢＣ.mkv"), ProbeStatus = MediaFileProbeStatus.Pending });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear(); capture.Commands.Clear(); capture.Files = 0; capture.Explain = true;
        var service = new MediaFileService(db);
        var page = await service.SearchAttentionAsync("abc", 60,
            after: new(DateTimeOffset.UnixEpoch, "ABC.MKV", 1, files[179].Id));
        Assert.Equal(241, page.TotalCount); Assert.Equal(60, page.Items.Count); Assert.Equal(0, capture.Files);
        Assert.Equal(files.Skip(180).Take(60).Select(f => f.Id), page.Items.Select(f => f.Id));
        Assert.Equal(2, capture.Commands.Count);
        Assert.Contains("LIMIT", capture.Commands[1], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MediaFilesSearch", capture.Commands[0]);
        Assert.DoesNotContain("MediaStreams", capture.Commands[1]);
        Assert.DoesNotContain("FileIdentity", capture.Commands[1]);
        Assert.DoesNotContain("FileSize", capture.Commands[1]);
        Assert.DoesNotContain("Hash", capture.Commands[1]);
        Assert.DoesNotContain("ContentRevision", capture.Commands[1]);
        Assert.Equal(files[180].Path, page.Items[0].Path);
        Assert.Equal(MediaFileProbeStatus.Failed, page.Items[0].ProbeStatus);
        Assert.Contains(capture.Plans, plan => plan.Contains("IX_MediaFiles_AttentionOrder", StringComparison.Ordinal));
        capture.Commands.Clear(); capture.Files = 0;
        Assert.Equal(241, await service.CountAttentionAsync("作品"));
        Assert.Equal(0, capture.Files); Assert.Single(capture.Commands);
        Assert.Equal(0, await service.CountAttentionAsync("%"));
        Assert.Equal(files[^1].Id, Assert.Single((await service.SearchAttentionAsync(null, 60,
            after: new(DateTimeOffset.UnixEpoch, "ABC.MKV", 1, files[239].Id))).Items).Id);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private sealed class Capture : DbCommandInterceptor, IMaterializationInterceptor
    {
        public List<string> Commands { get; } = [];
        public List<string> Plans { get; } = [];
        public bool Explain;
        public int Files;
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        { if (entity is MediaFile) Files++; return entity; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            if (Explain)
            {
                using var explain = command.Connection!.CreateCommand();
                explain.Transaction = command.Transaction;
                explain.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
                foreach (DbParameter parameter in command.Parameters)
                {
                    var copy = explain.CreateParameter(); copy.ParameterName = parameter.ParameterName; copy.Value = parameter.Value;
                    explain.Parameters.Add(copy);
                }
                using var reader = explain.ExecuteReader();
                while (reader.Read()) Plans.Add(reader.GetString(3));
            }
            return ValueTask.FromResult(result);
        }
    }
}
