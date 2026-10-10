using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>Represents an embedded subtitle track discovered in a playable file.</summary>
public sealed class SubtitleStreamInfo : MediaStreamInfo
{
    public override MediaStreamType Type => MediaStreamType.Subtitle;
}
