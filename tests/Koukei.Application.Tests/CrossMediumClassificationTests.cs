using Koukei.Application;
using Koukei.Data;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.Application.Services;
using Koukei.Application.Workspaces;
using Koukei.Data.Entities;

namespace Koukei.Application.Tests;

public sealed class CrossMediumClassificationTests
{
    [Fact]
    public async Task Displayed_queue_keeps_audio_video_audio_order_and_explicit_version_identities()
    {
        using var directory = new TempDirectory("mixed-classification-queue");
        var items = new List<PlaybackQueueSelection>();
        foreach (var medium in new[] { MediaLibraryItemKind.Audio, MediaLibraryItemKind.Video, MediaLibraryItemKind.Audio })
        {
            var path = Path.Combine(directory.Path, Guid.NewGuid() + ".media"); await File.WriteAllBytesAsync(path, [1]);
            items.Add(new(Guid.NewGuid(), "Item", path, medium, null, null, null, null, null, Guid.NewGuid(), Guid.NewGuid()));
        }
        var result = await new PlaybackQueueBuilder().BuildDisplayedQueueAsync(items, items[0].Id);
        Assert.Equal(items.Select(i => i.Kind), result.Items.Select(i => i.Kind));
        Assert.Equal(items.Select(i => i.VersionId), result.Items.Select(i => i.VersionId));
        Assert.Equal(items.Select(i => i.VersionPartId), result.Items.Select(i => i.VersionPartId));
    }

    [Fact]
    public void Playback_medium_comes_from_the_version_and_progress_does_not_cross_versions()
    {
        var part = Guid.NewGuid(); var version = Guid.NewGuid();
        var projected = new Koukei.Data.Dtos.MediaLibraryPlaybackItem
        {
            MediaItemId = Guid.NewGuid(), Kind = Koukei.Data.Enums.MediaItemKind.RadioEpisode,
            MediaClass = Koukei.Data.Enums.MediaType.Video, VersionId = version, VersionPartId = part
        };
        var result = MediaBusMapper.ToPlaybackItem(projected, new UserMediaState(), new UserMediaVersionState
            { VersionId = Guid.NewGuid(), PartId = Guid.NewGuid(), PlaybackPositionTicks = TimeSpan.FromMinutes(12).Ticks });
        Assert.Equal(MediaLibraryItemKind.Video, result.Kind);
        Assert.Null(result.PlaybackPosition);
    }

    [Fact]
    public void Draft_restore_preserves_each_versions_detected_medium()
    {
        var group = new MediaImportGroupViewModel { Title = "Podcast", DetectedKind = MediaLibraryItemKind.Audio,
            Category = MediaLibraryCategory.RadioEpisode, PrimaryCategory = "radio_podcasts", IsPrimaryCategoryFromMetadata = true, ContentForm = "podcast_episode" };
        foreach (var medium in new[] { MediaLibraryItemKind.Audio, MediaLibraryItemKind.Video })
        {
            var version = new MediaImportVersionViewModel();
            version.Files.Add(new MediaImportFileViewModel(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".media")) { DetectedKind = medium });
            group.AttachVersion(version);
        }
        var draft = MediaImportGroupDraft.Capture(group);
        Assert.Equal(new[] { MediaLibraryItemKind.Audio, MediaLibraryItemKind.Video }, draft.Versions.Select(v => v.MediaClass));
        var restored = draft.Restore();
        Assert.True(restored.IsPrimaryCategoryFromMetadata);
        Assert.Equal("radio_podcasts", restored.PrimaryCategory);
        Assert.Equal(new[] { MediaLibraryItemKind.Audio, MediaLibraryItemKind.Video }, restored.Versions.Select(v => v.Files.Single().DetectedKind));
    }
    [Fact]
    public async Task Explicit_cross_medium_import_and_playlist_keep_one_identity_and_version_medium()
    {
        using var directory = new TempDirectory("podcast-versions");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        MediaImportCommitRequest Request(MediaLibraryItemKind medium, Guid? target = null) => new()
        {
            Title = "One podcast", DetectedKind = medium, Category = MediaLibraryCategory.RadioEpisode,
            PrimaryCategory = "radio_podcasts", ContentForm = "podcast_episode", ExistingMediaItemId = target,
            DuplicateResolution = target is null ? MediaImportDuplicateResolution.CreateNew : MediaImportDuplicateResolution.AttachAsVersion,
            VersionDraftId = Guid.NewGuid(), File = new() { Path = Path.Combine(directory.Path, medium + ".media"),
                Streams = [new() { Kind = medium == MediaLibraryItemKind.Audio ? MediaLibraryStreamKind.Audio : MediaLibraryStreamKind.Video, StreamIndex = 0 }] }
        };
        var first = await imports.CommitPreparedAsync(Request(MediaLibraryItemKind.Audio));
        Assert.True(first.HasChanges, first.ErrorMessage);
        var revision = await db.MediaItems.Where(i => i.Id == first.MediaItemId).Select(i => i.Revision).SingleAsync();
        var second = await imports.CommitPreparedAsync(Request(MediaLibraryItemKind.Video, first.MediaItemId) with { ExpectedItemRevision = revision });
        Assert.True(second.HasChanges, second.ErrorMessage); Assert.Equal(first.MediaItemId, second.MediaItemId);
        var repeat = await imports.CommitPreparedAsync(Request(MediaLibraryItemKind.Audio) with
            { PrimaryCategory = "film_tv", ContentForm = "movie", IsPrimaryCategoryFromMetadata = true });
        Assert.Equal(MediaImportCommitStatus.Existing, repeat.Status);
        db.ChangeTracker.Clear();
        var item = Assert.Single(await db.MediaItems.ToListAsync());
        Assert.Equal("radio_podcasts", item.PrimaryCategory);
        Assert.Equal(Koukei.Data.Enums.PrimaryCategoryOrigin.User, item.PrimaryCategoryOrigin);
        Assert.Equal(new[] { Koukei.Data.Enums.MediaType.Video, Koukei.Data.Enums.MediaType.Audio }, item.Versions.Select(v => v.MediaClass).Order());
        var selected = item.Versions.Single(v => v.MediaClass == Koukei.Data.Enums.MediaType.Video);
        foreach (var version in item.Versions) version.IsDefault = version.Id == selected.Id;
        await db.SaveChangesAsync();
        var playlists = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
        var playlist = await playlists.CreateAsync("Mixed versions");
        await playlists.AddItemsAsync(playlist.Id, [item.Id], playlist.Revision);
        var row = Assert.Single((await playlists.GetAsync(playlist.Id))!.Items);
        Assert.Equal(MediaLibraryItemKind.Video, row.Kind); Assert.Equal(selected.Id, row.VersionId);
        Assert.Equal(selected.Parts.Single().Id, row.VersionPartId); Assert.Null(row.PlaybackPosition);
    }

}
