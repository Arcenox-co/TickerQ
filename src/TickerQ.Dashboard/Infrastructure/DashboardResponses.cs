using System;
using TickerQ.Utilities.Enums;

namespace TickerQ.Dashboard.Infrastructure;

internal class AuthInfoResponse
{
    public bool Authenticated { get; set; }
    public string? Username { get; set; }
    public string? UserId { get; set; }
    public string Mode { get; set; }
    public bool Enabled { get; set; }

    /// <summary>
    /// Names of every registered auth scheme in priority order — lets the SPA
    /// pick the right UX (e.g. show a login form when "jwt" or "cookie" is
    /// present, hide it entirely for "host"-only setups).
    /// </summary>
    public string[] Schemes { get; set; } = System.Array.Empty<string>();

    /// <summary>True when the dashboard issues credentials via /api/auth/login.</summary>
    public bool LoginAvailable { get; set; }

    /// <summary>
    /// Host-app login page (Host mode only). The SPA does a full-page
    /// redirect here with <c>?returnUrl=…</c> when a session expires.
    /// </summary>
    public string LoginRedirect { get; set; }

    /// <summary>Host-app logout endpoint (Host mode only). Sign out navigates here.</summary>
    public string LogoutRedirect { get; set; }
}

internal class AuthValidateResponse
{
    public bool Authenticated { get; set; }
    public string Username { get; set; }
    public string Message { get; set; }
}

internal class DashboardOptionsResponse
{
    public int MaxConcurrency { get; set; }
    public string CurrentMachine { get; set; }
    public string LastHostExceptionMessage { get; set; }
    public string SchedulerTimeZone { get; set; }

    /// <summary>Lower bound on the calculated scheduler wait, not a fixed polling cadence.</summary>
    public TimeSpan MinPollingInterval { get; set; }

    /// <summary>Interval of the fallback due-work checker.</summary>
    public TimeSpan FallbackIntervalChecker { get; set; }

    /// <summary>Global per-attempt execution timeout applied to tickers with no own timeout. Null → no timeout.</summary>
    public TimeSpan? DefaultExecutionTimeout { get; set; }

    /// <summary>True when the stale-job watchdog recovers jobs abandoned by a dead node.</summary>
    public bool StaleJobRecoveryEnabled { get; set; }

    /// <summary>True when additional scheduler decision and recovery logs are enabled.</summary>
    public bool DetailedLoggingEnabled { get; set; }

    /// <summary>Historical-record retention state exposed to the dashboard.</summary>
    public RetentionConfigResponse Retention { get; set; }
    public ExecutionLogConfigResponse ExecutionLogs { get; set; }
}

internal class ExecutionLogConfigResponse
{
    public bool Enabled { get; set; }
    public bool PersistToDatabase { get; set; }
    public string MinimumLevel { get; set; }
    public int MaxLinesPerExecution { get; set; }
    public int MaxBytesPerExecution { get; set; }
    public int MaxStoredExecutions { get; set; }
    public TimeSpan Retention { get; set; }
    public TimeSpan MemoryRetention { get; set; }
    public TimeSpan FlushInterval { get; set; }
}

internal sealed class ExecutionLogHealthResponse
{
    public bool? WritesAvailable { get; set; }
    public int PendingWrites { get; set; }
    public long DroppedUnflushedExecutions { get; set; }
    public long WriteFailures { get; set; }
    public DateTimeOffset? LastSuccessfulFlushUtc { get; set; }
    public DateTimeOffset? LastFailureUtc { get; set; }
}

internal sealed class RuntimeDiagnosticsResponse
{
    public string Node { get; set; }
    public DateTimeOffset? LastSuccessfulFallbackScanUtc { get; set; }
    public DateTimeOffset? LastFallbackFailureUtc { get; set; }
    public long FallbackScanFailures { get; set; }
    public ExecutionLogHealthResponse ExecutionLogs { get; set; }
}

internal class RetentionConfigResponse
{
    public bool Enabled { get; set; }
    public TimeSpan? DeleteSucceededAfter { get; set; }
    public TimeSpan? DeleteFailedAfter { get; set; }
    public TimeSpan? DeleteCancelledAfter { get; set; }
    public TimeSpan? DeleteSkippedAfter { get; set; }
    public TimeSpan SweepInterval { get; set; }
    public int BatchSize { get; set; }
    public int MaxBatchesPerSweep { get; set; }
    public int MaxNodesPerChain { get; set; }
}

internal class ActionResponse
{
    public bool Success { get; set; }
    public string Message { get; set; }
}

