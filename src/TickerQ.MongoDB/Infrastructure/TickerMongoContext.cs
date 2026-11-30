using MongoDB.Bson;
using MongoDB.Driver;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Models;

namespace TickerQ.MongoDB.Infrastructure
{
    internal sealed class TickerMongoContext<TTimeTicker, TCronTicker> : ITickerMongoContext<TTimeTicker, TCronTicker>
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        public TickerMongoContext(IMongoDatabase database, string collectionPrefix)
        {
            Database = database;
            var prefix = collectionPrefix ?? string.Empty;
            TimeTickers = database.GetCollection<TTimeTicker>(prefix + "TimeTickers");
            CronTickers = database.GetCollection<TCronTicker>(prefix + "CronTickers");
            CronTickerOccurrences = database.GetCollection<CronTickerOccurrenceEntity<TCronTicker>>(prefix + "CronTickerOccurrences");
            TickerResults = database.GetCollection<BsonDocument>(prefix + "TickerResults");
            NodeFinalizations = database.GetCollection<BsonDocument>(prefix + "NodeFinalizationOutbox");
            WorkerRuns = database.GetCollection<BsonDocument>(prefix + "TickerQWorkerRuns");
            StoreMetadata = database.GetCollection<BsonDocument>(prefix + "StoreMetadata");
            Definitions = database.GetCollection<SavedTickerDefinition>(prefix + "TickerQDefinitions");
            SchedulePolicies = database.GetCollection<SchedulePolicy>(prefix + "SchedulePolicies");
            Promises = database.GetCollection<TickerPromiseStateRow>(prefix + "TickerQPromises");
            Scripts = database.GetCollection<TickerQ.Utilities.Scripting.TickerScriptRow>(prefix + "TickerQScripts");
        }

        public IMongoDatabase Database { get; }
        public IMongoCollection<TTimeTicker> TimeTickers { get; }
        public IMongoCollection<TCronTicker> CronTickers { get; }
        public IMongoCollection<CronTickerOccurrenceEntity<TCronTicker>> CronTickerOccurrences { get; }
        public IMongoCollection<BsonDocument> TickerResults { get; }
        public IMongoCollection<BsonDocument> NodeFinalizations { get; }
        public IMongoCollection<BsonDocument> StoreMetadata { get; }
        public IMongoCollection<BsonDocument> WorkerRuns { get; }
        public IMongoCollection<SavedTickerDefinition> Definitions { get; }
        public IMongoCollection<SchedulePolicy> SchedulePolicies { get; }
        public IMongoCollection<TickerPromiseStateRow> Promises { get; }
        public IMongoCollection<TickerQ.Utilities.Scripting.TickerScriptRow> Scripts { get; }
    }
}
