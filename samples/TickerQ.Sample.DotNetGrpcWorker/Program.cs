using Microsoft.Extensions.Hosting;
using TickerQ.DependencyInjection;
using TickerQ.SDK.DependencyInjection;

var builder = Host.CreateApplicationBuilder(args);
var key = builder.Configuration["TICKERQ_NODE_KEY"]
    ?? throw new InvalidOperationException("Set TICKERQ_NODE_KEY to the scheduler's worker API key.");
builder.Services.AddTickerQ(options =>
{
    if (builder.Configuration["TICKERQ_LICENSE_PATH"] is { Length: > 0 } license)
        options.UseLicense(license);
    options.AddTickerQSdk(worker => worker
        .ConnectToCore(builder.Configuration["TICKERQ_GRPC_URL"] ?? "http://localhost:5341")
        .SetApiKey(key)
        .SetNodeName("billing-worker"));
});
using var host = builder.Build();
host.UseTickerQ();
await host.RunAsync();
