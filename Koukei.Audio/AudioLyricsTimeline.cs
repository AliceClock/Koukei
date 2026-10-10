namespace Koukei.Audio;

/// <summary>Positive user offsets delay presentation; LRC's own offset has already been parsed.</summary>
public static class AudioLyricsTimeline
{
    public static int ActiveLine(IReadOnlyList<AudioLyricLine> lines, double position, int offsetMilliseconds)
    {
        var time = position - offsetMilliseconds / 1000d;
        int left = 0, right = lines.Count - 1, active = -1;
        while (left <= right)
        {
            var middle = left + (right - left) / 2;
            if (lines[middle].Timestamp is not { } timestamp) return -1;
            if (timestamp.TotalSeconds <= time) { active = middle; left = middle + 1; }
            else right = middle - 1;
        }
        return active;
    }
    public static double SeekPosition(TimeSpan timestamp, int offsetMilliseconds) =>
        Math.Max(0, timestamp.TotalSeconds + offsetMilliseconds / 1000d);
}
