using Microsoft.Windows.ApplicationModel.Resources;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.UI.Dialogs;
using Koukei.Application.Models;
namespace Koukei.UI.Services;
internal sealed class ApplicationText(System.IServiceProvider services) : IApplicationText
{
    private readonly ResourceLoader _resources = new();
    public string GetString(string key) => _resources.GetString(key);
    public string CategoryName(MediaLibraryCategory category, MediaLibraryItemKind family) => MediaLibraryCategoryOption.CreateForFamily(family).FirstOrDefault(option => option.Category == category)?.DisplayName ?? category.ToString();
    public async Task<string?> CreateVideoThumbnailAsync(string path, CancellationToken cancellationToken) {
        using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(services);
        var keys = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IDerivedCacheKeyBus>(scope.ServiceProvider);
        var destination = (await keys.GetFileStemAsync(path, new("ffmpeg-smart", 1, "library-video", 512, 512), cancellationToken)) + ".png";
        var generator = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Koukei.Video.IVideoThumbnailService>(services);
        var cache = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IDerivedCacheMaintenanceBus>(services);
        return await cache.GenerateAsync(destination, (staged, token) => generator.CreateVideoThumbnailAsync(path, staged, token), cancellationToken);
    }
}
 

