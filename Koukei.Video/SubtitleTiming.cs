using System.Globalization;
using System.Text.RegularExpressions;

namespace Koukei.Video;

internal sealed partial record SubtitleTiming(double FirstCue, double FirstVideo, double LastCue, double LastVideo)
{
    internal static readonly SubtitleTiming Identity = new(0, 0, 1, 1);
    private double Rate => (LastVideo - FirstVideo) / (LastCue - FirstCue);
    internal bool Valid => FirstCue >= 0 && FirstVideo >= 0 && LastCue > FirstCue && LastVideo > FirstVideo
        && Rate is >= .5 and <= 2;

    // Only rewrite event timestamps. Keep positioning, styles, cue text and line endings intact.
    [GeneratedRegex(@"(?m)^(?<lead>[ \t]*)(?<a>(?:\d{1,6}:)?\d{2}:\d{2}[.,]\d{1,3})(?<sep>[ \t]*-->[ \t]*)(?<b>(?:\d{1,6}:)?\d{2}:\d{2}[.,]\d{1,3})")]
    private static partial Regex TextCues();

    [GeneratedRegex(@"(?im)^(?<lead>[ \t]*(?:Dialogue|Comment):[^,\r\n]*,[ \t]*)(?<a>\d{1,6}:\d{2}:\d{2}\.\d{1,2})(?<sep>[ \t]*,[ \t]*)(?<b>\d{1,6}:\d{2}:\d{2}\.\d{1,2})")]
    private static partial Regex AssEvents();

    internal string Transform(string text, string extension)
    {
        if (!Valid) throw new InvalidDataException("Invalid subtitle timing.");
        bool ass = extension.ToLowerInvariant() is ".ass" or ".ssa";
        int units = ass ? 100 : 1000;
        long Map(string timestamp)
        {
            var fields = timestamp.Replace(',', '.').Split(':');
            double seconds = 0;
            foreach (var field in fields)
                seconds = seconds * 60 + double.Parse(field, CultureInfo.InvariantCulture);
            return (long)Math.Round(Math.Max(0, FirstVideo + (seconds - FirstCue) * Rate) * units,
                MidpointRounding.AwayFromZero);
        }
        string Format(long ticks, string original)
        {
            var s = ticks / units;
            return ass
                ? FormattableString.Invariant($"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}.{ticks % units:00}")
                : FormattableString.Invariant($"{s / 3600:00}:{s / 60 % 60:00}:{s % 60:00}{(original.Contains(',') ? ',' : '.')}{ticks % units:000}");
        }
        var found = false;
        var output = (ass ? AssEvents() : TextCues()).Replace(text, match =>
        {
            found = true;
            var a = match.Groups["a"].Value;
            var b = match.Groups["b"].Value;
            return match.Groups["lead"].Value + Format(Map(a), a) + match.Groups["sep"].Value + Format(Map(b), b);
        });
        return found ? output : throw new InvalidDataException("No subtitle timestamps found.");
    }
}
