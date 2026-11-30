using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Provider;

internal partial class TickerInMemoryPersistenceProvider<TTimeTicker, TCronTicker> : ITickerScriptStore
{
    public Task<IReadOnlyList<TickerScriptRow>> ListScriptRowsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_partitionState.ScriptsLock)
        {
            IReadOnlyList<TickerScriptRow> rows = _partitionState.Scripts.Values
                .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id).Select(x => x.Copy()).ToArray();
            return Task.FromResult(rows);
        }
    }

    public Task<TickerScriptRow> GetScriptRowAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_partitionState.ScriptsLock)
            return Task.FromResult(_partitionState.Scripts.TryGetValue(id, out var row) ? row.Copy() : null);
    }

    public Task<TickerScriptRow> CreateScriptRowAsync(TickerScriptRow row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_partitionState.ScriptsLock)
        {
            if (_partitionState.Scripts.ContainsKey(row.Id))
                throw new InvalidOperationException($"A script row with id '{row.Id}' already exists.");
            var now = _clock.UtcNow;
            var created = row.Copy();
            created.ApplicationNamespaceKey = _runtimePartitionKey;
            created.CreatedAtUtc = created.CreatedAtUtc == default ? now : created.CreatedAtUtc;
            created.UpdatedAtUtc = now;
            created.Version = 1;
            _partitionState.Scripts.Add(created.Id, created);
            return Task.FromResult(created.Copy());
        }
    }

    public Task<TickerScriptRow> UpdateScriptRowAsync(TickerScriptRow row, long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_partitionState.ScriptsLock)
        {
            if (!_partitionState.Scripts.TryGetValue(row.Id, out var current) || current.Version != expectedVersion)
                return Task.FromResult<TickerScriptRow>(null);
            var next = row.Copy();
            next.ApplicationNamespaceKey = _runtimePartitionKey;
            next.Kind = current.Kind;
            next.CreatedAtUtc = current.CreatedAtUtc;
            next.UpdatedAtUtc = _clock.UtcNow;
            next.Version = expectedVersion + 1;
            _partitionState.Scripts[row.Id] = next;
            return Task.FromResult(next.Copy());
        }
    }

    public Task<bool> DeleteScriptRowAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_partitionState.ScriptsLock)
            return Task.FromResult(_partitionState.Scripts.Remove(id));
    }

    public Task<string> GetScriptStoreStampAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_partitionState.ScriptsLock)
            return Task.FromResult(TickerScriptStoreStamp.Compute(
                _partitionState.Scripts.Values.Select(x => (x.Id, x.Version, x.UpdatedAtUtc))));
    }
}
