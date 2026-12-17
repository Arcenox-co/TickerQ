using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

using NSubstitute;

using TickerQ.EntityFrameworkCore.Configurations;
using TickerQ.EntityFrameworkCore.Entities;
using TickerQ.EntityFrameworkCore.Infrastructure;
using TickerQ.Utilities;
using TickerQ.Utilities.Cluster;
using TickerQ.Utilities.DashboardDtos;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Infrastructure;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models;

namespace TickerQ.EntityFrameworkCore.Tests.Infrastructure;

#region Test Helpers

/// <summary>
/// Test DbContext that bypasses the TickerQEfCoreOptionBuilder service resolution
/// by directly applying entity configurations in OnModelCreating.
/// </summary>
public class TestTickerQDbContext : DbContext
{
    public TestTickerQDbContext(DbContextOptions<TestTickerQDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new TimeTickerConfigurations<TimeTickerEntity>("ticker"));
        modelBuilder.ApplyConfiguration(new CronTickerConfigurations<CronTickerEntity>("ticker"));
        modelBuilder.ApplyConfiguration(new CronTickerOccurrenceConfigurations<CronTickerEntity>("ticker"));
        modelBuilder.ApplyConfiguration(new TimeTickerResultConfigurations<TimeTickerEntity>("ticker"));
        modelBuilder.ApplyConfiguration(new CronTickerOccurrenceResultConfigurations<CronTickerEntity>("ticker"));
        modelBuilder.ApplyConfiguration(new NodeFinalizationOutboxConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new TickerQStoreMetadataConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new TickerQNodeConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new TickerQControlCommandConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new IntegrationSettingsConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new TickerQDefinitionConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new SchedulePolicyConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new TickerQPromiseConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new TickerQScriptConfigurations("ticker"));
        modelBuilder.ApplyConfiguration(new WorkerRunConfiguration("ticker"));
        // Manual mapping must apply the provider conventions too (a no-op except on Oracle).
        TickerProviderModelConventions.Apply(modelBuilder, Database.ProviderName);
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>
/// Concrete subclass that exposes TickerEfCorePersistenceProvider for testing.
/// This is needed because TickerEfCorePersistenceProvider is internal.
/// </summary>
internal class TestableProvider : TickerEfCorePersistenceProvider<TestTickerQDbContext, TimeTickerEntity, CronTickerEntity>
{
    internal Func<TestTickerQDbContext, IReadOnlyCollection<Guid>, CancellationToken, Task>?
        AfterExplicitTimeTickerDeleteDiscoveryAsync { get; set; }

    public TestableProvider(
        IServiceProvider serviceProvider,
        ITickerClock clock,
        SchedulerOptionsBuilder optionsBuilder,
        ITickerQRedisContext redisContext)
        : base(serviceProvider, clock, optionsBuilder, redisContext)
    {
    }

    protected internal override Task OnExplicitTimeTickerDeleteDiscoveredForTestAsync(
        TestTickerQDbContext dbContext, IReadOnlyCollection<Guid> discoveredIds,
        CancellationToken cancellationToken)
        => AfterExplicitTimeTickerDeleteDiscoveryAsync?.Invoke(
            dbContext, discoveredIds, cancellationToken) ?? Task.CompletedTask;
}

#endregion

public class EfCorePersistenceProviderTests : IAsyncLifetime
{
    private SqliteConnection _connection;
    private TestTickerQDbContext _seedContext;
    private DbContextOptions<TestTickerQDbContext> _options;
    private TestableProvider _provider;
    private ITickerClock _clock;
    private ITickerQRedisContext _redisContext;
    private const string LogicalNodeId = "test-node-1";
    private string NodeId;
    private DateTime _fixedNow;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();

        _fixedNow = new DateTime(2025, 6, 15, 12, 0, 0, DateTimeKind.Utc);

        _clock = Substitute.For<ITickerClock>();
        _clock.UtcNow.Returns(_fixedNow);

        _redisContext = Substitute.For<ITickerQRedisContext>();
        _redisContext.HasRedisConnection.Returns(false);
        // Make GetOrSetArrayAsync call the factory directly (bypass cache)
        _redisContext.GetOrSetArrayAsync(
            Arg.Any<string>(),
            Arg.Any<Func<CancellationToken, Task<CronTickerEntity[]>>>(),
            Arg.Any<TimeSpan?>(),
            Arg.Any<CancellationToken>()
        ).Returns(callInfo =>
        {
            var factory = callInfo.ArgAt<Func<CancellationToken, Task<CronTickerEntity[]>>>(1);
            return factory(CancellationToken.None);
        });

        _options = new DbContextOptionsBuilder<TestTickerQDbContext>()
            .UseSqlite(_connection)
            .Options;

        _seedContext = new TestTickerQDbContext(_options);
        await _seedContext.Database.EnsureCreatedAsync();

        var schedulerOptions = new SchedulerOptionsBuilder { NodeIdentifier = LogicalNodeId };
        NodeId = schedulerOptions.ExecutionOwnerId;

        var services = new ServiceCollection();
        services.AddSingleton<IDbContextFactory<TestTickerQDbContext>>(
            new PooledDbContextFactory<TestTickerQDbContext>(_options));
        var serviceProvider = services.BuildServiceProvider();

        _provider = new TestableProvider(serviceProvider, _clock, schedulerOptions, _redisContext);
    }

    public async Task DisposeAsync()
    {
        await _seedContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Acquisition_batches_bound_roots_keep_complete_children_and_leave_remaining_work_eligible(
        bool overdue, bool fallback)
    {
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<TestTickerQDbContext>>(new PooledDbContextFactory<TestTickerQDbContext>(_options))
            .BuildServiceProvider();
        var options = new SchedulerOptionsBuilder { AcquisitionBatchSize = 2, FallbackBatchSize = 2 };
        var bounded = new TestableProvider(services, _clock, options, _redisContext);
        var roots = Enumerable.Range(0, 5).Select(i => new TimeTickerEntity
        {
            Function = "batch-root", ExecutionTime = _fixedNow.AddMilliseconds(overdue ? -5000 : 500),
            Children = [new TimeTickerEntity { Function = "batch-child",
                Children = [new TimeTickerEntity { Function = "batch-leaf" }] }]
        }).ToArray();
        await bounded.AddTimeTickers(roots, CancellationToken.None);
        var seen = new HashSet<Guid>();
        for (var batch = 0; batch < 3; batch++)
        {
            var rows = fallback
                ? (await ToListAsync(bounded.QueueTimedOutTimeTickers(CancellationToken.None))).ToArray()
                : await bounded.GetEarliestTimeTickers(CancellationToken.None);
            Assert.Equal(batch < 2 ? 2 : 1, rows.Length);
            Assert.All(rows, row =>
            {
                Assert.True(seen.Add(row.Id));
                Assert.Single(Assert.Single(row.Children).Children);
            });
            if (!fallback)
            {
                var requested = new[] { Guid.NewGuid(), rows[0].Id, rows[0].Id }
                    .Concat(rows.Skip(1).Select(x => x.Id)).Concat(roots.Select(x => x.Id)).ToArray();
                Assert.Equal(rows.Length, (await bounded.AcquireImmediateTimeTickersAsync(requested)).Length);
            }
            using var verify = CreateVerifyContext();
            Assert.Equal(5 - seen.Count, await verify.Set<TimeTickerEntity>()
                .CountAsync(x => x.ParentId == null && x.Status == TickerStatus.Idle));
        }
        Assert.Equal(5, seen.Count);
    }

    [Fact]
    public async Task Wakeup_probe_only_reports_unclaimed_roots_in_the_current_partition_and_window()
    {
        var probe = (ITimeTickerWakeupProbe)_provider;
        var foreign = CreateTimeTicker(executionTime: _fixedNow);
        foreign.ApplicationNamespaceKey = "different-application";
        var completed = CreateTimeTicker(executionTime: _fixedNow, status: TickerStatus.Done);
        var child = CreateTimeTicker(executionTime: _fixedNow);
        child.ParentId = completed.Id;
        var ready = CreateTimeTicker(executionTime: _fixedNow.AddSeconds(1));
        await SeedTimeTickers(foreign, completed, child, ready,
            CreateTimeTicker(executionTime: _fixedNow, status: TickerStatus.Queued,
                lockHolder: "peer", lockedAt: _fixedNow),
            CreateTimeTicker(executionTime: _fixedNow.AddMinutes(1)));

        Assert.Null(await probe.FindUnclaimedTimeTickerAsync(_fixedNow, CancellationToken.None));
        Assert.Equal(ready.ExecutionTime,
            await probe.FindUnclaimedTimeTickerAsync(_fixedNow.AddSeconds(1), CancellationToken.None));
        using var verify = CreateVerifyContext();
        var row = await verify.Set<TimeTickerEntity>().SingleAsync(x => x.Id == ready.Id);
        Assert.Equal(TickerStatus.Idle, row.Status);
        Assert.Null(row.LockHolder);
        Assert.Null(row.AcquisitionToken);
    }

    [Fact]
    public void SchedulerOptions_SameLogicalNode_UsesDistinctExecutionOwners()
    {
        var first = new SchedulerOptionsBuilder { NodeIdentifier = LogicalNodeId };
        var second = new SchedulerOptionsBuilder { NodeIdentifier = LogicalNodeId };

        Assert.Equal(first.NodeIdentifier, second.NodeIdentifier);
        Assert.NotEqual(first.ExecutionOwnerId, second.ExecutionOwnerId);
        Assert.StartsWith($"{LogicalNodeId}:{Environment.ProcessId}:", first.ExecutionOwnerId);
    }

    [Fact]
    public async Task SameLogicalNode_SecondProviderCannotReleaseLiveSiblingOwnership()
    {
        var ticker = CreateTimeTicker(status: TickerStatus.Idle);
        await SeedTimeTickers(ticker);
        await _provider.AcquireImmediateTimeTickersAsync([ticker.Id], CancellationToken.None);

        var secondOptions = new SchedulerOptionsBuilder { NodeIdentifier = LogicalNodeId };
        Assert.NotEqual(NodeId, secondOptions.ExecutionOwnerId);
        var services = new ServiceCollection();
        services.AddSingleton<IDbContextFactory<TestTickerQDbContext>>(
            new PooledDbContextFactory<TestTickerQDbContext>(_options));
        using var secondServiceProvider = services.BuildServiceProvider();
        var secondProvider = new TestableProvider(secondServiceProvider, _clock, secondOptions, _redisContext);

        await secondProvider.ReleaseDeadNodeTimeTickerResources(secondOptions.ExecutionOwnerId, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal(NodeId, persisted.LockHolder);
    }

    [Fact]
    public void EfProvider_SupportsLeaseBasedRecovery()
        => Assert.True(_provider.SupportsLeaseBasedRecovery);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CronExpressionCache_AndNullCacheFallback_ExcludePausedOrDisabledSchedules(bool nullCacheResult)
    {
        var active = CreateCronTicker(function: "active");
        var paused = CreateCronTicker(function: "paused");
        paused.IsSystemPaused = true;
        var disabled = CreateCronTicker(function: "disabled");
        disabled.IsEnabled = false;
        _seedContext.AddRange(active, paused, disabled);
        await _seedContext.SaveChangesAsync();
        if (nullCacheResult)
            _redisContext.GetOrSetArrayAsync(Arg.Any<string>(),
                Arg.Any<Func<CancellationToken, Task<CronTickerEntity[]>>>(),
                Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<CronTickerEntity[]>(null!));

        var expressions = await _provider.GetAllCronTickerExpressions();

        Assert.Equal(active.Id, Assert.Single(expressions).Id);
    }

    [Fact]
    public async Task Dashboard_node_filter_composes_with_status_search_and_paging_across_job_lists()
    {
        var local = CreateTimeTicker(function: "Report", status: TickerStatus.Done);
        var remote = CreateTimeTicker(function: "Report@worker", status: TickerStatus.Done);
        var sibling = CreateTimeTicker(function: "Report@worker-2", status: TickerStatus.Done);
        var child = CreateChainChild(TickerStatus.Done, "Report@worker");
        child.ParentId = local.Id;
        foreach (var row in new[] { local, remote, sibling, child }) row.ExecutedAt = _fixedNow;
        await SeedTimeTickers(local, remote, sibling, child);

        var first = CreateCronTicker(function: "A.Report@worker");
        var second = CreateCronTicker(function: "B.Report@worker");
        var other = CreateCronTicker(function: "Report@worker-2");
        await SeedCronTickers(first, second, other);
        var oldRun = CreateCronOccurrence(first.Id, executionTime: _fixedNow.AddHours(-1), status: TickerStatus.Done);
        oldRun.ExecutedAt = _fixedNow.AddHours(-1);
        var failed = CreateCronOccurrence(first.Id, status: TickerStatus.Failed);
        var done = CreateCronOccurrence(second.Id, status: TickerStatus.Done);
        var siblingRun = CreateCronOccurrence(other.Id, status: TickerStatus.Done);
        foreach (var run in new[] { failed, done, siblingRun }) run.ExecutedAt = _fixedNow;
        _seedContext.AddRange(oldRun, failed, done, siblingRun);
        await _seedContext.SaveChangesAsync();
        var dashboard = new TickerDashboardDataService<TimeTickerEntity, CronTickerEntity>(_provider);

        var times = await dashboard.GetTimeTickersFlatAsync(new TimeTickerQueryFilter
            { WorkerName = "WORKER", Search = "Report", Statuses = [TickerStatus.Done], PageSize = 1 });
        Assert.Equal(1, times.TotalCount);
        Assert.Equal(remote.Id, Assert.Single(times.Items).Id);
        var scheduler = await dashboard.GetTimeTickersFlatAsync(new TimeTickerQueryFilter { WorkerName = "" });
        Assert.Equal(local.Id, Assert.Single(scheduler.Items).Id);
        Assert.Equal(3, (await dashboard.GetTimeTickersFlatAsync(new TimeTickerQueryFilter())).TotalCount);

        var cron = await dashboard.GetCronTickersFlatAsync(new CronTickerQueryFilter
            { WorkerName = "worker", LastRunStatuses = [TickerStatus.Done], PageSize = 1, SortBy = "functionname" });
        Assert.Equal(1, cron.TotalCount);
        Assert.Equal(second.Id, Assert.Single(cron.Items).Id);

        var filter = new ExecutionQueryFilter { WorkerName = "worker", Statuses = [TickerStatus.Done], Search = "Report" };
        var runs = await dashboard.GetExecutionsFlatAsync(filter);
        Assert.Equal(3, runs.TotalCount);
        Assert.Equal(new[] { remote.Id, oldRun.Id, done.Id }.Order(), runs.Items.Select(x => x.Id).Order());
        filter.PageSize = 1;
        filter.PageNumber = 2;
        var next = await dashboard.GetExecutionsFlatAsync(filter);
        Assert.Single(next.Items);
        Assert.Equal(3, next.TotalCount);
        filter.WorkerName = "missing";
        Assert.Equal(0, (await dashboard.GetExecutionsFlatAsync(filter)).TotalCount);
    }

    [Theory]
    [InlineData("Billing.Report")]
    [InlineData("Billing.Report@east")]
    public async Task Dashboard_function_picker_filters_the_exact_registration_on_all_job_lists(string selected)
    {
        string[] keys = ["Billing.Report", "Billing.Report@east", "Billing.Report@east-2", "LateBilling.Report@east"];
        foreach (var key in keys)
        {
            var ticker = CreateTimeTicker(function: key, status: TickerStatus.Done);
            ticker.ExecutedAt = _fixedNow;
            var cron = CreateCronTicker(function: key);
            var run = CreateCronOccurrence(cron.Id, status: TickerStatus.Done);
            run.ExecutedAt = _fixedNow;
            _seedContext.AddRange(ticker, cron, run);
        }
        await _seedContext.SaveChangesAsync();
        var dashboard = new TickerDashboardDataService<TimeTickerEntity, CronTickerEntity>(_provider);

        var times = await dashboard.GetTimeTickersFlatAsync(new TimeTickerQueryFilter { FunctionKey = selected });
        var schedules = await dashboard.GetCronTickersFlatAsync(new CronTickerQueryFilter { FunctionKey = selected });
        var runs = await dashboard.GetExecutionsFlatAsync(new ExecutionQueryFilter { FunctionKey = selected });
        Assert.Equal(selected, Assert.Single(times.Items).FunctionName);
        Assert.Equal(selected, Assert.Single(schedules.Items).FunctionName);
        Assert.Equal(2, runs.TotalCount);
        Assert.All(runs.Items, item => Assert.Equal(selected, item.FunctionName));

        var partial = await dashboard.GetTimeTickersFlatAsync(new TimeTickerQueryFilter { FunctionName = "Billing.Report" });
        Assert.Equal(keys.Length, partial.TotalCount);
    }

    private TestTickerQDbContext CreateVerifyContext() => new(_options);

    #region Helper Methods

    private TimeTickerEntity CreateTimeTicker(
        Guid? id = null,
        DateTime? executionTime = null,
        TickerStatus status = TickerStatus.Idle,
        string function = "TestFunction",
        string lockHolder = null,
        DateTime? lockedAt = null,
        DateTime? updatedAt = null)
    {
        return new TimeTickerEntity
        {
            Id = id ?? Guid.NewGuid(),
            Function = function,
            ExecutionTime = executionTime ?? _fixedNow.AddMinutes(5),
            Status = status,
            LockHolder = lockHolder,
            LockedAt = lockedAt,
            CreatedAt = _fixedNow.AddHours(-1),
            UpdatedAt = updatedAt ?? _fixedNow.AddHours(-1),
            Request = Array.Empty<byte>()
        };
    }

    private TimeTickerEntity CreateChainChild(
        TickerStatus status = TickerStatus.Idle, string function = "TestFunction")
    {
        var child = CreateTimeTicker(status: status, function: function);
        child.ExecutionTime = null;
        return child;
    }

    private CronTickerEntity CreateCronTicker(
        Guid? id = null,
        string function = "TestCronFunction",
        string expression = "*/5 * * * *")
    {
        return new CronTickerEntity
        {
            Id = id ?? Guid.NewGuid(),
            Function = function,
            Expression = expression,
            CreatedAt = _fixedNow.AddHours(-1),
            UpdatedAt = _fixedNow.AddHours(-1),
            Request = Array.Empty<byte>()
        };
    }

    private CronTickerOccurrenceEntity<CronTickerEntity> CreateCronOccurrence(
        Guid cronTickerId,
        Guid? id = null,
        DateTime? executionTime = null,
        TickerStatus status = TickerStatus.Idle,
        string lockHolder = null,
        DateTime? lockedAt = null,
        DateTime? updatedAt = null)
    {
        return new CronTickerOccurrenceEntity<CronTickerEntity>
        {
            Id = id ?? Guid.NewGuid(),
            CronTickerId = cronTickerId,
            ExecutionTime = executionTime ?? _fixedNow.AddMinutes(5),
            Status = status,
            LockHolder = lockHolder,
            LockedAt = lockedAt,
            CreatedAt = _fixedNow.AddHours(-1),
            UpdatedAt = updatedAt ?? _fixedNow.AddHours(-1)
        };
    }

    private async Task SeedTimeTickers(params TimeTickerEntity[] tickers)
    {
        _seedContext.Set<TimeTickerEntity>().AddRange(tickers);
        await _seedContext.SaveChangesAsync();
        DetachAll();
    }

    private async Task SeedCronTickers(params CronTickerEntity[] tickers)
    {
        _seedContext.Set<CronTickerEntity>().AddRange(tickers);
        await _seedContext.SaveChangesAsync();
        DetachAll();
    }

    private async Task SeedCronOccurrences(params CronTickerOccurrenceEntity<CronTickerEntity>[] occurrences)
    {
        _seedContext.Set<CronTickerOccurrenceEntity<CronTickerEntity>>().AddRange(occurrences);
        await _seedContext.SaveChangesAsync();
        DetachAll();
    }

    private void DetachAll()
    {
        foreach (var entry in _seedContext.ChangeTracker.Entries().ToList())
            entry.State = EntityState.Detached;
    }

    private async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source)
            list.Add(item);
        return list;
    }

