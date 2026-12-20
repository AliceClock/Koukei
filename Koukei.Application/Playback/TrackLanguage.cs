using System.Text.RegularExpressions;
using Koukei.Video;

namespace Koukei.Application.Playback;

public enum SubtitleSource { Auto, External, Embedded }

public sealed record TrackSelectionOptions
{
    public string SecondAudio { get; init; } = "";
    public string ThirdAudio { get; init; } = "";
    public string SecondSubtitle { get; init; } = "";
    public string ThirdSubtitle { get; init; } = "";
    public SubtitleSource Source { get; init; }
    public bool PreferOriginal { get; init; } = true;
    public bool AvoidCommentary { get; init; } = true;
    public bool PreferBilingual { get; init; }
    public bool ForcedFallback { get; init; } = true;
    public bool ScanFolders { get; init; } = true;
    public bool RememberSeries { get; init; }

    internal TrackSelectionOptions Normalize() => this with
    {
        SecondAudio = TrackLanguage.Normalize(SecondAudio),
        ThirdAudio = TrackLanguage.Normalize(ThirdAudio),
        SecondSubtitle = TrackLanguage.Normalize(SecondSubtitle),
        ThirdSubtitle = TrackLanguage.Normalize(ThirdSubtitle),
        Source = Enum.IsDefined(Source) ? Source : SubtitleSource.Auto
    };
}

// Only descriptive hints are shared. Never open a sibling's attachment or reuse its stream index.
public sealed record TrackIdentity(string Language, string Label, bool External, bool Forced, bool Commentary,
    bool Original, bool Bilingual);

