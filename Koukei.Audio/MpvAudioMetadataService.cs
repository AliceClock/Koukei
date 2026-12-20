using Koukei.Mpv;

namespace Koukei.Audio;

public sealed class MpvAudioMetadataService : IAudioMetadataService
{
    private readonly IMpvMediaProbe _mediaProbe;
    private readonly bool _includeAttachedPictures;

    public MpvAudioMetadataService(IMpvMediaProbe mediaProbe)
        : this(mediaProbe, includeAttachedPictures: true)
    {
    }

    public MpvAudioMetadataService(
        IMpvMediaProbe mediaProbe,
        bool includeAttachedPictures)
    {
        _mediaProbe = mediaProbe ?? throw new ArgumentNullException(nameof(mediaProbe));
        _includeAttachedPictures = includeAttachedPictures;
    }

    public async Task<AudioFileMetadata> GetMetadataAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var mediaInfo = await _mediaProbe
            .ProbeAsync(filePath, cancellationToken, _includeAttachedPictures)
            .ConfigureAwait(false);
        var audio = mediaInfo.PrimaryAudio
            ?? throw new InvalidDataException($"libmpv found no audio stream in '{mediaInfo.FilePath}'.");

        var albumArt = mediaInfo.Streams
            .Where(static stream => stream.IsAttachedPicture)
            .Select(static stream => stream.AttachedPicture)
            .FirstOrDefault(static picture => picture is { Length: > 0 });

        var dsdRate = DsdAudio.SourceRate(audio.CodecName, audio.SampleRate);
        return new AudioFileMetadata(
            mediaInfo.FilePath,
            GetTag(mediaInfo.Tags, "title")
                ?? GetTag(audio.Tags, "title")
                ?? Path.GetFileNameWithoutExtension(mediaInfo.FilePath).Trim(),
            GetTag(audio.Tags, "artist", "album_artist", "albumartist")
                ?? GetTag(mediaInfo.Tags, "artist", "album_artist", "albumartist"),
            GetTag(audio.Tags, "album") ?? GetTag(mediaInfo.Tags, "album"),
            audio.Duration ?? mediaInfo.Duration,
            mediaInfo.ContainerFormat,
            audio.CodecName,
            audio.ChannelCount,
            dsdRate ?? audio.SampleRate,
            dsdRate.HasValue ? 1 : audio.BitsPerSample,
            audio.BitRate ?? mediaInfo.BitRate,
            albumArt,
            GetLyricsTag(audio.Tags) ?? GetLyricsTag(mediaInfo.Tags));
    }

    private static string? GetLyricsTag(IReadOnlyDictionary<string, string> tags)
    {
        var lyrics = GetTag(tags, "syncedlyrics", "synced_lyrics", "lyrics", "unsyncedlyrics", "unsynced_lyrics", "lyrics-und");
        if (lyrics is not null) return lyrics;

        // Some FFmpeg releases expose ID3 USLT as lyrics-[description-]language,
        // where language is the three-letter ID3 code. Keep those source keys intact.
        return tags.Where(static tag => IsLanguageQualifiedLyricsTag(tag.Key) && !string.IsNullOrWhiteSpace(tag.Value))
            .OrderBy(static tag => tag.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static tag => tag.Value.Trim())
            .FirstOrDefault();
    }

    private static bool IsLanguageQualifiedLyricsTag(string key)
    {
        if (!key.StartsWith("lyrics-", StringComparison.OrdinalIgnoreCase)) return false;
        var languageOffset = key.LastIndexOf('-') + 1;
        return key.Length - languageOffset == 3 &&
            char.IsAsciiLetter(key[languageOffset]) &&
            char.IsAsciiLetter(key[languageOffset + 1]) &&
            char.IsAsciiLetter(key[languageOffset + 2]);
    }

    private static string? GetTag(
        IReadOnlyDictionary<string, string> tags,
        params string[] names)
    {
        foreach (var name in names)
        {
            if (tags.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }
}