internal class ActionResponseWithId
{
    public bool Success { get; set; }
    public string Message { get; set; }
    public Guid? TickerId { get; set; }
}

internal class TickerRequestResponse
{
    public string Result { get; set; }
    public int MatchType { get; set; }
}

internal class TickerFunctionResponse
{
    public string FunctionName { get; set; }
    public string FunctionRequestNamespace { get; set; }
    public string FunctionRequestType { get; set; }
    public int Priority { get; set; }
}

internal class NextTickerResponse
{
    public DateTime? NextOccurrence { get; set; }
}

internal class HostStatusResponse
{
    public bool IsRunning { get; set; }
}

/// <summary>
/// Minimal, safe projection of the shared license state for the Dashboard. Deliberately excludes the raw
/// certificate, envelope, payload, signature, public key, file path, and any internal exception detail.
/// </summary>
internal sealed class LicenseResponse
{
    public string Status { get; set; }
    public bool ExecutionAllowed { get; set; }
    public string Message { get; set; }
    public string ActionLabel { get; set; }
    public string ActionUrl { get; set; }
    public Guid? WorkspaceId { get; set; }
    public string WorkspaceName { get; set; }
    public string Plan { get; set; }
    public string Kind { get; set; }
    public bool IsEvaluation { get; set; }
    public Guid? LicenseId { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public int? DaysRemaining { get; set; }
    public int? SchemaVersion { get; set; }
    public string Algorithm { get; set; }
    public string KeyId { get; set; }
    public string AnchoredMinorLine { get; set; }
}

internal class TupleResponse<T1, T2>
{
    public T1 Item1 { get; set; }
    public T2 Item2 { get; set; }
}

internal class FrontendConfigResponse
{
    public bool IntegrationsEnabled { get; set; }

    /// <summary>True when the TickerQ.Scripting package is registered on this host.</summary>
    public bool ScriptsEnabled { get; set; }
    public string BasePath { get; set; }
    public string BackendDomain { get; set; }

    /// <summary>The configured application namespace, or null for legacy queue-only mode.</summary>
    public string ApplicationNamespace { get; set; }

    /// <summary>Dashboard package version (assembly informational version, without commit hash).</summary>
    public string Version { get; set; }

    /// <summary>Customer-branded title shown in the shell + browser tab.</summary>
    public string Title { get; set; }

    /// <summary>Human-facing deployment environment label shown in the dashboard UI.</summary>
    public string EnvironmentName { get; set; } = string.Empty;

    /// <summary>Optional customer logo URL.</summary>
    public string LogoUrl { get; set; }

    /// <summary>When true the SPA hides all mutation UI (server also rejects writes with 403).</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Default rendering time zone id (IANA on Linux/macOS). Null → browser zone.</summary>
    public string Timezone { get; set; }

    public RealtimeConfigResponse Realtime { get; set; }

    public AssistantConfigResponse Assistant { get; set; }

    public AuthInfoResponse Auth { get; set; }
}

internal class RealtimeConfigResponse
{
    public bool Enabled { get; set; }

    /// <summary>Hub route relative to the dashboard base path, e.g. "tickerq-notification-hub".</summary>
    public string HubPath { get; set; }
}

internal class AssistantConfigResponse
{
    /// <summary>True only when the operator configured a chat client. Gates the whole chat UI.</summary>
    public bool Enabled { get; set; }

    /// <summary>Cosmetic model label for the chat panel header.</summary>
    public string Model { get; set; }

    /// <summary>
    /// True when an IAssistantHistoryStore is registered — the SPA shows the
    /// per-user conversation list and loads history from the server instead
    /// of the browser's localStorage.
    /// </summary>
    public bool History { get; set; }

    /// <summary>True when a durable structured investigation store is available.</summary>
    public bool Investigations { get; set; }

    /// <summary>True when terminal failures are investigated by the opt-in background service.</summary>
    public bool AutomaticInvestigations { get; set; }

    /// <summary>True when the host configured bounded source-context resolution.</summary>
    public bool SourceContext { get; set; }

    /// <summary>Provider name reported by the chat client, for example "openai" or "ollama". Empty when unknown.</summary>
    public string Provider { get; set; }

    /// <summary>Host and port of the model endpoint. Never includes a path, query string, or credentials.</summary>
    public string Endpoint { get; set; }

    /// <summary>"local" when the model endpoint is on this machine, "remote" when it is not, "unknown" otherwise.</summary>
    public string Location { get; set; }

    /// <summary>True when a chat client is configured but could not be created.</summary>
    public bool ConnectionFailed { get; set; }
}
