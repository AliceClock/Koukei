using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Koukei.UI.Services;

internal sealed class ShortcutProfiles(string directory)
{
    public ShortcutStore Video { get; } = new(directory, ShortcutProfile.Video);
    public ShortcutStore Music { get; } = new(directory, ShortcutProfile.Music);
}

// Owned by the UI thread. Publish a complete map only after the atomic write succeeds.
internal sealed class ShortcutStore
{
    private readonly string _path;
    private readonly Dictionary<ShortcutAction, PlaybackShortcut> _definitions;
    private Dictionary<ShortcutAction, ShortcutGesture?> _bindings;
    public ShortcutProfile Profile { get; }
    public IReadOnlyList<PlaybackShortcut> Entries { get; }
    private Dictionary<ShortcutGesture, PlaybackShortcut> _index;
    public event EventHandler? Changed;
    public Exception? LoadError { get; private set; }

    public ShortcutStore(string directory, ShortcutProfile profile = ShortcutProfile.Video)
    {
        Profile = profile;
        Entries = profile == ShortcutProfile.Video ? ShortcutCatalog.Video : ShortcutCatalog.Music;
        _definitions = Entries.ToDictionary(entry => entry.Action);
        _bindings = Defaults();
        _path = Path.Combine(directory, profile == ShortcutProfile.Video ? "shortcuts.json" : "music-shortcuts.json");
        if (File.Exists(_path))
        {
            try
            {
                var changes = JsonSerializer.Deserialize<Dictionary<string, ShortcutGesture?>>(File.ReadAllBytes(_path))
                    ?? throw new JsonException();
                foreach (var entry in changes)
                {
                    if (!Enum.TryParse<ShortcutAction>(entry.Key, out var action) || action.ToString() != entry.Key ||
                        !_definitions.ContainsKey(action)) continue;
                    // Ctrl+U used to be assignable. Keep the rest of the profile intact.
                    if (entry.Value is { Key: 'U', Modifiers: ShortcutModifiers.Ctrl })
                    {
                        _bindings[action] = null;
                        continue;
                    }
                    if (entry.Value is { } key && !key.IsAllowed()) throw new JsonException(entry.Key);
                    _bindings[action] = entry.Value;
                }
                // An earlier profile may already own a newly introduced default gesture.
                var additions = new List<ShortcutAction>
                {
                    ShortcutAction.SubtitleLeft, ShortcutAction.SubtitleRight,
                    ShortcutAction.SecondarySubtitleLeft, ShortcutAction.SecondarySubtitleRight,
                    ShortcutAction.SubtitleUp, ShortcutAction.SubtitleDown, ShortcutAction.SubtitleReset,
                    ShortcutAction.SecondarySubtitleUp, ShortcutAction.SecondarySubtitleDown, ShortcutAction.SecondarySubtitleReset,
                    ShortcutAction.SpeedDown, ShortcutAction.SpeedUp, ShortcutAction.SpeedReset, ShortcutAction.SearchLyrics,
                    ShortcutAction.PreviousItem, ShortcutAction.NextItem, ShortcutAction.PreviousChapter, ShortcutAction.NextChapter,
                    ShortcutAction.EditMusicLoop, ShortcutAction.SaveMusicPoint
                };
                if (profile == ShortcutProfile.Music) additions.AddRange(new[] { ShortcutAction.JumpToTime, ShortcutAction.LoopCancel });
                foreach (var action in additions)
                    if (_bindings.TryGetValue(action, out var key) && !changes.ContainsKey(action.ToString()) &&
                        _bindings.Any(pair => pair.Key != action && pair.Value == key))
                        _bindings[action] = null;
                var assigned = _bindings.Values.Where(key => key.HasValue);
                if (assigned.Distinct().Count() != assigned.Count()) throw new JsonException("Duplicate shortcuts");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                LoadError = ex;
                _bindings = Defaults();
            }
        }
        _index = Index(_bindings);
    }

    private Dictionary<ShortcutAction, ShortcutGesture?> Defaults() =>
        Entries.ToDictionary(x => x.Action, x => (ShortcutGesture?)x.Default);

    private Dictionary<ShortcutGesture, PlaybackShortcut> Index(Dictionary<ShortcutAction, ShortcutGesture?> map) =>
        map.Where(x => x.Value.HasValue).ToDictionary(x => x.Value!.Value, x => _definitions[x.Key]);

    public ShortcutGesture? this[ShortcutAction action] => _bindings[action];
    public PlaybackShortcut? Find(ShortcutGesture key) => _index.GetValueOrDefault(key);

    public void Assign(ShortcutAction action, ShortcutGesture? key, ShortcutAction? transferFrom = null)
    {
        if (key is { } gesture && !gesture.IsAllowed()) throw new ArgumentException(nameof(key));
        if (_bindings[action] == key && LoadError is null) return;
        var next = new Dictionary<ShortcutAction, ShortcutGesture?>(_bindings);
        if (key is { } binding && Find(binding) is { } conflict && conflict.Action != action)
        {
            if (transferFrom != conflict.Action) throw new InvalidOperationException("Shortcut is already in use.");
            next[conflict.Action] = null;
        }
        next[action] = key;
        Save(next);
    }

    public void Reset() => Save(Defaults());

    private void Save(Dictionary<ShortcutAction, ShortcutGesture?> next)
    {
        var changes = next.Where(p => p.Value != _definitions[p.Key].Default)
            .ToDictionary(p => p.Key.ToString(), p => p.Value);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(changes));
        File.Move(temp, _path, overwrite: true);
        _bindings = next;
        _index = Index(next);
        LoadError = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
