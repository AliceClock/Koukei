namespace Koukei.Audio;

// Start and End are UTF-16 boundaries in the original text. Fraction describes
// the current span only, so a long word can light up without splitting glyphs.
internal readonly record struct LyricProgress(int Start, int End, double Fraction);

// All reading features use the same calibrated, track-relative playback clock as line seeking.
internal static class LyricReading
{
    internal static LyricProgress Progress(AudioLyricLine line, double position, int offset, double rate)
    {
        var words = line.Words;
        int left = 0, right = words.Count;
        while (left < right)
        {
            var mid = (left + right) / 2;
            if (AudioLyricsTimeline.SeekPosition(words[mid].Timestamp, offset, rate) <= position) left = mid + 1;
            else right = mid;
        }
        if (left == 0) return default;
        var word = words[left - 1];
        var next = left < words.Count ? words[left].Timestamp : line.WordsEnd;
        var fraction = 1d;
        if (next is { } timestamp)
        {
            var start = AudioLyricsTimeline.SeekPosition(word.Timestamp, offset, rate);
            var end = AudioLyricsTimeline.SeekPosition(timestamp, offset, rate);
            if (end > start) fraction = Math.Clamp((position - start) / (end - start), 0, 1);
        }
        return new(word.Start, word.Start + word.Length, fraction);
    }

    internal static int SungLength(AudioLyricLine line, double position, int offset, double rate) =>
        Progress(line, position, offset, rate).End;

    internal static int Countdown(IReadOnlyList<AudioLyricLine> lines, int index, double position, int offset, double rate)
    {
        // Only count known gaps. A long line without a word-end marker may still be sung.
        if (index + 1 >= lines.Count || lines[index + 1].Timestamp is not { } next || lines[index + 1].Text == "♪")
            return 0;
        var start = 0d;
        if (index >= 0)
        {
            var line = lines[index];
            if ((line.Text == "♪" ? line.Timestamp : line.WordsEnd) is not { } end) return 0;
            start = AudioLyricsTimeline.SeekPosition(end, offset, rate);
        }
        var target = AudioLyricsTimeline.SeekPosition(next, offset, rate);
        var left = target - position;
        return target - start >= 3 && position >= start && left is > 0 and <= 5 ? (int)Math.Ceiling(left) : 0;
    }

    internal static (double Start, double End)? Range(IReadOnlyList<AudioLyricLine> lines, int index, double duration,
        int offset, double rate)
    {
        if (index < 0 || index >= lines.Count || lines[index].Timestamp is not { } timestamp ||
            !double.IsFinite(duration) || duration <= 0 || lines[index].Text == "♪") return null;
        var start = AudioLyricsTimeline.SeekPosition(timestamp, offset, rate);
        var end = duration;
        if (index + 1 < lines.Count && lines[index + 1].Timestamp is { } next)
            end = Math.Min(end, AudioLyricsTimeline.SeekPosition(next, offset, rate));
        if (lines[index].WordsEnd is { } last && last > timestamp)
            end = Math.Min(end, AudioLyricsTimeline.SeekPosition(last, offset, rate));
        return end - start >= .1 ? (start, end) : null;
    }

    internal static int[] Find(IReadOnlyList<AudioLyricLine> lines, string query)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        var matches = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                line.Romanization.Contains(query, StringComparison.OrdinalIgnoreCase)) matches.Add(i);
        }
        return matches.ToArray();
    }
}
