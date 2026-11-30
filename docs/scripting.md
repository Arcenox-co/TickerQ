# Scripts

Some work is too small or too changeable for a deployment: a notification whose wording changes
weekly, a one-off clean-up, a glue step between two jobs. With the `TickerQ.Scripting` package an
operator writes such a function in JavaScript on the dashboard's **Scripts** page, validates it,
tests it with a sample request, and publishes it. From then on it is a function like any other:
schedule it as a time ticker, put it on a cron, use it as a chain step, declare a promise on it.

Scripts live in the operational store, so a restart loses nothing and every node runs the same
code. They run inside the application process in [Jint](https://github.com/sebastienros/jint),
a JavaScript interpreter for .NET, with no access to the CLR and under per-run limits for time,
statements, memory and recursion. That makes them safe against mistakes, not against a hostile
author: whoever may edit scripts can run code inside your application, so grant that permission
as you would grant deploy rights.

## Enable scripting

Install `TickerQ.Scripting` and call `AddScripting` inside `AddTickerQ`. On the dashboard, say who
may change scripts; without it every user can read them and nobody can edit them.

```csharp
builder.Services.AddTickerQ(options =>
{
    options.AddScripting(scripting =>
    {
        scripting.HttpAllowedHosts.Add("api.example.com"); // optional: enables ctx.http.fetch for that host
    });

    options.AddDashboard(dashboard =>
    {
        dashboard.AllowScriptManagement(context => context.User.IsInRole("Operators"));
    });
});
```

With the built-in dashboard schemes `context.User` is empty; use the request's dashboard
identity instead, for example `context.Items["auth.username"] as string == "admin"`.

**Storage.** Scripts and libraries are rows in a new table, `TickerQScripts`. EF Core
applications add it with an application-owned migration before the new binary starts:

```sh
dotnet ef migrations add AddTickerQScripts
dotnet ef database update
```

A context that applies TickerQ's entity configurations by hand also applies
`TickerQScriptConfigurations`; the model customizer and `TickerQDbContext` include it already.
MongoDB creates its `TickerQScripts` collection and index at startup; Redis needs no schema step.
A node fails to start when the table is missing, so the migration cannot be forgotten.

## Write a script

A script defines one top-level function, `run`, which may be `async`. It receives `ctx`:

```js
async function run(ctx) {
  ctx.log.info(`Sending reminder for order ${ctx.request.orderId}`);
  const response = ctx.http.fetch('https://api.example.com/reminders', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: { orderId: ctx.request.orderId },
  });
  if (!response.ok) throw new Error(`Reminder API answered ${response.status}`);
  ctx.progress(100, 'Reminder sent');
  ctx.setResult({ reminderId: response.json().id });
}
```

| Member | Meaning |
| --- | --- |
| `ctx.request` | The job's request payload, parsed from JSON; `null` when the job has none |
| `ctx.hasParentResult`, `ctx.parentResult` | The direct parent's published result in a chain, parsed from JSON |
| `ctx.id`, `ctx.functionName`, `ctx.scheduledFor`, `ctx.retryCount`, `ctx.isTestRun` | The execution; `scheduledFor` is an ISO-8601 UTC string |
| `ctx.log.debug/info/warn/error(...)` | Writes to the execution log; `console.*` does the same. Objects are JSON-encoded, errors print their stack |
| `ctx.progress(percent, message?)` | Reports [progress](progress-retries-testing.md) |
| `ctx.setResult(value)` | Publishes the job's result for the next chain step; last call wins. Like every function's result, it ends the execution log as a `Result: {...}` line (see [execution logs](execution-logs.md)) |
| `ctx.http.fetch(url, { method, headers, body })` | Synchronous HTTP to an allow-listed host; returns `{ status, ok, headers, text(), json() }`. Undefined when no host is allowed |
| `ctx.cancelled`, `ctx.throwIfCancelled()` | Cooperative cancellation; the host also stops the script between statements |

A thrown error, a rejected promise, or an exceeded limit fails the attempt like an exception in a
C# function: it is recorded on the job with the script's name, the line and column, and the
JavaScript stack, and retries apply as configured on the job.

The editor shows the TypeScript declaration of `ctx`, and the **Test run** button runs the text
in the editor, even before it is saved, with a request payload you type. Test runs are real
executions without a job row: their logs stream into the result dialog, and their side effects
happen. `ctx.isTestRun` lets a script choose a safe path.

### What a script cannot do

`eval`, `new Function`, `require`, `import`, `with`, and `process` are rejected by validation, and
string compilation is off at runtime as well. There is no file system, no network except
`ctx.http` to allow-listed hosts, and no way to reach .NET objects. A script sees only `ctx`, the
JavaScript built-ins, and the globals its libraries define.

## Request schema

A script that takes a request declares a JSON Schema (draft 2020-12, object root) on the editor's
side panel. The schema becomes the function's request contract: the dashboard's job forms are
generated from it, the manager validates payloads against it when a job is scheduled, and its
fingerprint is stamped on each job. Changing the schema changes the fingerprint, so pending jobs
scheduled under the old schema fail with contract drift; publish schema changes when no such jobs
are waiting, or keep changes additive.

## Libraries

A library is a single-file JavaScript build that defines globals, the kind published as UMD or
IIFE bundles: `lodash.min.js`, `dayjs.min.js`, `uuid`, `validator`, and most utility libraries.
Add it on the **Libraries** tab by pasting or uploading the file. TickerQ parses it, loads it in a
clean engine under the configured limits, records the globals it defines, and refuses it when it
throws, uses module syntax, or exceeds `MaxLibraryBytes`.

A script lists the libraries it uses; they load before the script, in the listed order, and the
script uses their globals (`_`, `dayjs`, ...). Libraries are immutable: to upgrade one, add the new
build under a new name or version and switch the scripts over. A library cannot be deleted while
a script's draft or published version lists it.

Libraries that need Node.js APIs, such as `require`, `process`, `fs` or `Buffer`, do not work.

## Draft, publish, versions

Every script has a **draft**, which is what the editor shows and what **Test run** executes, and
at most one **published** version, which is what jobs run. **Save draft** stores the draft and its
validation result. **Publish** validates the draft again, makes it version N+1, and registers the
function on every node. The previous versions stay in the script's history; **Restore to draft**
copies an older version's source and settings back into the draft, where you can publish it
again. The sources of the last `VersionHistoryLength` versions (ten by default) are kept.

**Disable** keeps the function registered, so jobs can still be scheduled, but every execution
fails with "disabled" instead of running. **Delete** removes the script and its function; jobs
that still name it fail as unregistered.

## Schedule a script

A published script is registered under its name, which always starts with the reserved prefix
`Scripts.`. Schedule it like any function:

```csharp
await timeTickerManager.AddAsync(new TimeTickerEntity
{
    Function = "Scripts.SendReminder",
    ExecutionTime = DateTime.UtcNow.AddMinutes(10),
    Request = TickerHelper.CreateTickerRequest(new { orderId = "ORD-1001" }),
});
```

Scripts appear in every function picker on the dashboard with a **Script** badge, can be put on
crons and in chains, and can carry a promise declared with `ConfigurePromises`. No code-registered
function may use the prefix: a node refuses to start if one does, because the scripting package
owns that slice of the registry.

Registering the function is per node and takes a moment: every node polls the store for changes
every `SyncInterval` (five seconds by default) and rebuilds its script image, so a brand-new
function reaches other nodes within that interval. A job dispatched before a publish runs the
version that is current when it executes.

## Limits and options

```csharp
options.AddScripting(scripting =>
{
    scripting.FunctionNamePrefix = "Scripts.";           // reserved for scripts
    scripting.DefaultTimeoutSeconds = 30;                // per run; a job's TimeoutSeconds still applies
    scripting.MaxTimeoutSeconds = 300;                   // the most a script may ask for
    scripting.DefaultMaxStatements = 1_000_000;
    scripting.DefaultMemoryLimitBytes = 64 * 1024 * 1024;
    scripting.MaxRecursionDepth = 256;
    scripting.MaxSourceBytes = 64 * 1024;
    scripting.MaxLibraryBytes = 2 * 1024 * 1024;
    scripting.SyncInterval = TimeSpan.FromSeconds(5);
    scripting.HttpAllowedHosts.Add("api.example.com");  // a host admits its subdomains
    scripting.HttpTimeout = TimeSpan.FromSeconds(15);
    scripting.MaxHttpResponseBytes = 1024 * 1024;
    scripting.VersionHistoryLength = 10;
});
```

Each script can lower or raise its own timeout, statement and memory limits up to the maximums,
and set a per-host `MaxConcurrency`, from the editor's side panel. Limits are cooperative: they
stop JavaScript between statements, not inside a host call such as `ctx.http.fetch`, which has its
own timeout.

## How it works

Every node keeps a **script image**: every library and published script, parsed once with Jint's
`PrepareScript`. Each run gets a fresh engine with the limits applied, loads the script's libraries,
installs `ctx`, runs the script, and is thrown away, so runs never share state. The image is
rebuilt from the store when a node starts, after every change made through this node, and whenever
the store's change stamp moves.

Script functions are registered through the same registry slice mechanism remote SDK functions
use. They are left out of the startup manifest, so adding or changing a script never claims a new
reconciliation epoch or fences other nodes. The delegate registered for a script looks the script
up in the current image when the job runs, so editing a script never republishes the registry.

## Dashboard API

| Route | Purpose |
| --- | --- |
| `GET /scripts`, `GET /scripts/{id}` | List scripts, with the editor's capabilities and typings; read one |
| `POST /scripts`, `PUT /scripts/{id}/draft`, `POST /scripts/validate` | Create, save the draft, validate a draft |
| `POST /scripts/{id}/publish`, `POST /scripts/{id}/restore`, `PUT /scripts/{id}/enabled`, `DELETE /scripts/{id}` | Publish, restore a version into the draft, enable or disable, delete |
| `POST /scripts/{id}/test-run` | Run the published version or a supplied draft as a test |
| `GET /scripts/libraries`, `POST /scripts/libraries/validate`, `POST /scripts/libraries`, `DELETE /scripts/libraries/{id}` | Libraries |

Reads are open to every dashboard user. Changes need `AllowScriptManagement` and are refused in
read-only mode and without an in-force license. Every change carries the script's `version` as
`expectedVersion`; a 409 means someone else changed it first.

## Native AOT

Jint's core is marked AOT-compatible, and the scripting package uses no reflection of its own:
the host API is a handful of delegates and `ctx` is built in JavaScript. The package is not yet
part of TickerQ's verified Native AOT set; treat it as unverified until the smoke test covers it.
