using System.Diagnostics;
using System.Runtime.InteropServices;
using Koukei.Mpv;
using Koukei.Video;
using LibMpv.Managed.Interop;
using LibMpv.Managed.Rendering;

namespace Koukei.Application.Tests;

[Trait("Category", "NativeIntegration")]
[Collection("Audio devices")]
public sealed partial class StandardD3D11RenderingTests
{
    [Fact]
    public async Task PausedVideoStepsForwardAndBackwardWithoutResuming()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService(HardwareDecodingMode.Software);
        await player.PrepareLoadAsync(true, token);
        await player.PlayWithD3D11CompositionAsync(Fixture("black-intro.mp4"), 192, 128, token);
        await player.GetTracksAsync(token).WaitAsync(token);
        Assert.True((await player.GetPlaybackStateAsync(token)) is { IsSeekable: true, Duration: > 1.4, IsPaused: true });
        await player.SeekAbsoluteAsync(1.4, token);
        await WaitAsync(async () =>
        {
            var state = await player.GetPlaybackStateAsync(token);
            return state.IsPaused && state.Position >= 1.3;
        }, token);
        var session = player.SessionId;
        var before = (await player.GetPlaybackStateAsync(token)).Position;
        await player.StepAsync(session, true);
        await WaitAsync(async () =>
        {
            var state = await player.GetPlaybackStateAsync(token);
            return state.IsPaused && state.Position > before + 0.001;
        }, token);
        await player.StepAsync(session, false);
        await WaitAsync(async () =>
        {
            var state = await player.GetPlaybackStateAsync(token);
            return state.IsPaused && Math.Abs(state.Position - before) < 0.005;
        }, token);
        Assert.Equal(session, player.SessionId);
    }

    [Fact]
    public void StandardRendererPresentsDecodedPixelsAndKeepsOwnedSwapchainAlive()
    {
        using var session = new RenderSession();
        using var renderer = new MpvD3D11Renderer(session.Handle, 96, 64);
        nint owned = 0;
        try
        {
            Check(MpvCommandInvoker.Invoke(session.Handle, "loadfile", Fixture("black-intro.mp4"), "replace"));
            WaitForRender(session.Handle, renderer, () => renderer.PresentedFrameCount > 0);
            var beforeSeek = renderer.PresentedFrameCount;
            Check(MpvCommandInvoker.Invoke(session.Handle, "seek", "1.4", "absolute+exact"));
            WaitForRender(session.Handle, renderer, () => renderer.PresentedFrameCount > beforeSeek && Position(session.Handle) >= 1.3);

            owned = renderer.AcquireSwapChainReference();
            Assert.NotEqual(IntPtr.Zero, owned);
            var beforeResize = renderer.PresentedFrameCount;
            renderer.Resize(160, 96);
            WaitForRender(session.Handle, renderer, () => renderer.PresentedFrameCount > beforeResize &&
                SwapchainProbe.Size(owned) == (160u, 96u));
            renderer.ThrowIfFailed();
            Assert.True(SwapchainProbe.PresentCount(owned) > 0);

            // The independent lease keeps the swapchain/device valid after the render
            // worker has stopped. Read back only now: no competing immediate-context work.
            renderer.Dispose();
            Assert.Equal((160u, 96u), SwapchainProbe.Size(owned));
            Assert.True(SwapchainProbe.MaximumBufferColorRange(owned) > 80,
                "A presented buffer must contain the decoded colorful scene, not just an allocated black surface.");
        }
        finally { if (owned != 0) Marshal.Release(owned); }
    }

    [Fact]
    public async Task CompositionPlaybackCanSeekResizeCloseAndReopenWithIndependentLeases()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var player = new MpvVideoPlaybackService(HardwareDecodingMode.Software);
        var nextOutput = NewOutputCompletion();
        player.SwapChainChanged += (_, e) =>
        {
            var lease = e.AcquireReference();
            if (!nextOutput.TrySetResult(new OutputLease(lease, e.SessionId, e.OutputGeneration))) lease.Dispose();
        };
        await player.PrepareLoadAsync(true, token);
        await player.PlayWithD3D11CompositionAsync(Fixture("black-intro.mp4"), 192, 128, token);
        var first = await nextOutput.Task.WaitAsync(token);
        using var firstLease = first.Reference;
        Assert.Equal(player.SessionId, first.SessionId);
        Assert.Equal(player.OutputGeneration, first.Generation);
        await player.GetTracksAsync(token).WaitAsync(token);
        await WaitAsync(async () =>
        {
            var state = await player.GetPlaybackStateAsync(token);
            Assert.Null(state.ErrorMessage);
            return state.IsPaused && state.Duration > 1 && SwapchainProbe.PresentCount(firstLease.DangerousGetHandle()) > 0;
        }, token);

        var beforeSeek = SwapchainProbe.PresentCount(firstLease.DangerousGetHandle());
        await player.SeekAbsoluteAsync(1.4, token);
        await WaitAsync(async () =>
        {
            var state = await player.GetPlaybackStateAsync(token);
            Assert.Null(state.ErrorMessage);
            return state.IsPaused && state.Position >= 1.3 &&
                SwapchainProbe.PresentCount(firstLease.DangerousGetHandle()) > beforeSeek;
        }, token);
        // ResizeBuffers exposes the new dimensions before libmpv redraws the
        // paused frame. Closing on size alone can leave both new buffers blank.
        var beforeResize = SwapchainProbe.PresentCount(firstLease.DangerousGetHandle());
        await player.SetD3D11CompositionSizeAsync(240, 160, token);
        await WaitAsync(() => Task.FromResult(SwapchainProbe.Size(firstLease.DangerousGetHandle()) == (240u, 160u) &&
            SwapchainProbe.PresentCount(firstLease.DangerousGetHandle()) > beforeResize), token);

        await player.CloseAsync(token).WaitAsync(token);
        Assert.Equal(Guid.Empty, player.SessionId);
        Assert.Equal((240u, 160u), SwapchainProbe.Size(firstLease.DangerousGetHandle()));
        Assert.True(SwapchainProbe.MaximumBufferColorRange(firstLease.DangerousGetHandle()) > 80);

        // Reopening produces a new generation and swapchain, while the UI's old lease
        // remains releasable. Retaining a lease must not keep the mpv session alive.
        nextOutput = NewOutputCompletion();
        await player.PrepareLoadAsync(true, token);
        await player.PlayWithD3D11CompositionAsync(Fixture("white-intro.mp4"), 128, 96, token);
        var second = await nextOutput.Task.WaitAsync(token);
        using var secondLease = second.Reference;
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.True(second.Generation > first.Generation);
        Assert.NotEqual(firstLease.DangerousGetHandle(), secondLease.DangerousGetHandle());
        await player.GetTracksAsync(token).WaitAsync(token);
        await WaitAsync(() => Task.FromResult(SwapchainProbe.PresentCount(secondLease.DangerousGetHandle()) > 0), token);
        await player.CloseAsync(token).WaitAsync(token);
        Assert.Equal((128u, 96u), SwapchainProbe.Size(secondLease.DangerousGetHandle()));
        Assert.Equal((240u, 160u), SwapchainProbe.Size(firstLease.DangerousGetHandle()));
    }

    private static TaskCompletionSource<OutputLease> NewOutputCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed record OutputLease(SwapChainReference Reference, Guid SessionId, long Generation);
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
    private static void Check(MpvError error) => Assert.True(error >= 0, $"libmpv returned {error}.");

    private static void WaitForRender(MpvHandle handle, MpvD3D11Renderer renderer, Func<bool> ready)
    {
        var elapsed = Stopwatch.StartNew();
        while (!ready())
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            renderer.ThrowIfFailed();
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(12), "No completed D3D11 frame reached the swapchain.");
            var pointer = MpvNative.MpvWaitEvent(handle, .01);
            if (pointer == IntPtr.Zero) continue;
            var item = Marshal.PtrToStructure<MpvEvent>(pointer);
            Assert.NotEqual(MpvEventId.Shutdown, item.EventId);
            if (item.EventId == MpvEventId.EndFile && item.Data != IntPtr.Zero)
            {
                var ended = Marshal.PtrToStructure<MpvEventEndFile>(item.Data);
                Assert.NotEqual(MpvEndFileReason.Error, ended.Reason);
            }
        }
        renderer.ThrowIfFailed();
    }

    private static double Position(MpvHandle handle)
    {
        if (MpvNative.MpvGetProperty(handle, "time-pos", MpvFormat.Node, out var value) < 0) return -1;
        try { return value.Format == MpvFormat.Double ? value.Double : -1; }
        finally { MpvNative.MpvFreeNodeContents(ref value); }
    }

    private static async Task WaitAsync(Func<Task<bool>> ready, CancellationToken token)
    {
        while (!await ready()) await Task.Delay(10, token);
    }

    private sealed class RenderSession : IDisposable
    {
        public MpvHandle Handle { get; }
        public RenderSession()
        {
            MpvRuntime.Validate();
            Handle = MpvNative.MpvCreate();
            Assert.NotEqual(IntPtr.Zero, Handle.Handle);
            try
            {
                foreach (var (name, value) in new Dictionary<string, string>
                {
                    ["config"] = "no", ["load-scripts"] = "no", ["media-controls"] = "no",
                    ["vo"] = "libmpv", ["ao"] = "null", ["hwdec"] = "no", ["pause"] = "yes",
                    ["idle"] = "yes", ["keep-open"] = "yes", ["terminal"] = "no", ["osd-level"] = "0"
                }) Check(MpvNative.MpvSetOptionString(Handle, name, value));
                Check(MpvNative.MpvInitialize(Handle));
            }
            catch { MpvNative.MpvTerminateDestroy(Handle); throw; }
        }
        public void Dispose() => MpvNative.MpvTerminateDestroy(Handle);
    }

    // Independent DXGI/D3D11 inspection using the Windows SDK COM layouts. The
    // production renderer is not asked to supply its own pixel-verification result.
    private static class SwapchainProbe
    {
        private static readonly Guid Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        private static readonly Guid Device = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");
        public static (uint Width, uint Height) Size(nint chain)
        {
            Marshal.ThrowExceptionForHR(Method<GetDesc1>(chain, 18)(chain, out var desc));
            return (desc.Width, desc.Height);
        }
        public static uint PresentCount(nint chain)
        {
            Marshal.ThrowExceptionForHR(Method<GetLastPresentCount>(chain, 17)(chain, out var count));
            return count;
        }
        public static int MaximumBufferColorRange(nint chain)
        {
            Marshal.ThrowExceptionForHR(Method<GetDesc1>(chain, 18)(chain, out var desc));
            Assert.Equal(87u, desc.Format); // DXGI_FORMAT_B8G8R8A8_UNORM.
            Assert.InRange(desc.BufferCount, 1u, 4u);
            var result = 0;
            for (uint index = 0; index < desc.BufferCount; index++)
                result = Math.Max(result, BufferColorRange(chain, index));
            return result;
        }
        public static uint Format(nint chain)
        {
            Marshal.ThrowExceptionForHR(Method<GetDesc1>(chain, 18)(chain, out var desc));
            return desc.Format;
        }
        public static int[] ReadChart(nint chain, bool subtitle = false, bool calibration = false, bool subtitleBands = false)
        {
            Marshal.ThrowExceptionForHR(Method<GetDesc1>(chain, 18)(chain, out var desc));
            var samples = new int[subtitleBands ? 6 : calibration ? 120 : subtitle ? 1 : 5];
            for (uint i = 0; i < desc.BufferCount; ++i)
            {
                var next = new int[samples.Length];
                BufferColorRange(chain, i, next);
                if (next.Sum() > samples.Sum()) samples = next;
            }
            return samples;
        }
        private static int BufferColorRange(nint chain, uint index, int[]? patches = null)
        {
            nint source = 0, device = 0, context = 0, staging = 0;
            var textureId = Texture2D;
            var deviceId = Device;
            try
            {
                Marshal.ThrowExceptionForHR(Method<GetBuffer>(chain, 9)(chain, index, ref textureId, out source));
                Marshal.ThrowExceptionForHR(Method<GetDevice>(chain, 7)(chain, ref deviceId, out device));
                Method<GetImmediateContext>(device, 40)(device, out context);
                Method<GetTextureDesc>(source, 10)(source, out var desc);
                Assert.True(desc.Format is 87 or 24);
                Assert.InRange(desc.Width, 1u, 4096u);
                Assert.InRange(desc.Height, 1u, 4096u);
                desc.Usage = 3; // D3D11_USAGE_STAGING.
                desc.BindFlags = 0;
                desc.CpuAccessFlags = 0x20000; // D3D11_CPU_ACCESS_READ.
                desc.MiscFlags = 0;
                Marshal.ThrowExceptionForHR(Method<CreateTexture2D>(device, 5)(device, ref desc, 0, out staging));
                Method<CopyResource>(context, 47)(context, staging, source);
                Marshal.ThrowExceptionForHR(Method<Map>(context, 14)(context, staging, 0, 1, 0, out var mapped));
                try
                {
                    if (patches is { Length: 120 })
                    {
                        for (int band = 0; band < 4; band++)
                        for (int col = 0; col < 10; col++)
                        {
                            var y = (int)desc.Height * (2 * band + 1) / 8;
                            var x = (int)desc.Width * (2 * col + 1) / 20;
                            var packed = Marshal.ReadInt32(mapped.Data + checked((int)(y * mapped.RowPitch)), x * 4);
                            for (int c = 0; c < 3; c++)
                                patches[(band * 10 + col) * 3 + c] = desc.Format == 24
                                    ? (packed >> (10 * c)) & 1023 : (packed >> (8 * (2 - c))) & 255;
                        }
                        return 0;
                    }
                    if (patches is { Length: 6 })
                    {
                        for (var y = 0; y < desc.Height; y++)
                        {
                            var scanline = mapped.Data + checked((int)(y * mapped.RowPitch));
                            var band = y < desc.Height / 2 ? 0 : 3;
                            for (int x = 0; x < desc.Width; x++)
                            {
                                int pixel = Marshal.ReadInt32(scanline, x * 4);
                                for (int channel = 0; channel < 3; channel++)
                                {
                                    var code = desc.Format == 24 ? (pixel >> (10 * channel)) & 1023 :
                                        (pixel >> (8 * (2 - channel))) & 255;
                                    patches[band + channel] = Math.Max(patches[band + channel], code);
                                }
                            }
                        }
                        return 0;
                    }
                    if (patches is { Length: 1 })
                    {
                        Assert.Equal(24u, desc.Format);
                        for (var y = (int)desc.Height * 3 / 4; y < desc.Height; ++y)
                        {
                            var start = mapped.Data + checked((int)(y * mapped.RowPitch));
                            for (int x = 0; x < desc.Width; ++x)
                                patches[0] = Math.Max(patches[0], (Marshal.ReadInt32(start, x * 4) >> 10) & 1023);
                        }
                        return 0;
                    }
                    if (patches is not null)
                    {
                        var center = mapped.Data + checked((int)(desc.Height / 2 * mapped.RowPitch));
                        for (var i = 0; i < patches.Length; ++i)
                        {
                            var x = (int)(desc.Width * (2 * i + 1) / (2 * patches.Length));
                            var pixel = Marshal.ReadInt32(center, x * 4);
                            patches[i] = desc.Format == 24 ? (pixel >> 10) & 1023 : (pixel >> 8) & 255;
                        }
                        return 0;
                    }
                    var row = new byte[checked((int)desc.Width * 4)];
                    var minimum = 255;
                    var maximum = 0;
                    for (uint y = 0; y < desc.Height; y += Math.Max(1u, desc.Height / 32))
                    {
                        Marshal.Copy(mapped.Data + checked((int)(y * mapped.RowPitch)), row, 0, row.Length);
                        for (var x = 0; x < row.Length; x += 4)
                        {
                            var luminance = (row[x] * 114 + row[x + 1] * 587 + row[x + 2] * 299) / 1000;
                            minimum = Math.Min(minimum, luminance);
                            maximum = Math.Max(maximum, luminance);
                        }
                    }
                    return maximum - minimum;
                }
                finally { Method<Unmap>(context, 15)(context, staging, 0); }
            }
            finally
            {
                foreach (var pointer in new[] { staging, context, device, source })
                    if (pointer != 0) Marshal.Release(pointer);
            }
        }

        private static T Method<T>(nint instance, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
        [StructLayout(LayoutKind.Sequential)] private struct SampleDescription { public uint Count, Quality; }
        [StructLayout(LayoutKind.Sequential)] private struct ChainDescription
        {
            public uint Width, Height, Format;
            public int Stereo;
            public SampleDescription Sample;
            public uint BufferUsage, BufferCount, Scaling, SwapEffect, AlphaMode, Flags;
        }
        [StructLayout(LayoutKind.Sequential)] private struct TextureDescription
        {
            public uint Width, Height, MipLevels, ArraySize, Format;
            public SampleDescription Sample;
            public uint Usage, BindFlags, CpuAccessFlags, MiscFlags;
        }
        [StructLayout(LayoutKind.Sequential)] private struct MappedSubresource { public nint Data; public uint RowPitch, DepthPitch; }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDesc1(nint self, out ChainDescription desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetLastPresentCount(nint self, out uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetBuffer(nint self, uint index, ref Guid id, out nint buffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDevice(nint self, ref Guid id, out nint device);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void GetImmediateContext(nint self, out nint context);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void GetTextureDesc(nint self, out TextureDescription desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture2D(nint self, ref TextureDescription desc, nint data, out nint texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyResource(nint self, nint destination, nint source);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Map(nint self, nint resource, uint subresource, uint type, uint flags, out MappedSubresource mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void Unmap(nint self, nint resource, uint subresource);
    }
}
