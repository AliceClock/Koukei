using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.Application.Workspaces;

/// <summary>
/// Consumes only durable organization tasks. The in-memory wake-up is an
/// optimization: queued rows survive process exit and are reclaimed on startup.
/// </summary>
public sealed class MediaOrganizationSuggestionCoordinator(IServiceScopeFactory scopeFactory)
    : IMediaOrganizationSuggestionCoordinator, IDisposable
{
    private readonly SemaphoreSlim _workerGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private int _disposed;

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = WakeAsync();
        return Task.CompletedTask;
    }

    public async Task<MediaOrganizationSuggestionTaskResult> EnqueueAsync(
        MediaOrganizationSuggestionTrigger trigger,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        using var scope = scopeFactory.CreateScope();
        var result = await scope.ServiceProvider
            .GetRequiredService<IMediaOrganizationSuggestionQueueBus>()
            .EnqueueAsync(trigger, itemIds, cancellationToken)
            .ConfigureAwait(false);
        _ = WakeAsync();
        return result;
    }

    public async Task<MediaOrganizationAutoResolveResult> ProcessNowAsync(
        MediaOrganizationSuggestionTrigger trigger,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var normalizedIds = itemIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        if (normalizedIds.Length == 0)
        {
            return new MediaOrganizationAutoResolveResult();
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            using var notifications = scope.ServiceProvider.GetService<MediaContentChangeNotifier>()?.DeferNotifications();
            var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            await organization.RefreshSuggestionsAsync(new MediaOrganizationRefreshRequest
            {
                ItemIds = normalizedIds,
                Trigger = trigger,
                IncludeOnlineCandidates = false
            }, cancellationToken).ConfigureAwait(false);
            var result = await organization.AutoResolveAsync(
                new MediaOrganizationAutoResolveRequest { ItemIds = normalizedIds },
                cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Keep a durable retry when the immediate local pass cannot finish.
            // Media has already been committed and remains browsable/playable.
            await EnqueueAsync(trigger, normalizedIds, CancellationToken.None).ConfigureAwait(false);
            return new MediaOrganizationAutoResolveResult
            {
                NeedsAttentionCount = normalizedIds.Length
            };
        }
    }

    private async Task WakeAsync() {
        try { await ProcessPendingAsync(_lifetime.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    public async Task ProcessPendingAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        cancellationToken = linked.Token;
        if (!await _workerGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                MediaOrganizationSuggestionQueueWorkItem? work;
                using (var claimScope = scopeFactory.CreateScope())
                {
                    work = await claimScope.ServiceProvider
                        .GetRequiredService<IMediaOrganizationSuggestionQueueBus>()
                        .ClaimNextAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                if (work is null)
                {
                    return;
                }

                try
                {
                    using var processScope = scopeFactory.CreateScope();
                    using var notifications = processScope.ServiceProvider.GetService<MediaContentChangeNotifier>()?.DeferNotifications();
                    var organization = processScope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
                    await organization.RefreshSuggestionsAsync(new MediaOrganizationRefreshRequest
                        {
                            TaskId = work.TaskId,
                            ItemIds = work.ItemIds,
                            Trigger = work.Trigger,
                            IncludeOnlineCandidates = false
                        }, cancellationToken)
                        .ConfigureAwait(false);
                    try
                    {
                        await organization.AutoResolveAsync(
                            new MediaOrganizationAutoResolveRequest
                            {
                                ItemIds = work.ItemIds
                            },
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        // Suggestions are durable and remain actionable in the
                        // attention inbox when automatic resolution cannot be applied.
                    }

                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    await CompleteSafelyAsync(
                        work.TaskId,
                        MediaOrganizationSuggestionTaskStatus.Canceled,
                        "The background suggestion task was canceled.")
                        .ConfigureAwait(false);
                    throw;
                }
                catch (Exception exception)
                {
                    await CompleteSafelyAsync(
                        work.TaskId,
                        MediaOrganizationSuggestionTaskStatus.Failed,
                        exception.Message)
                        .ConfigureAwait(false);
                    // A provider failure must not strand later durable tasks.
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            _workerGate.Release();
        }
    }

    private async Task CompleteSafelyAsync(
        Guid taskId,
        MediaOrganizationSuggestionTaskStatus status,
        string message)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaOrganizationSuggestionQueueBus>()
                .CompleteAsync(taskId, status, message, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // Startup recovery will mark the still-running row as interrupted and
            // requeue its items. Never hide the original provider exception.
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _lifetime.Cancel();
        await _workerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        _workerGate.Release();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _workerGate.Dispose();
    }
}
