using Koukei.Application.Models;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.IO;

namespace Koukei.UI.Helpers;

internal sealed record WorkspaceOption(string? Key, string Name);

internal static class MediaWorkspaceCatalog
{
    public static string Text(string key) => new ResourceLoader().GetString("Workspace_" + key);
    public static IReadOnlyList<WorkspaceOption> Categories(bool pending = false) =>
        (pending ? new[] { new WorkspaceOption(null, Text("pending")) } : Array.Empty<WorkspaceOption>())
        .Concat(PrimaryMediaCategories.All.Select(key => new WorkspaceOption(key, Text(key)))).ToArray();

    /// <summary>Content forms offered when classifying into a category, in tab order.</summary>
    public static IReadOnlyList<WorkspaceOption> Forms(string category) =>
        new[] { new WorkspaceOption(null, Text("all")) }.Concat(MediaCategoryTabs.ContentForms(category)
            .Select(key => new WorkspaceOption(key, Text(key)))).ToArray();

    /// <summary>A category's library tabs; some tabs read differently from their content form ("Music" for tracks).</summary>
    public static IReadOnlyList<WorkspaceOption> Tabs(string category) =>
        MediaCategoryTabs.For(category).Select(tab => new WorkspaceOption(tab.Key, TabText(tab.Key))).ToArray();

    public static string TabText(string key) =>
        new ResourceLoader().GetString("WorkspaceTab_" + key) is { Length: > 0 } text ? text : Text(key);

    /// <summary>Cover height relative to width for a tab: 2:3 posters, square albums and books, 16:9 video.</summary>
    public static double ArtworkRatio(string category, string? tab) => (category, tab) switch
    {
        ("film_tv" or "performances", _) => 1.5,
        ("music", "music_video" or "music_performance") => 9.0 / 16,
        ("music" or "radio_podcasts" or "voice_sound", _) => 1,
        ("sports", "sports_event") => 1,
        _ => 9.0 / 16
    };
}

internal sealed class MediaNavigationPreferences
{
    public List<string> Order { get; set; } = PrimaryMediaCategories.All.ToList();
    public List<string> Hidden { get; set; } = [];
    public bool HideEmpty { get; set; }
    public static event EventHandler? Changed;
    private static string PreferencesPath => Path.Combine(DataLocationHelper.UserDataLocation, "media-navigation.json");
    public static MediaNavigationPreferences Load()
    {
        try
        {
            var value = File.Exists(PreferencesPath) ? File.ReadAllText(PreferencesPath) : null;
            var result = value is null ? new() : JsonSerializer.Deserialize<MediaNavigationPreferences>(value) ?? new();
            result.Order = WithCanonicalCategories(result.Order ?? []);
            result.Hidden = (result.Hidden ?? []).Where(PrimaryMediaCategories.All.Contains).Distinct().ToList();
            return result;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { App.WriteStartupDiagnostic("Navigation preferences could not be read", error); return new(); }
    }
    /// <summary>Keeps the saved order and puts categories the file doesn't know (added in a later release) at their default position.</summary>
    internal static List<string> WithCanonicalCategories(IEnumerable<string> saved)
    {
        var canonical = PrimaryMediaCategories.All.ToList();
        var order = saved.Where(canonical.Contains).Distinct().ToList();
        foreach (var key in canonical.Where(key => !order.Contains(key)).ToArray())
        {
            var next = canonical.Skip(canonical.IndexOf(key) + 1).FirstOrDefault(order.Contains);
            order.Insert(next is null ? order.Count : order.IndexOf(next), key);
        }
        return order;
    }
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PreferencesPath)!);
        var temporary = PreferencesPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, PreferencesPath, true);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
