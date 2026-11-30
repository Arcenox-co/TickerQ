using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.Model;

/// <summary>A script row's state: what is being edited, what is published, and what was published before.</summary>
internal sealed class ScriptState
{
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public TickerScriptDraft Draft { get; set; } = new();
    public DateTime DraftUpdatedAtUtc { get; set; }
    public string DraftUpdatedBy { get; set; } = string.Empty;
    public TickerScriptValidationResult? DraftValidation { get; set; }
    public ScriptPublishedVersion? Published { get; set; }
    /// <summary>Earlier published versions, newest first. Sources older than the history length are dropped.</summary>
    public List<ScriptPublishedVersion> History { get; set; } = new();
}

/// <summary>One published version: the draft as it was, plus who published it and when.</summary>
internal sealed class ScriptPublishedVersion
{
    public int VersionNumber { get; set; }
    public TickerScriptDraft? Content { get; set; }
    public string SourceHash { get; set; } = string.Empty;
    public int SourceBytes { get; set; }
    public string? RequestContractFingerprint { get; set; }
    public DateTime PublishedAtUtc { get; set; }
    public string PublishedBy { get; set; } = string.Empty;
}

/// <summary>A library row's state.</summary>
internal sealed class LibraryState
{
    public string Name { get; set; } = string.Empty;
    public string LibraryVersion { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string SourceHash { get; set; } = string.Empty;
    public int SourceBytes { get; set; }
    public List<string> Globals { get; set; } = new();
    public DateTime AddedAtUtc { get; set; }
    public string AddedBy { get; set; } = string.Empty;
    public long LoadMilliseconds { get; set; }
}

internal static class ScriptSource
{
    public static string Hash(string source)
        => "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source ?? string.Empty))).ToLowerInvariant();

    public static int Bytes(string source) => Encoding.UTF8.GetByteCount(source ?? string.Empty);

    public static TickerScriptDraft Clone(TickerScriptDraft draft) => new()
    {
        Source = draft.Source ?? string.Empty,
        Description = draft.Description ?? string.Empty,
        RequestSchemaJson = string.IsNullOrWhiteSpace(draft.RequestSchemaJson) ? null : draft.RequestSchemaJson,
        RequestRequired = draft.RequestRequired,
        Libraries = draft.Libraries == null ? new List<string>() : new List<string>(draft.Libraries),
        TimeoutSeconds = draft.TimeoutSeconds,
        MaxStatements = draft.MaxStatements,
        MemoryLimitBytes = draft.MemoryLimitBytes,
        MaxConcurrency = draft.MaxConcurrency,
    };

    /// <summary>Whether two drafts would publish the same function.</summary>
    public static bool SameContent(TickerScriptDraft a, TickerScriptDraft b)
        => string.Equals(a.Source, b.Source, StringComparison.Ordinal)
           && string.Equals(a.Description ?? string.Empty, b.Description ?? string.Empty, StringComparison.Ordinal)
           && string.Equals(a.RequestSchemaJson ?? string.Empty, b.RequestSchemaJson ?? string.Empty, StringComparison.Ordinal)
           && a.RequestRequired == b.RequestRequired
           && (a.Libraries ?? new List<string>()).SequenceEqual(b.Libraries ?? new List<string>(), StringComparer.Ordinal)
           && a.TimeoutSeconds == b.TimeoutSeconds
           && a.MaxStatements == b.MaxStatements
           && a.MemoryLimitBytes == b.MemoryLimitBytes
           && a.MaxConcurrency == b.MaxConcurrency;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ScriptState))]
[JsonSerializable(typeof(LibraryState))]
[JsonSerializable(typeof(JsonElement))]
internal partial class ScriptJsonContext : JsonSerializerContext;
