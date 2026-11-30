using TickerQ.MongoDB.Infrastructure;
using TickerQ.Tests.Shared;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;

namespace TickerQ.MongoDB.Tests;

/// <summary>Script and library rows in MongoDB, keyed by id alone, with the namespace filtered on every read.</summary>
[Collection("Mongo")]
public sealed class MongoScriptStoreTests(MongoTestFixture fixture) : ScriptStoreContract
{
    // Each test gets its own collections, shared by both namespaces as in production.
    private readonly TickerMongoContext<TimeTickerEntity, CronTickerEntity> _context =
        new(fixture.Database, $"script_{Guid.NewGuid():N}_"[..20]);

    [Fact]
    public async Task Worker_run_history_is_partitioned_and_fenced_across_replicas()
    {
        var partition = "worker-runs-" + Guid.NewGuid().ToString("N");
        await TickerQ.Tests.Shared.WorkerRunStoreContract.VerifyAsync(
            (IWorkerRunStore)await NewStoreAsync(partition), (IWorkerRunStore)await NewStoreAsync(partition),
            (IWorkerRunStore)await NewStoreAsync(partition + "-other"));
    }

    protected override Task<ITickerScriptStore> NewStoreAsync(string applicationNamespace)
    {
        var options = new SchedulerOptionsBuilder();
        options.BindRuntimeActivationScope(applicationNamespace, 1, false);
        return Task.FromResult<ITickerScriptStore>(
            new TickerMongoPersistenceProvider<TimeTickerEntity, CronTickerEntity>(_context, fixture.Clock, options));
    }
}
