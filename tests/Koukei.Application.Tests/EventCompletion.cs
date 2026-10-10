namespace Koukei.Application.Tests;

/// <summary>Waits for async-void event handlers and their posted continuations without a timing guess.</summary>
internal sealed class EventCompletion : SynchronizationContext
{
    private readonly object _gate = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _operations, _posts;
    private bool _raised;
    private Exception? _failure;

    public static async Task RunAsync(Action raise)
    {
        var context = new EventCompletion();
        var previous = Current;
        SetSynchronizationContext(context);
        try { raise(); }
        finally {
            SetSynchronizationContext(previous);
            lock (context._gate) { context._raised = true; context.CompleteIfIdle(); }
        }
        await context._completion.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    public override void OperationStarted() { lock (_gate) _operations++; }
    public override void OperationCompleted() { lock (_gate) { _operations--; CompleteIfIdle(); } }
    public override void Post(SendOrPostCallback callback, object? state)
    {
        lock (_gate) _posts++;
        ThreadPool.QueueUserWorkItem(_ => {
            var previous = Current;
            SetSynchronizationContext(this);
            try { callback(state); }
            catch (Exception error) { lock (_gate) _failure ??= error; }
            finally {
                SetSynchronizationContext(previous);
                lock (_gate) { _posts--; CompleteIfIdle(); }
            }
        });
    }

    private void CompleteIfIdle()
    {
        if (!_raised || _operations != 0 || _posts != 0) return;
        if (_failure is not null) _completion.TrySetException(_failure);
        else _completion.TrySetResult();
    }
}
