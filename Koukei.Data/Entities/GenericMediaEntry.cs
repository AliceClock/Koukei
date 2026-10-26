using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

/// <summary>A content record without a specialized movie, episode or album schema.</summary>
public sealed class GenericMediaEntry : MediaItem
{
    public override MediaItemKind Kind => MediaItemKind.Generic;
}
