using System.Collections.Concurrent;

namespace SqlManager;

/// <summary>
/// Serialize config access, but register each query before it waits so queued work
/// can be cancelled independently. Requests without a query ID are never targets.
/// </summary>
internal sealed class WebUiRequestQueue : IDisposable
{
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, QueryOperation> _queries = new();

    private sealed class QueryOperation(CancellationTokenSource source)
    {
        public volatile bool Running;

        public bool TryCancel()
        {
            try
            {
                source.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                // The query finished after the lookup.
                return false;
            }
        }
    }

    public bool TryCancel(Guid id)
        => _queries.TryGetValue(id, out var query) && query.TryCancel();

    public string GetStatus(Guid id)
        => !_queries.TryGetValue(id, out var query) ? "inactive" : query.Running ? "running" : "queued";

    public async Task<bool> TryRunAsync(Guid queryId, Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = queryId == Guid.Empty ? null : new QueryOperation(operation);
        if (pending is not null && !_queries.TryAdd(queryId, pending)) return false;

        try
        {
            await _requestLock.WaitAsync(operation.Token);
            try
            {
                operation.Token.ThrowIfCancellationRequested();
                if (pending is not null) pending.Running = true;
                await action(operation.Token);
                return true;
            }
            finally
            {
                _requestLock.Release();
            }
        }
        finally
        {
            if (pending is not null) _queries.TryRemove(queryId, out _);
        }
    }

    public void Dispose() => _requestLock.Dispose();
}