    #endregion

    [Fact]
    public async Task AddTimeTickers_FlatThreeLevelChain_PersistsTrueRootIdentity()
    {
        var root = CreateTimeTicker();
        var child = CreateTimeTicker();
        child.ParentId = root.Id;
        var grandchild = CreateTimeTicker();
        grandchild.ParentId = child.Id;

        Assert.Equal(3, await _provider.AddTimeTickers([grandchild, root, child], CancellationToken.None));

        await using var verify = CreateVerifyContext();
        var persisted = await verify.Set<TimeTickerEntity>().AsNoTracking().ToDictionaryAsync(x => x.Id);
        Assert.Equal(root.Id, persisted[root.Id].ChainRootId);
        Assert.Equal(root.Id, persisted[child.Id].ChainRootId);
        Assert.Equal(root.Id, persisted[grandchild.Id].ChainRootId);
    }

    [Fact]
    public async Task RepairTimeTickerChains_PersistsRootGeneration_AndRejectsMalformedBeforeMutation()
    {
        var generation = Guid.NewGuid();
        var root = CreateTimeTicker(function: "repair-root");
        root.ChainRootId = Guid.NewGuid();
        root.ChainGeneration = generation;
        var child = CreateTimeTicker(function: "repair-child");
        child.ParentId = root.Id;
        child.ChainRootId = child.Id;
        child.ChainGeneration = Guid.NewGuid();
        await SeedTimeTickers(child, root);
        DetachAll();

        Assert.Equal(new TimeTickerChainRepairResult(2, 2, 0),
            await _provider.RepairTimeTickerChainsAsync());

        await using (var verify = CreateVerifyContext())
        {
            var persisted = await verify.Set<TimeTickerEntity>().AsNoTracking().ToDictionaryAsync(x => x.Id);
            Assert.Equal((root.Id, generation),
                (persisted[root.Id].ChainRootId, persisted[root.Id].ChainGeneration));
            Assert.Equal((root.Id, generation),
                (persisted[child.Id].ChainRootId, persisted[child.Id].ChainGeneration));
        }

        var orphan = CreateTimeTicker(function: "repair-orphan");
        orphan.ParentId = Guid.NewGuid();
        orphan.ChainRootId = Guid.NewGuid();
        await _seedContext.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
        await SeedTimeTickers(orphan);
        await _seedContext.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON");
        DetachAll();
        var rootBefore = root.Id;

        var error = await Assert.ThrowsAsync<TimeTickerChainRepairException>(
            () => _provider.RepairTimeTickerChainsAsync());
        Assert.Equal(TimeTickerChainMalformedKind.Orphan, error.Kind);
        await using var afterFailure = CreateVerifyContext();
        Assert.Equal(rootBefore, (await afterFailure.Set<TimeTickerEntity>()
            .AsNoTracking().SingleAsync(x => x.Id == root.Id)).ChainRootId);
    }

    [Fact]
    public async Task AddTimeTickers_FlatBatchWithOrphan_RejectsWithoutPersistence()
    {
        var orphan = CreateTimeTicker();
        orphan.ParentId = Guid.NewGuid();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _provider.AddTimeTickers([orphan], CancellationToken.None));

        await using var verify = CreateVerifyContext();
        Assert.Empty(await verify.Set<TimeTickerEntity>().AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task AddTimeTickers_FlatBatchWithParentCycle_RejectsWithoutPersistence()
    {
        var first = CreateTimeTicker();
        var second = CreateTimeTicker();
        first.ParentId = second.Id;
        second.ParentId = first.Id;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _provider.AddTimeTickers([first, second], CancellationToken.None));

        await using var verify = CreateVerifyContext();
        Assert.Empty(await verify.Set<TimeTickerEntity>().AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task ReplaceTimeTickerChainAsync_WhenReplacementInsertFails_OriginalAggregateRemainsUnchanged()
    {
        var root = CreateTimeTicker(function: "OriginalRoot");
        root.Description = "root-description";
        root.Request = System.Text.Encoding.UTF8.GetBytes("{\"message\":\"héllo\"}");
        root.Retries = 3;
        root.RetryIntervals = [5, 13, 21];
        root.OnStale = StaleAction.Restart;
        root.TimeoutSeconds = 47;
        root.RunCondition = RunCondition.OnSuccess;

        var child = CreateTimeTicker(function: "OriginalChild");
        child.ParentId = root.Id;
        child.Description = "child-description";
        child.Request = System.Text.Encoding.UTF8.GetBytes("{\"child\":true}");
        child.Retries = 2;
        child.RetryIntervals = [8, 34];
        child.OnStale = StaleAction.Cancel;
        child.TimeoutSeconds = 59;
        child.RunCondition = RunCondition.OnFailure;
        root.Children = [child];

        // Reusing this unrelated row's primary key forces the replacement insert to fail
        // before the old aggregate is removed.
        var collision = CreateTimeTicker(function: "UnrelatedCollision");
        await SeedTimeTickers(root, collision);

        var replacement = CreateTimeTicker(id: collision.Id, function: "InvalidReplacement");
        replacement.Children = [CreateTimeTicker(function: "ReplacementChild")];

        await Assert.ThrowsAnyAsync<Exception>(() =>
            _provider.ReplaceTimeTickerChainAsync(root.Id, replacement, CancellationToken.None));

        await using var verify = CreateVerifyContext();
        var persisted = await verify.Set<TimeTickerEntity>()
            .AsNoTracking()
            .Where(x => x.Id == root.Id || x.Id == child.Id || x.Id == collision.Id)
            .OrderBy(x => x.Function)
            .ToListAsync();

        Assert.Equal(3, persisted.Count);
        var persistedRoot = Assert.Single(persisted, x => x.Id == root.Id);
        var persistedChild = Assert.Single(persisted, x => x.Id == child.Id);
        Assert.Single(persisted, x => x.Id == collision.Id);

        Assert.Equal("OriginalRoot", persistedRoot.Function);
        Assert.Equal("root-description", persistedRoot.Description);
        Assert.Equal(root.Request, persistedRoot.Request);
        Assert.Equal(3, persistedRoot.Retries);
        Assert.Equal([5, 13, 21], persistedRoot.RetryIntervals);
        Assert.Equal(StaleAction.Restart, persistedRoot.OnStale);
        Assert.Equal(47, persistedRoot.TimeoutSeconds);
        Assert.Equal(RunCondition.OnSuccess, persistedRoot.RunCondition);

        Assert.Equal(root.Id, persistedChild.ParentId);
        Assert.Equal("OriginalChild", persistedChild.Function);
        Assert.Equal("child-description", persistedChild.Description);
        Assert.Equal(child.Request, persistedChild.Request);
        Assert.Equal(2, persistedChild.Retries);
        Assert.Equal([8, 34], persistedChild.RetryIntervals);
        Assert.Equal(StaleAction.Cancel, persistedChild.OnStale);
        Assert.Equal(59, persistedChild.TimeoutSeconds);
        Assert.Equal(RunCondition.OnFailure, persistedChild.RunCondition);
    }

    [Fact]
    public async Task ReplaceTimeTickerChainAsync_RejectsMissingDescendantAndActiveOriginals()
    {
        var root = CreateTimeTicker(function: "OriginalRoot");
        var child = CreateTimeTicker(function: "OriginalChild");
        child.ParentId = root.Id;
        root.Children = [child];
        await SeedTimeTickers(root);

        Assert.Equal(0, await _provider.ReplaceTimeTickerChainAsync(
            Guid.NewGuid(), CreateTimeTicker(function: "MissingReplacement"), CancellationToken.None));
        Assert.Equal(0, await _provider.ReplaceTimeTickerChainAsync(
            child.Id, CreateTimeTicker(function: "ChildReplacement"), CancellationToken.None));

        using (var ctx = CreateVerifyContext())
            await ctx.Set<TimeTickerEntity>().Where(x => x.Id == root.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, TickerStatus.InProgress)
                    .SetProperty(x => x.AcquisitionToken, ClientValues.NewGuid())
                    .SetProperty(x => x.LeaseUntil, _fixedNow.AddMinutes(5)));
        Assert.Equal(0, await _provider.ReplaceTimeTickerChainAsync(
            root.Id, CreateTimeTicker(function: "ActiveReplacement"), CancellationToken.None));

        using var verify = CreateVerifyContext();
        Assert.Equal(2, await verify.Set<TimeTickerEntity>().CountAsync(
            x => x.Id == root.Id || x.Id == child.Id));
        Assert.Equal(0, await verify.Set<TimeTickerEntity>().CountAsync(
            x => x.Function.EndsWith("Replacement")));
    }

    [Fact]
    public async Task ReplaceTimeTickerChainAsync_NormalizesStaleReplacementOwnershipAndIdentity()
    {
        var oldRoot = CreateTimeTicker(function: "OldRoot");
        await SeedTimeTickers(oldRoot);
        var replacement = CreateTimeTicker(function: "Replacement");
        replacement.ParentId = Guid.NewGuid();
        replacement.Status = TickerStatus.InProgress;
        replacement.LockHolder = "stale-owner";
        replacement.LockedAt = _fixedNow;
        replacement.LeaseUntil = _fixedNow.AddMinutes(5);
        replacement.AcquisitionToken = Guid.NewGuid();
        replacement.ChainGeneration = Guid.NewGuid();
        var child = CreateTimeTicker(function: "ReplacementChild");
        child.ParentId = Guid.NewGuid();
        child.Status = TickerStatus.InProgress;
        child.LeaseUntil = _fixedNow.AddMinutes(5);
        child.AcquisitionToken = Guid.NewGuid();
        replacement.Children = [child];

        Assert.Equal(2, await _provider.ReplaceTimeTickerChainAsync(
            oldRoot.Id, replacement, CancellationToken.None));

        using var verify = CreateVerifyContext();
        var rows = await verify.Set<TimeTickerEntity>().AsNoTracking()
            .Where(x => x.Id == replacement.Id || x.Id == child.Id).ToListAsync();
        var root = Assert.Single(rows, x => x.Id == replacement.Id);
        var persistedChild = Assert.Single(rows, x => x.Id == child.Id);
        Assert.Null(root.ParentId);
        Assert.Equal(replacement.Id, root.ChainRootId);
        Assert.Equal(replacement.Id, persistedChild.ParentId);
        Assert.Equal(replacement.Id, persistedChild.ChainRootId);
        Assert.All(rows, row =>
        {
            Assert.Equal(TickerStatus.Idle, row.Status);
            Assert.Null(row.LockHolder);
            Assert.Null(row.LockedAt);
            Assert.Null(row.LeaseUntil);
            Assert.Null(row.AcquisitionToken);
            Assert.Null(row.ChainGeneration);
        });
    }

    // =========================================================================
    // 1. AddTimeTickers
    // =========================================================================

    [Fact]
    public async Task AddTimeTickers_InsertsAndVerifiesInDb()
    {
        var ticker1 = CreateTimeTicker();
        var ticker2 = CreateTimeTicker();

        var result = await _provider.AddTimeTickers(new[] { ticker1, ticker2 }, CancellationToken.None);

        Assert.Equal(2, result);

        using var ctx = CreateVerifyContext();
        var allTickers = await ctx.Set<TimeTickerEntity>().AsNoTracking().ToListAsync();
        Assert.Equal(2, allTickers.Count);
        Assert.Contains(allTickers, t => t.Id == ticker1.Id);
        Assert.Contains(allTickers, t => t.Id == ticker2.Id);
    }

    // =========================================================================
    // 2. UpdateTimeTickers
    // =========================================================================

    [Fact]
    public async Task UpdateTimeTickers_AllowsUnownedIdleConfigurationAndRejectsAcquiredSnapshot()
    {
        var ticker = CreateTimeTicker();
        await _provider.AddTimeTickers([ticker], CancellationToken.None);
        ticker.Function = "edited";
        ticker.ExecutionTime = _fixedNow.AddMinutes(5);
        Assert.Equal(1, await _provider.UpdateTimeTickers([ticker]));
        var acquired = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([ticker.Id]));
        ticker.Function = "stale";
        Assert.Equal(0, await _provider.UpdateTimeTickers([ticker]));
        var persisted = await _provider.GetTimeTickerById(ticker.Id);
        Assert.Equal("edited", persisted.Function);
        Assert.Equal(acquired.AcquisitionToken, persisted.AcquisitionToken);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
    }

