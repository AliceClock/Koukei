using System;
using System.IO;
using System.Text.Json;
using System.Threading;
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
    private readonly Timer _timer;
    private volatile PlayerOptions _current;
    private bool _dirty;
    private bool _disposed;
    public PlayerOptions Current => _current;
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

    public void Update(Func<PlayerOptions, PlayerOptions> change)
    {
        lock (_gate)
        {
            var next = change(_current);
            if (next == _current) return;
            Save(next);
            _current = next;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Progress events are frequent. Only actual changes to transport controls
    // schedule an atomic write, and never block playback on filesystem I/O.
    public void Observe(PlaybackSnapshot snapshot)
    {
        if (snapshot.Audio is { Status: AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused } a &&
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
        File.WriteAllBytes(_file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(options with
        {
            Audio = options.Audio.ForStartup(options), Video = options.Video.ForStartup(options)
        }));
        File.Move(_file + ".tmp", _file, true);
        _dirty = false;
    }

    private void Flush()
    {
        try { lock (_gate) if (_dirty) Save(_current); }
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
