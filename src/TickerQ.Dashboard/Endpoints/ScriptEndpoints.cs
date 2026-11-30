using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TickerQ.Dashboard.Assistant;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Dashboard.Endpoints;

/// <summary>
/// Dashboard scripts and their libraries. Reads sit on the read group and are open to every dashboard user; every
/// change sits on the write group and also needs <see cref="DashboardOptionsBuilder.AllowScriptManagement"/>,
/// because a script runs inside the application. Without the TickerQ.Scripting package the list reports
/// <c>available: false</c> and every change answers 404.
/// </summary>
internal static class ScriptEndpoints
{
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    internal static void MapScripts(this RouteGroupBuilder reads, RouteGroupBuilder writes, DashboardOptionsBuilder config)
    {
        reads.MapGetAot("/scripts", c => Execute(c, async service =>
        {
            var response = new ScriptListResponse { Available = service != null, CanManage = CanManage(c, config) };
            if (service != null)
            {
                response.Capabilities = service.Capabilities;
                response.Scripts = await service.ListScriptsAsync(c.RequestAborted);
            }
            await Write(c, response, ScriptApiJsonContext.Default.ScriptListResponse);
        }, optional: true));

        reads.MapGetAot("/scripts/libraries", c => Execute(c, async service =>
        {
            var response = new ScriptLibraryListResponse { Available = service != null, CanManage = CanManage(c, config) };
            if (service != null)
                response.Libraries = await service.ListLibrariesAsync(c.RequestAborted);
            await Write(c, response, ScriptApiJsonContext.Default.ScriptLibraryListResponse);
        }, optional: true));

        reads.MapGetAot("/scripts/libraries/{id:guid}", c => Execute(c, async service =>
            await Write(c, await service!.GetLibraryAsync(Id(c), c.RequestAborted) ?? throw TickerScriptException.NotFound("The library"),
                ScriptApiJsonContext.Default.TickerScriptLibraryDetail)));

        reads.MapGetAot("/scripts/{id:guid}", c => Execute(c, async service =>
            await Write(c, await service!.GetScriptAsync(Id(c), c.RequestAborted) ?? throw TickerScriptException.NotFound("The script"),
                ScriptApiJsonContext.Default.TickerScriptDetail)));

        writes.MapPostAot("/scripts/validate", c => Execute(c, async service =>
        {
            var draft = await ReadJson(c, ScriptApiJsonContext.Default.TickerScriptDraft);
            await Write(c, await service!.ValidateAsync(draft, c.RequestAborted), ScriptApiJsonContext.Default.TickerScriptValidationResult);
        }));

        writes.MapPostAot("/scripts", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            var body = await ReadJson(c, ScriptApiJsonContext.Default.CreateScriptRequest);
            var detail = await service!.CreateScriptAsync(body.Name, body.Draft ?? new TickerScriptDraft(), User(c), c.RequestAborted);
            c.Response.StatusCode = StatusCodes.Status201Created;
            await Write(c, detail, ScriptApiJsonContext.Default.TickerScriptDetail);
        }));

        writes.MapPutAot("/scripts/{id:guid}/draft", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            var body = await ReadJson(c, ScriptApiJsonContext.Default.SaveDraftRequest);
            var detail = await service!.SaveDraftAsync(Id(c), body.Draft ?? throw TickerScriptException.Invalid("A draft is required."),
                body.ExpectedVersion, User(c), c.RequestAborted);
            await Write(c, detail, ScriptApiJsonContext.Default.TickerScriptDetail);
        }));

        writes.MapPostAot("/scripts/{id:guid}/publish", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            var body = await ReadJson(c, ScriptApiJsonContext.Default.VersionedRequest);
            await Write(c, await service!.PublishAsync(Id(c), body.ExpectedVersion, User(c), c.RequestAborted),
                ScriptApiJsonContext.Default.TickerScriptDetail);
        }));

        writes.MapPostAot("/scripts/{id:guid}/restore", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            var body = await ReadJson(c, ScriptApiJsonContext.Default.RestoreVersionRequest);
            await Write(c, await service!.RestoreVersionAsync(Id(c), body.VersionNumber, body.ExpectedVersion, User(c), c.RequestAborted),
                ScriptApiJsonContext.Default.TickerScriptDetail);
        }));

        writes.MapPutAot("/scripts/{id:guid}/enabled", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            var body = await ReadJson(c, ScriptApiJsonContext.Default.SetEnabledRequest);
            await Write(c, await service!.SetEnabledAsync(Id(c), body.Enabled, body.ExpectedVersion, User(c), c.RequestAborted),
                ScriptApiJsonContext.Default.TickerScriptDetail);
        }));

        writes.MapDeleteAot("/scripts/{id:guid}", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            if (!await service!.DeleteScriptAsync(Id(c), c.RequestAborted))
                throw TickerScriptException.NotFound("The script");
            c.Response.StatusCode = StatusCodes.Status204NoContent;
        }));

        writes.MapPostAot("/scripts/{id:guid}/test-run", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            var body = await ReadJson(c, ScriptApiJsonContext.Default.TickerScriptTestRunRequest);
            await Write(c, await service!.TestRunAsync(Id(c), body, c.RequestAborted), ScriptApiJsonContext.Default.TickerScriptTestRunResult);
        }));

        writes.MapPostAot("/scripts/libraries/validate", c => Execute(c, async service =>
        {
            var input = await ReadJson(c, ScriptApiJsonContext.Default.TickerScriptLibraryInput);
            await Write(c, await service!.ValidateLibraryAsync(input, c.RequestAborted), ScriptApiJsonContext.Default.TickerScriptLibraryValidationResult);
        }));

        writes.MapPostAot("/scripts/libraries", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            var input = await ReadJson(c, ScriptApiJsonContext.Default.TickerScriptLibraryInput);
            var detail = await service!.AddLibraryAsync(input, User(c), c.RequestAborted);
            c.Response.StatusCode = StatusCodes.Status201Created;
            await Write(c, detail, ScriptApiJsonContext.Default.TickerScriptLibraryDetail);
        }));

        writes.MapDeleteAot("/scripts/libraries/{id:guid}", c => Execute(c, async service =>
        {
            RequireManagement(c, config);
            if (!await service!.DeleteLibraryAsync(Id(c), c.RequestAborted))
                throw TickerScriptException.NotFound("The library");
            c.Response.StatusCode = StatusCodes.Status204NoContent;
        }));
    }

    private static Guid Id(HttpContext c) => c.RequiredRouteGuid("id");

    private static bool CanManage(HttpContext c, DashboardOptionsBuilder config)
        => config.CanManageScripts(c) && !config.IsReadOnlyFor(c);

    private static void RequireManagement(HttpContext c, DashboardOptionsBuilder config)
    {
        if (!config.CanManageScripts(c))
            throw new TickerScriptException(StatusCodes.Status403Forbidden,
                "Script management is not allowed for this user. Grant it with AllowScriptManagement on the dashboard options.");
    }

    // Shown in the script's audit fields, so prefer the name the user signed in with over the stable user ID.
    private static string? User(HttpContext c)
        => c.Items["auth.username"] as string is { Length: > 0 } name ? name : AssistantEndpoints.ResolveUserId(c);

    private static async Task<T> ReadJson<T>(HttpContext c, JsonTypeInfo<T> type) where T : class
    {
        if (!c.Request.HasJsonContentType())
            throw new TickerScriptException(StatusCodes.Status415UnsupportedMediaType, "Send the request body as application/json.");
        if (c.Request.ContentLength > MaxBodyBytes)
            throw new TickerScriptException(StatusCodes.Status413PayloadTooLarge, $"The request body is larger than {MaxBodyBytes:N0} bytes.");
        using var body = new MemoryStream();
        await c.Request.Body.CopyToAsync(body, c.RequestAborted);
        if (body.Length == 0)
            throw TickerScriptException.Invalid("A JSON request body is required.");
        if (body.Length > MaxBodyBytes)
            throw new TickerScriptException(StatusCodes.Status413PayloadTooLarge, $"The request body is larger than {MaxBodyBytes:N0} bytes.");
        return JsonSerializer.Deserialize(body.GetBuffer().AsSpan(0, (int)body.Length), type)
               ?? throw TickerScriptException.Invalid("A JSON request body is required.");
    }

    private static Task Write<T>(HttpContext c, T value, JsonTypeInfo<T> type)
        => c.Response.WriteAsJsonAsync(value, type, cancellationToken: c.RequestAborted);

    private static async Task Execute(HttpContext c, Func<ITickerScriptService?, Task> action, bool optional = false)
    {
        try
        {
            var service = c.RequestServices.GetService<ITickerScriptService>();
            if (service == null && !optional)
                throw new TickerScriptException(StatusCodes.Status404NotFound,
                    "Dashboard scripts are not available. Add the TickerQ.Scripting package and call AddScripting() on AddTickerQ.");
            await action(service);
        }
        catch (OperationCanceledException) when (c.RequestAborted.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            var (status, message) = ex switch
            {
                TickerScriptException script => (script.StatusCode, script.Message),
                JsonException => (400, "Invalid JSON."),
                _ => (500, $"The script request failed. Reference: {c.TraceIdentifier}"),
            };
            if (status >= 500)
                c.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("TickerQ.Scripts")
                    .LogError(ex, "Script request failed. TraceIdentifier: {TraceIdentifier}", c.TraceIdentifier);
            c.Response.StatusCode = status;
            await Write(c, new ScriptApiError { Error = message }, ScriptApiJsonContext.Default.ScriptApiError);
        }
    }
}

