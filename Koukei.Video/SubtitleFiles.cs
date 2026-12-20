using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Koukei.Video;

public sealed record SubtitleEncodingPreview(int Selection, int Detected, string Sample, bool Uncertain)
{
    public static IReadOnlyList<int> Choices { get; } = Array.AsReadOnly(SubtitleText.Codes);
    public static bool Supports(string? path) => SubtitleText.Supports(path);
}

/// <summary>Decode local text sidecars only. Never feed a bitmap file through a text decoder.</summary>
internal static partial class SubtitleText
{
    internal static readonly int[] Codes = [65001, 1200, 1201, 54936, 950, 932, 1252];

    static SubtitleText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static bool Supports(string? path) =>
        Path.GetExtension(path)?.ToLowerInvariant() is ".srt" or ".vtt" or ".ass" or ".ssa";

    private static Encoding Strict(int code) =>
        Encoding.GetEncoding(code, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    internal static (string Text, int Code, bool Uncertain) Decode(byte[] bytes, int selected)
    {
        if (selected != 0 && !Codes.Contains(selected)) throw new ArgumentOutOfRangeException(nameof(selected));
        foreach (var code in Codes.Take(3))
        {
            var encoding = Strict(code);
            if (bytes.AsSpan().StartsWith(encoding.Preamble) && (selected == 0 || selected == code))
                return (encoding.GetString(bytes.AsSpan(encoding.Preamble.Length)), code, false);
        }
        if (selected != 0) return (Strict(selected).GetString(bytes), selected, false);
        // UTF-16 without a BOM still has a recurring NUL on the ASCII timestamp lines.
        var n = Math.Min(bytes.Length, 4096);
        int even = 0, odd = 0;
        for (int i = 0; i + 1 < n; i += 2)
        {
            if (bytes[i] == 0) even++;
            if (bytes[i + 1] == 0) odd++;
        }
        if (Math.Max(even, odd) > 5 && Math.Max(even, odd) > Math.Min(even, odd) * 3)
        {
            var code = odd > even ? 1200 : 1201;
            try { return (Strict(code).GetString(bytes), code, false); }
            catch (DecoderFallbackException) { }
        }
        try { return (Strict(65001).GetString(bytes), 65001, false); }
        catch (DecoderFallbackException) { }

        // Several legacy encodings can legally decode the same byte pairs. Rank
        // only valid candidates, and report ambiguity instead of saving a guess.
        var best = double.NegativeInfinity;
        var runner = best;
        var winner = 0;
        string result = "";
        foreach (var code in Codes.Skip(3))
        {
            try
            {
                var text = Strict(code).GetString(bytes);
                var score = Score(text, code);
                if (score > best)
                {
                    runner = best;
                    (best, winner, result) = (score, code, text);
                }
                else runner = Math.Max(runner, score);
            }
            catch (DecoderFallbackException) { }
        }
        if (winner == 0) throw new DecoderFallbackException();
        return (result, winner, best <= 0 || best - runner < 2);
    }

    private static double Score(string text, int code)
    {
        const string common = "的一是不了在有人我他这這个個们們来來到时時大地为為子中你说說她和也就那要下看好会會可没沒去出还還把过過上都能对對小多天而心然想吧起着著道只知吗嗎点點样樣现現再见見爱愛谢謝什么麼啊文字幕测试測試简簡繁体體汉漢语語龙龍世界明日今光景";
        double score = 0;
        int latinRun = 0;
        foreach (var c in text.AsSpan(0, Math.Min(65536, text.Length)))
        {
            if (c < 128) { latinRun = 0; continue; }
            if (char.IsControl(c) || c is >= '\uE000' and <= '\uF8FF' or '\uFFFD') score -= 10;
            else if (c is >= '\u3041' and <= '\u30FF') score += code == 932 ? 3 : 1;
            else if (c is >= '\uFF61' and <= '\uFF9F') score -= .6;
            else if (c is >= '\u4E00' and <= '\u9FFF') score += common.Contains(c) ? 3 : .5;
            else if ("，。！？、…「」".Contains(c)) score += 1;
            else if (code == 1252) score += ++latinRun == 1 ? 1 : -2;
            else score -= .5;
        }
        return score;
    }

    [GeneratedRegex(@"(?i)<font\b[^>]{0,1024}>|</font\s*>|\\1?c(?:&H[0-9a-f]*&?)?(?=[\\}])")]
    private static partial Regex ColorTags();

    [GeneratedRegex(@"(?i)\s+color\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)")]
    private static partial Regex FontColor();

    [GeneratedRegex(@"<[^>]{1,512}>|\{\\[^}]{1,512}\}")]
    private static partial Regex Formatting();

    internal static string Sample(string text, string path)
    {
        var ass = Path.GetExtension(path).ToLowerInvariant() is ".ass" or ".ssa";
        using var reader = new StringReader(text);
        var lines = new List<string>();
        while (lines.Count < 4 && reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (ass)
            {
                if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
                line = line.Split(',', 10).Last().Replace(@"\N", " ");
            }
            else if (line.Contains("-->") || int.TryParse(line, out _) || line.StartsWith("WEBVTT")) continue;
            line = Formatting().Replace(line, "").Trim();
            if (line.Length != 0) lines.Add(line[..Math.Min(180, line.Length)]);
        }
        return string.Join(Environment.NewLine, lines);
    }

    internal static string TintSrt(string text, string color)
    {
        var output = new StringBuilder();
        using var reader = new StringReader(text);
        var dialogue = false;
        var fonts = new Stack<bool>();
        string KeepFormatting(Match tag)
        {
            if (tag.Value[0] == '\\') return "";
            if (tag.Value[1] == '/') return fonts.TryPop(out var keep) && keep ? tag.Value : "";
            var clean = FontColor().Replace(tag.Value, "");
            var hasAttributes = clean.AsSpan(5, clean.Length - 6).Trim().Length > 0;
            fonts.Push(hasAttributes);
            return hasAttributes ? clean : "";
        }
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) { dialogue = false; fonts.Clear(); }
            if (line.Contains("-->"))
            {
                dialogue = true;
                output.AppendLine(line);
            }
            else if (dialogue)
                output.Append("<font color=\"").Append(color).Append("\">")
                    .Append(ColorTags().Replace(line, KeepFormatting)).AppendLine("</font>");
            else output.AppendLine(line);
        }
        return output.ToString();
    }
}

