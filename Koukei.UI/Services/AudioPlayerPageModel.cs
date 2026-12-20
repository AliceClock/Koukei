using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.Application.Models;

namespace Koukei.UI.Services;

/// <summary>Track-scoped lyrics and calibration. The playback clock belongs to the session.</summary>
internal sealed class AudioPlayerPageModel(AudioLyricsPreferenceStore preferences) : IDisposable
{
    private CancellationTokenSource? _load;
    private string? _embeddedLyrics;
    private string? _linkedLyricsPath;
    private bool _savingTiming, _changingSource;
    public event EventHandler? Changed;
    public string? Path { get; private set; }
    public CueTrack? Cue { get; private set; }
    public string? SidecarPath { get; private set; }
    public bool HasEmbedded => !string.IsNullOrWhiteSpace(_embeddedLyrics);
    public AudioLyricsPreferences Preferences { get; private set; } = new();
    public AudioLyricsDocument Lyrics { get; private set; } = AudioLyricsDocument.Empty;
    public bool IsLoading { get; private set; }
    public bool IsSaving => _savingTiming || _changingSource;
    public string? ErrorKey { get; private set; }
    public string? ErrorDetail { get; private set; }
    public long Generation { get; private set; }

    public Task LoadAsync(string? audioPath, string? embeddedLyrics, string? linkedLyricsPath, CueTrack? cue = null)
    {
        Generation++;
        Path = audioPath;
        Cue = cue;
        _embeddedLyrics = embeddedLyrics;
        _linkedLyricsPath = linkedLyricsPath;
        _changingSource = _savingTiming = false;
        Preferences = new();
        Lyrics = AudioLyricsDocument.Empty;
        SidecarPath = null;
        return ReadAsync(readPreferences: true);
    }

    // Gapless transitions can publish a title before the embedded tags arrive.
    public Task UpdateEmbeddedAsync(string? lyrics)
    {
        if (_embeddedLyrics == lyrics) return Task.CompletedTask;
        _embeddedLyrics = lyrics;
        return !IsLoading && !_changingSource && SidecarPath is null && Preferences.PreferredLyricsPath is null &&
            Preferences.Source != AudioLyricsSource.Sidecar ? ReloadAsync() : Task.CompletedTask;
    }

    public Task ReloadAsync() => ReadAsync(readPreferences: false);

