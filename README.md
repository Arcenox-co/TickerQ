<h1 align="center">
  <img src="https://tickerq.net/tickerq-logo.svg" alt="TickerQ" width="140" />
  <br />
  TickerQ
</h1>

<p align="center">
  <strong>Job scheduling and workflows for .NET</strong><br />
  Run C# jobs in your application and connect .NET, Node.js, and Python workers to the same scheduler.
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/TickerQ"><img src="https://img.shields.io/nuget/v/TickerQ.svg?style=flat-square" alt="Stable NuGet version" /></a>
  <a href="https://www.nuget.org/packages/TickerQ"><img src="https://img.shields.io/nuget/dt/TickerQ.svg?style=flat-square" alt="NuGet downloads" /></a>
  <a href="https://license.tickerq.net"><img src="https://img.shields.io/badge/license-source--available-334155?style=flat-square" alt="Source-available license" /></a>
  <a href="https://discord.gg/ZJemWvp9MK"><img src="https://img.shields.io/badge/discord-TickerQ-5865F2?style=flat-square&logo=discord&logoColor=white" alt="Discord community" /></a>
</p>

<p align="center">
  <a href="https://license.tickerq.net/register"><strong>Start for free</strong></a> ·
  <a href="https://tickerq.net/docs/5.x/getting-started/quick-start">.NET quick start</a> ·
  <a href="#worker-sdks">Worker SDKs</a> ·
  <a href="https://tickerq.net/docs/5.x/dashboard/tour">Explore the dashboard</a> ·
  <a href="https://license.tickerq.net/pricing">View plans</a> ·
  <a href="https://github.com/Arcenox-co/TickerQ/releases">Releases</a>
</p>

---

TickerQ runs in your .NET application. Schedule a C# function once or on a cron expression, build a workflow with sequential or parallel steps, and inspect each step’s logs, result, and retries in the dashboard. A workflow can combine local C# functions, SDK workers, and published JavaScript functions from the dashboard.

