using Koukei.Data.Entities.Video.TV;

namespace Koukei.Data;

internal static class EpisodeNumberingRules
{
    internal static void Validate(TvEpisode episode)
    {
        if (episode.IndexNumber < 0 || episode.ParentIndexNumber < 0 ||
            episode.AirsBeforeSeasonNumber < 0 || episode.AirsBeforeEpisodeNumber < 0 ||
            episode.AirsAfterSeasonNumber < 0 || episode.AirsAfterEpisodeNumber < 0)
            throw new ArgumentOutOfRangeException(nameof(episode), "Episode numbers cannot be negative.");
        if (episode.EpisodeNumberText is { } text && (string.IsNullOrWhiteSpace(text) || text.Length > 64 || text != text.Trim()))
            throw new ArgumentException("Episode number text must contain 1 to 64 trimmed characters.");
        if (episode.EpisodeType is not (null or "regular" or "special" or "ova" or "oad" or "recap" or "extra"))
            throw new ArgumentException("Unknown episode type.");
        if (episode.AirsBeforeEpisodeNumber is not null && episode.AirsBeforeSeasonNumber is null ||
            episode.AirsAfterEpisodeNumber is not null && episode.AirsAfterSeasonNumber is null ||
            episode.AirsBeforeSeasonNumber is not null && episode.AirsAfterSeasonNumber is not null)
            throw new ArgumentException("An episode ordering anchor needs a season and exactly one direction.");
    }
}
