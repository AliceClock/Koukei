using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class AudioLyricsPreferencesBusTests
{
    [Fact]
    public async Task Sidecar_editor_publishes_only_committed_changes_and_rejects_a_stale_draft()
    {
        using var temp = new TempDirectory("sidecar-editor");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var audio = new Koukei.Data.Entities.Audio.Audio { Name = "Audio" };
        var file = new MediaFile { Path = Path.Combine(temp.Path, "audio.wav")  };
        audio.ConfigureFileVersion(file.Id, null, null, 0);
        db.AddRange(audio, file); await db.SaveChangesAsync();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var notifier = scope.ServiceProvider.GetRequiredService<MediaContentChangeNotifier>();
        var beforeNotification = notifier.Revision;
        var state = await bus.GetAttachmentEditStateAsync(file.Id);
        await bus.SetSidecarAsync(state, Koukei.Application.Models.MediaFileRole.Lyrics, Path.Combine(temp.Path, "chosen.lrc"));
        Assert.Equal(beforeNotification + 1, notifier.Revision);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.SetSidecarAsync(state,
            Koukei.Application.Models.MediaFileRole.Lyrics, Path.Combine(temp.Path, "stale.lrc")));
        Assert.Equal(beforeNotification + 1, notifier.Revision);
        Assert.False(await db.MediaFiles.AnyAsync(x => x.Path == Path.Combine(temp.Path, "stale.lrc")));
        var latest = await bus.GetAttachmentEditStateAsync(file.Id);
        await bus.SetSidecarAsync(latest, Koukei.Application.Models.MediaFileRole.Lyrics, null);
        Assert.Empty(await db.FileAttachments.ToListAsync());
        Assert.Equal(2, await db.MediaFiles.CountAsync());
        var revision = await db.MediaItems.AsNoTracking().Where(x => x.Id == audio.Id).Select(x => x.Revision).SingleAsync();
        var beforeDetach = notifier.Revision;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => bus.DetachFileAsync(audio.Id, file.Id, revision - 1));
        Assert.Equal(beforeDetach, notifier.Revision);
        Assert.Equal(revision + 1, await bus.DetachFileAsync(audio.Id, file.Id, revision));
        Assert.Equal(beforeDetach + 1, notifier.Revision);
        Assert.Empty(await db.VersionParts.ToListAsync());
        Assert.Equal(2, await db.MediaFiles.CountAsync());
    }

    [Fact]
    public async Task Registering_shared_lyrics_keeps_one_file_and_two_independent_owner_links()
    {
        using var temp = new TempDirectory("shared-lyrics");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var first = new Koukei.Data.Entities.Audio.Audio { Name = "First" };
        var second = new Koukei.Data.Entities.Audio.Audio { Name = "Second" };
        MediaFile File(Koukei.Data.Entities.Audio.Audio item, string name) => new()
        {
            Path = Path.Combine(temp.Path, name)
            
        };
        var firstFile = File(first, "first.wav"); var secondFile = File(second, "second.wav");
        first.ConfigureFileVersion(firstFile.Id, null, null, 0);
        second.ConfigureFileVersion(secondFile.Id, null, null, 0);
        context.AddRange(first, second, firstFile, secondFile); await context.SaveChangesAsync();
        var lyrics = Path.Combine(temp.Path, "shared.lrc");
        await System.IO.File.WriteAllTextAsync(lyrics, "[00:01]Shared lyrics");
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var firstResult = await bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), first.Id, lyrics, Koukei.Application.Models.MediaFileRole.Lyrics, firstFile.Id);
        var secondResult = await bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), second.Id, lyrics, Koukei.Application.Models.MediaFileRole.Lyrics, secondFile.Id);
        Assert.Equal(firstResult.Id, secondResult.Id);
        Assert.Equal(firstFile.Id, firstResult.OwnerFileId);
        Assert.Equal(secondFile.Id, secondResult.OwnerFileId);
        context.ChangeTracker.Clear();
        Assert.Equal(2, await context.FileAttachments.CountAsync(x => x.AttachmentFileId == firstResult.Id));

    }

    [Fact]
    public async Task Preferences_are_file_specific_persistent_and_do_not_overwrite_playback_or_attachments()
    {
        using var temp = new TempDirectory("lyrics-preferences");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "koukei.db")).BuildServiceProvider();
        Guid firstId, secondId, attachmentId;
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
            var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            var audio = new Koukei.Data.Entities.Audio.Audio { Name = "Two versions" };
            MediaFile File(string name) => new() { Path = Path.Combine(temp.Path, name)  };
            var first = File("original.wav"); var second = File("remaster.wav"); var attachment = File("original.lrc");
            first.AttachmentLinks.Add(new Koukei.Data.Entities.FileAttachment { OwnerFile = first, AttachmentFile = attachment, Role = Koukei.Data.Enums.MediaFileRole.Lyrics });
            audio.ConfigureFileVersion(first.Id, "Original", null, 0);
            audio.ConfigureFileVersion(second.Id, "Remaster", null, 0);
            var version = audio.Versions.Single(value => value.Parts.Any(part => part.FileId == first.Id));
            version.UserState = new() { Part = version.Parts.Single(), PlaybackPositionTicks = 123, PlayCount = 7 };
            context.AddRange(audio, first, second, attachment); await context.SaveChangesAsync();
            firstId = first.Id; secondId = second.Id; attachmentId = attachment.Id;
            var bus = scope.ServiceProvider.GetRequiredService<IAudioLyricsPreferencesBus>();
            await bus.SaveAsync(firstId, new(Path.Combine(temp.Path, "chosen.lrc"), 1500));
            await bus.SaveAsync(secondId, new(null, -500));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => bus.SaveAsync(firstId, new(null, 30001)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.SaveAsync(attachmentId, new()));
        }
        await using (var scope = provider.CreateAsyncScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IAudioLyricsPreferencesBus>();
            Assert.Equal(1500, (await bus.GetAsync(firstId)).OffsetMilliseconds);
            Assert.Equal(-500, (await bus.GetAsync(secondId)).OffsetMilliseconds);
            await bus.SaveAsync(firstId, new());
            Assert.Null((await bus.GetAsync(firstId)).PreferredLyricsPath);
            Assert.Equal(-500, (await bus.GetAsync(secondId)).OffsetMilliseconds);
            var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            var state = await context.UserMediaVersionStates.AsNoTracking().SingleAsync(s => s.Part.FileId == firstId);
            Assert.Equal(123, state.PlaybackPositionTicks); Assert.Equal(7, state.PlayCount);
            Assert.Equal(firstId, (await context.FileAttachments.SingleAsync(f => f.AttachmentFileId == attachmentId)).OwnerFileId);
        }
    }
}
