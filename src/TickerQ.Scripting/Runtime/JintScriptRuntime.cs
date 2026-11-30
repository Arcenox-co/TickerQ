using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Microsoft.Extensions.Logging;
using TickerQ.Scripting.Model;
using TickerQ.Utilities;
using TickerQ.Utilities.Base;

namespace TickerQ.Scripting.Runtime;

/// <summary>A script failed in a way the job's exception details should show verbatim.</summary>
public sealed class ScriptExecutionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Runs a compiled script in a fresh Jint engine under the script's limits, with CLR access off and the host API
/// exposed through a few primitive functions. One engine per run is the isolation boundary Jint documents.
/// </summary>
internal sealed class JintScriptRuntime(ScriptingOptions options, IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory)
{
    public const string HttpClientName = "TickerQ.Scripting";

    /// <summary>Runs <paramref name="script"/> for the execution described by <paramref name="context"/>.</summary>
    public async Task RunAsync(CompiledScript script, TickerFunctionContext context, IServiceProvider serviceProvider,
        CancellationToken cancellationToken)
    {
        if (script.LoadError != null)
            throw new ScriptExecutionException($"Script '{script.Name}' cannot run on this node: {script.LoadError}");
        if (script.Prepared == null)
            throw new ScriptExecutionException($"Script '{script.Name}' has no compiled source.");

        var request = await TickerRequestProvider.GetRequestAsync(context, ScriptJsonContext.Default.JsonElement, cancellationToken)
            .ConfigureAwait(false);
        var requestJson = request.ValueKind is JsonValueKind.Undefined ? null : request.GetRawText();
        string? parentResultJson = null;
        if (context.HasParentResult)
        {
            var parent = context.GetParentResult(ScriptJsonContext.Default.JsonElement);
            parentResultJson = parent.ValueKind is JsonValueKind.Undefined ? "null" : parent.GetRawText();
        }

        var logger = loggerFactory.CreateLogger("TickerQ.Scripts." + script.Name);
        var input = new RunInput(script, context, requestJson, parentResultJson, logger, cancellationToken);

        // The engine blocks its thread for the whole run, so keep the scheduler's async flow free.
        var result = await Task.Run(() => Execute(input), cancellationToken).ConfigureAwait(false);
        if (result != null)
            context.SetResult(result.Value, ScriptJsonContext.Default.JsonElement);
    }

    /// <summary>Loads a library in a clean engine and reports the globals it defines; used when a library is added.</summary>
    public (IReadOnlyList<string> Globals, long Milliseconds) ProbeLibrary(string source, string name)
    {
        var jintOptions = BuildOptions(TimeSpan.FromSeconds(Math.Min(60, options.MaxTimeoutSeconds)), options.MaxMaxStatements,
            options.MaxMemoryLimitBytes, CancellationToken.None);
        using var engine = new Engine(jintOptions);
        engine.Execute(ScriptHostApi.LibraryBootstrap, "tickerq-bootstrap");
        var before = engine.Global.GetOwnProperties().Select(p => p.Key.ToString()).ToHashSet(StringComparer.Ordinal);
        var prepared = Engine.PrepareScript(source, source: "lib:" + name, strict: false);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        engine.Execute(in prepared);
        watch.Stop();
        var added = engine.Global.GetOwnProperties().Select(p => p.Key.ToString())
            .Where(key => !before.Contains(key) && !key.StartsWith("__tq_", StringComparison.Ordinal))
            .OrderBy(key => key, StringComparer.Ordinal).ToArray();
        return (added, watch.ElapsedMilliseconds);
    }

    private sealed record RunInput(CompiledScript Script, TickerFunctionContext Context, string? RequestJson,
        string? ParentResultJson, ILogger Logger, CancellationToken CancellationToken);

