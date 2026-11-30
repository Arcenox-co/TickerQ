using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TickerQ.Caching.StackExchangeRedis.Infrastructure;
using TickerQ.Tests.Shared;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using static TickerQ.Caching.StackExchangeRedis.DependencyInjection.ServiceExtension;

namespace TickerQ.Caching.StackExchangeRedis.Tests.Infrastructure;

/// <summary>Script and library rows in Redis, whose keys carry the partition's hash tag.</summary>
[Collection("RedisRealScript")]
public sealed class RedisScriptStoreTests(RedisRealScriptFixture fixture) : ScriptStoreContract, IAsyncLifetime
{
    public Task InitializeAsync() => fixture.Db.ExecuteAsync("FLUSHALL");
    public Task DisposeAsync() => Task.CompletedTask;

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
        var options = new SchedulerOptionsBuilder { NodeIdentifier = applicationNamespace };
        options.BindRuntimeActivationScope(applicationNamespace, 1, false);
        var clock = Substitute.For<ITickerClock>();
        clock.UtcNow.Returns(DateTime.UtcNow);
        return Task.FromResult<ITickerScriptStore>(new TickerRedisPersistenceProvider<TimeTickerEntity, CronTickerEntity>(
            fixture.Db, clock, options,
            new TickerQRedisOptionBuilder { JsonSerializerContext = TestJsonSerializerContext.Default },
            NullLogger<TickerRedisPersistenceProvider<TimeTickerEntity, CronTickerEntity>>.Instance));
    }
}
