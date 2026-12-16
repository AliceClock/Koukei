using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.Tests;

// xUnit collections serialize tests in one host only. An exclusive WASAPI
// stream can also invalidate shared streams in a separate WinUI test process.
internal static class AudioDeviceLease
{
    public static async Task<FileStream> AcquireAsync(CancellationToken token = default)
    {
        var path = Path.Combine(Path.GetTempPath(), "Koukei.Wasapi.Tests.lock");
        var started = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020)) // ERROR_SHARING_VIOLATION
            {
                if (started.Elapsed >= TimeSpan.FromSeconds(60))
                    throw new TimeoutException("Another Koukei test host is still using WASAPI.", ex);
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }
    }
}
