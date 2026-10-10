using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Koukei.Data.Services;

internal sealed record DerivedCacheKey(string SourceKind, Guid SourceId, string ContentRevision,
    string Generator, int GeneratorVersion, string Purpose, int Width, int Height, long? PositionTicks)
{
    public void Validate()
    {
        if (SourceKind is not ("file" or "asset") || SourceId == Guid.Empty || string.IsNullOrWhiteSpace(ContentRevision) ||
            string.IsNullOrWhiteSpace(Generator) || GeneratorVersion < 1 || string.IsNullOrWhiteSpace(Purpose) ||
            Width < 0 || Height < 0 || PositionTicks < 0)
            throw new ArgumentException("A cache key requires source identity, revision and valid generation parameters.");
    }

    public string FileStem()
    {
        Validate();
        return "image-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this)))).ToLowerInvariant();
    }
}
