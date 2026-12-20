using Koukei.UI.Services;
using static Koukei.UI.Services.ShortcutAction;
using static Koukei.UI.Services.ShortcutModifiers;

namespace Koukei.Application.Tests;

public sealed class ShortcutTests : IDisposable
{
    private readonly TempDirectory _folder = new("shortcuts");
    private ShortcutStore Open() => new(_folder.Path);
    private string FilePath => Path.Combine(_folder.Path, "shortcuts.json");
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void AddressShortcutDoesNotInvalidateOtherSavedKeys()
    {
        File.WriteAllText(FilePath, """{"LoopCancel":{"Key":85,"Modifiers":1},"Mute":{"Key":89,"Modifiers":1}}""");
        var store = Open();
        Assert.Null(store.LoadError);
        Assert.Null(store[LoopCancel]);
        Assert.Equal(new ShortcutGesture('Y', Ctrl), store[Mute]);
        Assert.False(new ShortcutGesture('U', Ctrl).IsAllowed());
    }

    [Fact]
    public void DefaultsAreDistinctAndMatchScopeAndRepeatRules()
    {
        var store = Open();
        var keys = new ShortcutDispatcher(store);
        Assert.Equal(39, ShortcutCatalog.Video.Count);
        foreach (var item in ShortcutCatalog.Video)
        {
            Assert.True(item.Default.IsAllowed());
            Assert.Equal(item, store.Find(item.Default));
            foreach (var mini in new[] { false, true })
            {
                var supported = item.Scope != (mini ? ShortcutScope.Main : ShortcutScope.Mini);
                Assert.Equal(supported ? item.Action : (ShortcutAction?)null, keys.Resolve(item.Default, mini ? ShortcutScope.Mini : ShortcutScope.Main, false));
                Assert.Equal(supported && item.Repeat ? item.Action : (ShortcutAction?)null, keys.Resolve(item.Default, mini ? ShortcutScope.Mini : ShortcutScope.Main, true));
            }
        }
        Assert.False(File.Exists(FilePath));
        Assert.Null(keys.Resolve(new('P'), ShortcutScope.Main, false));
        Assert.Null(keys.Resolve(new('F', Shift), ShortcutScope.Main, false));
    }

    [Fact]
    public void MusicGesturesHaveIndependentHomeAndPlayerScopes()
    {
        var profiles = new ShortcutProfiles(_folder.Path);
        var music = new ShortcutDispatcher(profiles.Music);
        var video = new ShortcutDispatcher(profiles.Video);
        Assert.Equal(23, profiles.Music.Entries.Count);
        foreach (var entry in profiles.Music.Entries)
        {
            var key = entry.Default;
            Assert.True(key.IsAllowed());
            Assert.Equal(entry.Action, music.Resolve(key, ShortcutScope.Music, false));
            var playerOnly = entry.Action is LyricsEarlier or LyricsLater or LyricsReset or SearchLyrics or
                JumpToTime or EditMusicLoop or LoopCancel or SaveMusicPoint;
            Assert.Equal(playerOnly ? (ShortcutAction?)null : entry.Action, music.Resolve(key, ShortcutScope.Home, false));
            var repeated = entry.Action is Rewind or Forward or VolumeUp or VolumeDown or SpeedUp or SpeedDown;
            Assert.Equal(repeated ? entry.Action : (ShortcutAction?)null, music.Resolve(key, ShortcutScope.Music, true));
            Assert.Null(music.Resolve(key, ShortcutScope.Mini, false));
            Assert.Null(video.Resolve(key, ShortcutScope.Music, false));
        }
        Assert.Equal(Shuffle, music.Resolve(new('S'), ShortcutScope.Home, false));
        Assert.Equal(SaveFrame, video.Resolve(new('S'), ShortcutScope.Main, false));
        Assert.Equal(ShowLyrics, music.Resolve(new('L', Ctrl), ShortcutScope.Home, false));
        Assert.Equal(LoopCancel, video.Resolve(new('L', Ctrl), ShortcutScope.Mini, false));
        foreach (var action in new[] { PlayPause, Mute, VolumeUp, VolumeDown, Rewind, Forward })
            Assert.Equal(profiles.Video[action], profiles.Music[action]);
    }

