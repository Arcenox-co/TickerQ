# SDK workers connected directly to Core

Run the scheduler, persistent store, dashboard, and worker gRPC endpoint in your existing
ASP.NET Core application. Each Node.js, .NET, or Python SDK opens an outbound bidirectional connection to
`tickerq.worker.v1.SchedulerWorkerService/OpenWorkerStream`. Its functions appear in the
existing dashboard as `FunctionName@node-name`, alongside your local functions.

All three SDKs connect directly to Core. For Node.js the stream reuses the existing signed Node execution protocol,
including process epochs, acquisition fencing, replay protection, cancellation, and durable
finalization acknowledgements. Core owns scheduling and persisted execution status.

## Core configuration

Reference `TickerQ.RemoteExecutor` alongside your existing Core, dashboard, and persistence
packages. Configure a provider that supports acknowledged terminal updates and the durable
Node finalization outbox. The sample uses EF Core with SQLite; an in-memory-only provider is
rejected at worker registration.

```csharp
using TickerQ.RemoteExecutor.WorkerStream;

builder.Services.AddTickerQ(options =>
{
    // Keep your operational store, dashboard authentication, and license configuration.
    options.AddSdkWorkers(workers =>
    {
        workers.SetWorkerKey("reports", builder.Configuration["REPORTS_WORKER_KEY"]!);
        workers.SetWorkerKey("order-producer", builder.Configuration["ORDERS_WORKER_KEY"]!,
            WorkerPermissions.Schedule | WorkerPermissions.ReadRequests);
    });
});

// Existing application startup:
app.UseTickerQ();
```

Give each worker a distinct random key of at least 32 characters from your secret store. The
default credential lets the named worker receive its own dispatches. Add `ReadRequests` for
time-job and cron-occurrence request reads, and `Schedule` for time and cron mutations across
the application. The scopes apply to the authenticated gRPC stream. Dashboard access uses its
own authentication. The sample also demonstrates the legacy shared `SetApiKey` credential,
which grants both scopes to unreserved names.

For rotation, call `SetWorkerKey` on the registered `NodeWorkerOptions` instance on **each**
Core replica and supply the replacement to that worker. The previous credential's sessions
are disconnected. `RevokeWorker(name)` disconnects sessions and keeps the name reserved.
Apply these updates through your application's trusted configuration or secret reload
mechanism. Store the same configuration durably for the next Core restart.

Expose the Core endpoint through HTTPS with HTTP/2 enabled, including any reverse proxy.
Direct mode validates server certificates; `setAllowSelfSignedCerts` does not disable that
validation. Plain HTTP is accepted by the SDK only for loopback development. Without TLS,
configure a separate HTTP/2-only Kestrel port for gRPC, as the sample does.

## Node configuration

```ts
import { TickerQSdk } from '@tickerq/sdk';

const sdk = new TickerQSdk(options => options
    .connectToCore('https://your-tickerq-host:5341')
    .setApiKey(process.env.TICKERQ_NODE_KEY!)
    .setNodeName('orders'));

sdk.registerFunction('SendEmail', async (context, signal) => {
    context.logger.info('Executing %s', context.id);
    // Pass signal to cancellable operations.
});

await sdk.start();
// During graceful application shutdown: await sdk.stop();
```

Use the existing function builder to declare request schemas and typed results. Registration
validates their canonical fingerprints. Create a job for `SendEmail@orders` in the dashboard,
or use the SDK persistence provider's add/update/delete time- and cron-ticker operations.
Request payload reads also use the stream. Manual legacy status-write APIs are unsupported
in direct mode: return from the function, throw, or use `context.setResult` and let Core
finalize the fenced execution.

The SDK reconnects automatically after a stream disconnect, retaining its process epoch.
A process restart creates a new epoch. Offline dispatches are recorded as skipped. After
`sdk.stop()`, create a new SDK instance to start again.

## Python configuration

The [Python SDK](../hub/sdks/python/README.md) registers async functions and derives dashboard request
and result schemas from their types. It uses the same authenticated execution stream as .NET.
The [Python sample](../samples/TickerQ.Sample.PythonGrpcWorker/worker.py) registers a report and a
cancellable wait on `analytics-worker`. Python logos identify its functions on Cluster, job rows,
and mixed-language chains.

## .NET configuration

Reference `TickerQ` and `TickerQ.SDK` in the worker application and register its usual
`[TickerFunction]` methods. Enable direct mode with the scheduler's gRPC address,
the shared worker API key, and a unique worker name.

