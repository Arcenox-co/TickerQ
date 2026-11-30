using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TickerQ.Utilities.Enums;

namespace TickerQ.Utilities.Scripting;

/// <summary>What the user edits: a script's source and settings. Saved as the draft; published as a version.</summary>
public sealed class TickerScriptDraft
{
    public string Source { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    /// <summary>JSON Schema 2020-12 for the request, or null when the function takes no request.</summary>
    public string RequestSchemaJson { get; set; }
    /// <summary>Whether a request payload must be supplied when the function is scheduled.</summary>
    public bool RequestRequired { get; set; }
    /// <summary>Names of the libraries loaded before the script runs, in order.</summary>
    public List<string> Libraries { get; set; } = new();
    /// <summary>Per-run time limit; null uses the package default.</summary>
    public int? TimeoutSeconds { get; set; }
    /// <summary>Per-run statement limit; null uses the package default.</summary>
    public int? MaxStatements { get; set; }
    /// <summary>Per-run managed allocation limit in bytes; null uses the package default.</summary>
    public long? MemoryLimitBytes { get; set; }
    /// <summary>Per-host concurrency limit for the function; 0 means no limit.</summary>
    public int MaxConcurrency { get; set; }
}

public enum TickerScriptDiagnosticSeverity
{
    Error,
    Warning,
    Info,
}

/// <summary>One finding from validating a script or library, with its position when it has one.</summary>
public sealed class TickerScriptDiagnostic
{
    public TickerScriptDiagnosticSeverity Severity { get; set; }
    /// <summary>A stable code such as <c>syntax</c>, <c>entry-point</c>, <c>forbidden</c>, <c>schema</c>, <c>size</c>, <c>library</c>.</summary>
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    /// <summary>1-based line, when the finding points at the source.</summary>
    public int? Line { get; set; }
    /// <summary>1-based column, when the finding points at the source.</summary>
    public int? Column { get; set; }
}

public sealed class TickerScriptValidationResult
{
    public bool IsValid { get; set; }
    public List<TickerScriptDiagnostic> Diagnostics { get; set; } = new();
    public bool EntryPointFound { get; set; }
    public int SourceBytes { get; set; }
    /// <summary>The request contract's fingerprint for the draft, when it has a valid schema.</summary>
    public string RequestContractFingerprint { get; set; }
    public DateTime ValidatedAtUtc { get; set; }
}

/// <summary>One published version of a script.</summary>
public sealed class TickerScriptVersionInfo
{
    public int VersionNumber { get; set; }
    public string SourceHash { get; set; } = string.Empty;
    public int SourceBytes { get; set; }
    public string RequestContractFingerprint { get; set; }
    public DateTime PublishedAtUtc { get; set; }
    public string PublishedBy { get; set; } = string.Empty;
    /// <summary>Whether the source of this version is still kept and can be restored into the draft.</summary>
    public bool SourceAvailable { get; set; }
}

public sealed class TickerScriptSummary
{
    public Guid Id { get; set; }
    /// <summary>The function name, which starts with the reserved scripts prefix.</summary>
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public bool IsPublished { get; set; }
    public int? PublishedVersion { get; set; }
    /// <summary>True when the draft differs from the published version.</summary>
    public bool HasUnpublishedChanges { get; set; }
    public bool DraftIsValid { get; set; }
    public List<string> Libraries { get; set; } = new();
    public DateTime CreatedAtUtc { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime? PublishedAtUtc { get; set; }
    public string PublishedBy { get; set; }
    /// <summary>The row version, passed back as <c>expectedVersion</c> on every change.</summary>
    public long Version { get; set; }
}

public sealed class TickerScriptDetail
{
    public TickerScriptSummary Summary { get; set; } = new();
    public TickerScriptDraft Draft { get; set; } = new();
    public TickerScriptValidationResult DraftValidation { get; set; }
    /// <summary>The published source and settings, or null while the script was never published.</summary>
    public TickerScriptDraft Published { get; set; }
    public TickerScriptVersionInfo PublishedVersionInfo { get; set; }
    public List<TickerScriptVersionInfo> History { get; set; } = new();
}

public sealed class TickerScriptLibraryInput
{
    public string Name { get; set; } = string.Empty;
    public string LibraryVersion { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
}

public sealed class TickerScriptLibraryValidationResult
{
    public bool IsValid { get; set; }
    public List<TickerScriptDiagnostic> Diagnostics { get; set; } = new();
    /// <summary>Global names the library defines when it loads, such as <c>_</c> or <c>dayjs</c>.</summary>
    public List<string> Globals { get; set; } = new();
    public int SourceBytes { get; set; }
    public string SourceHash { get; set; } = string.Empty;
    public long LoadMilliseconds { get; set; }
}

public sealed class TickerScriptLibrarySummary
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string LibraryVersion { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SourceHash { get; set; } = string.Empty;
    public int SourceBytes { get; set; }
    public List<string> Globals { get; set; } = new();
    public DateTime AddedAtUtc { get; set; }
    public string AddedBy { get; set; } = string.Empty;
    /// <summary>Names of the scripts whose draft or published version uses this library.</summary>
    public List<string> UsedBy { get; set; } = new();
    public long Version { get; set; }
}

public sealed class TickerScriptLibraryDetail
{
    public TickerScriptLibrarySummary Summary { get; set; } = new();
    public string Source { get; set; } = string.Empty;
}

public sealed class TickerScriptTestRunRequest
{
    /// <summary>Run this draft instead of the published version, for example the editor's unsaved text.</summary>
    public TickerScriptDraft Draft { get; set; }
    /// <summary>The request payload, as the manager stores it (UTF-8 JSON, optionally compressed), or null.</summary>
    public byte[] Request { get; set; }
    public int? TimeoutSeconds { get; set; }
}

public sealed class TickerScriptTestRunResult
{
    public Guid ExecutionId { get; set; }
    public TickerStatus Status { get; set; }
    public bool Success { get; set; }
    public string Error { get; set; }
    public long ElapsedMilliseconds { get; set; }
    /// <summary>The value the script passed to <c>ctx.setResult</c>, as JSON, or null.</summary>
    public string ResultJson { get; set; }
}

/// <summary>What the dashboard needs to offer the editor: limits, the host API typings, and a starter template.</summary>
public sealed class TickerScriptCapabilities
{
    public string FunctionNamePrefix { get; set; } = string.Empty;
    public int MaxSourceBytes { get; set; }
    public int MaxLibraryBytes { get; set; }
    public int DefaultTimeoutSeconds { get; set; }
    public int MaxTimeoutSeconds { get; set; }
    public int DefaultMaxStatements { get; set; }
    public long DefaultMemoryLimitBytes { get; set; }
    public List<string> HttpAllowedHosts { get; set; } = new();
    /// <summary>TypeScript declarations for the <c>ctx</c> object, for editor hints.</summary>
    public string Typings { get; set; } = string.Empty;
    /// <summary>A starter script.</summary>
    public string Template { get; set; } = string.Empty;
}

/// <summary>A scripting operation failed in a way the caller can present: <see cref="StatusCode"/> is an HTTP status.</summary>
public sealed class TickerScriptException : Exception
{
    public TickerScriptException(int statusCode, string message) : base(message) => StatusCode = statusCode;

