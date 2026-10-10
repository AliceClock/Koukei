using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed class MetadataRefreshWorkflowBusTests
{


    [Fact]
    public void Ui_metadata_coordinator_has_no_data_layer_dependency()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "Koukei.Application", "Workspaces", "MetadataRefreshCoordinator.cs"));

        Assert.DoesNotContain("Koukei.Data", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IMetadataStore", source, StringComparison.Ordinal);
        Assert.Contains("IMetadataRefreshWorkflowBus", source, StringComparison.Ordinal);
    }
}
