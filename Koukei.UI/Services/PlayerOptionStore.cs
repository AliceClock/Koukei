using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.Application.Playback;
using Koukei.Video;

namespace Koukei.UI.Services;

// Independent of the existing shuffle/repeat and device settings. Missing
// fields inherit the product defaults, including in older user profiles.
internal sealed class PlayerOptionStore : IPlayerOptions, IDisposable
{
    private readonly string _file;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writers = new(1, 1);
    private readonly Timer _timer;
    private volatile PlayerOptions _current;
    private bool _dirty;
    private bool _disposed;
    public PlayerOptions Current => _current;
    public int MusicSeekSeconds => Current.SeekSeconds is > 0 and var seconds ? seconds : 15;
    public event EventHandler? Changed;
    public event Action<Exception>? SaveFailed;

    public PlayerOptionStore(string directory)
    {
        _file = Path.Combine(directory, "player-preferences.json");
        _timer = new Timer(_ => Flush());
        try
        {
            _current = File.Exists(_file) ? JsonSerializer.Deserialize<PlayerOptions>(File.ReadAllBytes(_file)) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _current = new();
        }
    }

    public async Task UpdateAsync(Func<PlayerOptions, PlayerOptions> change)
    {
        if (await CommitAsync(change)) Changed?.Invoke(this, EventArgs.Empty);
    }

    // Keep edits in order, but let transport updates proceed during sharing
    // conflicts. Each attempt uses the latest audio/video snapshot.
    private async Task<bool> CommitAsync(Func<PlayerOptions, PlayerOptions>? change)
    {
        await _writers.WaitAsync().ConfigureAwait(false);
        try
        {
            for (int delay = 15; ; delay *= 2)
            {
                lock (_gate)
                {
                    if (change == null && !_dirty) return false;
                    var next = change == null ? _current : change(_current);
                    if (change != null && next == _current) return false;
                    try
                    {
                        Save(next);
                        _current = next;
                        return true;
                    }
                    catch (Exception ex) when (PreferenceFile.CanRetry(ex, _file, delay)) { }
                }
                await Task.Delay(delay).ConfigureAwait(false);
            }
        }
        finally { _writers.Release(); }
    }

    // Progress events are frequent. Only actual changes to transport controls
    // schedule an atomic write, and never block playback on filesystem I/O.
    public void Observe(PlaybackSnapshot snapshot)
    {
        if (snapshot.Audio is { IsDoP: false, Status: AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused } a &&
            a.SessionId == snapshot.SessionId)
            Remember(true, new(a.Volume, a.IsMuted, a.Speed));
        else if (snapshot.Video is { Status: VideoPlaybackStatus.Playing or VideoPlaybackStatus.Paused } v &&
            v.SessionId == snapshot.SessionId)
            Remember(false, new(v.Volume, v.IsMuted, v.Speed));
    }

    internal void Remember(bool audio, TransportOptions value)
    {
        lock (_gate)
        {
            if (_disposed || (audio ? _current.Audio : _current.Video) == value) return;
            _current = audio ? _current with { Audio = value } : _current with { Video = value };
            if (!_current.RememberVolume && !_current.RememberSpeed) return;
            _dirty = true;
            _timer.Change(450, Timeout.Infinite);
        }
    }

    private void Save(PlayerOptions options)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var staging = _file + ".tmp";
        // Retain ownership until the atomic rename. A second instance cannot
        // overwrite the staged bytes between serialization and replacement.
        using var stream = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.Delete);
        try
        {
            JsonSerializer.Serialize(stream, options with
            {
                Audio = options.Audio.ForStartup(options), Video = options.Video.ForStartup(options)
            });
            stream.Flush();
            File.Move(staging, _file, overwrite: true);
        }
        catch
        {
            File.Delete(staging);
            throw;
        }
        _dirty = false;
    }

    private void Flush()
    {
        try { CommitAsync(null).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SaveFailed?.Invoke(ex); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer.Dispose();
        }
        Flush();
    }
}
