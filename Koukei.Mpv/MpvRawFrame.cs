using System.Runtime.InteropServices;
using LibMpv.Managed.Interop;

namespace Koukei.Mpv;

// screenshot-raw owns the node and pixel buffer until the synchronous reader returns.
internal static class MpvRawFrame
{
    // vo=null copies encoded values into 8-bit RGB without an HDR transfer.
    // Only HDR sources need a render context to tone-map the screenshot.
    internal static bool NeedsToneMapping(MpvHandle handle)
    {
        var pointer = MpvNative.MpvGetPropertyStringPointer(handle, "video-params/gamma");
        if (pointer == 0) return false;
        try { return Marshal.PtrToStringUTF8(pointer) is "pq" or "hlg"; }
        finally { MpvNative.MpvFree(pointer); }
    }

    internal static byte[] CopyRows(nint data, int width, int height, int stride)
    {
        var rowBytes = checked(width * 4);
        var result = GC.AllocateUninitializedArray<byte>(checked(height * rowBytes));
        if (stride == rowBytes)
            Marshal.Copy(data, result, 0, result.Length);
        else
            for (var y = 0; y < height; ++y)
                Marshal.Copy(data + y * stride, result, y * rowBytes, rowBytes);
        return result;
    }

    internal static T Read<T>(MpvHandle handle, int maximumDimension, Func<nint, int, int, int, T> reader, bool subtitles = false, bool window = false)
    {
        var pointers = new IntPtr[4];
        var argv = IntPtr.Zero;
        var result = default(MpvNode);
        try
        {
            pointers[0] = Marshal.StringToCoTaskMemUTF8("screenshot-raw");
            pointers[1] = Marshal.StringToCoTaskMemUTF8(window ? "window" : subtitles ? "subtitles" : "video");
            pointers[2] = Marshal.StringToCoTaskMemUTF8("bgra");
            argv = Marshal.AllocCoTaskMem(pointers.Length * IntPtr.Size);
            Marshal.Copy(pointers, 0, argv, pointers.Length);
            var error = MpvNative.MpvCommandRet(handle, argv, out result);
            if (error != MpvError.Success) throw new InvalidDataException($"mpv screenshot failed: {error}");
            var width = MpvNodeReader.ReadMapValue(result, "w").Int64;
            var height = MpvNodeReader.ReadMapValue(result, "h").Int64;
            var stride = MpvNodeReader.ReadMapValue(result, "stride").Int64;
            var pixels = MpvNodeReader.ReadMapValue(result, "data");
            var maxBytes = checked((long)maximumDimension * (maximumDimension * 4L + 256));
            if (pixels.Format != MpvFormat.ByteArray || pixels.ByteArray == IntPtr.Zero ||
                width <= 0 || height <= 0 || width > maximumDimension || height > maximumDimension ||
                stride < int.MinValue || stride > int.MaxValue || Math.Abs(stride) < width * 4 ||
                Math.Abs(stride) > maxBytes / height)
                throw new InvalidDataException("mpv returned an invalid thumbnail buffer.");
            var bytes = Marshal.PtrToStructure<MpvByteArray>(pixels.ByteArray);
            if (bytes.Data == IntPtr.Zero || bytes.Size < (nuint)(Math.Abs(stride) * (height - 1) + width * 4) ||
                bytes.Size > (nuint)maxBytes)
                throw new InvalidDataException("mpv returned a truncated thumbnail buffer.");

            return reader(bytes.Data, (int)width, (int)height, (int)stride);
        }
        finally
        {
            if (result.Format != MpvFormat.None) MpvNative.MpvFreeNodeContents(ref result);
            if (argv != IntPtr.Zero) Marshal.FreeCoTaskMem(argv);
            foreach (var pointer in pointers) if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer);
        }
    }

}

internal static class MpvNodeReader
{
    internal static MpvNode ReadMapValue(MpvNode map, string key)
    {
        if (map.Format != MpvFormat.NodeMap || map.List == IntPtr.Zero) return default;
        var list = Marshal.PtrToStructure<MpvNodeList>(map.List);
        if (list.Num < 0 || list.Num > 32 || list.Keys == IntPtr.Zero || list.Value == IntPtr.Zero) return default;
        for (var index = 0; index < list.Num; index++)
        {
            var pointer = Marshal.ReadIntPtr(list.Keys, index * IntPtr.Size);
            if (Marshal.PtrToStringUTF8(pointer) == key)
                return Marshal.PtrToStructure<MpvNode>(list.Value + index * Marshal.SizeOf<MpvNode>());
        }
        return default;
    }
}
