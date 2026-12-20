namespace Koukei.Application.Playback;

public static class PlaybackTime
{
    public static bool TryParse(string input, double duration, out double seconds)
    {
        seconds = 0;
        var fields = input.Trim().Replace('：', ':').Split(':');
        if (fields.Length > 3 || duration <= 0 || !double.IsFinite(duration)) return false;
        var fraction = 0;
        int dot = fields[^1].IndexOf('.');
        if (dot >= 0)
        {
            var digits = fields[^1].AsSpan(dot + 1);
            if (digits.Length is < 1 or > 3 ||
                !int.TryParse(digits, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out fraction)) return false;
            fraction *= digits.Length switch { 1 => 100, 2 => 10, _ => 1 };
            fields[^1] = fields[^1][..dot];
        }
        for (var i = 0; i < fields.Length; i++)
        {
            if (!uint.TryParse(fields[i], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var part) || i > 0 && part >= 60) return false;
            seconds = seconds * 60 + part;
        }
        seconds += fraction / 1000d;
        return seconds <= duration;
    }

    public static bool TryParseRange(string start, string end, double duration, out double a, out double b)
    {
        b = 0;
        return TryParse(start, duration, out a) && TryParse(end, duration, out b) && a < b;
    }
}
