using System.Text.Json;
using System.Text.Json.Serialization;
using TickerQ.Utilities.Base;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;

namespace SdkIntegration;

public sealed record ProducerRequest(
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("timeId")] Guid TimeId,
    [property: JsonPropertyName("cronId")] Guid CronId,
    [property: JsonPropertyName("occurrenceId")] Guid OccurrenceId);

public sealed class ProducerJob(ITickerPersistenceProvider<TimeTickerEntity, CronTickerEntity> store)
{
    [TickerFunction("Test.Transient", ResultType = typeof(int))]
    public Task<int> Transient(TickerFunctionContext context)
        => context.RetryCount == 0
            ? throw new InvalidOperationException("Temporary downstream outage")
            : Task.FromResult(context.RetryCount);

    // Exercise the public SDK provider while a scheduler-initiated job owns the same stream.
    [TickerFunction("Test.Produce")]
    public async Task Produce(TickerFunctionContext<ProducerRequest> context, CancellationToken ct)
    {
        var args = context.Request;
        var time = new TimeTickerEntity { Id = args.TimeId, Function = "Billing.Report", ExecutionTime = DateTime.UtcNow.AddDays(1) };
        var cron = new CronTickerEntity { Id = args.CronId, Function = "Billing.Report", Expression = "0 0 1 1 *", IsEnabled = false };
        if (args.Phase == "prepare")
        {
            time.Request = cron.Request = """{"name":"first"}"""u8.ToArray();
            Expect(1, await store.AddTimeTickers([time], ct));
            Expect(1, await store.InsertCronTickers([cron], ct));
            time.Request = cron.Request = """{"name":"updated"}"""u8.ToArray();
            Expect(1, await store.UpdateTimeTickers([time], ct));
            Expect(1, await store.UpdateCronTickers([cron], ct));
            var reads = await Task.WhenAll(store.GetTimeTickerRequest(time.Id, ct),
                store.GetCronTickerOccurrenceRequest(args.OccurrenceId, ct), store.GetTimeTickerRequest(Guid.NewGuid(), ct));
            using var updated = JsonDocument.Parse(reads[0]);
            using var occurrence = JsonDocument.Parse(reads[1]);
            if (updated.RootElement.GetProperty("name").GetString() != "updated" ||
                occurrence.RootElement.GetProperty("name").GetString() != "occurrence override" || reads[2] != null)
                throw new InvalidOperationException("Unexpected time, occurrence, or missing request payload.");
        }
        else if (args.Phase == "delete")
        {
            Expect(1, await store.RemoveTimeTickers([time.Id, Guid.NewGuid()], ct));
            Expect(0, await store.RemoveTimeTickers([time.Id], ct));
            Expect(1, await store.RemoveCronTickers([cron.Id, Guid.NewGuid()], ct));
            Expect(0, await store.RemoveCronTickers([cron.Id], ct));
        }
        else throw new ArgumentException("Unknown test phase.");
    }

    private static void Expect(int expected, int actual)
    {
        if (expected != actual)
            throw new InvalidOperationException($"Expected {expected} affected rows, got {actual}.");
    }
}
