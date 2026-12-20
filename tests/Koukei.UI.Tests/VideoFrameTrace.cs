using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Services;
using Koukei.Video;
using Microsoft.Win32.SafeHandles;
using Microsoft.UI.Windowing;
using Windows.Devices.Enumeration;
using WinRT.Interop;

namespace Koukei.UI;

// This probe runs only in opt-in power, HDR and display regressions. Keep core API queries off
// both the UI thread and the swap-chain sampler, and defer disk I/O.
internal static class VideoFrameTrace
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period,
        nint callback, nint state, bool resume);

    private sealed class SamplingTimer : WaitHandle
    {
        internal SamplingTimer()
        {
            // A per-probe timer avoids changing process-wide timer resolution.
            const uint highResolution = 2, synchronizeAndModify = 0x100002;
            SafeWaitHandle = CreateWaitableTimerExW(0, 0, highResolution, synchronizeAndModify);
            long due = -TimeSpan.TicksPerMillisecond;
            if (SafeWaitHandle.IsInvalid || !SetWaitableTimer(SafeWaitHandle, ref due, 1, 0, 0, false))
            {
                var error = new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Dispose();
                throw error;
            }
        }
    }

    internal static async Task<bool> TraceHdrAsync(MpvVideoPlaybackService video, int round,
        Func<(bool Visible, bool Motion)> chrome, Func<Task<bool>> run)
    {
        if (Environment.GetEnvironmentVariable("KOUKEI_FRAME_TRACE") != "Watch")
            return await run();

        var folder = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!;
        using var stop = new CancellationTokenSource();
        var frames = new List<(long Tick, long Frame, long SamplerGap, bool Visible, bool Motion)>(2048);
        var origin = DateTimeOffset.Now;
        var start = Stopwatch.GetTimestamp();
        var sampler = Task.Factory.StartNew(() =>
        {
            using var timer = new SamplingTimer();
            var previous = start;
            long frame = -1, gap = 0;
            while (!stop.IsCancellationRequested)
            {
                var count = video.TestPresentCount;
                var now = Stopwatch.GetTimestamp();
                gap = Math.Max(gap, now - previous);
                if (count != frame)
                {
                    var state = chrome();
                    frames.Add((now, count, gap, state.Visible, state.Motion));
                    frame = count;
                    gap = 0;
                }
                previous = now;
                timer.WaitOne();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { return await run(); }
        finally
        {
            stop.Cancel();
            await sampler;
            using var writer = File.CreateText(Path.Combine(folder, $"hdr-presents-{round}.csv"));
            writer.WriteLine("time,frame,intervalMs,samplerMs,controls,animating");
            var previous = start;
            foreach (var (tick, frame, gap, visible, motion) in frames)
            {
                var time = origin + Stopwatch.GetElapsedTime(start, tick);
                var elapsed = Stopwatch.GetElapsedTime(previous, tick).TotalMilliseconds;
                writer.WriteLine(FormattableString.Invariant($"{time:HH:mm:ss.ffffff},{frame},{elapsed:F3},{gap * 1000d / Stopwatch.Frequency:F3},{visible},{motion}"));
                previous = tick;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Statistics
    {
        internal uint PresentCount, PresentRefreshCount, SyncRefreshCount;
        internal long SyncQpcTime, SyncGpuTime;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetStatistics(nint swapChain, out Statistics stats);

    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point pt);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { internal int X, Y; }

    private static string Desktop(nint hwnd)
    {
        var session = PlaybackPowerSession.IsSessionLocked() switch { true => 0, false => 1, _ => -1 };
        GetWindowRect(hwnd, out var rect);
        var center = new Point { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
        return $"{session},{IsWindowVisible(hwnd)},{IsIconic(hwnd)},{GetForegroundWindow() == hwnd},{GetAncestor(WindowFromPoint(center), 2) == hwnd}";
    }

    // Unlike a power recovery trace, this spans multiple swap chains. Avoid
    // pinning a retired surface and sample the renderer's cumulative Presents.
    internal static async Task TraceDisplaysAsync(MainWindow window, MpvVideoPlaybackService video, Func<Task> test)
    {
        var folder = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!;
        var hwnd = WindowNative.GetWindowHandle(window);
        var frames = new List<string> { "ms,rendered,samplerIntervalMs" };
        var state = new List<string> { "ms,sessionUnlocked,visible,minimized,foreground,centerVisible,position,avsync,decoderDrop,outputDrop,delayed,mistimed,paused,held,generation,hdr,queryMs,desktopMs" };
        using var done = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var events = new ConcurrentQueue<string>();
        void Mark(string stage) => events.Enqueue($"{clock.ElapsedMilliseconds},{stage}");
        var areas = DisplayArea.CreateWatcher();
        var monitors = DeviceInformation.CreateWatcher(
            "System.Devices.InterfaceClassGuid:=\"{E6F07B5F-EE97-4A90-B076-33F57BF4EAA7}\"");
        void Removed(DisplayAreaWatcher sender, DisplayArea args) => Mark("area-removed");
        void Changed(DisplayAreaWatcher sender, DisplayArea args) => Mark("area-changed");
        void Disconnected(DeviceWatcher sender, DeviceInformationUpdate args) => Mark("interface-removed");
        void Connected(DeviceWatcher sender, DeviceInformation args) => Mark("interface-added");
        void ColorChanged(object? sender, EventArgs args) => Mark(video.ColorStatus.Hdr10 ? "hdr" : "sdr");
        areas.Removed += Removed;
        areas.Updated += Changed;
        areas.Added += Changed;
        monitors.Removed += Disconnected;
        monitors.Added += Connected;
        video.ColorStatusChanged += ColorChanged;
        areas.Start();
        monitors.Start();
        App.WriteStartupDiagnostic("Begin display trace");
        var sample = Task.Factory.StartNew(() =>
        {
            long previous = -1;
            long last = 0;
            while (!done.IsCancellationRequested)
            {
                long at = clock.ElapsedMilliseconds;
                var count = video.TestPresentCount;
                if (previous != count || at - last >= 20) frames.Add($"{at},{count},{at-last}");
                last = at;
                previous = count;
                Thread.Sleep(5);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var counters = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                var at = clock.ElapsedMilliseconds;
                var desktop = Desktop(hwnd);
                var desktopMs = clock.ElapsedMilliseconds - at;
                var values = await video.ReadTestFrameCountersAsync(includePause: true);
                state.Add($"{at},{desktop},{values},{video.OutputGeneration},{video.ColorStatus.Hdr10},{clock.ElapsedMilliseconds-at},{desktopMs}");
                await Task.Delay(40);
            }
        });
        try { await test(); }
        finally
        {
            done.Cancel();
            video.ColorStatusChanged -= ColorChanged;
            monitors.Removed -= Disconnected;
            monitors.Added -= Connected;
            areas.Removed -= Removed;
            areas.Updated -= Changed;
            areas.Added -= Changed;
            monitors.Stop();
            areas.Stop();
            await Task.WhenAll(sample, counters);
            File.WriteAllLines(Path.Combine(folder, "events.csv"), events);
            File.WriteAllLines(Path.Combine(folder, "frames.csv"), frames);
            File.WriteAllLines(Path.Combine(folder, "state.csv"), state);
        }
    }

    internal static async Task RunAsync(MainWindow window, MpvVideoPlaybackService video, SwapChainReference lease)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        var folder = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!;
        var cover = Environment.GetEnvironmentVariable("KOUKEI_FRAME_TRACE") == "Hide";
        var sleep = Environment.GetEnvironmentVariable("KOUKEI_TEST_PART") is "Sleep" or "HdrSleep";
        var length = sleep ? 31000 : 15000;
        var ptr = lease.DangerousGetHandle();
        var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr), 16 * IntPtr.Size);
        var statistics = Marshal.GetDelegateForFunctionPointer<GetStatistics>(method);
        var frames = new List<string> { "ms,rendered,displayed,refresh,sync,qpc,hr,queryMs" };
        var state = new List<string> { "ms,sessionUnlocked,visible,minimized,foreground,centerVisible,position,avsync,decoderDrop,outputDrop,delayed,mistimed,queryMs" };
        await video.StartFrameLogAsync(Path.Combine(folder, "render.log"));
        var start = Stopwatch.StartNew();
        App.WriteStartupDiagnostic($"Frame trace session={video.SessionId} QPC={Stopwatch.Frequency} length={length}ms");
        long lastChange = 0, maxGap = 0, lastFrame = video.TestPresentCount;
        var sample = Task.Factory.StartNew(() =>
        {
            while (start.ElapsedMilliseconds < length)
            {
                var at = start.ElapsedMilliseconds;
                var rendered = video.TestPresentCount;
                if (rendered != lastFrame)
                {
                    maxGap = Math.Max(maxGap, at - lastChange);
                    lastChange = at;
                    lastFrame = rendered;
                }
                var hr = statistics(ptr, out var s);
                frames.Add($"{at},{rendered},{s.PresentCount},{s.PresentRefreshCount},{s.SyncRefreshCount},{s.SyncQpcTime},{hr:X8},{start.ElapsedMilliseconds-at}");
                Thread.Sleep(5);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var counters = Task.Run(async () =>
        {
            while (start.ElapsedMilliseconds < length)
            {
                var at = start.ElapsedMilliseconds;
                var desktop = Desktop(hwnd);
                var values = await video.ReadTestFrameCountersAsync();
                state.Add($"{at},{desktop},{values},{start.ElapsedMilliseconds-at}");
                await Task.Delay(100);
            }
        });
        try
        {
            if (cover)
            {
                await Task.Delay(3000);
                window.AppWindow.Hide();
                try { await Task.Delay(5000); }
                finally { window.AppWindow.Show(false); }
            }
        }
        finally
        {
            await Task.WhenAll(sample, counters);
            File.WriteAllLines(Path.Combine(folder, "frames.csv"), frames);
            File.WriteAllLines(Path.Combine(folder, "state.csv"), state);
        }
        maxGap = Math.Max(maxGap, length - lastChange);
        var counts = state[^1].Split(',');
        App.WriteStartupDiagnostic($"Frame trace ended max submit gap={maxGap}ms decoder drops={counts[8]} output drops={counts[9]}");
        WinUIRegression.Check(counts[8] == "0" && counts[9] == "0", "no decoder or output drops after recovery");
        WinUIRegression.Check(maxGap < 200, "no 200 ms presentation stall after recovery");
    }
}
