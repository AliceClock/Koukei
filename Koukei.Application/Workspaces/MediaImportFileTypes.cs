using System;
using System.Collections.Generic;
using System.Linq;

namespace Koukei.Application.Workspaces;

/// <summary>Supported local media extensions for one-shot imports.</summary>
internal static class MediaImportFileTypes
{
    internal static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".3g2", ".3gp", ".asf", ".avi", ".divx", ".f4v", ".flv", ".m2ts",
        ".m4v", ".mkv", ".mov", ".mp4", ".mpeg", ".mpg", ".mts", ".ogv",
        ".rm", ".rmvb", ".ts", ".vob", ".webm", ".wmv"
    };

    internal static readonly IReadOnlySet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".aac", ".ac3", ".aif", ".aiff", ".alac", ".amr", ".ape", ".au",
        ".caf", ".dff", ".dsf", ".dts", ".eac3", ".flac", ".m4a", ".mka",
        ".mp3", ".mpc", ".oga", ".ogg", ".opus", ".ra", ".tak", ".tta",
        ".wav", ".weba", ".wma", ".wv"
    };

    internal static IReadOnlySet<string> All { get; } = AudioExtensions
        .Concat(VideoExtensions)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
