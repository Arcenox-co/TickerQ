using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;
using TickerQ.Scripting.Model;
using TickerQ.Scripting.Runtime;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.Validation;

/// <summary>Checks a draft or library before it is saved, published, or run, and reports findings with positions.</summary>
internal sealed partial class ScriptValidator(ScriptingOptions options, JintScriptRuntime runtime)
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*(\\.[A-Za-z0-9_-]+)*$")]
    private static partial Regex NamePattern();

    public string? ValidateScriptName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "A script needs a name.";
        if (name.Length > 200)
            return "A script name is at most 200 characters.";
        if (!name.StartsWith(options.FunctionNamePrefix, StringComparison.Ordinal))
            return $"A script name starts with '{options.FunctionNamePrefix}'.";
        var rest = name[options.FunctionNamePrefix.Length..];
        if (rest.Length == 0 || !NamePattern().IsMatch(rest))
            return "After the prefix, use letters, digits, '_', '-' and '.' separators, starting with a letter.";
        return null;
    }

    public string? ValidateLibraryName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "A library needs a name.";
        if (name.Length > 100)
            return "A library name is at most 100 characters.";
        if (!NamePattern().IsMatch(name))
            return "Use letters, digits, '_', '-' and '.' separators, starting with a letter.";
        return null;
    }

    public TickerScriptValidationResult ValidateScript(TickerScriptDraft draft, Func<string, bool> libraryExists)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var result = new TickerScriptValidationResult { ValidatedAtUtc = DateTime.UtcNow };
        var diagnostics = result.Diagnostics;
        var source = draft.Source ?? string.Empty;
        result.SourceBytes = ScriptSource.Bytes(source);

        if (string.IsNullOrWhiteSpace(source))
            Add(diagnostics, "source", "The script is empty.");
        else if (result.SourceBytes > options.MaxSourceBytes)
            Add(diagnostics, "size", $"The script is {result.SourceBytes:N0} bytes; the limit is {options.MaxSourceBytes:N0}.");

        if (!string.IsNullOrWhiteSpace(source))
        {
            Script? ast = null;
            try
            {
                ast = new Parser(new ParserOptions { Tolerant = false }).ParseScript(source, strict: true);
            }
            catch (ParseErrorException ex)
            {
                Add(diagnostics, "syntax", ex.Error?.Description ?? ex.Message, ex.LineNumber, ex.Column);
            }
            catch (Exception ex)
            {
                Add(diagnostics, "syntax", ex.Message);
            }

            if (ast != null)
            {
                result.EntryPointFound = ast.Body.Any(statement =>
                    statement is FunctionDeclaration { Id.Name: ScriptHostApi.EntryPoint });
                if (!result.EntryPointFound)
                    Add(diagnostics, "entry-point", $"Define a top-level function named '{ScriptHostApi.EntryPoint}', for example `async function {ScriptHostApi.EntryPoint}(ctx) {{ ... }}`.");
                Walk(ast, diagnostics);
            }
        }

        foreach (var library in draft.Libraries ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(library))
                Add(diagnostics, "library", "A library name is empty.");
            else if (!libraryExists(library))
                Add(diagnostics, "library", $"Library '{library}' does not exist. Add it on the Libraries tab first.");
        }
        if (draft.Libraries != null && draft.Libraries.Count != draft.Libraries.Distinct(StringComparer.Ordinal).Count())
            Add(diagnostics, "library", "A library is listed more than once.");

        if (!string.IsNullOrWhiteSpace(draft.RequestSchemaJson))
        {
            try
            {
                var contract = ScriptContracts.RequestContract("Scripts.Validation", draft);
                result.RequestContractFingerprint = contract?.Fingerprint;
            }
            catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException)
            {
                Add(diagnostics, "schema", "The request schema is not a usable JSON Schema 2020-12 object: " + ex.Message);
            }
        }
        else if (draft.RequestRequired)
        {
            Add(diagnostics, "schema", "A required request needs a request schema.");
        }

        if (draft.TimeoutSeconds is { } timeout && (timeout < 1 || timeout > options.MaxTimeoutSeconds))
            Add(diagnostics, "limits", $"TimeoutSeconds must be between 1 and {options.MaxTimeoutSeconds}.");
        if (draft.MaxStatements is { } statements && (statements < 1000 || statements > options.MaxMaxStatements))
            Add(diagnostics, "limits", $"MaxStatements must be between 1,000 and {options.MaxMaxStatements:N0}.");
        if (draft.MemoryLimitBytes is { } memory && (memory < 1024 * 1024 || memory > options.MaxMemoryLimitBytes))
            Add(diagnostics, "limits", $"MemoryLimitBytes must be between 1 MB and {options.MaxMemoryLimitBytes:N0}.");
        if (draft.MaxConcurrency < 0 || draft.MaxConcurrency > 10_000)
            Add(diagnostics, "limits", "MaxConcurrency must be between 0 and 10,000.");
        if (draft.Description?.Length > 1000)
            Add(diagnostics, "description", "The description is at most 1,000 characters.");

        result.IsValid = diagnostics.All(d => d.Severity != TickerScriptDiagnosticSeverity.Error);
        return result;
    }

    public TickerScriptLibraryValidationResult ValidateLibrary(TickerScriptLibraryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var result = new TickerScriptLibraryValidationResult();
        var diagnostics = result.Diagnostics;
        var source = input.Source ?? string.Empty;
        result.SourceBytes = ScriptSource.Bytes(source);
        result.SourceHash = ScriptSource.Hash(source);

        if (ValidateLibraryName(input.Name) is { } nameError)
            Add(diagnostics, "name", nameError);
        if (input.LibraryVersion?.Length > 50)
            Add(diagnostics, "name", "The library version is at most 50 characters.");
        if (input.Description?.Length > 1000)
            Add(diagnostics, "description", "The description is at most 1,000 characters.");
        if (string.IsNullOrWhiteSpace(source))
            Add(diagnostics, "source", "The library is empty.");
        else if (result.SourceBytes > options.MaxLibraryBytes)
            Add(diagnostics, "size", $"The library is {result.SourceBytes:N0} bytes; the limit is {options.MaxLibraryBytes:N0}.");

        if (diagnostics.Any(d => d.Severity == TickerScriptDiagnosticSeverity.Error))
        {
            result.IsValid = false;
            return result;
        }

        try
        {
            var ast = new Parser(new ParserOptions { Tolerant = false }).ParseScript(source, strict: false);
            if (ast.Body.Any(s => s is ImportDeclaration or ExportDeclaration))
                Add(diagnostics, "forbidden", "Use a single-file build that defines globals (UMD or IIFE); ES module syntax is not supported.");
        }
        catch (ParseErrorException ex)
        {
            Add(diagnostics, "syntax", ex.Error?.Description ?? ex.Message, ex.LineNumber, ex.Column);
        }

        if (diagnostics.Any(d => d.Severity == TickerScriptDiagnosticSeverity.Error))
        {
            result.IsValid = false;
            return result;
        }

        try
        {
            var (globals, milliseconds) = runtime.ProbeLibrary(source, input.Name);
            result.Globals = globals.ToList();
            result.LoadMilliseconds = milliseconds;
            if (globals.Count == 0)
                Add(diagnostics, "library", "Loading the library defined no global. Scripts can only use a library through the globals it defines.",
                    severity: TickerScriptDiagnosticSeverity.Warning);
        }
        catch (Exception ex)
        {
            Add(diagnostics, "library", "Loading the library failed: " + ex.Message);
        }

        result.IsValid = diagnostics.All(d => d.Severity != TickerScriptDiagnosticSeverity.Error);
        return result;
    }

    private static void Walk(Node node, List<TickerScriptDiagnostic> diagnostics)
    {
        switch (node)
        {
            case CallExpression { Callee: Identifier { Name: "eval" } } call:
                Add(diagnostics, "forbidden", "eval is not available in scripts.", call);
                break;
            case CallExpression { Callee: Identifier { Name: "Function" } } call:
            case NewExpression { Callee: Identifier { Name: "Function" } } call2:
                Add(diagnostics, "forbidden", "Function constructors are not available in scripts.", node);
                break;
            case CallExpression { Callee: Identifier { Name: "require" } } call:
                Add(diagnostics, "forbidden", "require is not available. Add the library on the Libraries tab and use the global it defines.", call);
                break;
            case ImportExpression:
            case ImportDeclaration:
            case ExportDeclaration:
                Add(diagnostics, "forbidden", "Modules are not supported; scripts are classic scripts with a top-level run function.", node);
                break;
            case WithStatement:
                Add(diagnostics, "forbidden", "with statements are not supported.", node);
                break;
            case Identifier { Name: "process" or "module" or "exports" } identifier:
                Add(diagnostics, "environment", $"'{identifier.Name}' is a Node.js global and does not exist here.", identifier,
                    TickerScriptDiagnosticSeverity.Warning);
                break;
        }

        foreach (var child in node.ChildNodes)
            Walk(child, diagnostics);
    }

    private static void Add(List<TickerScriptDiagnostic> diagnostics, string code, string message, Node node,
        TickerScriptDiagnosticSeverity severity = TickerScriptDiagnosticSeverity.Error)
        => Add(diagnostics, code, message, node.Location.Start.Line, node.Location.Start.Column + 1, severity);

    private static void Add(List<TickerScriptDiagnostic> diagnostics, string code, string message, int? line = null,
        int? column = null, TickerScriptDiagnosticSeverity severity = TickerScriptDiagnosticSeverity.Error)
        => diagnostics.Add(new TickerScriptDiagnostic
        {
            Severity = severity, Code = code, Message = message, Line = line is > 0 ? line : null, Column = column is > 0 ? column : null,
        });
}
