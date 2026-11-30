using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using StackExchange.Redis;

namespace TickerQ.Caching.StackExchangeRedis.Infrastructure;

internal sealed partial class TickerRedisPersistenceProvider<TTimeTicker, TCronTicker> : IWorkerRunStore
    where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    where TCronTicker : CronTickerEntity, new()
{
    public async Task<WorkerRunRecord> ReadWorkerRunAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var values = await Db.HashGetAsync(Keys.WorkerRun(key), new RedisValue[] { "version", "state" });
        return values[0].IsNull ? null : new WorkerRunRecord((long)values[0], (string)values[1]);
    }

    public async Task<bool> WriteWorkerRunAsync(string key, long version, string json, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = Keys.WorkerRun(key);
        var tx = Db.CreateTransaction();
        tx.AddCondition(version == 0 ? Condition.KeyNotExists(id) : Condition.HashEqual(id, "version", version));
        _ = tx.HashSetAsync(id, new[] { new HashEntry("version", version + 1), new HashEntry("state", json) });
        return await tx.ExecuteAsync();
    }
}
