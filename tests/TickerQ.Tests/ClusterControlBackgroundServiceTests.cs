using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TickerQ.BackgroundServices;
using TickerQ.Utilities;
using TickerQ.Utilities.Cluster;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Interfaces;

namespace TickerQ.Tests;

[Collection("TickerCancellationTokenState")]
public sealed class ClusterControlBackgroundServiceTests
{
    [Fact]
    public async Task Remote_work_wakes_a_sleeping_scheduler_without_restarting_an_imminent_batch()
    {
        var now = DateTime.UtcNow;
        var store = Substitute.For<ITickerPersistenceProvider<TimeTickerEntity, CronTickerEntity>, ITimeTickerWakeupProbe>();
        var probe = (ITimeTickerWakeupProbe)store;
        var scheduler = Substitute.For<ITickerQHostScheduler>();
        var context = new TickerExecutionContext();
        var options = new SchedulerOptionsBuilder { MinPollingInterval = TimeSpan.FromSeconds(3) };
        using var service = Service(store, options, now, scheduler, context);
        var due = now.AddSeconds(2);
        probe.FindUnclaimedTimeTickerAsync(now.AddSeconds(3), Arg.Any<CancellationToken>()).Returns(due);

        await service.CheckForRemoteWorkAsync(now, default);
        scheduler.IsRunning.Returns(true);
        context.SetNextPlannedOccurrence(now.AddSeconds(1));
        await service.CheckForRemoteWorkAsync(now, default);
        await probe.DidNotReceiveWithAnyArgs().FindUnclaimedTimeTickerAsync(default, default);

        context.SetNextPlannedOccurrence(null);
        await service.CheckForRemoteWorkAsync(now, default);
        await service.CheckForRemoteWorkAsync(now.AddSeconds(1), default);
        await probe.ReceivedWithAnyArgs(1).FindUnclaimedTimeTickerAsync(default, default);
        scheduler.Received(1).RestartIfNeeded(due);

        // Local discovery or shutdown may win the race while the store query is in flight.
        context.SetNextPlannedOccurrence(now.AddHours(1));
        probe.FindUnclaimedTimeTickerAsync(now.AddSeconds(6), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            context.SetNextPlannedOccurrence(now.AddSeconds(4));
            return now.AddSeconds(5);
        });
        await service.CheckForRemoteWorkAsync(now.AddSeconds(3), default);
        scheduler.ReceivedWithAnyArgs(1).RestartIfNeeded(default);
    }

    [Fact]
    public async Task Command_stays_pending_during_the_persisted_to_local_queue_handoff()
    {
        var now = new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);
        var options = new SchedulerOptionsBuilder { NodeIdentifier = "worker-b" };
        options.BindRuntimeActivationScope("cluster-command-retry", 1, true);
        var command = Command(options.ExecutionOwnerId, now);
        var store = Substitute.For<ITickerPersistenceProvider<TimeTickerEntity, CronTickerEntity>>();
        store.GetPendingCommandsAsync(options.ExecutionOwnerId, 50, Arg.Any<CancellationToken>())
            .Returns(new[] { command });
        store.GetExecutionOwnershipAsync(command.TickerType, command.TickerId, Arg.Any<CancellationToken>())
            .Returns(new TickerQExecutionOwnership
            {
                Type = command.TickerType, TickerId = command.TickerId,
                ExecutionOwnerId = command.TargetExecutionOwnerId,
                AcquisitionToken = command.AcquisitionToken, Status = TickerStatus.Queued
            });
        var service = Service(store, options, now);

        await service.ProcessCommandsAsync(now, CancellationToken.None);

        await store.DidNotReceiveWithAnyArgs().CompleteCommandAsync(default, default, default!, default);
    }

    [Fact]
    public async Task Command_stays_pending_while_a_finished_root_still_owns_its_running_chain()
    {
        var now = new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);
        var options = new SchedulerOptionsBuilder { NodeIdentifier = "worker-b" };
        options.BindRuntimeActivationScope("cluster-command-chain", 1, true);
        var command = Command(options.ExecutionOwnerId, now);
        var store = Substitute.For<ITickerPersistenceProvider<TimeTickerEntity, CronTickerEntity>>();
        store.GetPendingCommandsAsync(options.ExecutionOwnerId, 50, Arg.Any<CancellationToken>())
            .Returns(new[] { command });
        store.GetExecutionOwnershipAsync(command.TickerType, command.TickerId, Arg.Any<CancellationToken>())
            .Returns(new TickerQExecutionOwnership
            {
                Type = command.TickerType, TickerId = command.TickerId,
                ExecutionOwnerId = command.TargetExecutionOwnerId,
                AcquisitionToken = command.AcquisitionToken, Status = TickerStatus.Done, ChainActive = true
            });
        var service = Service(store, options, now);

        await service.ProcessCommandsAsync(now, CancellationToken.None);

        await store.DidNotReceiveWithAnyArgs().CompleteCommandAsync(default, default, default!, default);
    }

    [Fact]
    public async Task Command_is_completed_when_its_execution_generation_has_moved_on()
    {
        var now = new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);
        var options = new SchedulerOptionsBuilder { NodeIdentifier = "worker-b" };
        options.BindRuntimeActivationScope("cluster-command-finished", 1, true);
        var command = Command(options.ExecutionOwnerId, now);
        var store = Substitute.For<ITickerPersistenceProvider<TimeTickerEntity, CronTickerEntity>>();
        store.GetPendingCommandsAsync(options.ExecutionOwnerId, 50, Arg.Any<CancellationToken>())
            .Returns(new[] { command });
        store.GetExecutionOwnershipAsync(command.TickerType, command.TickerId, Arg.Any<CancellationToken>())
            .Returns(new TickerQExecutionOwnership
            {
                Type = command.TickerType, TickerId = command.TickerId,
                ExecutionOwnerId = command.TargetExecutionOwnerId,
                AcquisitionToken = command.AcquisitionToken, Status = TickerStatus.Done
            });
        var service = Service(store, options, now);

        await service.ProcessCommandsAsync(now, CancellationToken.None);

        await store.Received(1).CompleteCommandAsync(command.Id, TickerQControlCommandStatus.Completed,
            Arg.Is<string>(x => x.Contains("no longer running", StringComparison.Ordinal)), now,
            Arg.Any<CancellationToken>());
    }

    private static TickerQControlCommand Command(string owner, DateTime now) => new()
    {
        Id = Guid.NewGuid(), TargetNodeKey = TickerQClusterIdentity.NodeKey(owner),
        TargetExecutionOwnerId = owner, TickerType = TickerType.TimeTicker,
        TickerId = Guid.NewGuid(), AcquisitionToken = Guid.NewGuid(),
        RequestedAtUtc = now, ExpiresAtUtc = now.AddSeconds(30),
        Status = TickerQControlCommandStatus.Pending
    };

    [Fact]
    public async Task Heartbeat_ReportsTheSchedulerStarting_AtTheNextPoll_NotTheNextHeartbeat()
    {
        var now = new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);
        var store = Substitute.For<ITickerPersistenceProvider<TimeTickerEntity, CronTickerEntity>>();
        store.SupportsClusterControl.Returns(true);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.UpsertNodeAsync(Arg.Do<TickerQNodeRecord>(node => { if (node.IsRunning) running.TrySetResult(); }),
            Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var scheduler = Substitute.For<ITickerQHostScheduler>();
        scheduler.IsRunning.Returns(false);
        // The clock stands still, so no regular heartbeat falls due during the test.
        using var service = Service(store, new SchedulerOptionsBuilder { NodeIdentifier = "worker-a" }, now, scheduler);

        // Hosted services start in order: this one writes its first heartbeat before the scheduler runs.
        await service.StartAsync(CancellationToken.None);
        try
        {
            scheduler.IsRunning.Returns(true);
            await running.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    private static TickerQClusterControlBackgroundService<TimeTickerEntity, CronTickerEntity> Service(
        ITickerPersistenceProvider<TimeTickerEntity, CronTickerEntity> store,
        SchedulerOptionsBuilder options, DateTime now, ITickerQHostScheduler scheduler = null,
        TickerExecutionContext executionContext = null)
    {
        var clock = Substitute.For<ITickerClock>();
        clock.UtcNow.Returns(now);
        return new TickerQClusterControlBackgroundService<TimeTickerEntity, CronTickerEntity>(
            store, Substitute.For<ITickerQTaskScheduler>(), scheduler ?? Substitute.For<ITickerQHostScheduler>(),
            options, clock,
            NullLogger<TickerQClusterControlBackgroundService<TimeTickerEntity, CronTickerEntity>>.Instance,
            executionContext ?? new TickerExecutionContext());
    }
}
