using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class StorageLocationBusTests
{
    [Fact]
    public async Task Moving_real_files_preserves_versions_parts_attachments_and_resume_after_reopening()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("storage-real-files");
        var original = Path.Combine(temp.Path, "original");
        var moved = Path.Combine(temp.Path, "moved");
        Directory.CreateDirectory(original);
        var files = Enumerable.Range(0, 3).Select(index =>
        {
            var directory = Path.Combine(original, $"part-{index}");
            Directory.CreateDirectory(directory);
            var path = VideoPreviewFixture.Create(directory);
            var subtitle = Path.ChangeExtension(path, ".srt");
            File.WriteAllText(subtitle, $"1\n00:00:00,000 --> 00:00:01,000\nPart {index}\n");
            var file = new MediaFile { Path = path, FileSize = new FileInfo(path).Length };
            file.AttachmentLinks.Add(new FileAttachment
            {
                Role = Koukei.Data.Enums.MediaFileRole.Subtitle,
                AttachmentFile = new MediaFile { Path = subtitle, FileSize = new FileInfo(subtitle).Length }
            });
            return file;
        }).ToArray();
        var primary = new MediaVersion { Name = "Two parts", IsDefault = true,
            Parts = [new() { FileId = files[0].Id, SortOrder = 0 }, new() { FileId = files[1].Id, SortOrder = 1 }] };
        var alternate = MediaVersion.ForFile(files[2].Id, isDefault: false);
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Physical move", Versions = [primary, alternate] };
        var resumePart = primary.Parts.Single(part => part.SortOrder == 1);
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "data.db")).BuildServiceProvider();
        StorageLocation root;
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            root = await scope.ServiceProvider.GetRequiredService<IStorageLocationBus>().RegisterAsync(original, token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            db.AddRange(files); db.Add(movie); await db.SaveChangesAsync(token);
            await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>()
                .SetPartPlaybackPositionAsync(movie.Id, resumePart.Id, TimeSpan.FromSeconds(1), token);
        }
        // Both paths are explicitly owned by this temporary fixture, never user media.
        Assert.Equal(Path.GetFullPath(temp.Path), Path.GetDirectoryName(Path.GetFullPath(original)));
        Assert.Equal(Path.GetFullPath(temp.Path), Path.GetDirectoryName(Path.GetFullPath(moved)));
        Directory.Move(original, moved);
        await using (var scope = provider.CreateAsyncScope())
        {
            var changes = scope.ServiceProvider.GetRequiredService<MediaContentChangeNotifier>();
            var before = changes.Revision;
            var bus = scope.ServiceProvider.GetRequiredService<IStorageLocationBus>();
            var saved = await bus.RelocateFixtureAsync(root.Id, root.Revision, moved, token);
            Assert.Equal(root.Revision + 1, saved.Revision);
            Assert.Equal(before + 1, changes.Revision);
            await Assert.ThrowsAsync<StorageLocationConflictException>(() => bus.RelocateFixtureAsync(root.Id, root.Revision, original, token));
            Assert.Equal(before + 1, changes.Revision);
        }
        await using (var scope = provider.CreateAsyncScope())
        {
            var fileBus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var parts = await fileBus.GetVersionPlaybackAsync(movie.Id, primary.Id, token);
            Assert.Equal(primary.Parts.OrderBy(part => part.SortOrder).Select(part => part.Id), parts.Select(part => part.VersionPartId!.Value));
            var other = Assert.Single(await fileBus.GetVersionPlaybackAsync(movie.Id, alternate.Id, token));
            foreach (var (playback, index) in parts.Append(other).Select((value, index) => (value, index)))
            {
                Assert.Equal(files[index].Id, playback.MediaFileId);
                Assert.Equal(movie.Id, playback.MediaItemId);
                var path = Path.Combine(moved, Path.GetRelativePath(original, files[index].Path));
                Assert.Equal(path, playback.Path);
                Assert.True(File.Exists(playback.Path));
                Assert.False(File.Exists(files[index].Path));
                Assert.Null(await fileBus.GetByPathAsync(files[index].Path, token));
                Assert.Equal(movie.Id, (await fileBus.GetByPathAsync(path, token))!.Id);
                var attachment = Assert.Single(playback.Attachments);
                var expected = files[index].AttachmentLinks.Single();
                Assert.Equal(expected.Id, attachment.AttachmentLinkId);
                Assert.Equal(expected.AttachmentFileId, attachment.Id);
                Assert.Equal(files[index].Id, attachment.OwnerFileId);
                Assert.Equal(Path.ChangeExtension(path, ".srt"), attachment.Path);
                Assert.Contains($"Part {index}", await File.ReadAllTextAsync(attachment.Path, token));
                Assert.Equal(index == 1 ? TimeSpan.FromSeconds(1) : (TimeSpan?)null, playback.PlaybackPosition);
            }
            var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(movie.Id, token);
            Assert.NotNull(detail);
            var expectedFiles = files.SelectMany(file => new[] { file.Id, file.AttachmentLinks.Single().AttachmentFileId });
            Assert.Equal(expectedFiles.Order(), detail.Files.Select(file => file.Id).Order());
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            Assert.Equal(6, await db.MediaFiles.CountAsync(file => file.StorageRootId == root.Id, token));
            Assert.All(await db.MediaFiles.AsNoTracking().ToListAsync(token), file => Assert.Equal(1, file.ContentRevision));
        }
    }

    [Fact]
    public async Task Roots_page_by_sixty_and_relocation_publishes_only_after_commit()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("storage-bus");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        for (var i = 0; i < 61; i++) db.Add(new StorageRoot { Path = Path.Combine(temp.Path, $"root-{i:000}") });
        await db.SaveChangesAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IStorageLocationBus>();
        var first = await bus.GetAsync(cancellationToken: token);
        Assert.Equal(60, first.Items.Count);
        var last = await bus.GetAsync(first.NextCursor, token);
        Assert.Single(last.Items); Assert.Null(last.NextCursor);
        var selected = first.Items[0];
        var notifier = scope.ServiceProvider.GetRequiredService<MediaContentChangeNotifier>();
        var before = notifier.Revision;
        var changed = await bus.RelocateFixtureAsync(selected.Id, selected.Revision, Path.Combine(temp.Path, "moved"), token);
        Assert.Equal(before + 1, notifier.Revision);
        await Assert.ThrowsAsync<StorageLocationConflictException>(() => bus.RelocateFixtureAsync(selected.Id, selected.Revision, selected.Path, token));
        Assert.Equal(before + 1, notifier.Revision);
        Assert.Equal(changed.Path, (await db.StorageRoots.AsNoTracking().SingleAsync(root => root.Id == selected.Id, token)).Path);
    }
}
