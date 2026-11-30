using System.Text.Json;
using Acornima.Ast;
using Jint;
using Microsoft.Extensions.Logging;
using TickerQ.Scripting.Model;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.Runtime;

/// <summary>A library parsed once and shared by every run that uses it.</summary>
internal sealed class CompiledLibrary
{
    public required string Name { get; init; }
    public required string LibraryVersion { get; init; }
    public required string SourceHash { get; init; }
    public required Prepared<Script> Prepared { get; init; }
}

/// <summary>A published script parsed once, with the libraries it loads, ready to run on this node.</summary>
internal sealed class CompiledScript
{
    public required string Name { get; init; }
    public required Guid RowId { get; init; }
    public required bool Enabled { get; init; }
    public required int VersionNumber { get; init; }
    public required TickerScriptDraft Content { get; init; }
    public required string SourceHash { get; init; }
    public Prepared<Script>? Prepared { get; init; }
    public required IReadOnlyList<CompiledLibrary> Libraries { get; init; }
    public TickerRequestContract? RequestContract { get; init; }
    /// <summary>Why this script cannot run on this node, for example a missing library; null when it can.</summary>
    public string? LoadError { get; init; }
}

/// <summary>Every published script and library of the namespace, built from the store rows and swapped as a whole.</summary>
internal sealed class ScriptImage
{
    public required string Stamp { get; init; }
    public required string Hash { get; init; }
    public required DateTime BuiltAtUtc { get; init; }
    public required IReadOnlyDictionary<string, CompiledLibrary> Libraries { get; init; }
    public required IReadOnlyDictionary<string, CompiledScript> Scripts { get; init; }

    public static readonly ScriptImage Empty = new()
    {
        Stamp = "empty",
        Hash = "empty",
        BuiltAtUtc = DateTime.MinValue,
        Libraries = new Dictionary<string, CompiledLibrary>(StringComparer.Ordinal),
        Scripts = new Dictionary<string, CompiledScript>(StringComparer.Ordinal),
    };
}

/// <summary>The image this node currently executes from.</summary>
internal sealed class ScriptImageHolder
{
    private ScriptImage _current = ScriptImage.Empty;

    public ScriptImage Current
    {
        get => Volatile.Read(ref _current);
        set => Volatile.Write(ref _current, value);
    }
}

/// <summary>Turns store rows into a <see cref="ScriptImage"/>. A row that cannot be parsed is logged and left out.</summary>
internal sealed class ScriptImageBuilder(ILogger<ScriptImageBuilder> logger)
{
    public ScriptImage Build(IReadOnlyList<TickerScriptRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var stamp = TickerScriptStoreStamp.Compute(rows.Select(x => (x.Id, x.Version, x.UpdatedAtUtc)));
        var libraries = new Dictionary<string, CompiledLibrary>(StringComparer.Ordinal);
        var scripts = new Dictionary<string, CompiledScript>(StringComparer.Ordinal);
        var hashParts = new List<string>();

        foreach (var row in rows.Where(x => x.Kind == TickerScriptRowKinds.Library))
        {
            LibraryState? state;
            try
            {
                state = JsonSerializer.Deserialize(row.StateJson, ScriptJsonContext.Default.LibraryState);
            }
            catch (JsonException ex)
            {
                logger.LogError(ex, "Script library row {Id} has unreadable state and was skipped.", row.Id);
                continue;
            }
            if (state == null) continue;
            try
            {
                libraries[row.Name] = new CompiledLibrary
                {
                    Name = row.Name,
                    LibraryVersion = state.LibraryVersion,
                    SourceHash = state.SourceHash,
                    Prepared = Engine.PrepareScript(state.Source, source: "lib:" + row.Name, strict: false),
                };
                hashParts.Add("lib:" + row.Name + ":" + state.SourceHash);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Script library {Name} does not parse and was skipped.", row.Name);
            }
        }

        foreach (var row in rows.Where(x => x.Kind == TickerScriptRowKinds.Script))
        {
            ScriptState? state;
            try
            {
                state = JsonSerializer.Deserialize(row.StateJson, ScriptJsonContext.Default.ScriptState);
            }
            catch (JsonException ex)
            {
                logger.LogError(ex, "Script row {Id} has unreadable state and was skipped.", row.Id);
                continue;
            }
            if (state?.Published?.Content == null) continue;

            var compiled = Compile(row.Name, row.Id, state.Enabled, state.Published, libraries);
            scripts[row.Name] = compiled;
            hashParts.Add("script:" + row.Name + ":" + compiled.SourceHash + ":" + compiled.VersionNumber + ":" + (compiled.Enabled ? "1" : "0")
                          + ":" + (compiled.RequestContract?.Fingerprint ?? "-") + ":" + compiled.Content.MaxConcurrency);
        }

        hashParts.Sort(StringComparer.Ordinal);
        return new ScriptImage
        {
            Stamp = stamp,
            Hash = ScriptSource.Hash(string.Join("\n", hashParts)),
            BuiltAtUtc = DateTime.UtcNow,
            Libraries = libraries,
            Scripts = scripts,
        };
    }

    /// <summary>Compiles one version against the given libraries; used for the image and for draft test runs.</summary>
    public CompiledScript Compile(string name, Guid rowId, bool enabled, ScriptPublishedVersion version,
        IReadOnlyDictionary<string, CompiledLibrary> libraries)
    {
        var content = version.Content ?? new TickerScriptDraft();
        var resolved = new List<CompiledLibrary>();
        string? loadError = null;
        foreach (var libraryName in content.Libraries ?? new List<string>())
        {
            if (libraries.TryGetValue(libraryName, out var library))
                resolved.Add(library);
            else
                loadError ??= $"Library '{libraryName}' is not available on this node.";
        }

        Prepared<Script>? prepared = null;
        TickerRequestContract? contract = null;
        try
        {
            prepared = Engine.PrepareScript(content.Source, source: name, strict: true);
            contract = ScriptContracts.RequestContract(name, content);
        }
        catch (Exception ex)
        {
            loadError ??= "The published source does not load: " + ex.Message;
            logger.LogError(ex, "Script {Name} version {Version} does not load.", name, version.VersionNumber);
        }

        return new CompiledScript
        {
            Name = name,
            RowId = rowId,
            Enabled = enabled,
            VersionNumber = version.VersionNumber,
            Content = content,
            SourceHash = version.SourceHash,
            Prepared = prepared,
            Libraries = resolved,
            RequestContract = contract,
            LoadError = loadError,
        };
    }
}

internal static class ScriptContracts
{
    /// <summary>The request contract a script declares: schema-only, since the payload is read as JSON.</summary>
    public static TickerRequestContract? RequestContract(string functionName, TickerScriptDraft content)
    {
        if (string.IsNullOrWhiteSpace(content.RequestSchemaJson))
            return null;
        return new TickerRequestContract(functionName + ".Request", required: content.RequestRequired,
            schemaJson: content.RequestSchemaJson);
    }
}
