using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Koukei.Application.Services;

/// <summary>
/// Reads Jellyfin-compatible .ignore files. Rules are evaluated from the media
/// root towards the item, with later and negated rules overriding earlier ones.
/// </summary>
internal sealed class JellyfinIgnoreMatcher(string rootPath)
{
    private readonly string _rootPath = Path.GetFullPath(rootPath);
    private readonly ConcurrentDictionary<string, IgnoreDefinition> _rules =
        new(StringComparer.OrdinalIgnoreCase);

    public bool ShouldIgnoreEntireDirectory(string directory, out string? errorMessage)
    {
        var definition = GetDefinition(Path.GetFullPath(directory));
        errorMessage = definition.ErrorMessage;
        return definition.IgnoreDirectory;
    }

    public bool IsIgnored(string path, bool isDirectory)
    {
        var fullPath = Path.GetFullPath(path);
        if (!IsUnderRoot(fullPath))
        {
            return false;
        }

        var directory = isDirectory
            ? fullPath
            : Path.GetDirectoryName(fullPath) ?? _rootPath;
        var directories = GetDirectoriesFromRoot(directory);
        var ignored = false;

        foreach (var ruleDirectory in directories)
        {
            var relativePath = Path.GetRelativePath(ruleDirectory, fullPath)
                .Replace(Path.DirectorySeparatorChar, '/');
            var definition = GetDefinition(ruleDirectory);
            if (definition.IgnoreDirectory)
            {
                return true;
            }

            foreach (var rule in definition.Rules)
            {
                if (rule.DirectoryOnly && !isDirectory)
                {
                    continue;
                }

                if (rule.Pattern.IsMatch(relativePath))
                {
                    ignored = !rule.Negated;
                }
            }
        }

        return ignored;
    }

    public void Invalidate(string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            _rules.Clear();
            return;
        }

        _rules.TryRemove(Path.GetFullPath(directory), out _);
    }

    private bool IsUnderRoot(string path)
    {
        var relative = Path.GetRelativePath(_rootPath, path);
        return !Path.IsPathRooted(relative) &&
               relative != ".." &&
               !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private IReadOnlyList<string> GetDirectoriesFromRoot(string directory)
    {
        var result = new List<string>();
        var current = directory;

        while (IsUnderRoot(current))
        {
            result.Add(current);
            if (string.Equals(current, _rootPath, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        result.Reverse();
        return result;
    }

    private IgnoreDefinition GetDefinition(string directory)
    {
        return _rules.GetOrAdd(directory, static path =>
        {
            var ignorePath = Path.Combine(path, ".ignore");
            if (!File.Exists(ignorePath))
            {
                return IgnoreDefinition.None;
            }

            try
            {
                var content = File.ReadAllText(ignorePath);
                if (content.Length == 0)
                {
                    return IgnoreDefinition.WholeDirectory;
                }

                var rules = Regex.Split(content, "\\r\\n|\\n|\\r")
                    .Select(ParseRule)
                    .Where(static rule => rule is not null)
                    .Cast<IgnoreRule>()
                    .ToArray();
                return new IgnoreDefinition(rules, IgnoreDirectory: false, ErrorMessage: null);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return new IgnoreDefinition([], IgnoreDirectory: false, exception.Message);
            }
        });
    }

    private static IgnoreRule? ParseRule(string line)
    {
        var value = line.Trim();
        if (value.Length == 0 || value.StartsWith('#'))
        {
            return null;
        }

        var negated = value.StartsWith('!');
        if (negated)
        {
            value = value[1..];
        }

        var directoryOnly = value.EndsWith('/');
        value = value.Trim('/');
        if (value.Length == 0)
        {
            return null;
        }

        // Git/Jellyfin-style patterns containing a path separator are relative
        // to the directory that owns the .ignore file. Only separator-free
        // patterns may match at any descendant depth.
        var anchored = line.Trim().TrimStart('!').StartsWith('/') || value.Contains('/');
        var builder = new StringBuilder(anchored ? "^" : "(?:^|.*/)");
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == '*')
            {
                var isDouble = index + 1 < value.Length && value[index + 1] == '*';
                if (isDouble)
                {
                    index++;
                    builder.Append(".*");
                }
                else
                {
                    builder.Append("[^/]*");
                }
            }
            else if (character == '?')
            {
                builder.Append("[^/]");
            }
            else
            {
                builder.Append(Regex.Escape(character.ToString()));
            }
        }

        builder.Append(directoryOnly ? "(?:/.*)?$" : "$");
        return new IgnoreRule(
            new Regex(builder.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            negated,
            directoryOnly);
    }

    private sealed record IgnoreRule(Regex Pattern, bool Negated, bool DirectoryOnly);

    private sealed record IgnoreDefinition(
        IReadOnlyList<IgnoreRule> Rules,
        bool IgnoreDirectory,
        string? ErrorMessage)
    {
        public static IgnoreDefinition None { get; } = new([], false, null);

        public static IgnoreDefinition WholeDirectory { get; } = new([], true, null);
    }
}
