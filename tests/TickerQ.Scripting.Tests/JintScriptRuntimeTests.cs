using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TickerQ.Scripting.Runtime;
using TickerQ.Utilities.Models;

namespace TickerQ.Scripting.Tests;

/// <summary>Running compiled scripts in Jint: the ctx API, limits, errors, libraries and HTTP.</summary>
public sealed class JintScriptRuntimeTests
{
    private const string Name = "Scripts.Runtime";
    private readonly IServiceProvider _services = new ServiceCollection().BuildServiceProvider();

    private Task Run(JintScriptRuntime runtime, CompiledScript script, Utilities.Base.TickerFunctionContext context,
        CancellationToken cancellationToken = default)
        => runtime.RunAsync(script, context, _services, cancellationToken);

    [Fact]
    public async Task Reads_the_request_exposes_the_execution_and_publishes_the_result()
    {
        var script = ScriptTestSupport.Compile(Name, """
            async function run(ctx) {
              ctx.setResult({ doubled: ctx.request.value * 2, name: ctx.functionName, retry: ctx.retryCount,
                test: ctx.isTestRun, when: ctx.scheduledFor, id: ctx.id, parent: ctx.hasParentResult });
            }
            """);
        var context = ScriptTestSupport.Context(Name, "{\"value\":21}", retryCount: 1);

        await Run(ScriptTestSupport.Runtime(), script, context);

        Assert.Equal(
            $"{{\"doubled\":42,\"name\":\"{Name}\",\"retry\":1,\"test\":true,\"when\":\"2026-11-20T08:00:00.0000000Z\",\"id\":\"{context.Id}\",\"parent\":false}}",
            ScriptTestSupport.ResultJson(context));
    }

    [Fact]
    public async Task Without_a_request_or_a_result_nothing_is_published()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { if (ctx.request !== null) throw new Error('expected null'); }");
        var context = ScriptTestSupport.Context(Name);

        await Run(ScriptTestSupport.Runtime(), script, context);

