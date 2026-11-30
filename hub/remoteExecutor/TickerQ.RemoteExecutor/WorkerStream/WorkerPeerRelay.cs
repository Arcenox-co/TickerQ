using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using TickerQ.Worker.V1;

namespace TickerQ.RemoteExecutor.WorkerStream;

/// <summary>Advertise one attached worker to the other configured Core replicas. Each replica uses
/// its existing local dispatcher and the shared operational store still fences job acquisition.</summary>
internal sealed class WorkerPeerRelay : IAsyncDisposable
{
    internal const string ForwardedHeader = "tickerq-peer-forwarded";
    private readonly CancellationTokenSource _stop;
    private readonly Peer[] _peers;
    private readonly Task[] _tasks;

    internal WorkerPeerRelay(IEnumerable<Uri> peers, WorkerEvent hello, SchedulerWorkerConnection worker, ILogger logger, CancellationToken ct)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _peers = peers.Select(address => new Peer(address, hello, worker, logger)).ToArray();
        _tasks = _peers.Select(p => p.RunAsync(_stop.Token)).ToArray();
    }

    internal void Forward(WorkerEvent frame)
    {
        foreach (var peer in _peers) peer.Forward(frame);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(_tasks).ConfigureAwait(false); }
        finally { _stop.Dispose(); }
    }

    private sealed class Peer(Uri address, WorkerEvent hello, SchedulerWorkerConnection worker, ILogger logger)
    {
        private sealed class Session(AsyncDuplexStreamingCall<WorkerEvent, SchedulerCommand> call)
        {
            internal readonly ConcurrentDictionary<string, string> Requests = new();
            internal readonly ConcurrentDictionary<string, string> RunningExecutions = new();
            internal readonly ConcurrentDictionary<string, byte> Logs = new();
            internal readonly Channel<WorkerEvent> Outgoing = Channel.CreateBounded<WorkerEvent>(1024);
            internal void Abort() => call.Dispose();
        }
        private volatile Session? _session;

        internal void Forward(WorkerEvent frame)
        {
            var session = _session;
            if (session == null) return;
            if (frame.RetryScheduled != null)
            {
                if (!session.Logs.ContainsKey(frame.RetryScheduled.DispatchId)) return;
            }
            else if (frame.Heartbeat == null && frame.LogLine == null)
            {
                var key = frame.ExecutionResult?.RequestId ?? frame.NodeReply?.RequestId ?? frame.Ack?.RequestId;
                if (key == null || !session.Requests.TryRemove(key, out var dispatch)) return;
                session.RunningExecutions.TryRemove(key, out _);
                if (dispatch.Length > 0) session.Logs.TryRemove(dispatch, out _);
            }
            else if (frame.LogLine != null && !session.Logs.ContainsKey(frame.LogLine.DispatchId)) return;
            if (!session.Outgoing.Writer.TryWrite(frame) && frame.Heartbeat == null && frame.LogLine == null)
                session.Abort();
        }

        private async Task CancelOrphanedExecutionsAsync(Session session, CancellationToken ct)
        {
            // Only this peer's native executions lost their scheduler. A worker may still be
            // servicing other replicas, or a later generation of the very same ticker.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            foreach (var (request, ticker) in session.RunningExecutions)
            {
                if (timeout.IsCancellationRequested) break;
                await worker.WriteAsync(new SchedulerCommand { CancelExecution = new CancelExecution
                {
                    RequestId = Guid.NewGuid().ToString("N"), TickerId = ticker, ExecutionRequestId = request
                } }, timeout.Token).ConfigureAwait(false);
            }
        }

        internal async Task RunAsync(CancellationToken ct)
        {
            using var channel = GrpcChannel.ForAddress(address);
            var client = new SchedulerWorkerService.SchedulerWorkerServiceClient(channel);
            var delay = 1;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    using var call = client.OpenWorkerStream(new Metadata { { ForwardedHeader, "1" } }, cancellationToken: lifetime.Token);
                    await call.RequestStream.WriteAsync(hello, lifetime.Token).ConfigureAwait(false);
                    if (!await call.ResponseStream.MoveNext(lifetime.Token).ConfigureAwait(false) || call.ResponseStream.Current.HelloAck == null)
                        throw new IOException("Peer did not acknowledge worker registration.");
                    var session = new Session(call);
                    _session = session;
                    delay = 1;
                    var writer = WriteAsync();
                    try
                    {
                        while (await call.ResponseStream.MoveNext(lifetime.Token).ConfigureAwait(false))
                        {
                            var command = call.ResponseStream.Current;
                            var id = command.ExecuteFunction?.RequestId ?? command.NodeCall?.RequestId ?? command.CancelExecution?.RequestId;
                            if (id == null) continue;
                            var dispatch = command.ExecuteFunction?.RequestId ?? "";
                            if (command.NodeCall is { } node && node.Path.EndsWith("/execute", StringComparison.Ordinal))
                            {
                                using var json = JsonDocument.Parse(node.Body.Memory);
                                dispatch = json.RootElement.GetProperty("dispatchId").GetString() ?? "";
                            }
                            if (command.ExecuteFunction is { } execute) session.RunningExecutions[id] = execute.TickerId;
                            session.Requests[id] = dispatch;
                            if (dispatch.Length > 0) session.Logs[dispatch] = 0;
                            await worker.WriteAsync(command, lifetime.Token).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        _session = null;
                        session.Outgoing.Writer.TryComplete();
                        await lifetime.CancelAsync().ConfigureAwait(false);
                        try { await writer.ConfigureAwait(false); }
                        finally { await CancelOrphanedExecutionsAsync(session, ct).ConfigureAwait(false); }
                    }

                    async Task WriteAsync()
                    {
                        try
                        {
                            await foreach (var frame in session.Outgoing.Reader.ReadAllAsync(lifetime.Token))
                                await call.RequestStream.WriteAsync(frame, lifetime.Token).ConfigureAwait(false);
                        }
                        finally { await lifetime.CancelAsync().ConfigureAwait(false); }
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                { logger.LogWarning("Worker peer {Peer} disconnected ({Error}); reconnecting", address, ex.GetType().Name); }
                catch (Exception) when (ct.IsCancellationRequested) { return; }
                try { await Task.Delay(TimeSpan.FromSeconds(delay), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                delay = Math.Min(30, delay * 2);
            }
        }
    }
}
