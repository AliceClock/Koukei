namespace Koukei.Audio;

/// <summary>Positive user offsets delay presentation; LRC's own offset has already been parsed.</summary>
public static class AudioLyricsTimeline
{
    public const double MinimumRate = 0.5;
    public const double MaximumRate = 2;
    public const int MinimumCalibrationSeconds = 5;

    public static int ActiveLine(IReadOnlyList<AudioLyricLine> lines, double position, int offsetMilliseconds, double rate = 1)
    {
        int left = 0, right = lines.Count - 1, active = -1;
        while (left <= right)
        {
            var middle = left + (right - left) / 2;
            if (lines[middle].Timestamp is not { } timestamp) return -1;
            if (PresentationTime(timestamp, offsetMilliseconds, rate) <= position) { active = middle; left = middle + 1; }
            else right = middle - 1;
        }
        return active;
    }

    public static double SeekPosition(TimeSpan timestamp, int offsetMilliseconds, double rate = 1) =>
        Math.Max(0, PresentationTime(timestamp, offsetMilliseconds, rate));

    // Compare in playback time so a seek to a line always highlights it at the exact boundary.
    private static double PresentationTime(TimeSpan timestamp, int offsetMilliseconds, double rate) =>
        timestamp.TotalSeconds * rate + offsetMilliseconds / 1000d;

    /// <summary>Fit the original lyric timestamps to two playback positions, independent of previous corrections.</summary>
    public static bool TryCalibrate(TimeSpan first, double firstPosition, TimeSpan second, double secondPosition,
        out int offsetMilliseconds, out double rate)
    {
        offsetMilliseconds = 0;
        rate = 1;
        if (first < TimeSpan.Zero || second <= first || (second - first).TotalSeconds < MinimumCalibrationSeconds ||
            !double.IsFinite(firstPosition) || !double.IsFinite(secondPosition) ||
            firstPosition < 0 || secondPosition <= firstPosition)
            return false;

        var scale = (secondPosition - firstPosition) / (second - first).TotalSeconds;
        if (scale is < MinimumRate or > MaximumRate) return false;
        var delay = Math.Round((firstPosition - first.TotalSeconds * scale) * 1000, MidpointRounding.AwayFromZero);
        if (delay is < -30000 or > 30000) return false;

        offsetMilliseconds = (int)delay;
        rate = scale;
        return true;
    }
}
