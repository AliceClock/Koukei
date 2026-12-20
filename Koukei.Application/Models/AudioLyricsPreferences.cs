using Koukei.Audio;

namespace Koukei.Application.Models;

/// <summary>Per track. Positive offsets delay displayed lyrics after drift correction.</summary>
public sealed record AudioLyricsPreferences(string? PreferredLyricsPath = null, int OffsetMilliseconds = 0)
{
    // Existing settings with only a path continue to mean an explicit file.
    public AudioLyricsSource Source { get; init; }
    public double Rate { get; init; } = 1;
}
