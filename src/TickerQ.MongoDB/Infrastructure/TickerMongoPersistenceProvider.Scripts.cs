using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Scripting;

namespace TickerQ.MongoDB.Infrastructure;

internal sealed partial class TickerMongoPersistenceProvider<TTimeTicker, TCronTicker> : ITickerScriptStore
    where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    where TCronTicker : CronTickerEntity, new()
{
    private FilterDefinition<TickerScriptRow> ScriptInPartition(Guid id)
        => Builders<TickerScriptRow>.Filter.And(
            Builders<TickerScriptRow>.Filter.Eq(x => x.ApplicationNamespaceKey, _runtimePartitionKey),
            Builders<TickerScriptRow>.Filter.Eq(x => x.Id, id));

    public async Task<IReadOnlyList<TickerScriptRow>> ListScriptRowsAsync(CancellationToken cancellationToken = default)
        => await _context.Scripts
            .Find(Builders<TickerScriptRow>.Filter.Eq(x => x.ApplicationNamespaceKey, _runtimePartitionKey))
            .SortBy(x => x.CreatedAtUtc).ThenBy(x => x.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<TickerScriptRow> GetScriptRowAsync(Guid id, CancellationToken cancellationToken = default)
        => _context.Scripts.Find(ScriptInPartition(id)).FirstOrDefaultAsync(cancellationToken);

    public async Task<TickerScriptRow> CreateScriptRowAsync(TickerScriptRow row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        var now = _clock.UtcNow;
        var created = row.Copy();
        created.ApplicationNamespaceKey = _runtimePartitionKey;
        created.CreatedAtUtc = created.CreatedAtUtc == default ? now : created.CreatedAtUtc;
        created.UpdatedAtUtc = now;
        created.Version = 1;
        try
        {
            await _context.Scripts.InsertOneAsync(created, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (MongoWriteException exception) when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            throw new InvalidOperationException($"A script row with id '{row.Id}' already exists.", exception);
        }
        return created;
    }

    public Task<TickerScriptRow> UpdateScriptRowAsync(TickerScriptRow row, long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        var filter = ScriptInPartition(row.Id) & Builders<TickerScriptRow>.Filter.Eq(x => x.Version, expectedVersion);
        var update = Builders<TickerScriptRow>.Update
            .Set(x => x.Name, row.Name).Set(x => x.StateJson, row.StateJson)
            .Set(x => x.UpdatedAtUtc, _clock.UtcNow).Set(x => x.Version, expectedVersion + 1);
        return _context.Scripts.FindOneAndUpdateAsync(filter, update,
            new FindOneAndUpdateOptions<TickerScriptRow> { ReturnDocument = ReturnDocument.After }, cancellationToken);
    }

    public async Task<bool> DeleteScriptRowAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await _context.Scripts.DeleteOneAsync(ScriptInPartition(id), cancellationToken).ConfigureAwait(false);
        return result.DeletedCount > 0;
    }

    public async Task<string> GetScriptStoreStampAsync(CancellationToken cancellationToken = default)
    {
        var heads = await _context.Scripts
            .Find(Builders<TickerScriptRow>.Filter.Eq(x => x.ApplicationNamespaceKey, _runtimePartitionKey))
            .Project(x => new { x.Id, x.Version, x.UpdatedAtUtc })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return TickerScriptStoreStamp.Compute(heads.Select(x => (x.Id, x.Version, x.UpdatedAtUtc)));
    }
}