internal sealed class SubtitleFiles(string preferences, string cache)
{
    private sealed record Choice(long Bytes, long Modified, int Code, SubtitleTiming? Timing = null);
    internal sealed record Source(string Original, string Loaded, string? Tint);
    private readonly Dictionary<string, Source> _copies = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _prefix = $"sub-{Environment.ProcessId}-{Guid.NewGuid():N}-";

    internal void CleanStaleFiles()
    {
        if (!Directory.Exists(cache)) return;
        try
        {
            foreach (var path in Directory.EnumerateFiles(cache, "sub-*-*"))
            {
                var parts = Path.GetFileNameWithoutExtension(path).Split('-');
                if (parts.Length != 4 || !int.TryParse(parts[1], out var pid) ||
                    !Guid.TryParseExact(parts[2], "N", out _) || !Guid.TryParseExact(parts[3], "N", out _) ||
                    !SubtitleText.Supports(path)) continue;
                try { using var owner = System.Diagnostics.Process.GetProcessById(pid); }
                catch (ArgumentException) { Delete(path); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string Location(string path) => Path.Combine(preferences,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))) + ".json");

    private Choice? Remembered(FileInfo file)
    {
        try
        {
            var path = Location(file.FullName);
            if (!File.Exists(path)) return null;
            var saved = JsonSerializer.Deserialize<Choice>(File.ReadAllBytes(path));
            if (saved == null || file.Length != saved.Bytes || file.LastWriteTimeUtc.Ticks != saved.Modified ||
                saved.Code != 0 && !SubtitleText.Codes.Contains(saved.Code)) return null;
            return saved.Timing is { Valid: false } ? saved with { Timing = null } : saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    internal SubtitleTiming? TimingFor(string path) => Remembered(new FileInfo(path))?.Timing;

    internal void Save(FileInfo file, int? code, SubtitleTiming? timing = null)
    {
        var existing = Remembered(file);
        code ??= existing?.Code ?? 0;
        timing ??= existing?.Timing;
        if (timing == SubtitleTiming.Identity) timing = null;
        var path = Location(file.FullName);
        if (code == 0 && timing == null) { if (File.Exists(path)) File.Delete(path); return; }
        Directory.CreateDirectory(preferences);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(new Choice(file.Length, file.LastWriteTimeUtc.Ticks, code.Value, timing)));
        File.Move(tmp, path, true);
    }

    private static byte[] Read(FileInfo file)
    {
        if (!SubtitleText.Supports(file.FullName) || file.Length > 32 * 1024 * 1024)
            throw new InvalidDataException("Not a supported text subtitle.");
        return File.ReadAllBytes(file.FullName);
    }

    internal SubtitleEncodingPreview Preview(string path, int? choice)
    {
        var file = new FileInfo(path);
        var code = choice ?? Remembered(file)?.Code ?? 0;
        var decoded = SubtitleText.Decode(Read(file), code);
        return new(code, decoded.Code, SubtitleText.Sample(decoded.Text, path), decoded.Uncertain);
    }

    internal Source Resolve(string path) => _copies.TryGetValue(path, out var source) ? source : new(path, path, null);

    internal Source Prepare(string path, string? tint, int? choice = null, SubtitleTiming? timing = null)
    {
        var file = new FileInfo(path);
        if (!SubtitleText.Supports(path) || (file.Length > 32 * 1024 * 1024 && choice == null && tint == null && timing == null))
            return new(path, path, null);
        var saved = Remembered(file);
        var code = choice ?? saved?.Code ?? 0;
        timing ??= saved?.Timing;
        var decoded = SubtitleText.Decode(Read(file), code);
        if (decoded.Code == 65001 && tint == null && choice is null && timing == null) return new(path, path, null);
        var content = timing == null || timing == SubtitleTiming.Identity ? decoded.Text : timing.Transform(decoded.Text, file.Extension);
        if (tint != null) content = SubtitleText.TintSrt(content, tint);
        Directory.CreateDirectory(cache);
        var destination = Path.Combine(cache, _prefix + Guid.NewGuid().ToString("N") + file.Extension);
        try { File.WriteAllText(destination, content, new UTF8Encoding(false)); }
        catch { Delete(destination); throw; }
        return _copies[destination] = new(path, destination, tint);
    }

    internal void Release(string path)
    {
        if (_copies.Remove(path)) Delete(path);
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal void Clear()
    {
        foreach (var path in _copies.Keys) Delete(path);
        _copies.Clear();
    }
}
