using System.Text;
using Koukei.Audio;

namespace Koukei.Application.Tests;

public sealed class LyricParsingTests
{
    [Fact]
    public void UntimedTranslationsFollowRepeatedTimestampsAndRespectOffsets()
    {
        var document = AudioLyricsLoader.Parse("""
            [ti:Title]
            [00:01.000][00:06.00]First
            第一行
            [00:03.50]Second
            [00:03.50]第二行
            [offset:+125]
            """);

        Assert.True(document.IsSynchronized);
        Assert.Collection(document.Lines,
            line => Assert.Equal(new AudioLyricLine(TimeSpan.FromMilliseconds(1125), $"First{Environment.NewLine}第一行"), line),
            line => Assert.Equal(new AudioLyricLine(TimeSpan.FromMilliseconds(3625), $"Second{Environment.NewLine}第二行"), line),
            line => Assert.Equal(new AudioLyricLine(TimeSpan.FromMilliseconds(6125), $"First{Environment.NewLine}第一行"), line));
    }

    [Fact]
    public void FractionalSecondsAreExactAtTrackAndPairingBoundaries()
    {
        var document = AudioLyricsLoader.Parse("[00:01,001]A\n[00:19.99]B");
        Assert.Equal(TimeSpan.FromMilliseconds(1001), document.Lines[0].Timestamp);
        Assert.Equal(TimeSpan.FromMilliseconds(19990), document.Lines[1].Timestamp);
    }

    [Fact]
    public void RepeatedTagsCannotExpandLongTranslationsBeyondTheDocumentBudget()
    {
        var content = string.Concat(Enumerable.Repeat("[00:01]", 1000)) + "A\n" + new string('a', 3000);
        Assert.Empty(AudioLyricsLoader.Parse(content).Lines);
    }

    [Fact]
    public void BlankLinesAndMetadataEndContinuationWithoutChangingPlainLyrics()
    {
        var document = AudioLyricsLoader.Parse("[00:01]A\n[ar:Singer]\nCredits\n[00:02]B\n\nFooter\n[00:03]\n[00:04]C");
        Assert.Equal(["A", "B", "♪", "C"], document.Lines.Select(line => line.Text));

        var plain = AudioLyricsLoader.Parse("First\\n第二行");
        Assert.False(plain.IsSynchronized);
        Assert.Equal(["First", "第二行"], plain.Lines.Select(line => line.Text));
        Assert.Same(document, AudioLyricsLoader.MergeTranslation(document, plain));
        Assert.Same(plain, AudioLyricsLoader.MergeTranslation(plain, document));
    }

    [Fact]
    public void CompanionPreservesOriginalTimeAndSourceWhileSkippingUnmatchedRows()
    {
        var source = AudioLyricsLoader.Parse("[00:01]A\n[00:03]B\n[00:05]C\n[00:07]D");
        var other = AudioLyricsLoader.Parse("[00:00.80]甲\n[00:02]多余\n[00:05.25]丙\n[00:07.251]丁", AudioLyricsSource.Sidecar);
        var result = AudioLyricsLoader.MergeTranslation(source, other);
        Assert.Equal(AudioLyricsSource.Embedded, result.Source);
        Assert.Equal(source.Lines.Select(line => line.Timestamp), result.Lines.Select(line => line.Timestamp));
        Assert.Equal([$"A{Environment.NewLine}甲", "B", $"C{Environment.NewLine}丙", "D"], result.Lines.Select(line => line.Text));
        Assert.Equal("A", source.Lines[0].Text);
        var repeated = AudioLyricsLoader.MergeTranslation(result, other);
        Assert.Equal(result.Lines, repeated.Lines);
    }

    [Fact]
    public void DenseRowsRequireAnUnambiguousMatchOnBothTimelines()
    {
        var source = AudioLyricsLoader.Parse("[00:01]A\n[00:01.20]B\n[00:02]C\n[00:03]D");
        var other = AudioLyricsLoader.Parse("[00:01.10]甲\n[00:01.20]乙\n[00:01.91]丙\n[00:02.09]丁\n[00:03.02]戊");
        var result = AudioLyricsLoader.MergeTranslation(source, other);
        Assert.Equal(["A", $"B{Environment.NewLine}乙", "C", $"D{Environment.NewLine}戊"], result.Lines.Select(line => line.Text));
    }

    [Theory]
    [InlineData(AudioLyricsEncoding.Utf8, 65001, "繁體與简体")]
    [InlineData(AudioLyricsEncoding.Utf16Le, 1200, "春天")]
    [InlineData(AudioLyricsEncoding.Utf16Be, 1201, "晨光")]
    [InlineData(AudioLyricsEncoding.Gb18030, 54936, "歌词")]
    [InlineData(AudioLyricsEncoding.Big5, 950, "歌詞")]
    [InlineData(AudioLyricsEncoding.ShiftJis, 932, "こんにちは")]
    public async Task ExplicitEncodingWorksWithOrWithoutPreambleAndLeavesSourceUntouched(
        AudioLyricsEncoding choice, int codePage, string words)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(codePage);
        using var directory = new TempDirectory("lyric-encoding");
        var path = Path.Combine(directory.Path, "song.lrc");
        var bytes = encoding.GetBytes("[00:01]" + words);
        var expected = new AudioLyricLine(TimeSpan.FromSeconds(1), words);
        var token = TestContext.Current.CancellationToken;
        File.WriteAllBytes(path, bytes);
        var explicitDocument = await AudioLyricsLoader.LoadSelectedAsync(path, choice, token);
        Assert.Equal(AudioLyricsSource.Sidecar, explicitDocument.Source);
        Assert.Equal(expected, Assert.Single(explicitDocument.Lines));
        Assert.Equal(bytes, File.ReadAllBytes(path));

        if (choice is AudioLyricsEncoding.Big5 or AudioLyricsEncoding.ShiftJis) return;
        File.WriteAllBytes(path, [.. encoding.GetPreamble(), .. bytes]);
        Assert.Equal(expected, Assert.Single((await AudioLyricsLoader.LoadSelectedAsync(path, choice, token)).Lines));
        Assert.Equal(expected, Assert.Single((await AudioLyricsLoader.LoadSelectedAsync(path, token)).Lines));
    }

    [Fact]
    public async Task ExplicitUtf8DoesNotSilentlyFallBackOnInvalidBytes()
    {
        using var directory = new TempDirectory("lyric-invalid");
        var path = Path.Combine(directory.Path, "song.lrc");
        File.WriteAllBytes(path, [0xff]);
        await Assert.ThrowsAsync<DecoderFallbackException>(() =>
            AudioLyricsLoader.LoadSelectedAsync(path, AudioLyricsEncoding.Utf8, TestContext.Current.CancellationToken));
    }
}
