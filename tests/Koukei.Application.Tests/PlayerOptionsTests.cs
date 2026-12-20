using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.UI.Services;
using KoukeiSonar.Exchange;

namespace Koukei.Application.Tests;

public sealed class PlayerOptionsTests
{
    [Fact]
    public void PortablePlaybackPreservesPrivateStateAndRejectsInvalidValues()
    {
        var source = new PlayerOptions { SeekSeconds = 30, ReplayGain = 2, LyricSize = 22, VideoDevice = "private-device" };
        var local = new PlayerOptions { HideSystemMediaDetails = true, RecordHistory = false, VideoDevice = "local" };
        source = source with { VideoColor = source.VideoColor.WithProfile("private-monitor", new(PeakNits: 850)) };
        local = local with { VideoColor = local.VideoColor.WithProfile("local-monitor", new(PeakNits: 700)) };
        var bytes = PlaybackPreset.Export(source);
        Assert.DoesNotContain("private-monitor", System.Text.Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("private-device", System.Text.Encoding.UTF8.GetString(bytes));
        var result = PlaybackPreset.Read(bytes).Apply(local);
        Assert.Equal(local with { SeekSeconds = 30, ReplayGain = 2, LyricSize = 22 }, result);
        Assert.Throws<InvalidDataException>(() => PlaybackPreset.Read(PlaybackPreset.Export(source with { SeekSeconds = 44 })));
        Assert.Throws<InvalidDataException>(() => PlaybackPreset.Read("{}"u8.ToArray()));
    }

    [Fact]
    public async Task DesktopLyricsPreferencesUpgradeWithoutReplacingPageLyricsOrTransport()
    {
        using var temp = new TempDirectory("desktop-lyrics");
        File.WriteAllText(Path.Combine(temp.Path, "player-preferences.json"),
            """{"LyricSize":22,"LyricSpacing":8,"ShowTranslation":false,"RememberVolume":false}""");
        var desktop = new DesktopLyricsOptions
        {
            Enabled = true, Locked = true, Topmost = false, Outline = false, Mode = 2,
            FontFamily = "Segoe UI", FontSize = 46, Width = 1240, Color = "#8DEAFF"
        };
        using (var store = new PlayerOptionStore(temp.Path))
        {
            Assert.Equal(new DesktopLyricsOptions(), store.Current.DesktopLyrics);
            Assert.False(store.Current.DesktopLyrics.Enabled);
            Assert.False(store.Current.DesktopLyrics.Locked);
            Assert.True(store.Current.DesktopLyrics.Topmost);
            Assert.True(store.Current.DesktopLyrics.Outline);
            await store.UpdateAsync(o => o with { DesktopLyrics = desktop });
        }
        using var reopened = new PlayerOptionStore(temp.Path);
        Assert.Equal(desktop, reopened.Current.DesktopLyrics);
        Assert.Equal(22, reopened.Current.LyricSize);
        Assert.Equal(8, reopened.Current.LyricSpacing);
        Assert.False(reopened.Current.ShowTranslation);
        Assert.False(reopened.Current.RememberVolume);
    }

    [Fact]
    public void DesktopLyricsSettingsNormalizeMalformedValuesIndependently()
    {
        using var temp = new TempDirectory("desktop-lyrics-invalid");
        var path = Path.Combine(temp.Path, "player-preferences.json");
        File.WriteAllText(path, """{"Language":"en-US","DesktopLyrics":{"Enabled":true,"FontFamily":null,"Color":"#bbzzac","FontSize":1,"Width":9999,"Mode":-1}}""");
        using (var store = new PlayerOptionStore(temp.Path))
        {
            Assert.Equal(new DesktopLyricsOptions { Enabled = true, FontSize = 16, Width = 1600 }, store.Current.DesktopLyrics);
            Assert.Equal("en-US", store.Current.Language);
        }
        File.WriteAllText(path, """{"DesktopLyrics":null,"LyricOpacity":60}""");
        using var reopened = new PlayerOptionStore(temp.Path);
        Assert.Equal(new PlayerOptions { LyricOpacity = 60 }, reopened.Current);
        Assert.Equal(new DesktopLyricsOptions { Color = "#88AAFF", FontSize = 72, Width = 400 },
            new DesktopLyricsOptions { Color = "#88aaff", FontSize = 100, Width = -1 });
    }

    [Fact]
    public async Task LyricReadingOptionsUpgradeAnExistingMusicProfileAndSurviveRestart()
    {
        using var temp = new TempDirectory("lyric-reading");
        File.WriteAllText(Path.Combine(temp.Path, "player-preferences.json"),
            """{"LyricSize":24,"LyricAlignment":1,"ShowTranslation":false,"Gapless":true,"SeekSeconds":15}""");
        using (var store = new PlayerOptionStore(temp.Path))
        {
            Assert.True(store.Current.ShowRomanization);
            Assert.True(store.Current.HighlightLyricWords);
            Assert.True(store.Current.SmoothLyricScrolling);
            Assert.True(store.Current.LyricCountdown);
            Assert.Equal(40, store.Current.LyricFollowPosition);
            Assert.Equal(60, store.Current.LyricOpacity);
            Assert.Equal(0, store.Current.LyricSpacing);
            Assert.Equal(0, store.Current.LyricWeight);
            await store.UpdateAsync(o => o with
            {
                ShowRomanization = false, HighlightLyricWords = false, LyricCountdown = false,
                SmoothLyricScrolling = false,
                LyricFollowPosition = 25, LyricOpacity = 90, LyricSpacing = 8, LyricWeight = 2
            });
        }

        using var reopened = new PlayerOptionStore(temp.Path);
        var options = reopened.Current;
        Assert.Equal(24, options.LyricSize);
        Assert.Equal(1, options.LyricAlignment);
        Assert.False(options.ShowTranslation);
        Assert.False(options.ShowRomanization);
        Assert.False(options.HighlightLyricWords);
        Assert.False(options.SmoothLyricScrolling);
        Assert.False(options.LyricCountdown);
        Assert.Equal(25, options.LyricFollowPosition);
        Assert.Equal(90, options.LyricOpacity);
        Assert.Equal(8, options.LyricSpacing);
        Assert.Equal(2, options.LyricWeight);
        Assert.True(options.Gapless);
        Assert.Equal(15, options.SeekSeconds);
    }

    [Fact]
    public void InvalidLyricReadingChoicesFallBackIndividually()
    {
        using var temp = new TempDirectory("lyric-reading-invalid");
        File.WriteAllText(Path.Combine(temp.Path, "player-preferences.json"),
            """{"LyricFollowPosition":-1,"LyricOpacity":0,"LyricSpacing":65,"LyricWeight":3,"LyricCountdown":false,"Language":"en-US"}""");
        using var store = new PlayerOptionStore(temp.Path);
        Assert.Equal(new PlayerOptions { LyricCountdown = false, Language = "en-US" }, store.Current);
    }

    [Fact]
    public async Task VideoBehaviorAndMouseChoicesRoundTripAndNormalizeMissingFields()
    {
        using var temp = new TempDirectory("video-prefs");
        var path = Path.Combine(temp.Path, "player-preferences.json");
        File.WriteAllText(path, """{"RememberWindow":false,"VideoBehavior":{"ResumeRewind":-1},"VideoInteraction":{"VolumeStep":900,"Click":55}}""");
        using (var store = new PlayerOptionStore(temp.Path))
        {
            Assert.Equal(new VideoBehaviorOptions(), store.Current.VideoBehavior);
            Assert.Equal(new VideoInteractionOptions(), store.Current.VideoInteraction);
            await store.UpdateAsync(o => o with
            {
                VideoBehavior = o.VideoBehavior with { PauseOnLock = false, StartPaused = true, EndAction = VideoEndAction.Home },
                VideoInteraction = o.VideoInteraction with { Click = VideoClickAction.None, HideDelayMs = 0,
                    ShiftWheel = VideoWheelAction.Zoom, PauseWhileSeeking = true }
            });
        }
        using var reloaded = new PlayerOptionStore(temp.Path);
        Assert.False(reloaded.Current.RememberWindow);
        Assert.True(reloaded.Current.VideoBehavior.StartPaused);
        Assert.False(reloaded.Current.VideoBehavior.PauseOnLock);
        Assert.Equal(VideoEndAction.Home, reloaded.Current.VideoBehavior.EndAction);
        Assert.Equal(0, reloaded.Current.VideoInteraction.HideDelayMs);
        Assert.Equal(VideoClickAction.None, reloaded.Current.VideoInteraction.Click);
        Assert.Equal(VideoWheelAction.Zoom, reloaded.Current.VideoInteraction.ShiftWheel);
        Assert.True(reloaded.Current.VideoInteraction.PauseWhileSeeking);
    }
    [Theory]
    [InlineData("1:02:03", 3723)]
    [InlineData("05：11", 311)]
    [InlineData("65", 65)]
    [InlineData("65.5", 65.5)]
    [InlineData("1:02.05", 62.05)]
    [InlineData("1：02：03.004", 3723.004)]
    [InlineData("01:60.5", -1)]
    [InlineData("1.5:02", -1)]
    [InlineData("0:02.1234", -1)]
    [InlineData("1.2.3", -1)]
    [InlineData("1.", -1)]
    [InlineData("4000.001", -1)]
    [InlineData("01:60", -1)]
    [InlineData("02:00:00", -1)]
    [InlineData("-1", -1)]
    public void ParsesOnlyReachableTimes(string input, double expected)
    {
        Assert.Equal(expected >= 0, PlaybackTime.TryParse(input, 4000, out var seconds));
        if (expected >= 0) Assert.Equal(expected, seconds);
    }

    [Fact]
    public void LoopRequiresOrderedTimesInsideTheCurrentVideo()
    {
        Assert.True(PlaybackTime.TryParseRange("0:01.125", "0:01.875", 1.875, out var a, out var b));
        Assert.Equal(1.125, a);
        Assert.Equal(1.875, b);
        Assert.True(PlaybackTime.TryParseRange("0", "2", 2, out _, out _));
        Assert.False(PlaybackTime.TryParseRange("1.050", "1.05", 2, out _, out _));
        Assert.False(PlaybackTime.TryParseRange("2", "1", 2, out _, out _));
        Assert.False(PlaybackTime.TryParseRange("1", "2.001", 2, out _, out _));
        Assert.False(PlaybackTime.TryParseRange("", "2", 2, out _, out _));
    }

    [Fact]
    public async Task InterruptedWriteRestoresLastCommittedPreferencesAndInheritsMissingDefaults()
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
            Assert.Equal(new Koukei.Video.VideoColorOptions(), store.Current.VideoColor);
            await store.UpdateAsync(o => o with { RestoreQueue = true, Gapless = true, FixedExclusiveRate = true });
        }
        using var restored = new PlayerOptionStore(temp.Path);
        Assert.True(restored.Current.RestoreQueue);
        Assert.True(restored.Current.FixedExclusiveRate);
        Assert.Equal(30, restored.Current.SeekSeconds);
        Assert.False(File.Exists(file + ".tmp"));
    }

    [Fact]
    public async Task HdrMonitorOverridesPersistAndCanBeRemovedIndividually()
    {
        using var temp = new TempDirectory("hdr-profiles");
        using (var store = new PlayerOptionStore(temp.Path))
            await store.UpdateAsync(o => o with { VideoColor = o.VideoColor
                .WithProfile("internal", new(PeakNits: 700)).WithProfile("external",
                    new(true, "mobius") { CurvePercent = 38, PeakDetection = "yes" }) });
        using (var store = new PlayerOptionStore(temp.Path))
        {
            Assert.Equal(700, store.Current.VideoColor.ForDisplay("internal").PeakNits);
            await store.UpdateAsync(o => o with { VideoColor = o.VideoColor.WithProfile("internal", null) });
        }
        using var restored = new PlayerOptionStore(temp.Path);
        Assert.False(restored.Current.VideoColor.HasProfile("internal"));
        Assert.True(restored.Current.VideoColor.ForDisplay("external").ForceSdr);
        Assert.Equal("0.38", restored.Current.VideoColor.ForDisplay("external").Mapping.Parameter);
        Assert.Equal("yes", restored.Current.VideoColor.ForDisplay("external").Mapping.PeakDetection);
        Assert.Equal("no", restored.Current.VideoColor.Mapping.PeakDetection);
        Assert.False(restored.Current.VideoColor.ForceSdr);
    }

    [Fact]
    public async Task ColorPreferencesSurviveRestartWithoutOverwritingSubtitleOrTransportOptions()
    {
        using var temp = new TempDirectory("hdr-preferences");
        var color = new Koukei.Video.VideoColorOptions(true, "mobius", 600, 160);
        using (var store = new PlayerOptionStore(temp.Path))
        {
            await store.UpdateAsync(o => o with { VideoColor = color, SubtitleSize = 42, SeekSeconds = 15 });
            await store.UpdateAsync(o => o.WithSubtitles(o.DisplayOptions() with { Outline = 2 }));
        }
        using var restored = new PlayerOptionStore(temp.Path);
        Assert.Equal(color, restored.Current.VideoColor);
        Assert.Equal(42, restored.Current.SubtitleSize);
        Assert.Equal(2, restored.Current.SubtitleOutline);
        Assert.Equal(15, restored.Current.SeekSeconds);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"ToneMapping":"invalid","PeakNits":-1,"SubtitleWhiteNits":350}""")]
    public void InvalidColorPreferencesInheritDefaultsAndRetainOtherSettings(string color)
    {
        using var temp = new TempDirectory("hdr-invalid");
        File.WriteAllText(Path.Combine(temp.Path, "player-preferences.json"),
            $$"""{"VideoColor":{{color}},"SeekSeconds":30}""");
        using var store = new PlayerOptionStore(temp.Path);
        Assert.Equal(new Koukei.Video.VideoColorOptions(), store.Current.VideoColor);
        Assert.Equal(30, store.Current.SeekSeconds);
    }

    [Fact]
    public async Task TemporaryLocksPreserveWriteOrderAndLatestVolume()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory("busy-preferences");
        var file = Path.Combine(temp.Path, "player-preferences.json");
        using var store = new PlayerOptionStore(temp.Path);
        await store.UpdateAsync(o => o with { SeekSeconds = 5 });
        int changes = 0;
        store.Changed += (_, _) => changes++;
        foreach (var path in new[] { file, file + ".tmp" })
        {
            Task first, second;
            var before = store.Current;
            using (File.Open(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read))
            {
                first = store.UpdateAsync(o => o with { SeekSeconds = 15 });
                second = store.UpdateAsync(o => o with { SeekSeconds = 30 });
                Assert.False(first.IsCompleted);
                Assert.False(second.IsCompleted);
                Assert.Equal(before, store.Current);
                store.Remember(true, new(37, false, 1));
            }
            await Task.WhenAll(first, second);
            Assert.Equal(30, store.Current.SeekSeconds);
            Assert.False(File.Exists(file + ".tmp"));
            using var restored = new PlayerOptionStore(temp.Path);
            Assert.Equal(30, restored.Current.SeekSeconds);
            Assert.Equal(37, restored.Current.Audio.Volume);
        }
        Assert.Equal(4, changes);
    }

    [Fact]
    public async Task PersistentLockKeepsCommittedFileAndAllowsLaterRetry()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory("locked-preferences");
        var file = Path.Combine(temp.Path, "player-preferences.json");
        using var store = new PlayerOptionStore(temp.Path);
        await store.UpdateAsync(o => o with { SeekSeconds = 5 });
        var original = File.ReadAllBytes(file);
        int changes = 0;
        store.Changed += (_, _) => changes++;
        using (File.OpenRead(file))
        {
            var error = await Record.ExceptionAsync(() => store.UpdateAsync(o => o with { SeekSeconds = 60 }));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.Equal(5, store.Current.SeekSeconds);
            Assert.Equal(0, changes);
            Assert.Equal(original, File.ReadAllBytes(file));
            Assert.False(File.Exists(file + ".tmp"));
        }
        await store.UpdateAsync(o => o with { SeekSeconds = 60 });
        Assert.Equal(60, store.Current.SeekSeconds);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task FailingPreferenceWriteLeavesPreviousSelectionIntact()
    {
        using var temp = new TempDirectory("unwritable");
        using var store = new PlayerOptionStore(temp.Path);
        await store.UpdateAsync(o => o with { SeekSeconds = 5 });
        Directory.CreateDirectory(Path.Combine(temp.Path, "player-preferences.json.tmp"));
        await Assert.ThrowsAnyAsync<Exception>(() => store.UpdateAsync(o => o with { SeekSeconds = 15 }));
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
    public async Task KeepsSeparateControlsAndForgetsDisabledFields()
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
            await store.UpdateAsync(o => o with { RememberSpeed = true, RememberVolume = false });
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
        await history.ChangeTrackingAsync(() => store.UpdateAsync(o => o with { RecordHistory = false }));
        await history.StartedAsync(item, null);
        Assert.Empty(history.ReadRecent());
        await store.UpdateAsync(o => o with { RecordHistory = true });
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
