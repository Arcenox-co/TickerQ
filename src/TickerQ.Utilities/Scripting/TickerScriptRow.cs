using System;

namespace TickerQ.Utilities.Scripting;

/// <summary>The two kinds of rows the script store keeps.</summary>
public static class TickerScriptRowKinds
{
    /// <summary>A dashboard-authored script function: its draft, published version, and history.</summary>
    public const string Script = "script";

    /// <summary>A single-file JavaScript library that scripts can use.</summary>
    public const string Library = "library";
}

/// <summary>
/// One script or library as stored. The row's <see cref="StateJson"/> holds everything about it (sources, schema,
/// limits, versions, audit fields), so a store only needs a key, a kind, a name, timestamps, and a version for
/// optimistic concurrency. One row per name, kind and application namespace; the id is derived from those three,
/// so every node computes the same id and two applications never share a row.
/// </summary>
public sealed class TickerScriptRow
{
    public Guid Id { get; set; }
    public string ApplicationNamespaceKey { get; set; } = string.Empty;
    /// <summary>One of <see cref="TickerScriptRowKinds"/>.</summary>
    public string Kind { get; set; } = TickerScriptRowKinds.Script;
    /// <summary>The function name of a script, or the library name; at most 200 characters.</summary>
    public string Name { get; set; } = string.Empty;
    public string StateJson { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public long Version { get; set; } = 1;

    public TickerScriptRow Copy() => (TickerScriptRow)MemberwiseClone();
}
