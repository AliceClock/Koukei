using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Services;

/// <summary>File-scoped library and lyrics operations. No playback clock or engine ownership.</summary>
internal sealed class AudioPlayerPageModel(AudioLyricsPreferenceStore preferences, IServiceScopeFactory scopes) : IDisposable
{
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _lyricsLoad;
    private long _generation;
    private bool _saving;
    private string? _embeddedLyrics;
    private string? _linkedLyricsPath;
    public event EventHandler? Changed;
    public MediaItemDetail? Detail { get; private set; }
    public Guid? FileId { get; private set; }
    public string? Path { get; private set; }
    public AudioLyricsPreferences Preferences { get; private set; } = new();
    public AudioLyricsDocument Lyrics { get; private set; } = AudioLyricsDocument.Empty;
    public bool IsLoading { get; private set; }
    public bool IsSaving => _saving;
    public string? ErrorKey { get; private set; }
    public string? ErrorDetail { get; private set; }
    public long Generation => _generation;

    public async Task LoadAsync(string? audioPath, Guid? mediaId, string? embeddedLyrics, string? linkedLyricsPath)
    {
        _load?.Cancel();
        _lyricsLoad?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _load = cancellation;
        var generation = ++_generation;
        Path = audioPath;
        _embeddedLyrics = embeddedLyrics;
        _linkedLyricsPath = linkedLyricsPath;
        Detail = null; FileId = null; Preferences = new(); Lyrics = AudioLyricsDocument.Empty;
        ErrorKey = ErrorDetail = null;
        IsLoading = Path is not null;
        Changed?.Invoke(this, EventArgs.Empty);
        if (Path is null) { IsLoading = false; _load = null; return; }
        try
        {
            if (mediaId is { } id)
            {
                using var scope = scopes.CreateScope();
                var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(id, cancellation.Token);
                if (generation != _generation) return;
                Detail = detail;
                FileId = detail?.Files.FirstOrDefault(file => file.Role == MediaFileRole.Playable &&
                    string.Equals(System.IO.Path.GetFullPath(file.Path), System.IO.Path.GetFullPath(Path), StringComparison.OrdinalIgnoreCase))?.Id;
            }
            var value = await preferences.GetAsync(FileId, Path, cancellation.Token);
            if (generation != _generation) return;
            Preferences = value;
            await ReloadAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { if (generation == _generation) Fail("PreferencesReadError", ex); }
        finally
        {
            if (generation == _generation) { IsLoading = false; Changed?.Invoke(this, EventArgs.Empty); }
            if (ReferenceEquals(_load, cancellation)) _load = null;
        }
    }

    public async Task ReloadAsync()
    {
        if (Path is null) return;
        _lyricsLoad?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _lyricsLoad = cancellation;
        var generation = _generation;
        IsLoading = true; ErrorKey = ErrorDetail = null;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            var document = Preferences.PreferredLyricsPath is { } selected
                ? await AudioLyricsLoader.LoadSelectedAsync(selected, cancellation.Token)
                : await AudioLyricsLoader.LoadAsync(Path, _embeddedLyrics, _linkedLyricsPath, cancellation.Token);
            if (generation != _generation || cancellation.IsCancellationRequested) return;
            Lyrics = document;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (generation == _generation && !cancellation.IsCancellationRequested)
            {
                Lyrics = AudioLyricsDocument.Empty;
                Fail(ex is FileNotFoundException or DirectoryNotFoundException ? "LyricsMissing" : "LyricsReadError", ex);
            }
        }
        finally
        {
            if (ReferenceEquals(_lyricsLoad, cancellation))
            { _lyricsLoad = null; IsLoading = false; Changed?.Invoke(this, EventArgs.Empty); }
        }
    }

    public async Task SaveAsync(AudioLyricsPreferences value, long generation)
    {
        if (generation != _generation || Path is null || _saving) return;
        var path = Path;
        var fileId = FileId;
        _saving = true;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            if (value.PreferredLyricsPath is { } selected && selected != Preferences.PreferredLyricsPath)
                await AudioLyricsLoader.LoadSelectedAsync(selected);
            if (generation != _generation) return;
            await preferences.SaveAsync(fileId, path, value);
            if (generation != _generation) return;
            var sourceChanged = value.PreferredLyricsPath != Preferences.PreferredLyricsPath;
            Preferences = value;
            ErrorKey = ErrorDetail = null;
            if (sourceChanged) await ReloadAsync();
        }
        catch (Exception ex) { if (generation == _generation) Fail("LyricsSaveError", ex); }
        finally { _saving = false; Changed?.Invoke(this, EventArgs.Empty); }
    }

    private void Fail(string key, Exception error) { ErrorKey = key; ErrorDetail = error.Message; }
    public void Dispose()
    {
        _generation++;
        _load?.Cancel(); _lyricsLoad?.Cancel();
        _load = _lyricsLoad = null;
        Changed = null;
    }
}
