using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Data;

internal sealed class ArtworkPathMaterialization : IMaterializationInterceptor
{
    public static readonly ArtworkPathMaterialization Instance = new();
    public object InitializedInstance(MaterializationInterceptionData data, object entity)
    {
        if (entity is ArtworkAsset asset && data.Context is KoukeiDbContext context)
            asset.Path = new ArtworkAssetStore(context).ResolvePath(asset.RelativePath);
        return entity;
    }
}
