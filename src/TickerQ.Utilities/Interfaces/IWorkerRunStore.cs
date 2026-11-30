using System.Threading;
using System.Threading.Tasks;

namespace TickerQ.Utilities.Interfaces;

/// <summary>Atomic, application-partitioned records for direct worker execution history.</summary>
public interface IWorkerRunStore
{
    Task<WorkerRunRecord> ReadWorkerRunAsync(string key, CancellationToken ct);
    /// <summary>Creates at version zero, or replaces the matching version. Returns false on a competing write.</summary>
    Task<bool> WriteWorkerRunAsync(string key, long version, string json, CancellationToken ct);
}

public sealed record WorkerRunRecord(long Version, string Json);