> **Start for free.** Companies with annual consolidated gross revenue below **US$5 million** qualify for Community, including production use. Other eligible users include individuals, nonprofits, and education. [Check eligibility](#start-for-free) · [Get your license →](https://license.tickerq.net/register)

<p align="center">
  <a href="https://tickerq.net/docs/5.x/dashboard/tour">
    <img src="docs/images/dashboard/overview.jpg" alt="TickerQ dashboard showing scheduler health, active nodes, execution statistics, recent jobs, and upcoming work" width="1200" />
  </a>
  <br />
  <sub>Scheduler health and execution history in a two-node documentation demo. Workspace and certificate identifiers are anonymized.</sub>
</p>

## Worker SDKs

Run C# functions directly in the scheduler when they belong to the host application. To run a function in a separate service, enable `AddSdkWorkers` in your ASP.NET Core host with `TickerQ.RemoteExecutor` and a supported persistent store. Each worker opens an outbound gRPC connection and registers its functions. The scheduler owns the schedules and execution history. [Configure the host and worker credentials][workers]

| Worker | Get the SDK | Quick start | Runnable example |
| --- | --- | --- | --- |
| .NET | [TickerQ.SDK on NuGet](https://www.nuget.org/packages/TickerQ.SDK) | [Run your first worker](https://tickerq.net/docs/5.x/workers/dotnet) | [C# billing functions][dotnet-sample] |
| Node.js | [@tickerq/sdk on npm](https://www.npmjs.com/package/@tickerq/sdk) | [Run your first worker](https://tickerq.net/docs/5.x/workers/nodejs) | [JavaScript report worker][node-sample] |
| Python | [`tickerq-sdk` on PyPI](https://pypi.org/project/tickerq-sdk/) | [Run your first worker](https://tickerq.net/docs/5.x/workers/python) | [Python analytics worker][python-sample] |

**Try a cross-language workflow.** Start the sample scheduler and both workers with the same development key. In the dashboard, create a chain with `NodeReport` first and `Analytics.Report` as its child on success. Give both steps `{"name":"TickerQ"}`. Open the Python step’s result to see the Node.js greeting in `upstream_message`. [Start the scheduler and Node.js worker][run-sample] · [Start the Python worker][python-sdk]

## Why TickerQ

- **Write jobs in C#.** Use typed requests and compile-time function registration. The core scheduler and dashboard support [Native AOT](docs/native-aot.md); the AI assistant remains a managed-runtime feature.
- **Build complete workflows.** Connect jobs with conditional steps, pass results between them, and schedule a fresh chain for every recurring run.
- **Keep execution under control.** Set retries, priorities, per-host function concurrency, and cron overlap policies. Cancel pending work or request cooperative cancellation of a running job.
- **Respect business calendars.** Reuse named, time-zone-aware schedule policies for work hours, closure dates, holidays, cron schedules, and one-time jobs.
- **Catch work that never happened.** Promise in code that every row of a query, such as every paid order, gets a successful job within a time limit. TickerQ lists the rows that were never scheduled or never ran, for a person to fix or dismiss, or schedules them automatically. [Read the promises guide →](docs/promises.md)
- **Publish dashboard scripts.** With `TickerQ.Scripting`, operators can test a JavaScript function against a sample request and publish it. The function can then run as a one-time job, on a cron schedule, or as a workflow step. Scripts execute inside the .NET host under time, statement, and memory limits. Use the Node.js SDK for functions that need npm dependencies or their own deployment. [Read the scripting guide](docs/scripting.md)
- **Control late work explicitly.** Run persisted work once, skip it after a per-job grace window, or catch up only the latest eligible cron slot after downtime.
- **Commit jobs with business data.** Stage time jobs and cron schedules in the same EF Core transaction as your application changes.
- **Choose your storage.** Use EF Core, MongoDB, or Redis for persistence, with in-memory storage for development.
- **Run across application instances.** Coordinate workers through a shared operational store, isolate workloads with application namespaces, and recover interrupted work.

For example, a daily invoice workflow can **prepare invoices → generate PDFs → send them to customers**, with retries and execution history for each step. [Explore recurring chains →](https://tickerq.net/docs/5.x/guides/recurring-chains)

Schedule policies add modern calendar rules without moving date logic into job handlers. A one-time
job can reject, skip, or move to the next allowed instant, while cron schedules omit blocked
occurrences in their configured time zone. Per-job missed-execution rules separately decide whether
late persisted work or the latest missed cron slot should run. [Read the schedule policy guide →](docs/schedule-policies.md)

## A dashboard for daily operations

Understand what is scheduled, what is running, and what needs attention from the same interface.

- **Inspect each run:** live status, execution history, logs, results, and a visual view of job chains.
- **Manage scheduled work:** create and edit jobs, trigger a run, pause cron schedules, and retry or cancel executions.
- **Inspect scheduler replicas and SDK workers.** See which functions each node registered and filter job lists and executions by node.

The optional **AI assistant** helps you explore jobs and logs in natural language and prepare jobs, schedules, schedule policies, or monitoring rules. It uses the model you configure, hosted with an API key or local without one, and shows where messages go. You review and confirm changes before they are applied.

### Explore the interface

Select a view to expand its current dashboard screenshot.

<details>
<summary><strong>Workflow execution</strong> — follow parallel branches, conditions, outcomes, progress, and status</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/guides/job-chaining">
    <img src="docs/images/dashboard/workflow.jpg" alt="TickerQ workflow flowchart with a parallel group and conditional outcome jobs" width="1200" />
  </a>
</p>

</details>

<details>
<summary><strong>Visual workflow builder</strong> — create grouped branches and outcome steps without losing the job graph</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/dashboard/saved-work">
    <img src="docs/images/dashboard/workflow-builder.jpg" alt="TickerQ visual workflow builder with grouped parallel jobs and final outcome steps" width="1200" />
  </a>
</p>

</details>

<details>
<summary><strong>Execution details and logs</strong> — inspect lifecycle messages, retries, progress, errors, and application source frames</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/guides/execution-logs">
    <img src="docs/images/dashboard/execution-logs.jpg" alt="TickerQ execution details with database-backed lifecycle logs and application failure evidence" width="1200" />
  </a>
</p>

</details>

<details>
<summary><strong>Drafts and templates</strong> — keep unfinished work non-executable and reuse complete chain designs</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/dashboard/saved-work">
    <img src="docs/images/dashboard/saved-work.jpg" alt="TickerQ Saved Work page with a one-time draft and reusable chain templates" width="1200" />
  </a>
</p>

</details>

<details>
<summary><strong>Cluster nodes</strong> — compare replica health, capacity, queues, versions, and registered functions</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/dashboard/clustering">
    <img src="docs/images/dashboard/nodes.jpg" alt="TickerQ Nodes page showing two healthy replicas with execution capacity, queues, and versions" width="1200" />
  </a>
</p>

</details>

<details>
<summary><strong>Schedule policies</strong> — define business hours, holidays, and maintenance windows once and combine them</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/guides/schedule-policies/business-calendars">
    <img src="docs/images/dashboard/schedule-policies.jpg" alt="TickerQ Schedule Policies page with business hours, a maintenance window, and a composed payments policy" width="1200" />
  </a>
</p>

</details>

<details>
<summary><strong>AI assistant</strong> — review diagnoses, repeated failure patterns, recoveries, and proposed actions</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/dashboard/ai-assistant">
    <img src="docs/images/dashboard/ai-operations.jpg" alt="TickerQ Assistant overview with investigations, recovery signals, and recent failures" width="1200" />
  </a>
</p>

</details>

<details>
<summary><strong>AI chat</strong> — ask about runs in natural language and confirm proposed changes, with a hosted or local model</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/dashboard/ai-assistant">
    <img src="docs/images/dashboard/ai-chat.jpg" alt="TickerQ AI chat with a proposed schedule policy and Confirm and Dismiss actions" width="1200" />
  </a>
</p>

</details>

<details>
<summary><strong>Integrations and monitoring</strong> — configure Slack, Teams, webhooks, alert rules, and monitors</summary>

<p align="center">
  <a href="https://tickerq.net/docs/5.x/integrations">
    <img src="docs/images/dashboard/integrations.jpg" alt="TickerQ Integrations page with Slack and custom webhook connections" width="1200" />
  </a>
</p>

</details>

## Alerts, deadlines, and recovery

Connect **Slack**, **Microsoft Teams**, or a **custom webhook** with `TickerQ.Integrations`. Choose which functions to monitor and configure destinations, alert rules, and message payloads from the dashboard.

Set a daily completion deadline, detect repeated failures, or flag jobs that run too long. Enable recovery messages when a monitored issue clears. OpenTelemetry instrumentation connects execution traces to your existing observability tools.

[Explore integrations and monitoring →](https://tickerq.net/docs/5.x/integrations)

## Packages

Add the packages your application needs. Installation and configuration are covered in the [documentation](https://tickerq.net/docs/5.x).

| Package | Purpose |
| --- | --- |
| [TickerQ](src/TickerQ) | Scheduling and job execution |
| [TickerQ.Dashboard](src/TickerQ.Dashboard) | Management dashboard and optional AI assistant |
| [TickerQ.RemoteExecutor](hub/remoteExecutor/TickerQ.RemoteExecutor) | gRPC endpoint for SDK workers in an ASP.NET Core host |
| [TickerQ.SDK](hub/sdks/dotnet/TickerQ.SDK) | Run a .NET worker in a separate service |
| [TickerQ.Scripting](src/TickerQ.Scripting) | Test and publish JavaScript workflow steps from the dashboard |
| [TickerQ.EntityFrameworkCore](src/TickerQ.EntityFrameworkCore) | Relational storage through EF Core |
| [TickerQ.MongoDB](src/TickerQ.MongoDB) | MongoDB persistence |
| [TickerQ.Caching.StackExchangeRedis](src/TickerQ.Caching.StackExchangeRedis) | Redis persistence, caching, and coordination |
| [TickerQ.Integrations](src/TickerQ.Integrations) | Slack, Teams, webhooks, and job monitoring |
| [TickerQ.Instrumentation.OpenTelemetry](src/TickerQ.Instrumentation.OpenTelemetry) | Execution tracing |

[Utilities](src/TickerQ.Utilities) and the [source generator](src/TickerQ.SourceGenerator) provide shared contracts and compile-time registration. Keep .NET packages on matching release versions.

The [worker SDKs](#worker-sdks) connect directly to your own TickerQ host. [TickerQ Hub](https://hub.tickerq.net) is an optional hosted service for centralized scheduling across applications and has its own terms.

## Start for free

| License | Who it is for | Use |
| --- | --- | --- |
| **Community** | Companies below US$5M annual consolidated gross revenue and other eligible users listed below | Free, including production use; annual renewal while eligible |
| **Evaluation** | Organizations evaluating TickerQ | One-time 30-day evaluation for internal, non-production use |
| **Commercial subscription** | Organizations outside Community eligibility, including companies at or above US$5M | Paid production use within the agreed scope |

<details>
<summary><strong>Community eligibility</strong></summary>

- **Companies:** annual worldwide gross revenue below US$5 million across the entire control group, including parents, subsidiaries, and entities under common control, for the most recently completed fiscal year.
- **Individuals:** using TickerQ solely on their own behalf, not for an employer or client.
- **Nonprofits:** validly registered nonprofit organizations.
- **Education:** eligible institutions, students, educators, and academic researchers using TickerQ primarily for teaching, learning, or noncommercial academic research.

For client work, the client must qualify independently or hold a paid license. Community certificates last 12 months and require renewed eligibility confirmation before expiry. The [license agreement](LICENSE.md) defines the full eligibility and usage terms.

</details>

**[Get your free Community license →](https://license.tickerq.net/register)** · [Compare commercial plans](https://license.tickerq.net/pricing)

## Documentation and support

Installation, configuration, and usage guides are available on the [documentation website](https://tickerq.net/docs/5.x).

- **Reference:** [Manager API](https://tickerq.net/docs/5.x/guides/managers) and [release notes](https://tickerq.net/docs/5.x/changelog).
- **Deployment:** [reliability](https://tickerq.net/docs/5.x/guides/reliability), [storage upgrades](https://tickerq.net/docs/5.x/guides/storage-upgrade), and [dashboard security](https://tickerq.net/docs/5.x/dashboard/authentication).
- **Support:** [Discord community](https://discord.gg/ZJemWvp9MK) and [GitHub issues](https://github.com/Arcenox-co/TickerQ/issues).
- **Contributions:** [contributing guide](CONTRIBUTING.md) and [CLA](CLA.md).

Jobs should be safe to execute more than once, since retries and recovery can repeat execution. The reliability guide covers these guarantees and deployment considerations.

## License

Current commercial versions of TickerQ are **source-available** under the [TickerQ Software License Agreement v1.0](LICENSE.md). Community, Evaluation, and paid subscriptions are covered by the same agreement. See the [licensing overview](LICENSING.md) for package coverage, version boundaries, and certificate requirements.

Older releases published under MIT or Apache 2.0 keep their original terms. [Third-party notices](THIRD-PARTY-NOTICES.md) are preserved.

---

Maintained by Arcenox with contributions from the [TickerQ community](https://github.com/Arcenox-co/TickerQ/graphs/contributors). Support ongoing development through [OpenCollective](https://opencollective.com/tickerq).

[workers]: https://github.com/Arcenox-co/TickerQ/blob/main/docs/node-grpc-workers.md#core-configuration
[run-sample]: https://github.com/Arcenox-co/TickerQ/blob/main/docs/node-grpc-workers.md#run-the-repository-sample
[dotnet-sample]: https://github.com/Arcenox-co/TickerQ/blob/main/samples/TickerQ.Sample.DotNetGrpcWorker/BillingJobs.cs
[node-sample]: https://github.com/Arcenox-co/TickerQ/blob/main/samples/TickerQ.Sample.NodeGrpc/worker.mjs
[python-sdk]: https://github.com/Arcenox-co/TickerQ/blob/main/hub/sdks/python/README.md#run-the-sample
[python-sample]: https://github.com/Arcenox-co/TickerQ/blob/main/samples/TickerQ.Sample.PythonGrpcWorker/worker.py
