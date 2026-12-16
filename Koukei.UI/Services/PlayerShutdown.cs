using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Koukei.UI.Services;

// Release the video surface on the UI thread before shutting down the playback engines.
internal static class PlayerShutdown
{
    internal static async Task RunAsync(Func<Task> closeVideo, IDisposable systemMedia, IDisposable power,
        IDisposable audioSession, Func<Task> stopPlayback, Func<Task> flushProgress, Func<Task> disposeServices)
    {
        var errors = new List<Exception>();
        async Task AttemptAsync(Func<Task> action)
        {
            try { await action(); }
            catch (Exception ex) { errors.Add(ex); }
        }

        await AttemptAsync(closeVideo);
        foreach (var session in new[] { systemMedia, power, audioSession })
        {
            try { session.Dispose(); }
            catch (Exception ex) { errors.Add(ex); }
        }

        try { await stopPlayback(); }
        catch (Exception ex)
        {
            errors.Add(ex);
            // StopAllAsync normally drains the progress writer itself.
            await AttemptAsync(flushProgress);
        }
        await AttemptAsync(disposeServices);
        if (errors.Count != 0) throw new AggregateException(errors);
    }
}
