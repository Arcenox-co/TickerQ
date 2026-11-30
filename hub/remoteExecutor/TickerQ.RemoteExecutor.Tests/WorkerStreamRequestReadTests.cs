using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TickerQ.RemoteExecutor.Logging;
using TickerQ.RemoteExecutor.WorkerStream;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Interfaces.Managers;
using TickerQ.Worker.V1;
using Xunit;

namespace TickerQ.RemoteExecutor.Tests;

public class WorkerStreamRequestReadTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPayloadRead_CompletesTheBytesRequest(bool cronOccurrence)
    {
        var store = Substitute.For<ITickerPersistenceProvider<TimeTickerEntity, CronTickerEntity>>();
        var id = Guid.NewGuid();
        var failure = new InvalidOperationException("Test store unavailable");
        store.GetTimeTickerRequest(id, default).Returns(Task.FromException<byte[]>(failure));
        store.GetCronTickerOccurrenceRequest(id, default).Returns(Task.FromException<byte[]>(failure));
        var service = new SchedulerWorkerServiceImpl<TimeTickerEntity, CronTickerEntity>(
            new(), new(), Substitute.For<IInternalTickerManager>(), Substitute.For<ITimeTickerManager<TimeTickerEntity>>(),
            Substitute.For<ICronTickerManager<CronTickerEntity>>(), store, new TickerLogRingBuffer(),
            Substitute.For<ITickerQNotificationHubSender>(), NullLogger<SchedulerWorkerServiceImpl<TimeTickerEntity, CronTickerEntity>>.Instance);
        var writer = Substitute.For<IServerStreamWriter<SchedulerCommand>>();
        await using var connection = new SchedulerWorkerConnection(Guid.Empty, Guid.Empty, Guid.Empty, "test", "worker", 1, writer);
        var request = cronOccurrence
            ? new WorkerEvent { GetCronOccurrenceRequest = new() { RequestId = "read", TickerId = id.ToString() } }
            : new WorkerEvent { GetTimeTickerRequest = new() { RequestId = "read", TickerId = id.ToString() } };

        await service.HandleEventAsync(connection, Guid.NewGuid(), request, default);

        await writer.Received(1).WriteAsync(Arg.Is<SchedulerCommand>(reply =>
            reply.BytesResult != null && reply.BytesResult.RequestId == "read" &&
            !reply.BytesResult.Success && reply.BytesResult.Error == failure.Message), CancellationToken.None);
    }
}
