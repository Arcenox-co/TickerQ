using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;


namespace TickerQ.Provider;

internal partial class TickerInMemoryPersistenceProvider<TTimeTicker, TCronTicker> : IWorkerRunStore
{
    public Task<WorkerRunRecord> ReadWorkerRunAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _partitionState.WorkerRuns.TryGetValue(key, out var record);
        return Task.FromResult(record);
    }

    public Task<bool> WriteWorkerRunAsync(string key, long version, string json, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var next = new WorkerRunRecord(version + 1, json);
        if (version == 0) return Task.FromResult(_partitionState.WorkerRuns.TryAdd(key, next));
        return Task.FromResult(_partitionState.WorkerRuns.TryGetValue(key, out var current) && current.Version == version &&
            _partitionState.WorkerRuns.TryUpdate(key, next, current));
    }
}
