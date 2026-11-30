using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using TickerQ.Dashboard.DependencyInjection;
using TickerQ.DependencyInjection;
using TickerQ.EntityFrameworkCore.DbContextFactory;
using TickerQ.EntityFrameworkCore.DependencyInjection;
using TickerQ.RemoteExecutor.WorkerStream;

var builder = WebApplication.CreateBuilder(args);
var key = builder.Configuration["TICKERQ_NODE_KEY"]
    ?? throw new InvalidOperationException("Set TICKERQ_NODE_KEY to the same random 32+ character key in Core and its SDK workers.");
builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenLocalhost(builder.Configuration.GetValue("TICKERQ_DASHBOARD_PORT", 5340), o => o.Protocols = HttpProtocols.Http1);
    k.ListenLocalhost(builder.Configuration.GetValue("TICKERQ_GRPC_PORT", 5341), o => o.Protocols = HttpProtocols.Http2);
});
builder.Services.AddTickerQ(options =>
{
    options.UseApplicationNamespace("node-grpc-sample");
    if (builder.Configuration["TICKERQ_LICENSE_PATH"] is { Length: > 0 } license) options.UseLicense(license);
    options.AddOperationalStore(ef => ef.UseTickerQDbContext<TickerQDbContext>(db => db.UseSqlite("Data Source=node-grpc.db")));
    options.ConfigureExecutionLogs(logs => logs.PersistToDatabase = true);
    options.ConfigureScheduler(scheduler =>
    {
        scheduler.NodeIdentifier = builder.Configuration["TICKERQ_CORE_NAME"] ?? Environment.MachineName;
        if (builder.Configuration.GetValue<int?>("TICKERQ_LEASE_RENEW_SECONDS") is { } seconds)
        {
            scheduler.LeaseRenewalInterval = TimeSpan.FromSeconds(seconds);
            scheduler.LeaseDuration = scheduler.LeaseRenewalInterval * 3;
            scheduler.FallbackIntervalChecker = scheduler.LeaseRenewalInterval;
        }
    });
    options.AddSdkWorkers(worker =>
    {
        worker.SetApiKey(key);
        foreach (var peer in (builder.Configuration["TICKERQ_CORE_PEERS"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            worker.AddPeer(peer);
        if (builder.Configuration["TICKERQ_EXECUTOR_KEY"] is { Length: > 0 } executorKey)
            worker.SetWorkerKey("analytics-worker", executorKey);
        if (builder.Configuration["TICKERQ_PRODUCER_KEY"] is { Length: > 0 } producerKey)
            worker.SetWorkerKey("python-producer", producerKey, WorkerPermissions.All);
    });
    options.AddDashboard(dashboard => dashboard.WithAuthentication(auth =>
    {
        auth.AddCookieLogin(cookie =>
        {
            cookie.AddUser("admin", "admin");
            cookie.SecureCookie = false;
            cookie.AllowEphemeralSigningKey = true;
        });
        auth.AddBasic("admin", "admin");
    }));
});
var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var database = scope.ServiceProvider.GetRequiredService<TickerQDbContext>().Database;
    database.EnsureCreated();
    // This sample predates migrations. Preserve its existing SQLite jobs when upgrading the demo.
    database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS "TickerQWorkerRuns" (
            "ApplicationNamespaceKey" TEXT NOT NULL,
            "Key" TEXT NOT NULL,
            "Version" INTEGER NOT NULL,
            "StateJson" TEXT NOT NULL,
            PRIMARY KEY ("ApplicationNamespaceKey", "Key")
        )
        """);
}
app.UseTickerQ();
app.Run();
