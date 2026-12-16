using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.UI.Services;
using KoukeiSonar.Exchange;

namespace Koukei.Application.Tests;

public sealed class PlayerOptionsTests
{
    [Theory]
    [InlineData("1:02:03", 3723)]
    [InlineData("05：11", 311)]
    [InlineData("65", 65)]
    [InlineData("01:60", -1)]
    [InlineData("02:00:00", -1)]
    [InlineData("-1", -1)]
    public void ParsesOnlyReachableTimes(string input, int expected)
    {
        Assert.Equal(expected >= 0, PlaybackTime.TryParse(input, 4000, out var seconds));
        if (expected >= 0) Assert.Equal(expected, seconds);
    }

    [Fact]
    public void InterruptedWriteRestoresLastCommittedPreferencesAndInheritsMissingDefaults()
    {
        using var temp = new TempDirectory("interrupted");
        var file = Path.Combine(temp.Path, "player-preferences.json");
        File.WriteAllText(file, """{"SeekSeconds":30,"ResumeVideo":false}""");
        File.WriteAllText(file + ".tmp", """{"SeekSeconds":""");
        using (var store = new PlayerOptionStore(temp.Path))
        {
            Assert.Equal(30, store.Current.SeekSeconds);
            Assert.False(store.Current.ResumeVideo);
            Assert.True(store.Current.ResumeAudio);
            Assert.False(store.Current.FixedExclusiveRate);
            store.Update(o => o with { RestoreQueue = true, Gapless = true, FixedExclusiveRate = true });
        }
        using var restored = new PlayerOptionStore(temp.Path);
        Assert.True(restored.Current.RestoreQueue);
        Assert.True(restored.Current.FixedExclusiveRate);
        Assert.Equal(30, restored.Current.SeekSeconds);
        Assert.False(File.Exists(file + ".tmp"));
    }

    [Fact]
    public void FailingPreferenceWriteLeavesPreviousSelectionIntact()
    {
        using var temp = new TempDirectory("unwritable");
        using var store = new PlayerOptionStore(temp.Path);
        store.Update(o => o with { SeekSeconds = 5 });
        Directory.CreateDirectory(Path.Combine(temp.Path, "player-preferences.json.tmp"));
        Assert.ThrowsAny<Exception>(() => store.Update(o => o with { SeekSeconds = 15 }));
        Assert.Equal(5, store.Current.SeekSeconds);
        using var restored = new PlayerOptionStore(temp.Path);
        Assert.Equal(5, restored.Current.SeekSeconds);
    }

    [Fact]
    public void FolderIsShallowAndSortedByNumber()
    {
        using var temp = new TempDirectory("folder");
        var names = new[] { "日落.S01E10.mkv", "日落.S01E02.mkv", "日落.S02E03.mkv", "notes.txt" };
        foreach (var name in names) File.WriteAllText(Path.Combine(temp.Path, name), "");
        Directory.CreateDirectory(Path.Combine(temp.Path, "sub"));
        File.WriteAllText(Path.Combine(temp.Path, "sub", "hidden.mkv"), "");
        var sorted = LocalMediaFiles.InFolder(temp.Path, path => path.EndsWith(".mkv", StringComparison.Ordinal));
        Assert.Equal(new[] { names[1], names[0], names[2] }, sorted.Select(Path.GetFileName));
        Assert.True(LocalMediaFiles.LaterEpisode(names[1], names[0]));
        Assert.False(LocalMediaFiles.LaterEpisode(names[1], names[2]));
        Assert.False(LocalMediaFiles.LaterEpisode("A01.mkv", "B02.mkv"));
    }

    [Fact]
    public void LocaleAndSidecarLanguageTagsMatchOnlyRequestedType()
    {
        var audio = new Koukei.Video.VideoTrackInfo(1, Koukei.Video.VideoTrackType.Audio, null, "jpn", null, false);
        var sub = new Koukei.Video.VideoTrackInfo(2, Koukei.Video.VideoTrackType.Subtitle, null, "und", null, false, ExternalPath: "movie.zh-Hans.srt");
        Assert.Equal(audio, TrackLanguage.Find([audio, sub], audio.Type, "ja"));
        Assert.Equal(sub, TrackLanguage.Find([audio, sub], sub.Type, "zh"));
        Assert.Null(TrackLanguage.Find([audio, sub], sub.Type, "ja"));
    }

    [Fact]
    public void KeepsSeparateControlsAndForgetsDisabledFields()
    {
        using var temp = new TempDirectory("settings");
        using (var store = new PlayerOptionStore(temp.Path))
        {
            store.Remember(true, new(25, true, 1.25));
            store.Remember(false, new(45, false, 2));
        }
        using (var store = new PlayerOptionStore(temp.Path))
        {
            Assert.Equal(new TransportOptions(25, true, 1), store.Current.Audio);
            Assert.Equal(new TransportOptions(45, false, 1), store.Current.Video);
            store.Update(o => o with { RememberSpeed = true, RememberVolume = false });
            store.Remember(false, new(30, true, 1.5));
        }
        using var read = new PlayerOptionStore(temp.Path);
        Assert.Equal(new TransportOptions(100, false, 1.5), read.Current.Video);
    }

    [Fact]
    public async Task ForgetAndOptOutSurvivePendingSaves()
    {
        using var temp = new TempDirectory("history");
        using var store = new PlayerOptionStore(temp.Path);
        var history = new PlayerHistory(new PlaybackExchange(temp.Path), store, temp.Path);
        var item = new PlaybackQueueEntry(null, "song", Path.Combine(temp.Path, "a.wav"), MediaLibraryItemKind.Audio);
        await history.StartedAsync(item, null);
        Assert.Single(history.ReadRecent());
        await history.ForgetAsync(item.FilePath);
        await history.PositionChangedAsync(item, TimeSpan.FromSeconds(44), false);
        Assert.Empty(history.ReadRecent());
        await history.StartedAsync(item, null);
        await history.ClearRecentAsync();
        await history.PositionChangedAsync(item, null, true);
        Assert.Empty(history.ReadRecent());
        await history.ChangeTrackingAsync(() => store.Update(o => o with { RecordHistory = false }));
        await history.StartedAsync(item, null);
        Assert.Empty(history.ReadRecent());
        store.Update(o => o with { RecordHistory = true });
        await history.StartedAsync(item, null);
        await history.RemoveUnavailableAsync();
        Assert.Empty(history.ReadRecent());
    }

    [Fact]
    public void TrimUsesCompletedIdentitiesEvenWhenShuffled()
    {
        var state = new PlaybackQueueState();
        PlaybackQueueEntry Item() => new(null, "same", "same.wav", MediaLibraryItemKind.Audio);
        var entries = new[] { Item(), Item(), Item(), Item() };
        state.Replace(entries, 1);
        state.SetOptions(true, AudioRepeatMode.All);
        state.MarkPlayed(entries[3].QueueEntryId);
        Assert.True(state.Trim(false));
        Assert.Equal(3, state.Rows.Length);
        Assert.Equal(entries[1], state.Current);
        Assert.True(state.Trim(true));
        Assert.Equal(entries[1].QueueEntryId, Assert.Single(state.Rows).QueueEntryId);
    }
}
