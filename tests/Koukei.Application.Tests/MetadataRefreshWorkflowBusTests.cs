using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MetadataRefreshWorkflowBusTests
{
    [Fact]
    public async Task Workflow_bus_hides_durable_job_entities_from_the_application_host()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-refresh-workflow");
        await using var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"))
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>()
            .EnsureReadyAsync(cancellationToken);

        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var item = await files.ImportFileFixtureAsync(
            MediaImportRequestFactory.Create(
                "Workflow movie",
                Path.Combine(directory.Path, "workflow.mkv"),
                MediaLibraryItemKind.Video,
                MediaLibraryCategory.Movie),
            cancellationToken: cancellationToken);
        var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();

        var context = await workflow.GetItemContextAsync(item.Id, cancellationToken);
        Assert.NotNull(context);
        Assert.Equal(MetadataMediaKind.Movie, context.Kind);
        Assert.Null(context.LibraryId);
        Assert.Empty(context.LibraryIds);
        Assert.Null(await workflow.GetItemContextAsync(Guid.NewGuid(), cancellationToken));
        var batch = await workflow.GetItemContextsAsync([item.Id, Guid.NewGuid(), item.Id], cancellationToken);
        Assert.Equal(item.Id, Assert.Single(batch).ItemId);

        var jobId = await workflow.CreateJobAsync(
            new MetadataRefreshExecutionCreate
            {
                Trigger = MetadataRefreshTrigger.Manual,
                Mode = MetadataApplyMode.FillMissing,
                ItemIds = [item.Id]
            },
            cancellationToken);
        var pending = Assert.IsType<MetadataRefreshExecutionJob>(
            await workflow.GetJobAsync(jobId, cancellationToken));
        Assert.Equal(MetadataJobStatus.Pending, pending.Status);
        Assert.Equal(MetadataJobItemStatus.Pending, Assert.Single(pending.Items).Status);

        await workflow.StartJobAsync(jobId, cancellationToken);
        await workflow.UpdateJobItemAsync(
            jobId,
            new MetadataRefreshExecutionItemUpdate
            {
                ItemId = item.Id,
                Status = MetadataJobItemStatus.Completed,
                ProviderKey = "test",
                ExternalId = "external-1",
                MatchScore = 1
            },
            cancellationToken);
        await workflow.CompleteJobAsync(
            jobId,
            MetadataJobStatus.Completed,
            cancellationToken: cancellationToken);

        var completed = Assert.IsType<MetadataRefreshExecutionJob>(
            await workflow.GetJobAsync(jobId, cancellationToken));
        Assert.Equal(MetadataJobStatus.Completed, completed.Status);
        var completedItem = Assert.Single(completed.Items);
        Assert.Equal(MetadataJobItemStatus.Completed, completedItem.Status);
        Assert.Equal("external-1", completedItem.ExternalId);
    }
}
