using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TickerQ.Utilities;
using TickerQ.Utilities.Cluster;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.Infrastructure;

namespace TickerQ.BackgroundServices;

internal sealed class TickerQClusterControlBackgroundService<TTimeTicker, TCronTicker>(
    ITickerPersistenceProvider<TTimeTicker, TCronTicker> store,
    ITickerQTaskScheduler taskScheduler,
    ITickerQHostScheduler hostScheduler,
    SchedulerOptionsBuilder options,
    ITickerClock clock,
    ILogger<TickerQClusterControlBackgroundService<TTimeTicker, TCronTicker>> logger,
    TickerExecutionContext executionContext) : TickerQBackgroundService(logger)
    where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    where TCronTicker : CronTickerEntity, new()
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan NodeRetention = TimeSpan.FromDays(1);
    private static readonly TimeSpan CommandRetention = TimeSpan.FromDays(1);
    private readonly DateTime _startedAtUtc = clock.UtcNow;
    private readonly string _nodeKey = TickerQClusterIdentity.NodeKey(options.ExecutionOwnerId);
    private DateTime _nextHeartbeatUtc;
    private DateTime _nextPruneUtc;
    private DateTime _nextWorkProbeUtc;
    // The first heartbeat is written before the scheduler starts, and Stop/Start from the Dashboard
    // changes it between heartbeats; a change is reported at the next poll, not the next heartbeat.
    private bool _reportedRunning;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (store.SupportsClusterControl)
            await WriteHeartbeatAsync(cancellationToken).ConfigureAwait(false);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!store.SupportsClusterControl) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = clock.UtcNow;
                if (now >= _nextHeartbeatUtc || hostScheduler.IsRunning != _reportedRunning)
                    await WriteHeartbeatAsync(stoppingToken).ConfigureAwait(false);
                await ProcessCommandsAsync(now, stoppingToken).ConfigureAwait(false);
                if (now >= _nextPruneUtc)
                {
                    await store.PruneClusterControlAsync(now - NodeRetention, now - CommandRetention, stoppingToken)
                        .ConfigureAwait(false);
                    _nextPruneUtc = now.AddMinutes(10);
                }
                await CheckForRemoteWorkAsync(now, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "TickerQ cluster-control polling failed; it will retry.");
            }
            await Task.Delay(PollInterval, stoppingToken).ConfigureAwait(false);
        }
    }

    internal async Task CheckForRemoteWorkAsync(DateTime now, CancellationToken cancellationToken)
    {
        if (store is not ITimeTickerWakeupProbe probe || !hostScheduler.IsRunning || now < _nextWorkProbeUtc)
            return;

        // An idle scheduler can sleep until tomorrow. A write through another process only
        // notifies that process, so use the cluster poll to look one discovery interval ahead.
        var interval = options.MinPollingInterval > PollInterval ? options.MinPollingInterval : PollInterval;
        var through = now + interval;
        bool NeedsWakeup() => executionContext.GetNextPlannedOccurrence() is not { } next || next > through;
        if (!NeedsWakeup()) return;

        _nextWorkProbeUtc = through;
        var due = await probe.FindUnclaimedTimeTickerAsync(through, cancellationToken).ConfigureAwait(false);
        if (due.HasValue && hostScheduler.IsRunning && NeedsWakeup())
            hostScheduler.RestartIfNeeded(due);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        if (!store.SupportsClusterControl) return;
        // The final heartbeat reports epoch 0, so fenced nodes do not wait for this node's heartbeat to expire
        // before deciding that no node runs the current deployment.
        try { await store.UpsertNodeAsync(CreateNode(clock.UtcNow, false, 0), cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) { logger.LogDebug(exception, "TickerQ final node heartbeat could not be saved."); }
    }

    internal async Task ProcessCommandsAsync(DateTime now, CancellationToken cancellationToken)
    {
        var commands = await store.GetPendingCommandsAsync(options.ExecutionOwnerId, 50, cancellationToken)
            .ConfigureAwait(false);
        foreach (var command in commands)
        {
            var status = TickerQControlCommandStatus.Completed;
            string outcome;
            if (command.ExpiresAtUtc <= now)
            {
                status = TickerQControlCommandStatus.Expired;
                outcome = "The cancellation request expired before the owning node processed it.";
            }
            else
            {
                var signalled = TickerCancellationTokenManager.RequestTickerCancellation(
                    (options.RuntimePartition ?? TickerQRuntimePartition.LegacyGlobal).StorageKey,
                    new TickerExecutionLease(command.TickerType, command.TickerId, command.AcquisitionToken));
                if (!signalled)
                {
                    // Acquisition persists ownership immediately before publishing into the local
                    // execution queue. Keep the command pending across that small handoff window.
                    var owner = await store.GetExecutionOwnershipAsync(
                        command.TickerType, command.TickerId, cancellationToken).ConfigureAwait(false);
                    if (owner != null
                        && owner.IsCancellable
                        && StringComparer.Ordinal.Equals(owner.ExecutionOwnerId, command.TargetExecutionOwnerId)
                        && owner.AcquisitionToken == command.AcquisitionToken)
                        continue;
                }
                outcome = signalled
                    ? "Cancellation was signalled to the running execution."
                    : "The execution generation is no longer running on this node.";
            }
            await store.CompleteCommandAsync(command.Id, status, outcome, now, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private Task WriteHeartbeatAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        _nextHeartbeatUtc = now + HeartbeatInterval;
        _reportedRunning = hostScheduler.IsRunning;
        return store.UpsertNodeAsync(
            CreateNode(now, _reportedRunning, options.RuntimeActivationEpoch), cancellationToken);
    }

    private TickerQNodeRecord CreateNode(DateTime now, bool running, long activationEpoch) => new()
    {
        ActivationEpoch = activationEpoch,
        NodeKey = _nodeKey,
        ExecutionOwnerId = options.ExecutionOwnerId,
        NodeIdentifier = options.NodeIdentifier,
        DisplayName = string.IsNullOrWhiteSpace(options.NodeDisplayName) ? options.NodeIdentifier : options.NodeDisplayName,
        DashboardUrl = options.AdvertisedDashboardUrl,
        Version = typeof(TickerQClusterControlBackgroundService<,>).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(TickerQClusterControlBackgroundService<,>).Assembly.GetName().Version?.ToString() ?? "",
        StartedAtUtc = _startedAtUtc,
        LastSeenAtUtc = now,
        IsRunning = running,
        MaxConcurrency = options.MaxConcurrency,
        FunctionCount = TickerFunctionProvider.Snapshot.Descriptors.Count,
        ActiveExecutions = taskScheduler.ActiveExecutionCount,
        QueuedExecutions = taskScheduler.TotalQueuedTasks,
        ActiveWorkflows = taskScheduler.ActiveOrchestrationCount,
        WaitingForFunction = taskScheduler.WaitingForFunctionCount,
        RetryingExecutions = taskScheduler.RetryingCount
    };
}
