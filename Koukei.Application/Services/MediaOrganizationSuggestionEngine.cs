using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Koukei.Application.Models;

namespace Koukei.Application.Services;

/// <summary>
/// Deterministic local organization suggestions. The engine is pure: it never
/// writes metadata or collection relationships and every proposal carries an
/// explanation suitable for review in the UI.
/// </summary>
public sealed partial class MediaOrganizationSuggestionEngine : IMediaOrganizationSuggestionEngine
{
    public IReadOnlyList<MediaOrganizationSuggestionComputation> Compute(
        IReadOnlyList<MediaOrganizationSuggestionInput> items,
        IReadOnlyList<MediaOrganizationTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(targets);

        var targetsById = targets.ToDictionary(target => target.Id);
        return items.Select(item => ComputeItem(item, targets, targetsById)).ToArray();
    }

    private static MediaOrganizationSuggestionComputation ComputeItem(
        MediaOrganizationSuggestionInput item,
        IReadOnlyList<MediaOrganizationTarget> targets,
        IReadOnlyDictionary<Guid, MediaOrganizationTarget> targetsById)
    {
        var payload = CreateEvidencePayload(item);
        var candidates = new Dictionary<string, CandidateBuilder>(StringComparer.Ordinal);

        if (item.CollectionId is { } currentId && targetsById.TryGetValue(currentId, out var currentTarget))
        {
            AddExistingTarget(
                candidates,
                item,
                currentTarget,
                targetsById,
                MediaOrganizationEvidenceSource.ExistingStructure,
                "The item is already assigned to this structure.",
                exact: true);
        }

        var directoryNeighborIds = item.GroupedNeighbors
            .Where(evidence => evidence.SameDirectory)
            .Select(evidence => evidence.CollectionId)
            .Distinct()
            .ToArray();
        if (directoryNeighborIds.Length == 1 &&
            targetsById.TryGetValue(directoryNeighborIds[0], out var directoryNeighbor) &&
            IsScopeCompatible(item.LibraryIds, directoryNeighbor) &&
            IsCompatible(item.Category, directoryNeighbor.Kind))
        {
            AddExistingTarget(
                candidates,
                item,
                directoryNeighbor,
                targetsById,
                MediaOrganizationEvidenceSource.ExistingStructure,
                "Other media in the same directory consistently belongs to this structure.",
                exact: false);
        }

        foreach (var tagGroup in item.GroupedNeighbors
                     .SelectMany(evidence => evidence.SharedTags.Select(tag => new
                     {
                         Tag = tag.Trim(),
                         evidence.CollectionId
                     }))
                     .Where(value => value.Tag.Length > 0)
                     .GroupBy(value => value.Tag, StringComparer.OrdinalIgnoreCase))
        {
            var collectionIds = tagGroup.Select(value => value.CollectionId).Distinct().ToArray();
            if (collectionIds.Length != 1 ||
                !targetsById.TryGetValue(collectionIds[0], out var tagNeighbor) ||
                !IsScopeCompatible(item.LibraryIds, tagNeighbor) ||
                !IsCompatible(item.Category, tagNeighbor.Kind))
            {
                continue;
            }

            AddExistingTarget(
                candidates,
                item,
                tagNeighbor,
                targetsById,
                MediaOrganizationEvidenceSource.ExistingStructure,
                $"Other media with the tag '{tagGroup.Key}' consistently belongs to this structure.",
                exact: false);
        }

        foreach (var target in targets.Where(target => IsScopeCompatible(item.LibraryIds, target)))
        {
            var matchedProvider = target.ExternalIds
                .Select(targetId => item.ExternalIds.FirstOrDefault(itemId =>
                    itemId.ProviderKey.Equals(targetId.ProviderKey, StringComparison.OrdinalIgnoreCase) &&
                    itemId.Value.Equals(targetId.Value, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(value => value is not null);
            if (matchedProvider is not null && IsCompatible(item.Category, target.Kind))
            {
                AddExistingTarget(
                    candidates,
                    item,
                    target,
                    targetsById,
                    MediaOrganizationEvidenceSource.ExternalId,
                    $"The {matchedProvider.ProviderKey} identifier exactly matches an existing structure.",
                    exact: true);
            }
        }

        AddEmbeddedSuggestions(item, targets, candidates);
        AddPathSuggestions(item, targets, candidates);

        var built = candidates.Values.Select(value => value.Build()).ToList();
        MarkConflictingStrongEvidence(built);
        var suggestions = built
            .OrderByDescending(value => ConfidenceRank(value.Confidence))
            .ThenBy(value => value.CollectionName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(value => value.SeasonName, StringComparer.CurrentCultureIgnoreCase)
            .Select((value, index) => value with { SortOrder = index })
            .ToArray();
        return new MediaOrganizationSuggestionComputation
        {
            ItemId = item.ItemId,
            EvidenceFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))
                .ToLowerInvariant(),
            EvidencePayloadJson = payload,
            Suggestions = suggestions
        };
    }

    private static void AddEmbeddedSuggestions(
        MediaOrganizationSuggestionInput item,
        IReadOnlyList<MediaOrganizationTarget> targets,
        IDictionary<string, CandidateBuilder> candidates)
    {
        var category = item.Category;
        string? name = null;
        MediaCollectionKind kind = MediaCollectionKind.Unknown;
        MediaOrganizationEvidenceSource source = MediaOrganizationEvidenceSource.EmbeddedTag;
        string reason = string.Empty;

        if (category is MediaLibraryCategory.Music or MediaLibraryCategory.OtherAudio &&
            !string.IsNullOrWhiteSpace(item.Album))
        {
            category = MediaLibraryCategory.Music;
            kind = MediaCollectionKind.MusicAlbum;
            name = item.Album;
            reason = "The embedded album tag supplies an explicit album name.";
        }
        else if (category == MediaLibraryCategory.AudioBook &&
                 TryTagValue(item.Tags, ["series", "book series", "系列"], out var bookSeries))
        {
            kind = MediaCollectionKind.AudioBookSeries;
            name = bookSeries;
            reason = "An embedded tag supplies an explicit audiobook series name.";
        }
        else if (category == MediaLibraryCategory.RadioEpisode &&
                 TryTagValue(item.Tags, ["show", "program", "radio", "节目"], out var radio))
        {
            kind = MediaCollectionKind.Radio;
            name = radio;
            reason = "An embedded tag supplies an explicit programme name.";
        }
        else if (category == MediaLibraryCategory.Movie &&
                 TryTagValue(item.Tags, ["collection", "series", "系列"], out var movieSeries))
        {
            kind = MediaCollectionKind.MovieSeries;
            name = movieSeries;
            reason = "An embedded tag supplies an explicit movie collection name.";
        }
        else if (category is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.OtherVideo &&
                 TryTagValue(item.Tags, ["series", "show", "tvshow", "剧集"], out var tvSeries))
        {
            category = MediaLibraryCategory.TvEpisode;
            kind = MediaCollectionKind.TvSeries;
            name = tvSeries;
            reason = "An embedded tag supplies an explicit TV series name.";
        }

        if (kind != MediaCollectionKind.Unknown && !string.IsNullOrWhiteSpace(name))
        {
            AddNamedTarget(candidates, item, targets, category, kind, name, source, reason);
        }
    }

    private static void AddPathSuggestions(
        MediaOrganizationSuggestionInput item,
        IReadOnlyList<MediaOrganizationTarget> targets,
        IDictionary<string, CandidateBuilder> candidates)
    {
        if (string.IsNullOrWhiteSpace(item.Path))
        {
            return;
        }

        var fileName = Path.GetFileNameWithoutExtension(item.Path);
        var directory = Path.GetDirectoryName(item.Path);
        var directoryName = directory is null ? null : Path.GetFileName(directory);
        if (item.Category is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.OtherVideo &&
            TryParseEpisode(item.Path, out var seriesName, out var season, out var episode))
        {
            var category = MediaLibraryCategory.TvEpisode;
            var builder = AddNamedTarget(
                candidates,
                item,
                targets,
                category,
                MediaCollectionKind.TvSeries,
                seriesName,
                MediaOrganizationEvidenceSource.FileName,
                $"The path matches the TV episode pattern S{season:00}E{episode:00}.");
            builder.IndexNumber ??= episode;
            builder.ParentIndexNumber ??= season;
            var seasonName = $"Season {season}";
            var seasonTarget = targets.FirstOrDefault(target =>
                target.Kind == MediaCollectionKind.TvSeason && target.IndexNumber == season &&
                IsScopeCompatible(item.LibraryIds, target) &&
                (builder.ExistingCollectionId is null || target.ParentCollectionId == builder.ExistingCollectionId));
            if (seasonTarget is not null)
            {
                builder.ExistingSeasonId = seasonTarget.Id;
                builder.SeasonName = seasonTarget.Name;
            }
            else
            {
                builder.SeasonDraftKey = CreateDraftKey(
                    MediaCollectionKind.TvSeason,
                    item.LibraryIds,
                    $"{builder.CollectionIdentity}:{season}");
                builder.SeasonName = seasonName;
            }
        }

        if (item.Category is MediaLibraryCategory.Music or MediaLibraryCategory.OtherAudio &&
            !string.IsNullOrWhiteSpace(directoryName))
        {
            var builder = AddNamedTarget(
                candidates,
                item,
                targets,
                MediaLibraryCategory.Music,
                MediaCollectionKind.MusicAlbum,
                directoryName,
                MediaOrganizationEvidenceSource.Directory,
                "The containing directory is a possible album boundary.");
            if (TryParseTrack(fileName, out var disc, out var track))
            {
                builder.IndexNumber ??= track;
                builder.ParentIndexNumber ??= disc;
                builder.AddEvidence(
                    MediaOrganizationEvidenceSource.FileName,
                    "The filename begins with a track number.");
            }
        }

        if (item.Category is MediaLibraryCategory.AudioBook or MediaLibraryCategory.RadioEpisode &&
            !string.IsNullOrWhiteSpace(directoryName))
        {
            var kind = item.Category == MediaLibraryCategory.AudioBook
                ? MediaCollectionKind.AudioBookSeries
                : MediaCollectionKind.Radio;
            AddNamedTarget(
                candidates,
                item,
                targets,
                item.Category,
                kind,
                directoryName,
                MediaOrganizationEvidenceSource.Directory,
                "The containing directory is a possible series or programme boundary.");
        }
    }

    private static CandidateBuilder AddNamedTarget(
        IDictionary<string, CandidateBuilder> candidates,
        MediaOrganizationSuggestionInput item,
        IReadOnlyList<MediaOrganizationTarget> targets,
        MediaLibraryCategory category,
        MediaCollectionKind kind,
        string name,
        MediaOrganizationEvidenceSource source,
        string reason)
    {
        var normalized = NormalizeName(name);
        var existing = targets.FirstOrDefault(target =>
            target.Kind == kind && IsScopeCompatible(item.LibraryIds, target) &&
            NormalizeName(target.Name).Equals(normalized, StringComparison.Ordinal));
        var identity = existing is null
            ? $"draft:{CreateDraftKey(kind, item.LibraryIds, normalized)}"
            : $"existing:{existing.Id:N}";
        var key = $"{(int)category}:{identity}";
        if (!candidates.TryGetValue(key, out var builder))
        {
            builder = new CandidateBuilder(category, identity)
            {
                ExistingCollectionId = existing?.Id,
                CollectionDraftKey = existing is null ? CreateDraftKey(kind, item.LibraryIds, normalized) : null,
                CollectionName = existing?.Name ?? name.Trim()
            };
            candidates.Add(key, builder);
        }

        builder.AddEvidence(source, reason);
        return builder;
    }

    private static void AddExistingTarget(
        IDictionary<string, CandidateBuilder> candidates,
        MediaOrganizationSuggestionInput item,
        MediaOrganizationTarget target,
        IReadOnlyDictionary<Guid, MediaOrganizationTarget> targetsById,
        MediaOrganizationEvidenceSource source,
        string reason,
        bool exact)
    {
        var category = CategoryForCollection(target.Kind, item.Category);
        if (category == MediaLibraryCategory.Unknown)
        {
            return;
        }

        MediaOrganizationTarget collection = target;
        MediaOrganizationTarget? season = null;
        if (target.Kind == MediaCollectionKind.TvSeason)
        {
            season = target;
            if (target.ParentCollectionId is not { } parentId ||
                !targetsById.TryGetValue(parentId, out var parentCollection))
            {
                return;
            }

            collection = parentCollection;
        }

        var key = $"{(int)category}:existing:{collection.Id:N}:season:{season?.Id:N}";
        if (!candidates.TryGetValue(key, out var builder))
        {
            builder = new CandidateBuilder(category, $"existing:{collection.Id:N}")
            {
                ExistingCollectionId = collection.Id,
                CollectionName = collection.Name,
                ExistingSeasonId = season?.Id,
                SeasonName = season?.Name,
                ParentIndexNumber = season?.IndexNumber
            };
            candidates.Add(key, builder);
        }

        builder.AddEvidence(source, reason, exact);
    }

    private static void MarkConflictingStrongEvidence(IList<MediaOrganizationSuggestion> suggestions)
    {
        var strong = suggestions.Where(value => value.Confidence is
            MediaOrganizationConfidence.Exact or MediaOrganizationConfidence.High).ToArray();
        var identities = strong.Select(value =>
                value.ExistingCollectionId?.ToString("N") ?? value.CollectionDraftKey ?? string.Empty)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (identities.Length < 2)
        {
            return;
        }

        for (var index = 0; index < suggestions.Count; index++)
        {
            if (suggestions[index].Confidence is MediaOrganizationConfidence.Exact or MediaOrganizationConfidence.High)
            {
                suggestions[index] = suggestions[index] with
                {
                    Confidence = MediaOrganizationConfidence.Conflict,
                    Reason = suggestions[index].Reason + " Conflicting strong evidence requires review."
                };
            }
        }
    }

    private static string CreateEvidencePayload(MediaOrganizationSuggestionInput item) => JsonSerializer.Serialize(new
    {
        item.ItemId,
        item.Name,
        path = NormalizePath(item.Path),
        category = item.Category,
        item.LibraryIds,
        item.RootId,
        item.CollectionId,
        item.SeasonId,
        item.Artist,
        item.Album,
        item.ProductionYear,
        item.IndexNumber,
        item.ParentIndexNumber,
        tags = item.Tags.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()).Order(StringComparer.OrdinalIgnoreCase),
        externalIds = item.ExternalIds
            .Where(value => !string.IsNullOrWhiteSpace(value.ProviderKey) && !string.IsNullOrWhiteSpace(value.Value))
            .OrderBy(value => value.ProviderKey, StringComparer.OrdinalIgnoreCase)
            .Select(value => new { provider = value.ProviderKey.ToLowerInvariant(), value = value.Value.Trim() }),
        groupedNeighbors = item.GroupedNeighbors
            .OrderBy(value => value.CollectionId)
            .Select(value => new
            {
                value.CollectionId,
                value.SameDirectory,
                sharedTags = value.SharedTags
                    .Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .Select(tag => tag.Trim())
                    .Order(StringComparer.OrdinalIgnoreCase)
            })
    });

    private static bool TryTagValue(
        IEnumerable<string> tags,
        IReadOnlyCollection<string> keys,
        out string value)
    {
        foreach (var tag in tags)
        {
            var separator = tag.IndexOfAny([':', '=']);
            if (separator <= 0 || separator >= tag.Length - 1)
            {
                continue;
            }

            var key = tag[..separator].Trim();
            if (keys.Contains(key, StringComparer.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(tag[(separator + 1)..]))
            {
                value = tag[(separator + 1)..].Trim();
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static bool TryParseEpisode(string path, out string seriesName, out int season, out int episode)
    {
        var fileName = Path.GetFileNameWithoutExtension(path);
        var match = EpisodePattern().Match(fileName);
        season = 0;
        episode = 0;
        if (!match.Success || !int.TryParse(match.Groups["season"].Value, out var parsedSeason) ||
            !int.TryParse(match.Groups["episode"].Value, out var parsedEpisode))
        {
            seriesName = string.Empty;
            return false;
        }

        season = parsedSeason;
        episode = parsedEpisode;

        var prefix = match.Index > 0 ? fileName[..match.Index] : string.Empty;
        var directory = Path.GetDirectoryName(path);
        var currentDirectory = directory is null ? null : Path.GetFileName(directory);
        var parentDirectory = directory is null ? null : Path.GetFileName(Path.GetDirectoryName(directory));
        seriesName = NormalizeDisplayName(prefix);
        if (string.IsNullOrWhiteSpace(seriesName) && SeasonDirectoryPattern().IsMatch(currentDirectory ?? string.Empty))
        {
            seriesName = NormalizeDisplayName(parentDirectory);
        }

        if (string.IsNullOrWhiteSpace(seriesName))
        {
            seriesName = NormalizeDisplayName(currentDirectory);
        }

        return !string.IsNullOrWhiteSpace(seriesName);
    }

    private static bool TryParseTrack(string? fileName, out int? disc, out int track)
    {
        var match = TrackPattern().Match(fileName ?? string.Empty);
        disc = null;
        track = 0;
        if (!match.Success || !int.TryParse(match.Groups["track"].Value, out track))
        {
            return false;
        }

        if (match.Groups["disc"].Success && int.TryParse(match.Groups["disc"].Value, out var parsedDisc))
        {
            disc = parsedDisc;
        }

        return track > 0;
    }

    private static bool IsScopeCompatible(IReadOnlyList<Guid> libraryIds, MediaOrganizationTarget target) => target.ScopeKind switch
    {
        MediaCollectionScopeKind.Unspecified => true,
        MediaCollectionScopeKind.Unmanaged => libraryIds.Count == 0,
        MediaCollectionScopeKind.Library => libraryIds.Any(target.LibraryIds.Contains),
        _ => false
    };

    private static bool IsCompatible(MediaLibraryCategory category, MediaCollectionKind kind) => kind switch
    {
        MediaCollectionKind.MusicAlbum => category is MediaLibraryCategory.Music or MediaLibraryCategory.OtherAudio,
        MediaCollectionKind.AudioBookSeries => category == MediaLibraryCategory.AudioBook,
        MediaCollectionKind.Radio => category == MediaLibraryCategory.RadioEpisode,
        MediaCollectionKind.MovieSeries => category == MediaLibraryCategory.Movie,
        MediaCollectionKind.TvSeries or MediaCollectionKind.TvSeason =>
            category is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.OtherVideo,
        _ => false
    };

    private static MediaLibraryCategory CategoryForCollection(
        MediaCollectionKind kind,
        MediaLibraryCategory fallback) => kind switch
    {
        MediaCollectionKind.MusicAlbum => MediaLibraryCategory.Music,
        MediaCollectionKind.AudioBookSeries => MediaLibraryCategory.AudioBook,
        MediaCollectionKind.Radio => MediaLibraryCategory.RadioEpisode,
        MediaCollectionKind.MovieSeries => MediaLibraryCategory.Movie,
        MediaCollectionKind.TvSeries or MediaCollectionKind.TvSeason => MediaLibraryCategory.TvEpisode,
        _ => fallback
    };

    private static string CreateDraftKey(MediaCollectionKind kind, IReadOnlyList<Guid> libraryIds, string name)
    {
        var value = $"{(int)kind}:{string.Join(",", libraryIds.Order())}:{NormalizeName(name)}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
        return $"{kind.ToString().ToLowerInvariant()}-{hash[..16]}";
    }

    private static string NormalizeName(string value) => string.Join(' ', value
        .Normalize(NormalizationForm.FormKC)
        .Trim()
        .Split([' ', '\t', '_', '.', '-'], StringSplitOptions.RemoveEmptyEntries))
        .ToLowerInvariant();

    private static string NormalizeDisplayName(string? value) => string.Join(' ', (value ?? string.Empty)
        .Trim(' ', '.', '_', '-').Split(['.', '_'], StringSplitOptions.RemoveEmptyEntries));

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }

    private static int ConfidenceRank(MediaOrganizationConfidence confidence) => confidence switch
    {
        MediaOrganizationConfidence.Exact => 5,
        MediaOrganizationConfidence.Conflict => 4,
        MediaOrganizationConfidence.High => 3,
        MediaOrganizationConfidence.Low => 2,
        _ => 1
    };

    [GeneratedRegex(@"(?ix)(?:^|[\s._-])S(?<season>\d{1,3})[\s._-]*E(?<episode>\d{1,4})(?!\.\d{1,3}(?:[\s._-]|$))(?:[\s._-]|$)")]
    private static partial Regex EpisodePattern();

    [GeneratedRegex(@"(?ix)^season[\s._-]*(?<season>\d{1,3})$")]
    private static partial Regex SeasonDirectoryPattern();

    [GeneratedRegex(@"(?ix)^(?:cd[\s._-]*(?<disc>\d{1,2})[\s._-]+)?(?<track>\d{1,3})[\s._-]+")]
    private static partial Regex TrackPattern();

    private sealed class CandidateBuilder(MediaLibraryCategory targetCategory, string collectionIdentity)
    {
        private readonly HashSet<MediaOrganizationEvidenceSource> _sources = [];
        private readonly List<string> _reasons = [];
        private bool _exact;

        public MediaLibraryCategory TargetCategory { get; } = targetCategory;

        public string CollectionIdentity { get; } = collectionIdentity;

        public Guid? ExistingCollectionId { get; set; }

        public string? CollectionDraftKey { get; set; }

        public string? CollectionName { get; set; }

        public Guid? ExistingSeasonId { get; set; }

        public string? SeasonDraftKey { get; set; }

        public string? SeasonName { get; set; }

        public int? IndexNumber { get; set; }

        public int? ParentIndexNumber { get; set; }

        public void AddEvidence(MediaOrganizationEvidenceSource source, string reason, bool exact = false)
        {
            _sources.Add(source);
            if (!_reasons.Contains(reason, StringComparer.Ordinal))
            {
                _reasons.Add(reason);
            }

            _exact |= exact;
        }

        public MediaOrganizationSuggestion Build()
        {
            var confidence = _exact
                ? MediaOrganizationConfidence.Exact
                : _sources.Contains(MediaOrganizationEvidenceSource.EmbeddedTag) ||
                  _sources.Contains(MediaOrganizationEvidenceSource.ExistingStructure) || _sources.Count >= 2
                    ? MediaOrganizationConfidence.High
                    : MediaOrganizationConfidence.Low;
            return new MediaOrganizationSuggestion
            {
                TargetCategory = TargetCategory,
                ExistingCollectionId = ExistingCollectionId,
                CollectionDraftKey = CollectionDraftKey,
                CollectionName = CollectionName,
                ExistingSeasonId = ExistingSeasonId,
                SeasonDraftKey = SeasonDraftKey,
                SeasonName = SeasonName,
                IndexNumber = IndexNumber,
                ParentIndexNumber = ParentIndexNumber,
                Confidence = confidence,
                Reason = string.Join(' ', _reasons),
                ReasonCode = _exact
                    ? "organization.exact_evidence"
                    : confidence == MediaOrganizationConfidence.High
                        ? "organization.high_confidence"
                        : "organization.low_confidence",
                EvidenceJson = JsonSerializer.Serialize(new
                {
                    sources = _sources.Order().Select(source => source.ToString()).ToArray(),
                    exact = _exact,
                    reasons = _reasons
                })
            };
        }
    }
}
