using System;

namespace TickerQ.Utilities.DashboardDtos;

internal interface IWorkerNodeDirectory
{
    WorkerNodeDto[] GetWorkers();
    string[] GetFunctions(string name);
}

internal sealed class WorkerNodeDto
{
    public string Name { get; init; }
    public string Runtime { get; init; }
    public Guid InstanceId { get; init; }
    public string RuntimeVersion { get; init; }
    public DateTime? ConnectedAt { get; init; }
    public DateTime? LastHeartbeat { get; init; }
    public NodeHealthStatus HealthStatus { get; init; }
    public int FunctionCount { get; init; }
    public int? ActiveJobs { get; init; }
    public int? QueuedJobs { get; init; }
}
