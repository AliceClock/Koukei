using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

/// <summary>
/// Describes the visual grammar used to present a media-library result set.
/// The kind is independent from the media category: routes choose a suitable
/// default, while the host owns the concrete view instance.
/// </summary>
public enum MediaLibraryViewKind
{
    Poster,
    Album,
    Bookshelf,
    Tile,
    List
}

/// <summary>
/// Shared filter modes exposed by every concrete media-library presentation.
/// </summary>
public enum MediaLibraryFilterTab
{
    All,
    Favorites,
    Styles,
    Tags
}

public sealed class MediaLibraryFacetFilterOption(string? name, string displayText)
{
    public string? Name { get; } = name;

    public string DisplayText { get; } = displayText;
}

/// <summary>
/// Hosts registered media-library views and keeps exactly one visual surface
/// active. Multiple view kinds may intentionally share one reusable surface.
/// </summary>
public sealed class MediaLibraryViewHost : Grid
{
    private readonly Dictionary<MediaLibraryViewKind, FrameworkElement> _views = [];

    public MediaLibraryViewKind? ActiveViewKind { get; private set; }

    public IReadOnlyCollection<MediaLibraryViewKind> RegisteredViewKinds =>
        _views.Keys.ToArray();

    public void RegisterView(MediaLibraryViewKind kind, FrameworkElement view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (!Children.Contains(view))
        {
            throw new ArgumentException(
                "A registered media-library view must be a direct child of its host.",
                nameof(view));
        }

        _views[kind] = view;
    }

    public void ActivateView(MediaLibraryViewKind kind)
    {
        if (!_views.TryGetValue(kind, out var activeView))
        {
            throw new InvalidOperationException(
                $"No media-library view is registered for '{kind}'.");
        }

        foreach (var view in _views.Values.Distinct())
        {
            view.Visibility = ReferenceEquals(view, activeView)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        ActiveViewKind = kind;
        AutomationProperties.SetItemStatus(this, kind.ToString());
    }
}
