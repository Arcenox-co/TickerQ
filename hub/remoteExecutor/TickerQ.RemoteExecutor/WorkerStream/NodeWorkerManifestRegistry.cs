using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using TickerQ.RemoteExecutor.Hub;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.DashboardDtos;

namespace TickerQ.RemoteExecutor.WorkerStream;

internal sealed class NodeWorkerManifestRegistry(NodeWorkerOptions options, RemoteFunctionsSyncService sync, RemoteExecutorPersistenceCapabilities capabilities) : IWorkerNodeDirectory
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NodeWorkerPresence[] _nodes = [];

    public WorkerNodeDto[] GetWorkers()
    {
        var now = DateTime.UtcNow;
        return Volatile.Read(ref _nodes).Select(n => n.Snapshot(now)).ToArray();
    }

    public string[] GetFunctions(string name) => Volatile.Read(ref _nodes)
        .FirstOrDefault(n => string.Equals(n.Manifest.NodeName, name, StringComparison.OrdinalIgnoreCase))?.Manifest.Functions.Select(f => f.FunctionName)
        .Order(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
    private Dictionary<string, TickerResultContract> _results = new(StringComparer.OrdinalIgnoreCase);

    public async Task<NodeWorkerPresence> Register(byte[] manifest, CancellationToken ct, string runtimeVersion = "", string runtime = "nodejs")
    {
        if (runtime is not ("nodejs" or "dotnet" or "python"))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Unsupported direct worker runtime."));
        if (!capabilities.SupportsAcknowledgedTerminalUpdates)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Direct workers require an operational store with acknowledged terminal updates."));
        if (runtime == "nodejs" && !capabilities.SupportsNodeCallbacks)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Node workers require acknowledged terminal updates and a durable Node finalization outbox. Configure a supported persistent provider."));
        if (manifest.Length > 2 * 1024 * 1024) throw new RpcException(new Status(StatusCode.ResourceExhausted, "Manifest exceeds 2 MiB."));
        try
        {
            using var json = JsonDocument.Parse(manifest);
            var root = json.RootElement;
            var name = root.GetProperty("nodeName").GetString()!;
            ValidateName(name);
            var epoch = root.GetProperty("nodeEpoch").GetGuid();
            if (epoch == Guid.Empty) throw new ArgumentException("Empty epoch.");
            var node = new HubNode
            {
                NodeName = name, NodeEpoch = epoch.ToString(), SdkType = runtime,
                CallbackUrl = runtime == "nodejs" ? "https://node.grpc.tickerq.invalid/" + Uri.EscapeDataString(name.ToLowerInvariant()) : "",
                AutoMigrateExpressions = false
            };
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new Dictionary<string, TickerResultContract>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in root.GetProperty("functions").EnumerateArray())
            {
                var functionName = f.GetProperty("functionName").GetString()!;
                ValidateName(functionName);
                if (!names.Add(functionName)) throw new ArgumentException("Duplicate function.");
                if (names.Count > options.MaxFunctionsPerNode) throw new RpcException(new Status(StatusCode.ResourceExhausted, "Function limit reached."));
                var priority = (HubTaskPriority)f.GetProperty("taskPriority").GetInt32();
                if (!Enum.IsDefined(priority)) throw new ArgumentException("Invalid priority.");
                if (f.TryGetProperty("resultContract", out var result) && result.ValueKind != JsonValueKind.Null)
                {
                    var resultVersion = f.TryGetProperty("contractVersion", out var v) ? v.GetInt32() : 1;
                    var descriptor = new TickerResultContract(Text(result, "typeName"), Text(result, "mediaType"),
                        resultVersion, Text(result, "schemaDialect"), result.GetProperty("schemaJson").GetString());
                    if (descriptor.Schema == null || Text(result, "fingerprint") != descriptor.Fingerprint)
                        throw new ArgumentException("Invalid result contract fingerprint.");
                    results.Add($"{functionName}@{name}", descriptor);
                }
                node.Functions.Add(new HubFunction
                {
                    FunctionName = functionName, IsActive = true, IsEnabled = true, TaskPriority = priority,
                    NodeExpression = Text(f, "expression"), RequestType = Text(f, "requestType"),
                    RequestExampleJson = Text(f, "requestExampleJson"),
                    ContractVersion = f.TryGetProperty("contractVersion", out var version) ? version.GetInt32() : 1,
                    RequestContract = f.TryGetProperty("requestContract", out var contract) && contract.ValueKind != JsonValueKind.Null
                        ? JsonParser.Default.Parse<RequestContract>(contract.GetRawText()) : null
                });
            }
            var presence = new NodeWorkerPresence(node, epoch, runtimeVersion.Length <= 64 ? runtimeVersion : "");
            await _gate.WaitAsync(ct);
            try
            {
                var others = _nodes.Where(n => !string.Equals(n.Manifest.NodeName, name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (others.Length >= options.MaxNodes) throw new RpcException(new Status(StatusCode.ResourceExhausted, "Node limit reached."));
                var next = others.Append(presence).ToArray();
                var snapshot = new GetRegisteredFunctionsResponse();
                snapshot.Nodes.Add(next.Select(n => n.Manifest));
                var nextResults = _results.Where(p => !p.Key.EndsWith("@" + name, StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
                foreach (var result in results) nextResults.Add(result.Key, result.Value);
                // Runtime worker registration is separate from the host-owned startup seed manifest.
                // Operators can schedule these functions through the existing dashboard/API.
                await sync.RegisterFunctionsFromResponse(snapshot, ct, migrateDefinedCrons: false, resultContracts: nextResults);
                Volatile.Write(ref _nodes, next);
                _results = nextResults;
            }
            finally { _gate.Release(); }
            return presence;
        }
        catch (Exception ex) when (ex is JsonException or InvalidJsonException or InvalidProtocolBufferException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid direct worker manifest.")); }
    }
    private static string Text(JsonElement element, string field) => element.TryGetProperty(field, out var value) ? value.GetString() ?? "" : "";
    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name != name.Trim() || name.Any(c => c == '@' || char.IsControl(c)))
            throw new ArgumentException("Invalid worker/function name.");
    }
}