    public int StatusCode { get; }

    public static TickerScriptException NotFound(string what) => new(404, $"{what} was not found.");
    public static TickerScriptException Conflict(string message) => new(409, message);
    public static TickerScriptException Invalid(string message) => new(400, message);
}

/// <summary>
/// Manages dashboard-authored script functions and their libraries. Implemented by the scripting package; the
/// dashboard resolves it optionally and reports the feature as unavailable when it is not registered.
/// </summary>
public interface ITickerScriptService
{
    TickerScriptCapabilities Capabilities { get; }

    Task<IReadOnlyList<TickerScriptSummary>> ListScriptsAsync(CancellationToken cancellationToken = default);

    /// <summary>The script, or null when there is none with that id.</summary>
    Task<TickerScriptDetail> GetScriptAsync(Guid id, CancellationToken cancellationToken = default);

    Task<TickerScriptDetail> CreateScriptAsync(string name, TickerScriptDraft draft, string user, CancellationToken cancellationToken = default);

    Task<TickerScriptDetail> SaveDraftAsync(Guid id, TickerScriptDraft draft, long expectedVersion, string user, CancellationToken cancellationToken = default);

    /// <summary>Validates a draft without saving it.</summary>
    Task<TickerScriptValidationResult> ValidateAsync(TickerScriptDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Validates the draft, then makes it the published version and registers the function on every node.</summary>
    Task<TickerScriptDetail> PublishAsync(Guid id, long expectedVersion, string user, CancellationToken cancellationToken = default);

    /// <summary>Copies a published version's source and settings back into the draft. It is not published until <see cref="PublishAsync"/>.</summary>
    Task<TickerScriptDetail> RestoreVersionAsync(Guid id, int versionNumber, long expectedVersion, string user, CancellationToken cancellationToken = default);

    /// <summary>A disabled script stays registered; running it fails with a clear message instead of executing.</summary>
    Task<TickerScriptDetail> SetEnabledAsync(Guid id, bool enabled, long expectedVersion, string user, CancellationToken cancellationToken = default);

    /// <summary>Removes the script and unregisters its function; false when it was not there.</summary>
    Task<bool> DeleteScriptAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Runs the published version, or the supplied draft, as an ephemeral test on this host.</summary>
    Task<TickerScriptTestRunResult> TestRunAsync(Guid id, TickerScriptTestRunRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TickerScriptLibrarySummary>> ListLibrariesAsync(CancellationToken cancellationToken = default);

    Task<TickerScriptLibraryDetail> GetLibraryAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Parses and loads the library in a clean engine under the configured limits, and reports the globals it defines.</summary>
    Task<TickerScriptLibraryValidationResult> ValidateLibraryAsync(TickerScriptLibraryInput input, CancellationToken cancellationToken = default);

    Task<TickerScriptLibraryDetail> AddLibraryAsync(TickerScriptLibraryInput input, string user, CancellationToken cancellationToken = default);

    /// <summary>Removes a library; throws a 409 <see cref="TickerScriptException"/> while a script still uses it.</summary>
    Task<bool> DeleteLibraryAsync(Guid id, CancellationToken cancellationToken = default);
}
