using System.Text.Json.Serialization;
using TickerQ.Utilities.Base;

namespace TickerQ.Sample.NodeGrpc;

public sealed class SchedulerJobs(ILogger<SchedulerJobs> logger)
{
    [TickerFunction("Billing.Schedule.ResendPayment")]
    public Task ResendPayment()
    {
        logger.LogInformation("Simulated payment resend");
        return Task.CompletedTask;
    }

    [TickerFunction(nameof(CSharpHello))]
    public Task CSharpHello()
    {
        logger.LogInformation("Hello from the C# scheduler");
        return Task.CompletedTask;
    }

    [TickerFunction(nameof(CSharpSlow))]
    public async Task CSharpSlow(TickerFunctionContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Starting a 30-second wait");
        for (var step = 1; step <= 6; step++)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            await context.ReportProgressAsync(step * 100 / 6, $"{step * 5} of 30 seconds elapsed", cancellationToken);
        }
        logger.LogInformation("Wait completed");
    }

    [TickerFunction(nameof(CSharpFails))]
    public Task CSharpFails()
    {
        logger.LogWarning("Triggering the sample failure");
        throw new InvalidOperationException("Intentional C# demo failure");
    }

    [TickerFunction(nameof(CSharpReport), ResultType = typeof(GreetingResult))]
    public Task<GreetingResult> CSharpReport(TickerFunctionContext<GreetingRequest> context)
    {
        logger.LogInformation("Preparing the greeting");
        return Task.FromResult(new GreetingResult($"Hello {context.Request.Name} from C#"));
    }
}

public sealed record GreetingRequest([property: JsonPropertyName("name")] string Name);
public sealed record GreetingResult([property: JsonPropertyName("message")] string Message);
