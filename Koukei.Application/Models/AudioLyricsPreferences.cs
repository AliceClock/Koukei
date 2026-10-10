namespace Koukei.Application.Models;

/// <summary>Per physical audio file. Positive offsets delay displayed lyrics.</summary>
public sealed record AudioLyricsPreferences(string? PreferredLyricsPath = null, int OffsetMilliseconds = 0);
