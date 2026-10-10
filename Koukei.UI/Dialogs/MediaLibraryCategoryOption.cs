using System.Collections.Generic;
using System.Linq;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Dialogs;

public sealed record MediaLibraryCategoryOption(
    MediaLibraryCategory Category,
    MediaLibraryItemKind Family,
    string DisplayName)
{
    private static readonly ResourceLoader ResourceLoader = new();

    public static IReadOnlyList<MediaLibraryCategoryOption> CreateForFamily(
        MediaLibraryItemKind family) => MediaLibraryCategoryCatalog
        .GetCategories(family)
        .Select(category => new MediaLibraryCategoryOption(
            category,
            family,
            GetDisplayName(category)))
        .ToArray();

    private static string GetDisplayName(MediaLibraryCategory category)
    {
        var value = ResourceLoader.GetString($"MediaCategory_{category}");
        return string.IsNullOrWhiteSpace(value) ? category.ToString() : value;
    }
}
