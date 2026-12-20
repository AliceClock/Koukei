using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.UI.Services;

namespace Koukei.Application.Tests;

public sealed class DesktopLyricFrameTests
{
    private static readonly AudioLyricsDocument Song = AudioLyricsLoader.Parse("""
        [00:02]<00:02>朝<00:03>🌅<00:04>光<00:05>
        [00:02]晨光
        [00:02]Morning light
        [00:02][romaji]asa
        [00:06]夕暮れ
        [00:06][romaji]yuugure
        [00:08]終わり
        """);

    private static PlayerOptions Options(int mode) => new()
    {
        DesktopLyrics = new() { Enabled = true, Mode = mode }
    };

    [Fact]
    public void IntroPreviewsTheFirstLineWithoutHighlightingUntilItsCalibratedStart()
    {
        var frame = new DesktopLyricFrame();
        var options = Options(1);
        Assert.True(frame.Update(Song, 2.999, 500, 1.25, options));
        Assert.Equal("朝🌅光", frame.Primary);
        Assert.Equal("夕暮れ", frame.Secondary);
        Assert.Equal(0, frame.SungLength);
        Assert.True(frame.Update(Song, 3, 500, 1.25, options));
        Assert.Equal(1, frame.SungLength);
    }

    [Fact]
    public void SwitchingModesWhilePausedReplacesTheSecondLineAndNeverWrapsAfterTheLast()
    {
        var frame = new DesktopLyricFrame();
        Assert.True(frame.Update(Song, 3, 0, 1, Options(0)));
        Assert.Equal("朝🌅光", frame.Primary);
        Assert.Empty(frame.Secondary);
        Assert.True(frame.Update(Song, 3, 0, 1, Options(1)));
        Assert.Equal("夕暮れ", frame.Secondary);
        Assert.True(frame.Update(Song, 3, 0, 1, Options(0)));
        Assert.Empty(frame.Secondary);
        Assert.True(frame.Update(Song, 8, 0, 1, Options(1)));
        Assert.Equal("終わり", frame.Primary);
        Assert.Empty(frame.Secondary);
    }

    [Fact]
    public void BilingualModePrefersTranslationThenRomanizationRegardlessOfPageVisibility()
    {
        var frame = new DesktopLyricFrame();
        var options = Options(2) with { ShowTranslation = false, ShowRomanization = false };
        Assert.True(frame.Update(Song, 3, 0, 1, options));
        Assert.Equal("晨光   Morning light", frame.Secondary);
        Assert.True(frame.Update(Song, 6, 0, 1, options));
        Assert.Equal("夕暮れ", frame.Primary);
        Assert.Equal("yuugure", frame.Secondary);
        Assert.True(frame.Update(Song, 8, 0, 1, options));
        Assert.Empty(frame.Secondary);
    }

    [Fact]
    public void RevisingCalibrationAndSeekingBackRewindBothTheLineAndUtf16WordProgress()
    {
        var frame = new DesktopLyricFrame();
        var options = Options(1);
        Assert.True(frame.Update(Song, 6, 0, 1, options));
        Assert.Equal("夕暮れ", frame.Primary);
        Assert.True(frame.Update(Song, 6, 500, 1.25, options));
        Assert.Equal("朝🌅光", frame.Primary);
        Assert.Equal(4, frame.SungLength);
        Assert.True(frame.Update(Song, 4.25, 500, 1.25, options));
        Assert.Equal(3, frame.SungLength);
        Assert.True(frame.Update(Song, 3, 500, 1.25, options));
        Assert.Equal(1, frame.SungLength);
        Assert.True(frame.Update(Song, 0, 500, 1.25, options));
        Assert.Equal(0, frame.SungLength);
    }

    [Fact]
    public void WordHighlightingCanBeDisabledAndRestoredMidLine()
    {
        var frame = new DesktopLyricFrame();
        var options = Options(0);
        Assert.True(frame.Update(Song, 3, 0, 1, options));
        Assert.Equal(3, frame.SungLength);
        Assert.True(frame.Update(Song, 3, 0, 1, options with { HighlightLyricWords = false }));
        Assert.Equal(0, frame.SungLength);
        Assert.Equal("朝🌅光", frame.Primary);
        Assert.True(frame.Update(Song, 3, 0, 1, options));
        Assert.Equal(3, frame.SungLength);
    }

    [Fact]
    public void SweepMovesOnlyForWhiteTextWithSmoothMotion()
    {
        var frame = new DesktopLyricFrame();
        var options = Options(1);
        frame.Update(Song, 3.25, 0, 1, options);
        Assert.Equal(new LyricProgress(1, 3, .25), frame.Progress);
        frame.Update(Song, 3.25, 0, 1, options with { SmoothLyricScrolling = false });
        Assert.Equal(new LyricProgress(1, 3, 1), frame.Progress);
        frame.Update(Song, 3.25, 0, 1, options with { DesktopLyrics = options.DesktopLyrics with { Color = "#FFC866" } });
        Assert.Equal(default, frame.Progress);
    }

    [Fact]
    public void RejectsMissingOrUnsynchronizedLyricsAndRefreshesTheSameIndexOnSongChange()
    {
        var frame = new DesktopLyricFrame();
        var options = Options(1);
        Assert.True(frame.Update(Song, 3, 0, 1, options));
        Assert.False(frame.Update(AudioLyricsDocument.Empty, 0, 0, 1, options));
        Assert.False(frame.Update(AudioLyricsLoader.Parse("Plain text"), 0, 0, 1, options));
        var next = AudioLyricsLoader.Parse("[00:00]Another song");
        Assert.True(frame.Update(next, 0, 0, 1, options));
        Assert.Equal("Another song", frame.Primary);
        Assert.Empty(frame.Secondary);
        Assert.Equal(0, frame.SungLength);
    }
}
