using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using MongoDB.Driver;
using MongoDB.Bson;

namespace TickerQ.MongoDB.Infrastructure;

internal sealed partial class TickerMongoPersistenceProvider<TTimeTicker, TCronTicker> : IWorkerRunStore
    where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    where TCronTicker : CronTickerEntity, new()
{
    public async Task<WorkerRunRecord> ReadWorkerRunAsync(string key, CancellationToken ct)
    {
        var row = await _context.WorkerRuns.Find(new BsonDocument("_id", _runtimePartitionKey + "/" + key)).FirstOrDefaultAsync(ct);
        return row == null ? null : new WorkerRunRecord(row["version"].AsInt64, row["state"].AsString);
    }

    public async Task<bool> WriteWorkerRunAsync(string key, long version, string json, CancellationToken ct)
    {
        var id = _runtimePartitionKey + "/" + key;
        var row = new BsonDocument { { "_id", id }, { "version", version + 1 }, { "state", json } };
        if (version != 0)
            return (await _context.WorkerRuns.ReplaceOneAsync(
                new BsonDocument { { "_id", id }, { "version", version } }, row, cancellationToken: ct)).MatchedCount == 1;
        try { await _context.WorkerRuns.InsertOneAsync(row, cancellationToken: ct); return true; }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey) { return false; }
    }
}
