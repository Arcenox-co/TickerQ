using TickerQ.Scripting.Validation;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.Tests;

public sealed class ScriptValidatorTests
{
    private readonly ScriptValidator _validator = new(ScriptTestSupport.Options(), ScriptTestSupport.Runtime());

    private static TickerScriptDraft Draft(string source, Action<TickerScriptDraft> configure = null)
    {
        var draft = new TickerScriptDraft { Source = source };
        configure?.Invoke(draft);
        return draft;
    }

    [Fact]
    public void A_valid_script_with_a_run_function_passes()
    {
        var result = _validator.ValidateScript(Draft("async function run(ctx) { ctx.setResult(1); }"), _ => false);

        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.True(result.EntryPointFound);
        Assert.Empty(result.Diagnostics);
        Assert.True(result.SourceBytes > 0);
    }

    [Fact]
    public void A_syntax_error_is_reported_with_its_position()
    {
        var result = _validator.ValidateScript(Draft("function run(ctx) {\n  const x = ;\n}"), _ => false);

        Assert.False(result.IsValid);
        var error = Assert.Single(result.Diagnostics, d => d.Code == "syntax");
        Assert.Equal(2, error.Line);
        Assert.NotNull(error.Column);
    }

    [Fact]
    public void A_script_without_run_is_rejected()
    {
        var result = _validator.ValidateScript(Draft("const x = 1; function start() {}"), _ => false);

        Assert.False(result.IsValid);
        Assert.False(result.EntryPointFound);
        Assert.Contains(result.Diagnostics, d => d.Code == "entry-point");
    }

    [Fact]
    public void Eval_function_constructors_and_require_are_forbidden()
    {
        var source = """
            function run(ctx) {
              eval('1');
              new Function('return 1');
              require('lodash');
            }
            """;
        var result = _validator.ValidateScript(Draft(source), _ => false);

        Assert.False(result.IsValid);
        var forbidden = result.Diagnostics.Where(d => d.Code == "forbidden").ToList();
        Assert.Equal(3, forbidden.Count);
        Assert.Equal([2, 3, 4], forbidden.Select(d => d.Line));
    }

    [Fact]
    public void Modules_and_with_statements_do_not_parse_as_a_script()
    {
        // Scripts are parsed strict, so `with` is a syntax error; `import` is module syntax.
        Assert.False(_validator.ValidateScript(Draft("import x from 'y';\nfunction run(ctx) {}"), _ => false).IsValid);
        Assert.False(_validator.ValidateScript(Draft("function run(ctx) { with (ctx) {} }"), _ => false).IsValid);
    }

    [Fact]
    public void Node_globals_only_warn()
    {
        var result = _validator.ValidateScript(Draft("function run(ctx) { ctx.log.info(process.env.X); }"), _ => false);

        Assert.True(result.IsValid);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(TickerScriptDiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("environment", warning.Code);
    }

    [Fact]
    public void Unknown_libraries_and_bad_schemas_and_limits_are_rejected()
    {
        var result = _validator.ValidateScript(Draft("function run(ctx) {}", d =>
        {
            d.Libraries = ["lodash", "lodash"];
            d.RequestSchemaJson = "{\"type\":";
            d.TimeoutSeconds = 0;
            d.MaxStatements = 1;
            d.MemoryLimitBytes = 1;
            d.MaxConcurrency = -1;
        }), name => name == "dayjs");

        Assert.False(result.IsValid);
        var codes = result.Diagnostics.Select(d => d.Code).ToList();
        Assert.Contains("library", codes);
        Assert.Contains("schema", codes);
        Assert.Equal(4, codes.Count(c => c == "limits"));
    }

    [Fact]
    public void A_valid_schema_yields_a_fingerprint_and_a_required_request_needs_one()
    {
        var withSchema = _validator.ValidateScript(Draft("function run(ctx) {}", d =>
        {
            d.RequestSchemaJson = "{\"type\":\"object\",\"properties\":{\"orderId\":{\"type\":\"string\"}},\"required\":[\"orderId\"]}";
            d.RequestRequired = true;
        }), _ => false);
        Assert.True(withSchema.IsValid, string.Join("; ", withSchema.Diagnostics.Select(d => d.Message)));
        Assert.StartsWith("sha256:", withSchema.RequestContractFingerprint);

        var requiredWithout = _validator.ValidateScript(Draft("function run(ctx) {}", d => d.RequestRequired = true), _ => false);
        Assert.False(requiredWithout.IsValid);
        Assert.Contains(requiredWithout.Diagnostics, d => d.Code == "schema");
    }

    [Fact]
    public void Script_names_need_the_prefix_and_a_safe_shape()
    {
        Assert.Null(_validator.ValidateScriptName("Scripts.Billing.SendReminder"));
        Assert.Null(_validator.ValidateScriptName("Scripts.send-reminder_v2"));
        Assert.NotNull(_validator.ValidateScriptName("SendReminder"));
        Assert.NotNull(_validator.ValidateScriptName("Scripts."));
        Assert.NotNull(_validator.ValidateScriptName("Scripts.1abc"));
        Assert.NotNull(_validator.ValidateScriptName("Scripts.a b"));
        Assert.NotNull(_validator.ValidateScriptName("Scripts.a@node"));
        Assert.NotNull(_validator.ValidateScriptName(new string('a', 300)));
    }

    [Fact]
    public void A_library_reports_the_globals_it_defines()
    {
        var result = _validator.ValidateLibrary(new TickerScriptLibraryInput
        {
            Name = "greeter",
            LibraryVersion = "1.0.0",
            Source = "(function (root) { root.greeter = { hello: (n) => 'hello ' + n }; root.GREETER_VERSION = '1.0.0'; })(globalThis);",
        });

        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(["GREETER_VERSION", "greeter"], result.Globals);
        Assert.StartsWith("sha256:", result.SourceHash);
    }

    [Fact]
    public void A_library_that_throws_or_uses_modules_is_rejected_and_one_without_globals_warns()
    {
        var throwing = _validator.ValidateLibrary(new TickerScriptLibraryInput { Name = "bad", Source = "throw new Error('boom');" });
        Assert.False(throwing.IsValid);
        Assert.Contains(throwing.Diagnostics, d => d.Code == "library" && d.Message.Contains("boom"));

        var module = _validator.ValidateLibrary(new TickerScriptLibraryInput { Name = "esm", Source = "export const x = 1;" });
        Assert.False(module.IsValid);

        var silent = _validator.ValidateLibrary(new TickerScriptLibraryInput { Name = "silent", Source = "(function () { const x = 1; })();" });
        Assert.True(silent.IsValid);
        Assert.Contains(silent.Diagnostics, d => d.Severity == TickerScriptDiagnosticSeverity.Warning);
        Assert.Empty(silent.Globals);
    }
}