internal static partial class TrackLanguage
{
    [GeneratedRegex(@"(?<![a-z])(?:zh(?:[-_](?:hans|hant|cn|tw|sg|hk|mo))?|zho|chi|cmn|chs|cht|hans|hant|en[g]?|ja|jpn|ko|kor|fr|fre|fra|de|ger|deu|es|spa)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguageTag();

    internal static string Normalize(string? language)
    {
        var tag = language?.Trim().ToLowerInvariant().Replace('_', '-');
        return tag?.Split('-')[0] switch
        {
            "chs" or "hans" => "zh-Hans",
            "cht" or "hant" => "zh-Hant",
            "zh" or "zho" or "chi" or "cmn" when tag.Contains("hant") || tag.EndsWith("-tw") || tag.EndsWith("-hk") || tag.EndsWith("-mo") => "zh-Hant",
            "zh" or "zho" or "chi" or "cmn" when tag.Contains("hans") || tag.EndsWith("-cn") || tag.EndsWith("-sg") => "zh-Hans",
            "zh" or "zho" or "chi" or "cmn" => "zh",
            "en" or "eng" => "en", "ja" or "jpn" => "ja", "ko" or "kor" => "ko",
            "fr" or "fre" or "fra" => "fr", "de" or "ger" or "deu" => "de", "es" or "spa" => "es",
            _ => ""
        };
    }

    private static string Label(VideoTrackInfo track, string? media)
    {
        if (track.ExternalPath is not { Length: > 0 } path) return track.Title?.Trim().ToLowerInvariant() ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var movie = Path.GetFileNameWithoutExtension(media);
        if (!string.IsNullOrEmpty(movie) && stem.StartsWith(movie, StringComparison.OrdinalIgnoreCase))
            return stem[movie.Length..].TrimStart('.', '_', ' ').ToLowerInvariant();
        return string.Join('.', stem.Split('.').Skip(1)).ToLowerInvariant();
    }

    private static string[] Languages(string label, string? language)
    {
        var tags = LanguageTag().Matches(label).Select(m => Normalize(m.Value)).ToList();
        bool Has(params string[] terms) => terms.Any(label.Contains);
        if (Has("简体", "簡體", "简中", "简英", "英简", "simplified")) tags.Insert(0, "zh-Hans");
        if (Has("繁体", "繁體", "繁中", "繁英", "英繁", "traditional")) tags.Insert(0, "zh-Hant");
        if (Has("中文", "中英", "英中", "中日", "日中", "chinese", "国语", "普通话")) tags.Add("zh");
        if (Has("英文", "英语", "中英", "英中", "简英", "繁英", "英简", "英繁", "english")) tags.Add("en");
        if (Has("日语", "日語", "日本語", "中日", "日中", "japanese")) tags.Add("ja");
        var primary = Normalize(language);
        if (primary != "") tags.Insert(0, primary);
        if (tags.Contains("zh-Hans") || tags.Contains("zh-Hant")) tags.RemoveAll(tag => tag == "zh");
        return tags.Distinct().ToArray();
    }

    private sealed record Candidate(VideoTrackInfo Track, TrackIdentity Identity, string[] Tags);

    private static Candidate Describe(VideoTrackInfo track, string? media)
    {
        var label = Label(track, media);
        bool Has(params string[] terms) => terms.Any(label.Contains);
        var tags = Languages(label, track.Language);
        var id = new TrackIdentity(tags.FirstOrDefault() ?? "", label, !string.IsNullOrEmpty(track.ExternalPath),
            track.IsForced || Has("forced", "强制", "強制"),
            track.IsCommentary || Has("commentary", "评论", "評論", "解说", "解說", "コメンタリー"),
            track.IsOriginal || Has("original", "原声", "原聲", "原音", "原版"),
            Has("双语", "雙語", "bilingual", "dual language") ||
                tags.Select(t => t.Split('-')[0]).Distinct().Count() > 1);
        return new(track, id, tags);
    }

    internal static TrackIdentity Identity(VideoTrackInfo track, string file) => Describe(track, file).Identity;

    private static int Rank(Candidate track, string[] languages)
    {
        for (var i = 0; i < languages.Length; i++)
            if (track.Tags.Contains(languages[i]) || languages[i] == "zh" && track.Tags.Any(t => t.StartsWith("zh")))
                return i;
        return track.Tags.Contains("zh") && languages.Any(l => l.StartsWith("zh-")) ? languages.Length : int.MaxValue;
    }

    internal static VideoTrackInfo? Find(IEnumerable<VideoTrackInfo> tracks, VideoTrackType type, string language) =>
        tracks.Where(t => t.Type == type).FirstOrDefault(t => Rank(Describe(t, null), [language]) != int.MaxValue);

    internal static VideoTrackInfo? Select(IEnumerable<VideoTrackInfo> tracks, VideoTrackType type,
        PlayerOptions options, string file, TrackIdentity? remembered = null, bool matchOnly = false)
    {
        var rules = options.TrackSelection;
        var audio = type == VideoTrackType.Audio;
        var candidates = tracks.Where(t => t.Type == type).Select(t => Describe(t, file)).ToArray();
        if (remembered is { Label.Length: > 0 } or { Language.Length: > 0 })
        {
            var matches = candidates.Where(c => c.Identity.Commentary == remembered.Commentary &&
                    c.Identity.Forced == remembered.Forced && c.Identity.External == remembered.External &&
                    (c.Identity == remembered || remembered.Language != "" && c.Tags.Contains(remembered.Language)))
                .GroupBy(c => (Exact: c.Identity == remembered, Bilingual: c.Identity.Bilingual == remembered.Bilingual,
                    Original: c.Identity.Original == remembered.Original))
                .MaxBy(group => group.Key);
            // If a label disappeared, two tracks of the same language can be
            // indistinguishable. Let the ordinary preferences break the tie.
            if (matches != null && matches.Count() == 1) return matches.First().Track;
        }
        if (matchOnly) return null;
        string[] requested = audio ? [options.AudioLanguage, rules.SecondAudio, rules.ThirdAudio]
            : options.SubtitleMode == 1 ? [options.SubtitleLanguage, rules.SecondSubtitle, rules.ThirdSubtitle] : [];
        var languages = requested.Select(Normalize).TakeWhile(t => t.Length > 0).Distinct().ToArray();
        if (audio)
        {
            if (rules.AvoidCommentary && candidates.Any(c => !c.Identity.Commentary))
                candidates = candidates.Where(c => !c.Identity.Commentary).ToArray();
            return candidates.OrderBy(c => Rank(c, languages))
                .ThenByDescending(c => rules.PreferOriginal && c.Identity.Original)
                .ThenByDescending(c => c.Track.IsSelected).ThenByDescending(c => c.Track.IsDefault)
                .FirstOrDefault()?.Track;
        }

        var pool = candidates.Where(c => !c.Identity.Forced || rules.ForcedFallback).ToArray();
        if (languages.Length > 0 && pool.Any(c => Rank(c, languages) < int.MaxValue))
            pool = pool.Where(c => Rank(c, languages) < int.MaxValue).ToArray();
        else if (rules.Source == SubtitleSource.Auto && !rules.PreferBilingual &&
            !pool.Any(c => c.Identity.External || c.Track.IsSelected) && pool.Any(c => !c.Identity.Forced))
            return null;
        return pool.OrderBy(c => c.Identity.Forced)
            .ThenBy(c => Rank(c, languages))
            .ThenByDescending(c => rules.Source != SubtitleSource.Auto &&
                c.Identity.External == (rules.Source == SubtitleSource.External))
            .ThenByDescending(c => rules.PreferBilingual && c.Identity.Bilingual)
            .ThenByDescending(c => c.Track.IsSelected && !c.Track.IsSecondary)
            .ThenByDescending(c => c.Track.IsDefault).FirstOrDefault()?.Track;
    }
}