internal sealed class ScriptListResponse
{
    public bool Available { get; set; }
    public bool CanManage { get; set; }
    public TickerScriptCapabilities? Capabilities { get; set; }
    public IReadOnlyList<TickerScriptSummary> Scripts { get; set; } = Array.Empty<TickerScriptSummary>();
}

internal sealed class ScriptLibraryListResponse
{
    public bool Available { get; set; }
    public bool CanManage { get; set; }
    public IReadOnlyList<TickerScriptLibrarySummary> Libraries { get; set; } = Array.Empty<TickerScriptLibrarySummary>();
}

internal sealed class CreateScriptRequest
{
    public string Name { get; set; } = "";
    public TickerScriptDraft? Draft { get; set; }
}

internal sealed class SaveDraftRequest
{
    public TickerScriptDraft? Draft { get; set; }
    public long ExpectedVersion { get; set; }
}

internal sealed class VersionedRequest
{
    public long ExpectedVersion { get; set; }
}

internal sealed class RestoreVersionRequest
{
    public int VersionNumber { get; set; }
    public long ExpectedVersion { get; set; }
}

internal sealed class SetEnabledRequest
{
    public bool Enabled { get; set; }
    public long ExpectedVersion { get; set; }
}

internal sealed class ScriptApiError
{
    public string Error { get; set; } = "";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ScriptListResponse))]
[JsonSerializable(typeof(ScriptLibraryListResponse))]
[JsonSerializable(typeof(TickerScriptDetail))]
[JsonSerializable(typeof(TickerScriptDraft))]
[JsonSerializable(typeof(TickerScriptValidationResult))]
[JsonSerializable(typeof(TickerScriptTestRunRequest))]
[JsonSerializable(typeof(TickerScriptTestRunResult))]
[JsonSerializable(typeof(TickerScriptLibraryInput))]
[JsonSerializable(typeof(TickerScriptLibraryValidationResult))]
[JsonSerializable(typeof(TickerScriptLibraryDetail))]
[JsonSerializable(typeof(CreateScriptRequest))]
[JsonSerializable(typeof(SaveDraftRequest))]
[JsonSerializable(typeof(VersionedRequest))]
[JsonSerializable(typeof(RestoreVersionRequest))]
[JsonSerializable(typeof(SetEnabledRequest))]
[JsonSerializable(typeof(ScriptApiError))]
internal partial class ScriptApiJsonContext : JsonSerializerContext;
