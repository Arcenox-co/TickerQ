using MongoDB.Bson;
using MongoDB.Driver;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Models;

namespace TickerQ.MongoDB.Infrastructure
{
    internal interface ITickerMongoContext<TTimeTicker, TCronTicker>
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        IMongoDatabase Database { get; }
        IMongoCollection<TTimeTicker> TimeTickers { get; }
        IMongoCollection<TCronTicker> CronTickers { get; }
        IMongoCollection<CronTickerOccurrenceEntity<TCronTicker>> CronTickerOccurrences { get; }
        IMongoCollection<BsonDocument> TickerResults { get; }
        IMongoCollection<BsonDocument> NodeFinalizations { get; }
        IMongoCollection<BsonDocument> StoreMetadata { get; }
        IMongoCollection<BsonDocument> WorkerRuns { get; }
        IMongoCollection<SavedTickerDefinition> Definitions { get; }
        IMongoCollection<SchedulePolicy> SchedulePolicies { get; }
        IMongoCollection<TickerPromiseStateRow> Promises { get; }
        IMongoCollection<TickerQ.Utilities.Scripting.TickerScriptRow> Scripts { get; }
    }
}
