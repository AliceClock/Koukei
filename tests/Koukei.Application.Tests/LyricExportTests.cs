using Koukei.Audio;

namespace Koukei.Application.Tests;

public sealed class LyricExportTests
{
    private static AudioLyricsDocument Sample() => AudioLyricsLoader.Parse("""
        [offset:+125]
        [00:01]<00:01>🌅 <00:01.25>wind<00:02>
        [00:01]风
        [00:01][romaji]kaze
        [00:03]Next
        """);

    [Fact]
    public void CopyIncludesOnlyRequestedTextAndPlainExportIncludesAllLanguages()
    {
        var lyrics = Sample();
        var first = lyrics.Lines[0];
        Assert.Equal("🌅 wind", LyricExport.CopyText(first, false));
        Assert.Equal("🌅 wind" + Environment.NewLine + "风", LyricExport.CopyText(first, true));
        var export = new LyricExport(lyrics, LyricExportFormat.Text, "song.flac");
        Assert.Equal(".txt", export.Extension);
        Assert.Equal("🌅 wind\n风\nkaze\nNext\n", export.Render().ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData(false, 1125, 1375, 2125, 3125)]
    [InlineData(true, 1100, 1400, 2300, 3500)]
    public void ReimportPreservesWordsAndLanguagesAndAppliesCalibrationOnlyOnce(
        bool apply, int start, int second, int end, int next)
    {
        var lyrics = Sample();
        var export = new LyricExport(lyrics, apply ? LyricExportFormat.Calibrated : LyricExportFormat.Original,
            "song.flac", OffsetMilliseconds: -250, Rate: 1.2);
        var text = export.Render();
        Assert.DoesNotContain("[offset:", text);
        var read = AudioLyricsLoader.Parse(text);
        var line = read.Lines[0];
        Assert.Equal("🌅 wind", line.Original);
        Assert.Equal("风", line.Translation);
        Assert.Equal("kaze", line.Romanization);
        Assert.Equal(TimeSpan.FromMilliseconds(start), line.Timestamp);
        Assert.Collection(line.Words,
            word => Assert.Equal(new LyricWord(TimeSpan.FromMilliseconds(start), 0, 3), word),
            word => Assert.Equal(new LyricWord(TimeSpan.FromMilliseconds(second), 3, 4), word));
        Assert.Equal(TimeSpan.FromMilliseconds(end), line.WordsEnd);
        Assert.Equal(TimeSpan.FromMilliseconds(next), read.Lines[1].Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(1125), lyrics.Lines[0].Timestamp);
    }

    [Fact]
    public void NegativeTimingCoalescesOnlyClampedWordMarkersAndCarriesMilliseconds()
    {
        var lyrics = AudioLyricsLoader.Parse("[00:01]<00:01>A<00:01.25>B<00:02>C\n[01:01.50]D");
        var export = new LyricExport(lyrics, LyricExportFormat.Calibrated, "song.wav", OffsetMilliseconds: -1500);
        Assert.Equal("[00:00.000]<00:00.000>AB<00:00.500>C\n[01:00.000]D\n",
            export.Render().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void UnsynchronizedTextNeverReceivesArtificialTimestamps()
    {
        var lyrics = AudioLyricsLoader.Parse("Line one\n第二句");
        var export = new LyricExport(lyrics, LyricExportFormat.Text, "song.wav");
        Assert.Equal("Line one\n第二句\n", export.Render().ReplaceLineEndings("\n"));
        Assert.Throws<InvalidOperationException>(() => (export with { Format = LyricExportFormat.Original }).Render());
        Assert.Throws<InvalidOperationException>(() => (export with { Format = LyricExportFormat.Calibrated }).Render());
    }

    [Fact]
    public async Task CueExportUsesCurrentCutAndLeavesAllSourceFilesIntact()
    {
        using var folder = new TempDirectory("lyric-export");
        string FileInFolder(string name) => Path.Combine(folder.Path, name);
        var cue = new CueTrack(FileInFolder("album.cue"), 2, "Cut", null, null, 750, 1500);
        var audio = FileInFolder("disc.flac");
        var original = FileInFolder("disc.lrc");
        var lyrics = AudioLyricsLoader.Parse("[00:00]previous\n[00:11]<00:11>cue<00:11.75> two\n[00:20]next");
        var document = TrackLyrics.ForTrack(lyrics, audio, original, cue);
        var export = new LyricExport(document, LyricExportFormat.Original, audio, cue,
            original, FileInFolder("linked.lrc"));
        foreach (var name in new[] { "disc.flac", "album.cue", "disc.lrc", "album.02.lrc", "disc.02.lrc",
                     "disc.zh.lrc", "disc.romaji.lrc", "disc.roma.lrc", "linked.lrc", "linked.zh.lrc",
                     "album.03.zh.lrc", "disc.01.romaji.lrc" })
        {
            var path = FileInFolder(name);
            File.WriteAllText(path, "source");
            Assert.False(export.Save(path));
            Assert.Equal("source", File.ReadAllText(path));
        }
        var target = FileInFolder(export.SuggestedName("Lyrics"));
        Assert.EndsWith("disc - 02 - Lyrics.lrc", target);
        Assert.True(export.Save(target));
        var reloaded = await AudioLyricsLoader.LoadSelectedAsync(target, TestContext.Current.CancellationToken);
        var line = Assert.Single(reloaded.Lines);
        Assert.Equal("cue two", line.Text);
        Assert.Equal(TimeSpan.FromSeconds(1), line.Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(1750), line.Words[1].Timestamp);
    }
}
