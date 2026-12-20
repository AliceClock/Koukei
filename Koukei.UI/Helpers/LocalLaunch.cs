using System;
using System.Collections.Generic;
using System.Globalization;
using Koukei.Mpv;
using System.IO;
using System.Runtime.InteropServices;

namespace Koukei.UI.Helpers;

internal static class LocalLaunch
{
    internal sealed record StreamLaunch(NetworkMedia Source, bool Append, Guid? Entry, bool Replace);

    internal static StreamLaunch? ParseNetwork(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments) ||
            !(arguments.Contains("http://", StringComparison.OrdinalIgnoreCase) ||
              arguments.Contains("https://", StringComparison.OrdinalIgnoreCase))) return null;
        var argv = CommandLineToArgvW("player " + arguments, out var count);
        if (argv == 0) return null;
        try
        {
            string? url = null, title = null, subtitle = null;
            string agent = "", referer = "";
            List<string> fields = [];
            bool append = false, replace = false;
            Guid? entry = null;
            TimeSpan? start = null;
            string At(int index) => index < count ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, index * IntPtr.Size)) ?? "" :
                throw new FormatException();
            for (var i = 1; i < count; i++)
            {
                var value = At(i);
                if (i == 1 && (value.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("Koukei.exe", StringComparison.OrdinalIgnoreCase))) continue;
                switch (value.ToLowerInvariant())
                {
                    case "--enqueue": append = true; break;
                    case "--title": title = At(++i); break;
                    case "--subtitle": subtitle = At(++i); break;
                    case "--user-agent": agent = At(++i); break;
                    case "--referer": referer = At(++i); break;
                    case "--header": fields.Add(At(++i)); break;
                    case "--start":
                        if (!double.TryParse(At(++i), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
                            || !double.IsFinite(seconds) || seconds > 31536000) throw new FormatException();
                        start = TimeSpan.FromSeconds(seconds);
                        break;
                    case "--entry-id":
                    case "--replace-url":
                        if (entry != null || !Guid.TryParse(At(++i), out var id) || id == Guid.Empty) throw new FormatException();
                        entry = id;
                        replace = value.Equals("--replace-url", StringComparison.OrdinalIgnoreCase);
                        break;
                    default:
                        if (url != null || !NetworkMedia.TryAddress(value, out _)) throw new FormatException();
                        url = value;
                        break;
                }
            }
            if (url == null || replace && (append || start != null)) throw new FormatException();
            return new(new NetworkMedia(url, agent, referer, string.Join('\n', fields), title: title, subtitle: subtitle)
                { Start = start }, append, entry, replace);
        }
        finally { LocalFree(argv); }
    }

    // The Windows App SDK can include the executable in an unpackaged launch.
    internal static (string[] Paths, bool Append) Parse(string arguments)
    {
        var result = new List<string>();
        var append = false;
        if (string.IsNullOrWhiteSpace(arguments)) return ([], false);
        var argv = CommandLineToArgvW("player " + arguments, out var count);
        if (argv == 0) return ([], false);
        try
        {
            for (int i = 1; i < count; i++)
            {
                var value = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (i == 1 && (string.Equals(value, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("Koukei.exe", StringComparison.OrdinalIgnoreCase))) continue;
                if (result.Count == 0 && value.Equals("--enqueue", StringComparison.OrdinalIgnoreCase))
                {
                    append = true;
                    continue;
                }
                if (value.StartsWith('-') || value.StartsWith('/') && !Path.IsPathFullyQualified(value)) return ([], false);
                if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && !uri.IsFile) return ([], false);
                result.Add(Path.GetFullPath(value));
            }
            return (result.ToArray(), append);
        }
        finally { LocalFree(argv); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CommandLineToArgvW(string arguments, out int count);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint value);
}
