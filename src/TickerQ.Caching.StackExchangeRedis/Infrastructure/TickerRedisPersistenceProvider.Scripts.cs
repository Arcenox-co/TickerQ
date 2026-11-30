using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StackExchange.Redis;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Caching.StackExchangeRedis.Infrastructure;

internal sealed partial class TickerRedisPersistenceProvider<TTimeTicker, TCronTicker> : ITickerScriptStore
    where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    where TCronTicker : CronTickerEntity, new()
{
    public async Task<IReadOnlyList<TickerScriptRow>> ListScriptRowsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await Serializer.LoadAllFromSetAsync<TickerScriptRow>(Keys.ScriptIds, Keys.Script, cancellationToken)
            .ConfigureAwait(false);
        return rows.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id).ToArray();
    }

    public Task<TickerScriptRow> GetScriptRowAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Serializer.GetAsync<TickerScriptRow>(Keys.Script(id));
    }

    public async Task<TickerScriptRow> CreateScriptRowAsync(TickerScriptRow row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        cancellationToken.ThrowIfCancellationRequested();
        var now = Clock.UtcNow;
        var created = row.Copy();
        created.ApplicationNamespaceKey = Keys.Partition.StorageKey;
        created.CreatedAtUtc = created.CreatedAtUtc == default ? now : created.CreatedAtUtc;
        created.UpdatedAtUtc = now;
        created.Version = 1;
        var transaction = Db.CreateTransaction();
        transaction.AddCondition(Condition.KeyNotExists(Keys.Script(created.Id)));
        _ = transaction.StringSetAsync(Keys.Script(created.Id), Serializer.Serialize(created));
        _ = transaction.SetAddAsync(Keys.ScriptIds, created.Id.ToString());
        if (!await transaction.ExecuteAsync().ConfigureAwait(false))
            throw new InvalidOperationException($"A script row with id '{row.Id}' already exists.");
        return created;
    }

    public async Task<TickerScriptRow> UpdateScriptRowAsync(TickerScriptRow row, long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        var current = await GetScriptRowAsync(row.Id, cancellationToken).ConfigureAwait(false);
        if (current == null || current.Version != expectedVersion) return null;
        var next = row.Copy();
        next.ApplicationNamespaceKey = Keys.Partition.StorageKey;
        next.Kind = current.Kind;
        next.CreatedAtUtc = current.CreatedAtUtc;
        next.UpdatedAtUtc = Clock.UtcNow;
        next.Version = expectedVersion + 1;
        var key = Keys.Script(row.Id);
        var transaction = Db.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(key, Serializer.Serialize(current)));
        _ = transaction.StringSetAsync(key, Serializer.Serialize(next));
        _ = transaction.SetAddAsync(Keys.ScriptIds, next.Id.ToString());
        return await transaction.ExecuteAsync().ConfigureAwait(false) ? next : null;
    }

    public async Task<bool> DeleteScriptRowAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var transaction = Db.CreateTransaction();
        var removed = transaction.KeyDeleteAsync(Keys.Script(id));
        _ = transaction.SetRemoveAsync(Keys.ScriptIds, id.ToString());
        if (!await transaction.ExecuteAsync().ConfigureAwait(false))
            return false;
        return await removed.ConfigureAwait(false);
    }

    public async Task<string> GetScriptStoreStampAsync(CancellationToken cancellationToken = default)
    {
        var rows = await Serializer.LoadAllFromSetAsync<TickerScriptRow>(Keys.ScriptIds, Keys.Script, cancellationToken)
            .ConfigureAwait(false);
        return TickerScriptStoreStamp.Compute(rows.Select(x => (x.Id, x.Version, x.UpdatedAtUtc)));
    }
}
