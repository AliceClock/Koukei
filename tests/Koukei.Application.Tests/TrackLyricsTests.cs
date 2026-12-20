using System.Text;
using Koukei.Audio;

namespace Koukei.Application.Tests;

public sealed class TrackLyricsTests
{
    [Fact]
    public async Task AlbumLyricsUseIndex01AndRestartAtEachPhysicalFile()
    {
        using var folder = new TempDirectory("album-lyrics");
        var sheet = Path.Combine(folder.Path, "album.cue");
        File.WriteAllText(sheet, """
            FILE "disc1.ape" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 00 00:09:00
                INDEX 01 00:10:15
              TRACK 03 AUDIO
                INDEX 01 00:20:00
            FILE "disc2.flac" WAVE
              TRACK 04 AUDIO
                INDEX 01 00:00:00
            """);
        var tracks = CueSheet.Read(sheet);
        var album = Path.Combine(folder.Path, "disc1.lrc");
        File.WriteAllText(album, "[00:09.9]one\n[00:10.20]two\n[00:19.99]still two\n[00:20.0]three");
        File.WriteAllText(Path.Combine(folder.Path, "disc1.zh.lrc"), "[00:10.19]第二首");
        File.WriteAllText(Path.Combine(folder.Path, "disc2.lrc"), "[00:00.10]four");

        async Task<AudioLyricsDocument> Read(int index, string? selected = null)
        {
            var (audio, cue) = tracks[index];
            var source = selected == null ? AudioLyricsSource.None : AudioLyricsSource.Sidecar;
            var (lyrics, path) = await TrackLyrics.LoadAsync(audio, cue, null, null, source, selected,
                AudioLyricsEncoding.Auto, TestContext.Current.CancellationToken);
            Assert.Equal(Path.ChangeExtension(audio, ".lrc"), path);
            return lyrics;
        }

        Assert.Equal("one", Assert.Single((await Read(0)).Lines).Text);
        var second = await Read(1);
        Assert.Equal(2, second.Lines.Count);
        Assert.Equal(new AudioLyricLine(TimeSpan.Zero, "two" + Environment.NewLine + "第二首"), second.Lines[0]);
        Assert.Equal(TimeSpan.FromMilliseconds(9790), second.Lines[1].Timestamp);
        Assert.Equal(second.Lines, (await Read(1, album)).Lines);
        var preview = await AudioLyricsLoader.LoadSelectedAsync(album, TestContext.Current.CancellationToken);
        var cut = TrackLyrics.ForTrack(preview, tracks[1].Path, album, tracks[1].Track);
        Assert.Equal(["two", "still two"], cut.Lines.Select(line => line.Text));
        Assert.Equal(TimeSpan.Zero, cut.Lines[0].Timestamp);
        Assert.Equal(new AudioLyricLine(TimeSpan.Zero, "three"), Assert.Single((await Read(2)).Lines));
        Assert.Equal(new AudioLyricLine(TimeSpan.FromMilliseconds(100), "four"), Assert.Single((await Read(3)).Lines));
    }

    [Fact]
    public async Task LinkedAndNumberedLyricsUseSongTimeAndRespectExplicitSource()
    {
        using var folder = new TempDirectory("song-lyrics");
        var audio = Path.Combine(folder.Path, "disc.flac");
        var cue = new CueTrack(Path.Combine(folder.Path, "album.cue"), 2, "song", null, null, 750, null);
        var numbered = Path.Combine(folder.Path, "album.02.lrc");
        var linked = Path.Combine(folder.Path, "external.lrc");
        File.WriteAllText(numbered, "[00:01]numbered");
        File.WriteAllText(linked, "[00:02]linked");
        File.WriteAllText(Path.ChangeExtension(audio, ".lrc"), "[00:13]album");

        async Task<AudioLyricLine> Read(AudioLyricsSource source, string? link = null, string? selected = null)
        {
            var (lyrics, _) = await TrackLyrics.LoadAsync(audio, cue, "[00:05]previous\n[00:14]embedded", link,
                source, selected, AudioLyricsEncoding.Auto, TestContext.Current.CancellationToken);
            return Assert.Single(lyrics.Lines);
        }
        Assert.Equal(new AudioLyricLine(TimeSpan.FromSeconds(1), "numbered"), await Read(AudioLyricsSource.None));
        Assert.Equal(new AudioLyricLine(TimeSpan.FromSeconds(2), "linked"), await Read(AudioLyricsSource.None, linked));
        Assert.Equal(new AudioLyricLine(TimeSpan.FromSeconds(2), "linked"), await Read(AudioLyricsSource.Sidecar, selected: linked));
        Assert.Equal(new AudioLyricLine(TimeSpan.FromSeconds(3), "album"), await Read(AudioLyricsSource.Sidecar, linked));
        Assert.Equal(new AudioLyricLine(TimeSpan.FromSeconds(4), "embedded"), await Read(AudioLyricsSource.Embedded, linked));
    }

