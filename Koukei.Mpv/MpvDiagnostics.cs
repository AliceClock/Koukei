using System.Diagnostics;
using System.Runtime.InteropServices;
using LibMpv.Managed.Interop;

namespace Koukei.Mpv;

public sealed class MpvDiagnostics
{
    private long _windowStarted = Environment.TickCount64;
    private int _count;
    public void Record(IntPtr data)
    {
        if (data == IntPtr.Zero) return;
        var now = Environment.TickCount64;
        if (now - _windowStarted >= 60_000) { _windowStarted = now; _count = 0; }
        if (++_count > 64) return;
        var log = Marshal.PtrToStructure<MpvEventLogMessage>(data);
        var message = log.Text?.TrimEnd() ?? "";
        if (message.Length > 2048) message = message[..2048];
        Trace.TraceWarning("libmpv [{0}/{1}] {2}", log.Prefix, log.Level, message);
    }
}
