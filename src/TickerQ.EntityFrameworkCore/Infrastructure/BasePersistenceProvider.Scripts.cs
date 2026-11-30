using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TickerQ.EntityFrameworkCore.DbContextFactory;
using TickerQ.EntityFrameworkCore.Entities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Scripting;

namespace TickerQ.EntityFrameworkCore.Infrastructure;

internal abstract partial class BasePersistenceProvider<TDbContext, TTimeTicker, TCronTicker> : ITickerScriptStore
    where TDbContext : DbContext
    where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    where TCronTicker : CronTickerEntity, new()
{
    public async Task<IReadOnlyList<TickerScriptRow>> ListScriptRowsAsync(CancellationToken cancellationToken = default)
    {
        using var session = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, cancellationToken).ConfigureAwait(false);
        var rows = await session.Context.Set<TickerQScriptEntity>().AsNoTracking()
            .Where(x => x.ApplicationNamespaceKey == _runtimePartitionKey)
            .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToScriptRow).ToArray();
    }

    public async Task<TickerScriptRow> GetScriptRowAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var session = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, cancellationToken).ConfigureAwait(false);
        var row = await session.Context.Set<TickerQScriptEntity>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.ApplicationNamespaceKey == _runtimePartitionKey && x.Id == id, cancellationToken)
            .ConfigureAwait(false);
        return row == null ? null : ToScriptRow(row);
    }

    public async Task<TickerScriptRow> CreateScriptRowAsync(TickerScriptRow row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        using var session = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;
        var entity = new TickerQScriptEntity
        {
            Id = row.Id,
            ApplicationNamespaceKey = _runtimePartitionKey,
            Kind = row.Kind,
            Name = row.Name,
            StateJson = row.StateJson,
            CreatedAtUtc = row.CreatedAtUtc == default ? now : row.CreatedAtUtc,
            UpdatedAtUtc = now,
            Version = 1,
        };
        session.Context.Set<TickerQScriptEntity>().Add(entity);
        try
        {
            await session.Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            throw new InvalidOperationException($"A script row with id '{row.Id}' already exists.", ex);
        }
        return ToScriptRow(entity);
    }

    public async Task<TickerScriptRow> UpdateScriptRowAsync(TickerScriptRow row, long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        using var session = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;
        var changed = await session.Context.Set<TickerQScriptEntity>()
            .Where(x => x.ApplicationNamespaceKey == _runtimePartitionKey && x.Id == row.Id && x.Version == expectedVersion)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Name, row.Name)
                .SetProperty(x => x.StateJson, row.StateJson)
                .SetProperty(x => x.UpdatedAtUtc, now)
                .SetProperty(x => x.Version, expectedVersion + 1), cancellationToken).ConfigureAwait(false);
        if (changed != 1)
            return null;
        var next = row.Copy();
        next.ApplicationNamespaceKey = _runtimePartitionKey;
        next.UpdatedAtUtc = now;
        next.Version = expectedVersion + 1;
        return next;
    }

    public async Task<bool> DeleteScriptRowAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var session = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, cancellationToken).ConfigureAwait(false);
        var deleted = await session.Context.Set<TickerQScriptEntity>()
            .Where(x => x.ApplicationNamespaceKey == _runtimePartitionKey && x.Id == id)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return deleted > 0;
    }

    public async Task<string> GetScriptStoreStampAsync(CancellationToken cancellationToken = default)
    {
        using var session = await DbContextLease<TDbContext>.CreateAsync(_serviceProvider, cancellationToken).ConfigureAwait(false);
        var heads = await session.Context.Set<TickerQScriptEntity>().AsNoTracking()
            .Where(x => x.ApplicationNamespaceKey == _runtimePartitionKey)
            .Select(x => new { x.Id, x.Version, x.UpdatedAtUtc })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return TickerScriptStoreStamp.Compute(heads.Select(x => (x.Id, x.Version, x.UpdatedAtUtc)));
    }

    private static TickerScriptRow ToScriptRow(TickerQScriptEntity row) => new()
    {
        Id = row.Id, ApplicationNamespaceKey = row.ApplicationNamespaceKey, Kind = row.Kind, Name = row.Name,
        StateJson = row.StateJson, CreatedAtUtc = row.CreatedAtUtc, UpdatedAtUtc = row.UpdatedAtUtc, Version = row.Version,
    };
}