```csharp
using TickerQ.DependencyInjection;
using TickerQ.SDK.DependencyInjection;

builder.Services.AddTickerQ(options =>
    options.AddTickerQSdk(worker => worker
        .ConnectToCore("https://your-tickerq-host:5341")
        .SetApiKey(builder.Configuration["TICKERQ_NODE_KEY"]
            ?? throw new InvalidOperationException("Missing worker key."))
        .SetNodeName("billing-worker")));
```

Call `host.UseTickerQ()` before starting the host. On each connection, the worker
announces its function names and typed request and result contracts. Core sends
execution and cancellation commands over the SDK's existing .NET worker stream.
Job-scoped `ILogger` output appears in the dashboard under `TickerQ.DotNet`.
Hub-connected applications can continue using `AddTickerQSdk` with their Hub key.

## Run the repository sample

From the repository root, generate a development key and export it in both terminals:

```sh
export TICKERQ_NODE_KEY="$(openssl rand -hex 32)"
```

Terminal one:

```sh
cd samples/TickerQ.Sample.NodeGrpc
# Optional: export TICKERQ_LICENSE_PATH=/path/to/your/tickerq.tqlicense
dotnet run
```

Terminal two, with the same `TICKERQ_NODE_KEY`:

```sh
cd hub/sdks/node
npm ci
npm run build
cd ../../../samples/TickerQ.Sample.NodeGrpc
node worker.mjs
```

Terminal three, with the same worker key and development license configuration:

```sh
dotnet run --project samples/TickerQ.Sample.DotNetGrpcWorker
```

The standalone .NET process appears under **Cluster nodes → .NET workers** as
**billing-worker**. In **Time Tickers → Create Ticker**, search for
`billing-worker report` and select **Report** under **Billing**. Enter
`{"name":"TickerQ"}` to get a typed greeting result. **Billing.Wait** gives you
30 seconds to try cancellation. **Billing.Schedule.ResendPayment** logs a
simulation and also exists in the scheduler so you can compare the two origins.

Open <http://localhost:5340/tickerq/dashboard> and sign in with `admin` / `admin`.
The development gRPC endpoint is `http://localhost:5341`. The sample binds only loopback,
uses a local SQLite database, and uses `EnsureCreated` for demonstration. Production hosts
should use their normal database migrations and authentication configuration.

In **Time Tickers**, create a ticker and select a function from either runtime.
The C# functions run in the scheduler process. The Node.js functions run on `node-demo`.

| Test | C# scheduler | Node.js worker |
| --- | --- | --- |
| Write a greeting to the execution log | `CSharpHello` | `NodeHello` |
| Cancel a 30-second job while it runs | `CSharpSlow` | `NodeSlow` |
| Inspect an intentional failure | `CSharpFails` | `NodeFails` |
| Submit `{"name":"TickerQ"}` and inspect the greeting result | `CSharpReport` | `NodeReport` |

For a mixed chain, open **Time Tickers → Chain Job**, select `CSharpHello` as the root,
and add `NodeReport` on `node-demo` as an **On success** child. Give it `{"name":"TickerQ"}`.
**Run chain once** queues a one-time copy through the scheduler and records the steps in
Time Tickers. **View last run** opens its flowchart. Use **Create Chain** to run the chain
at the configured time. An SDK worker can own the root or any child.

## Execution logs