    [Fact]
    public async Task UpdateTimeTickers_RejectsCollectionReparentingBeforeRelationshipFixup()
    {
        var source = CreateTimeTicker(function: "source");
        var child = CreateChainChild();
        source.Children = [child];
        var destination = CreateTimeTicker(function: "destination");
        await _provider.AddTimeTickers([source, destination], CancellationToken.None);

        // Keep the original FK/lifecycle snapshot while attaching the child through
        // a different collection. EF must not infer and persist a new parent for it.
        source.Children.Clear();
        child.Parent = null;
        destination.Children = [child];
        destination.Function = "must-not-persist";
        Assert.Equal(source.Id, child.ParentId);
        Assert.Equal(0, await _provider.UpdateTimeTickers([destination]));

        await using var verify = CreateVerifyContext();
        var storedChild = await verify.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == child.Id);
        var storedDestination = await verify.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == destination.Id);
        Assert.Equal(source.Id, storedChild.ParentId);
        Assert.Equal(source.Id, storedChild.ChainRootId);
        Assert.Equal("destination", storedDestination.Function);
    }

    [Fact]
    public async Task OverallStatistics_CountsFlatChildrenAndOccurrencesWithoutForeignPartition()
    {
        var root = CreateTimeTicker(status: TickerStatus.Done);
        var child = CreateChainChild();
        child.ParentId = root.Id;
        root.Children = [child];
        await _provider.AddTimeTickers([root], CancellationToken.None);
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);
        await SeedCronOccurrences(CreateCronOccurrence(cron.Id, status: TickerStatus.Failed));
        var foreign = CreateTimeTicker(status: TickerStatus.Failed);
        foreign.ApplicationNamespaceKey = "other";
        await SeedTimeTickers(foreign);
        var counts = await _provider.GetOverallJobStatusCountsAsync();
        Assert.Equal(1, counts[TickerStatus.Done]);
        Assert.Equal(1, counts[TickerStatus.Idle]);
        Assert.Equal(1, counts[TickerStatus.Failed]);
        Assert.Equal(3, counts.Values.Sum());
    }

    [Fact]
    public async Task UpdateTimeTickers_UpdatesPropertiesAndPersists()
    {
        var ticker = CreateTimeTicker();
        ticker.LockHolder = NodeId;
        ticker.AcquisitionToken = Guid.NewGuid();
        await SeedTimeTickers(ticker);

        ticker.Function = "UpdatedFunction";
        ticker.ExecutionTime = _fixedNow.AddMinutes(99);

        var result = await _provider.UpdateTimeTickers(new[] { ticker }, CancellationToken.None);

        Assert.Equal(1, result);

        using var ctx = CreateVerifyContext();
        var updated = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker.Id);
        Assert.Equal("UpdatedFunction", updated.Function);
        Assert.Equal(_fixedNow.AddMinutes(99), updated.ExecutionTime);
    }

    [Fact]
    public async Task UpdateTimeTickers_RejectsDetachedQueuedSnapshotAfterNewerAcquisition()
    {
        var staleToken = Guid.NewGuid();
        var currentToken = Guid.NewGuid();
        var ticker = CreateTimeTicker(status: TickerStatus.Queued, function: "original");
        ticker.LockHolder = NodeId;
        ticker.LockedAt = _fixedNow.AddMinutes(-2);
        ticker.LeaseUntil = _fixedNow.AddMinutes(1);
        ticker.AcquisitionToken = staleToken;
        await SeedTimeTickers(ticker);

        await _seedContext.Set<TimeTickerEntity>()
            .Where(x => x.Id == ticker.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, TickerStatus.InProgress)
                .SetProperty(x => x.AcquisitionToken, currentToken)
                .SetProperty(x => x.LockedAt, _fixedNow)
                .SetProperty(x => x.LeaseUntil, _fixedNow.AddMinutes(5)));

        ticker.Function = "stale-overwrite";
        var result = await _provider.UpdateTimeTickers([ticker], CancellationToken.None);

        Assert.Equal(0, result);
        await using var verify = CreateVerifyContext();
        var persisted = await verify.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal("original", persisted.Function);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal(currentToken, persisted.AcquisitionToken);
        Assert.Equal(_fixedNow.AddMinutes(5), persisted.LeaseUntil);
    }

    [Fact]
    public async Task UpdateTimeTickers_RejectsRootGraphWithStaleNestedChildAfterNewerAcquisition()
    {
        var staleToken = Guid.NewGuid();
        var currentToken = Guid.NewGuid();
        var root = CreateTimeTicker(status: TickerStatus.Done, function: "root-original");
        root.ExecutedAt = _fixedNow.AddMinutes(-1);
        var child = CreateTimeTicker(status: TickerStatus.Queued, function: "child-original");
        child.ParentId = root.Id;
        child.ChainRootId = root.Id;
        child.ChainGeneration = staleToken;
        child.LockHolder = NodeId;
        child.LockedAt = _fixedNow.AddMinutes(-2);
        child.LeaseUntil = _fixedNow.AddMinutes(1);
        child.AcquisitionToken = staleToken;
        root.Children = [child];
        await SeedTimeTickers(root);

        _seedContext.ChangeTracker.Clear();
        await _seedContext.Set<TimeTickerEntity>()
            .Where(x => x.Id == child.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, TickerStatus.InProgress)
                .SetProperty(x => x.AcquisitionToken, currentToken)
                .SetProperty(x => x.LockedAt, _fixedNow)
                .SetProperty(x => x.LeaseUntil, _fixedNow.AddMinutes(5)));

        root.Function = "root-stale-edit";
        var result = await _provider.UpdateTimeTickers([root], CancellationToken.None);

        Assert.Equal(0, result);
        await using var verify = CreateVerifyContext();
        var persistedRoot = await verify.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == root.Id);
        var persistedChild = await verify.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == child.Id);
        Assert.Equal("root-original", persistedRoot.Function);
        Assert.Equal("child-original", persistedChild.Function);
        Assert.Equal(TickerStatus.InProgress, persistedChild.Status);
        Assert.Equal(currentToken, persistedChild.AcquisitionToken);
        Assert.Equal(_fixedNow.AddMinutes(5), persistedChild.LeaseUntil);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateTimeTickers_RejectsDetachedChildWithUnvalidatedParent(bool foreignPartition)
    {
        var parent = CreateTimeTicker(status: TickerStatus.Done, function: "parent-original");
        parent.ExecutedAt = _fixedNow.AddMinutes(-1);
        var child = CreateTimeTicker(status: TickerStatus.Done, function: "child-original");
        child.ParentId = parent.Id;
        child.ChainRootId = parent.Id;
        child.ChainGeneration = Guid.NewGuid();
        child.ExecutedAt = _fixedNow.AddMinutes(-1);
        parent.Children = [child];
        await SeedTimeTickers(parent);
        _seedContext.ChangeTracker.Clear();

        var detachedParent = CreateTimeTicker(status: TickerStatus.Done, function: "parent-overwrite");
        detachedParent.Id = parent.Id;
        detachedParent.ExecutedAt = _fixedNow;
        if (foreignPartition)
            detachedParent.ApplicationNamespaceKey = "foreign-partition";
        child.Parent = detachedParent;
        child.Function = "child-overwrite";

        Assert.Equal(0, await _provider.UpdateTimeTickers([child], CancellationToken.None));

        await using var verify = CreateVerifyContext();
        var persistedParent = await verify.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == parent.Id);
        var persistedChild = await verify.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == child.Id);
        Assert.Equal("parent-original", persistedParent.Function);
        Assert.Equal("child-original", persistedChild.Function);
    }

    // =========================================================================
    // 3. RemoveTimeTickers
    // =========================================================================

    [Fact]
    public async Task RemoveTimeTickers_DeletesAndVerifiesRemoved()
    {
        var ticker1 = CreateTimeTicker();
        var ticker2 = CreateTimeTicker();
        await SeedTimeTickers(ticker1, ticker2);

        var result = await _provider.RemoveTimeTickers(new[] { ticker1.Id }, CancellationToken.None);

        Assert.True(result > 0);

        using var ctx = CreateVerifyContext();
        var remaining = await ctx.Set<TimeTickerEntity>().AsNoTracking().ToListAsync();
        Assert.Single(remaining);
        Assert.Equal(ticker2.Id, remaining[0].Id);
    }

    [Fact]
    public async Task RemoveTimeTickers_RetainsAggregateWhenRootIsInProgress()
    {
        var root = CreateTimeTicker(status: TickerStatus.InProgress);
        root.LeaseUntil = _fixedNow.AddMinutes(-1);
        await SeedTimeTickers(root);

        Assert.Equal(0, await _provider.RemoveTimeTickers([root.Id], CancellationToken.None));

        using var ctx = CreateVerifyContext();
        Assert.True(await ctx.Set<TimeTickerEntity>().AnyAsync(x => x.Id == root.Id));
    }

    [Fact]
    public async Task RemoveTimeTickers_RetainsWholeAggregateWhenDescendantHasAcquisitionToken()
    {
        var root = CreateTimeTicker(status: TickerStatus.Done);
        var child = CreateTimeTicker(status: TickerStatus.Done);
        child.ParentId = root.Id;
        child.AcquisitionToken = Guid.NewGuid();
        child.LeaseUntil = _fixedNow.AddMinutes(-1);
        root.Children = [child];
        await SeedTimeTickers(root);

        Assert.Equal(0, await _provider.RemoveTimeTickers([root.Id], CancellationToken.None));

        using var ctx = CreateVerifyContext();
        Assert.Equal(2, await ctx.Set<TimeTickerEntity>().CountAsync(
            x => x.Id == root.Id || x.Id == child.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveTimeTickers_RejectsDescendantRequestWhenAggregateRootIsAcquired(bool childFirst)
    {
        var root = CreateTimeTicker(status: TickerStatus.InProgress);
        root.AcquisitionToken = Guid.NewGuid();
        root.LeaseUntil = _fixedNow.AddMinutes(5);
        var child = CreateTimeTicker(status: TickerStatus.Idle);
        child.ParentId = root.Id;
        root.Children = [child];
        await SeedTimeTickers(root);

        var requested = childFirst ? new[] { child.Id, root.Id } : new[] { root.Id, child.Id };
        Assert.Equal(0, await _provider.RemoveTimeTickers(requested, CancellationToken.None));

        using var ctx = CreateVerifyContext();
        Assert.Equal(2, await ctx.Set<TimeTickerEntity>().CountAsync(
            x => x.Id == root.Id || x.Id == child.Id));
    }

    [Fact]
    public async Task RemoveTimeTickers_ReauthorizesAfterDiscoveryAndLosesToAcquisition()
    {
        var root = CreateTimeTicker(status: TickerStatus.Idle);
        await SeedTimeTickers(root);
        _provider.AfterExplicitTimeTickerDeleteDiscoveryAsync = async (db, ids, ct) =>
        {
            Assert.Contains(root.Id, ids);
            await db.Set<TimeTickerEntity>().Where(x => x.Id == root.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, TickerStatus.InProgress)
                    .SetProperty(x => x.AcquisitionToken, ClientValues.NewGuid())
                    .SetProperty(x => x.LeaseUntil, _fixedNow.AddMinutes(5))
                    .SetProperty(x => x.UpdatedAt, _fixedNow.AddSeconds(1)), ct);
        };

        Assert.Equal(0, await _provider.RemoveTimeTickers([root.Id], CancellationToken.None));

        using var ctx = CreateVerifyContext();
        Assert.Equal(TickerStatus.InProgress,
            (await ctx.Set<TimeTickerEntity>().SingleAsync(x => x.Id == root.Id)).Status);
    }

    // =========================================================================
    // 4. GetTimeTickerById
    // =========================================================================

    [Fact]
    public async Task GetTimeTickerById_ExistingTicker_ReturnsTicker()
    {
        var ticker = CreateTimeTicker();
        await SeedTimeTickers(ticker);

        var result = await _provider.GetTimeTickerById(ticker.Id, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(ticker.Id, result.Id);
        Assert.Equal(ticker.Function, result.Function);
    }

    [Fact]
    public async Task GetTimeTickerById_NonExistent_ReturnsNull()
    {
        var result = await _provider.GetTimeTickerById(Guid.NewGuid(), CancellationToken.None);
        Assert.Null(result);
    }

    // =========================================================================
    // 5. QueueTimeTickers — updates status to Queued with lock
    // =========================================================================

    [Fact]
    public async Task QueueTimeTickers_UpdatesStatusToQueuedWithLock()
    {
        var ticker = CreateTimeTicker(updatedAt: _fixedNow.AddHours(-1));
        await SeedTimeTickers(ticker);

        // The method checks UpdatedAt matches for optimistic concurrency
        var inputTicker = new TimeTickerEntity
        {
            Id = ticker.Id,
            UpdatedAt = ticker.UpdatedAt
        };

        var results = await ToListAsync(_provider.QueueTimeTickers(new[] { inputTicker }, CancellationToken.None));

        Assert.Single(results);
        Assert.Equal(ticker.Id, results[0].Id);
        Assert.Equal(TickerStatus.Queued, results[0].Status);
        Assert.Equal(NodeId, results[0].LockHolder);
        Assert.Equal(_fixedNow, results[0].LockedAt);
        Assert.Equal(_fixedNow, results[0].UpdatedAt);

        // Verify in DB
        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker.Id);
        Assert.Equal(TickerStatus.Queued, dbTicker.Status);
        Assert.Equal(NodeId, dbTicker.LockHolder);
    }

    [Fact]
    public async Task QueueTimeTickers_StaleUpdatedAt_SkipsTicker()
    {
        var ticker = CreateTimeTicker(updatedAt: _fixedNow.AddHours(-1));
        await SeedTimeTickers(ticker);

        // Use a different UpdatedAt so the WHERE clause won't match
        var inputTicker = new TimeTickerEntity
        {
            Id = ticker.Id,
            UpdatedAt = _fixedNow.AddHours(-2) // stale
        };

        var results = await ToListAsync(_provider.QueueTimeTickers(new[] { inputTicker }, CancellationToken.None));
        Assert.Empty(results);
    }

    // =========================================================================
    // 6. QueueTimedOutTimeTickers — picks up old tickers
    // =========================================================================

    [Fact]
    public async Task QueueTimedOutTimeTickers_PicksUpOldIdleTickers()
    {
        // fallbackThreshold = now.AddSeconds(-1), so execution time must be <= that
        var oldExecutionTime = _fixedNow.AddSeconds(-5);
        var ticker = CreateTimeTicker(
            executionTime: oldExecutionTime,
            status: TickerStatus.Idle,
            updatedAt: _fixedNow.AddHours(-1));
        await SeedTimeTickers(ticker);

        var results = await ToListAsync(_provider.QueueTimedOutTimeTickers(CancellationToken.None));

        Assert.Single(results);
        Assert.Equal(ticker.Id, results[0].Id);
        Assert.NotNull(results[0].AcquisitionToken);

        // Verify DB: status should be InProgress (fallback sets InProgress)
        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker.Id);
        Assert.Equal(TickerStatus.InProgress, dbTicker.Status);
        Assert.Equal(NodeId, dbTicker.LockHolder);
        Assert.Equal(results[0].AcquisitionToken, dbTicker.AcquisitionToken);
    }

    [Fact]
    public async Task QueueTimedOutTimeTickers_IgnoresRecentTickers()
    {
        // Execution time within the 1-second main window — should NOT be picked up by fallback
        var recentExecutionTime = _fixedNow;
        var ticker = CreateTimeTicker(
            executionTime: recentExecutionTime,
            status: TickerStatus.Idle);
        await SeedTimeTickers(ticker);

        var results = await ToListAsync(_provider.QueueTimedOutTimeTickers(CancellationToken.None));
        Assert.Empty(results);
    }

    // =========================================================================
    // 7. AcquireImmediateTimeTickersAsync
    // =========================================================================

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_AcquiresIdleTickers()
    {
        var ticker = CreateTimeTicker(
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        await SeedTimeTickers(ticker);

        var results = await _provider.AcquireImmediateTimeTickersAsync(new[] { ticker.Id }, CancellationToken.None);

        Assert.Single(results);

        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker.Id);
        Assert.Equal(TickerStatus.InProgress, dbTicker.Status);
        Assert.Equal(NodeId, dbTicker.LockHolder);
        Assert.Equal(_fixedNow, dbTicker.LockedAt);
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_UsesUniqueTokenPerInvocation()
    {
        var ticker = CreateTimeTicker(status: TickerStatus.Idle);
        await SeedTimeTickers(ticker);

        await _provider.AcquireImmediateTimeTickersAsync([ticker.Id], CancellationToken.None);
        Guid? firstToken;
        using (var ctx = CreateVerifyContext())
            firstToken = await ctx.Set<TimeTickerEntity>()
                .Where(x => x.Id == ticker.Id)
                .Select(x => x.AcquisitionToken)
                .SingleAsync();

        await _provider.ReleaseDeadNodeTimeTickerResources(NodeId, CancellationToken.None);
        await _provider.AcquireImmediateTimeTickersAsync([ticker.Id], CancellationToken.None);
        Guid? secondToken;
        using (var ctx = CreateVerifyContext())
            secondToken = await ctx.Set<TimeTickerEntity>()
                .Where(x => x.Id == ticker.Id)
                .Select(x => x.AcquisitionToken)
                .SingleAsync();

        Assert.NotNull(firstToken);
        Assert.NotNull(secondToken);
        Assert.NotEqual(firstToken, secondToken);
    }

    [Fact]
    public async Task Generic_idle_time_update_rejects_stale_generation_after_reacquisition()
    {
        var ticker = CreateTimeTicker(status: TickerStatus.Idle);
        await SeedTimeTickers(ticker);
        var generationA = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([ticker.Id])).AcquisitionToken!.Value;
        await _provider.ReleaseDeadNodeTimeTickerResources(NodeId);
        var generationB = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([ticker.Id])).AcquisitionToken!.Value;

        var stale = new InternalFunctionContext
        {
            TickerId = ticker.Id, Type = TickerType.TimeTicker, AcquisitionToken = generationA
        }.SetProperty(x => x.Status, TickerStatus.Idle);

        Assert.Equal(0, await _provider.UpdateTimeTicker(stale, CancellationToken.None));
        await using var verify = CreateVerifyContext();
        var persisted = await verify.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal(NodeId, persisted.LockHolder);
        Assert.Equal(generationB, persisted.AcquisitionToken);
    }

    [Fact]
    public async Task Generic_idle_child_update_rejects_stale_root_generation_after_reacquisition()
    {
        var root = CreateTimeTicker(status: TickerStatus.Idle);
        var child = CreateChainChild(function: "generation-a-child");
        child.ParentId = root.Id;
        root.Children = [child];
        await SeedTimeTickers(root);

        var acquiredA = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([root.Id]));
        var staleChild = Assert.Single(acquiredA.Children);
        var generationA = acquiredA.ChainGeneration!.Value;
        await _provider.ReleaseDeadNodeTimeTickerResources(NodeId);
        var acquiredB = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([root.Id]));
        var generationB = acquiredB.ChainGeneration!.Value;
        Assert.NotEqual(generationA, generationB);

        staleChild.Status = TickerStatus.Idle;
        staleChild.Function = "stale-overwrite";
        Assert.Equal(0, await _provider.UpdateTimeTickers([staleChild], CancellationToken.None));

        await using var verify = CreateVerifyContext();
        var persisted = await verify.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == child.Id);
        Assert.Equal("generation-a-child", persisted.Function);
        Assert.Equal(root.Id, persisted.ChainRootId);
        Assert.Equal(generationB, persisted.ChainGeneration);
    }

    [Fact]
    public async Task Generic_idle_occurrence_update_rejects_stale_generation_after_reacquisition()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);
        var occurrence = CreateCronOccurrence(cron.Id, status: TickerStatus.Idle);
        await SeedCronOccurrences(occurrence);
        var generationA = Assert.Single(await _provider.AcquireImmediateCronOccurrencesAsync([occurrence.Id])).AcquisitionToken!.Value;
        await _provider.ReleaseDeadNodeOccurrenceResources(NodeId);
        var generationB = Assert.Single(await _provider.AcquireImmediateCronOccurrencesAsync([occurrence.Id])).AcquisitionToken!.Value;

        var stale = new InternalFunctionContext
        {
            TickerId = occurrence.Id, Type = TickerType.CronTickerOccurrence, AcquisitionToken = generationA
        }.SetProperty(x => x.Status, TickerStatus.Idle);

        await _provider.UpdateCronTickerOccurrence(stale, CancellationToken.None);
        await using var verify = CreateVerifyContext();
        var persisted = await verify.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking().SingleAsync(x => x.Id == occurrence.Id);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal(NodeId, persisted.LockHolder);
        Assert.Equal(generationB, persisted.AcquisitionToken);
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_PersistsLateNullDescendantRepairBeforeFencedChildWrite()
    {
        var root = CreateTimeTicker(status: TickerStatus.Idle);
        var child = CreateChainChild();
        child.ParentId = root.Id;
        root.Children = [child];
        await SeedTimeTickers(root);
        await _seedContext.Set<TimeTickerEntity>().Where(x => x.Id == child.Id)
            .ExecuteUpdateAsync(setter => setter
                .SetProperty(x => x.ChainRootId, (Guid?)null)
                .SetProperty(x => x.ChainGeneration, (Guid?)null));

        var acquiredRoot = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync(
            [root.Id], CancellationToken.None));
        var generation = acquiredRoot.ChainGeneration!.Value;

        await using (var verify = CreateVerifyContext())
        {
            var persistedChild = await verify.Set<TimeTickerEntity>().AsNoTracking()
                .SingleAsync(x => x.Id == child.Id);
            Assert.Equal(root.Id, persistedChild.ChainRootId);
            Assert.Equal(generation, persistedChild.ChainGeneration);
        }

        var terminal = new InternalFunctionContext
        {
            TickerId = child.Id,
            ParentId = root.Id,
            ChainRootId = root.Id,
            ChainGeneration = generation,
            AcquisitionToken = generation,
            Type = TickerType.TimeTicker
        }.SetProperty(x => x.Status, TickerStatus.Failed)
         .SetProperty(x => x.ReleaseLock, true);
        Assert.True(await _provider.CommitTerminalTickerAsync(terminal, CancellationToken.None));
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_HydratesBeyondGrandchildren()
    {
        var root = CreateTimeTicker(status: TickerStatus.Idle);
        var child = CreateChainChild();
        var grandchild = CreateChainChild();
        var greatGrandchild = CreateChainChild();
        greatGrandchild.TimeoutSeconds = 37;
        child.ParentId = root.Id;
        grandchild.ParentId = child.Id;
        greatGrandchild.ParentId = grandchild.Id;
        root.Children = [child];
        child.Children = [grandchild];
        grandchild.Children = [greatGrandchild];
        await SeedTimeTickers(root);

        var acquired = await _provider.AcquireImmediateTimeTickersAsync([root.Id], CancellationToken.None);

        var acquiredRoot = Assert.Single(acquired);
        var acquiredChild = Assert.Single(acquiredRoot.Children);
        var acquiredGrandchild = Assert.Single(acquiredChild.Children);
        var acquiredGreatGrandchild = Assert.Single(acquiredGrandchild.Children);
        Assert.Equal(root.Id, acquiredChild.ParentId);
        Assert.Equal(child.Id, acquiredGrandchild.ParentId);
        Assert.Equal(greatGrandchild.Id, acquiredGreatGrandchild.Id);
        Assert.Equal(grandchild.Id, acquiredGreatGrandchild.ParentId);
        Assert.Equal(37, acquiredGreatGrandchild.TimeoutSeconds);
    }

    // -------------------------------------------------------------------------
    // Contract identity must survive the BFS extension below grandchild depth for
    // every deep-chain acquisition path (normal / immediate / timed-out). The fast
    // projection loads root+child+grandchild; the BFS hydrates great-grandchild and
    // deeper and must carry RequestContractVersion/Fingerprint or those descendants
    // execute under legacy compatibility, bypassing drift checks.
    // -------------------------------------------------------------------------

    private (TimeTickerEntity Root, Guid GreatGrandchildId, Guid GreatGreatGrandchildId) BuildIdentityChain(
        TickerStatus status, DateTime? rootExecutionTime)
    {
        var root = CreateTimeTicker(executionTime: rootExecutionTime, status: status);
        var child = CreateChainChild(status);
        var grandchild = CreateChainChild(status);
        var greatGrandchild = CreateChainChild(status);
        var greatGreatGrandchild = CreateChainChild(status);

        greatGrandchild.RequestContractVersion = 42;
        greatGrandchild.RequestContractFingerprint = "sha256:great-grandchild";
        greatGreatGrandchild.RequestContractVersion = 43;
        greatGreatGrandchild.RequestContractFingerprint = "sha256:great-great-grandchild";

        child.ParentId = root.Id;
        grandchild.ParentId = child.Id;
        greatGrandchild.ParentId = grandchild.Id;
        greatGreatGrandchild.ParentId = greatGrandchild.Id;
        root.Children = [child];
        child.Children = [grandchild];
        grandchild.Children = [greatGrandchild];
        greatGrandchild.Children = [greatGreatGrandchild];

        return (root, greatGrandchild.Id, greatGreatGrandchild.Id);
    }

    private static TimeTickerEntity FindById(TimeTickerEntity node, Guid id)
    {
        if (node.Id == id) return node;
        if (node.Children == null) return null;
        foreach (var child in node.Children)
        {
            var found = FindById(child, id);
            if (found != null) return found;
        }
        return null;
    }

    private static void AssertDeepContractIdentity(TimeTickerEntity acquiredRoot, Guid ggcId, Guid gggcId)
    {
        var greatGrandchild = FindById(acquiredRoot, ggcId);
        Assert.NotNull(greatGrandchild);
        Assert.Equal(42, greatGrandchild.RequestContractVersion);
        Assert.Equal("sha256:great-grandchild", greatGrandchild.RequestContractFingerprint);

        var greatGreatGrandchild = FindById(acquiredRoot, gggcId);
        Assert.NotNull(greatGreatGrandchild);
        Assert.Equal(43, greatGreatGrandchild.RequestContractVersion);
        Assert.Equal("sha256:great-great-grandchild", greatGreatGrandchild.RequestContractFingerprint);
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_PreservesContractIdentityBeyondGrandchild()
    {
        var (root, ggcId, gggcId) = BuildIdentityChain(TickerStatus.Idle, rootExecutionTime: null);
        await SeedTimeTickers(root);

        var acquired = await _provider.AcquireImmediateTimeTickersAsync([root.Id], CancellationToken.None);

        AssertDeepContractIdentity(Assert.Single(acquired), ggcId, gggcId);
    }

    [Fact]
    public async Task GetEarliestTimeTickers_PreservesContractIdentityBeyondGrandchild()
    {
        // Root within the 1-second normal-scheduling window.
        var (root, ggcId, gggcId) = BuildIdentityChain(TickerStatus.Idle, rootExecutionTime: _fixedNow);
        await SeedTimeTickers(root);

        var earliest = await _provider.GetEarliestTimeTickers(CancellationToken.None);

        var acquiredRoot = Assert.Single(earliest, t => t.Id == root.Id);
        AssertDeepContractIdentity(acquiredRoot, ggcId, gggcId);
    }

    [Fact]
    public async Task QueueTimedOutTimeTickers_PreservesContractIdentityBeyondGrandchild()
    {
        // Root older than the 1-second window, so the timed-out fallback path hydrates it.
        var (root, ggcId, gggcId) = BuildIdentityChain(TickerStatus.Idle, rootExecutionTime: _fixedNow.AddSeconds(-5));
        await SeedTimeTickers(root);

        var results = await ToListAsync(_provider.QueueTimedOutTimeTickers(CancellationToken.None));

        var acquiredRoot = Assert.Single(results, t => t.Id == root.Id);
        AssertDeepContractIdentity(acquiredRoot, ggcId, gggcId);
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_EmptyIds_ReturnsEmpty()
    {
        var results = await _provider.AcquireImmediateTimeTickersAsync(Array.Empty<Guid>(), CancellationToken.None);
        Assert.Empty(results);
    }

    [Theory]
    [InlineData("earliest", 1)]
    [InlineData("earliest", 2)]
    [InlineData("earliest", 3)]
    [InlineData("earliest", 5)]
    [InlineData("fallback", 1)]
    [InlineData("fallback", 2)]
    [InlineData("fallback", 3)]
    [InlineData("fallback", 5)]
    [InlineData("immediate", 1)]
    [InlineData("immediate", 2)]
    [InlineData("immediate", 3)]
    [InlineData("immediate", 5)]
    [InlineData("ondemand", 1)]
    [InlineData("ondemand", 2)]
    [InlineData("ondemand", 3)]
    [InlineData("ondemand", 5)]
    public async Task QueueProjection_ScheduledDescendantIsAcquiredSeparately(string path, int scheduledDepth)
    {
        var root = CreateTimeTicker(executionTime: _fixedNow.AddMinutes(path == "fallback" ? -5 : 1));
        var inlineNodes = new List<TimeTickerEntity> { root };
        for (var depth = 1; depth <= 5; depth++)
        {
            var child = CreateChainChild();
            inlineNodes[^1].Children.Add(child);
            inlineNodes.Add(child);
        }

        var scheduled = CreateTimeTicker(executionTime: _fixedNow.AddHours(1));
        scheduled.RunCondition = RunCondition.InProgress;
        var scheduledChild = CreateChainChild();
        scheduled.Children.Add(scheduledChild);
        inlineNodes[scheduledDepth - 1].Children.Add(scheduled);
        await SeedTimeTickers(root);

        var projected = path switch
        {
            "earliest" => Assert.Single(await _provider.GetEarliestTimeTickers(CancellationToken.None)),
            "fallback" => Assert.Single(await ToListAsync(_provider.QueueTimedOutTimeTickers(CancellationToken.None))),
            "immediate" => Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([root.Id])),
            _ => await _provider.AcquireTimeTickerOnDemandAsync(root.Id, _fixedNow)
        };

        // Every inline step survives, including beyond the two-level SQL projection;
        // the scheduled branch and its own inline steps must not run with this root.
        var projectedNode = projected;
        foreach (var inlineNode in inlineNodes.Skip(1))
        {
            projectedNode = Assert.Single(projectedNode.Children);
            Assert.Equal(inlineNode.Id, projectedNode.Id);
        }
        Assert.Empty(projectedNode.Children);

        if (path == "earliest")
            Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([root.Id]));

        using (var db = CreateVerifyContext())
        {
            var stored = await db.Set<TimeTickerEntity>().AsNoTracking()
                .SingleAsync(x => x.Id == scheduled.Id);
            Assert.Equal(inlineNodes[scheduledDepth - 1].Id, stored.ParentId);
            Assert.Equal(scheduled.ExecutionTime, stored.ExecutionTime);
            Assert.Equal(TickerStatus.Idle, stored.Status);
            Assert.Null(stored.ChainGeneration);
            Assert.Null(stored.AcquisitionToken);
        }

        // The read hierarchy still contains the scheduled branch.
        var readNode = await _provider.GetTimeTickerById(root.Id, CancellationToken.None);
        foreach (var inlineNode in inlineNodes.Skip(1).Take(scheduledDepth - 1))
            readNode = Assert.Single(readNode.Children, x => x.Id == inlineNode.Id);
        Assert.Equal(scheduledChild.Id,
            Assert.Single(Assert.Single(readNode.Children, x => x.Id == scheduled.Id).Children).Id);

        _clock.UtcNow.Returns(scheduled.ExecutionTime!.Value);
        var due = Assert.Single(await _provider.GetEarliestTimeTickers(CancellationToken.None));
        Assert.Equal(scheduled.Id, due.Id);
        Assert.Equal(scheduled.ExecutionTime, due.ExecutionTime);
        Assert.Equal(scheduledChild.Id, Assert.Single(due.Children).Id);

        var acquired = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([scheduled.Id]));
        Assert.Equal(scheduled.Id, acquired.ChainRootId);
        Assert.Equal(scheduled.Id, Assert.Single(acquired.Children).ChainRootId);
        Assert.Equal(acquired.ChainGeneration, Assert.Single(acquired.Children).ChainGeneration);
        Assert.Empty(await _provider.AcquireImmediateTimeTickersAsync([scheduled.Id]));
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_AlreadyLockedByOther_CannotAcquire()
    {
        var ticker = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: "other-node",
            lockedAt: _fixedNow.AddMinutes(-1));
        await SeedTimeTickers(ticker);

        var results = await _provider.AcquireImmediateTimeTickersAsync(new[] { ticker.Id }, CancellationToken.None);

        // WhereCanAcquire: (Idle/Queued && lockHolder == _lockHolder) || (Idle/Queued && lockedAt == null)
        // This ticker is locked by "other-node" and lockedAt is not null, so it can't be acquired
        Assert.Empty(results);
    }

    [Fact]
    public async Task UpdateExecutionProgressAsync_FencesTheActiveRootGeneration()
    {
        var token = Guid.NewGuid();
        var ticker = CreateTimeTicker(
            status: TickerStatus.InProgress,
            lockHolder: NodeId,
            lockedAt: _fixedNow);
        ticker.AcquisitionToken = token;
        ticker.ChainRootId = ticker.Id;
        ticker.ChainGeneration = token;
        await SeedTimeTickers(ticker);

        var accepted = await _provider.UpdateExecutionProgressAsync(new TickerProgressUpdate
        {
            TickerId = ticker.Id,
            Type = TickerType.TimeTicker,
            AcquisitionToken = token,
            Percent = 45,
            Message = "Importing invoices",
            UpdatedAtUtc = _fixedNow.AddSeconds(2),
        });
        var rejected = await _provider.UpdateExecutionProgressAsync(new TickerProgressUpdate
        {
            TickerId = ticker.Id,
            Type = TickerType.TimeTicker,
            AcquisitionToken = Guid.NewGuid(),
            Percent = 90,
            Message = "Stale update",
            UpdatedAtUtc = _fixedNow.AddSeconds(3),
        });

        Assert.True(accepted);
        Assert.False(rejected);
        using var db = CreateVerifyContext();
        var stored = await db.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(45, stored.ProgressPercent);
        Assert.Equal("Importing invoices", stored.ProgressMessage);
        Assert.Equal(_fixedNow.AddSeconds(2), stored.ProgressUpdatedAt);
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_QueuedBySameNode_CanAcquire()
    {
        var ticker = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: NodeId,
            lockedAt: _fixedNow.AddMinutes(-1));
        await SeedTimeTickers(ticker);

        var results = await _provider.AcquireImmediateTimeTickersAsync(new[] { ticker.Id }, CancellationToken.None);

        Assert.Single(results);
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_SkipsRowAlreadyInProgressUnderSameNode()
    {
        // One row this invocation can legitimately acquire...
        var idle = CreateTimeTicker(
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        // ...and one this same node already holds from an earlier acquisition.
        // WhereCanAcquire cannot transition it, so this call did NOT acquire it —
        // the read-back must not resurface it (that would re-dispatch a running job).
        var alreadyRunning = CreateTimeTicker(
            status: TickerStatus.InProgress,
            lockHolder: NodeId,
            lockedAt: _fixedNow.AddMinutes(-5),
            updatedAt: _fixedNow.AddMinutes(-5));
        await SeedTimeTickers(idle, alreadyRunning);

        var results = await _provider.AcquireImmediateTimeTickersAsync(
            new[] { idle.Id, alreadyRunning.Id }, CancellationToken.None);

        // Only the Idle row was acquired by this invocation.
        Assert.Single(results);
        Assert.Equal(idle.Id, results[0].Id);

        using var ctx = CreateVerifyContext();
        var idleRow = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == idle.Id);
        Assert.Equal(TickerStatus.InProgress, idleRow.Status);
        Assert.Equal(_fixedNow, idleRow.LockedAt);

        // The pre-existing InProgress row was left untouched by this invocation.
        var runningRow = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == alreadyRunning.Id);
        Assert.Equal(TickerStatus.InProgress, runningRow.Status);
        Assert.Equal(_fixedNow.AddMinutes(-5), runningRow.LockedAt);
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_RollsBackEarlierRows_WhenLaterUpdateFails()
    {
        var first = CreateTimeTicker(status: TickerStatus.Idle);
        var second = CreateTimeTicker(status: TickerStatus.Idle);
        await SeedTimeTickers(first, second);

        await _seedContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE AcquisitionUpdateCount (Value INTEGER NOT NULL);
            INSERT INTO AcquisitionUpdateCount VALUES (0);
            CREATE TRIGGER FailSecondAcquisition
            BEFORE UPDATE ON TimeTickers
            BEGIN
                UPDATE AcquisitionUpdateCount SET Value = Value + 1;
                SELECT CASE WHEN (SELECT Value FROM AcquisitionUpdateCount) = 2
                    THEN RAISE(ABORT, 'forced acquisition failure') END;
            END;
            """);

        await Assert.ThrowsAsync<SqliteException>(() =>
            _provider.AcquireImmediateTimeTickersAsync([first.Id, second.Id], CancellationToken.None));

        using var ctx = CreateVerifyContext();
        var rows = await ctx.Set<TimeTickerEntity>()
            .AsNoTracking()
            .Where(x => x.Id == first.Id || x.Id == second.Id)
            .ToArrayAsync();

        Assert.Equal(2, rows.Length);
        Assert.All(rows, row =>
        {
            Assert.Equal(TickerStatus.Idle, row.Status);
            Assert.Null(row.LockHolder);
            Assert.Null(row.LockedAt);
            Assert.Null(row.AcquisitionToken);
        });
    }

    // =========================================================================
    // 8. ReleaseAcquiredTimeTickers
    // =========================================================================

    [Fact]
    public async Task ReleaseAcquiredTimeTickers_ReleasesLocksOnMatchingTickers()
    {
        var ticker = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: NodeId,
            lockedAt: _fixedNow);
        ticker.LeaseUntil = _fixedNow.AddMinutes(5);
        ticker.AcquisitionToken = Guid.NewGuid();
        await SeedTimeTickers(ticker);

        await _provider.ReleaseAcquiredTimeTickers(new[] { ticker.Id }, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker.Id);
        Assert.Equal(TickerStatus.Idle, dbTicker.Status);
        Assert.Null(dbTicker.LockHolder);
        Assert.Null(dbTicker.LockedAt);
        Assert.Null(dbTicker.LeaseUntil);
        Assert.Null(dbTicker.AcquisitionToken);
    }

    [Fact]
    public async Task ReleaseAcquiredTimeTickers_DoesNotReleaseOtherNodesLocks()
    {
        var ticker = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: "other-node",
            lockedAt: _fixedNow);
        await SeedTimeTickers(ticker);

        await _provider.ReleaseAcquiredTimeTickers(new[] { ticker.Id }, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker.Id);
        // WhereCanAcquire won't match: lockHolder is "other-node" and lockedAt is not null
        Assert.Equal("other-node", dbTicker.LockHolder);
        Assert.Equal(TickerStatus.Queued, dbTicker.Status);
    }

    // =========================================================================
    // 9. GetEarliestTimeTickers
    // =========================================================================

    [Fact]
    public async Task GetEarliestTimeTickers_ReturnsEarliestAcquirableTickers()
    {
        var execTime = _fixedNow.AddMilliseconds(500);
        var ticker = CreateTimeTicker(
            executionTime: execTime,
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        ticker.RequestContractVersion = 21;
        ticker.RequestContractFingerprint = "sha256:ef-time-contract";
        await SeedTimeTickers(ticker);

        var results = await _provider.GetEarliestTimeTickers(CancellationToken.None);

        Assert.Single(results);
        Assert.Equal(ticker.Id, results[0].Id);
        Assert.Equal(ticker.RequestContractVersion, results[0].RequestContractVersion);
        Assert.Equal(ticker.RequestContractFingerprint, results[0].RequestContractFingerprint);
    }

    [Fact]
    public async Task GetEarliestTimeTickers_PrioritizesOverdueWorkAndKeepsOwnershipAndStatusFilters()
    {
        var oldest = CreateTimeTicker(executionTime: _fixedNow.AddMinutes(-5));
        var overdue = CreateTimeTicker(executionTime: _fixedNow.AddSeconds(-5));
        var future = CreateTimeTicker(executionTime: _fixedNow.AddMinutes(5));
        var excluded = new[]
        {
            TickerStatus.InProgress, TickerStatus.Done, TickerStatus.DueDone, TickerStatus.Failed,
            TickerStatus.Cancelled, TickerStatus.Skipped
        }.Select(status => CreateTimeTicker(executionTime: _fixedNow.AddHours(-1), status: status)).ToArray();
        var foreignLease = CreateTimeTicker(executionTime: _fixedNow.AddHours(-1),
            status: TickerStatus.Queued, lockHolder: "other-node", lockedAt: _fixedNow);
        foreignLease.LeaseUntil = _fixedNow.AddMinutes(1);
        foreignLease.AcquisitionToken = Guid.NewGuid();
        var foreignPartition = CreateTimeTicker(executionTime: _fixedNow.AddHours(-1));
        foreignPartition.ApplicationNamespaceKey = "other-application";
        await SeedTimeTickers([oldest, overdue, future, foreignLease, foreignPartition, .. excluded]);

        foreach (var expected in new[] { oldest, overdue, future })
        {
            var next = Assert.Single(await _provider.GetEarliestTimeTickers(CancellationToken.None));
            Assert.Equal(expected.Id, next.Id);
            Assert.Equal(expected.ExecutionTime, next.ExecutionTime);
            Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([next.Id]));
        }
        Assert.Empty(await _provider.GetEarliestTimeTickers(CancellationToken.None));
        using var verify = CreateVerifyContext();
        var retainedLease = await verify.Set<TimeTickerEntity>().SingleAsync(x => x.Id == foreignLease.Id);
        Assert.Equal(foreignLease.AcquisitionToken, retainedLease.AcquisitionToken);
        Assert.Equal("other-node", retainedLease.LockHolder);
    }

    [Fact]
    public async Task GetEarliestTimeTickers_IgnoresLockedByOtherNode()
    {
        var execTime = _fixedNow.AddMilliseconds(500);
        var ticker = CreateTimeTicker(
            executionTime: execTime,
            status: TickerStatus.Queued,
            lockHolder: "other-node",
            lockedAt: _fixedNow);
        await SeedTimeTickers(ticker);

        var results = await _provider.GetEarliestTimeTickers(CancellationToken.None);
        Assert.Empty(results);
    }

    [Fact]
    public async Task GetEarliestTimeTickers_ReturnsEmptyWhenNoneAvailable()
    {
        var results = await _provider.GetEarliestTimeTickers(CancellationToken.None);
        Assert.Empty(results);
    }

    // =========================================================================
    // 10. InsertCronTickers
    // =========================================================================

    [Fact]
    public async Task InsertCronTickers_InsertsAndVerifiesInDb()
    {
        var cron1 = CreateCronTicker();
        var cron2 = CreateCronTicker(function: "AnotherCron");

        var result = await _provider.InsertCronTickers(new[] { cron1, cron2 }, CancellationToken.None);

        Assert.Equal(2, result);

        using var ctx = CreateVerifyContext();
        var allCrons = await ctx.Set<CronTickerEntity>().AsNoTracking().ToListAsync();
        Assert.Equal(2, allCrons.Count);
        Assert.Contains(allCrons, c => c.Id == cron1.Id);
        Assert.Contains(allCrons, c => c.Id == cron2.Id);
    }

    // =========================================================================
    // 11. UpdateCronTickers
    // =========================================================================

    [Fact]
    public async Task UpdateCronTickers_UpdatesAndVerifies()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        cron.Expression = "0 0 * * *";
        cron.Function = "UpdatedCronFunc";

        var result = await _provider.UpdateCronTickers(new[] { cron }, CancellationToken.None);

        Assert.Equal(1, result);

        using var ctx = CreateVerifyContext();
        var updated = await ctx.Set<CronTickerEntity>().AsNoTracking().FirstAsync(c => c.Id == cron.Id);
        Assert.Equal("0 0 * * *", updated.Expression);
        Assert.Equal("UpdatedCronFunc", updated.Function);
    }

    // =========================================================================
    // 12. RemoveCronTickers
    // =========================================================================

    [Fact]
    public async Task RemoveCronTickers_DeletesAndVerifies()
    {
        var cron1 = CreateCronTicker();
        var cron2 = CreateCronTicker(function: "KeepMe");
        await SeedCronTickers(cron1, cron2);

        var result = await _provider.RemoveCronTickers(new[] { cron1.Id }, CancellationToken.None);

        Assert.Equal(1, result);

        using var ctx = CreateVerifyContext();
        var remaining = await ctx.Set<CronTickerEntity>().AsNoTracking().ToListAsync();
        Assert.Single(remaining);
        Assert.Equal(cron2.Id, remaining[0].Id);
    }

    // =========================================================================
    // 13. QueueCronTickerOccurrences — new occurrence (Upsert + NoUpdate)
    // =========================================================================

    [Fact]
    public async Task QueueCronTickerOccurrences_NewOccurrence_InsertsWithUpsert()
    {
        var cron = CreateCronTicker();
        cron.RequestContractVersion = 12;
        cron.RequestContractFingerprint = "sha256:ef-queued-contract";
        await SeedCronTickers(cron);

        var executionTime = _fixedNow.AddMinutes(5);
        var managerContext = new InternalManagerContext(cron.Id)
        {
            FunctionName = cron.Function,
            Expression = cron.Expression,
            RequestContractVersion = cron.RequestContractVersion,
            RequestContractFingerprint = cron.RequestContractFingerprint,
            NextCronOccurrence = null // signals new insert path
        };

        var input = (Key: executionTime, Items: new[] { managerContext });

        var results = await ToListAsync(_provider.QueueCronTickerOccurrences(input, CancellationToken.None));

        Assert.Single(results);
        Assert.Equal(cron.Id, results[0].CronTickerId);
        Assert.Equal(executionTime, results[0].ExecutionTime);
        Assert.Equal(TickerStatus.Queued, results[0].Status);
        Assert.Equal(NodeId, results[0].LockHolder);
        Assert.NotNull(results[0].CronTicker);
        Assert.Equal(cron.Function, results[0].CronTicker.Function);
        Assert.Equal(cron.RequestContractVersion, results[0].CronTicker.RequestContractVersion);
        Assert.Equal(cron.RequestContractFingerprint, results[0].CronTicker.RequestContractFingerprint);

        // Verify in DB
        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>().AsNoTracking().FirstAsync();
        Assert.Equal(TickerStatus.Queued, dbOcc.Status);
        Assert.Equal(NodeId, dbOcc.LockHolder);
    }

    // =========================================================================
    // 14. QueueCronTickerOccurrences — duplicate (ExecutionTime, CronTickerId) is skipped
    // =========================================================================

    [Fact]
    public async Task QueueCronTickerOccurrences_DuplicateExecutionTimeAndCronTickerId_SkippedByUpsert()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var executionTime = _fixedNow.AddMinutes(5);

        // Seed an existing occurrence with the same (CronTickerId, ExecutionTime)
        var existingOcc = CreateCronOccurrence(cron.Id, executionTime: executionTime, status: TickerStatus.Queued);
        await SeedCronOccurrences(existingOcc);

        var managerContext = new InternalManagerContext(cron.Id)
        {
            FunctionName = cron.Function,
            Expression = cron.Expression,
            NextCronOccurrence = null // new insert path, but Upsert .NoUpdate() will skip
        };

        var input = (Key: executionTime, Items: new[] { managerContext });

        var results = await ToListAsync(_provider.QueueCronTickerOccurrences(input, CancellationToken.None));

        // Should be empty: Upsert with NoUpdate returns 0 affected when row exists
        Assert.Empty(results);

        // Verify original occurrence is unchanged
        using var ctx = CreateVerifyContext();
        var count = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>().CountAsync();
        Assert.Equal(1, count);
    }

    // =========================================================================
    // 15. QueueCronTickerOccurrences — re-queue existing occurrence (update path)
    // =========================================================================

    [Fact]
    public async Task QueueCronTickerOccurrences_RequeueExistingOccurrence_UpdatesViaExecuteUpdate()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var executionTime = _fixedNow.AddMinutes(5);
        var existingOcc = CreateCronOccurrence(
            cron.Id,
            executionTime: executionTime,
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        await SeedCronOccurrences(existingOcc);

        var managerContext = new InternalManagerContext(cron.Id)
        {
            FunctionName = cron.Function,
            Expression = cron.Expression,
            NextCronOccurrence = new NextCronOccurrence(existingOcc.Id, existingOcc.CreatedAt)
        };

        var input = (Key: executionTime, Items: new[] { managerContext });

        var results = await ToListAsync(_provider.QueueCronTickerOccurrences(input, CancellationToken.None));

        Assert.Single(results);
        Assert.Equal(existingOcc.Id, results[0].Id);
        Assert.Equal(TickerStatus.Queued, results[0].Status);
        Assert.Equal(NodeId, results[0].LockHolder);

        // Verify in DB
        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking()
            .FirstAsync(o => o.Id == existingOcc.Id);
        Assert.Equal(TickerStatus.Queued, dbOcc.Status);
        Assert.Equal(NodeId, dbOcc.LockHolder);
    }

    // =========================================================================
    // 16. GetEarliestAvailableCronOccurrence
    // =========================================================================

    [Fact]
    public async Task GetEarliestAvailableCronOccurrence_ReturnsEarliestAcquirable()
    {
        var cron = CreateCronTicker();
        cron.RequestContractVersion = 11;
        cron.RequestContractFingerprint = "sha256:ef-cron-contract";
        await SeedCronTickers(cron);

        // Within the 1-second main scheduler window: >= now.AddSeconds(-1)
        var execTime = _fixedNow.AddMilliseconds(200);
        var occ = CreateCronOccurrence(
            cron.Id,
            executionTime: execTime,
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        await SeedCronOccurrences(occ);

        var result = await _provider.GetEarliestAvailableCronOccurrence(new[] { cron.Id }, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(occ.Id, result.Id);
        Assert.Equal(cron.Id, result.CronTickerId);
        Assert.NotNull(result.CronTicker);
        Assert.Equal(cron.Function, result.CronTicker.Function);
        Assert.Equal(11, result.CronTicker.RequestContractVersion);
        Assert.Equal("sha256:ef-cron-contract", result.CronTicker.RequestContractFingerprint);
    }

    [Fact]
    public async Task GetEarliestAvailableCronOccurrence_ReturnsOverdueOccurrenceWithOriginalTime()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        // Overdue occurrences must remain eligible for normal scheduling.
        var oldTime = _fixedNow.AddSeconds(-5);
        var occ = CreateCronOccurrence(cron.Id, executionTime: oldTime, status: TickerStatus.Idle);
        await SeedCronOccurrences(occ);

        var result = await _provider.GetEarliestAvailableCronOccurrence(new[] { cron.Id }, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(occ.Id, result.Id);
        Assert.Equal(oldTime, result.ExecutionTime);
    }

    // =========================================================================
    // 17. QueueTimedOutCronTickerOccurrences
    // =========================================================================

    [Fact]
    public async Task QueueTimedOutCronTickerOccurrences_PicksUpOldOccurrences()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        // Execution time older than fallbackThreshold (now - 1 second)
        var oldTime = _fixedNow.AddSeconds(-5);
        var occ = CreateCronOccurrence(
            cron.Id,
            executionTime: oldTime,
            status: TickerStatus.Idle,
            updatedAt: _fixedNow.AddHours(-1));
        await SeedCronOccurrences(occ);

        var results = await ToListAsync(_provider.QueueTimedOutCronTickerOccurrences(CancellationToken.None));

        Assert.Single(results);
        Assert.Equal(occ.Id, results[0].Id);
        Assert.Equal(oldTime, results[0].ExecutionTime);
        Assert.NotNull(results[0].AcquisitionToken);

        // Verify DB
        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking()
            .FirstAsync(o => o.Id == occ.Id);
        Assert.Equal(TickerStatus.InProgress, dbOcc.Status);
        Assert.Equal(NodeId, dbOcc.LockHolder);
        Assert.Equal(results[0].AcquisitionToken, dbOcc.AcquisitionToken);
    }

    [Fact]
    public async Task QueueTimedOutCronTickerOccurrences_IgnoresRecentOccurrences()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var recentTime = _fixedNow;
        var occ = CreateCronOccurrence(cron.Id, executionTime: recentTime, status: TickerStatus.Idle);
        await SeedCronOccurrences(occ);

        var results = await ToListAsync(_provider.QueueTimedOutCronTickerOccurrences(CancellationToken.None));
        Assert.Empty(results);
    }

    // =========================================================================
    // 18. InsertCronTickerOccurrences — bulk insert
    // =========================================================================

    [Fact]
    public async Task InsertCronTickerOccurrences_BulkInsertAndVerify()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var occ1 = CreateCronOccurrence(cron.Id, executionTime: _fixedNow.AddMinutes(1));
        var occ2 = CreateCronOccurrence(cron.Id, executionTime: _fixedNow.AddMinutes(2));

        var result = await _provider.InsertCronTickerOccurrences(new[] { occ1, occ2 }, CancellationToken.None);

        Assert.Equal(2, result);

        using var ctx = CreateVerifyContext();
        var allOccs = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>().AsNoTracking().ToListAsync();
        Assert.Equal(2, allOccs.Count);
    }

    [Fact]
    public async Task GetLatestCronOccurrenceTimes_Returns_Maximum_Per_Requested_Cron()
    {
        var first = CreateCronTicker(function: "first");
        var second = CreateCronTicker(function: "second");
        await SeedCronTickers(first, second);
        await SeedCronOccurrences(
            CreateCronOccurrence(first.Id, executionTime: _fixedNow.AddMinutes(1)),
            CreateCronOccurrence(first.Id, executionTime: _fixedNow.AddMinutes(3)),
            CreateCronOccurrence(second.Id, executionTime: _fixedNow.AddMinutes(2)));

        var result = await _provider.GetLatestCronOccurrenceTimesAsync(
            [first.Id, second.Id, Guid.NewGuid()], CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.Equal(_fixedNow.AddMinutes(3), result[first.Id]);
        Assert.Equal(_fixedNow.AddMinutes(2), result[second.Id]);
    }

    // =========================================================================
    // 19. RemoveCronTickerOccurrences — bulk delete
    // =========================================================================

    [Fact]
    public async Task RemoveCronTickerOccurrences_BulkDeleteAndVerify()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var occ1 = CreateCronOccurrence(cron.Id, executionTime: _fixedNow.AddMinutes(1));
        var occ2 = CreateCronOccurrence(cron.Id, executionTime: _fixedNow.AddMinutes(2));
        await SeedCronOccurrences(occ1, occ2);

        var result = await _provider.RemoveCronTickerOccurrences(new[] { occ1.Id }, CancellationToken.None);

        Assert.Equal(1, result);

        using var ctx = CreateVerifyContext();
        var remaining = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>().AsNoTracking().ToListAsync();
        Assert.Single(remaining);
        Assert.Equal(occ2.Id, remaining[0].Id);
    }

    [Fact]
    public async Task RemoveCronTickerOccurrences_DoesNotDeleteAcquiredOccurrence()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);
        var occurrence = CreateCronOccurrence(cron.Id, executionTime: _fixedNow);
        await SeedCronOccurrences(occurrence);
        Assert.Single(await _provider.AcquireImmediateCronOccurrencesAsync([occurrence.Id], CancellationToken.None));

        Assert.Equal(0, await _provider.RemoveCronTickerOccurrences([occurrence.Id], CancellationToken.None));

        using var ctx = CreateVerifyContext();
        Assert.Equal(TickerStatus.InProgress, (await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking().SingleAsync(x => x.Id == occurrence.Id)).Status);
    }

    // =========================================================================
    // 20. AcquireImmediateCronOccurrencesAsync
    // =========================================================================

    [Fact]
    public async Task AcquireImmediateCronOccurrencesAsync_AcquiresIdleOccurrences()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var occ = CreateCronOccurrence(
            cron.Id,
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        await SeedCronOccurrences(occ);

        var results = await _provider.AcquireImmediateCronOccurrencesAsync(new[] { occ.Id }, CancellationToken.None);

        Assert.Single(results);

        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking()
            .FirstAsync(o => o.Id == occ.Id);
        Assert.Equal(TickerStatus.InProgress, dbOcc.Status);
        Assert.Equal(NodeId, dbOcc.LockHolder);
        Assert.Equal(_fixedNow, dbOcc.LockedAt);
    }

    [Fact]
    public async Task AcquireImmediateCronOccurrencesAsync_EmptyIds_ReturnsEmpty()
    {
        var results = await _provider.AcquireImmediateCronOccurrencesAsync(Array.Empty<Guid>(), CancellationToken.None);
        Assert.Empty(results);
    }

    [Fact]
    public async Task AcquireImmediateCronOccurrencesAsync_LockedByOtherNode_CannotAcquire()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var occ = CreateCronOccurrence(
            cron.Id,
            status: TickerStatus.Queued,
            lockHolder: "other-node",
            lockedAt: _fixedNow.AddMinutes(-1));
        await SeedCronOccurrences(occ);

        var results = await _provider.AcquireImmediateCronOccurrencesAsync(new[] { occ.Id }, CancellationToken.None);
        Assert.Empty(results);
    }

    [Fact]
    public async Task AcquireCronOccurrenceOnDemand_RevivesSameRowAndRemovesPreviousResult()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);
        var occurrence = CreateCronOccurrence(
            cron.Id, status: TickerStatus.Failed, lockHolder: "old-owner",
            lockedAt: _fixedNow.AddMinutes(-5));
        occurrence.LeaseUntil = _fixedNow.AddMinutes(-4);
        occurrence.RetryCount = 2;
        occurrence.ExceptionMessage = "old failure";
        occurrence.ExecutedAt = _fixedNow.AddMinutes(-3);
        occurrence.ElapsedTime = 1500;
        occurrence.ProgressPercent = 75;
        occurrence.ProgressMessage = "old progress";
        await SeedCronOccurrences(occurrence);
        _seedContext.Set<CronTickerOccurrenceResultEntity<CronTickerEntity>>().Add(new()
        {
            TickerId = occurrence.Id,
            Payload = [1, 2, 3],
            EnvelopeVersion = 1,
            MediaType = "application/octet-stream"
        });
        await _seedContext.SaveChangesAsync();
        DetachAll();

        var acquired = await _provider.AcquireCronOccurrenceOnDemandAsync(
            occurrence.Id, _fixedNow, CancellationToken.None);

        Assert.NotNull(acquired);
        Assert.Equal(occurrence.Id, acquired.Id);
        Assert.NotNull(acquired.CronTicker);
        using var verify = CreateVerifyContext();
        var persisted = await verify.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking().SingleAsync(row => row.Id == occurrence.Id);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal(NodeId, persisted.LockHolder);
        Assert.Equal(_fixedNow, persisted.ExecutionTime);
        Assert.Equal(0, persisted.RetryCount);
        Assert.Null(persisted.ExceptionMessage);
        Assert.Null(persisted.ExecutedAt);
        Assert.Null(persisted.ProgressPercent);
        Assert.Null(persisted.ProgressMessage);
        Assert.False(await verify.Set<CronTickerOccurrenceResultEntity<CronTickerEntity>>()
            .AnyAsync(row => row.TickerId == occurrence.Id));
    }

    [Fact]
    public async Task AcquireCronOccurrenceOnDemand_ConcurrentCalls_ExactlyOneWins()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);
        var occurrence = CreateCronOccurrence(cron.Id, status: TickerStatus.Failed);
        await SeedCronOccurrences(occurrence);

        var results = await Task.WhenAll(
            _provider.AcquireCronOccurrenceOnDemandAsync(
                occurrence.Id, _fixedNow, CancellationToken.None),
            _provider.AcquireCronOccurrenceOnDemandAsync(
                occurrence.Id, _fixedNow, CancellationToken.None));

        Assert.Single(results, result => result != null);
    }

    // =========================================================================
    // 21. ReleaseAcquiredCronTickerOccurrences
    // =========================================================================

    [Fact]
    public async Task ReleaseAcquiredCronTickerOccurrences_ReleasesLocks()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var occ = CreateCronOccurrence(
            cron.Id,
            status: TickerStatus.Queued,
            lockHolder: NodeId,
            lockedAt: _fixedNow);
        occ.LeaseUntil = _fixedNow.AddMinutes(5);
        occ.AcquisitionToken = Guid.NewGuid();
        await SeedCronOccurrences(occ);

        await _provider.ReleaseAcquiredCronTickerOccurrences(new[] { occ.Id }, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking()
            .FirstAsync(o => o.Id == occ.Id);
        Assert.Equal(TickerStatus.Idle, dbOcc.Status);
        Assert.Null(dbOcc.LockHolder);
        Assert.Null(dbOcc.LockedAt);
        Assert.Null(dbOcc.LeaseUntil);
        Assert.Null(dbOcc.AcquisitionToken);
    }

    [Fact]
    public async Task ReleaseAcquiredCronTickerOccurrences_DoesNotReleaseOtherNodesLocks()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var occ = CreateCronOccurrence(
            cron.Id,
            status: TickerStatus.Queued,
            lockHolder: "other-node",
            lockedAt: _fixedNow);
        await SeedCronOccurrences(occ);

        await _provider.ReleaseAcquiredCronTickerOccurrences(new[] { occ.Id }, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking()
            .FirstAsync(o => o.Id == occ.Id);
        Assert.Equal("other-node", dbOcc.LockHolder);
        Assert.Equal(TickerStatus.Queued, dbOcc.Status);
    }

    // =========================================================================
    // 22. ReleaseDeadNodeTimeTickerResources
    // =========================================================================

    [Fact]
    public async Task ReleaseDeadNodeTimeTickerResources_ReleasesIdleAndQueuedTickers()
    {
        var deadNode = "dead-node-1";
        // Idle ticker locked by dead node (LockedAt null means WhereCanAcquire matches)
        var idleTicker = CreateTimeTicker(
            status: TickerStatus.Idle,
            lockHolder: deadNode,
            lockedAt: null);
        idleTicker.AcquisitionToken = Guid.NewGuid();
        await SeedTimeTickers(idleTicker);

        await _provider.ReleaseDeadNodeTimeTickerResources(deadNode, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == idleTicker.Id);
        Assert.Equal(TickerStatus.Idle, dbTicker.Status);
        Assert.Null(dbTicker.LockHolder);
        Assert.Null(dbTicker.LockedAt);
    }

    [Fact]
    public async Task ReleaseDeadNodeTimeTickerResources_ReleasesInProgressTickers()
    {
        var deadNode = "dead-node-1";
        // InProgress ticker owned by dead node — second ExecuteUpdateAsync call handles this
        var inProgressTicker = CreateTimeTicker(
            status: TickerStatus.InProgress,
            lockHolder: deadNode,
            lockedAt: _fixedNow.AddMinutes(-10));
        inProgressTicker.AcquisitionToken = Guid.NewGuid();
        await SeedTimeTickers(inProgressTicker);

        await _provider.ReleaseDeadNodeTimeTickerResources(deadNode, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == inProgressTicker.Id);
        // The second query releases InProgress tickers back to Idle
        Assert.Equal(TickerStatus.Idle, dbTicker.Status);
        Assert.Null(dbTicker.LockHolder);
        Assert.Null(dbTicker.LockedAt);
    }

    [Fact]
    public async Task ReleaseDeadNodeTimeTickerResources_DoesNotAffectOtherNodes()
    {
        var deadNode = "dead-node-1";
        var healthyTicker = CreateTimeTicker(
            status: TickerStatus.InProgress,
            lockHolder: "healthy-node",
            lockedAt: _fixedNow);
        await SeedTimeTickers(healthyTicker);

        await _provider.ReleaseDeadNodeTimeTickerResources(deadNode, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == healthyTicker.Id);
        Assert.Equal(TickerStatus.InProgress, dbTicker.Status);
        Assert.Equal("healthy-node", dbTicker.LockHolder);
    }

    // =========================================================================
    // 23. ReleaseDeadNodeOccurrenceResources
    // =========================================================================

    [Fact]
    public async Task ReleaseDeadNodeOccurrenceResources_ReleasesIdleAndQueuedOccurrences()
    {
        var deadNode = "dead-node-1";
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        // Occurrence that is Idle with the dead node's lockHolder but no lockedAt
        // WhereCanAcquire will match: (Idle && lockedAt == null)
        var idleOcc = CreateCronOccurrence(
            cron.Id,
            status: TickerStatus.Idle,
            lockHolder: deadNode,
            lockedAt: null);
        idleOcc.AcquisitionToken = Guid.NewGuid();
        await SeedCronOccurrences(idleOcc);

        await _provider.ReleaseDeadNodeOccurrenceResources(deadNode, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking()
            .FirstAsync(o => o.Id == idleOcc.Id);
        Assert.Equal(TickerStatus.Idle, dbOcc.Status);
        Assert.Null(dbOcc.LockHolder);
        Assert.Null(dbOcc.LockedAt);
    }

    [Fact]
    public async Task ReleaseDeadNodeOccurrenceResources_ReleasesInProgressOccurrences()
    {
        var deadNode = "dead-node-1";
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        // InProgress occurrence owned by dead node
        var inProgressOcc = CreateCronOccurrence(
            cron.Id,
            status: TickerStatus.InProgress,
            lockHolder: deadNode,
            lockedAt: _fixedNow.AddMinutes(-10));
        inProgressOcc.AcquisitionToken = Guid.NewGuid();
        await SeedCronOccurrences(inProgressOcc);

        await _provider.ReleaseDeadNodeOccurrenceResources(deadNode, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking()
            .FirstAsync(o => o.Id == inProgressOcc.Id);
        Assert.Equal(TickerStatus.Idle, dbOcc.Status);
        Assert.Null(dbOcc.LockHolder);
        Assert.Null(dbOcc.LockedAt);
    }

    [Fact]
    public async Task ReleaseDeadNodeOccurrenceResources_DoesNotAffectOtherNodes()
    {
        var deadNode = "dead-node-1";
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var healthyOcc = CreateCronOccurrence(
            cron.Id,
            status: TickerStatus.InProgress,
            lockHolder: "healthy-node",
            lockedAt: _fixedNow);
        await SeedCronOccurrences(healthyOcc);

        await _provider.ReleaseDeadNodeOccurrenceResources(deadNode, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbOcc = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking()
            .FirstAsync(o => o.Id == healthyOcc.Id);
        Assert.Equal(TickerStatus.InProgress, dbOcc.Status);
        Assert.Equal("healthy-node", dbOcc.LockHolder);
    }

    [Fact]
    public async Task ReleaseDeadNodeResources_PreserveTerminalRowsEvenWithMatchingOwnerAndToken()
    {
        const string deadNode = "dead-node-terminal";
        var token = Guid.NewGuid();
        var ticker = CreateTimeTicker(
            status: TickerStatus.Done,
            lockHolder: deadNode,
            lockedAt: _fixedNow.AddMinutes(-10));
        ticker.AcquisitionToken = token;
        ticker.ChainGeneration = token;
        await SeedTimeTickers(ticker);

        var cron = CreateCronTicker();
        await SeedCronTickers(cron);
        var occurrence = CreateCronOccurrence(
            cron.Id,
            status: TickerStatus.Failed,
            lockHolder: deadNode,
            lockedAt: _fixedNow.AddMinutes(-10));
        occurrence.AcquisitionToken = token;
        await SeedCronOccurrences(occurrence);

        await _provider.ReleaseDeadNodeTimeTickerResources(deadNode, CancellationToken.None);
        await _provider.ReleaseDeadNodeOccurrenceResources(deadNode, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var dbTicker = await ctx.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(TickerStatus.Done, dbTicker.Status);
        Assert.Equal(deadNode, dbTicker.LockHolder);
        Assert.Equal(token, dbTicker.AcquisitionToken);
        Assert.Equal(token, dbTicker.ChainGeneration);

        var dbOccurrence = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>().AsNoTracking()
            .SingleAsync(x => x.Id == occurrence.Id);
        Assert.Equal(TickerStatus.Failed, dbOccurrence.Status);
        Assert.Equal(deadNode, dbOccurrence.LockHolder);
        Assert.Equal(token, dbOccurrence.AcquisitionToken);
    }

    [Fact]
    public async Task RecoverStaleTickers_ReleasesOnlyAgedIdleOrQueuedOwnership()
    {
        var stale = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: "test-node-1:123:predecessor",
            lockedAt: _fixedNow.AddMinutes(-3));
        var liveSibling = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: "test-node-1:456:live-sibling",
            lockedAt: _fixedNow.AddMinutes(-1));
        var staleLegacyIdle = CreateTimeTicker(
            status: TickerStatus.Idle,
            lockHolder: "test-node-1:789:legacy",
            lockedAt: _fixedNow.AddMinutes(-3));
        await SeedTimeTickers(stale, liveSibling, staleLegacyIdle);

        await _provider.RecoverStaleTickers(3, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var recovered = await ctx.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == stale.Id);
        Assert.Equal(TickerStatus.Idle, recovered.Status);
        Assert.Null(recovered.LockHolder);
        Assert.Null(recovered.LockedAt);
        Assert.Null(recovered.AcquisitionToken);

        var recoveredLegacyIdle = await ctx.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == staleLegacyIdle.Id);
        Assert.Equal(TickerStatus.Idle, recoveredLegacyIdle.Status);
        Assert.Null(recoveredLegacyIdle.LockHolder);
        Assert.Null(recoveredLegacyIdle.LockedAt);

        var preserved = await ctx.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == liveSibling.Id);
        Assert.Equal(TickerStatus.Queued, preserved.Status);
        Assert.Equal("test-node-1:456:live-sibling", preserved.LockHolder);
    }

    [Fact]
    public async Task TransitionQueuedTimeTickers_BindsLeasesAsParameters_AndKeepsExactWinnersAcrossPaddedBatches()
    {
        var commands = new SqlCapture();
        var options = new DbContextOptionsBuilder<TestTickerQDbContext>()
            .UseSqlite(_connection).AddInterceptors(commands).Options;
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<TestTickerQDbContext>>(new PooledDbContextFactory<TestTickerQDbContext>(options))
            .BuildServiceProvider();
        var schedulerOptions = new SchedulerOptionsBuilder { NodeIdentifier = LogicalNodeId };
        var owner = schedulerOptions.ExecutionOwnerId; // each options instance owns its own nonce
        var provider = new TestableProvider(services, _clock, schedulerOptions, _redisContext);

        async Task<(Guid[] Winners, Guid[] Expected, string[] Sql, Guid[] Ids)> TransitionBatchAsync()
        {
            var rows = Enumerable.Range(0, 3).Select(_ =>
            {
                var row = CreateTimeTicker(status: TickerStatus.Queued, lockHolder: owner,
                    lockedAt: _fixedNow.AddSeconds(-1));
                row.AcquisitionToken = Guid.NewGuid();
                return row;
            }).ToArray();
            await SeedTimeTickers(rows);
            commands.Clear();
            // Three leases pad to four slots; the middle lease names a stale generation.
            var winners = await provider.TransitionQueuedTimeTickersToInProgressAsync(
            [
                new AcquisitionLease(rows[0].Id, rows[0].AcquisitionToken),
                new AcquisitionLease(rows[1].Id, Guid.NewGuid()),
                new AcquisitionLease(rows[2].Id, rows[2].AcquisitionToken)
            ], CancellationToken.None);
            return (winners, [rows[0].Id, rows[2].Id], commands.Texts(), rows.Select(x => x.Id).ToArray());
        }

        var first = await TransitionBatchAsync();
        var second = await TransitionBatchAsync();

        foreach (var batch in new[] { first, second })
        {
            Assert.Equal(batch.Expected.OrderBy(x => x), batch.Winners.OrderBy(x => x));
            using var verify = CreateVerifyContext();
            var stale = await verify.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == batch.Ids[1]);
            Assert.Equal(TickerStatus.Queued, stale.Status);
            foreach (var sql in batch.Sql)
            foreach (var id in batch.Ids)
                Assert.DoesNotContain(id.ToString("D"), sql, StringComparison.OrdinalIgnoreCase);
        }
        Assert.NotEmpty(first.Sql);
        Assert.Equal(first.Sql, second.Sql);
    }

    private sealed class SqlCapture : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private readonly List<string> _texts = [];

        public void Clear() { lock (_texts) _texts.Clear(); }

        public string[] Texts()
        {
            lock (_texts)
                return _texts.Where(x => x.Contains("\"TimeTickers\"", StringComparison.Ordinal) &&
                                         x.Contains("\"AcquisitionToken\"", StringComparison.Ordinal)).ToArray();
        }

        private void Add(System.Data.Common.DbCommand command) { lock (_texts) _texts.Add(command.CommandText); }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>>
            ReaderExecutingAsync(System.Data.Common.DbCommand command,
                Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
                Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            Add(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task TransitionQueuedTimeTicker_RejectsStaleGenerationAndReturnsOnlyExactWinner()
    {
        var currentToken = Guid.NewGuid();
        var staleToken = Guid.NewGuid();
        var ticker = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: NodeId,
            lockedAt: _fixedNow.AddSeconds(-10));
        ticker.AcquisitionToken = currentToken;
        await SeedTimeTickers(ticker);

        var staleWinners = await _provider.TransitionQueuedTimeTickersToInProgressAsync(
            [new AcquisitionLease(ticker.Id, staleToken)], CancellationToken.None);

        Assert.Empty(staleWinners);
        using (var ctx = CreateVerifyContext())
        {
            var unchanged = await ctx.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == ticker.Id);
            Assert.Equal(TickerStatus.Queued, unchanged.Status);
            Assert.Equal(currentToken, unchanged.AcquisitionToken);
        }

        var winners = await _provider.TransitionQueuedTimeTickersToInProgressAsync(
            [new AcquisitionLease(ticker.Id, currentToken)], CancellationToken.None);

        Assert.Equal([ticker.Id], winners);
        using var verify = CreateVerifyContext();
        var transitioned = await verify.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(TickerStatus.InProgress, transitioned.Status);
        Assert.Equal(currentToken, transitioned.AcquisitionToken);
    }

    [Theory]
    [InlineData(TickerStatus.Failed)]
    [InlineData(TickerStatus.Done)]
    [InlineData(TickerStatus.DueDone)]
    [InlineData(TickerStatus.Cancelled)]
    [InlineData(TickerStatus.Skipped)]
    public async Task AcquireTimeTickerOnDemand_RevivesTerminalAndResetsExecutionMetadata(TickerStatus status)
    {
        var ticker = CreateTimeTicker(status: status, lockHolder: "old-owner", lockedAt: _fixedNow.AddMinutes(-5));
        ticker.RetryCount = 2;
        ticker.ExceptionMessage = "old failure";
        ticker.SkippedReason = "old skip";
        ticker.ExecutedAt = _fixedNow.AddMinutes(-4);
        ticker.ElapsedTime = 1234;
        ticker.StaleRestartCount = 2;
        ticker.LeaseUntil = _fixedNow.AddMinutes(-3);
        ticker.AcquisitionToken = Guid.NewGuid();
        await SeedTimeTickers(ticker);

        var acquired = await _provider.AcquireTimeTickerOnDemandAsync(
            ticker.Id, _fixedNow, CancellationToken.None);

        Assert.NotNull(acquired);
        Assert.NotNull(acquired.AcquisitionToken);
        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal(NodeId, persisted.LockHolder);
        Assert.Equal(0, persisted.RetryCount);
        Assert.Null(persisted.ExceptionMessage);
        Assert.Null(persisted.SkippedReason);
        Assert.Null(persisted.ExecutedAt);
        Assert.Equal(0, persisted.ElapsedTime);
        Assert.Equal(0, persisted.StaleRestartCount);
        Assert.Equal(acquired.AcquisitionToken, persisted.AcquisitionToken);
    }

    [Fact]
    public async Task AcquireTimeTickerOnDemand_ConcurrentCalls_ExactlyOneWins()
    {
        var ticker = CreateTimeTicker(status: TickerStatus.Failed);
        await SeedTimeTickers(ticker);

        var results = await Task.WhenAll(
            _provider.AcquireTimeTickerOnDemandAsync(ticker.Id, _fixedNow, CancellationToken.None),
            _provider.AcquireTimeTickerOnDemandAsync(ticker.Id, _fixedNow, CancellationToken.None));

        Assert.Single(results, result => result != null);
    }

    [Fact]
    public async Task AcquireTimeTickerOnDemand_InProgress_IsRejected()
    {
        var ticker = CreateTimeTicker(
            status: TickerStatus.InProgress, lockHolder: "live-owner", lockedAt: _fixedNow);
        await SeedTimeTickers(ticker);

        var result = await _provider.AcquireTimeTickerOnDemandAsync(
            ticker.Id, _fixedNow, CancellationToken.None);

        Assert.Null(result);
        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal("live-owner", persisted.LockHolder);
    }

    // =========================================================================
    // Additional edge cases
    // =========================================================================

    [Fact]
    public async Task ReleaseAcquiredTimeTickers_EmptyIds_ReleasesAllOwnedAndPreservesForeignOwner()
    {
        var ticker1 = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: NodeId,
            lockedAt: _fixedNow);
        ticker1.AcquisitionToken = Guid.NewGuid();
        ticker1.ChainGeneration = ticker1.AcquisitionToken;
        var ticker2 = CreateTimeTicker(
            status: TickerStatus.Queued,
            lockHolder: "other-node",
            lockedAt: _fixedNow);
        ticker2.AcquisitionToken = Guid.NewGuid();
        ticker2.ChainGeneration = ticker2.AcquisitionToken;
        var ticker3 = CreateTimeTicker(
            status: TickerStatus.InProgress,
            lockHolder: NodeId,
            lockedAt: _fixedNow);
        ticker3.AcquisitionToken = Guid.NewGuid();
        ticker3.ChainGeneration = ticker3.AcquisitionToken;
        await SeedTimeTickers(ticker1, ticker2, ticker3);

        await _provider.ReleaseAcquiredTimeTickers(Array.Empty<Guid>(), CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var db1 = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker1.Id);
        Assert.Equal(TickerStatus.Idle, db1.Status);
        Assert.Null(db1.LockHolder);
        Assert.Null(db1.AcquisitionToken);
        Assert.Null(db1.ChainGeneration);

        var db2 = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker2.Id);
        Assert.Equal(TickerStatus.Queued, db2.Status);
        Assert.Equal("other-node", db2.LockHolder);
        Assert.Equal(ticker2.AcquisitionToken, db2.AcquisitionToken);
        Assert.Equal(ticker2.ChainGeneration, db2.ChainGeneration);

        var db3 = await ctx.Set<TimeTickerEntity>().AsNoTracking().FirstAsync(t => t.Id == ticker3.Id);
        Assert.Equal(TickerStatus.InProgress, db3.Status);
        Assert.Equal(NodeId, db3.LockHolder);
        Assert.Equal(ticker3.AcquisitionToken, db3.AcquisitionToken);
        Assert.Equal(ticker3.ChainGeneration, db3.ChainGeneration);
    }

    [Fact]
    public async Task ReleaseAcquiredCronTickerOccurrences_EmptyIds_ReleasesAllOwnedAndPreservesForeignOwner()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var occ1 = CreateCronOccurrence(
            cron.Id,
            executionTime: _fixedNow.AddMinutes(1),
            status: TickerStatus.Queued,
            lockHolder: NodeId,
            lockedAt: _fixedNow);
        var occ2 = CreateCronOccurrence(
            cron.Id,
            executionTime: _fixedNow.AddMinutes(2),
            status: TickerStatus.Queued,
            lockHolder: "other-node",
            lockedAt: _fixedNow);
        occ1.AcquisitionToken = Guid.NewGuid();
        occ1.LeaseUntil = _fixedNow.AddMinutes(5);
        occ2.AcquisitionToken = Guid.NewGuid();
        occ2.LeaseUntil = _fixedNow.AddMinutes(5);
        var occ3 = CreateCronOccurrence(
            cron.Id,
            executionTime: _fixedNow.AddMinutes(3),
            status: TickerStatus.InProgress,
            lockHolder: NodeId,
            lockedAt: _fixedNow);
        occ3.AcquisitionToken = Guid.NewGuid();
        occ3.LeaseUntil = _fixedNow.AddMinutes(5);
        await SeedCronOccurrences(occ1, occ2, occ3);

        await _provider.ReleaseAcquiredCronTickerOccurrences(Array.Empty<Guid>(), CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var db1 = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking().FirstAsync(o => o.Id == occ1.Id);
        Assert.Equal(TickerStatus.Idle, db1.Status);
        Assert.Null(db1.LockHolder);
        Assert.Null(db1.AcquisitionToken);
        Assert.Null(db1.LeaseUntil);

        var db2 = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking().FirstAsync(o => o.Id == occ2.Id);
        Assert.Equal(TickerStatus.Queued, db2.Status);
        Assert.Equal("other-node", db2.LockHolder);
        Assert.Equal(occ2.AcquisitionToken, db2.AcquisitionToken);

        var db3 = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking().FirstAsync(o => o.Id == occ3.Id);
        Assert.Equal(TickerStatus.InProgress, db3.Status);
        Assert.Equal(NodeId, db3.LockHolder);
        Assert.Equal(occ3.AcquisitionToken, db3.AcquisitionToken);
    }

    [Fact]
    public async Task GetEarliestTimeTickers_ReturnsAllTickersInSameSecond()
    {
        // Multiple tickers in the same second should all be returned
        var baseTime = _fixedNow.AddMilliseconds(100);
        var ticker1 = CreateTimeTicker(
            executionTime: baseTime,
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        var ticker2 = CreateTimeTicker(
            executionTime: baseTime.AddMilliseconds(500),
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        // ticker3 is in the NEXT second — should not be returned
        var ticker3 = CreateTimeTicker(
            executionTime: baseTime.AddSeconds(1),
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        await SeedTimeTickers(ticker1, ticker2, ticker3);

        var results = await _provider.GetEarliestTimeTickers(CancellationToken.None);

        // ticker1 and ticker2 are in the same second, ticker3 is in the next
        Assert.Equal(2, results.Length);
        Assert.Contains(results, r => r.Id == ticker1.Id);
        Assert.Contains(results, r => r.Id == ticker2.Id);
    }

    [Fact]
    public async Task QueueTimedOutCronTickerOccurrences_IgnoresDoneStatus()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var oldTime = _fixedNow.AddSeconds(-5);
        // Occurrence with status Done should not be picked up
        var occ = CreateCronOccurrence(
            cron.Id,
            executionTime: oldTime,
            status: TickerStatus.Done,
            updatedAt: _fixedNow.AddHours(-1));
        await SeedCronOccurrences(occ);

        var results = await ToListAsync(_provider.QueueTimedOutCronTickerOccurrences(CancellationToken.None));

        // The method only picks up Idle or Queued occurrences
        Assert.Empty(results);
    }

    [Fact]
    public async Task AcquireImmediateTimeTickersAsync_MultipleTickers_AcquiresOnlyAcquirable()
    {
        var acquirable = CreateTimeTicker(
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        var locked = CreateTimeTicker(
            status: TickerStatus.InProgress,
            lockHolder: "other-node",
            lockedAt: _fixedNow);
        await SeedTimeTickers(acquirable, locked);

        var results = await _provider.AcquireImmediateTimeTickersAsync(
            new[] { acquirable.Id, locked.Id }, CancellationToken.None);

        Assert.Single(results);
        Assert.Equal(acquirable.Id, results[0].Id);
    }

    [Fact]
    public async Task GenerationFence_RejectsStaleSameNodeRenewalAndTerminalWrite()
    {
        var ticker = CreateTimeTicker(status: TickerStatus.Idle);
        await SeedTimeTickers(ticker);

        var first = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([ticker.Id], CancellationToken.None));
        Assert.NotNull(first.AcquisitionToken);

        await _provider.ReleaseDeadNodeTimeTickerResources(NodeId, CancellationToken.None);
        using (var releasedContext = CreateVerifyContext())
        {
            var released = await releasedContext.Set<TimeTickerEntity>().AsNoTracking()
                .SingleAsync(x => x.Id == ticker.Id);
            Assert.Null(released.AcquisitionToken);
        }

        var second = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync([ticker.Id], CancellationToken.None));
        Assert.NotNull(second.AcquisitionToken);
        Assert.NotEqual(first.AcquisitionToken, second.AcquisitionToken);

        var renewedUntil = _fixedNow.AddHours(1);
        var renewed = await _provider.RenewTimeTickerLeases(
            [new AcquisitionLease(ticker.Id, first.AcquisitionToken)], renewedUntil, CancellationToken.None);
        Assert.Equal(0, renewed);

        var staleCompletion = new InternalFunctionContext()
            .SetProperty(x => x.TickerId, ticker.Id)
            .SetProperty(x => x.Type, TickerType.TimeTicker)
            .SetProperty(x => x.AcquisitionToken, first.AcquisitionToken)
            .SetProperty(x => x.Status, TickerStatus.Done);
        var terminalWrites = await _provider.UpdateTimeTicker(staleCompletion, CancellationToken.None);
        Assert.Equal(0, terminalWrites);

        using var verifyContext = CreateVerifyContext();
        var persisted = await verifyContext.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal(second.AcquisitionToken, persisted.AcquisitionToken);
        Assert.NotEqual(renewedUntil, persisted.LeaseUntil);
    }

    [Fact]
    public async Task AcquireImmediateCronOccurrencesAsync_MultipleMixed_AcquiresOnlyAcquirable()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);

        var acquirable = CreateCronOccurrence(
            cron.Id,
            executionTime: _fixedNow.AddMinutes(1),
            status: TickerStatus.Idle,
            lockHolder: null,
            lockedAt: null);
        var inProgress = CreateCronOccurrence(
            cron.Id,
            executionTime: _fixedNow.AddMinutes(2),
            status: TickerStatus.InProgress,
            lockHolder: "other-node",
            lockedAt: _fixedNow);
        await SeedCronOccurrences(acquirable, inProgress);

        var results = await _provider.AcquireImmediateCronOccurrencesAsync(
            new[] { acquirable.Id, inProgress.Id }, CancellationToken.None);

        Assert.Single(results);
        Assert.Equal(acquirable.Id, results[0].Id);
    }

    // =========================================================================
    // Retry-count-only updates must not touch Status / SkippedReason
    // =========================================================================

    [Fact]
    public async Task UpdateTimeTicker_RetryCountOnly_LeavesStatusAndSkippedReasonUntouched()
    {
        // A live, in-progress row that already carries a skip reason from an earlier attempt.
        var ticker = CreateTimeTicker(
            status: TickerStatus.InProgress, lockHolder: NodeId, lockedAt: _fixedNow);
        ticker.SkippedReason = "prior-skip-reason";
        ticker.RetryCount = 1;
        await SeedTimeTickers(ticker);

        // Retry-count-only context: Status is deliberately absent from the update set.
        var retryOnly = new InternalFunctionContext { TickerId = ticker.Id }
            .SetProperty(x => x.RetryCount, 2);
        Assert.DoesNotContain(nameof(InternalFunctionContext.Status), retryOnly.GetPropsToUpdate());

        var affected = await _provider.UpdateTimeTicker(retryOnly, CancellationToken.None);
        Assert.Equal(1, affected);

        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(2, persisted.RetryCount);
        // Status absent from the update ⇒ status and skip reason must be untouched.
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal("prior-skip-reason", persisted.SkippedReason);
    }

    [Fact]
    public async Task UpdateCronTickerOccurrence_RetryCountOnly_LeavesStatusAndSkippedReasonUntouched()
    {
        var cron = CreateCronTicker();
        await SeedCronTickers(cron);
        var occ = CreateCronOccurrence(
            cron.Id, status: TickerStatus.InProgress, lockHolder: NodeId, lockedAt: _fixedNow);
        occ.SkippedReason = "prior-skip-reason";
        occ.RetryCount = 1;
        await SeedCronOccurrences(occ);

        var retryOnly = new InternalFunctionContext { TickerId = occ.Id }
            .SetProperty(x => x.RetryCount, 2);
        Assert.DoesNotContain(nameof(InternalFunctionContext.Status), retryOnly.GetPropsToUpdate());

        await _provider.UpdateCronTickerOccurrence(retryOnly, CancellationToken.None);

        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<CronTickerOccurrenceEntity<CronTickerEntity>>()
            .AsNoTracking().SingleAsync(x => x.Id == occ.Id);
        Assert.Equal(2, persisted.RetryCount);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal("prior-skip-reason", persisted.SkippedReason);
    }

    [Fact]
    public async Task UpdateTimeTicker_SkippedStatus_StampsSkippedReason()
    {
        // Guards the other side of the contract: SkippedReason IS written when the update
        // carries a Skipped status transition.
        var token = Guid.NewGuid();
        var ticker = CreateTimeTicker(
            status: TickerStatus.InProgress, lockHolder: NodeId, lockedAt: _fixedNow);
        ticker.AcquisitionToken = token;
        await SeedTimeTickers(ticker);

        var skip = new InternalFunctionContext { TickerId = ticker.Id, AcquisitionToken = token }
            .SetProperty(x => x.Status, TickerStatus.Skipped)
            .SetProperty(x => x.ExceptionDetails, "cron overlap skip");

        var affected = await _provider.UpdateTimeTicker(skip, CancellationToken.None);
        Assert.Equal(1, affected);

        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == ticker.Id);
        Assert.Equal(TickerStatus.Skipped, persisted.Status);
        Assert.Equal("cron overlap skip", persisted.SkippedReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateTimeTicker_ChildInProgress_DoesNotCreateStandaloneLease(bool retryingStrategy)
    {
        var options = new DbContextOptionsBuilder<TestTickerQDbContext>(_options);
        if (retryingStrategy)
            options.ReplaceService<IExecutionStrategyFactory, RetryableAdmissionExecutionStrategyFactory>();
        using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<TestTickerQDbContext>>(new NonPooledTestTickerQDbContextFactory(options.Options))
            .BuildServiceProvider();
        var provider = new TestableProvider(services, _clock, new SchedulerOptionsBuilder(), _redisContext);
        var parent = CreateTimeTicker();
        var child = CreateTimeTicker(status: TickerStatus.Idle);
        child.ParentId = parent.Id;
        var generation = Guid.NewGuid();
        parent.ChainRootId = parent.Id;
        parent.ChainGeneration = generation;
        child.ChainRootId = parent.Id;
        child.ChainGeneration = generation;
        await SeedTimeTickers(parent, child);

        var update = new InternalFunctionContext
        {
            TickerId = child.Id,
            ParentId = child.ParentId,
            ChainRootId = parent.Id,
            ChainGeneration = generation,
            Type = TickerType.TimeTicker
        }.SetProperty(x => x.Status, TickerStatus.InProgress);

        Assert.Equal(1, await provider.UpdateTimeTicker(update, CancellationToken.None));

        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == child.Id);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Null(persisted.LeaseUntil);
        Assert.Null(persisted.AcquisitionToken);
        Assert.Null(persisted.LockHolder);
    }

    [Fact]
    public async Task UpdateTimeTicker_ChildTerminalWrite_ClearsLegacyLease()
    {
        var parent = CreateTimeTicker();
        var child = CreateTimeTicker(
            status: TickerStatus.InProgress,
            lockHolder: null,
            lockedAt: null);
        child.ParentId = parent.Id;
        child.LeaseUntil = _fixedNow.AddMinutes(-1);
        var generation = Guid.NewGuid();
        parent.ChainRootId = parent.Id;
        parent.ChainGeneration = generation;
        child.ChainRootId = parent.Id;
        child.ChainGeneration = generation;
        await SeedTimeTickers(parent, child);

        var update = new InternalFunctionContext
        {
            TickerId = child.Id,
            ParentId = child.ParentId,
            ChainRootId = parent.Id,
            ChainGeneration = generation,
            Type = TickerType.TimeTicker
        }.SetProperty(x => x.Status, TickerStatus.Done);

        Assert.Equal(1, await _provider.UpdateTimeTicker(update, CancellationToken.None));

        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == child.Id);
        Assert.Equal(TickerStatus.Done, persisted.Status);
        Assert.Null(persisted.LeaseUntil);
    }

    [Fact]
    public async Task StaleChildGeneration_CannotOverwriteRerunStatusOrResult()
    {
        var child = CreateTimeTicker(status: TickerStatus.Idle);
        child.ExecutionTime = null;
        var root = CreateTimeTicker(status: TickerStatus.Idle);
        root.Children.Add(child);
        Assert.Equal(2, await _provider.AddTimeTickers([root], CancellationToken.None));

        var runA = Assert.Single(await _provider.AcquireImmediateTimeTickersAsync(
            [root.Id], CancellationToken.None));
        var generationA = runA.ChainGeneration!.Value;
        var rootDone = new InternalFunctionContext
        {
            TickerId = root.Id, ChainRootId = root.Id, ChainGeneration = generationA,
            AcquisitionToken = runA.AcquisitionToken, Type = TickerType.TimeTicker
        }.SetProperty(x => x.Status, TickerStatus.Done)
         .SetProperty(x => x.ReleaseLock, true);
        Assert.Equal(1, await _provider.UpdateTimeTicker(rootDone, CancellationToken.None));

        var runB = await _provider.AcquireTimeTickerOnDemandAsync(
            root.Id, _fixedNow, CancellationToken.None);
        Assert.NotNull(runB);
        var generationB = runB!.ChainGeneration!.Value;
        Assert.NotEqual(generationA, generationB);

        InternalFunctionContext Success(Guid generation, byte value) =>
            new InternalFunctionContext
            {
                TickerId = child.Id, ParentId = root.Id, ChainRootId = root.Id,
                ChainGeneration = generation, Type = TickerType.TimeTicker
            }.SetProperty(x => x.Status, TickerStatus.Done)
             .SetProperty(x => x.ResultEnvelope,
                 new TickerResultEnvelope([value], 1, "application/octet-stream"));

        Assert.True(await _provider.CommitSuccessfulTickerAsync(Success(generationB, 2)));
        Assert.False(await _provider.CommitSuccessfulTickerAsync(Success(generationA, 1)));

        using var verify = CreateVerifyContext();
        Assert.Equal(TickerStatus.Done,
            (await verify.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == child.Id)).Status);
        Assert.Equal([2], (await _provider.GetTimeTickerResultAsync(child.Id))!.ToPayloadArray());
    }

    [Fact]
    public async Task RecoverStaleTickers_DoesNotRecoverChainChildrenIndependently()
    {
        var parent = CreateTimeTicker();
        var child = CreateTimeTicker(
            status: TickerStatus.InProgress,
            lockHolder: "dead-node",
            lockedAt: _fixedNow.AddMinutes(-2));
        child.ParentId = parent.Id;
        child.LeaseUntil = _fixedNow.AddSeconds(-1);
        child.OnStale = StaleAction.Restart;
        await SeedTimeTickers(parent, child);

        var result = await _provider.RecoverStaleTickers(2, CancellationToken.None);

        Assert.Equal(0, result.RestartedTimeTickers);
        Assert.Equal(0, result.CancelledTimeTickers);
        using var ctx = CreateVerifyContext();
        var persisted = await ctx.Set<TimeTickerEntity>().AsNoTracking().SingleAsync(x => x.Id == child.Id);
        Assert.Equal(TickerStatus.InProgress, persisted.Status);
        Assert.Equal("dead-node", persisted.LockHolder);
    }

    [Fact]
    public async Task AcquireChainRetry_UpdatesOriginalGraphAndPreservesSettledGroupSibling()
    {
        var generation = Guid.NewGuid();
        var root = CreateTimeTicker(status: TickerStatus.Done, function: "Prepare");
        root.ChainRootId = root.Id;
        root.ChainGeneration = generation;
        var group = CreateChainChild(TickerStatus.Failed, TickerChainInfrastructure.ParallelGroupFunction);
        group.ParentId = root.Id;
        group.ChainRootId = root.Id;
        group.ChainGeneration = generation;
        group.RunCondition = RunCondition.OnSuccess;
        var selected = CreateChainChild(TickerStatus.Failed, "Charge");
        selected.ParentId = group.Id;
        selected.ChainRootId = root.Id;
        selected.ChainGeneration = generation;
        selected.RunCondition = RunCondition.GroupOnSuccess;
        var sibling = CreateChainChild(TickerStatus.Done, "ReserveInventory");
        sibling.ParentId = group.Id;
        sibling.ChainRootId = root.Id;
        sibling.ChainGeneration = generation;
        sibling.RunCondition = RunCondition.GroupOnSuccess;
        var join = CreateChainChild(TickerStatus.Skipped, "Complete");
        join.ParentId = group.Id;
        join.ChainRootId = root.Id;
        join.ChainGeneration = generation;
        join.RunCondition = RunCondition.OnSuccess;
        group.Children = [selected, sibling, join];
        root.Children = [group];
        await SeedTimeTickers(root);

        var acquired = await _provider.AcquireTimeTickerChainRetryAsync(
            selected.Id, _fixedNow, CancellationToken.None);

        Assert.NotNull(acquired);
        Assert.Equal(root.Id, acquired.Root.Id);
        Assert.Equal(selected.Id, acquired.SelectedId);
        Assert.Equal(TickerStatus.Done, acquired.PreviousRootStatus);
        Assert.Equal(TickerStatus.InProgress, acquired.Root.Status);
        Assert.NotEqual(generation, acquired.Root.ChainGeneration);
        await using var verify = CreateVerifyContext();
        var rows = await verify.Set<TimeTickerEntity>().AsNoTracking().ToDictionaryAsync(x => x.Id);
        Assert.Equal(5, rows.Count);
        Assert.Equal(TickerStatus.InProgress, rows[root.Id].Status);
        Assert.Equal(selected.Id, rows[root.Id].ChainRetryFromId);
        Assert.Equal(TickerStatus.Done, rows[root.Id].ChainRetryPreviousStatus);
        Assert.Equal(TickerStatus.Idle, rows[group.Id].Status);
        Assert.Equal(TickerStatus.Idle, rows[selected.Id].Status);
        Assert.Equal(TickerStatus.Done, rows[sibling.Id].Status);
        Assert.Equal(TickerStatus.Idle, rows[join.Id].Status);
        Assert.All(rows.Values, row => Assert.Equal(acquired.Root.ChainGeneration, row.ChainGeneration));

        Assert.True(await _provider.AbortTimeTickerChainRetryAsync(
            root.Id, acquired.Root.ChainGeneration!.Value,
            "Queue admission failed.", _fixedNow, CancellationToken.None));
        verify.ChangeTracker.Clear();
        rows = await verify.Set<TimeTickerEntity>().AsNoTracking().ToDictionaryAsync(x => x.Id);
        Assert.Equal(TickerStatus.Failed, rows[root.Id].Status);
        Assert.Null(rows[root.Id].ChainRetryFromId);
        Assert.Null(rows[root.Id].ChainRetryPreviousStatus);
        Assert.Equal("Queue admission failed.", rows[root.Id].ExceptionMessage);
        Assert.Equal(TickerStatus.Skipped, rows[group.Id].Status);
        Assert.Equal(TickerStatus.Skipped, rows[selected.Id].Status);
        Assert.Equal(TickerStatus.Done, rows[sibling.Id].Status);
        Assert.Equal(TickerStatus.Skipped, rows[join.Id].Status);
        Assert.All(rows.Values, row => Assert.Null(row.AcquisitionToken));

        var rootRetry = await _provider.AcquireTimeTickerChainRetryAsync(
            root.Id, _fixedNow, CancellationToken.None);
        Assert.NotNull(rootRetry);
        var execution = TimeTickerChainRetryPlanner.BuildExecutionContext(
            rootRetry, TickerQRuntimePartition.LegacyGlobal.StorageKey);
        Assert.True(execution.IsChainRetryRoot);
        Assert.False(execution.IsChainRetryCoordinator);
        execution.ResetUpdateProps()
            .SetProperty(x => x.Status, TickerStatus.Done)
            .SetProperty(x => x.ExecutedAt, _fixedNow)
            .SetProperty(x => x.ElapsedTime, 1L)
            .SetProperty(x => x.ReleaseLock, true);
        Assert.Equal(1, await _provider.UpdateTimeTicker(execution, CancellationToken.None));
        verify.ChangeTracker.Clear();
        var completedRoot = await verify.Set<TimeTickerEntity>().AsNoTracking()
            .SingleAsync(x => x.Id == root.Id);
        Assert.Null(completedRoot.ChainRetryFromId);
        Assert.Null(completedRoot.ChainRetryPreviousStatus);
    }

    [Fact]
    public async Task Cluster_control_persists_node_heartbeats_and_targeted_commands()
    {
        var owner = "worker-b:42:instance";
        var nodeKey = TickerQClusterIdentity.NodeKey(owner);
        await _provider.UpsertNodeAsync(new TickerQNodeRecord
        {
            NodeKey = nodeKey, ExecutionOwnerId = owner, NodeIdentifier = "worker-b",
            DisplayName = "Worker B", DashboardUrl = "https://worker-b.internal/tickerq/dashboard",
            Version = "10.5.0-rc.1", StartedAtUtc = _fixedNow, LastSeenAtUtc = _fixedNow,
            IsRunning = true, MaxConcurrency = 8, FunctionCount = 12, ActiveExecutions = 3
        });

        var node = Assert.Single(await _provider.GetNodesAsync());
        Assert.Equal(12, node.FunctionCount);
        Assert.Equal(3, node.ActiveExecutions);

        var command = new TickerQControlCommand
        {
            Id = Guid.NewGuid(), TargetNodeKey = nodeKey, TargetExecutionOwnerId = owner,
            TickerType = TickerType.TimeTicker, TickerId = Guid.NewGuid(),
            AcquisitionToken = Guid.NewGuid(), RequestedAtUtc = _fixedNow,
            ExpiresAtUtc = _fixedNow.AddSeconds(30), Status = TickerQControlCommandStatus.Pending
        };
        Assert.True(await _provider.RequestCancellationAsync(command));
        Assert.Equal(command.Id, Assert.Single(await _provider.GetPendingCommandsAsync(owner, 10)).Id);
        Assert.True(await _provider.CompleteCommandAsync(command.Id, TickerQControlCommandStatus.Completed,
            "signalled", _fixedNow.AddSeconds(1)));
        Assert.Empty(await _provider.GetPendingCommandsAsync(owner, 10));
    }
}
