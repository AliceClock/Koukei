namespace Koukei.Application.Playback;

public sealed partial class PlaybackCoordinator
{
    private CancellationTokenSource? _timer;
    private Guid? _stopAfter;
    public int SleepMinutes { get; private set; }
    public event EventHandler? TimerChanged;

    // -1 is tied to the current entry. Timed pauses follow the queue across tracks.
    public void SetSleepTimer(int minutes)
    {
        CancellationToken? next;
        lock (_queueLock)
        {
            _timer?.Cancel();
            _timer?.Dispose();
            if (_queue.Current is null) minutes = 0;
            SleepMinutes = minutes;
            _stopAfter = minutes == -1 ? _queue.Current?.QueueEntryId : null;
            _timer = minutes > 0 ? new() : null;
            next = _timer?.Token;
        }
        RefreshPreparedAudio();
        TimerChanged?.Invoke(this, EventArgs.Empty);
        if (next is { } token) _ = PauseAfterAsync(minutes, token);
    }

    private bool ConsumeSleepTimer(Guid id)
    {
        lock (_queueLock)
        {
            if (_stopAfter != id) return false;
            _stopAfter = null;
            SleepMinutes = 0;
        }
        TimerChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private async Task PauseAfterAsync(int minutes, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(minutes), token);
            await SetPausedAsync(true, cancellationToken: token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally
        {
            bool expired;
            lock (_queueLock)
            {
                expired = !token.IsCancellationRequested && _timer?.Token == token;
                if (expired)
                {
                    _timer!.Dispose();
                    _timer = null;
                    SleepMinutes = 0;
                }
            }
            if (expired) TimerChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
