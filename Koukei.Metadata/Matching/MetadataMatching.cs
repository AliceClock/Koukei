using System.Globalization;
using System.Text;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Matching;

public enum MetadataMatchClassification
{
    None = 0,
    Weak,
    Ambiguous,
    HighConfidence,
    ExactIdentifier
}

public sealed record MetadataMatchReason(string Code, string Description, double Contribution);

public sealed record ScoredMetadataCandidate(
    MetadataCandidate Candidate,
    double Score,
    MetadataMatchClassification Classification,
    IReadOnlyList<MetadataMatchReason> Reasons,
    double GapToNext = 0);

public sealed record MetadataMatchingOptions(
    double HighConfidenceThreshold = 0.93,
    double MinimumLead = 0.10,
    double WeakThreshold = 0.45);

public static class MetadataTextNormalizer
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var previousWasSeparator = true;
        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                previousWasSeparator = false;
            }
            else if (!previousWasSeparator)
            {
                builder.Append(' ');
                previousWasSeparator = true;
            }
        }

        return builder.ToString().Trim();
    }
}

public static class MetadataCandidateNormalizer
{
    public static IReadOnlyList<MetadataCandidate> NormalizeAndDeduplicate(
        IEnumerable<MetadataCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var results = new Dictionary<string, MetadataCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate.ProviderKey) ||
                string.IsNullOrWhiteSpace(candidate.ProviderItemId) ||
                string.IsNullOrWhiteSpace(candidate.Title) ||
                candidate.MediaKind == MetadataMediaKind.Unknown)
            {
                continue;
            }

            var externalIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in candidate.ExternalIds ?? new Dictionary<string, string>())
            {
                if (!string.IsNullOrWhiteSpace(entry.Key) && !string.IsNullOrWhiteSpace(entry.Value))
                {
                    externalIds[entry.Key.Trim()] = entry.Value.Trim();
                }
            }

            var imageUri = candidate.ImageUri is { IsAbsoluteUri: true } uri &&
                           uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                ? uri
                : null;
            var normalized = candidate with
            {
                ProviderKey = candidate.ProviderKey.Trim(),
                ProviderItemId = candidate.ProviderItemId.Trim(),
                Title = candidate.Title.Trim(),
                OriginalTitle = NullIfWhiteSpace(candidate.OriginalTitle),
                Overview = NullIfWhiteSpace(candidate.Overview),
                ImageUri = imageUri,
                ExternalIds = externalIds,
                ProviderScore = Math.Clamp(candidate.ProviderScore, 0, 1)
            };

            var key = $"{normalized.ProviderKey}\u001f{normalized.ProviderItemId}";
            if (!results.TryGetValue(key, out var existing) ||
                normalized.ProviderScore > existing.ProviderScore)
            {
                results[key] = normalized;
            }
        }

        return results.Values.ToArray();
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class MetadataCandidateScorer
{
    private readonly MetadataMatchingOptions _options;

    public MetadataCandidateScorer(MetadataMatchingOptions? options = null)
    {
        _options = options ?? new MetadataMatchingOptions();
        if (_options.HighConfidenceThreshold is < 0 or > 1 ||
            _options.WeakThreshold is < 0 or > 1 ||
            _options.MinimumLead is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    public IReadOnlyList<ScoredMetadataCandidate> Rank(
        MetadataSearchRequest request,
        IEnumerable<MetadataCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scored = MetadataCandidateNormalizer.NormalizeAndDeduplicate(candidates)
            .Select(candidate => Score(request, candidate))
            .Where(candidate => candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.Candidate.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        var ranked = new ScoredMetadataCandidate[scored.Length];
        for (var index = 0; index < scored.Length; index++)
        {
            var current = scored[index];
            var nextScore = index + 1 < scored.Length ? scored[index + 1].Score : 0;
            var gap = current.Score - nextScore;
            var classification = current.Classification;
            if (classification != MetadataMatchClassification.ExactIdentifier)
            {
                classification = current.Score >= _options.HighConfidenceThreshold && gap >= _options.MinimumLead
                    ? MetadataMatchClassification.HighConfidence
                    : current.Score >= _options.WeakThreshold && index == 0
                        ? MetadataMatchClassification.Ambiguous
                        : current.Score >= _options.WeakThreshold
                            ? MetadataMatchClassification.Weak
                            : MetadataMatchClassification.None;
            }

            ranked[index] = current with { Classification = classification, GapToNext = gap };
        }

        return ranked;
    }

    public ScoredMetadataCandidate Score(MetadataSearchRequest request, MetadataCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);
        if (request.MediaKind != candidate.MediaKind)
        {
            return new ScoredMetadataCandidate(candidate, 0, MetadataMatchClassification.None,
            [
                new MetadataMatchReason("kind-mismatch", "Media kinds do not match.", -1)
            ]);
        }

        var reasons = new List<MetadataMatchReason>();
        if (HasExactIdentifier(request.ExternalIds, candidate))
        {
            reasons.Add(new MetadataMatchReason("provider-id", "An external identifier matched exactly.", 1));
            return new ScoredMetadataCandidate(
                candidate,
                1,
                MetadataMatchClassification.ExactIdentifier,
                reasons);
        }

        var titleSimilarity = Similarity(request.Query, candidate.Title);
        if (!string.IsNullOrWhiteSpace(candidate.OriginalTitle))
        {
            titleSimilarity = Math.Max(titleSimilarity, Similarity(request.Query, candidate.OriginalTitle));
        }

        var score = titleSimilarity * 0.68;
        reasons.Add(new MetadataMatchReason("title", "Normalized title similarity.", titleSimilarity * 0.68));

        if (request.Year is not null && candidate.Year is not null)
        {
            var difference = Math.Abs(request.Year.Value - candidate.Year.Value);
            var contribution = difference switch
            {
                0 => 0.14,
                1 => 0.07,
                _ => -Math.Min(0.16, difference * 0.04)
            };
            score += contribution;
            reasons.Add(new MetadataMatchReason("year", "Release or production year comparison.", contribution));
        }

        var hierarchyContribution = ScoreHierarchy(request.Hierarchy, candidate.Hierarchy, reasons);
        score += hierarchyContribution;
        score += 0.08; // Correct media kind.
        reasons.Add(new MetadataMatchReason("kind", "Media kind matched.", 0.08));

        if (candidate.ProviderScore > 0)
        {
            var providerContribution = candidate.ProviderScore * 0.04;
            score += providerContribution;
            reasons.Add(new MetadataMatchReason("provider-rank", "Provider relevance rank.", providerContribution));
        }

        return new ScoredMetadataCandidate(
            candidate,
            Math.Clamp(score, 0, 0.99),
            MetadataMatchClassification.Weak,
            reasons);
    }

    private static bool HasExactIdentifier(
        IReadOnlyDictionary<string, string>? requestIds,
        MetadataCandidate candidate)
    {
        if (requestIds is null || requestIds.Count == 0)
        {
            return false;
        }

        if (TryGetIgnoreCase(requestIds, candidate.ProviderKey, out var ownId) &&
            ownId.Equals(candidate.ProviderItemId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var candidateId in candidate.ExternalIds ?? new Dictionary<string, string>())
        {
            if (TryGetIgnoreCase(requestIds, candidateId.Key, out var requestId) &&
                requestId.Equals(candidateId.Value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetIgnoreCase(
        IReadOnlyDictionary<string, string> values,
        string key,
        out string value)
    {
        if (values.TryGetValue(key, out value!))
        {
            return true;
        }

        foreach (var entry in values)
        {
            if (entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = entry.Value;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static double ScoreHierarchy(
        MetadataHierarchyContext? request,
        MetadataHierarchyContext? candidate,
        ICollection<MetadataMatchReason> reasons)
    {
        if (request is null || candidate is null)
        {
            return 0;
        }

        var contribution = 0d;
        contribution += CompareNumber("season", request.SeasonNumber, candidate.SeasonNumber, reasons);
        contribution += CompareNumber("episode", request.EpisodeNumber, candidate.EpisodeNumber, reasons);
        contribution += CompareNumber("disc", request.DiscNumber, candidate.DiscNumber, reasons);
        contribution += CompareNumber("track", request.TrackNumber, candidate.TrackNumber, reasons);
        if (!string.IsNullOrWhiteSpace(request.ParentName) && !string.IsNullOrWhiteSpace(candidate.ParentName))
        {
            var parentScore = Similarity(request.ParentName, candidate.ParentName) * 0.06;
            contribution += parentScore;
            reasons.Add(new MetadataMatchReason("parent", "Parent collection title comparison.", parentScore));
        }

        return contribution;
    }

    private static double CompareNumber(
        string name,
        int? requested,
        int? candidate,
        ICollection<MetadataMatchReason> reasons)
    {
        if (requested is null || candidate is null)
        {
            return 0;
        }

        var value = requested == candidate ? 0.05 : -0.25;
        reasons.Add(new MetadataMatchReason(name, $"{name} number comparison.", value));
        return value;
    }

    private static double Similarity(string? left, string? right)
    {
        var normalizedLeft = MetadataTextNormalizer.Normalize(left);
        var normalizedRight = MetadataTextNormalizer.Normalize(right);
        if (normalizedLeft.Length == 0 || normalizedRight.Length == 0)
        {
            return 0;
        }

        if (normalizedLeft.Equals(normalizedRight, StringComparison.Ordinal))
        {
            return 1;
        }

        var leftTokens = normalizedLeft.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var rightTokens = normalizedRight.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var intersection = leftTokens.Count(token => rightTokens.Contains(token));
        var union = leftTokens.Count + rightTokens.Count - intersection;
        var tokenScore = union == 0 ? 0 : (double)intersection / union;

        var distance = LevenshteinDistance(normalizedLeft, normalizedRight);
        var editScore = 1d - (double)distance / Math.Max(normalizedLeft.Length, normalizedRight.Length);
        return Math.Clamp(tokenScore * 0.55 + editScore * 0.45, 0, 1);
    }

    private static int LevenshteinDistance(string left, string right)
    {
        if (left.Length > right.Length)
        {
            (left, right) = (right, left);
        }

        var previous = new int[left.Length + 1];
        var current = new int[left.Length + 1];
        for (var index = 0; index <= left.Length; index++)
        {
            previous[index] = index;
        }

        for (var rightIndex = 1; rightIndex <= right.Length; rightIndex++)
        {
            current[0] = rightIndex;
            for (var leftIndex = 1; leftIndex <= left.Length; leftIndex++)
            {
                var substitution = previous[leftIndex - 1] +
                                   (left[leftIndex - 1] == right[rightIndex - 1] ? 0 : 1);
                current[leftIndex] = Math.Min(
                    Math.Min(current[leftIndex - 1] + 1, previous[leftIndex] + 1),
                    substitution);
            }

            (previous, current) = (current, previous);
        }

        return previous[left.Length];
    }
}
