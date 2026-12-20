using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using LibMpv.Managed.Interop;

namespace Koukei.Mpv.Interop;

// Standard libmpv stream_cb.h read-only protocol, scoped to one player.
// URIs identify trusted timeline snapshots and never supply file paths.
internal sealed unsafe class DsdStreamProtocol : IDisposable
{
    private readonly Dictionary<string, WeakReference<DsdAlbum>> _albums = [];
    private GCHandle _registration;

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamInfo
    {
        public nint Cookie;
        public delegate* unmanaged[Cdecl]<nint, byte*, ulong, long> Read;
        public delegate* unmanaged[Cdecl]<nint, long, long> Seek;
        public delegate* unmanaged[Cdecl]<nint, long> Size;
        public delegate* unmanaged[Cdecl]<nint, void> Close;
        public nint Cancel;
    }

    public DsdStreamProtocol(MpvHandle handle)
    {
        var register = (delegate* unmanaged[Cdecl]<nint, byte*, nint,
            delegate* unmanaged[Cdecl]<nint, byte*, StreamInfo*, int>, int>)
            MpvNativeLibrary.GetExport("mpv_stream_cb_add_ro");
        _registration = GCHandle.Alloc(this);
        fixed (byte* protocol = "koukei-dsd\0"u8)
        {
            int result = register(handle.Handle, protocol, GCHandle.ToIntPtr(_registration), &Open);
            if (result < 0)
            {
                _registration.Free();
                throw new InvalidOperationException($"mpv_stream_cb_add_ro: {result}");
            }
        }
    }

    public void Add(DsdAlbum album)
    {
        lock (_albums)
        {
            foreach (var key in _albums.Keys.Where(k => !_albums[k].TryGetTarget(out _)).ToArray())
                _albums.Remove(key);
            _albums[album.Uri] = new(album);
        }
    }

    // Called only after mpv_terminate_destroy has joined the stream threads.
    public void Dispose() => _registration.Free();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Open(nint user, byte* uri, StreamInfo* info)
    {
        try
        {
            var protocol = (DsdStreamProtocol)GCHandle.FromIntPtr(user).Target!;
            var key = Marshal.PtrToStringUTF8((nint)uri)!;
            lock (protocol._albums)
            {
                if (!protocol._albums.TryGetValue(key, out var entry) || !entry.TryGetTarget(out var album))
                    return (int)MpvError.LoadingFailed;
                var cookie = GCHandle.Alloc(album.OpenReader());
                *info = new StreamInfo { Cookie = GCHandle.ToIntPtr(cookie), Read = &Read, Seek = &Seek, Size = &Size, Close = &Close };
                return 0;
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            return (int)MpvError.LoadingFailed;
        }
    }

    private static DsdAlbum.IReader Reader(nint cookie) => (DsdAlbum.IReader)GCHandle.FromIntPtr(cookie).Target!;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long Read(nint cookie, byte* data, ulong size)
    {
        try { return Reader(cookie).Read(new Span<byte>(data, (int)Math.Min(size, 1024 * 1024UL))); }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long Seek(nint cookie, long position) => Reader(cookie).Seek(position);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long Size(nint cookie) => Reader(cookie).Length;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Close(nint cookie)
    {
        try { Reader(cookie).Dispose(); }
        catch (IOException error) { System.Diagnostics.Debug.WriteLine(error); }
        finally { GCHandle.FromIntPtr(cookie).Free(); }
    }
}