    [Fact]
    public void OldMusicBindingTakesPriorityOverNewFindDefault()
    {
        var key = new ShortcutGesture('F', Ctrl);
        File.WriteAllText(Path.Combine(_folder.Path, "music-shortcuts.json"), """{"Mute":{"Key":70,"Modifiers":1}}""");
        var music = new ShortcutProfiles(_folder.Path).Music;
        Assert.Null(music.LoadError);
        Assert.Null(music[SearchLyrics]);
        Assert.Equal(Mute, music.Find(key)?.Action);
        music.Reset();
        Assert.Equal(SearchLyrics, music.Find(key)?.Action);
    }

    [Fact]
    public void MusicTransfersAndResetsNeverChangeVideoOverrides()
    {
        var profiles = new ShortcutProfiles(_folder.Path);
        var key = new ShortcutGesture('J', Ctrl);
        profiles.Video.Assign(LoopStart, key);
        var saved = File.ReadAllText(FilePath);
        profiles.Music.Assign(PlayPause, key);
        Assert.Throws<InvalidOperationException>(() => profiles.Music.Assign(NextTrack, key));
        profiles.Music.Assign(NextTrack, key, PlayPause);
        var reload = new ShortcutProfiles(_folder.Path);
        Assert.Equal(NextTrack, reload.Music.Find(key)?.Action);
        Assert.Null(reload.Music[PlayPause]);
        Assert.Equal(LoopStart, reload.Video.Find(key)?.Action);
        Assert.Equal(new ShortcutGesture(0x20), reload.Video[PlayPause]);
        reload.Music.Reset();
        Assert.Equal(saved, File.ReadAllText(FilePath));
        Assert.Equal(new ShortcutGesture(0x20), new ShortcutProfiles(_folder.Path).Music[PlayPause]);
    }

    [Fact]
    public void MusicConfigFailureDoesNotLeakIntoVideo()
    {
        var data = Path.Combine(_folder.Path, "music-shortcuts.json");
        File.WriteAllText(data, """{"PlayPause":{"Key":77}}""");
        var profiles = new ShortcutProfiles(_folder.Path);
        Assert.NotNull(profiles.Music.LoadError);
        Assert.Null(profiles.Video.LoadError);
        Assert.Equal(new ShortcutGesture(0x20), profiles.Music[PlayPause]);
        Directory.CreateDirectory(data + ".tmp");
        Assert.ThrowsAny<UnauthorizedAccessException>(() => profiles.Music.Assign(Shuffle, null));
        profiles.Video.Assign(PlayPause, new('U'));
        Assert.Equal(Shuffle, profiles.Music.Find(new('S'))?.Action);
        Assert.Equal(new ShortcutGesture('U'), Open()[PlayPause]);
    }

    [Fact]
    public void TransferPersistsBothChangesAndResetDiscardsOverrides()
    {
        var store = Open();
        var changes = 0;
        store.Changed += (_, _) => changes++;
        var jump = new ShortcutGesture('G', Ctrl);
        Assert.Throws<InvalidOperationException>(() => store.Assign(LoopStart, jump));
        Assert.Throws<InvalidOperationException>(() => store.Assign(LoopStart, jump, Mute));
        Assert.Equal(0, changes);
        Assert.Equal(JumpToTime, store.Find(jump)?.Action);
        store.Assign(LoopStart, jump, JumpToTime);
        Assert.Equal(1, changes);
        var loaded = Open();
        Assert.Null(loaded.LoadError);
        Assert.Null(loaded[JumpToTime]);
        Assert.Null(loaded.Find(new(0xDB, Ctrl)));
        Assert.Equal(LoopStart, loaded.Find(jump)?.Action);
        Assert.DoesNotContain("LoopEnd", File.ReadAllText(FilePath));
        Assert.Throws<InvalidOperationException>(() => loaded.Assign(JumpToTime, jump));
        loaded.Assign(JumpToTime, jump, LoopStart);
        Assert.Null(Open()[LoopStart]);
        loaded.Reset();
        Assert.Equal("{}", File.ReadAllText(FilePath));
        Assert.Equal("Ctrl+[", Open()[LoopStart].ToString());
    }

