namespace Koukei.Application.Playback;

public static class PlaybackTime
{
    public static bool TryParse(string input, double duration, out double seconds)
    {
        seconds = 0;
        var fields = input.Trim().Replace('：', ':').Split(':');
        if (fields.Length > 3 || duration <= 0 || !double.IsFinite(duration)) return false;
        for (var i = 0; i < fields.Length; i++)
        {
            if (!uint.TryParse(fields[i], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var part) || i > 0 && part >= 60) return false;
            seconds = seconds * 60 + part;
        }
        return seconds <= duration;
    }
}
