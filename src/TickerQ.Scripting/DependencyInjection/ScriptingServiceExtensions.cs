using Microsoft.Extensions.DependencyInjection;
using TickerQ.Scripting.Runtime;
using TickerQ.Scripting.Services;
using TickerQ.Scripting.Validation;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Scripting;

namespace TickerQ.Scripting.DependencyInjection;

public static class ScriptingServiceExtensions
{
    /// <summary>
    /// Lets operators write JavaScript functions in the dashboard. Scripts live in the operational store's
    /// <c>TickerQScripts</c> table, are loaded on every node, and are scheduled like any other function under
    /// the reserved <see cref="ScriptingOptions.FunctionNamePrefix"/>.
    /// </summary>
    public static TickerOptionsBuilder<TTimeTicker, TCronTicker> AddScripting<TTimeTicker, TCronTicker>(
        this TickerOptionsBuilder<TTimeTicker, TCronTicker> tickerConfiguration,
        Action<ScriptingOptions>? configure = null)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        ArgumentNullException.ThrowIfNull(tickerConfiguration);
        var options = new ScriptingOptions();
        configure?.Invoke(options);
        options.Validate();

        var prefix = options.FunctionNamePrefix;
        TickerFunctionProvider.DynamicFunctionClassifier = name => name.StartsWith(prefix, StringComparison.Ordinal);

        tickerConfiguration.ExternalProviderConfigServiceAction += services =>
        {
            if (services.Any(s => s.ServiceType == typeof(ScriptingOptions)))
                throw new InvalidOperationException("TickerQ scripting is already registered.");
            services.AddSingleton(options);
            services.AddLogging();
            services.AddHttpClient(JintScriptRuntime.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
                .RemoveAllLoggers(); // Script requests may carry credentials in URLs or headers.
            services.AddSingleton<ITickerScriptStore>(sp =>
                sp.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>() as ITickerScriptStore
                ?? throw new InvalidOperationException(
                    "The configured operational store does not implement ITickerScriptStore, so it cannot hold dashboard scripts."));
            services.AddSingleton<ScriptImageHolder>();
            services.AddSingleton<ScriptImageBuilder>();
            services.AddSingleton<JintScriptRuntime>();
            services.AddSingleton<ScriptFunctionDispatcher>();
            services.AddSingleton<ScriptFunctionRegistrar>();
            services.AddSingleton<ScriptValidator>();
            services.AddSingleton<ScriptImageLoader>();
            services.AddSingleton<ITickerScriptService, TickerScriptService>();
        };

        tickerConfiguration.PostInitializerServiceAction += services =>
            services.AddHostedService<ScriptStoreSynchronizer>();

        return tickerConfiguration;
    }
}
