using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Exceptions;
using TickerQ.Utilities.Infrastructure;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Interfaces.Managers;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.Cluster;

namespace TickerQ.Utilities.Managers;

internal partial class TickerManager<TTimeTicker, TCronTicker>
{
    Task<TickerResult<TTimeTicker>> ITimeTickerManager<TTimeTicker>.RunNowAsync(Guid id, CancellationToken cancellationToken)
        => ((ITimeTickerManager<TTimeTicker>)this).RunNowWithRequestAsync(id, null, cancellationToken);

    async Task<TickerResult<TTimeTicker>> ITimeTickerManager<TTimeTicker>.RunNowWithRequestAsync(Guid id, TickerRerunRequest request, CancellationToken cancellationToken)
    {
        await WaitForMutationAdmissionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var accepted = await OnDemandTimeExecution.RunAsync(_persistenceProvider, _dispatcher,
                _notificationHubSender, _executionContext.RuntimePartition.StorageKey, id, _clock.UtcNow,
                cancellationToken, _logger, request).ConfigureAwait(false);
            return accepted ? new TickerResult<TTimeTicker>(1)
                : new TickerResult<TTimeTicker>(new TickerValidatorException("The time ticker was not found, is a chain child, is already active, or could not be acquired."));
        }
        catch (Exception exception) { return new TickerResult<TTimeTicker>(exception); }
    }

    Task<TickerResult<TTimeTicker>> ITimeTickerManager<TTimeTicker>.RetryFromAsync(
        Guid id, CancellationToken cancellationToken)
        => ((ITimeTickerManager<TTimeTicker>)this).RetryFromWithRequestAsync(id, null, cancellationToken);

    async Task<TickerResult<TTimeTicker>> ITimeTickerManager<TTimeTicker>.RetryFromWithRequestAsync(
        Guid id, TickerRerunRequest request, CancellationToken cancellationToken)
    {
        await WaitForMutationAdmissionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var root = await OnDemandChainRetryExecution.RunAsync(
                    _persistenceProvider, _dispatcher, _notificationHubSender,
                    _executionContext.RuntimePartition.StorageKey, id, _clock.UtcNow,
                    cancellationToken, _logger, request)
                .ConfigureAwait(false);
            return root != null
                ? new TickerResult<TTimeTicker>(root, 1)
                : new TickerResult<TTimeTicker>(new TickerValidatorException(
                    "The chain was not found, is still active, has unfinished jobs, or another retry already acquired it."));
        }
        catch (Exception exception)
        {
            return new TickerResult<TTimeTicker>(exception);
        }
    }

    async Task<TickerResult<CronTickerOccurrenceEntity<TCronTicker>>> ICronTickerManager<TCronTicker>.RunNowAsync(Guid cronTickerId, CancellationToken cancellationToken)
    {
        await WaitForMutationAdmissionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var occurrence = await OnDemandCronExecution.RunAsync(_persistenceProvider, _dispatcher,
                _notificationHubSender, _executionContext.RuntimePartition.StorageKey, cronTickerId,
                cancellationToken, _logger, _clock.UtcNow, _lifecycle).ConfigureAwait(false);
            return new TickerResult<CronTickerOccurrenceEntity<TCronTicker>>(occurrence, 1);
        }
        catch (Exception exception) { return new TickerResult<CronTickerOccurrenceEntity<TCronTicker>>(exception); }
    }

    Task<TickerResult<CronTickerOccurrenceEntity<TCronTicker>>> ICronTickerManager<TCronTicker>.RerunOccurrenceAsync(
        Guid occurrenceId, CancellationToken cancellationToken)
        => ((ICronTickerManager<TCronTicker>)this).RerunOccurrenceWithRequestAsync(occurrenceId, null, cancellationToken);

    async Task<TickerResult<CronTickerOccurrenceEntity<TCronTicker>>> ICronTickerManager<TCronTicker>.RerunOccurrenceWithRequestAsync(
        Guid occurrenceId, TickerRerunRequest request, CancellationToken cancellationToken)
    {
        await WaitForMutationAdmissionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var occurrence = (await _persistenceProvider.GetAllCronTickerOccurrences(
                    row => row.Id == occurrenceId, cancellationToken).ConfigureAwait(false))
                .SingleOrDefault();
            if (occurrence == null)
                return new TickerResult<CronTickerOccurrenceEntity<TCronTicker>>(
                    new TickerValidatorException("The cron occurrence was not found."));

            if (occurrence.ChainRootId.HasValue)
            {
                var root = await OnDemandChainRetryExecution.RunAsync(
                        _persistenceProvider, _dispatcher, _notificationHubSender,
                        _executionContext.RuntimePartition.StorageKey, occurrence.ChainRootId.Value,
                        _clock.UtcNow, cancellationToken, _logger, request)
                    .ConfigureAwait(false);
                return root != null
                    ? new TickerResult<CronTickerOccurrenceEntity<TCronTicker>>(occurrence, 1)
                    : new TickerResult<CronTickerOccurrenceEntity<TCronTicker>>(
                        new TickerValidatorException(
                            "The occurrence chain is still active, incomplete, or another retry already acquired it."));
            }

            var accepted = await OnDemandCronOccurrenceExecution.RunAsync(
                    _persistenceProvider, _dispatcher, _notificationHubSender,
                    _executionContext.RuntimePartition.StorageKey, occurrenceId, _clock.UtcNow,
                    cancellationToken, _logger, request)
                .ConfigureAwait(false);
            return accepted
                ? new TickerResult<CronTickerOccurrenceEntity<TCronTicker>>(occurrence, 1)
                : new TickerResult<CronTickerOccurrenceEntity<TCronTicker>>(new TickerValidatorException(
                    await RerunRefusalAsync(occurrence, cancellationToken).ConfigureAwait(false)));
        }
        catch (Exception exception)
        {
            return new TickerResult<CronTickerOccurrenceEntity<TCronTicker>>(exception);
        }
    }

    // The store refuses a rerun without saying why; read enough to tell the caller which rule applied.
    private async Task<string> RerunRefusalAsync(
        CronTickerOccurrenceEntity<TCronTicker> occurrence, CancellationToken cancellationToken)
    {
        var cron = await _persistenceProvider.GetCronTickerById(occurrence.CronTickerId, cancellationToken)
            .ConfigureAwait(false);
        if (cron == null)
            return "The cron ticker this occurrence belongs to no longer exists.";
        if (cron.DefinitionRevision != occurrence.DefinitionRevision)
            return "This occurrence ran under an earlier version of its cron ticker, so it cannot be rerun. " +
                   "Run the cron ticker instead.";
        if (occurrence.Status is TickerStatus.Idle or TickerStatus.Queued or TickerStatus.InProgress)
            return "The cron occurrence is already pending or running.";
        return "The cron occurrence could not be acquired for a rerun. Refresh it and try again.";
    }

    Task<TickerResult<TTimeTicker>> ITimeTickerManager<TTimeTicker>.RequestCancellationAsync(Guid id, CancellationToken cancellationToken)
        => CancelExecutionAsync<TTimeTicker>(id, TickerType.TimeTicker, cancellationToken);

    Task<TickerResult<TCronTicker>> ICronTickerManager<TCronTicker>.RequestCancellationAsync(Guid occurrenceId, CancellationToken cancellationToken)
        => CancelExecutionAsync<TCronTicker>(occurrenceId, TickerType.CronTickerOccurrence, cancellationToken);

    private async Task<TickerResult<TEntity>> CancelExecutionAsync<TEntity>(Guid id, TickerType type, CancellationToken cancellationToken) where TEntity : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool signalled;
        try
        {
            signalled = TickerCancellationTokenManager.RequestTickerCancellation(
                new TickerExecutionKey(_executionContext.RuntimePartition.StorageKey, type, id));
        }
        catch (AggregateException exception)
        {
            // CancellationTokenSource sets cancellation before invoking callbacks. A
            // failing user callback must not report that the request was never sent.
            signalled = true;
            _logger.LogWarning(exception, "Execution {TickerId} was signalled for cancellation, but a cancellation callback failed.", id);
        }
        if (!signalled && _persistenceProvider.SupportsClusterControl)
        {
            var owner = await _persistenceProvider.GetExecutionOwnershipAsync(type, id, cancellationToken)
                .ConfigureAwait(false);
            if (owner != null && owner.IsCancellable && !string.IsNullOrWhiteSpace(owner.ExecutionOwnerId))
            {
                var now = _clock.UtcNow;
                signalled = await _persistenceProvider.RequestCancellationAsync(new TickerQControlCommand
                {
                    Id = TickerQClusterIdentity.CancellationCommandId(type, id, owner.AcquisitionToken),
                    TargetNodeKey = TickerQClusterIdentity.NodeKey(owner.ExecutionOwnerId),
                    TargetExecutionOwnerId = owner.ExecutionOwnerId,
                    TickerType = type,
                    TickerId = id,
                    AcquisitionToken = owner.AcquisitionToken,
                    RequestedAtUtc = now,
                    ExpiresAtUtc = now.AddSeconds(30),
                    Status = TickerQControlCommandStatus.Pending
                }, cancellationToken).ConfigureAwait(false);
            }
        }
        if (signalled)
        {
            _logger.LogInformation("Cancellation of running {TickerType} {TickerId} was requested", type, id);
            await NotifyAsync(() => _notificationHubSender.CanceledTickerNotifyAsync(id)).ConfigureAwait(false);
        }
        return new TickerResult<TEntity>(signalled ? 1 : 0);
    }

    async Task<TickerResult<TCronTicker>> ICronTickerManager<TCronTicker>.SetEnabledAsync(Guid id, bool isEnabled, CancellationToken cancellationToken)
    {
        await WaitForMutationAdmissionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = await _persistenceProvider.GetCronTickerById(id, cancellationToken).ConfigureAwait(false);
            if (existing == null)
                return new TickerResult<TCronTicker>(new TickerValidatorException("Cron ticker was not found."));
            // Some providers return live objects. Never edit the source before persistence accepts it.
            var cron = (TCronTicker)existing.CreateShallowSnapshot();
            cron.IsEnabled = isEnabled;
            cron.UpdatedAt = _clock.UtcNow;
            var affected = await _persistenceProvider.UpdateCronTickers([cron], cancellationToken).ConfigureAwait(false);
            if (affected <= 0)
                return new TickerResult<TCronTicker>(new TickerValidatorException("Cron ticker was not changed. Refresh and try again."));
            return await CompleteMutationAsync(new TickerResult<TCronTicker>(cron, affected), async () =>
            {
                await NotifyAsync(() => _notificationHubSender.UpdateCronTickerNotifyAsync(id)).ConfigureAwait(false);
                _tickerQHostScheduler.Restart();
            }).ConfigureAwait(false);
        }
        catch (Exception exception) { return new TickerResult<TCronTicker>(exception); }
    }

    Task<TickerResult<TCronTicker>> ICronTickerManager<TCronTicker>.AddAsync<TFunction>(string expression, CancellationToken cancellationToken)
    {
        try
        {
            return AddCronTickerAsync(new TCronTicker { Function = TickerFunctionProvider.GetFunctionName<TFunction>(), Expression = expression }, cancellationToken);
        }
        catch (Exception exception) { return Task.FromResult(new TickerResult<TCronTicker>(exception)); }
    }

    Task<TickerResult<TCronTicker>> ICronTickerManager<TCronTicker>.AddAsync<TFunction, TRequest>(string expression, TRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var function = TickerFunctionProvider.GetFunctionName<TFunction>();
            return AddCronTickerAsync(new TCronTicker
            {
                Function = function,
                Expression = expression,
                Request = TickerHelper.CreateTickerRequest(request, function)
            }, cancellationToken);
        }
        catch (Exception exception) { return Task.FromResult(new TickerResult<TCronTicker>(exception)); }
    }

    Task<TickerResult<TCronTicker>> ICronTickerManager<TCronTicker>.AddAsync<TFunction>(CronSchedule schedule,
        CancellationToken cancellationToken)
    {
        if (schedule is null) return Task.FromResult(new TickerResult<TCronTicker>(
            new TickerValidatorException("Cron schedule must not be null.")));
        try
        {
            return AddCronTickerAsync(new TCronTicker
            {
                Function = TickerFunctionProvider.GetFunctionName<TFunction>(),
                Expression = schedule.Expression,
                TimeZoneId = schedule.TimeZoneId,
                SchedulePolicyName = schedule.SchedulePolicyName,
                BlockedOccurrenceBehavior = BlockedOccurrenceBehavior.Skip,
                MissedExecutionAction = schedule.MissedExecution.Action,
                MaximumLateness = schedule.MissedExecution.MaximumLateness,
                CatchUpMode = schedule.CatchUpMode,
            }, cancellationToken);
        }
        catch (Exception exception) { return Task.FromResult(new TickerResult<TCronTicker>(exception)); }
    }

    Task<TickerResult<TCronTicker>> ICronTickerManager<TCronTicker>.AddAsync<TFunction, TRequest>(
        CronSchedule schedule, TRequest request, CancellationToken cancellationToken)
    {
        if (schedule is null) return Task.FromResult(new TickerResult<TCronTicker>(
            new TickerValidatorException("Cron schedule must not be null.")));
        try
        {
            var function = TickerFunctionProvider.GetFunctionName<TFunction>();
            return AddCronTickerAsync(new TCronTicker
            {
                Function = function,
                Expression = schedule.Expression,
                TimeZoneId = schedule.TimeZoneId,
                SchedulePolicyName = schedule.SchedulePolicyName,
                BlockedOccurrenceBehavior = BlockedOccurrenceBehavior.Skip,
                MissedExecutionAction = schedule.MissedExecution.Action,
                MaximumLateness = schedule.MissedExecution.MaximumLateness,
                CatchUpMode = schedule.CatchUpMode,
                Request = TickerHelper.CreateTickerRequest(request, function),
            }, cancellationToken);
        }
        catch (Exception exception) { return Task.FromResult(new TickerResult<TCronTicker>(exception)); }
    }
}
