using Microsoft.Extensions.Logging;
using TickerQ.RemoteExecutor.WorkerStream;
using TickerQ.Utilities;
using TickerQ.Utilities.Infrastructure;
using TickerQ.Worker.V1;
using Xunit;

namespace TickerQ.RemoteExecutor.Tests;

public sealed class NodeWorkerExecutionLogTests
{
    [Fact]
    public void OnlyActiveWorkerCanWriteAndCoreAppliesExecutionLogPolicy()
    {
        var options = new ExecutionLogOptions { MinimumLevel = LogLevel.Warning, Redact = s => s.Replace("sensitive", "filtered") };
        var store = new InMemoryTickerExecutionLogStore(options);
        var logs = new NodeWorkerExecutionLogs(store, options);
        var ticker = Guid.NewGuid();
        var dispatch = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var other = Guid.NewGuid();
        var frame = new LogLine { DispatchId = dispatch.ToString(), TickerId = other.ToString(),
            Message = "sensitive", Level = (int)LogLevel.Warning };
        IDisposable? attempt;
        using (TickerExecutionLogScope.Push(ticker, "Example@node", isEphemeral: true))
            attempt = logs.Track(dispatch, epoch);

        using (attempt)
        {
            logs.Append("other", epoch, frame);
            logs.Append("node", Guid.NewGuid(), frame);
            logs.Append("node", epoch, frame);
            frame.Level = (int)LogLevel.Information;
            logs.Append("node", epoch, frame);
        }
        frame.Level = (int)LogLevel.Warning;
        logs.Append("node", epoch, frame);

        var line = Assert.Single(store.GetTail(ticker));
        Assert.Equal("filtered", line.Message);
        Assert.Equal("Example@node", line.FunctionName);
        Assert.Equal("TickerQ.Node", line.Category);
        Assert.True(line.IsEphemeral);
        Assert.Empty(store.GetTail(other));
    }
}
