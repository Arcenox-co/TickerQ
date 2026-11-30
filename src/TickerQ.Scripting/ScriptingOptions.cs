namespace TickerQ.Scripting;

/// <summary>How dashboard scripts are limited, synchronized and what they may reach. Set through <c>AddScripting</c>.</summary>
public sealed class ScriptingOptions
{
    /// <summary>Every script function name starts with this; no code-registered function may use it.</summary>
    public string FunctionNamePrefix { get; set; } = "Scripts.";

    /// <summary>Largest script source accepted, in UTF-8 bytes.</summary>
    public int MaxSourceBytes { get; set; } = 64 * 1024;

    /// <summary>Largest library source accepted, in UTF-8 bytes.</summary>
    public int MaxLibraryBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>Time limit for one run when the script sets none. A job's own <c>TimeoutSeconds</c> still applies.</summary>
    public int DefaultTimeoutSeconds { get; set; } = 30;

    /// <summary>The largest per-script time limit a script may ask for.</summary>
    public int MaxTimeoutSeconds { get; set; } = 300;

    /// <summary>Statement limit for one run when the script sets none.</summary>
    public int DefaultMaxStatements { get; set; } = 1_000_000;

    /// <summary>The largest statement limit a script may ask for.</summary>
    public int MaxMaxStatements { get; set; } = 50_000_000;

    /// <summary>Managed allocation limit for one run when the script sets none, in bytes.</summary>
    public long DefaultMemoryLimitBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>The largest allocation limit a script may ask for, in bytes.</summary>
    public long MaxMemoryLimitBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>Call depth limit for every run.</summary>
    public int MaxRecursionDepth { get; set; } = 256;

    /// <summary>How often each node checks the store for changed scripts and rebuilds its image.</summary>
    public TimeSpan SyncInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Hosts that <c>ctx.http.fetch</c> may call, such as <c>api.example.com</c>; a host also admits its subdomains.
    /// Empty leaves <c>ctx.http</c> undefined.
    /// </summary>
    public List<string> HttpAllowedHosts { get; set; } = new();

    /// <summary>Time limit for one <c>ctx.http.fetch</c> call.</summary>
    public TimeSpan HttpTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Largest response body <c>ctx.http.fetch</c> returns, in bytes.</summary>
    public int MaxHttpResponseBytes { get; set; } = 1024 * 1024;

    /// <summary>How many previous published versions keep their source for restore.</summary>
    public int VersionHistoryLength { get; set; } = 10;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(FunctionNamePrefix) || FunctionNamePrefix.Contains('@') || FunctionNamePrefix.Length > 40
            || !FunctionNamePrefix.EndsWith('.'))
            throw new ArgumentException("FunctionNamePrefix must be a short name ending with '.', for example 'Scripts.'.");
        if (MaxSourceBytes is < 1024 or > 16 * 1024 * 1024)
            throw new ArgumentException("MaxSourceBytes must be between 1 KB and 16 MB.");
        if (MaxLibraryBytes is < 1024 or > 64 * 1024 * 1024)
            throw new ArgumentException("MaxLibraryBytes must be between 1 KB and 64 MB.");
        if (DefaultTimeoutSeconds < 1 || MaxTimeoutSeconds < DefaultTimeoutSeconds || MaxTimeoutSeconds > 3600)
            throw new ArgumentException("Timeouts must satisfy 1 <= DefaultTimeoutSeconds <= MaxTimeoutSeconds <= 3600.");
        if (DefaultMaxStatements < 1000 || MaxMaxStatements < DefaultMaxStatements)
            throw new ArgumentException("Statement limits must satisfy 1000 <= DefaultMaxStatements <= MaxMaxStatements.");
        if (DefaultMemoryLimitBytes < 1024 * 1024 || MaxMemoryLimitBytes < DefaultMemoryLimitBytes)
            throw new ArgumentException("Memory limits must satisfy 1 MB <= DefaultMemoryLimitBytes <= MaxMemoryLimitBytes.");
        if (MaxRecursionDepth is < 16 or > 10_000)
            throw new ArgumentException("MaxRecursionDepth must be between 16 and 10,000.");
        if (SyncInterval < TimeSpan.FromSeconds(1) || SyncInterval > TimeSpan.FromMinutes(5))
            throw new ArgumentException("SyncInterval must be between 1 second and 5 minutes.");
        if (HttpAllowedHosts == null || HttpAllowedHosts.Any(h => string.IsNullOrWhiteSpace(h) || h.Contains('/') || h.Contains(':')))
            throw new ArgumentException("HttpAllowedHosts must contain host names only, such as 'api.example.com'.");
        if (HttpTimeout < TimeSpan.FromSeconds(1) || HttpTimeout > TimeSpan.FromMinutes(5))
            throw new ArgumentException("HttpTimeout must be between 1 second and 5 minutes.");
        if (MaxHttpResponseBytes is < 1024 or > 64 * 1024 * 1024)
            throw new ArgumentException("MaxHttpResponseBytes must be between 1 KB and 64 MB.");
        if (VersionHistoryLength is < 1 or > 100)
            throw new ArgumentException("VersionHistoryLength must be between 1 and 100.");
    }
}