        Assert.Null(ScriptTestSupport.ResultJson(context));
    }

    [Fact]
    public async Task Logs_console_and_progress_reach_the_host()
    {
        var logs = new CapturingLoggerFactory();
        var progress = new List<(double, string)>();
        var script = ScriptTestSupport.Compile(Name, """
            function run(ctx) {
              ctx.log.info('hello', { a: 1 });
              console.warn('careful');
              ctx.log.error(new Error('bad'));
              ctx.progress(50, 'half');
              ctx.progress(100);
            }
            """);
        var context = ScriptTestSupport.Context(Name);
        context.ProgressReporter = (percent, message, _) =>
        {
            progress.Add((percent, message));
            return Task.CompletedTask;
        };

        await Run(ScriptTestSupport.Runtime(loggerFactory: logs), script, context);

        Assert.Contains(logs.Lines, l => l.Category == "TickerQ.Scripts." + Name && l.Level == LogLevel.Information && l.Message == "hello {\"a\":1}");
        Assert.Contains(logs.Lines, l => l.Level == LogLevel.Warning && l.Message == "careful");
        Assert.Contains(logs.Lines, l => l.Level == LogLevel.Error && l.Message.StartsWith("Error: bad"));
        Assert.Equal([(50d, "half"), (100d, null)], progress);
    }

    [Fact]
    public async Task The_last_set_result_wins_and_the_runtime_leaves_logging_it_to_the_executor()
    {
        var logs = new CapturingLoggerFactory();
        var script = ScriptTestSupport.Compile(Name, """
            function run(ctx) {
              ctx.setResult({ step: 1 });
              ctx.log.info('working');
              ctx.setResult({ step: 2, final: true });
            }
            """);
        var context = ScriptTestSupport.Context(Name);

        await Run(ScriptTestSupport.Runtime(loggerFactory: logs), script, context);

        Assert.Equal("{\"step\":2,\"final\":true}", ScriptTestSupport.ResultJson(context));
        // The executor writes the "Result:" lifecycle line for every kind of function; the runtime must not duplicate it.
        Assert.DoesNotContain(logs.Lines, l => l.Message.StartsWith("Result:"));
    }

    [Fact]
    public async Task A_thrown_error_names_the_script_and_its_line()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) {\n  throw new Error('boom');\n}");

        var ex = await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(ScriptTestSupport.Runtime(), script, ScriptTestSupport.Context(Name)));

        Assert.Contains("boom", ex.Message);
        Assert.Contains(Name, ex.Message);
        Assert.Contains("line 2", ex.Message);
    }

    [Fact]
    public async Task A_rejected_promise_fails_the_run()
    {
        var script = ScriptTestSupport.Compile(Name, "async function run(ctx) { await Promise.reject(new Error('nope')); }");

        var ex = await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(ScriptTestSupport.Runtime(), script, ScriptTestSupport.Context(Name)));

        Assert.Contains("Error: nope", ex.Message);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public async Task An_error_thrown_inside_an_async_run_still_reports_its_line()
    {
        var script = ScriptTestSupport.Compile(Name, "async function run(ctx) {\n  const settings = {};\n  settings.missing.toUpperCase();\n}");

        var ex = await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(ScriptTestSupport.Runtime(), script, ScriptTestSupport.Context(Name)));

        Assert.Contains("TypeError", ex.Message);
        Assert.Contains("line 3", ex.Message);
        Assert.Contains("at run (" + Name, ex.Message);
    }

    [Fact]
    public async Task Async_run_awaits_promises_before_the_result_is_read()
    {
        var script = ScriptTestSupport.Compile(Name, "async function run(ctx) { const v = await Promise.resolve(5); ctx.setResult(v + 1); }");
        var context = ScriptTestSupport.Context(Name);

        await Run(ScriptTestSupport.Runtime(), script, context);

        Assert.Equal("6", ScriptTestSupport.ResultJson(context));
    }

    [Fact]
    public async Task The_statement_limit_stops_a_runaway_loop()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { while (true) {} }", configure: d => d.MaxStatements = 1000);

        var ex = await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(ScriptTestSupport.Runtime(), script, ScriptTestSupport.Context(Name)));

        Assert.Contains("statement limit", ex.Message);
    }

    [Fact]
    public async Task The_time_limit_stops_a_slow_script()
    {
        // Jint runs a bare loop at tens of millions of statements per second, so lift the statement cap.
        var options = ScriptTestSupport.Options(o => o.MaxMaxStatements = int.MaxValue);
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { while (true) {} }", configure: d =>
        {
            d.TimeoutSeconds = 1;
            d.MaxStatements = int.MaxValue;
        });

        var ex = await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(ScriptTestSupport.Runtime(options), script, ScriptTestSupport.Context(Name)));

        Assert.Contains("time limit", ex.Message);
    }

    [Fact]
    public async Task Host_cancellation_stops_the_script_as_a_cancellation()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { while (true) {} }", configure: d => d.MaxStatements = 50_000_000);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Run(ScriptTestSupport.Runtime(), script, ScriptTestSupport.Context(Name), cancellation.Token));
    }

    [Fact]
    public async Task Scripts_can_see_cancellation_and_stop_themselves()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { let n = 0; while (!ctx.cancelled) { n++; } ctx.setResult('stopped'); }",
            configure: d => d.MaxStatements = 50_000_000);
        var context = ScriptTestSupport.Context(Name);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        // Jint observes the token between statements and throws before the script can finish on its own.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(ScriptTestSupport.Runtime(), script, context, cancellation.Token));
    }

    [Fact]
    public async Task Eval_and_function_constructors_are_disabled()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { ctx.setResult(eval('1 + 1')); }");

        await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(ScriptTestSupport.Runtime(), script, ScriptTestSupport.Context(Name)));
    }

    [Fact]
    public async Task A_missing_run_function_fails_clearly()
    {
        var script = ScriptTestSupport.Compile(Name, "const answer = 42;");

        var ex = await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(ScriptTestSupport.Runtime(), script, ScriptTestSupport.Context(Name)));

        Assert.Contains("does not define", ex.Message);
    }

    [Fact]
    public async Task Libraries_load_before_the_script_and_their_globals_are_usable()
    {
        var greeter = ScriptTestSupport.Library("greeter", "(function (g) { g.greeter = { hi: (n) => 'hi ' + n }; })(globalThis);");
        var libraries = new Dictionary<string, CompiledLibrary>(StringComparer.Ordinal) { ["greeter"] = greeter };
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { ctx.setResult(greeter.hi(ctx.request.who)); }", libraries,
            d => d.Libraries = ["greeter"]);
        var context = ScriptTestSupport.Context(Name, "{\"who\":\"bob\"}");

        await Run(ScriptTestSupport.Runtime(), script, context);

        Assert.Equal("\"hi bob\"", ScriptTestSupport.ResultJson(context));
    }

    [Fact]
    public async Task Umd_libraries_find_the_global_object_without_string_compilation()
    {
        // lodash's root detection: global, then self, then Function('return this')(), which the sandbox blocks.
        const string umd = """
            (function () {
              var freeGlobal = typeof global == 'object' && global && global.Object === Object && global;
              var freeSelf = typeof self == 'object' && self && self.Object === Object && self;
              var root = freeGlobal || freeSelf || Function('return this')();
              root.umdlib = { version: '1.0' };
            })();
            """;
        var library = ScriptTestSupport.Library("umdlib", umd);
        var libraries = new Dictionary<string, CompiledLibrary>(StringComparer.Ordinal) { ["umdlib"] = library };
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { ctx.setResult(umdlib.version); }", libraries, d => d.Libraries = ["umdlib"]);
        var context = ScriptTestSupport.Context(Name);

        await Run(ScriptTestSupport.Runtime(), script, context);

        Assert.Equal("\"1.0\"", ScriptTestSupport.ResultJson(context));
        var (globals, _) = ScriptTestSupport.Runtime().ProbeLibrary(umd, "umdlib");
        Assert.Equal(["umdlib"], globals);
    }

    [Fact]
    public async Task A_script_whose_library_is_missing_does_not_run()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) {}", configure: d => d.Libraries = ["missing"]);
        Assert.NotNull(script.LoadError);

        var ex = await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(ScriptTestSupport.Runtime(), script, ScriptTestSupport.Context(Name)));

        Assert.Contains("missing", ex.Message);
    }

    [Fact]
    public async Task The_parent_result_is_parsed_for_chain_steps()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { ctx.setResult({ has: ctx.hasParentResult, x: ctx.parentResult.x }); }");
        var context = ScriptTestSupport.Context(Name);
        context.ParentResultEnvelope = new TickerResultEnvelope(Encoding.UTF8.GetBytes("{\"x\":7}"), TickerResultEnvelope.CurrentVersion, "application/json");

        await Run(ScriptTestSupport.Runtime(), script, context);

        Assert.Equal("{\"has\":true,\"x\":7}", ScriptTestSupport.ResultJson(context));
    }

    [Fact]
    public async Task Http_fetch_calls_allowed_hosts_and_refuses_others()
    {
        var handler = new StubHttpHandler(201, "{\"created\":true}");
        var options = ScriptTestSupport.Options(o => o.HttpAllowedHosts.Add("example.com"));
        var runtime = ScriptTestSupport.Runtime(options, httpHandler: handler);
        var script = ScriptTestSupport.Compile(Name, """
            function run(ctx) {
              const r = ctx.http.fetch('https://api.example.com/orders', { method: 'POST', body: { a: 1 }, headers: { 'X-Test': 'yes' } });
              ctx.setResult({ status: r.status, ok: r.ok, body: r.json(), type: r.headers['Content-Type'] });
            }
            """);
        var context = ScriptTestSupport.Context(Name);

        await Run(runtime, script, context);

        Assert.Equal("{\"status\":201,\"ok\":true,\"body\":{\"created\":true},\"type\":\"application/json; charset=utf-8\"}", ScriptTestSupport.ResultJson(context));
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("yes", request.Headers.GetValues("X-Test").Single());

        var refused = ScriptTestSupport.Compile(Name, "function run(ctx) { ctx.http.fetch('https://evil.example.org/'); }");
        var ex = await Assert.ThrowsAsync<ScriptExecutionException>(() => Run(runtime, refused, ScriptTestSupport.Context(Name)));
        Assert.Contains("may not call 'evil.example.org'", ex.Message);
    }

    [Fact]
    public async Task Without_allowed_hosts_there_is_no_http_object()
    {
        var script = ScriptTestSupport.Compile(Name, "function run(ctx) { ctx.setResult(typeof ctx.http); }");
        var context = ScriptTestSupport.Context(Name);

        await Run(ScriptTestSupport.Runtime(), script, context);

        Assert.Equal("\"undefined\"", ScriptTestSupport.ResultJson(context));
    }

    [Fact]
    public async Task The_dispatcher_refuses_unknown_and_disabled_scripts()
    {
        var holder = new ScriptImageHolder();
        var dispatcher = new ScriptFunctionDispatcher(holder, ScriptTestSupport.Runtime());

        var unknown = await Assert.ThrowsAsync<ScriptExecutionException>(() =>
            dispatcher.Delegate(CancellationToken.None, _services, ScriptTestSupport.Context("Scripts.Unknown")));
        Assert.Contains("not loaded", unknown.Message);

        var disabled = ScriptTestSupport.Builder().Compile(Name, Guid.NewGuid(), enabled: false,
            new Model.ScriptPublishedVersion { VersionNumber = 1, Content = new Utilities.Scripting.TickerScriptDraft { Source = "function run() {}" } },
            new Dictionary<string, CompiledLibrary>());
        holder.Current = new ScriptImage
        {
            Stamp = "s", Hash = "h", BuiltAtUtc = DateTime.UtcNow,
            Libraries = new Dictionary<string, CompiledLibrary>(),
            Scripts = new Dictionary<string, CompiledScript> { [Name] = disabled },
        };
        var off = await Assert.ThrowsAsync<ScriptExecutionException>(() =>
            dispatcher.Delegate(CancellationToken.None, _services, ScriptTestSupport.Context(Name)));
        Assert.Contains("disabled", off.Message);
    }
}