Open an execution's **Logs** panel to see worker messages alongside scheduler events. In Python, use
`await ctx.log("Preparing report")`. In Node.js, use `context.logger.info('Processing %s', context.id)`. The logger also supports
`log`, `debug`, `warn`, and `error`. Direct workers also capture ordinary console calls
during the handler on Node versions that emit [console diagnostics](https://nodejs.org/api/diagnostics_channel.html#console).
Use `context.logger` on any supported Node version.

Core applies its execution log settings, including severity, category exclusions
(`TickerQ.Node`, `TickerQ.DotNet`, or `TickerQ.Python`), redaction, and retention. Delivery is best effort during a disconnect or
when the stream is full. The sample saves captured logs in SQLite. For other applications,
see [execution log storage](execution-logs.md).

## Multiple Core replicas

Use the same application namespace, operational store and worker credentials on every replica.
Set `scheduler.NodeIdentifier` to a distinct name for each Core. Configure each replica with
the direct HTTP/2 addresses of its other peers. For example, on Core A, add
`workers.AddPeer("https://core-b.internal:5341")`; on Core B, add Core A's address.
Peers authenticate mirrored worker registrations over TLS. Each physical worker opens a
single outbound connection. Core B can acquire a job, send it through Core A, and receive
the worker's logs, retry events and result. Replicas also retry lost peer connections.
Use stable per-replica addresses for this configuration and a shared gRPC load balancer as
the **worker-facing** endpoint. A worker connected to a failed Core then reconnects to a
surviving replica. Give each simultaneously running worker process its own name.

## Run history and recovery

In the details for a time job or cron occurrence, expand **Worker run history** to see the
immutable input for each dispatch, retries, configured delays, and final outcome. A rerun
keeps the job ID and starts a new run. Each chain step has its own run ID. Pass the run ID
to downstream services that accept an idempotency key. In C# use `context.RunId`, in Node
use `context.runId`, and in Python use `ctx.run_id`. A worker retry reuses it.

When Core loses a worker reply after dispatch, the external operation may already have
succeeded. **Outcome unknown** records that uncertainty and fences the job against automatic
redispatch. If the acquiring Core crashes, its successor checks the dispatch record when
recovering the stale lease. To proceed, check the downstream system, record the finding
under **Mark reconciled**, and rerun only if the operation should run again. Reconciliation
records the operator's note and identity. It does not execute the job.

Run history starts with executions dispatched by the updated Core. For EF applications,
generate and apply the migration that creates `TickerQWorkerRuns` before rolling out Core.
The SQLite sample creates its journal table on startup when upgrading an existing demo database. Redis and MongoDB create journal records on use.
Custom providers can register an `IWorkerRunStore` with atomic, partition-scoped writes.
Historical requests are stored in the application partition and returned through the
authenticated dashboard. Account for their size and retention in your store.

## Worker registration

- Registrations are runtime metadata. They are rebuilt when workers reconnect after Core
  restarts. Saved schedules remain in your operational store.
- Cron expressions in a function manifest do not create or rewrite host startup seeds.
  Create recurring schedules through the existing dashboard or API.
- Defaults allow 128 distinct node names and 512 functions per node. Configure `MaxNodes`
  and `MaxFunctionsPerNode` in `AddSdkWorkers` as needed. Disconnected registrations remain
  visible until replaced or Core restarts.
- The existing Hub connection mode remains available for deployments already using it.

## Validation

The [direct SDK integration suite](../tests/sdk-integration/test_direct_sdks.py) starts Core and all
three workers on private loopback ports. It creates a fresh SQLite database and worker key per run,
restarts Core against that database, and stops the processes when the tests finish. It uses a
development license that permits execution. Set `TICKERQ_LICENSE_PATH` to its absolute path.

From the repository root, use .NET 10, Node.js 24, and Python 3.10 or newer:

```sh
dotnet build samples/TickerQ.Sample.NodeGrpc
dotnet build tests/sdk-integration/dotnet/WorkerFixture.csproj
npm --prefix hub/sdks/node ci
npm --prefix hub/sdks/node run build
python3 -m venv .venv
. .venv/bin/activate
python -m pip install ./hub/sdks/python
python tests/sdk-integration/test_direct_sdks.py
```

| Workflow | What the suite checks |
| --- | --- |
| Discovery and authentication | Worker names, function ownership, typed request contracts, and rejected credentials |
| Concurrent executions | Each caller receives its own Unicode request, typed result, and worker log |
| Time jobs and chains | In-place rerun, edited duplicate, cross-language parent result, failure continuation, skipped branch, and cancellation |
| Cron | Automatic firing, disabling a schedule, run-on-demand, and occurrence-only request edits in all three runtimes |
| Worker-initiated scheduling | All three SDKs add, edit and remove time and cron jobs, and read time and occurrence requests. |
| Recovery | Cross-replica routing, process restarts, lost replies, durable input snapshots and operator reconciliation. |

Run the multi-replica tests with `python tests/sdk-integration/test_core_replicas.py`.
For a real execution beyond five minutes, set `TICKERQ_TEST_LONG_RUN=1` and run
`python tests/sdk-integration/test_direct_sdks.py DirectWorkerTests.test_execution_past_five_minutes`.
To test installed distribution archives, install the project's Python build requirements
(`python -m pip install build 'setuptools>=77' wheel`) and run
`python tests/sdk-integration/test_packages.py`. Its optional `--previous DIRECTORY`
accepts an older wheel, npm tarball and a compiled `dotnet/WorkerFixture.dll` worker with its dependencies.
Older workers can continue to execute during rollout. Their previous retry behavior and telemetry
remain in effect until the worker SDK is updated.

The Node.js, .NET and Python SDK unit suites and the scheduler-side worker tests also run on pull requests.
The licensed multi-process suite can be run locally with the commands above.
