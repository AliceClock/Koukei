using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Koukei.Mpv.Interop;
using LibMpv.Managed.Interop;

namespace Koukei.Mpv;

public sealed record MpvPlaybackEvent(Guid SessionId, MpvEventId Id,
    string? Property = null, string? Value = null,
    MpvEndFileReason? EndReason = null, MpvError Error = MpvError.Success);

/// <summary>One native handle and event loop. Identities never change while callbacks are outstanding.</summary>
public sealed class MpvPlaybackSession : IMpvPlaybackSession
{
    private readonly object _nativeGate = new();
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<MpvError>> _commands = new();
    private readonly ConcurrentDictionary<string, string> _properties = new();
    private readonly string[] _observedProperties;
    private readonly MpvDiagnostics _diagnostics = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly MpvHandle _handle;
    private DsdStreamProtocol? _dsd;
    private readonly Task _eventLoop;
    private long _nextCommand;
    private bool _closing;
    private Task? _closeTask;
    public Guid SessionId { get; }
    public event EventHandler<MpvPlaybackEvent>? EventReceived;

    public MpvPlaybackSession(Guid sessionId, IReadOnlyDictionary<string, string> options,
        IEnumerable<string> observedProperties)
    {
        if (sessionId == Guid.Empty) throw new ArgumentException("A session identity is required.", nameof(sessionId));
        SessionId = sessionId;
        _observedProperties = observedProperties.ToArray();
        MpvNativeLibraryResolver.EnsureRegistered();
        MpvNativeLibraryResolver.ValidateRuntime();
        _handle = MpvNative.MpvCreate();
        if (_handle.Handle == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed.");
        try
        {
            foreach (var option in options) Check(MpvNative.MpvSetOptionString(_handle, option.Key, option.Value));
            Check(MpvNative.MpvInitialize(_handle));
            // Native failure text can include complete signed URLs.
            if (!options.TryGetValue("msg-level", out var messages) || messages != "all=no")
                Check(MpvNative.MpvRequestLogMessages(_handle, "warn"));
            ulong observation = 0;
            foreach (var property in _observedProperties)
                Check(MpvNative.MpvObserveProperty(_handle, ++observation, property, MpvFormat.String));
            _eventLoop = Task.Factory.StartNew(RunEvents, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch { MpvNative.MpvTerminateDestroy(_handle); _lifetime.Dispose(); throw; }
    }

    public string? Read(string property) => _properties.TryGetValue(property, out var value) ? value : null;

    internal void Register(DsdAlbum album)
    {
        lock (_nativeGate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            (_dsd ??= new DsdStreamProtocol(_handle)).Add(album);
        }
    }

    public async Task CommandAsync(CancellationToken cancellationToken = default, params string[] arguments)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = (ulong)Interlocked.Increment(ref _nextCommand);
        var reply = new TaskCompletionSource<MpvError>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_nativeGate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            cancellationToken.ThrowIfCancellationRequested();
            _commands[id] = reply;
            var error = MpvCommandInvoker.InvokeAsynchronous(_handle, id, arguments);
            if (error < 0) { _commands.TryRemove(id, out _); Check(error); }
        }
        try { Check(await reply.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false)); }
        finally
        {
            if (_commands.TryRemove(id, out _))
                lock (_nativeGate)
                    if (!_closing) MpvNative.MpvAbortAsyncCommand(_handle, id);
        }
    }

    internal void AdjustBuffer(NetworkStatus network, double position)
    {
        lock (_nativeGate)
            if (!_closing) network.AdjustBuffer(_handle, position);
    }

    internal void RefreshProperties(ReadOnlySpan<string> names)
    {
        lock (_nativeGate)
        {
            if (_closing) return;
            foreach (var name in names)
            {
                var pointer = MpvNative.MpvGetPropertyStringPointer(_handle, name);
                if (pointer == IntPtr.Zero) _properties.TryRemove(name, out _);
                else try { _properties[name] = Marshal.PtrToStringUTF8(pointer) ?? ""; }
                    finally { MpvNative.MpvFree(pointer); }
            }
        }
    }

    private void RunEvents()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                var pointer = MpvNative.MpvWaitEvent(_handle, 0.25);
                if (pointer == IntPtr.Zero) continue;
                var native = Marshal.PtrToStructure<MpvEvent>(pointer);
                if (native.EventId == MpvEventId.None) continue;
                if (native.EventId == MpvEventId.LogMessage) { _diagnostics.Record(native.Data); continue; }
                if (native.EventId == MpvEventId.QueueOverflow)
                {
                    RefreshProperties(_observedProperties);
                    foreach (var completion in _commands.Values) completion.TrySetException(new MpvException("The native event queue overflowed; command outcome is unknown."));
                    _commands.Clear();
                }
                if (native.EventId == MpvEventId.CommandReply &&
                    _commands.TryRemove(native.ReplyUserdata, out var reply)) reply.TrySetResult(native.Error);
                MpvPlaybackEvent value;
                if (native.EventId == MpvEventId.PropertyChange && native.Data != IntPtr.Zero)
                {
                    var property = Marshal.PtrToStructure<MpvEventProperty>(native.Data);
                    var text = property.Format == MpvFormat.String && property.Data != IntPtr.Zero
                        ? Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(property.Data)) : null;
                    if (text is null) _properties.TryRemove(property.Name, out _);
                    else _properties[property.Name] = text;
                    value = new(SessionId, native.EventId, property.Name, text, Error: native.Error);
                }
                else if (native.EventId == MpvEventId.EndFile && native.Data != IntPtr.Zero)
                {
                    var ended = Marshal.PtrToStructure<MpvEventEndFile>(native.Data);
                    value = new(SessionId, native.EventId, EndReason: ended.Reason, Error: ended.Error);
                }
                else value = new(SessionId, native.EventId, Error: native.Error);
                if (!_lifetime.IsCancellationRequested && EventReceived is { } listeners)
                    foreach (EventHandler<MpvPlaybackEvent> listener in listeners.GetInvocationList())
                        try { listener(this, value); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                if (native.EventId == MpvEventId.Shutdown) break;
            }
        }
        catch (Exception ex) when (!_lifetime.IsCancellationRequested)
        {
            System.Diagnostics.Trace.TraceError("libmpv event loop failed: {0}", ex);
            if (EventReceived is { } listeners)
                foreach (EventHandler<MpvPlaybackEvent> listener in listeners.GetInvocationList())
                    try { listener(this, new(SessionId, MpvEventId.EndFile, EndReason: MpvEndFileReason.Error, Error: MpvError.Generic)); }
                    catch (Exception error) { System.Diagnostics.Trace.TraceError("Native failure notification failed: {0}", error); }
        }
        finally
        {
            foreach (var reply in _commands.Values) reply.TrySetException(new ObjectDisposedException(nameof(MpvPlaybackSession)));
            _commands.Clear();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_nativeGate) return new(_closeTask ??= CloseCoreAsync());
    }
    private async Task CloseCoreAsync()
    {
        _closing = true;
        _lifetime.Cancel();
        MpvNative.MpvWakeup(_handle);
        try { await _eventLoop.ConfigureAwait(false); }
        finally
        {
            await Task.Run(() => MpvNative.MpvTerminateDestroy(_handle)).ConfigureAwait(false);
            _dsd?.Dispose();
            _lifetime.Dispose();
        }
    }
    private static void Check(MpvError error)
    {
        if (error < 0) throw new InvalidOperationException($"libmpv failed: {error} ({(int)error}).");
    }
}
