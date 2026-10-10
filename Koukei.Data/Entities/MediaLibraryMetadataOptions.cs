using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaLibraryMetadataOptions
{
    public Guid MediaLibraryId { get; set; }

    public MediaLibrary MediaLibrary { get; set; } = null!;

    public string PreferredLanguage { get; set; } = "zh-CN";

    public string? Region { get; set; }

    public string ProviderOrderJson { get; set; } = "[]";

    public string ImageProviderOrderJson { get; set; } = "[]";

    public List<string> EnabledProviderKeys { get; set; } = [];

    public bool ReadLocalNfo { get; set; } = true;

    public bool WriteLocalNfo { get; set; }

    public bool DiscoverLocalImages { get; set; } = true;

    public bool AutomaticallySearchAfterImport { get; set; }

    public MetadataImageRefreshPolicy ImagePolicy { get; set; } = MetadataImageRefreshPolicy.FillMissing;

    public MetadataAutoMatchMode AutoMatchMode { get; set; } = MetadataAutoMatchMode.ExactIdentifierOnly;

    public double MinimumAutoMatchScore { get; set; } = 0.93;

    public double MinimumAutoMatchScoreGap { get; set; } = 0.10;

    public DateTimeOffset DateModified { get; set; } = DateTimeOffset.UtcNow;
}