    [Fact]
    public async Task OnlyAutomaticModeFallsBackFromMissingOrEmptySelection()
    {
        using var folder = new TempDirectory("missing-lyrics");
        var audio = Path.Combine(folder.Path, "song.flac");
        var path = Path.ChangeExtension(audio, ".lrc");
        var cue = new CueTrack(Path.Combine(folder.Path, "disc.cue"), 2, "song", null, null, 750, null);
        Task<(AudioLyricsDocument Document, string? Path)> Read(AudioLyricsSource source) =>
            TrackLyrics.LoadAsync(audio, cue, "[00:11]embedded", null, source, null, AudioLyricsEncoding.Auto,
                TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<FileNotFoundException>(() => Read(AudioLyricsSource.Sidecar));
        File.WriteAllText(path, "[00:00]previous song");
        await Assert.ThrowsAsync<InvalidDataException>(() => Read(AudioLyricsSource.Sidecar));
        var (document, actualPath) = await Read(AudioLyricsSource.None);
        Assert.Null(actualPath);
        Assert.Equal(AudioLyricsSource.Embedded, document.Source);
        Assert.Equal("embedded", Assert.Single(document.Lines).Text);
    }

    [Fact]
    public async Task CompanionAndOriginalHaveIndependentEncodingsAndOnlyExistingFilesAreLookedUp()
    {
        using var folder = new TempDirectory("lyrics-encoding");
        var audio = Path.Combine(folder.Path, "disc.flac");
        var cue = new CueTrack(Path.Combine(folder.Path, "album.cue"), 2, "song", null, null, 750, null);
        var main = Path.Combine(folder.Path, "disc.02.lrc");
        var chinese = Path.Combine(folder.Path, "disc.02.zh.lrc");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(main, "[00:01]こんにちは", Encoding.GetEncoding(932));
        File.WriteAllText(chinese, "[00:01.05]你好", Encoding.GetEncoding(950));
        var requests = new List<string>();
        var (lyrics, path) = await TrackLyrics.LoadAsync(audio, cue, null, Path.Combine(folder.Path, "missing.lrc"),
            AudioLyricsSource.None, null, AudioLyricsEncoding.Utf8, TestContext.Current.CancellationToken, (file, _) =>
            {
                requests.Add(file);
                return Task.FromResult(file == main ? AudioLyricsEncoding.ShiftJis : AudioLyricsEncoding.Big5);
            });
        Assert.Equal([main, chinese], requests);
        Assert.Equal(main, path);
        Assert.Equal("こんにちは" + Environment.NewLine + "你好", Assert.Single(lyrics.Lines).Text);
    }

    [Fact]
    public async Task UnreadableTranslationPreservesOriginalButCancellationStillPropagates()
    {
        using var folder = new TempDirectory("lyrics-companion");
        var audio = Path.Combine(folder.Path, "song.flac");
        File.WriteAllText(Path.ChangeExtension(audio, ".lrc"), "[00:01]original");
        File.WriteAllBytes(Path.ChangeExtension(audio, ".zh.lrc"), [0xff]);
        var (lyrics, _) = await TrackLyrics.LoadAsync(audio, null, null, null, AudioLyricsSource.None, null,
            AudioLyricsEncoding.Auto, TestContext.Current.CancellationToken, (_, _) => Task.FromResult(AudioLyricsEncoding.Utf8));
        Assert.Equal("original", Assert.Single(lyrics.Lines).Text);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TrackLyrics.LoadAsync(audio, null, null, null, AudioLyricsSource.None, null, AudioLyricsEncoding.Auto, cancellation.Token));
    }
}
