using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using TickerQ.Utilities.Base;

namespace TickerQ.Sample.DotNetGrpcWorker;

public sealed class BillingJobs(ILogger<BillingJobs> logger)
{
    [TickerFunction("Billing.Schedule.ResendPayment")]
    public Task ResendPayment()
    {
        logger.LogInformation("Simulated payment resend on the .NET billing worker");
        return Task.CompletedTask;
    }

    [TickerFunction("Billing.Report", ResultType = typeof(BillingReport))]
    public Task<BillingReport> Report(TickerFunctionContext<ReportRequest> context)
    {
        logger.LogInformation("Preparing a billing report for {Name}", context.Request.Name);
        return Task.FromResult(new BillingReport($"Hello {context.Request.Name} from the .NET worker"));
    }

    [TickerFunction("Billing.Wait")]
    public async Task Wait(CancellationToken cancellationToken)
    {
        logger.LogInformation("Starting a cancellable 30-second billing job");
        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
    }
}

public sealed record ReportRequest([property: JsonPropertyName("name")] string Name);
public sealed record BillingReport([property: JsonPropertyName("message")] string Message);
