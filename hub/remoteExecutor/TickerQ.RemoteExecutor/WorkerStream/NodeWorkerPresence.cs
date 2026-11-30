using TickerQ.RemoteExecutor.Hub;
using TickerQ.Utilities.DashboardDtos;
using TickerQ.Worker.V1;

namespace TickerQ.RemoteExecutor.WorkerStream;

// Each accepted manifest gets its own presence object. An older stream closing
// after a reconnect can update only its own record.
internal sealed class NodeWorkerPresence(HubNode manifest, Guid epoch, string version)
{
    private readonly object _gate = new();
    private DateTime? _connectedAt, _lastHeartbeat;
    private bool _connected;
    private int? _active, _queued;

    public HubNode Manifest { get; } = manifest;
    public Guid Epoch { get; } = epoch;

    public void Connected(DateTime now)
    {
        lock (_gate)
        {
            _connectedAt = now;
            _connected = true;
        }
    }

    public void Heartbeat(Heartbeat beat, DateTime now)
    {
        lock (_gate)
        {
            _lastHeartbeat = now;
            _active = beat.HasActiveJobs ? beat.ActiveJobs : null;
            _queued = beat.HasQueuedJobs ? beat.QueuedJobs : null;
        }
    }

    public void Disconnected()
    {
        lock (_gate) _connected = false;
    }

    public WorkerNodeDto Snapshot(DateTime now)
    {
        lock (_gate)
        {
            var age = now - (_lastHeartbeat ?? _connectedAt ?? now);
            var health = !_connected || age > TimeSpan.FromMinutes(1) ? NodeHealthStatus.Down
                : age > TimeSpan.FromSeconds(30) ? NodeHealthStatus.Degraded : NodeHealthStatus.Healthy;
            return new WorkerNodeDto
            {
                Name = Manifest.NodeName, Runtime = Manifest.SdkType, InstanceId = Epoch, RuntimeVersion = version,
                FunctionCount = Manifest.Functions.Count, ConnectedAt = _connectedAt, LastHeartbeat = _lastHeartbeat,
                HealthStatus = health, ActiveJobs = health == NodeHealthStatus.Healthy ? _active : null,
                QueuedJobs = health == NodeHealthStatus.Healthy ? _queued : null
            };
        }
    }
}
