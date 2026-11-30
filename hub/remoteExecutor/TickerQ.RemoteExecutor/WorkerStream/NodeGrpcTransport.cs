using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Google.Protobuf;
using TickerQ.Worker.V1;

namespace TickerQ.RemoteExecutor.WorkerStream;

/// <summary>Adapts existing fenced Node execution envelopes to the bidirectional gRPC stream. No network HTTP is used.</summary>
internal sealed class NodeGrpcTransport : HttpMessageHandler
{
    private readonly ConcurrentDictionary<(string Node, Guid Epoch), SchedulerWorkerConnection> _connections = new();
    private readonly ConcurrentDictionary<string, (string Worker, TaskCompletionSource<NodeReply> Reply)> _pending = new();
    public HttpClient Client { get; }
    public NodeGrpcTransport() => Client = new HttpClient(this, false) { Timeout = Timeout.InfiniteTimeSpan };
    public void Register(string node, Guid epoch, SchedulerWorkerConnection connection) => _connections[(node, epoch)] = connection;
    public void Remove(SchedulerWorkerConnection connection)
    {
        foreach (var pair in _connections.Where(p => ReferenceEquals(p.Value, connection)))
            ((ICollection<KeyValuePair<(string Node, Guid Epoch), SchedulerWorkerConnection>>)_connections).Remove(pair);
        foreach (var pair in _pending.Where(p => p.Value.Worker == connection.WorkerId))
            if (_pending.TryRemove(pair.Key, out var pending)) pending.Reply.TrySetException(new HttpRequestException("Node worker disconnected."));
    }
    public SchedulerWorkerConnection? Find(string node, Guid epoch) => _connections.GetValueOrDefault((node.ToLowerInvariant(), epoch));
    public bool IsConnected(string node, Guid epoch) => _connections.ContainsKey((node.ToLowerInvariant(), epoch));
    public void Complete(SchedulerWorkerConnection connection, NodeReply reply)
    {
        if (_pending.TryGetValue(reply.RequestId, out var pending) && pending.Worker == connection.WorkerId)
            pending.Reply.TrySetResult(reply);
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "node.grpc.tickerq.invalid") throw new HttpRequestException("Invalid Node stream destination.");
        var node = Uri.UnescapeDataString(uri.AbsolutePath.Split('/')[1]).ToLowerInvariant();
        var body = await request.Content!.ReadAsByteArrayAsync(ct);
        using var json = JsonDocument.Parse(body);
        var epoch = json.RootElement.GetProperty("nodeEpoch").GetGuid();
        if (!_connections.TryGetValue((node, epoch), out var connection))
        {
            // A restarted process can return the existing signed epoch-mismatch acknowledgement
            // for a durable finalization intent, just as the HTTP protocol already does.
            if (uri.AbsolutePath.EndsWith("/finalize", StringComparison.Ordinal))
                connection = _connections.FirstOrDefault(p => p.Key.Node == node).Value;
            if (connection == null) throw new HttpRequestException("Node worker is offline.");
        }
        if (_pending.Count >= 2048) throw new HttpRequestException("Node transport request limit reached.");
        var id = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<NodeReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = (connection.WorkerId, completion);
        try
        {
            var call = new NodeCall { RequestId = id, Path = uri.PathAndQuery, Body = ByteString.CopyFrom(body) };
            foreach (var header in request.Headers) call.Headers[header.Key.ToLowerInvariant()] = string.Join(",", header.Value);
            await connection.WriteAsync(new SchedulerCommand { NodeCall = call }, ct);
            var reply = await completion.Task.WaitAsync(ct);
            if (reply.Status is < 100 or > 599 || reply.Body.Length > 2 * 1024 * 1024)
                throw new HttpRequestException("Invalid Node transport response.");
            var response = new HttpResponseMessage((HttpStatusCode)reply.Status) { Content = new ByteArrayContent(reply.Body.ToByteArray()) };
            foreach (var header in reply.Headers) response.Headers.TryAddWithoutValidation(header.Key, header.Value);
            return response;
        }
        finally { _pending.TryRemove(id, out _); }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) Client.Dispose();
        base.Dispose(disposing);
    }
}
