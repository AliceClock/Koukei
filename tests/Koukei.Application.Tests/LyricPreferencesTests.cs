using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.UI.Services;

namespace Koukei.Application.Tests;

public sealed class LyricPreferencesTests : IDisposable
{
    private readonly TempDirectory _folder = new("lyric-preferences");
    private readonly AudioLyricsPreferenceStore _store;
    private readonly AudioPlayerPageModel _model;
    private string Audio => Path.Combine(_folder.Path, "唱片.flac");
    private string Sidecar => Path.ChangeExtension(Audio, ".lrc");
    private string Selected => Path.Combine(_folder.Path, "selected.lrc");
    private string Text => Assert.Single(_model.Lyrics.Lines).Text;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public LyricPreferencesTests()
    {
        _store = new(_folder.Path);
        _model = new(_store);
    }

    public void Dispose()
    {
        _model.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task PhysicalFileKeepsLegacyKeyAndExplicitPathWhileCueTracksAreIndependent()
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(Audio).ToUpperInvariant())));
        var directory = Directory.CreateDirectory(Path.Combine(_folder.Path, "AudioLyrics"));
        File.WriteAllText(Path.Combine(directory.FullName, key + ".json"),
            JsonSerializer.Serialize(new { preferredLyricsPath = Selected, offsetMilliseconds = -700 }));
        File.WriteAllText(Selected, "[00:01]legacy");
        File.WriteAllText(Sidecar, "[00:03]first\n[00:12]second");
        var first = new CueTrack(Path.ChangeExtension(Audio, ".cue"), 1, "A", null, null, 0, 750);
        var second = first with { Number = 2, Title = "B", Start = 750, End = null };

        await _model.LoadAsync(Audio, null, null);
        Assert.Equal("legacy", Text);
        Assert.Equal(new AudioLyricsPreferences(Selected, -700), _model.Preferences);
        Assert.Equal(1, _model.Preferences.Rate);
        await _model.LoadAsync(Audio, null, null, second);
        Assert.Equal("second", Text);
        Assert.Equal(TimeSpan.FromSeconds(2), _model.Lyrics.Lines[0].Timestamp);
        await _model.SetTimingAsync(350, 1.01);
        await _model.LoadAsync(Audio, null, null, first);
        Assert.Equal("first", Text);
        Assert.Equal(new AudioLyricsPreferences(), _model.Preferences);
        await _model.ChangeSourceAsync(new(Selected, 500), _model.Generation);

        var reopened = new AudioLyricsPreferenceStore(_folder.Path);
        Assert.Equal(new AudioLyricsPreferences(Selected, 500), await reopened.GetAsync(Audio, first, Token));
        Assert.Equal(new AudioLyricsPreferences(null, 350) { Rate = 1.01 },
            await reopened.GetAsync(Audio, second with { Title = "Renamed" }, Token));
        Assert.Equal(new AudioLyricsPreferences(),
            await reopened.GetAsync(Audio, first with { Sheet = Path.Combine(_folder.Path, "other.cue") }, Token));
        Assert.Equal(new AudioLyricsPreferences(Selected, -700), await reopened.GetAsync(Audio, token: Token));
    }

    [Fact]
    public async Task RapidNudgesPersistTheLastCorrectionWhileTheFirstSaveIsPending()
    {
        await _model.LoadAsync(Audio, "[00:01]line", null);
        var writes = 0;
        List<Task> nudges = [];
        // Inject key presses during the first commit without depending on file system speed.
        _store.Changed += (_, _) =>
        {
            if (++writes != 1) return;
            for (int i = 0; i < 8; i++)
                nudges.Add(_model.SetTimingAsync(_model.Preferences.OffsetMilliseconds + 100, _model.Preferences.Rate));
        };
        await _model.SetTimingAsync(100, 1.025);
        await Task.WhenAll(nudges);
        Assert.Equal(2, writes);
        Assert.False(_model.IsSaving);
        Assert.Equal(900, _model.Preferences.OffsetMilliseconds);
        await _model.LoadAsync(Audio, "[00:01]line", null);
        Assert.Equal(new AudioLyricsPreferences(null, 900) { Rate = 1.025 }, _model.Preferences);
    }

    [Fact]
    public async Task TimingCorrectionSurvivesTemporaryReadLockOnPreviousSave()
    {
        if (!OperatingSystem.IsWindows()) return;
        await _model.LoadAsync(Audio, "[00:01]line", null);
        await _model.SetTimingAsync(-100, 1);
        var path = Assert.Single(Directory.GetFiles(Path.Combine(_folder.Path, "AudioLyrics"), "*.json"));
        Task pending;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            pending = _model.SetTimingAsync(0, 1);
            await Task.Delay(40, Token);
        }
        await pending;
        Assert.Null(_model.ErrorKey);
        Assert.Equal(0, (await _store.GetAsync(Audio, token: Token)).OffsetMilliseconds);
    }

    [Fact]
    public async Task SaveFailureRevertsBothTimingAndSourceWithoutHidingLyrics()
    {
        File.WriteAllText(Path.Combine(_folder.Path, "AudioLyrics"), "block directory creation");
        File.WriteAllText(Selected, "[00:01]replacement");
        await _model.LoadAsync(Audio, "[00:01]original", null);
        await _model.SetTimingAsync(500, 1.1);
        Assert.Equal("LyricsSaveError", _model.ErrorKey);
        Assert.Equal(new AudioLyricsPreferences(), _model.Preferences);
        Assert.Equal("original", Text);
        await _model.ChangeSourceAsync(new(Selected), _model.Generation);
        Assert.Equal("LyricsSaveError", _model.ErrorKey);
        Assert.Null(_model.SidecarPath);
        Assert.Null(_model.Preferences.PreferredLyricsPath);
        Assert.Equal("original", Text);
        Assert.False(_model.IsSaving);
    }

    [Fact]
    public async Task InvalidPreferencesAndMissingExplicitFilesRetainUsableLyrics()
    {
        File.WriteAllText(Sidecar, "[00:01]automatic");
        await _store.SaveAsync(Audio, new(), token: Token);
        var config = Assert.Single(Directory.GetFiles(Path.Combine(_folder.Path, "AudioLyrics"), "*.json"));
        File.WriteAllText(config, """{"rate":0}""");
        await _model.LoadAsync(Audio, null, null);
        Assert.Equal("PreferencesReadError", _model.ErrorKey);
        Assert.Equal("automatic", Text);
        await _model.ChangeSourceAsync(new(Selected), _model.Generation);
        Assert.Equal("LyricsMissing", _model.ErrorKey);
        Assert.Equal("automatic", Text);

        File.WriteAllText(Selected, "[00:02]manual");
        await _model.ChangeSourceAsync(new(Selected), _model.Generation);
        Assert.Null(_model.ErrorKey);
        File.Delete(Selected);
        await _model.ReloadAsync();
        Assert.Equal("LyricsMissing", _model.ErrorKey);
        Assert.Equal("manual", Text);
        Assert.Equal(Selected, _model.SidecarPath);
    }

    [Fact]
    public async Task LateEmbeddedLyricsFillEmptyTrackAndRespectAutomaticAndManualSidecars()
    {
        await _model.LoadAsync(Audio, null, null);
        Assert.Empty(_model.Lyrics.Lines);
        await _model.UpdateEmbeddedAsync("[00:01]late");
        Assert.Equal("late", Text);
        File.WriteAllText(Sidecar, "[00:01]automatic");
        await _model.LoadAsync(Audio, null, null);
        await _model.UpdateEmbeddedAsync("[00:01]new tag");
        Assert.Equal("automatic", Text);
        File.WriteAllText(Selected, "[00:01]manual");
        await _model.ChangeSourceAsync(new(Selected), _model.Generation);
        await _model.UpdateEmbeddedAsync("[00:01]latest");
        Assert.Equal("manual", Text);
        await _model.ChangeSourceAsync(new() { Source = AudioLyricsSource.Embedded }, _model.Generation);
        Assert.Equal("latest", Text);
        Assert.Null(_model.SidecarPath);
        await _model.LoadAsync(Audio, "[00:01]tag after restart", null);
        Assert.Equal("tag after restart", Text);
        await _model.ChangeSourceAsync(new(), _model.Generation);
        Assert.Equal("automatic", Text);
        Assert.Equal(new AudioLyricsPreferences(), await _store.GetAsync(Audio, token: Token));
    }

    [Fact]
    public async Task EmbeddedLyricsArrivingDuringCommitAreNotLost()
    {
        File.WriteAllText(Selected, "[00:01]external");
        await _model.LoadAsync(Audio, null, null);
        await _model.ChangeSourceAsync(new(Selected), _model.Generation);
        _store.Changed += (_, _) => { _ = _model.UpdateEmbeddedAsync("[00:01]late tag"); };
        await _model.ChangeSourceAsync(new(), _model.Generation);
        Assert.Equal("late tag", Text);
        Assert.Null(_model.SidecarPath);
    }

    [Fact]
    public async Task TranslationEncodingCanBeCorrectedWithoutChangingOriginal()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(Sidecar, "[00:01]first");
        var companion = Path.ChangeExtension(Audio, ".zh.lrc");
        File.WriteAllBytes(companion, Encoding.GetEncoding(950).GetBytes("[00:01.05]歌詞"));
        await _model.LoadAsync(Audio, null, null);
        await _model.ChangeSourceAsync(_model.Preferences, _model.Generation, companion, AudioLyricsEncoding.Big5);
        Assert.Null(_model.ErrorKey);
        Assert.Equal("first" + Environment.NewLine + "歌詞", Text);
        Assert.Equal(AudioLyricsEncoding.Big5, await _store.GetEncodingAsync(companion, Token));
        Assert.Equal(AudioLyricsEncoding.Auto, await _store.GetEncodingAsync(Sidecar, Token));
        await _model.ChangeSourceAsync(_model.Preferences, _model.Generation, companion, AudioLyricsEncoding.Utf8);
        Assert.Equal("LyricsReadError", _model.ErrorKey);
        Assert.Equal("first" + Environment.NewLine + "歌詞", Text);
        Assert.Equal(AudioLyricsEncoding.Big5, await _store.GetEncodingAsync(companion, Token));
    }

    [Fact]
    public async Task EncodingPreviewIsReadOnlyAndOnlyConfirmedChoicesSurviveReload()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding(932).GetBytes("[00:01]こんにちは");
        File.WriteAllBytes(Sidecar, bytes);
        await _model.LoadAsync(Audio, null, null);
        var preview = await AudioLyricsLoader.LoadSelectedAsync(Sidecar, AudioLyricsEncoding.ShiftJis, Token);
        Assert.Equal("こんにちは", Assert.Single(preview.Lines).Text);
        Assert.Equal(AudioLyricsEncoding.Auto, await _store.GetEncodingAsync(Sidecar, Token));
        await _model.ChangeSourceAsync(_model.Preferences, _model.Generation, Sidecar, AudioLyricsEncoding.ShiftJis);
        Assert.Equal("こんにちは", Text);
        var reopened = new AudioLyricsPreferenceStore(_folder.Path);
        Assert.Equal(AudioLyricsEncoding.ShiftJis, await reopened.GetEncodingAsync(Sidecar, Token));
        Assert.Equal(AudioLyricsEncoding.Auto, await reopened.GetEncodingAsync(Selected, Token));
        await _model.LoadAsync(Audio, null, null);
        Assert.Equal("こんにちは", Text);
        await _model.ChangeSourceAsync(_model.Preferences, _model.Generation, Sidecar, AudioLyricsEncoding.Utf8);
        Assert.Equal("LyricsReadError", _model.ErrorKey);
        Assert.Equal("こんにちは", Text);
        Assert.Equal(AudioLyricsEncoding.ShiftJis, await reopened.GetEncodingAsync(Sidecar, Token));
        await _model.ChangeSourceAsync(_model.Preferences, _model.Generation, Sidecar, AudioLyricsEncoding.Auto);
        Assert.Null(_model.ErrorKey);
        Assert.Equal(AudioLyricsEncoding.Auto, await reopened.GetEncodingAsync(Sidecar, Token));
        Assert.Equal(bytes, File.ReadAllBytes(Sidecar));
    }

    [Fact]
    public async Task SwitchingDuringLoadCancelsOldReadAndRejectsStalePickerResults()
    {
        var next = Path.Combine(_folder.Path, "next.flac");
        File.WriteAllText(Selected, "[00:01]stale");
        await _store.SaveAsync(Audio, new(Selected, 100), token: Token);
        Task? switching = null;
        long previous = 0;
        _model.Changed += (_, _) =>
        {
            if (!_model.IsLoading || _model.Path != Audio) return;
            previous = _model.Generation;
            switching = _model.LoadAsync(next, "[00:01]next", null);
        };
        await _model.LoadAsync(Audio, "[00:01]old", null);
        Assert.NotNull(switching);
        await switching;
        await _model.ChangeSourceAsync(new(Selected), previous);
        Assert.Equal(next, _model.Path);
        Assert.Equal("next", Text);
        Assert.Null(_model.ErrorKey);
        Assert.False(_model.IsLoading);
        Assert.Equal(new AudioLyricsPreferences(), _model.Preferences);
        Assert.Equal(new AudioLyricsPreferences(), await _store.GetAsync(next, token: Token));
    }
}
