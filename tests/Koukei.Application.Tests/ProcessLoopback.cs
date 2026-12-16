using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Koukei.Application.Tests;

// Test-host render streams only. Never open a microphone or a system-wide loopback.
// PCM is kept in memory, discarded after measuring the splice, and never exported.
[SupportedOSPlatform("windows10.0.20348")]
internal static class ProcessLoopback
{
    private const int Rate = 48000;
    internal sealed record Recording(float[] Left, float[] Right);

    public static async Task<Recording> MeasureAsync(Func<Task> play, CancellationToken token)
    {
        var client = await ActivateAsync().WaitAsync(TimeSpan.FromSeconds(5), token);
        using var ready = new AutoResetEvent(false);
        try
        {
            var format = new WaveFormat { Tag = 3, Channels = 2, Rate = Rate, BytesPerSecond = Rate * 8,
                BlockAlign = 8, Bits = 32 };
            client.Initialize(0, 0x20000 | 0x40000, 0, 0, ref format, 0); // shared, loopback, event callback
            client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
            var iid = typeof(ICapture).GUID;
            client.GetService(ref iid, out var capture);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                client.Start();
                var stream = Task.Factory.StartNew(() => Collect(capture, ready, stop.Token),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                try
                {
                    await Task.Delay(150, token);
                    await play();
                    await Task.Delay(1000, token);
                }
                finally
                {
                    stop.Cancel();
                    await stream;
                }
                return await stream;
            }
            finally
            {
                client.Stop();
                Marshal.ReleaseComObject(capture);
            }
        }
        finally { Marshal.ReleaseComObject(client); }
    }

    private static Recording Collect(ICapture capture, AutoResetEvent ready, CancellationToken stop)
    {
        var stereo = new float[Rate * 2];
        var left = new List<float>(Rate * 8);
        var right = new List<float>(Rate * 8);
        WaitHandle[] handles = [ready, stop.WaitHandle];
        ulong? next = null;
        while (WaitHandle.WaitAny(handles) == 0)
        {
            capture.GetNextPacketSize(out var size);
            while (size > 0)
            {
                capture.GetBuffer(out var buffer, out var count, out var flags, out var position, out _);
                try
                {
                    // The virtual process endpoint can return zero for every
                    // device position. Enforce position continuity when supplied.
                    if (left.Count > 0 && ((flags & 1) != 0 || next.HasValue && position != next))
                        throw new InvalidDataException($"Loopback discontinuity at {left.Count}: flags={flags}, expected {next}, got {position}.");
                    if (position != 0) next = position + count;
                    var silent = (flags & 2) != 0;
                    if (!silent) Marshal.Copy(buffer, stereo, 0, checked((int)count * 2));
                    for (var i = 0; i < count; i++)
                    {
                        left.Add(silent ? 0 : stereo[2 * i]);
                        right.Add(silent ? 0 : stereo[2 * i + 1]);
                    }
                }
                finally { capture.ReleaseBuffer(count); }
                capture.GetNextPacketSize(out size);
            }
        }
        return new(left.ToArray(), right.ToArray());
    }

    private static async Task<IClient> ActivateAsync()
    {
        var args = Marshal.AllocCoTaskMem(12);
        try
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS, PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
            Marshal.Copy(new[] { 1, Environment.ProcessId, 0 }, 0, args, 3);
            var parameters = new Blob { Type = 65, Size = 12, Data = args };
            var handler = new Handler();
            var iid = typeof(IClient).GUID;
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid,
                ref parameters, handler, out var operation));
            try { return await handler.Completion.Task.ConfigureAwait(false); }
            finally { Marshal.ReleaseComObject(operation); }
        }
        finally { Marshal.FreeCoTaskMem(args); }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Blob
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public int Size;
        [FieldOffset(16)] public nint Data;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public int Rate, BytesPerSecond;
        public ushort BlockAlign, Bits, Extra;
    }

    [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid,
        ref Blob parameters, IHandler handler, out IOperation operation);

    [ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    public interface IHandler
    {
        [PreserveSig] int ActivateCompleted(IOperation operation);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    public interface IOperation
    {
        void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object client);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Handler : IHandler
    {
        internal TaskCompletionSource<IClient> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ActivateCompleted(IOperation operation)
        {
            try
            {
                operation.GetActivateResult(out var result, out var client);
                Marshal.ThrowExceptionForHR(result);
                Completion.TrySetResult((IClient)client);
            }
            catch (Exception ex) { Completion.TrySetException(ex); }
            return 0;
        }
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    private interface IClient
    {
        void Initialize(int mode, int flags, long duration, long period, ref WaveFormat format, nint session);
        void GetBufferSize();
        void GetStreamLatency();
        void GetCurrentPadding();
        void IsFormatSupported();
        void GetMixFormat();
        void GetDevicePeriod();
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(nint handle);
        void GetService(ref Guid iid, out ICapture capture);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    private interface ICapture
    {
        void GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong qpc);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint size);
    }
}