    private async Task ReadAsync(bool readPreferences)
    {
        _load?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _load = cancellation;
        var token = cancellation.Token;
        IsLoading = Path is not null;
        ErrorKey = ErrorDetail = null;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            if (Path is null) return;
            if (readPreferences)
            {
                try
                {
                    var value = await preferences.GetAsync(Path, Cue, token);
                    token.ThrowIfCancellationRequested();
                    Preferences = value;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && !token.IsCancellationRequested)
                {
                    // Damaged preferences should not hide a usable automatic source.
                    Fail("PreferencesReadError", ex);
                }
            }
            var result = await ResolveAsync(Preferences, token);
            token.ThrowIfCancellationRequested();
            (Lyrics, SidecarPath) = result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) ReadFailed(ex); }
        finally
        {
            if (_load == cancellation)
            {
                _load = null;
                IsLoading = false;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private async Task<(AudioLyricsDocument Document, string? Path)> ResolveAsync(AudioLyricsPreferences value,
        CancellationToken token, string? overridePath = null, AudioLyricsEncoding encoding = AudioLyricsEncoding.Auto)
    {
        var path = Path!;
        var cue = Cue;
        var linked = _linkedLyricsPath;
        var source = value.PreferredLyricsPath is not null ? AudioLyricsSource.Sidecar : value.Source;
        Task<AudioLyricsEncoding> GetEncoding(string file, CancellationToken ct) =>
            string.Equals(file, overridePath, StringComparison.OrdinalIgnoreCase)
                ? Task.FromResult(encoding) : preferences.GetEncodingAsync(file, ct);
        while (true)
        {
            var embedded = _embeddedLyrics;
            var result = await Task.Run(() => TrackLyrics.LoadAsync(path, cue, embedded, linked, source,
                value.PreferredLyricsPath, AudioLyricsEncoding.Auto, token, GetEncoding), token);
            token.ThrowIfCancellationRequested();
            if (result.Path is not null || embedded == _embeddedLyrics) return result;
        }
    }

    public async Task ChangeSourceAsync(AudioLyricsPreferences value, long generation,
        string? encodingPath = null, AudioLyricsEncoding encoding = AudioLyricsEncoding.Auto)
    {
        if (generation != Generation || Path is null || IsLoading || IsSaving) return;
        _changingSource = true;
        Changed?.Invoke(this, EventArgs.Empty);
        var saving = false;
        try
        {
            var result = await ResolveAsync(value, CancellationToken.None, encodingPath, encoding);
            if (generation != Generation) return;
            if (value.Source == AudioLyricsSource.Embedded && result.Document.Lines.Count == 0)
                throw new InvalidDataException();
            if (encodingPath != null && !string.Equals(result.Path, encodingPath, StringComparison.OrdinalIgnoreCase))
            {
                // Optional companions normally fail silently. An explicit encoding change must validate them.
                if (!result.Document.IsSynchronized || !new[] { ".zh.lrc", ".romaji.lrc", ".roma.lrc" }.Any(ext =>
                        string.Equals(encodingPath, System.IO.Path.ChangeExtension(result.Path ?? Path, ext), StringComparison.OrdinalIgnoreCase)) ||
                    !(await AudioLyricsLoader.LoadSelectedAsync(encodingPath, encoding)).IsSynchronized)
                    throw new InvalidDataException();
                if (generation != Generation) return;
            }
            var embedded = _embeddedLyrics;
            saving = true;
            if (encodingPath == null) await preferences.SaveAsync(Path, value, Cue);
            else await preferences.SaveEncodingAsync(encodingPath, encoding);
            if (generation != Generation) return;
            Preferences = value;
            (Lyrics, SidecarPath) = result;
            ErrorKey = ErrorDetail = null;
            if (SidecarPath is null && embedded != _embeddedLyrics) await ReloadAsync();
        }
        catch (Exception ex)
        {
            if (generation != Generation) return;
            if (saving) Fail("LyricsSaveError", ex);
            else ReadFailed(ex);
        }
        finally
        {
            if (generation == Generation)
            {
                _changingSource = false;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    // Apply keyboard nudges immediately. Only the latest pending correction needs another disk write.
    public async Task SetTimingAsync(int offsetMilliseconds, double rate)
    {
        if (Path is null || IsLoading || _changingSource || !Lyrics.IsSynchronized) return;
        var generation = Generation;
        var saved = Preferences;
        Preferences = saved with { OffsetMilliseconds = offsetMilliseconds, Rate = rate };
        if (_savingTiming) { Changed?.Invoke(this, EventArgs.Empty); return; }
        _savingTiming = true;
        ErrorKey = ErrorDetail = null;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            while (generation == Generation && Preferences != saved)
            {
                var next = Preferences;
                await preferences.SaveAsync(Path, next, Cue);
                saved = next;
            }
        }
        catch (Exception ex)
        {
            if (generation == Generation)
            {
                Preferences = saved;
                Fail("LyricsSaveError", ex);
            }
        }
        finally
        {
            if (generation == Generation)
            {
                _savingTiming = false;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void ReadFailed(Exception error) =>
        Fail(error is FileNotFoundException or DirectoryNotFoundException ? "LyricsMissing" : "LyricsReadError", error);

    private void Fail(string key, Exception error) { ErrorKey = key; ErrorDetail = error.Message; }

    public void Dispose()
    {
        Generation++;
        _load?.Cancel();
        _load = null;
        Changed = null;
    }
}
