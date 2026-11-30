using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TickerQ.Scripting;
using TickerQ.Scripting.Model;
using TickerQ.Scripting.Runtime;
using TickerQ.Utilities;
using TickerQ.Utilities.Base;
using TickerQ.Utilities.Licensing;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.Tests;

internal static class ScriptTestSupport
{
    public static ScriptingOptions Options(Action<ScriptingOptions> configure = null)
    {
        var options = new ScriptingOptions();
        configure?.Invoke(options);
        options.Validate();
        return options;
    }

    public static JintScriptRuntime Runtime(ScriptingOptions options = null, ILoggerFactory loggerFactory = null,
        HttpMessageHandler httpHandler = null)
        => new(options ?? Options(), new StubHttpClientFactory(httpHandler), loggerFactory ?? NullLoggerFactory.Instance);

    public static ScriptImageBuilder Builder() => new(NullLogger<ScriptImageBuilder>.Instance);

    public static CompiledScript Compile(string name, string source, IReadOnlyDictionary<string, CompiledLibrary> libraries = null,
        Action<TickerScriptDraft> configure = null)
    {
        var content = new TickerScriptDraft { Source = source };
        configure?.Invoke(content);
        return Builder().Compile(name, Guid.NewGuid(), enabled: true, new ScriptPublishedVersion
        {
            VersionNumber = 1,
            Content = content,
            SourceHash = ScriptSource.Hash(source),
            SourceBytes = ScriptSource.Bytes(source),
        }, libraries ?? new Dictionary<string, CompiledLibrary>(StringComparer.Ordinal));
    }

    public static CompiledLibrary Library(string name, string source) => new()
    {
        Name = name, LibraryVersion = "1.0", SourceHash = ScriptSource.Hash(source),
        Prepared = Jint.Engine.PrepareScript(source, source: "lib:" + name, strict: false),
    };

    /// <summary>A test-run context: the runtime reads the request from the context itself.</summary>
    public static TickerFunctionContext Context(string functionName, string requestJson = null, int retryCount = 0)
        => new()
        {
            Id = Guid.NewGuid(),
            FunctionName = functionName,
            ScheduledFor = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc),
            RetryCount = retryCount,
            IsTestRun = true,
            RequestPayload = requestJson == null ? null : Request(requestJson),
        };

    public static byte[] Request(string json)
    {
        using var document = JsonDocument.Parse(json);
        return TickerHelper.CreateTickerRequest(document.RootElement.Clone(), ScriptJsonContext.Default.JsonElement);
    }

    public static string ResultJson(TickerFunctionContext context)
    {
        var sink = context.ResultSink;
        if (sink == null || !sink.HasResult) return null;
        return Encoding.UTF8.GetString(sink.Envelope.ToPayloadArray());
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
    }
}

/// <summary>Collects every log line a script writes.</summary>
internal sealed class CapturingLoggerFactory : ILoggerFactory
{
    public List<(string Category, LogLevel Level, string Message)> Lines { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Lines);
    public void AddProvider(ILoggerProvider provider) { }
    public void Dispose() { }

    private sealed class Logger(string category, List<(string, LogLevel, string)> lines) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            lock (lines) lines.Add((category, logLevel, formatter(state, exception)));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}

/// <summary>Answers every request with one canned response, and records what was asked.</summary>
internal sealed class StubHttpHandler(int status, string body) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = new();

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests) Requests.Add(request);
        return new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(Send(request, cancellationToken));
}

/// <summary>Publishes an in-force license in place of TickerQ's license service, as the shared dashboard tests do.</summary>
internal static class TestLicense
{
    public static void UseActive(IServiceCollection services)
    {
        for (var i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(IHostedService) &&
                services[i].ImplementationType?.Name == "TickerQLicenseHostedService")
            {
                services[i] = ServiceDescriptor.Singleton<IHostedService, ActiveTestLicense>();
                return;
            }
        }
        throw new InvalidOperationException("TickerQ's license hosted service was not registered.");
    }

    private sealed class ActiveTestLicense(TickerQLicenseStateProvider state) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            var now = DateTimeOffset.UtcNow;
            state.Publish(TickerQLicenseState.ForCertificate(
                TickerQLicenseStatus.Active,
                isEvaluation: false,
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Guid.Parse("22222222-2222-2222-2222-222222222222"),
                "TickerQ Tests",
                "Business",
                "Full",
                now.AddDays(-1),
                now.AddYears(1),
                daysRemaining: 365,
                schemaVersion: 4,
                algorithm: "Ed25519",
                keyId: "production-2026-01",
                anchoredMinorLine: "5.x"));
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
