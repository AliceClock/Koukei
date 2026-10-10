using System.Globalization;
using Koukei.Data.Services;

namespace Koukei.Application.Services;

public sealed record DerivedCacheRecipe(string Generator, int GeneratorVersion, string Purpose, int Width, int Height, long? PositionTicks = null);

public interface IDerivedCacheKeyBus
{
    Task<string> GetFileStemAsync(string sourcePath, DerivedCacheRecipe recipe, CancellationToken cancellationToken = default);
}

internal sealed class DerivedCacheKeyBus(DerivedCacheSourceStore sources, DerivedCacheMaintenanceService cache) : IDerivedCacheKeyBus
{
    public async Task<string> GetFileStemAsync(string sourcePath, DerivedCacheRecipe recipe, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var key = new DerivedCacheKey("file", Guid.NewGuid(), "1", recipe.Generator, recipe.GeneratorVersion,
            recipe.Purpose, recipe.Width, recipe.Height, recipe.PositionTicks);
        key.Validate();
        var source = await sources.ResolveFileAsync(sourcePath, cancellationToken);
        return cache.GetStem(key with { SourceId = source.Id, ContentRevision = source.ContentRevision.ToString(CultureInfo.InvariantCulture) });
    }
}
