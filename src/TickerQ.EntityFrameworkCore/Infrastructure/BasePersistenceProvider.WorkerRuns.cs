using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using Microsoft.EntityFrameworkCore;
using TickerQ.EntityFrameworkCore.DbContextFactory;
using TickerQ.EntityFrameworkCore.Entities;

namespace TickerQ.EntityFrameworkCore.Infrastructure;

internal abstract partial class BasePersistenceProvider<TDbContext, TTimeTicker, TCronTicker> : IWorkerRunStore
    where TDbContext : DbContext
    where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    where TCronTicker : CronTickerEntity, new()
{
    public async Task<WorkerRunRecord> ReadWorkerRunAsync(string key, CancellationToken ct)
    {
        using var lease = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, ct);
        return await lease.Context.Set<WorkerRunEntity>().AsNoTracking()
            .Where(x => x.ApplicationNamespaceKey == _runtimePartitionKey && x.Key == key)
            .Select(x => new WorkerRunRecord(x.Version, x.StateJson)).SingleOrDefaultAsync(ct);
    }

    public async Task<bool> WriteWorkerRunAsync(string key, long version, string json, CancellationToken ct)
    {
        using var lease = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, ct);
        var rows = lease.Context.Set<WorkerRunEntity>();
        var target = rows.Where(x => x.ApplicationNamespaceKey == _runtimePartitionKey && x.Key == key);
        if (version != 0)
            return await target.Where(x => x.Version == version).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.StateJson, json).SetProperty(x => x.Version, version + 1), ct) == 1;
        rows.Add(new WorkerRunEntity { ApplicationNamespaceKey = _runtimePartitionKey, Key = key, Version = 1, StateJson = json });
        try { await lease.Context.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException)
        {
            if (await target.AnyAsync(ct)) return false;
            throw;
        }
    }
}
