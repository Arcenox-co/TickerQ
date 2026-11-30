using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using TickerQ.Utilities;
using TickerQ.Utilities.Interfaces;

namespace TickerQ.EntityFrameworkCore.Tests.Infrastructure;

/// <summary>Script and library rows on the relational scripts table, here on SQLite.</summary>
public sealed class EfScriptStoreTests : TickerQ.Tests.Shared.ScriptStoreContract, IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<TestTickerQDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<TestTickerQDbContext>().UseSqlite(_connection).Options;
        await using var db = new TestTickerQDbContext(_options);
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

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
        scheduler.BindRuntimeActivationScope(applicationNamespace, 0, schedulerEnabled: false);
        var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<TestTickerQDbContext>>(new PooledDbContextFactory<TestTickerQDbContext>(_options))
            .BuildServiceProvider();
        var clock = Substitute.For<ITickerClock>();
        clock.UtcNow.Returns(DateTime.UtcNow);
        return Task.FromResult<ITickerScriptStore>(
            new TestableProvider(services, clock, scheduler, Substitute.For<ITickerQRedisContext>()));
    }
}
