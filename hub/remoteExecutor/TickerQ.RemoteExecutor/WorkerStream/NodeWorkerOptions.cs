using System.Security.Cryptography;
using System.Text;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;

namespace TickerQ.RemoteExecutor.WorkerStream;

/// <summary>Direct SDK workers hosted by this Core application, without a separate Hub.</summary>
[Flags]
public enum WorkerPermissions { Execute = 0, ReadRequests = 1, Schedule = 2, All = ReadRequests | Schedule }

public sealed class NodeWorkerOptions
{
    internal sealed record Credential(byte[] Hash, WorkerPermissions Permissions, CancellationTokenSource Lifetime);
    private readonly object _gate = new();
    private readonly Dictionary<string, Credential?> _workers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Bind a credential to one worker. Replacing it disconnects the previous credential's streams.</summary>
    public NodeWorkerOptions SetWorkerKey(string name, string apiKey, WorkerPermissions permissions = WorkerPermissions.Execute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Trim() != name || name.Contains('@') || name.Length > 128) throw new ArgumentException("Invalid worker name.", nameof(name));
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length is < 32 or > 4096) throw new ArgumentException("Use a worker API key of 32 to 4096 characters.", nameof(apiKey));
        if ((permissions & ~WorkerPermissions.All) != 0) throw new ArgumentOutOfRangeException(nameof(permissions));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
        Credential? previous;
        lock (_gate)
        {
            if (_workers.Any(x => !string.Equals(x.Key, name, StringComparison.OrdinalIgnoreCase) && x.Value != null &&
                CryptographicOperations.FixedTimeEquals(hash, x.Value.Hash)) || CryptographicOperations.FixedTimeEquals(hash, _keyHash))
                throw new ArgumentException("Use a distinct key for each worker.", nameof(apiKey));
            _workers.TryGetValue(name, out previous);
            _workers[name] = new Credential(hash, permissions, new());
        }
        previous?.Lifetime.Cancel();
        return this;
    }

    public void RevokeWorker(string name)
    {
        Credential? previous;
        lock (_gate) { _workers.TryGetValue(name, out previous); _workers[name] = null; }
        previous?.Lifetime.Cancel();
    }

    internal bool Authorize(string name, string key, out Credential? credential)
    {
        lock (_gate)
        {
            if (!_workers.TryGetValue(name, out credential)) return Authenticate(key);
            return credential != null && key.Length is > 0 and <= 4096 &&
                CryptographicOperations.FixedTimeEquals(credential.Hash, SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        }
    }

    internal string SigningSecret(string name)
    {
        lock (_gate)
        {
            if (!_workers.TryGetValue(name, out var worker)) return Secret;
            // Peers with the same worker credential must agree on its callback signature.
            return worker == null ? string.Empty : Convert.ToBase64String(HMACSHA256.HashData(worker.Hash,
                Encoding.UTF8.GetBytes("TickerQ.NodeWorker.Signature.v1/" + name.ToUpperInvariant())));
        }
    }

    private byte[] _keyHash = Array.Empty<byte>();
    internal string Secret { get; private set; } = string.Empty;
    internal List<Uri> Peers { get; } = new();
    /// <summary>Add another Core replica's direct HTTP/2 address. Configure all other replicas, excluding this host.</summary>
    public NodeWorkerOptions AddPeer(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var address) ||
            (address.Scheme != "https" && !(address.Scheme == "http" && address.IsLoopback)) ||
            address.UserInfo.Length != 0 || address.AbsolutePath != "/" || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException("Use an HTTPS Core peer address, or HTTP on loopback.", nameof(endpoint));
        if (!Peers.Contains(address)) Peers.Add(address);
        return this;
    }
    public int MaxNodes { get; set; } = 128;
    public int MaxFunctionsPerNode { get; set; } = 512;

    public NodeWorkerOptions SetApiKey(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length is < 32 or > 4096)
            throw new ArgumentException("Supply a random worker API key of at least 32 characters.", nameof(apiKey));
        var bytes = Encoding.UTF8.GetBytes(apiKey);
        var hash = SHA256.HashData(bytes);
        lock (_gate)
        {
            if (_workers.Values.Any(w => w != null && CryptographicOperations.FixedTimeEquals(w.Hash, hash)))
                throw new ArgumentException("Use a distinct key for each worker.", nameof(apiKey));
            _keyHash = hash;
            Secret = Convert.ToBase64String(HMACSHA256.HashData(bytes, Encoding.UTF8.GetBytes("TickerQ.NodeWorkers.v1")));
        }
        return this;
    }
    internal bool Authenticate(string key) => key.Length is > 0 and <= 4096 && _keyHash.Length > 0
        && CryptographicOperations.FixedTimeEquals(_keyHash, SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    internal void Validate()
    {
        if (_keyHash.Length == 0 && _workers.Count == 0) throw new InvalidOperationException("Configure a direct worker credential using SetWorkerKey or SetApiKey.");
        if (MaxNodes is < 1 or > 10000 || MaxFunctionsPerNode is < 1 or > 10000)
            throw new InvalidOperationException("Worker limits must be between 1 and 10000.");
    }
}

public static class NodeWorkerExtensions
{
    /// <summary>Accepts Node.js SDKs on the existing gRPC worker service alongside the local dashboard.</summary>
    public static TickerOptionsBuilder<TTimeTicker, TCronTicker> AddNodeWorkers<TTimeTicker, TCronTicker>(
        this TickerOptionsBuilder<TTimeTicker, TCronTicker> builder, Action<NodeWorkerOptions> configure)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
        => builder.AddSdkWorkers(configure);

    /// <summary>Accepts direct .NET, Node.js, and Python SDK workers on the scheduler's gRPC endpoint.</summary>
    public static TickerOptionsBuilder<TTimeTicker, TCronTicker> AddSdkWorkers<TTimeTicker, TCronTicker>(
        this TickerOptionsBuilder<TTimeTicker, TCronTicker> builder, Action<NodeWorkerOptions> configure)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        var options = new NodeWorkerOptions();
        configure(options);
        options.Validate();
        return builder.AddTickerRemoteExecutor(remote =>
        {
            remote.DirectNodeWorkers = options;
            remote.WebHookSignature = options.Secret;
        });
    }
}
