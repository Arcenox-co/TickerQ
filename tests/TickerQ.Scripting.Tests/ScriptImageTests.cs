using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TickerQ.Scripting.Model;
using TickerQ.Scripting.Runtime;
using TickerQ.Utilities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.Tests;

/// <summary>Building the image from rows and publishing it into the static function registry.</summary>
[Collection("ScriptRegistry")]
public sealed class ScriptImageTests : IDisposable
{
    private readonly ScriptingOptions _options = ScriptTestSupport.Options();
    private readonly ScriptImageHolder _holder = new();
    private readonly ScriptFunctionRegistrar _registrar;
    private readonly string _prefix;
    private readonly Func<string, bool> _previousClassifier;

    public ScriptImageTests()
    {
        var dispatcher = new ScriptFunctionDispatcher(_holder, ScriptTestSupport.Runtime(_options));
        _registrar = new ScriptFunctionRegistrar(_options, dispatcher, NullLogger<ScriptFunctionRegistrar>.Instance);
        _prefix = _options.FunctionNamePrefix;
        _previousClassifier = TickerFunctionProvider.DynamicFunctionClassifier;
        TickerFunctionProvider.DynamicFunctionClassifier = name => name.StartsWith(_prefix, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        // Leave no script functions behind for other registry tests.
        _registrar.Apply(ScriptImage.Empty);
        TickerFunctionProvider.DynamicFunctionClassifier = _previousClassifier;
    }

    private static TickerScriptRow ScriptRow(string name, string source, bool enabled = true, string schema = null, params string[] libraries)
    {
        var content = new TickerScriptDraft { Source = source, RequestSchemaJson = schema, Libraries = libraries.ToList(), MaxConcurrency = 2 };
        var state = new ScriptState
        {
            Name = name, Enabled = enabled, Draft = content,
            Published = new ScriptPublishedVersion { VersionNumber = 3, Content = content, SourceHash = ScriptSource.Hash(source) },
        };
        return new TickerScriptRow
        {
            Id = Guid.NewGuid(), Kind = TickerScriptRowKinds.Script, Name = name,
            StateJson = JsonSerializer.Serialize(state, ScriptJsonContext.Default.ScriptState), Version = 2, UpdatedAtUtc = DateTime.UtcNow,
        };
    }

    private static TickerScriptRow LibraryRow(string name, string source) => new()
    {
        Id = Guid.NewGuid(), Kind = TickerScriptRowKinds.Library, Name = name,
        StateJson = JsonSerializer.Serialize(new LibraryState { Name = name, Source = source, SourceHash = ScriptSource.Hash(source) },
            ScriptJsonContext.Default.LibraryState),
        Version = 1, UpdatedAtUtc = DateTime.UtcNow,
    };

    [Fact]
    public void Builds_published_scripts_with_their_libraries_and_skips_drafts_and_broken_rows()
    {
        var builder = ScriptTestSupport.Builder();
        var draftOnly = ScriptRow(_prefix + "Draft", "function run() {}");
        var draftState = JsonSerializer.Deserialize(draftOnly.StateJson, ScriptJsonContext.Default.ScriptState)!;
        draftState.Published = null;
        draftOnly.StateJson = JsonSerializer.Serialize(draftState, ScriptJsonContext.Default.ScriptState);

        var image = builder.Build(
        [
            LibraryRow("greeter", "globalThis.greeter = { hi: () => 'hi' };"),
            ScriptRow(_prefix + "Uses", "function run(ctx) { ctx.setResult(greeter.hi()); }", libraries: "greeter"),
            ScriptRow(_prefix + "Missing", "function run(ctx) {}", libraries: "nope"),
            ScriptRow(_prefix + "Broken", "function run( {"),
            draftOnly,
            new TickerScriptRow { Id = Guid.NewGuid(), Kind = TickerScriptRowKinds.Script, Name = _prefix + "Corrupt", StateJson = "not json" },
        ]);

        Assert.Single(image.Libraries);
        Assert.Equal([_prefix + "Broken", _prefix + "Missing", _prefix + "Uses"], image.Scripts.Keys.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Null(image.Scripts[_prefix + "Uses"].LoadError);
        Assert.Single(image.Scripts[_prefix + "Uses"].Libraries);
        Assert.Contains("nope", image.Scripts[_prefix + "Missing"].LoadError);
        Assert.Contains("does not load", image.Scripts[_prefix + "Broken"].LoadError);
        Assert.NotEqual(ScriptImage.Empty.Hash, image.Hash);
        Assert.NotEqual("empty", image.Stamp);
    }

    [Fact]
    public void Applying_an_image_registers_functions_with_schema_only_contracts_and_keeps_code_functions()
    {
        var local = "ImageTests.Local" + Guid.NewGuid().ToString("N")[..6];
        TickerFunctionProvider.RegisterFunctions(new Dictionary<string, (string, TickerTaskPriority, TickerFunctionDelegate, int)>
        {
            [local] = ("", TickerTaskPriority.Normal, (_, _, _) => Task.CompletedTask, 0),
        });
        TickerFunctionProvider.Build();

        var schema = "{\"type\":\"object\",\"properties\":{\"orderId\":{\"type\":\"string\"}}}";
        var image = ScriptTestSupport.Builder().Build(
        [
            ScriptRow(_prefix + "A", "function run(ctx) {}", schema: schema),
            ScriptRow(_prefix + "B", "function run(ctx) {}"),
        ]);
        _registrar.Apply(image);
        _holder.Current = image;

        Assert.True(TickerFunctionProvider.TickerFunctions.ContainsKey(local));
        Assert.True(TickerFunctionProvider.TickerFunctions.TryGetValue(_prefix + "A", out var a));
        Assert.Equal(2, a.MaxConcurrency);
        Assert.Equal(TickerTaskPriority.Normal, a.Priority);
        var descriptor = TickerFunctionProvider.TickerFunctionDescriptors[_prefix + "A"];
        Assert.NotNull(descriptor.Request);
        Assert.StartsWith("sha256:", descriptor.Request.Fingerprint);
        Assert.Null(TickerFunctionProvider.TickerFunctionDescriptors[_prefix + "B"].Request);
        Assert.True(TickerFunctionProvider.IsDynamicFunction(_prefix + "A"));
        Assert.False(TickerFunctionProvider.IsDynamicFunction(local));

        // A second image replaces the script slice as a whole: B is gone, C appears, the code function stays.
        var next = ScriptTestSupport.Builder().Build([ScriptRow(_prefix + "C", "function run(ctx) {}")]);
        _registrar.Apply(next);
        Assert.False(TickerFunctionProvider.TickerFunctions.ContainsKey(_prefix + "A"));
        Assert.False(TickerFunctionProvider.TickerFunctions.ContainsKey(_prefix + "B"));
        Assert.True(TickerFunctionProvider.TickerFunctions.ContainsKey(_prefix + "C"));
        Assert.True(TickerFunctionProvider.TickerFunctions.ContainsKey(local));
    }

    [Fact]
    public void A_code_function_using_the_prefix_blocks_startup()
    {
        var clash = _prefix + "Clash" + Guid.NewGuid().ToString("N")[..6];
        TickerFunctionProvider.RegisterFunctions(new Dictionary<string, (string, TickerTaskPriority, TickerFunctionDelegate, int)>
        {
            [clash] = ("", TickerTaskPriority.Normal, (_, _, _) => Task.CompletedTask, 0),
        });
        TickerFunctionProvider.Build();
        try
        {
            var ex = Assert.Throws<InvalidOperationException>(() => _registrar.EnsurePrefixIsFree());
            Assert.Contains(clash, ex.Message);
        }
        finally
        {
            TickerFunctionProvider.UnregisterRemoteFunction(clash);
        }
    }

    [Fact]
    public void Script_functions_are_left_out_of_the_startup_manifest()
    {
        var image = ScriptTestSupport.Builder().Build([ScriptRow(_prefix + "Manifest", "function run(ctx) {}")]);
        _registrar.Apply(image);

        var with = new StartupManifestBuilder().Functions().Build();
        _registrar.Apply(ScriptImage.Empty);
        var without = new StartupManifestBuilder().Functions().Build();

        Assert.Equal(without, with);
    }
}
