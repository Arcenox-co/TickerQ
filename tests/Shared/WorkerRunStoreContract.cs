using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Exceptions;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models;

namespace TickerQ.Tests.Shared;

internal static class WorkerRunStoreContract
{
    internal static async Task VerifyAsync(IWorkerRunStore primary, IWorkerRunStore replica, IWorkerRunStore other)
    {
        const TickerType type = TickerType.TimeTicker;
        var first = new WorkerRun(Guid.NewGuid(), Guid.NewGuid(), "Invoice@billing", [1, 2, 3],
            DateTime.UtcNow, "Running", null, 1);
        var job = first.JobId;
        var second = first with { RunId = Guid.NewGuid(), Request = [4] };
        var a = new WorkerRunJournal(primary);
        var b = new WorkerRunJournal(replica);
        await a.OpenAsync(type, first, default);
        Assert.Empty(await new WorkerRunJournal(other).ListAsync(type, job, null, default));
        Assert.True(await b.RetryAsync(type, job, first.RunId, 1, 10, default));
        Assert.False(await b.RetryAsync(type, job, first.RunId, 2, 10, default));
        await Assert.ThrowsAsync<SdkOfflineSkipException>(() => b.OpenAsync(type, second, default));
        Assert.True(await b.RequiresReconciliationAsync(type, job, default));
        Assert.False(await b.ResolveAsync(type, job, second.RunId, "stale", "operator", default));
        Assert.True(await b.ResolveAsync(type, job, first.RunId, "Verified invoice", "operator", default));
        await b.OpenAsync(type, second, default);
        Assert.False(await a.FinishAsync(type, job, first.RunId, "Failed", 0, "late reply"));
        Assert.True(await b.FinishAsync(type, job, second.RunId, "Done", 0, null));
        var history = await a.ListAsync(type, job, null, default);
        Assert.Equal(new[] { second.RunId, first.RunId }, history.Select(x => x.RunId));
        Assert.Equal(new byte[] { 1, 2, 3 }, history[1].Request);
        Assert.Equal("operator", history[1].ResolvedBy);
        Assert.Equal(10, Assert.Single(history[1].ScheduledRetries).DelaySeconds);
    }
}
