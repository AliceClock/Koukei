namespace Koukei.Application.Models;

public static class PrimaryMediaCategories
{
    public const string FilmTv = "film_tv", Sports = "sports", Performances = "performances",
        Music = "music", RadioPodcasts = "radio_podcasts", VoiceSound = "voice_sound", Learning = "learning", General = "general";
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[]
        { FilmTv, Sports, Performances, Music, RadioPodcasts, VoiceSound, Learning, General });
}

public sealed record PrimaryCategoryAssignment(Guid ItemId, string? PrimaryCategory, string? ContentForm = null, bool ChangeContentForm = false,
    bool IncludeDescendants = false);

/// <summary>One library tab; <see cref="ContentForms"/> is empty for a category's "other" tab.</summary>
public sealed record MediaCategoryTab(string Category, string Key, IReadOnlyList<string> ContentForms)
{
    public bool IsOther => Key == MediaCategoryTabs.Other;
}

/// <summary>
/// The single source for each category's library tabs. Every category ends with an "other" tab
/// holding items without a content form or with one no tab lists (including legacy forms).
/// </summary>
public static class MediaCategoryTabs
{
    public const string Other = "other";

    private static readonly IReadOnlyDictionary<string, string[]> Forms = new Dictionary<string, string[]>
    {
        [PrimaryMediaCategories.FilmTv] = ["movie", "episode", "program"],
        [PrimaryMediaCategories.Sports] = ["sports_event", "sports_highlights"],
        [PrimaryMediaCategories.Performances] = ["theatre", "dance", "gala"],
        [PrimaryMediaCategories.Music] = ["music_track", "music_video", "music_performance"],
        [PrimaryMediaCategories.RadioPodcasts] = ["podcast_episode", "radio_episode"],
        [PrimaryMediaCategories.VoiceSound] = ["audiobook", "audio_drama", "voice_work", "soundscape"],
        [PrimaryMediaCategories.Learning] = ["course", "lecture", "tutorial"],
        [PrimaryMediaCategories.General] = ["vlog", "review", "gameplay", "personal_record"]
    };

    /// <summary>The content forms offered for a category, in tab order.</summary>
    public static IReadOnlyList<string> ContentForms(string category) =>
        Forms.TryGetValue(category, out var forms) ? forms : throw new ArgumentException("Unknown primary category.", nameof(category));

    public static IReadOnlyList<MediaCategoryTab> For(string category) =>
        ContentForms(category).Select(form => new MediaCategoryTab(category, form, [form]))
            .Append(new MediaCategoryTab(category, Other, [])).ToArray();

    /// <summary>The tab a key names; unknown keys, including legacy forms, fall back to the first tab.</summary>
    public static MediaCategoryTab Resolve(string category, string? key)
    {
        var tabs = For(category);
        return tabs.FirstOrDefault(tab => tab.Key == key) ?? tabs[0];
    }

    /// <summary>The tab an item with this content form appears under.</summary>
    public static MediaCategoryTab TabFor(string category, string? contentForm) =>
        For(category).FirstOrDefault(tab => contentForm is not null && tab.ContentForms.Contains(contentForm)) ?? For(category)[^1];
}
