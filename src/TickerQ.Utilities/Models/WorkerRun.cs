using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Interfaces;

namespace TickerQ.Utilities.Models;

public sealed record WorkerRetry(int Attempt, int DelaySeconds, DateTime ScheduledAtUtc);
public sealed record WorkerRun(Guid RunId, Guid JobId, string Function, byte[] Request,
    DateTime StartedAtUtc, string State, Guid? PreviousRunId, int RetryBudget,
    int RetryCount = 0, DateTime? FinishedAtUtc = null, string Detail = null,
    WorkerRetry[] ScheduledRetries = null, string ResolvedBy = null, bool RetryCountReported = false);

[JsonSerializable(typeof(WorkerRun))]
internal partial class WorkerRunJson : JsonSerializerContext { }

/// <summary>The current run occupies a per-job slot. A terminal snapshot is archived before atomically
/// replacing the slot. Competing replicas cannot authorize two active dispatches for the same job.</summary>
public sealed class WorkerRunJournal(IWorkerRunStore store)
{
    private static string Key(TickerType type, Guid job) => $"{(int)type}/{job:N}";
    private static WorkerRun Decode(WorkerRunRecord row) => JsonSerializer.Deserialize(row.Json, WorkerRunJson.Default.WorkerRun);
    private static string Encode(WorkerRun value) => JsonSerializer.Serialize(value, WorkerRunJson.Default.WorkerRun);

    public async Task OpenAsync(TickerType type, WorkerRun run, CancellationToken ct)
    {
        var key = Key(type, run.JobId);
        var waitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var row = await store.ReadWorkerRunAsync(key, ct);
            if (row != null)
            {
                var previous = Decode(row);
                if (previous.State is "Running" or "OutcomeUnknown")
                {
                    // A fresh acquisition encounters a dispatch whose reply was never durably recorded.
                    if (previous.State == "Running" && previous.RunId != run.RunId)
                    {
                        // The preceding scheduler writes the terminal job row and then closes its
                        // journal. An immediate manual rerun can acquire the row between those writes.
                        if (System.Diagnostics.Stopwatch.GetElapsedTime(waitStarted) < TimeSpan.FromSeconds(2))
                        {
                            await Task.Delay(100, ct);
                            continue;
                        }
                        var uncertain = previous with { State = "OutcomeUnknown", Detail = "Core reacquired the job before its previous worker outcome was recorded." };
                        if (!await store.WriteWorkerRunAsync(key, row.Version, Encode(uncertain), ct)) continue;
                    }
                    throw new Exceptions.SdkOfflineSkipException($"Worker run {previous.RunId} is unsettled. Reconcile its external effects before rerunning.");
                }
                if (previous.RunId == run.RunId)
                    throw new Exceptions.SdkOfflineSkipException($"Worker run {run.RunId} already finished.");
                await store.WriteWorkerRunAsync(key + "/" + previous.RunId.ToString("N"), 0, row.Json, ct);
                run = run with { PreviousRunId = previous.RunId };
            }
            if (await store.WriteWorkerRunAsync(key, row?.Version ?? 0, Encode(run), ct)) return;
        }
    }

    private async Task<bool> ChangeAsync(TickerType type, Guid job, Guid run,
        Func<WorkerRun, WorkerRun> change, CancellationToken ct)
    {
        var key = Key(type, job);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var row = await store.ReadWorkerRunAsync(key, ct);
            if (row == null) return false;
            var current = Decode(row);
            if (current.RunId != run) return false;
            var next = change(current);
            if (next == null) return false;
            if (await store.WriteWorkerRunAsync(key, row.Version, Encode(next), ct)) return true;
        }
    }

    public Task<bool> FinishAsync(TickerType type, Guid job, Guid run, string state, int retries, string detail, bool retryCountReported = false) =>
        ChangeAsync(type, job, run, current => current.State is "Running" or "OutcomeUnknown"
            ? current with { State = state, RetryCount = Math.Max(current.RetryCount, retries),
                RetryCountReported = retryCountReported, Detail = detail, FinishedAtUtc = state == "OutcomeUnknown" ? null : DateTime.UtcNow } : null, CancellationToken.None);

    public Task<bool> RetryAsync(TickerType type, Guid job, Guid run, int attempt, int seconds, CancellationToken ct) =>
        ChangeAsync(type, job, run, current => current.State == "Running" && attempt > current.RetryCount &&
            attempt <= current.RetryBudget && seconds >= 0
            ? current with { RetryCount = attempt, ScheduledRetries = [..current.ScheduledRetries ?? [], new WorkerRetry(attempt, seconds, DateTime.UtcNow)] }
            : null, ct);

    public Task<bool> ResolveAsync(TickerType type, Guid job, Guid run, string note, string actor, CancellationToken ct) =>
        ChangeAsync(type, job, run, current => current.State == "OutcomeUnknown"
            ? current with { State = "Reconciled", FinishedAtUtc = DateTime.UtcNow, Detail = note, ResolvedBy = actor } : null, ct);

    public async Task<bool> RequiresReconciliationAsync(TickerType type, Guid job, CancellationToken ct)
    {
        var row = await store.ReadWorkerRunAsync(Key(type, job), ct);
        return row != null && Decode(row).State == "OutcomeUnknown";
    }

    public async Task<WorkerRun[]> ListAsync(TickerType type, Guid job, Guid? before, CancellationToken ct)
    {
        var key = Key(type, job);
        var row = await store.ReadWorkerRunAsync(key, ct);
        if (row == null) return [];
        var run = Decode(row);
        if (before.HasValue && run.RunId != before)
        {
            row = await store.ReadWorkerRunAsync(key + "/" + before.Value.ToString("N"), ct);
            if (row == null) return [];
            run = Decode(row);
        }
        var page = new List<WorkerRun>();
        if (!before.HasValue) page.Add(run);
        while (page.Count < 20 && run.PreviousRunId is Guid previous)
        {
            row = await store.ReadWorkerRunAsync(key + "/" + previous.ToString("N"), ct);
            if (row == null) break;
            run = Decode(row);
            page.Add(run);
        }
        return page.ToArray();
    }
}