    [Fact]
    public void ExistingVideoBindingsWinOverSubtitleDefaults()
    {
        File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(new
        {
            PlayPause = new ShortcutGesture(0x26, Ctrl),
            LoopStart = new ShortcutGesture(0xBC, Ctrl),
            LoopEnd = new ShortcutGesture(0xBE, Ctrl | Shift),
            Mute = new ShortcutGesture(0x08, Ctrl | Shift)
        }));
        var store = Open();
        Assert.Null(store.LoadError);
        Assert.Null(store[SubtitleUp]);
        Assert.Null(store[SubtitleLeft]);
        Assert.Null(store[SecondarySubtitleRight]);
        Assert.Equal(LoopStart, store.Find(new(0xBC, Ctrl))?.Action);
        Assert.Equal(LoopEnd, store.Find(new(0xBE, Ctrl | Shift))?.Action);
        Assert.Null(store[SecondarySubtitleReset]);
        Assert.Equal(PlayPause, store.Find(new(0x26, Ctrl))?.Action);
        Assert.Equal(Mute, store.Find(new(0x08, Ctrl | Shift))?.Action);
        Assert.Equal(new ShortcutGesture(0x28, Ctrl), store[SubtitleDown]);
        Assert.Equal(new ShortcutGesture(0x26, Ctrl | Shift), store[SecondarySubtitleUp]);
    }

    [Fact]
    public void SpeedKeysRespectExistingBindingsAndBoundaries()
    {
        File.WriteAllText(FilePath, """{"PlayPause":{"Key":187,"Modifiers":1}}""");
        var store = Open();
        Assert.Null(store.LoadError);
        Assert.Equal(PlayPause, store.Find(new(0xBB, Ctrl))?.Action);
        Assert.Null(store[SpeedUp]);
        Assert.Equal(1.05, PlaybackSpeed.Adjust(1, SpeedUp));
        Assert.Equal(.25, PlaybackSpeed.Adjust(.26, SpeedDown));
        Assert.Equal(4, PlaybackSpeed.Adjust(4, SpeedUp));
        Assert.Equal(1, PlaybackSpeed.Adjust(3.5, SpeedReset));
    }

    [Fact]
    public void RebindingAndClearingAffectAnExistingDispatcher()
    {
        var store = Open();
        var dispatcher = new ShortcutDispatcher(store);
        var key = new ShortcutGesture('K', Ctrl | Shift);
        store.Assign(PlayPause, key);
        Assert.Null(dispatcher.Resolve(new(0x20), ShortcutScope.Main, false));
        Assert.Equal(PlayPause, dispatcher.Resolve(key, ShortcutScope.Mini, false));
        Assert.Equal("Ctrl+Shift+K", Open()[PlayPause].ToString());
        store.Assign(PlayPause, null);
        Assert.Null(dispatcher.Resolve(key, ShortcutScope.Mini, false));
        Assert.Null(Open()[PlayPause]);
    }

    [Fact]
    public void InvalidKeysCannotTakeOverNavigation()
    {
        var store = Open();
        ShortcutGesture[] invalid = [new(0), new(9, Shift), new(0x1b), new(0x11), new('O', Ctrl),
            new(0x73, Alt), new(0x20, Alt), new(0x25, Alt), new(0x2e, Ctrl | Alt), new(0x5b), new(0x20, Ctrl), new('K', (ShortcutModifiers)8)];
        foreach (var gesture in invalid)
            Assert.Throws<ArgumentException>(() => store.Assign(LoopEnd, gesture));
        Assert.False(File.Exists(FilePath));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"PlayPause":{"Key":77}}""")]
    [InlineData("""{"PlayPause":{"Key":9}}""")]
    public void BrokenConfigFallsBackWithoutOverwriting(string content)
    {
        File.WriteAllText(FilePath, content);
        var store = Open();
        Assert.NotNull(store.LoadError);
        Assert.Equal("Space", store[PlayPause].ToString());
        Assert.Equal(content, File.ReadAllText(FilePath));
        store.Reset();
        Assert.Null(store.LoadError);
    }

    [Fact]
    public void FailedSaveKeepsOldIndexAndFile()
    {
        var store = Open();
        store.Assign(Mute, new('U'));
        var notified = false;
        store.Changed += (_, _) => notified = true;
        Directory.CreateDirectory(FilePath + ".tmp");
        Assert.ThrowsAny<UnauthorizedAccessException>(() => store.Assign(LoopStart, new('U'), Mute));
        Assert.False(notified);
        Assert.Equal(Mute, store.Find(new('U'))?.Action);
        Assert.Equal(Mute, Open().Find(new('U'))?.Action);
    }
}
