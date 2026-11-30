using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TickerQ.DependencyInjection;
using TickerQ.Scripting.DependencyInjection;
using TickerQ.Scripting.Model;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Interfaces.Managers;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.Tests;

/// <summary>A started TickerQ node with the in-memory store, an active license and scripting enabled.</summary>
public sealed class ScriptingHostFixture : IAsyncLifetime
{
    public IHost Host { get; private set; }
    public ITickerScriptService Scripts => Host.Services.GetRequiredService<ITickerScriptService>();
    public ITimeTickerManager<TimeTickerEntity> Time => Host.Services.GetRequiredService<ITimeTickerManager<TimeTickerEntity>>();

    public async Task InitializeAsync()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [] });
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddTickerQ(tickerq =>
        {
            tickerq.UseApplicationNamespace("scripting-tests-" + Guid.NewGuid().ToString("N")[..8])
                .UseReconciliationEpoch(1)
                .ConfigureScheduler(scheduler => scheduler.NodeIdentifier = "scripting-tests");
            tickerq.AddScripting(scripting => scripting.SyncInterval = TimeSpan.FromSeconds(1));
        });
        TestLicense.UseActive(builder.Services);
        Host = builder.Build();
        Host.UseTickerQ();
        await Host.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (Host == null) return;
        await Host.StopAsync(TimeSpan.FromSeconds(10));
        Host.Dispose();
    }
}

[CollectionDefinition("ScriptRegistry")]
public sealed class ScriptRegistryCollection : ICollectionFixture<ScriptingHostFixture>;

