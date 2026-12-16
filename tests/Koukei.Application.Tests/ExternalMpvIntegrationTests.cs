using System.Diagnostics;
using System.Runtime.InteropServices;
using Koukei.Mpv;
using LibMpv.Managed.Interop;
using ManagedClient = LibMpv.Managed.MpvClient;
using ManagedEvent = LibMpv.Managed.MpvEvent;
using ManagedValue = LibMpv.Managed.MpvValue;

namespace Koukei.Application.Tests;

[Trait("Category", "NativeIntegration")]
public sealed class ExternalMpvIntegrationTests
{
    [Fact]
    public void ActiveNativeContractsComeFromTheExternalAssembly()
    {
        var external = typeof(ManagedClient).Assembly;
        Assert.Equal("LibMpv.Managed", external.GetName().Name);
        Assert.Same(external, typeof(MpvNative).Assembly);
        Assert.Same(external, typeof(MpvHandle).Assembly);
        Assert.Same(external, typeof(MpvCommandInvoker).Assembly);
        Assert.Same(external, typeof(MpvPlaybackEvent).GetProperty(nameof(MpvPlaybackEvent.Id))!.PropertyType.Assembly);
        Assert.Null(typeof(MpvRuntime).Assembly.GetType("Koukei.Mpv.Interop.MpvNative"));
        Assert.Null(typeof(MpvRuntime).Assembly.GetType("Koukei.Mpv.Interop.MpvHandle"));

        MpvRuntime.Validate();
        var version = MpvNative.MpvClientApiVersion();
        Assert.Equal(2u, version >> 16);
        Assert.True((version & 0xffff) >= 6);
        Assert.NotEqual(IntPtr.Zero, MpvNativeLibrary.GetExport("mpv_create"));
        // A second initialization must preserve handles already owned by the app.
        MpvNativeLibrary.Initialize(MpvNativeLibrary.LibraryPath);
    }

