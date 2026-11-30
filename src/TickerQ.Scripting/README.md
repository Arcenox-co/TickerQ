# TickerQ.Scripting

JavaScript functions for TickerQ. Operators write a script in the dashboard, validate it, test it with a sample
request, and publish it. From then on it is a function like any other: schedule it as a time ticker, put it on a cron,
use it as a chain step, or declare a promise on it.

```csharp
builder.Services.AddTickerQ(options =>
{
    options.AddScripting(scripting =>
    {
        scripting.HttpAllowedHosts.Add("api.example.com"); // enables ctx.http.fetch for that host
    });
});
```

Scripts are stored in the operational store's `TickerQScripts` table (EF Core, MongoDB, Redis, and in-memory are
supported), loaded by every node, and run in-process with [Jint](https://github.com/sebastienros/jint) under
per-run limits: time, statements, memory, and recursion. CLR access is off; a script only sees the `ctx` object.

```js
async function run(ctx) {
  ctx.log.info(`Processing order ${ctx.request.orderId}`);
  ctx.progress(50, 'Half way');
  ctx.setResult({ ok: true });
}
```

See `docs/scripting.md` in the repository for the host API, libraries, limits, and the dashboard workflow.