/// <summary>The service and the scheduler together: scripts become functions that real jobs run.</summary>
[Collection("ScriptRegistry")]
public sealed class ScriptingHostTests(ScriptingHostFixture fixture)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private ITickerScriptService Scripts => fixture.Scripts;

    private static string Unique(string stem) => "Scripts." + stem + Guid.NewGuid().ToString("N")[..6];

    private static TickerScriptDraft Draft(string source, string schema = null) => new()
    {
        Source = source, RequestSchemaJson = schema, RequestRequired = schema != null,
    };

    [Fact]
    public async Task A_published_script_runs_as_a_scheduled_job_and_publishes_its_result()
    {
        var name = Unique("Double");
        var schema = "{\"type\":\"object\",\"properties\":{\"value\":{\"type\":\"integer\"}},\"required\":[\"value\"]}";
        var created = await Scripts.CreateScriptAsync(name, Draft("function run(ctx) { ctx.setResult({ doubled: ctx.request.value * 2 }); }", schema), "ada");
        Assert.False(created.Summary.IsPublished);
        Assert.True(created.Summary.DraftIsValid);
        Assert.Equal("ada", created.Summary.CreatedBy);
        Assert.False(TickerFunctionProvider.TickerFunctions.ContainsKey(name));

        // Unpublished scripts are not functions yet, so scheduling one is refused like any unknown name.
        var refused = await fixture.Time.AddAsync(new TimeTickerEntity { Function = name, ExecutionTime = DateTime.UtcNow });
        Assert.False(refused.IsSucceeded);

        var published = await Scripts.PublishAsync(created.Summary.Id, created.Summary.Version, "ada");
        Assert.True(published.Summary.IsPublished);
        Assert.Equal(1, published.Summary.PublishedVersion);
        Assert.False(published.Summary.HasUnpublishedChanges);
        Assert.True(TickerFunctionProvider.TickerFunctions.ContainsKey(name));
        Assert.NotNull(TickerFunctionProvider.TickerFunctionDescriptors[name].Request);

        var added = await fixture.Time.AddAsync(new TimeTickerEntity
        {
            Function = name, ExecutionTime = DateTime.UtcNow, Request = ScriptTestSupport.Request("{\"value\":21}"),
        });
        Assert.True(added.IsSucceeded, added.Exception?.ToString());
        var outcome = await fixture.Time.WaitForCompletionAsync(added.Result.Id, Wait);
        Assert.NotNull(outcome);
        Assert.True(outcome.IsSucceeded, outcome.ExceptionMessage);
        Assert.True(outcome.HasResult);
        Assert.Equal(42, outcome.GetResult(ScriptJsonContext.Default.JsonElement).GetProperty("doubled").GetInt32());

        // A payload that breaks the declared schema is refused when scheduling.
        var wrong = await fixture.Time.AddAsync(new TimeTickerEntity
        {
            Function = name, ExecutionTime = DateTime.UtcNow, Request = ScriptTestSupport.Request("{\"value\":\"x\"}"),
        });
        Assert.False(wrong.IsSucceeded);
    }

    [Fact]
    public async Task Test_runs_execute_drafts_and_published_versions_without_rows()
    {
        var name = Unique("Test");
        var created = await Scripts.CreateScriptAsync(name, Draft("function run(ctx) { ctx.log.info('v1'); ctx.setResult('published'); }"), "ada");
        var published = await Scripts.PublishAsync(created.Summary.Id, created.Summary.Version, "ada");

        var ofPublished = await Scripts.TestRunAsync(published.Summary.Id, new TickerScriptTestRunRequest());
        Assert.True(ofPublished.Success, ofPublished.Error);
        Assert.Equal(TickerStatus.Done, ofPublished.Status);
        Assert.Equal("\"published\"", ofPublished.ResultJson);

        var ofDraft = await Scripts.TestRunAsync(published.Summary.Id, new TickerScriptTestRunRequest
        {
            Draft = Draft("function run(ctx) { ctx.setResult(ctx.request.n + 1); }", "{\"type\":\"object\"}"),
            Request = ScriptTestSupport.Request("{\"n\":1}"),
        });
        Assert.True(ofDraft.Success, ofDraft.Error);
        Assert.Equal("2", ofDraft.ResultJson);

        var failing = await Scripts.TestRunAsync(published.Summary.Id, new TickerScriptTestRunRequest
        {
            Draft = Draft("function run(ctx) { throw new Error('draft failed'); }"),
        });
        Assert.False(failing.Success);
        Assert.Equal(TickerStatus.Failed, failing.Status);
        Assert.Contains("draft failed", failing.Error);

        var invalid = await Assert.ThrowsAsync<TickerScriptException>(() => Scripts.TestRunAsync(published.Summary.Id,
            new TickerScriptTestRunRequest { Draft = Draft("not a script (") }));
        Assert.Equal(400, invalid.StatusCode);
        Assert.Empty((await fixture.Time.ListAsync()).Where(t => t.Function == name));
    }

    [Fact]
    public async Task Drafts_versions_and_restore_keep_history_while_concurrency_is_enforced()
    {
        var name = Unique("Versions");
        var created = await Scripts.CreateScriptAsync(name, Draft("function run(ctx) { ctx.setResult(1); }"), "ada");
        var v1 = await Scripts.PublishAsync(created.Summary.Id, created.Summary.Version, "ada");

        var saved = await Scripts.SaveDraftAsync(v1.Summary.Id, Draft("function run(ctx) { ctx.setResult(2); }"), v1.Summary.Version, "bob");
        Assert.True(saved.Summary.HasUnpublishedChanges);
        Assert.Equal("bob", saved.Summary.UpdatedBy);
        Assert.Equal(1, saved.Summary.PublishedVersion);

        var stale = await Assert.ThrowsAsync<TickerScriptException>(() =>
            Scripts.SaveDraftAsync(saved.Summary.Id, Draft("function run(ctx) {}"), v1.Summary.Version, "carol"));
        Assert.Equal(409, stale.StatusCode);

        var v2 = await Scripts.PublishAsync(saved.Summary.Id, saved.Summary.Version, "bob");
        Assert.Equal(2, v2.Summary.PublishedVersion);
        var history = Assert.Single(v2.History);
        Assert.Equal(1, history.VersionNumber);
        Assert.True(history.SourceAvailable);

        var restored = await Scripts.RestoreVersionAsync(v2.Summary.Id, 1, v2.Summary.Version, "ada");
        Assert.Contains("setResult(1)", restored.Draft.Source);
        Assert.True(restored.Summary.HasUnpublishedChanges);
        Assert.Equal(2, restored.Summary.PublishedVersion);

        var missing = await Assert.ThrowsAsync<TickerScriptException>(() => Scripts.RestoreVersionAsync(restored.Summary.Id, 9, restored.Summary.Version, "ada"));
        Assert.Equal(404, missing.StatusCode);

        var detail = await Scripts.GetScriptAsync(restored.Summary.Id);
        Assert.Equal(restored.Summary.Version, detail.Summary.Version);
        Assert.Contains(await Scripts.ListScriptsAsync(), s => s.Name == name && s.PublishedVersion == 2);
    }

    [Fact]
    public async Task Invalid_drafts_cannot_be_published_and_names_are_checked()
    {
        var name = Unique("Invalid");
        var created = await Scripts.CreateScriptAsync(name, Draft("const noRun = 1;"), "ada");
        Assert.False(created.Summary.DraftIsValid);
        Assert.Contains(created.DraftValidation.Diagnostics, d => d.Code == "entry-point");

        var rejected = await Assert.ThrowsAsync<TickerScriptException>(() => Scripts.PublishAsync(created.Summary.Id, created.Summary.Version, "ada"));
        Assert.Equal(400, rejected.StatusCode);
        Assert.Contains("run", rejected.Message);

        var badName = await Assert.ThrowsAsync<TickerScriptException>(() => Scripts.CreateScriptAsync("NoPrefix", Draft("function run() {}"), "ada"));
        Assert.Equal(400, badName.StatusCode);

        var duplicate = await Assert.ThrowsAsync<TickerScriptException>(() => Scripts.CreateScriptAsync(name, Draft("function run() {}"), "ada"));
        Assert.Equal(409, duplicate.StatusCode);

        var validation = await Scripts.ValidateAsync(Draft("function run(ctx) { eval('x'); }"));
        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task Disabled_scripts_fail_their_jobs_and_deleted_scripts_leave_the_registry()
    {
        var name = Unique("Toggle");
        var created = await Scripts.CreateScriptAsync(name, Draft("function run(ctx) { ctx.setResult('ran'); }"), "ada");
        var published = await Scripts.PublishAsync(created.Summary.Id, created.Summary.Version, "ada");

        var disabled = await Scripts.SetEnabledAsync(published.Summary.Id, false, published.Summary.Version, "ada");
        Assert.False(disabled.Summary.Enabled);
        Assert.True(TickerFunctionProvider.TickerFunctions.ContainsKey(name));

        var added = await fixture.Time.AddAsync(new TimeTickerEntity { Function = name, ExecutionTime = DateTime.UtcNow });
        Assert.True(added.IsSucceeded, added.Exception?.ToString());
        var outcome = await fixture.Time.WaitForCompletionAsync(added.Result.Id, Wait);
        Assert.Equal(TickerStatus.Failed, outcome.Status);
        Assert.Contains("disabled", outcome.ExceptionMessage);

        var enabled = await Scripts.SetEnabledAsync(disabled.Summary.Id, true, disabled.Summary.Version, "ada");
        Assert.True(enabled.Summary.Enabled);

        Assert.True(await Scripts.DeleteScriptAsync(enabled.Summary.Id));
        Assert.False(await Scripts.DeleteScriptAsync(enabled.Summary.Id));
        Assert.False(TickerFunctionProvider.TickerFunctions.ContainsKey(name));
        Assert.Null(await Scripts.GetScriptAsync(enabled.Summary.Id));
    }

    [Fact]
    public async Task Libraries_are_validated_shared_by_scripts_and_protected_while_in_use()
    {
        var libraryName = "greeter" + Guid.NewGuid().ToString("N")[..6];
        var validation = await Scripts.ValidateLibraryAsync(new TickerScriptLibraryInput
        {
            Name = libraryName, Source = "(function (g) { g." + libraryName + " = { hi: (n) => 'hi ' + n }; })(globalThis);",
        });
        Assert.True(validation.IsValid);
        Assert.Equal([libraryName], validation.Globals);

        var library = await Scripts.AddLibraryAsync(new TickerScriptLibraryInput
        {
            Name = libraryName, LibraryVersion = "1.0.0", Description = "says hi",
            Source = "(function (g) { g." + libraryName + " = { hi: (n) => 'hi ' + n }; })(globalThis);",
        }, "ada");
        Assert.Equal("ada", library.Summary.AddedBy);
        Assert.Contains(await Scripts.ListLibrariesAsync(), l => l.Name == libraryName && l.UsedBy.Count == 0);

        var duplicate = await Assert.ThrowsAsync<TickerScriptException>(() => Scripts.AddLibraryAsync(new TickerScriptLibraryInput
        {
            Name = libraryName, Source = "globalThis.x = 1;",
        }, "ada"));
        Assert.Equal(409, duplicate.StatusCode);

        var name = Unique("UsesLib");
        var draft = Draft("function run(ctx) { ctx.setResult(" + libraryName + ".hi('bob')); }");
        draft.Libraries = [libraryName];
        var created = await Scripts.CreateScriptAsync(name, draft, "ada");
        var published = await Scripts.PublishAsync(created.Summary.Id, created.Summary.Version, "ada");
        Assert.Contains((await Scripts.GetLibraryAsync(library.Summary.Id)).Summary.UsedBy, user => user == name);

        var run = await Scripts.TestRunAsync(published.Summary.Id, new TickerScriptTestRunRequest());
        Assert.True(run.Success, run.Error);
        Assert.Equal("\"hi bob\"", run.ResultJson);

        var inUse = await Assert.ThrowsAsync<TickerScriptException>(() => Scripts.DeleteLibraryAsync(library.Summary.Id));
        Assert.Equal(409, inUse.StatusCode);

        Assert.True(await Scripts.DeleteScriptAsync(published.Summary.Id));
        Assert.True(await Scripts.DeleteLibraryAsync(library.Summary.Id));
        Assert.False(await Scripts.DeleteLibraryAsync(library.Summary.Id));
    }

    [Fact]
    public void Capabilities_describe_the_editor_contract()
    {
        var capabilities = Scripts.Capabilities;

        Assert.Equal("Scripts.", capabilities.FunctionNamePrefix);
        Assert.Contains("interface TickerQScriptContext", capabilities.Typings);
        Assert.Contains("async function run(ctx)", capabilities.Template);
        Assert.True(capabilities.MaxSourceBytes > 0);
    }
}
