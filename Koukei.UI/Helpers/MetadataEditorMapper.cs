using System;
using System.Collections.Generic;
using System.Linq;
using Koukei.Application.Models;

namespace Koukei.UI.Helpers;

/// <summary>
/// Normalizes and compares metadata editor values without depending on WinUI.
/// UI surfaces remain responsible for supplying localized validation messages.
/// </summary>
internal static class MetadataEditorMapper
{
    internal static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static IReadOnlyList<string> SplitNames(string text) => text
        .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    internal static IReadOnlyList<MetadataExternalId> ParseExternalIds(
        string text,
        Func<string, string> invalidMessage,
        Func<string, string> duplicateMessage)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(invalidMessage);
        ArgumentNullException.ThrowIfNull(duplicateMessage);

        var result = new List<MetadataExternalId>();
        foreach (var line in text.Split(
                     ['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || separator == line.Length - 1)
            {
                throw new FormatException(invalidMessage(line));
            }

            var provider = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (result.Any(item => item.ProviderKey.Equals(provider, StringComparison.OrdinalIgnoreCase)))
            {
                throw new FormatException(duplicateMessage(provider));
            }

            result.Add(new MetadataExternalId(provider, value));
        }

        return result;
    }

    internal static int? ReadInteger(double value, Func<string> errorMessage)
    {
        ArgumentNullException.ThrowIfNull(errorMessage);
        if (double.IsNaN(value))
        {
            return null;
        }

        if (!double.IsFinite(value) || value != Math.Truncate(value) ||
            value < int.MinValue || value > int.MaxValue)
        {
            throw new InvalidOperationException(errorMessage());
        }

        return (int)value;
    }

    internal static HashSet<MetadataField> FindChangedFields(
        MetadataItemEditor before,
        MetadataItemEditor after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var fields = new HashSet<MetadataField>();
        AddIfDifferent(MetadataField.Name, before.Name, after.Name);
        AddIfDifferent(MetadataField.OriginalTitle, before.OriginalTitle, after.OriginalTitle);
        AddIfDifferent(MetadataField.SortName, before.SortName, after.SortName);
        AddIfDifferent(MetadataField.Overview, before.Overview, after.Overview);
        AddIfDifferent(MetadataField.Tagline, before.Tagline, after.Tagline);
        AddIfDifferent(MetadataField.OfficialRating, before.OfficialRating, after.OfficialRating);
        AddIfDifferent(MetadataField.ProductionYear, before.ProductionYear, after.ProductionYear);
        AddIfDifferent(MetadataField.PremiereDate, before.PremiereDate, after.PremiereDate);
        AddIfDifferent(MetadataField.ReleaseDate, before.ReleaseDate, after.ReleaseDate);
        AddIfDifferent(MetadataField.Artist, before.Artist, after.Artist);
        AddIfDifferent(MetadataField.Album, before.Album, after.Album);
        if (before.ExistingAlbumId != after.ExistingAlbumId || before.NewAlbumDraftId != after.NewAlbumDraftId || before.NewAlbumName != after.NewAlbumName) fields.Add(MetadataField.Album);
        AddIfDifferent(MetadataField.IndexNumber, before.IndexNumber, after.IndexNumber);
        AddIfDifferent(MetadataField.ParentIndexNumber, before.ParentIndexNumber, after.ParentIndexNumber);
        AddIfDifferent(MetadataField.Genres, before.Genres, after.Genres, SequenceEqual);
        AddIfDifferent(MetadataField.Tags, before.Tags, after.Tags, SequenceEqual);
        AddIfDifferent(MetadataField.Studios, before.Studios, after.Studios, (left, right) => left.SequenceEqual(right));
        AddIfDifferent(
            MetadataField.ExternalIds,
            before.ExternalIds,
            after.ExternalIds,
            static (left, right) => left.OrderBy(value => value.ProviderKey, StringComparer.OrdinalIgnoreCase)
                .SequenceEqual(right.OrderBy(value => value.ProviderKey, StringComparer.OrdinalIgnoreCase)));
        return fields;

        void AddIfDifferent<T>(MetadataField field, T left, T right, Func<T, T, bool>? equals = null)
        {
            if (!(equals?.Invoke(left, right) ?? EqualityComparer<T>.Default.Equals(left, right)))
            {
                fields.Add(field);
            }
        }

        static bool SequenceEqual(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
            left.SequenceEqual(right, StringComparer.OrdinalIgnoreCase);
    }
}

