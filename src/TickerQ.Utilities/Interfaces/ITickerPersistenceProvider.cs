using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Models;

namespace TickerQ.Utilities.Interfaces
{
    public interface ITickerPersistenceProvider<TTimeTicker, TCronTicker> :
        Integrations.ITickerIntegrationSettingsStore,
        Cluster.ITickerQClusterControlStore
    where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
    where TCronTicker : CronTickerEntity, new()
    {
        #region Time_Ticker_Core_Methods
        IAsyncEnumerable<TimeTickerEntity> QueueTimeTickers(TimeTickerEntity[] timeTickers, CancellationToken cancellationToken = default);
        IAsyncEnumerable<TimeTickerEntity> QueueTimedOutTimeTickers(CancellationToken cancellationToken = default);
        Task ReleaseAcquiredTimeTickers(Guid[] timeTickerIds, CancellationToken cancellationToken = default);
        Task<TimeTickerEntity[]> GetEarliestTimeTickers(CancellationToken cancellationToken = default);
        Task<int> UpdateTimeTicker(InternalFunctionContext functionContext, CancellationToken cancellationToken = default);
        /// <summary>
        /// Writes progress only when the referenced execution is still InProgress under the same
        /// acquisition/chain generation. The fail-closed default keeps third-party providers safe.
        /// </summary>
        Task<bool> UpdateExecutionProgressAsync(TickerProgressUpdate update,
            CancellationToken cancellationToken = default) => Task.FromResult(false);
        Task<byte[]> GetTimeTickerRequest(Guid id, CancellationToken cancellationToken);
        Task UpdateTimeTickersWithUnifiedContext(Guid[] timeTickerIds, InternalFunctionContext functionContext, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically transitions only queued rows still owned by this provider instance under
        /// the supplied acquisition generation. Returns exactly the ids that won the CAS.
        /// The fail-closed default prevents external providers from dispatching unfenced work.
        /// </summary>
        Task<Guid[]> TransitionQueuedTimeTickersToInProgressAsync(
            IReadOnlyCollection<AcquisitionLease> leases,
            CancellationToken cancellationToken = default)
            => Task.FromResult(Array.Empty<Guid>());
        Task<TimeTickerEntity[]> AcquireImmediateTimeTickersAsync(Guid[] ids, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically revives and acquires one on-demand time ticker. Implementations must transition
        /// only Idle/Queued/terminal rows (never InProgress), clear prior terminal/ownership metadata,
        /// stamp a fresh ownership generation, and return null when another caller wins.
        /// </summary>
        Task<TimeTickerEntity> AcquireTimeTickerOnDemandAsync(Guid id, DateTime executionTime, CancellationToken cancellationToken = default)
            => Task.FromResult<TimeTickerEntity>(null);
        Task<TimeTickerEntity> AcquireTimeTickerOnDemandWithRequestAsync(
            Guid id, DateTime executionTime, TickerRerunRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException("This store does not support editing a request during a rerun.");
        /// <summary>
        /// Atomically acquires the persisted chain containing <paramref name="id"/> for an in-place
        /// retry. The selected step and every affected downstream step are reset under a fresh chain
        /// generation while completed ancestors and unaffected grouped branches remain durable history.
        /// The returned acquisition contains the original chain root and its original IDs together
        /// with the root's pre-retry outcome. Implementations must reject active or incomplete
        /// chains and return <c>null</c> when another caller wins.
        /// </summary>
        Task<TimeTickerChainRetryAcquisition<TTimeTicker>> AcquireTimeTickerChainRetryAsync(
            Guid id, DateTime executionTime, CancellationToken cancellationToken = default)
            => Task.FromResult<TimeTickerChainRetryAcquisition<TTimeTicker>>(null);
        Task<TimeTickerChainRetryAcquisition<TTimeTicker>> AcquireTimeTickerChainRetryWithRequestAsync(
            Guid id, DateTime executionTime, TickerRerunRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException("This store does not support editing a request during a rerun.");
        /// <summary>
        /// Fences a chain retry that was durably acquired but could not begin execution. The
        /// original root becomes Failed and every still-pending job in that retry generation
        /// becomes Skipped, so ordinary recovery can never rerun completed ancestors as user code.
        /// Providers that implement <see cref="AcquireTimeTickerChainRetryAsync"/> must implement
        /// this operation with the same aggregate/generation compare-and-swap boundary.
        /// </summary>
        Task<bool> AbortTimeTickerChainRetryAsync(Guid rootId, Guid generation, string reason,
            DateTime abortedAt, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
        /// <summary>
        /// Explicitly validates and repairs persisted TimeTicker chain root/generation metadata.
        /// Malformed parent graphs must fail before any mutation. Providers predating this contract
        /// remain binary/source compatible but advertise no support and fail closed at startup.
        /// </summary>
        bool SupportsTimeTickerChainRepair => false;
        Task<TimeTickerChainRepairResult> RepairTimeTickerChainsAsync(CancellationToken cancellationToken = default)
            => Task.FromException<TimeTickerChainRepairResult>(new NotSupportedException(
                $"{nameof(RepairTimeTickerChainsAsync)} is required before scheduling but is not supported by this persistence provider."));
        #endregion
        
        /// <summary>Atomic recurring-chain publication, fenced by the occurrence acquisition token.</summary>
        bool SupportsCronChains => false;
        Task<CronChainDispatchResult> MaterializeCronChainAsync(InternalFunctionContext context, bool isDue,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This persistence provider does not support recurring chains.");

        #region Cron_Ticker_Core_Methods
        /// <summary>
        /// Legacy seeding contract retained for source/binary compatibility with third-party providers.
        /// Built-in providers override the richer overload below; legacy providers continue to receive
        /// the function/expression projection through this default-interface bridge.
        /// </summary>
        Task MigrateDefinedCronTickers((string Function, string Expression)[] cronTickers, CancellationToken cancellationToken = default)
        {
            using var bridge = DefinedCronMigrationCompatibilityBridge.TryEnter();
            if (bridge == null)
                return Task.FromException(new NotSupportedException(
                    "This persistence provider implements neither defined-Cron migration compatibility overload."));
            return MigrateDefinedCronTickers(
                Array.ConvertAll(cronTickers, static ticker =>
                    new DefinedCronTickerSeed(ticker.Function, ticker.Expression)),
                cancellationToken);
        }

        /// <summary>
        /// Seeds code-defined cron tickers with their request-contract identity. The default adapter
        /// projects to the legacy tuple overload so providers compiled against the earlier interface
        /// remain usable; built-in and identity-aware providers override this overload directly.
        /// </summary>
        Task MigrateDefinedCronTickers(DefinedCronTickerSeed[] cronTickers, CancellationToken cancellationToken = default)
        {
            using var bridge = DefinedCronMigrationCompatibilityBridge.TryEnter();
            if (bridge == null)
                return Task.FromException(new NotSupportedException(
                    "This persistence provider implements neither defined-Cron migration compatibility overload."));
            return MigrateDefinedCronTickers(
                Array.ConvertAll(cronTickers, static ticker => (ticker.Function, ticker.Expression)),
                cancellationToken);
        }
        Task MigrateDefinedCronTickers(DefinedCronSeedManifest manifest, CancellationToken cancellationToken = default)
            => Task.FromException(new NotSupportedException(
                "This persistence provider does not support namespaced defined-Cron reconciliation."));
        Task<CronTickerEntity[]> GetAllCronTickerExpressions(CancellationToken cancellationToken);
        Task ReleaseDeadNodeTimeTickerResources(string instanceIdentifier, CancellationToken cancellationToken = default);
        #endregion
        
        #region Cron_TickerOccurrence_Core_Methods
        Task<CronTickerOccurrenceEntity<TCronTicker>> GetEarliestAvailableCronOccurrence(Guid[] ids, CancellationToken cancellationToken = default);
        /// <summary>
        /// Returns the latest persisted slot per requested cron definition. Used only by definitions
        /// that opt into bounded latest-slot catch-up. Third-party providers may return an empty map,
        /// which safely disables catch-up until they implement this capability.
        /// </summary>
        Task<IReadOnlyDictionary<Guid, DateTime>> GetLatestCronOccurrenceTimesAsync(
            IReadOnlyCollection<Guid> cronTickerIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, DateTime>>(new Dictionary<Guid, DateTime>());
        bool SupportsCronCatchUp => false;
        IAsyncEnumerable<CronTickerOccurrenceEntity<TCronTicker>> QueueCronTickerOccurrences((DateTime Key, InternalManagerContext[] Items) cronTickerOccurrences, CancellationToken cancellationToken = default);
        IAsyncEnumerable<CronTickerOccurrenceEntity<TCronTicker>> QueueTimedOutCronTickerOccurrences(CancellationToken cancellationToken = default);
        Task UpdateCronTickerOccurrence(InternalFunctionContext functionContext, CancellationToken cancellationToken = default);
        Task ReleaseAcquiredCronTickerOccurrences(Guid[] occurrenceIds, CancellationToken cancellationToken = default);
        Task<byte[]> GetCronTickerOccurrenceRequest(Guid tickerId, CancellationToken cancellationToken = default);
        Task UpdateCronTickerOccurrencesWithUnifiedContext(Guid[] timeTickerIds, InternalFunctionContext functionContext, CancellationToken cancellationToken = default);
        Task<Guid[]> TransitionQueuedCronOccurrencesToInProgressAsync(
            IReadOnlyCollection<AcquisitionLease> leases,
            CancellationToken cancellationToken = default)
            => Task.FromResult(Array.Empty<Guid>());
        Task ReleaseDeadNodeOccurrenceResources(string instanceIdentifier, CancellationToken cancellationToken = default);
        #endregion

        #region Stale_Job_Recovery
        /// <summary>
        /// Whether this provider fully implements lease renewal and stale-job recovery.
        /// Defaults to <c>false</c> so a provider (or a partial third-party override) that
        /// has not implemented the whole contract fails closed: the background renewal and
        /// watchdog loops skip it instead of trusting the compatibility-safe defaults below.
        /// EF Core and MongoDB override this to <c>true</c>.
        /// </summary>
        bool SupportsLeaseBasedRecovery => false;
        // Default implementations keep external providers (e.g. Redis) compiling; they opt in
        // by overriding both these members and SupportsLeaseBasedRecovery. The defaults claim
        // NO success — zero renewed, nothing still held, nothing recovered — so a provider that
        // never renews a lease cannot masquerade as one that does.
        Task<int> RenewTimeTickerLeases(Guid[] timeTickerIds, DateTime leaseUntil, CancellationToken cancellationToken = default)
            => Task.FromResult(0);
        Task<int> RenewCronTickerOccurrenceLeases(Guid[] occurrenceIds, DateTime leaseUntil, CancellationToken cancellationToken = default)
            => Task.FromResult(0);
        /// <summary>Of the given ids, returns those still held (InProgress + locked) by this node.</summary>
        Task<Guid[]> GetStillHeldTickerIds(Guid[] timeTickerIds, Guid[] occurrenceIds, CancellationToken cancellationToken = default)
            => Task.FromResult(Array.Empty<Guid>());

        // Generation-aware (fenced) lease operations. These are the safe overloads: they match
        // on id + AcquisitionToken so a row re-acquired under a newer generation (same node ABA)
        // or recovered by another node is never renewed/confirmed under a stale owner's snapshot.
        //
        // The default implementations FAIL CLOSED — they claim NOTHING renewed and NOTHING held,
        // and deliberately do NOT delegate to the ID-only overloads above. A provider that
        // advertises SupportsLeaseBasedRecovery but has not implemented generation fencing must
        // not silently fall back to unfenced ID-only renewal; failing closed surfaces its running
        // jobs as lost (local execution cancelled) instead of masquerading as safe. EF Core and
        // MongoDB override all three with per-id+token predicates.
        Task<int> RenewTimeTickerLeases(IReadOnlyCollection<AcquisitionLease> leases, DateTime leaseUntil, CancellationToken cancellationToken = default)
            => Task.FromResult(0);
        Task<int> RenewCronTickerOccurrenceLeases(IReadOnlyCollection<AcquisitionLease> leases, DateTime leaseUntil, CancellationToken cancellationToken = default)
            => Task.FromResult(0);
        /// <summary>
        /// Of the given leases, returns the ids still held by this node under the SAME generation
        /// (InProgress + locked by this node + matching AcquisitionToken). Fail-closed default.
        /// </summary>
        Task<Guid[]> GetStillHeldTickerIds(IReadOnlyCollection<AcquisitionLease> timeTickerLeases, IReadOnlyCollection<AcquisitionLease> occurrenceLeases, CancellationToken cancellationToken = default)
            => Task.FromResult(Array.Empty<Guid>());
        /// <summary>
        /// Chain lease: a root time ticker whose terminal write carried
        /// <see cref="InternalFunctionContext.RetainsChainLease"/> keeps its <c>LeaseUntil</c>, lock
        /// holder and <c>ChainGeneration</c> while its descendants run. Lease renewal treats such a
        /// root as held under its <c>ChainGeneration</c>, stale recovery fences the generation and
        /// cancels its InProgress descendants once the lease expires, and this call ends the lease
        /// when the tree finishes. Returns the number of roots released (0 when not held).
        /// </summary>
        Task<int> ReleaseChainLeaseAsync(AcquisitionLease rootLease, CancellationToken cancellationToken = default)
            => Task.FromResult(0);
        /// <summary>
        /// Applies the OnStale policy to InProgress tickers whose lease expired:
        /// Restart (bounded by <paramref name="maxStaleRestarts"/>) resets them to
        /// Idle for re-acquisition; Cancel (or exhausted restarts) marks them
        /// Cancelled with a stale reason.
        /// </summary>
        Task<StaleTickerRecoveryResult> RecoverStaleTickers(int maxStaleRestarts, CancellationToken cancellationToken = default)
            => Task.FromResult(new StaleTickerRecoveryResult());
        #endregion
        
        #region Retention
        /// <summary>
        /// Whether this provider implements the built-in job-retention delete methods below with
        /// semantically-correct, bounded, concurrency-safe behavior. Defaults to <c>false</c> so a
        /// third-party provider that has not implemented retention fails closed: if retention is
        /// explicitly configured against it, startup surfaces a clear error instead of silently
        /// deleting nothing. Built-in providers (EF Core, MongoDB, Redis, in-memory) override to <c>true</c>.
        /// </summary>
        bool SupportsRetention => false;

        /// <summary>
        /// Repairs provider-specific retention indexes in one bounded, resumable step. Providers
        /// without secondary retention indexes inherit the completed no-op for source compatibility.
        /// </summary>
        Task<RetentionIndexReconciliationResult> ReconcileRetentionIndexesAsync(
            int batchSize, CancellationToken cancellationToken = default)
            => Task.FromResult(RetentionIndexReconciliationResult.Completed);

        /// <summary>
        /// Examines up to <paramref name="batchSize"/> candidate root chains starting strictly after
        /// <paramref name="cursor"/> (keyset ordering by <c>(ExecutedAt, Id)</c> ascending), deletes those
        /// that are fully eligible, and returns the rows removed, whether more candidates remain, and the
        /// keyset position to resume from.
        /// <para>
        /// A chain is deleted only when EVERY node in its arbitrary-depth subtree is individually
        /// eligible: terminal status, <c>ExecutedAt</c> non-null and strictly older than the cutoff for
        /// that node's status (<see cref="RetentionCutoffs.ForStatus"/>), and not actively owned (no live
        /// <c>AcquisitionToken</c> generation and no still-live <c>LeaseUntil</c>; a stale <c>LockHolder</c>
        /// left on a terminal row is NOT an active claim). If any node is ineligible — including a status
        /// whose window is null — the WHOLE chain is retained. Deletion is all-or-nothing per chain and must
        /// re-check eligibility at delete time so a concurrently reactivated chain is never partially erased.
        /// </para>
        /// <para>
        /// The cursor advances past examined-but-retained (blocked) chains so they cannot starve later
        /// eligible chains; when traversal reaches the end the returned
        /// <see cref="RetentionChainBatchResult.NextCursor"/> is <see cref="RetentionCursor.Start"/> so a
        /// later sweep wraps and reconsiders chains that became eligible behind the previous position. Cron
        /// ticker definitions are never touched.
        /// </para>
        /// The default FAILS CLOSED: providers that do not support retention must not silently no-op.
        /// </summary>
        Task<RetentionChainBatchResult> DeleteEligibleTimeTickerChainsAsync(
            RetentionCutoffs cutoffs, int batchSize, RetentionCursor cursor, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(
                "This persistence provider does not support built-in job retention. " +
                "Remove ConfigureJobRetention or use a provider that implements SupportsRetention.");

        /// <summary>
        /// Deletes up to <paramref name="batchSize"/> eligible historical cron-ticker occurrence rows and
        /// returns the number removed plus whether more remain. Eligible = terminal status, <c>ExecutedAt</c>
        /// non-null and older than the matching cutoff, and not active/locked/owned/leased. Cron ticker
        /// <b>definitions</b> are never deleted. Eligibility is re-checked at delete time. Fails closed by default.
        /// </summary>
        Task<RetentionBatchResult> DeleteEligibleCronTickerOccurrencesAsync(
            RetentionCutoffs cutoffs, int batchSize, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(
                "This persistence provider does not support built-in job retention. " +
                "Remove ConfigureJobRetention or use a provider that implements SupportsRetention.");
        #endregion

        #region Parent_Result_Publication
        /// <summary>
        /// Whether this provider durably stores and returns per-ticker result envelopes so a child can
        /// read its direct parent's committed result. Defaults to <c>false</c> so a provider that has not
        /// implemented result storage fails closed: when a function actually publishes a result, the
        /// manager surfaces a clear error instead of silently dropping it. The in-memory provider (this
        /// slice) overrides to <c>true</c>; other built-in providers implement it in their own slices.
        /// </summary>
        bool SupportsResultPublication => false;

        /// <summary>
        /// Whether this provider can atomically apply a terminal status under the acquisition fence
        /// and report whether that exact generation won. Remote finalization requires this capability.
        /// </summary>
        bool SupportsAcknowledgedTerminalUpdates => false;

        /// <summary>
        /// Applies one terminal mutation and returns its provider-native ownership acknowledgement.
        /// Successful mutations include the explicit optional result mutation; non-successful terminal
        /// mutations must not change result storage. The default fails closed for legacy providers.
        /// </summary>
        Task<bool> CommitTerminalTickerAsync(
            InternalFunctionContext functionContext, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(
                "This persistence provider does not implement acknowledged terminal updates.");

        /// <summary>Whether this provider implements the complete durable Node finalization outbox protocol.</summary>
        bool SupportsDurableNodeFinalizationOutbox => false;

        /// <summary>
        /// Atomically commits the exact-generation terminal mutation (including optional result) and
        /// inserts the immutable finalization intent. Node callback execution never falls back to a
        /// separate terminal write and enqueue.
        /// </summary>
        Task<bool> CommitTerminalTickerAndEnqueueNodeFinalizationAsync(
            InternalFunctionContext functionContext,
            NodeFinalizationIntent intent,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException(
                "This persistence provider does not implement durable Node finalization.");

        /// <summary>Claims at most <paramref name="maxCount"/> due records under provider-native leases.</summary>
        Task<IReadOnlyList<NodeFinalizationClaim>> ClaimDueNodeFinalizationsAsync(
            string workerId,
            int maxCount,
            DateTime nowUtc,
            DateTime leaseUntilUtc,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<NodeFinalizationClaim>>(Array.Empty<NodeFinalizationClaim>());

        /// <summary>Deletes only the exact identity and claim owner represented by <paramref name="claim"/>.</summary>
        Task<bool> CompleteNodeFinalizationAsync(
            NodeFinalizationClaim claim,
            CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        /// <summary>Reschedules only the exact identity and claim owner represented by <paramref name="claim"/>.</summary>
        Task<bool> RescheduleNodeFinalizationAsync(
            NodeFinalizationClaim claim,
            DateTime availableAtUtc,
            string errorCode,
            CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        /// <summary>
        /// Commits an accepted successful terminal status and its optional result envelope as one
        /// provider mutation. A null envelope is meaningful and clears a result from an earlier run.
        /// Returns false when the ownership/generation fence rejects the completion. Every provider that
        /// advertises result publication must override this member with one atomic, fenced operation.
        /// The compatibility default fails closed because composing the legacy status update and result
        /// read APIs cannot prove atomicity and would introduce an acknowledgement/read-back race.
        /// </summary>
        Task<bool> CommitSuccessfulTickerAsync(
            InternalFunctionContext functionContext, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(
                "This persistence provider advertises result publication but does not implement the required " +
                "atomic CommitSuccessfulTickerAsync override.");

        /// <summary>
        /// Returns the committed result envelope for a time ticker, or <c>null</c> when it published none
        /// or the provider does not support result storage. Reading is non-fatal (the child simply sees no
        /// parent result); only <em>publishing</em> against an unsupported provider is an explicit failure.
        /// </summary>
        Task<TickerResultEnvelope> GetTimeTickerResultAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult<TickerResultEnvelope>(null);

        /// <summary>
        /// Returns the committed result envelope for a cron ticker occurrence, or <c>null</c> when none was
        /// published or the provider does not support result storage.
        /// </summary>
        Task<TickerResultEnvelope> GetCronTickerOccurrenceResultAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult<TickerResultEnvelope>(null);
        #endregion

        #region Reconciliation_Activation_Epoch
        bool SupportsLegacyRuntimePartitionAdoption => false;
        Task AdoptLegacyRuntimePartitionAsync(
            LegacyRuntimePartitionAdoption adoption, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(
                "The configured persistence provider does not support explicit legacy runtime partition adoption.");
        /// <summary>
        /// Whether this provider durably persists the final reconciliation activation epoch and can fence
        /// old/new rolling writers across the epoch boundary. Defaults to <c>false</c> so a third-party
        /// provider compiled against the earlier contract stays source/binary compatible, yet <b>fails
        /// closed</b> when an activation epoch is actually required — the initializer surfaces a clear
        /// compatibility error instead of silently skipping the fence and letting the scheduler poll an
        /// unreconciled store. All four built-in providers override this to <c>true</c>.
        /// </summary>
        bool SupportsReconciliationActivationEpoch => false;

        Task<ActivationEpochState> GetReconciliationActivationStateAsync(
            ReconciliationActivationScope scope, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(ReconciliationActivationScopeUnsupportedMessage);
        Task<ActivationEpochState> BeginReconciliationActivationEpochAsync(
            ReconciliationActivationScope scope, long targetEpoch, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(ReconciliationActivationScopeUnsupportedMessage);

        /// <summary>
        /// Whether <see cref="BeginReconciliationActivationEpochAsync(ReconciliationActivationScope, long, string, CancellationToken)"/>
        /// durably records the startup manifest fingerprint with the claim. Automatic reconciliation epochs
        /// require it; without it a scheduler must configure <c>UseReconciliationEpoch</c>.
        /// </summary>
        bool SupportsActivationManifest => false;

        /// <summary>
        /// Claims <paramref name="targetEpoch"/> like the overload without a manifest and, in the same atomic
        /// write, records <paramref name="manifest"/> as the epoch's startup fingerprint, moving the previous
        /// fingerprint into the bounded history (see <see cref="ActivationManifests.Advance"/>). A claim that
        /// does not write (same epoch already Activating/Activated, or a higher epoch) leaves both untouched,
        /// so callers compare the returned <see cref="ActivationEpochState.Manifest"/> with their own.
        /// </summary>
        Task<ActivationEpochState> BeginReconciliationActivationEpochAsync(
            ReconciliationActivationScope scope, long targetEpoch, string manifest,
            CancellationToken cancellationToken = default)
            => manifest == null
                ? BeginReconciliationActivationEpochAsync(scope, targetEpoch, cancellationToken)
                : throw new NotSupportedException(
                    "The configured persistence provider cannot record startup manifests. Configure UseReconciliationEpoch(...) explicitly.");
        Task<ActivationEpochState> AdvanceReconciliationCheckpointAsync(
            ReconciliationActivationScope scope, long targetEpoch, string checkpoint,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException(ReconciliationActivationScopeUnsupportedMessage);
        Task<ActivationEpochState> CommitReconciliationActivationEpochAsync(
            ReconciliationActivationScope scope, long targetEpoch, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(ReconciliationActivationScopeUnsupportedMessage);

        /// <summary>
        /// Whether the rich defined-Cron manifest is authoritative for reconciliation. Providers must
        /// advertise this only when they preserve namespace, stable identity, retirement, and revision data.
        /// </summary>
        bool SupportsAuthoritativeCronReconciliation => false;

        /// <summary>
        /// Reads the durable activation state and, when the store is not already activated at or beyond
        /// <paramref name="targetEpoch"/>, atomically claims/advances it to
        /// <see cref="ActivationEpochPhase.Activating"/> for that epoch under a provider-native fence.
        /// Concurrent nodes converge on one epoch (no double-advance); a crash between begin and commit
        /// leaves the store <see cref="ActivationEpochPhase.Activating"/> so a restart resumes from the
        /// persisted checkpoint idempotently. Never moves the epoch backwards. Fails closed by default.
        /// </summary>
        Task<ActivationEpochState> BeginReconciliationActivationEpochAsync(long targetEpoch, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(ReconciliationActivationEpochUnsupportedMessage);

        /// <summary>
        /// Durably records an opaque resume <paramref name="checkpoint"/> for the in-progress epoch so a
        /// restart resumes bounded repair rather than restarting it. A no-op when the store is not
        /// <see cref="ActivationEpochPhase.Activating"/> at <paramref name="targetEpoch"/>. Fails closed by default.
        /// </summary>
        Task<ActivationEpochState> AdvanceReconciliationCheckpointAsync(long targetEpoch, string checkpoint, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(ReconciliationActivationEpochUnsupportedMessage);

        /// <summary>
        /// Atomically flips the durable state to <see cref="ActivationEpochPhase.Activated"/> for
        /// <paramref name="targetEpoch"/> under a provider-native atomic boundary (EF serializable
        /// transaction + concurrency token, Mongo single-document CAS, Redis Lua/CAS, in-memory lock).
        /// Idempotent: re-committing an already-activated epoch (or a higher one) is a no-op. This commit
        /// is the single moment old rolling nodes observe as "fully activated". Fails closed by default.
        /// </summary>
        Task<ActivationEpochState> CommitReconciliationActivationEpochAsync(long targetEpoch, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(ReconciliationActivationEpochUnsupportedMessage);

        /// <summary>Reads the current durable activation state without mutating it. Fails closed by default.</summary>
        Task<ActivationEpochState> GetReconciliationActivationStateAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException(ReconciliationActivationEpochUnsupportedMessage);

        private const string ReconciliationActivationEpochUnsupportedMessage =
            "This persistence provider does not support the reconciliation activation epoch required to " +
            "fence rolling deployments. Upgrade to a provider that implements " +
            nameof(SupportsReconciliationActivationEpoch) + " = true, or drain old writers and run the " +
            "migration in a controlled single-node window before activation.";
        private const string ReconciliationActivationScopeUnsupportedMessage =
            "This persistence provider does not implement application-scoped reconciliation activation. " +
            "Upgrade the provider before using a shared ticker store.";
        #endregion

        #region Queryable
        ITickerQueryable<TTimeTicker> TimeTickersQuery();
        /// <summary>Read-only execution query including independently stored and embedded chain steps.</summary>
        ITickerQueryable<TTimeTicker> TimeTickersMonitoringQuery() => TimeTickersQuery();
        /// <summary>
        /// Whether <see cref="TimeTickersMonitoringQuery"/> serves filters on status, finish time and id from an index,
        /// so a promise check can read only the jobs that changed since its last check. A provider that evaluates
        /// predicates in memory keeps the default, and promises read their whole window each check instead.
        /// </summary>
        bool SupportsPromiseDeltaReads => false;
        /// <summary>
        /// Whether the store keeps a feed of time-ticker aggregates by the time they were last written, so a promise
        /// check can read what changed since its last check, and whole aggregates by root id, without a scan. A store
        /// that evaluates query predicates in memory, such as Redis, offers this instead of
        /// <see cref="SupportsPromiseDeltaReads"/>.
        /// </summary>
        bool SupportsPromiseChangeFeed => false;
        /// <summary>
        /// The function's jobs, chain steps included, from the aggregates written at or after <paramref name="since"/>.
        /// Returned jobs carry their request. Null when more than <paramref name="take"/> aggregates were written, so
        /// the caller reads its window again instead.
        /// </summary>
        Task<TTimeTicker[]> ReadTimeTickersChangedSinceAsync(string function, DateTime since, int take,
            CancellationToken cancellationToken = default) => Task.FromResult(Array.Empty<TTimeTicker>());
        /// <summary>Every job of the given aggregates: the roots and their chain steps, with their requests.</summary>
        Task<TTimeTicker[]> ReadTimeTickerAggregatesAsync(Guid[] rootIds, CancellationToken cancellationToken = default)
            => Task.FromResult(Array.Empty<TTimeTicker>());
        /// <summary>
        /// Reads bounded execution metadata for monitoring without materializing job payloads or graphs.
        /// Implementations must apply the current runtime partition and the snapshot's paging contract.
        /// </summary>
        Task<Integrations.TickerMonitoringSnapshot> ReadMonitoringSnapshotAsync(
            string function, DateTime afterUtc, DateTime throughUtc, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This provider does not support bounded monitoring queries.");
        ITickerQueryable<TCronTicker> CronTickersQuery();
        ITickerQueryable<CronTickerOccurrenceEntity<TCronTicker>> CronTickerOccurrencesQuery();
        #endregion

        #region Time_Ticker_Shared_Methods
        Task<TTimeTicker> GetTimeTickerById(Guid id, CancellationToken cancellationToken = default);
        Task<TTimeTicker[]> GetTimeTickers(Expression<Func<TTimeTicker, bool>> predicate, CancellationToken cancellationToken = default);
        Task<PaginationResult<TTimeTicker>> GetTimeTickersPaginated(Expression<Func<TTimeTicker, bool>> predicate, int pageNumber, int pageSize, CancellationToken cancellationToken = default);
        Task<int> AddTimeTickers(TTimeTicker[] tickers, CancellationToken cancellationToken = default);
        Task<int> UpdateTimeTickers(TTimeTicker[] tickers, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically cancels an Idle/Queued target and all Idle/Queued descendants. Returns the
        /// number changed, or zero if the target is missing, running, or terminal. Cancellation
        /// must fence acquisition and cached child execution; unsupported providers fail closed.
        /// </summary>
        Task<int> CancelPendingTimeTickerAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This provider does not support pending ticker cancellation.");
        Task<int> RemoveTimeTickers(Guid[] tickerIds, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically updates only a root's deletion policy, preserving its execution state and children.
        /// Returns zero if the root is missing or changed concurrently. Explicit deletion and retention
        /// must enforce the stored policy inside their own atomic deletion boundary.
        /// </summary>
        Task<int> SetTimeTickerDeleteBehaviorAsync(Guid rootId, ChainDeleteBehavior behavior, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This provider does not support updating chain deletion policies.");
        /// <summary>
        /// Whether <see cref="ReplaceTimeTickerChainAsync"/> replaces a chain atomically on this store, so
        /// the Dashboard can offer chain editing and report a clear refusal where it cannot.
        /// </summary>
        bool SupportsTimeTickerChainReplacement => false;

        /// <summary>
        /// Atomically replaces the entire time-ticker chain aggregate rooted at
        /// <paramref name="oldRootId"/> with <paramref name="newRoot"/> (root plus its whole
        /// descendant tree). Implementations MUST persist the complete replacement first and
        /// only then remove the original, all within a single transaction, so any validation
        /// or persistence failure rolls back fully and leaves the original aggregate — every
        /// node and every field (requests, retry intervals, stale/timeout/conditions) —
        /// untouched. Returns the number of new nodes inserted.
        ///
        /// The default FAILS CLOSED: a provider that has not implemented a genuinely atomic
        /// replace must not silently fall back to a non-atomic delete-then-create (the very
        /// data-loss window this method exists to close). A provider that implements it also
        /// advertises <see cref="SupportsTimeTickerChainReplacement"/>, which callers check first.
        /// </summary>
        Task<int> ReplaceTimeTickerChainAsync(Guid oldRootId, TTimeTicker newRoot, CancellationToken cancellationToken = default)
            => throw new NotSupportedException(
                "This persistence provider does not support atomic time-ticker chain replacement. " +
                "Editing a chain would require a non-atomic delete-then-create that can lose the original on failure.");
        #endregion

        #region Cron_Ticker_Shared_Methods
        Task<TCronTicker> GetCronTickerById(Guid id, CancellationToken cancellationToken);
        Task<TCronTicker[]> GetCronTickers(Expression<Func<TCronTicker, bool>> predicate, CancellationToken cancellationToken);
        Task<PaginationResult<TCronTicker>> GetCronTickersPaginated(Expression<Func<TCronTicker, bool>> predicate, int pageNumber, int pageSize, CancellationToken cancellationToken = default);
        Task<int> InsertCronTickers(TCronTicker[] tickers, CancellationToken cancellationToken);
        Task<int> UpdateCronTickers(TCronTicker[] cronTicker, CancellationToken cancellationToken);
        Task<int> RemoveCronTickers(Guid[] cronTickerIds, CancellationToken cancellationToken);
        #endregion
        
        #region Cron_TickerOccurrence_Shared_Methods
        Task<CronTickerOccurrenceEntity<TCronTicker>[]> GetAllCronTickerOccurrences(Expression<Func<CronTickerOccurrenceEntity<TCronTicker>, bool>> predicate, CancellationToken cancellationToken = default);
        Task<PaginationResult<CronTickerOccurrenceEntity<TCronTicker>>> GetAllCronTickerOccurrencesPaginated(Expression<Func<CronTickerOccurrenceEntity<TCronTicker>, bool>> predicate, int pageNumber, int pageSize, CancellationToken cancellationToken = default);
        Task<int> InsertCronTickerOccurrences(CronTickerOccurrenceEntity<TCronTicker>[] cronTickerOccurrences, CancellationToken cancellationToken);
        Task<int> RemoveCronTickerOccurrences(Guid[] cronTickerOccurrences, CancellationToken cancellationToken);
        Task<CronTickerOccurrenceEntity<TCronTicker>[]> AcquireImmediateCronOccurrencesAsync(Guid[] occurrenceIds, CancellationToken cancellationToken = default);
        /// <summary>
        /// Atomically revives one standalone cron occurrence under its existing id. Implementations
        /// clear prior result, error, progress and ownership state, reject active or chain-backed
        /// occurrences, and return null when another caller wins.
        /// </summary>
        Task<CronTickerOccurrenceEntity<TCronTicker>> AcquireCronOccurrenceOnDemandAsync(
            Guid occurrenceId, DateTime executionTime, CancellationToken cancellationToken = default)
            => Task.FromResult<CronTickerOccurrenceEntity<TCronTicker>>(null);
        Task<CronTickerOccurrenceEntity<TCronTicker>> AcquireCronOccurrenceOnDemandWithRequestAsync(
            Guid occurrenceId, DateTime executionTime, TickerRerunRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException("This store does not support editing a request during a rerun.");
        #endregion
    }

    internal static class DefinedCronMigrationCompatibilityBridge
    {
        private static readonly AsyncLocal<bool> Active = new();

        internal static IDisposable TryEnter()
        {
            if (Active.Value)
                return null;
            Active.Value = true;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() => Active.Value = false;
        }
    }
}
