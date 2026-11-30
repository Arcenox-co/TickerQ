using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using TickerQ.Provider;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;

namespace TickerQ.Tests;

/// <summary>Script and library rows in the in-memory store. Each test uses its own namespaces, so no state is reset.</summary>
public sealed class InMemoryScriptStoreTests : TickerQ.Tests.Shared.ScriptStoreContract
{
    private sealed class Job : TimeTickerEntity<Job> { }
    private sealed class Cron : CronTickerEntity { }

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
        var scheduler = new SchedulerOptionsBuilder();
        scheduler.BindRuntimeActivationScope(applicationNamespace, 1, false);
        var clock = Substitute.For<ITickerClock>();
        clock.UtcNow.Returns(DateTime.UtcNow);
        var services = new ServiceCollection().AddSingleton(clock).AddSingleton(scheduler).BuildServiceProvider();
        return Task.FromResult<ITickerScriptStore>(new TickerInMemoryPersistenceProvider<Job, Cron>(services));
    }
}
