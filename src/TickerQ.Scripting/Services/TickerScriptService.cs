using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TickerQ.Scripting.Model;
using TickerQ.Scripting.Runtime;
using TickerQ.Scripting.Validation;
using TickerQ.Utilities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.Services;

internal static class ScriptIds
{
    public static Guid Script(string partitionStorageKey, string name) => Create("script", partitionStorageKey, name);
    public static Guid Library(string partitionStorageKey, string name) => Create("library", partitionStorageKey, name);

    private static Guid Create(params string[] parts)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("tickerq-script|" + string.Join('|', parts)));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}

/// <summary>The dashboard-facing service: stores scripts and libraries, validates, publishes, and runs tests.</summary>
internal sealed class TickerScriptService(
    ITickerScriptStore store,
    ScriptImageLoader loader,
    ScriptImageHolder holder,
    ScriptImageBuilder builder,
    ScriptValidator validator,
    JintScriptRuntime runtime,
    ScriptingOptions options,
    TickerExecutionContext executionContext,
    ITickerExecutionTaskHandler executionHandler,
    ITickerFunctionConcurrencyGate concurrencyGate,
    ITickerClock clock,
    ITickerQNotificationHubSender hub,
    ILogger<TickerScriptService> logger) : ITickerScriptService
{
    private string Partition => executionContext.RuntimePartition.StorageKey;

    public TickerScriptCapabilities Capabilities { get; } = new()
    {
        FunctionNamePrefix = options.FunctionNamePrefix,
        MaxSourceBytes = options.MaxSourceBytes,
        MaxLibraryBytes = options.MaxLibraryBytes,
        DefaultTimeoutSeconds = options.DefaultTimeoutSeconds,
        MaxTimeoutSeconds = options.MaxTimeoutSeconds,
        DefaultMaxStatements = options.DefaultMaxStatements,
        DefaultMemoryLimitBytes = options.DefaultMemoryLimitBytes,
        HttpAllowedHosts = new List<string>(options.HttpAllowedHosts),
        Typings = ScriptHostApi.Typings,
        Template = ScriptHostApi.Template,
    };

    // ---- scripts

    public async Task<IReadOnlyList<TickerScriptSummary>> ListScriptsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await store.ListScriptRowsAsync(cancellationToken).ConfigureAwait(false);
        var summaries = new List<TickerScriptSummary>();
        foreach (var row in rows.Where(x => x.Kind == TickerScriptRowKinds.Script))
        {
            var state = TryReadScript(row);
            if (state != null)
                summaries.Add(ToSummary(row, state));
        }
        return summaries;
    }

    public async Task<TickerScriptDetail> GetScriptAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await store.GetScriptRowAsync(id, cancellationToken).ConfigureAwait(false);
        if (row == null || row.Kind != TickerScriptRowKinds.Script)
            return null!;
        return ToDetail(row, ReadScript(row));
    }

    public async Task<TickerScriptDetail> CreateScriptAsync(string name, TickerScriptDraft draft, string user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        name = (name ?? string.Empty).Trim();
        if (validator.ValidateScriptName(name) is { } nameError)
            throw TickerScriptException.Invalid(nameError);
        if (TickerFunctionProvider.TickerFunctions.ContainsKey(name) && !holder.Current.Scripts.ContainsKey(name))
            throw TickerScriptException.Conflict($"A function named '{name}' is already registered in code.");

        var id = ScriptIds.Script(Partition, name);
        var now = clock.UtcNow;
        var content = ScriptSource.Clone(draft);
        if (string.IsNullOrWhiteSpace(content.Source))
            content.Source = ScriptHostApi.Template;
        var libraries = await LibraryNamesAsync(cancellationToken).ConfigureAwait(false);
        var state = new ScriptState
        {
            Name = name,
            Enabled = true,
            CreatedBy = User(user),
            CreatedAtUtc = now,
            Draft = content,
            DraftUpdatedAtUtc = now,
            DraftUpdatedBy = User(user),
            DraftValidation = validator.ValidateScript(content, libraries.Contains),
        };

        TickerScriptRow created;
        try
        {
            created = await store.CreateScriptRowAsync(new TickerScriptRow
            {
                Id = id, Kind = TickerScriptRowKinds.Script, Name = name, StateJson = Write(state), CreatedAtUtc = now,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            throw TickerScriptException.Conflict($"A script named '{name}' already exists.");
        }

        await hub.ScriptsChangedAsync().ConfigureAwait(false);
        return ToDetail(created, state);
    }

    public async Task<TickerScriptDetail> SaveDraftAsync(Guid id, TickerScriptDraft draft, long expectedVersion, string user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var (row, state) = await RequireScriptAsync(id, cancellationToken).ConfigureAwait(false);
        var libraries = await LibraryNamesAsync(cancellationToken).ConfigureAwait(false);
        state.Draft = ScriptSource.Clone(draft);
        state.DraftUpdatedAtUtc = clock.UtcNow;
        state.DraftUpdatedBy = User(user);
        state.DraftValidation = validator.ValidateScript(state.Draft, libraries.Contains);
        var saved = await SaveAsync(row, state, expectedVersion, cancellationToken).ConfigureAwait(false);
        await hub.ScriptsChangedAsync().ConfigureAwait(false);
        return ToDetail(saved, state);
    }

    public async Task<TickerScriptValidationResult> ValidateAsync(TickerScriptDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var libraries = await LibraryNamesAsync(cancellationToken).ConfigureAwait(false);
        return validator.ValidateScript(ScriptSource.Clone(draft), libraries.Contains);
    }

    public async Task<TickerScriptDetail> PublishAsync(Guid id, long expectedVersion, string user, CancellationToken cancellationToken = default)
    {
        var (row, state) = await RequireScriptAsync(id, cancellationToken).ConfigureAwait(false);
        var libraries = await LibraryNamesAsync(cancellationToken).ConfigureAwait(false);
        var validation = validator.ValidateScript(state.Draft, libraries.Contains);
        state.DraftValidation = validation;
        if (!validation.IsValid)
        {
            await SaveAsync(row, state, expectedVersion, cancellationToken).ConfigureAwait(false);
            var errors = validation.Diagnostics.Where(d => d.Severity == TickerScriptDiagnosticSeverity.Error).Select(Describe).ToArray();
            throw TickerScriptException.Invalid("The draft cannot be published: " + string.Join(" ", errors));
        }

        var now = clock.UtcNow;
        var version = new ScriptPublishedVersion
        {
            VersionNumber = (state.Published?.VersionNumber ?? 0) + 1,
            Content = ScriptSource.Clone(state.Draft),
            SourceHash = ScriptSource.Hash(state.Draft.Source),
            SourceBytes = ScriptSource.Bytes(state.Draft.Source),
            RequestContractFingerprint = validation.RequestContractFingerprint,
            PublishedAtUtc = now,
            PublishedBy = User(user),
        };
        if (state.Published != null)
            state.History.Insert(0, state.Published);
        for (var i = 0; i < state.History.Count; i++)
        {
            if (i >= options.VersionHistoryLength - 1)
                state.History[i].Content = null;
        }
        state.Published = version;

        var saved = await SaveAsync(row, state, expectedVersion, cancellationToken).ConfigureAwait(false);
        await loader.ReloadAsync(cancellationToken).ConfigureAwait(false);
        await hub.ScriptsChangedAsync().ConfigureAwait(false);
        logger.LogInformation("Script {Name} version {Version} published by {User}.", state.Name, version.VersionNumber, version.PublishedBy);
        return ToDetail(saved, state);
    }

    public async Task<TickerScriptDetail> RestoreVersionAsync(Guid id, int versionNumber, long expectedVersion, string user,
        CancellationToken cancellationToken = default)
    {
        var (row, state) = await RequireScriptAsync(id, cancellationToken).ConfigureAwait(false);
        var version = state.Published?.VersionNumber == versionNumber
            ? state.Published
            : state.History.FirstOrDefault(v => v.VersionNumber == versionNumber);
        if (version == null)
            throw TickerScriptException.NotFound($"Version {versionNumber}");
        if (version.Content == null)
            throw TickerScriptException.Invalid($"Version {versionNumber} is older than the kept history; its source is gone.");

        var libraries = await LibraryNamesAsync(cancellationToken).ConfigureAwait(false);
        state.Draft = ScriptSource.Clone(version.Content);
        state.DraftUpdatedAtUtc = clock.UtcNow;
        state.DraftUpdatedBy = User(user);
        state.DraftValidation = validator.ValidateScript(state.Draft, libraries.Contains);
        var saved = await SaveAsync(row, state, expectedVersion, cancellationToken).ConfigureAwait(false);
        await hub.ScriptsChangedAsync().ConfigureAwait(false);
        return ToDetail(saved, state);
    }

    public async Task<TickerScriptDetail> SetEnabledAsync(Guid id, bool enabled, long expectedVersion, string user,
        CancellationToken cancellationToken = default)
    {
        var (row, state) = await RequireScriptAsync(id, cancellationToken).ConfigureAwait(false);
        state.Enabled = enabled;
        var saved = await SaveAsync(row, state, expectedVersion, cancellationToken).ConfigureAwait(false);
        await loader.ReloadAsync(cancellationToken).ConfigureAwait(false);
        await hub.ScriptsChangedAsync().ConfigureAwait(false);
        logger.LogInformation("Script {Name} {State} by {User}.", state.Name, enabled ? "enabled" : "disabled", User(user));
        return ToDetail(saved, state);
    }

    public async Task<bool> DeleteScriptAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await store.GetScriptRowAsync(id, cancellationToken).ConfigureAwait(false);
        if (row == null || row.Kind != TickerScriptRowKinds.Script)
            return false;
        var deleted = await store.DeleteScriptRowAsync(id, cancellationToken).ConfigureAwait(false);
        if (!deleted)
            return false;
        await loader.ReloadAsync(cancellationToken).ConfigureAwait(false);
        await hub.ScriptsChangedAsync().ConfigureAwait(false);
        logger.LogInformation("Script {Name} deleted.", row.Name);
        return true;
    }

    public async Task<TickerScriptTestRunResult> TestRunAsync(Guid id, TickerScriptTestRunRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (row, state) = await RequireScriptAsync(id, cancellationToken).ConfigureAwait(false);
        var image = holder.Current;

        CompiledScript compiled;
        if (request.Draft != null)
        {
            var libraries = await LibraryNamesAsync(cancellationToken).ConfigureAwait(false);
            var content = ScriptSource.Clone(request.Draft);
            var validation = validator.ValidateScript(content, libraries.Contains);
            if (!validation.IsValid)
            {
                var errors = validation.Diagnostics.Where(d => d.Severity == TickerScriptDiagnosticSeverity.Error).Select(Describe).ToArray();
                throw TickerScriptException.Invalid("The draft cannot run: " + string.Join(" ", errors));
            }
            compiled = builder.Compile(state.Name, row.Id, enabled: true, new ScriptPublishedVersion
            {
                VersionNumber = 0,
                Content = content,
                SourceHash = ScriptSource.Hash(content.Source),
                SourceBytes = ScriptSource.Bytes(content.Source),
                RequestContractFingerprint = validation.RequestContractFingerprint,
            }, image.Libraries);
        }
        else if (image.Scripts.TryGetValue(state.Name, out var current))
        {
            compiled = current;
        }
        else if (state.Published != null)
        {
            compiled = builder.Compile(state.Name, row.Id, state.Enabled, state.Published, image.Libraries);
        }
        else
        {
            throw TickerScriptException.Invalid("The script was never published. Run the draft instead, or publish it first.");
        }

        if (compiled.LoadError != null)
            throw TickerScriptException.Invalid(compiled.LoadError);

        if (request.Request is { Length: > 0 } && compiled.RequestContract == null)
            throw TickerScriptException.Invalid("The script declares no request schema, so it takes no request payload.");
        if (request.Request is null or { Length: 0 } && compiled.RequestContract is { Required: true })
            throw TickerScriptException.Invalid("The script requires a request payload.");

        var timeoutSeconds = Math.Clamp(request.TimeoutSeconds ?? compiled.Content.TimeoutSeconds ?? options.DefaultTimeoutSeconds, 1, options.MaxTimeoutSeconds);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var executionId = Guid.NewGuid();
        var now = clock.UtcNow;
        var context = new InternalFunctionContext
        {
            TickerId = executionId,
            ChainRootId = executionId,
            RuntimePartitionKey = Partition,
            FunctionName = compiled.Name,
            Type = TickerType.TimeTicker,
            Status = TickerStatus.InProgress,
            ExecutionTime = now,
            TimeoutSeconds = timeoutSeconds,
            CachedDelegate = (token, services, functionContext) => runtime.RunAsync(compiled, functionContext, services, token),
            CachedPriority = TickerTaskPriority.Normal,
            CachedMaxConcurrency = Math.Max(0, compiled.Content.MaxConcurrency),
            // The executor's drift check compares these with the registered descriptor. A draft, or a script that is
            // not registered on this node, has none, so both stay null and the check is skipped.
            RequestContractVersion = request.Draft == null && image.Scripts.ContainsKey(compiled.Name)
                ? TickerRequestContractConstants.InitialContractVersion
                : null,
            RequestContractFingerprint = request.Draft == null && image.Scripts.ContainsKey(compiled.Name)
                ? compiled.RequestContract?.Fingerprint
                : null,
            RequestPayload = request.Request,
            IsTestRun = true,
        };

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        IDisposable? permit = null;
        try
        {
            if (context.CachedMaxConcurrency > 0)
                permit = await concurrencyGate.AcquireAsync(compiled.Name, context.CachedMaxConcurrency, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new TickerScriptTestRunResult
            {
                ExecutionId = executionId, Status = TickerStatus.Cancelled, Success = false,
                Error = $"The test run could not acquire function capacity within {timeoutSeconds} seconds.",
                ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
            };
        }

        using (permit)
        {
            var result = await executionHandler.ExecuteWorkerTaskAsync(context, isDue: false, timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            string? resultJson = null;
            if (result.ResultEnvelope != null)
            {
                var payload = result.ResultEnvelope.ToPayloadArray();
                resultJson = payload == null ? null : Encoding.UTF8.GetString(payload);
            }
            return new TickerScriptTestRunResult
            {
                ExecutionId = executionId,
                Status = result.Status,
                Success = result.Success,
                Error = result.Error,
                ElapsedMilliseconds = stopwatch.ElapsedMilliseconds,
                ResultJson = resultJson,
            };
        }
    }

    // ---- libraries

    public async Task<IReadOnlyList<TickerScriptLibrarySummary>> ListLibrariesAsync(CancellationToken cancellationToken = default)
    {
        var rows = await store.ListScriptRowsAsync(cancellationToken).ConfigureAwait(false);
        var usage = LibraryUsage(rows);
        var summaries = new List<TickerScriptLibrarySummary>();
        foreach (var row in rows.Where(x => x.Kind == TickerScriptRowKinds.Library))
        {
            var state = TryReadLibrary(row);
            if (state != null)
                summaries.Add(ToSummary(row, state, usage));
        }
        return summaries;
    }

    public async Task<TickerScriptLibraryDetail> GetLibraryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await store.GetScriptRowAsync(id, cancellationToken).ConfigureAwait(false);
        if (row == null || row.Kind != TickerScriptRowKinds.Library)
            return null!;
        var rows = await store.ListScriptRowsAsync(cancellationToken).ConfigureAwait(false);
        var state = ReadLibrary(row);
        return new TickerScriptLibraryDetail { Summary = ToSummary(row, state, LibraryUsage(rows)), Source = state.Source };
    }

    public Task<TickerScriptLibraryValidationResult> ValidateLibraryAsync(TickerScriptLibraryInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Task.FromResult(validator.ValidateLibrary(input));
    }

    public async Task<TickerScriptLibraryDetail> AddLibraryAsync(TickerScriptLibraryInput input, string user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var name = (input.Name ?? string.Empty).Trim();
        input.Name = name;
        var validation = validator.ValidateLibrary(input);
        if (!validation.IsValid)
        {
            var errors = validation.Diagnostics.Where(d => d.Severity == TickerScriptDiagnosticSeverity.Error).Select(Describe).ToArray();
            throw TickerScriptException.Invalid("The library cannot be added: " + string.Join(" ", errors));
        }

        var now = clock.UtcNow;
        var state = new LibraryState
        {
            Name = name,
            LibraryVersion = (input.LibraryVersion ?? string.Empty).Trim(),
            Description = input.Description ?? string.Empty,
            Source = input.Source,
            SourceHash = validation.SourceHash,
            SourceBytes = validation.SourceBytes,
            Globals = validation.Globals,
            AddedAtUtc = now,
            AddedBy = User(user),
            LoadMilliseconds = validation.LoadMilliseconds,
        };

        TickerScriptRow created;
        try
        {
            created = await store.CreateScriptRowAsync(new TickerScriptRow
            {
                Id = ScriptIds.Library(Partition, name), Kind = TickerScriptRowKinds.Library, Name = name,
                StateJson = JsonSerializer.Serialize(state, ScriptJsonContext.Default.LibraryState), CreatedAtUtc = now,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            throw TickerScriptException.Conflict($"A library named '{name}' already exists. Delete it first to replace it.");
        }

        await loader.ReloadAsync(cancellationToken).ConfigureAwait(false);
        await hub.ScriptsChangedAsync().ConfigureAwait(false);
        logger.LogInformation("Script library {Name} {Version} added by {User}.", name, state.LibraryVersion, state.AddedBy);
        return new TickerScriptLibraryDetail { Summary = ToSummary(created, state, new Dictionary<string, List<string>>()), Source = state.Source };
    }

    public async Task<bool> DeleteLibraryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await store.GetScriptRowAsync(id, cancellationToken).ConfigureAwait(false);
        if (row == null || row.Kind != TickerScriptRowKinds.Library)
            return false;
        var rows = await store.ListScriptRowsAsync(cancellationToken).ConfigureAwait(false);
        if (LibraryUsage(rows).TryGetValue(row.Name, out var users) && users.Count > 0)
            throw TickerScriptException.Conflict($"Library '{row.Name}' is used by {string.Join(", ", users)}. Remove it from those scripts first.");
        var deleted = await store.DeleteScriptRowAsync(id, cancellationToken).ConfigureAwait(false);
        if (!deleted)
            return false;
        await loader.ReloadAsync(cancellationToken).ConfigureAwait(false);
        await hub.ScriptsChangedAsync().ConfigureAwait(false);
        logger.LogInformation("Script library {Name} deleted.", row.Name);
        return true;
    }

    // ---- helpers

    private async Task<(TickerScriptRow Row, ScriptState State)> RequireScriptAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await store.GetScriptRowAsync(id, cancellationToken).ConfigureAwait(false);
        if (row == null || row.Kind != TickerScriptRowKinds.Script)
            throw TickerScriptException.NotFound("The script");
        return (row, ReadScript(row));
    }

    private async Task<TickerScriptRow> SaveAsync(TickerScriptRow row, ScriptState state, long expectedVersion, CancellationToken cancellationToken)
    {
        var next = row.Copy();
        next.StateJson = Write(state);
        var saved = await store.UpdateScriptRowAsync(next, expectedVersion, cancellationToken).ConfigureAwait(false);
        return saved ?? throw TickerScriptException.Conflict("The script was changed by someone else. Reload it and try again.");
    }

    private async Task<HashSet<string>> LibraryNamesAsync(CancellationToken cancellationToken)
    {
        var rows = await store.ListScriptRowsAsync(cancellationToken).ConfigureAwait(false);
        return rows.Where(x => x.Kind == TickerScriptRowKinds.Library).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
    }

    private Dictionary<string, List<string>> LibraryUsage(IReadOnlyList<TickerScriptRow> rows)
    {
        var usage = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var row in rows.Where(x => x.Kind == TickerScriptRowKinds.Script))
        {
            var state = TryReadScript(row);
            if (state == null) continue;
            var names = (state.Draft.Libraries ?? new List<string>())
                .Concat(state.Published?.Content?.Libraries ?? new List<string>())
                .Distinct(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (!usage.TryGetValue(name, out var list))
                    usage[name] = list = new List<string>();
                list.Add(row.Name);
            }
        }
        return usage;
    }

    private static string Write(ScriptState state) => JsonSerializer.Serialize(state, ScriptJsonContext.Default.ScriptState);

    private static ScriptState ReadScript(TickerScriptRow row)
        => TryReadScript(row) ?? throw new TickerScriptException(500, $"Script '{row.Name}' has unreadable state.");

    private static ScriptState? TryReadScript(TickerScriptRow row)
    {
        try
        {
            return JsonSerializer.Deserialize(row.StateJson, ScriptJsonContext.Default.ScriptState);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static LibraryState ReadLibrary(TickerScriptRow row)
        => TryReadLibrary(row) ?? throw new TickerScriptException(500, $"Library '{row.Name}' has unreadable state.");

    private static LibraryState? TryReadLibrary(TickerScriptRow row)
    {
        try
        {
            return JsonSerializer.Deserialize(row.StateJson, ScriptJsonContext.Default.LibraryState);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string User(string? user) => string.IsNullOrWhiteSpace(user) ? "dashboard" : user.Trim();

    private static string Describe(TickerScriptDiagnostic d)
        => d.Line is > 0 ? $"Line {d.Line}: {d.Message}" : d.Message;

    private static TickerScriptSummary ToSummary(TickerScriptRow row, ScriptState state) => new()
    {
        Id = row.Id,
        Name = state.Name,
        Description = state.Draft.Description ?? string.Empty,
        Enabled = state.Enabled,
        IsPublished = state.Published != null,
        PublishedVersion = state.Published?.VersionNumber,
        HasUnpublishedChanges = state.Published?.Content == null || !ScriptSource.SameContent(state.Draft, state.Published.Content),
        DraftIsValid = state.DraftValidation?.IsValid ?? false,
        Libraries = new List<string>(state.Draft.Libraries ?? new List<string>()),
        CreatedAtUtc = state.CreatedAtUtc == default ? row.CreatedAtUtc : state.CreatedAtUtc,
        CreatedBy = state.CreatedBy,
        UpdatedAtUtc = row.UpdatedAtUtc,
        UpdatedBy = state.DraftUpdatedBy,
        PublishedAtUtc = state.Published?.PublishedAtUtc,
        PublishedBy = state.Published?.PublishedBy,
        Version = row.Version,
    };

    private static TickerScriptDetail ToDetail(TickerScriptRow row, ScriptState state) => new()
    {
        Summary = ToSummary(row, state),
        Draft = ScriptSource.Clone(state.Draft),
        DraftValidation = state.DraftValidation,
        Published = state.Published?.Content == null ? null : ScriptSource.Clone(state.Published.Content),
        PublishedVersionInfo = state.Published == null ? null : ToVersionInfo(state.Published),
        History = state.History.Select(ToVersionInfo).ToList(),
    };

    private static TickerScriptVersionInfo ToVersionInfo(ScriptPublishedVersion version) => new()
    {
        VersionNumber = version.VersionNumber,
        SourceHash = version.SourceHash,
        SourceBytes = version.SourceBytes,
        RequestContractFingerprint = version.RequestContractFingerprint,
        PublishedAtUtc = version.PublishedAtUtc,
        PublishedBy = version.PublishedBy,
        SourceAvailable = version.Content != null,
    };

    private static TickerScriptLibrarySummary ToSummary(TickerScriptRow row, LibraryState state, Dictionary<string, List<string>> usage) => new()
    {
        Id = row.Id,
        Name = state.Name,
        LibraryVersion = state.LibraryVersion,
        Description = state.Description,
        SourceHash = state.SourceHash,
        SourceBytes = state.SourceBytes,
        Globals = new List<string>(state.Globals),
        AddedAtUtc = state.AddedAtUtc == default ? row.CreatedAtUtc : state.AddedAtUtc,
        AddedBy = state.AddedBy,
        UsedBy = usage.TryGetValue(state.Name, out var users) ? new List<string>(users) : new List<string>(),
        Version = row.Version,
    };
}