    [Fact]
    public void ExternalLowLevelApiDeliversRepliesAndOwnsReturnedNativeValues()
    {
        using var native = new SilentNativeSession();
        var path = Fixture("tagged-16.flac");
        const ulong request = 0x1020304050607080;
        Check(MpvCommandInvoker.InvokeAsynchronous(native.Handle, request, "loadfile", path, "replace"));

        var commandCompleted = false;
        var fileLoaded = false;
        var deadline = Stopwatch.StartNew();
        while (!commandCompleted || !fileLoaded)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(10), "Timed out waiting for external libmpv command and file events.");
            var pointer = MpvNative.MpvWaitEvent(native.Handle, .025);
            if (pointer == IntPtr.Zero) continue;
            var item = Marshal.PtrToStructure<MpvEvent>(pointer);
            if (item.EventId == MpvEventId.CommandReply && item.ReplyUserdata == request)
            {
                Check(item.Error);
                commandCompleted = true;
            }
            if (item.EventId == MpvEventId.FileLoaded) fileLoaded = true;
            Assert.NotEqual(MpvEventId.Shutdown, item.EventId);
            Assert.NotEqual(MpvEventId.EndFile, item.EventId);
        }

        var allocatedPath = MpvNative.MpvGetPropertyStringPointer(native.Handle, "path");
        Assert.NotEqual(IntPtr.Zero, allocatedPath);
        try { Assert.Equal(path, Marshal.PtrToStringUTF8(allocatedPath)); }
        finally { MpvNative.MpvFree(allocatedPath); }

        // Unlike a property string, the error description is library-owned. Reading it
        // repeatedly must not transfer ownership or invalidate later API calls.
        var description = MpvNative.MpvErrorString(MpvError.PropertyNotFound);
        Assert.False(string.IsNullOrWhiteSpace(description));
        Assert.Equal(description, MpvNative.MpvErrorString(MpvError.PropertyNotFound));

        var arguments = new[] { "expand-text", "${path}" };
        var pointers = new IntPtr[arguments.Length + 1];
        var argv = IntPtr.Zero;
        var result = default(MpvNode);
        try
        {
            for (var index = 0; index < arguments.Length; index++)
                pointers[index] = Marshal.StringToCoTaskMemUTF8(arguments[index]);
            argv = Marshal.AllocCoTaskMem(pointers.Length * IntPtr.Size);
            Marshal.Copy(pointers, 0, argv, pointers.Length);
            Check(MpvNative.MpvCommandRet(native.Handle, argv, out result));
            Assert.Equal(MpvFormat.String, result.Format);
            Assert.Equal(path, Marshal.PtrToStringUTF8(result.String));
        }
        finally
        {
            MpvNative.MpvFreeNodeContents(ref result);
            if (argv != IntPtr.Zero) Marshal.FreeCoTaskMem(argv);
            foreach (var pointer in pointers) Marshal.FreeCoTaskMem(pointer);
        }

        Check(MpvNative.MpvGetProperty(native.Handle, "pause", MpvFormat.Node, out var pause));
        try
        {
            Assert.Equal(MpvFormat.Flag, pause.Format);
            Assert.Equal(1, pause.Flag);
        }
        finally { MpvNative.MpvFreeNodeContents(ref pause); }
    }

    [Fact]
    public void BundledRuntimeUsesTheStandardRenderApiWithoutPrivateKoukeiExports()
    {
        using var native = new SilentNativeSession();
        foreach (var name in new[] { "mpv_render_context_create", "mpv_render_context_render", "mpv_render_context_free" })
            Assert.NotEqual(IntPtr.Zero, MpvNativeLibrary.GetExport(name));
        Assert.Throws<EntryPointNotFoundException>(() => MpvNativeLibrary.GetExport("mpv_koukei_runtime_api_version"));
        Assert.Throws<EntryPointNotFoundException>(() => MpvNativeLibrary.GetExport("mpv_koukei_acquire_display_swapchain"));
        var version = MpvNative.MpvGetPropertyStringPointer(native.Handle, "mpv-version");
        Assert.NotEqual(IntPtr.Zero, version);
        try { Assert.StartsWith("mpv v0.42.0", Marshal.PtrToStringUTF8(version)); }
        finally { MpvNative.MpvFree(version); }
    }

    [Fact]
    public async Task HighLevelClientAndKoukeiNativeSessionShareTheRuntimeWithoutSharingLifetime()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var native = new SilentNativeSession();
        await using var client = ManagedClient.Create(new()
        {
            LibraryPath = MpvNativeLibrary.LibraryPath,
            Options = SilentOptions()
        });
        await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator(token);
        await client.CommandAsync(["loadfile", Fixture("tagged-24.flac"), "replace"], token);
        var loaded = false;
        while (await events.MoveNextAsync())
        {
            if (events.Current is not ManagedEvent.FileLoaded) continue;
            loaded = true;
            break;
        }
        Assert.True(loaded, "The high-level client ended before loading the fixture.");
        var metadata = Assert.IsType<ManagedValue.Map>(client.GetProperty("metadata"));
        var title = Assert.IsType<ManagedValue.Text>(metadata.Items.Single(pair =>
            string.Equals(pair.Key, "title", StringComparison.OrdinalIgnoreCase)).Value);
        Assert.Equal("Koukei fixture title", title.Value);

        await client.DisposeAsync().AsTask().WaitAsync(token);
        Assert.Throws<ObjectDisposedException>(() => client.GetProperty("pause"));
        Assert.Equal("Koukei fixture title", title.Value); // Managed snapshot outlives its native session.

        // Disposing the high-level client's module reference must leave the app's
        // separately owned low-level handle and its configured API binding valid.
        Check(MpvNative.MpvSetPropertyString(native.Handle, "pause", "no"));
        Check(MpvNative.MpvGetProperty(native.Handle, "pause", MpvFormat.Node, out var pause));
        try
        {
            Assert.Equal(MpvFormat.Flag, pause.Format);
            Assert.Equal(0, pause.Flag);
        }
        finally { MpvNative.MpvFreeNodeContents(ref pause); }
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static Dictionary<string, string> SilentOptions() => new()
    {
        ["config"] = "no", ["load-scripts"] = "no", ["media-controls"] = "no",
        ["ao"] = "null", ["vo"] = "null", ["vid"] = "no", ["pause"] = "yes",
        ["idle"] = "yes", ["keep-open"] = "yes", ["terminal"] = "no"
    };

    private static void Check(MpvError error) => Assert.True(error >= 0, $"libmpv returned {error}.");

    private sealed class SilentNativeSession : IDisposable
    {
        public MpvHandle Handle { get; }

        public SilentNativeSession()
        {
            MpvRuntime.Validate();
            Handle = MpvNative.MpvCreate();
            Assert.NotEqual(IntPtr.Zero, Handle.Handle);
            try
            {
                foreach (var option in SilentOptions())
                    Check(MpvNative.MpvSetOptionString(Handle, option.Key, option.Value));
                Check(MpvNative.MpvInitialize(Handle));
            }
            catch
            {
                MpvNative.MpvTerminateDestroy(Handle);
                throw;
            }
        }

        public void Dispose() => MpvNative.MpvTerminateDestroy(Handle);
    }
}
