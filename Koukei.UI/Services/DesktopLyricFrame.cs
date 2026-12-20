using System;
using Koukei.Audio;
using Koukei.Application.Playback;

namespace Koukei.UI.Services;

// Resolve on the same calibrated, track-relative clock as the music page.
// Cache the split text so clock ticks between word boundaries allocate nothing.
internal sealed class DesktopLyricFrame
{
    private AudioLyricsDocument? _document;
    private int _index, _mode;
    public string Primary { get; private set; } = "";
    public string Secondary { get; private set; } = "";
    public LyricProgress Progress { get; private set; }
    public int SungLength => Progress.End;

    public bool Update(AudioLyricsDocument document, double position, int offset, double rate, PlayerOptions options)
    {
        var lines = document.Lines;
        if (!document.IsSynchronized || lines.Count == 0) return false;
        var active = AudioLyricsTimeline.ActiveLine(lines, position, offset, rate);
        var index = Math.Max(0, active);
        var mode = options.DesktopLyrics.Mode;
        if (!ReferenceEquals(document, _document) || index != _index || mode != _mode)
        {
            _document = document;
            _index = index;
            _mode = mode;
            var line = lines[index];
            Primary = line.Original;
            Secondary = mode switch
            {
                1 when index + 1 < lines.Count => lines[index + 1].Original,
                2 => (line.Translation.Length > 0 ? line.Translation : line.Romanization)
                    .ReplaceLineEndings("   "),
                _ => ""
            };
        }
        Progress = active >= 0 && options.HighlightLyricWords && options.DesktopLyrics.Color == "#FFFFFF"
            ? LyricReading.Progress(lines[index], position, offset, rate) : default;
        if (!options.SmoothLyricScrolling && Progress.End > 0)
            Progress = Progress with { Fraction = 1 };
        return true;
    }
}
