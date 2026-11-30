using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TickerQ.Utilities;
using TickerQ.Utilities.Base;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.Infrastructure;
using TickerQ.Worker.V1;

namespace TickerQ.RemoteExecutor.WorkerStream;

/// <summary>Associate incoming worker diagnostics with the Core execution that authorized them.</summary>
internal sealed class NodeWorkerExecutionLogs(ITickerExecutionLogStore store, ExecutionLogOptions options, WorkerRunJournal? journal = null)
{
    private readonly ConcurrentDictionary<Guid, Attempt> _active = new();
    private readonly ILogger _capture = new TickerExecutionLoggerProvider(store, options).CreateLogger("TickerQ.Node");

    private readonly ILogger _pythonCapture = new TickerExecutionLoggerProvider(store, options).CreateLogger("TickerQ.Python");
    private readonly ILogger _dotnetCapture = new TickerExecutionLoggerProvider(store, options).CreateLogger("TickerQ.DotNet");

    public IDisposable? Track(Guid dispatch, Guid epoch, string runtime = "nodejs", TickerFunctionContext? context = null)
    {
        var scope = TickerExecutionLogScope.Current;
        if ((!options.Enabled || scope == null) && context == null) return null;
        var attempt = new Attempt(this, dispatch, epoch, scope, context, runtime switch
        {
            "python" => _pythonCapture,
            "dotnet" => _dotnetCapture,
            _ => _capture
        });
        _active[dispatch] = attempt;
        return attempt;
    }

    public async Task RetryAsync(string node, Guid epoch, WorkerRetryScheduled retry, CancellationToken ct)
    {
        if (journal == null || !Guid.TryParse(retry.DispatchId, out var id) || !_active.TryGetValue(id, out var attempt) ||
            attempt.Epoch != epoch || attempt.Context is not { } context ||
            !context.FunctionName.EndsWith("@" + node, StringComparison.OrdinalIgnoreCase)) return;
        await journal.RetryAsync(context.Type, context.Id, context.RunId, retry.Attempt, retry.DelaySeconds, ct);
    }

    public void Append(string node, Guid epoch, LogLine line)
    {
        if (line.Level is < 0 or > 5 || line.Message.Length > 16384 ||
            !Guid.TryParse(line.DispatchId, out var dispatch) || !_active.TryGetValue(dispatch, out var attempt) ||
            attempt.Epoch != epoch || !options.Enabled || attempt.Scope == null || !attempt.Scope.FunctionName.EndsWith("@" + node, StringComparison.OrdinalIgnoreCase))
            return;

        // Trust the local execution scope for ticker identity and ephemeral (test run) status.
        var scope = attempt.Scope;
        using var restored = TickerExecutionLogScope.Push(scope.TickerId, scope.FunctionName, scope.IsEphemeral);
        attempt.Logger.Log((LogLevel)line.Level, default, line.Message, null, static (message, _) => message);
    }

    private sealed record Attempt(NodeWorkerExecutionLogs Owner, Guid Dispatch, Guid Epoch, TickerExecutionLogScope? Scope, TickerFunctionContext? Context, ILogger Logger) : IDisposable
    {
        public void Dispose() => Owner._active.TryRemove(Dispatch, out _);
    }
}
