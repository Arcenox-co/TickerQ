using System;

namespace TickerQ.EntityFrameworkCore.Entities;

/// <summary>One dashboard-authored script or library. See <c>TickerQ.Utilities.Scripting.TickerScriptRow</c>.</summary>
public sealed class TickerQScriptEntity
{
    public Guid Id { get; set; }
    public string ApplicationNamespaceKey { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string StateJson { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public long Version { get; set; }
}