    private JsonElement? Execute(RunInput input)
    {
        var script = input.Script;
        var content = script.Content;
        var timeout = TimeSpan.FromSeconds(Math.Clamp(content.TimeoutSeconds ?? options.DefaultTimeoutSeconds, 1, options.MaxTimeoutSeconds));
        var maxStatements = Math.Clamp(content.MaxStatements ?? options.DefaultMaxStatements, 1000, options.MaxMaxStatements);
        var memoryLimit = Math.Clamp(content.MemoryLimitBytes ?? options.DefaultMemoryLimitBytes, 1024L * 1024, options.MaxMemoryLimitBytes);
        var token = input.CancellationToken;

        using var engine = new Engine(BuildOptions(timeout, maxStatements, memoryLimit, token));
        string? resultJson = null;
        var resultSet = false;

        engine.SetValue("__tq_request", input.RequestJson == null ? JsValue.Null : JsValue.FromObject(engine, input.RequestJson));
        engine.SetValue("__tq_parentResult", input.ParentResultJson == null ? JsValue.Null : JsValue.FromObject(engine, input.ParentResultJson));
        engine.SetValue("__tq_id", input.Context.Id.ToString("D"));
        engine.SetValue("__tq_functionName", input.Context.FunctionName ?? script.Name);
        engine.SetValue("__tq_scheduledFor", input.Context.ScheduledFor.ToString("o", CultureInfo.InvariantCulture));
        engine.SetValue("__tq_retryCount", input.Context.RetryCount);
        engine.SetValue("__tq_isTestRun", input.Context.IsTestRun);
        engine.SetValue("__tq_httpEnabled", options.HttpAllowedHosts.Count > 0);
        engine.SetValue("__tq_log", new Action<string, string>((level, message) => Log(input.Logger, level, message)));
        engine.SetValue("__tq_progress", new Action<double, string?>((percent, message) =>
            input.Context.ReportProgressAsync(percent, message, token).GetAwaiter().GetResult()));
        engine.SetValue("__tq_setResult", new Action<string>(json =>
        {
            resultJson = json;
            resultSet = true;
        }));
        engine.SetValue("__tq_cancelled", new Func<bool>(() => token.IsCancellationRequested));
        engine.SetValue("__tq_http", new Func<string, string, string?, string?, string>((method, url, body, headersJson) =>
            Http(method, url, body, headersJson, token)));

        try
        {
            engine.Execute(ScriptHostApi.LibraryBootstrap, "tickerq-bootstrap");
            foreach (var library in script.Libraries)
            {
                var prepared = library.Prepared;
                engine.Execute(in prepared);
            }

            engine.Execute(ScriptHostApi.Prelude, "tickerq-host");

            var preparedScript = script.Prepared!.Value;
            engine.Execute(in preparedScript);

            var run = engine.GetValue(ScriptHostApi.EntryPoint);
            if (run.IsUndefined() || !run.IsObject() || run.AsObject() is not Jint.Native.Function.Function)
                throw new ScriptExecutionException($"Script '{script.Name}' does not define a top-level function named '{ScriptHostApi.EntryPoint}'.");

            var ctx = engine.GetValue("__tq_ctx");
            var outcome = engine.Invoke(run, JsValue.Undefined, [ctx]);
            outcome.UnwrapIfPromise(token);
        }
        catch (ExecutionCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new ScriptExecutionException($"Script '{script.Name}' was cancelled.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        // The job records the innermost exception, so these carry no inner exception: the message is the whole story.
        catch (JavaScriptException ex)
        {
            throw new ScriptExecutionException(Describe(script.Name, ex));
        }
        catch (PromiseRejectedException ex)
        {
            throw new ScriptExecutionException(DescribeRejection(script.Name, ex.RejectedValue));
        }
        catch (StatementsCountOverflowException)
        {
            throw new ScriptExecutionException($"Script '{script.Name}' exceeded its statement limit of {maxStatements:N0}.");
        }
        catch (MemoryLimitExceededException)
        {
            throw new ScriptExecutionException($"Script '{script.Name}' exceeded its memory limit of {memoryLimit:N0} bytes.");
        }
        catch (RecursionDepthOverflowException)
        {
            throw new ScriptExecutionException($"Script '{script.Name}' exceeded the recursion depth of {options.MaxRecursionDepth}.");
        }
        catch (TimeoutException)
        {
            throw new ScriptExecutionException($"Script '{script.Name}' exceeded its time limit of {timeout.TotalSeconds:0.#} seconds.");
        }
        catch (ScriptExecutionException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ScriptExecutionException($"Script '{script.Name}' failed: {ex.Message}");
        }

        if (!resultSet)
            return null;
        using var document = JsonDocument.Parse(resultJson ?? "null");
        return document.RootElement.Clone();
    }

    private Options BuildOptions(TimeSpan timeout, int maxStatements, long memoryLimit, CancellationToken token)
    {
        var jintOptions = new Options();
        jintOptions.TimeoutInterval(timeout);
        jintOptions.MaxStatements(maxStatements);
        jintOptions.LimitMemory(memoryLimit);
        jintOptions.LimitRecursion(options.MaxRecursionDepth);
        if (token.CanBeCanceled)
            jintOptions.CancellationToken(token);
        jintOptions.Host.StringCompilationAllowed = false; // no eval / new Function
        jintOptions.Interop.AllowSystemReflection = false;
        jintOptions.Interop.AllowGetType = false;
        jintOptions.Interop.AllowWrite = false;
        return jintOptions;
    }

    private static string Describe(string name, JavaScriptException ex)
    {
        var location = ex.Location;
        var where = location.Start.Line > 0 ? $" at line {location.Start.Line}, column {location.Start.Column + 1}" : string.Empty;
        var stack = ex.JavaScriptStackTrace;
        var text = $"Script '{name}' threw{where}: {ex.Message}";
        return string.IsNullOrWhiteSpace(stack) ? text : text + Environment.NewLine + stack;
    }

    /// <summary>An async <c>run</c> rejects instead of throwing; the rejected Error carries the message and the stack.</summary>
    private static string DescribeRejection(string name, JsValue rejected)
    {
        string message;
        string? stack = null;
        if (rejected.IsObject())
        {
            var error = rejected.AsObject();
            var errorName = error.Get("name");
            var errorMessage = error.Get("message");
            message = errorName.IsUndefined() && errorMessage.IsUndefined()
                ? rejected.ToString()
                : $"{(errorName.IsUndefined() ? "Error" : errorName)}: {errorMessage}";
            var stackValue = error.Get("stack");
            if (stackValue.IsString())
                stack = stackValue.AsString();
        }
        else
        {
            message = rejected.ToString();
        }

        // The first frame of Jint's stack reads "    at run (Scripts.Name:7:35)".
        var where = string.Empty;
        var frame = stack == null ? null : System.Text.RegularExpressions.Regex.Match(stack, @":(\d+):(\d+)\)");
        if (frame is { Success: true })
            where = $" at line {frame.Groups[1].Value}, column {frame.Groups[2].Value}";

        var text = $"Script '{name}' threw{where}: {message}";
        return string.IsNullOrWhiteSpace(stack) ? text : text + Environment.NewLine + stack;
    }

    private static void Log(ILogger logger, string level, string message)
    {
        var logLevel = level switch
        {
            "debug" => LogLevel.Debug,
            "warn" => LogLevel.Warning,
            "error" => LogLevel.Error,
            _ => LogLevel.Information,
        };
        if (message.Length > 8000)
            message = message[..8000] + "…";
        logger.Log(logLevel, "{Message}", message);
    }

    private string Http(string method, string url, string? body, string? headersJson, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ScriptExecutionException($"ctx.http.fetch needs an absolute http(s) URL; got '{url}'.");
        if (!IsAllowedHost(uri.Host))
            throw new ScriptExecutionException($"ctx.http.fetch may not call '{uri.Host}'. Allowed hosts: {string.Join(", ", options.HttpAllowedHosts)}.");

        using var request = new HttpRequestMessage(new HttpMethod(string.IsNullOrWhiteSpace(method) ? "GET" : method.ToUpperInvariant()), uri);
        if (body != null)
            request.Content = new StringContent(body, Encoding.UTF8);
        if (headersJson != null)
        {
            using var headers = JsonDocument.Parse(headersJson);
            if (headers.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var header in headers.RootElement.EnumerateObject())
                {
                    var value = header.Value.ValueKind == JsonValueKind.String ? header.Value.GetString() : header.Value.ToString();
                    if (header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && request.Content != null)
                        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(value ?? "text/plain");
                    else if (!request.Headers.TryAddWithoutValidation(header.Name, value) && request.Content != null)
                        request.Content.Headers.TryAddWithoutValidation(header.Name, value);
                }
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(options.HttpTimeout);
        var client = httpClientFactory.CreateClient(HttpClientName);
        try
        {
            using var response = client.Send(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.Content.Headers.ContentLength > options.MaxHttpResponseBytes)
                throw new ScriptExecutionException($"ctx.http.fetch response from '{uri.Host}' exceeds {options.MaxHttpResponseBytes:N0} bytes.");
            using var stream = response.Content.ReadAsStream(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > options.MaxHttpResponseBytes)
                    throw new ScriptExecutionException($"ctx.http.fetch response from '{uri.Host}' exceeds {options.MaxHttpResponseBytes:N0} bytes.");
            }

            var responseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in response.Headers.Concat(response.Content.Headers))
                responseHeaders[header.Key] = string.Join(", ", header.Value);

            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output))
            {
                writer.WriteStartObject();
                writer.WriteNumber("status", (int)response.StatusCode);
                writer.WriteStartObject("headers");
                foreach (var (key, value) in responseHeaders)
                    writer.WriteString(key, value);
                writer.WriteEndObject();
                writer.WriteString("body", Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new ScriptExecutionException($"ctx.http.fetch to '{uri.Host}' exceeded {options.HttpTimeout.TotalSeconds:0.#} seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new ScriptExecutionException($"ctx.http.fetch to '{uri.Host}' failed: {ex.Message}", ex);
        }
    }

    private bool IsAllowedHost(string host)
    {
        foreach (var allowed in options.HttpAllowedHosts)
        {
            if (host.Equals(allowed, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + allowed, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
