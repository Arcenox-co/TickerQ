using System;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TickerQ.BackgroundServices;
using TickerQ.Dispatcher;
using TickerQ.Provider;
using TickerQ.TickerQThreadPool;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Infrastructure;
using TickerQ.Utilities.Instrumentation;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Interfaces.Managers;
using TickerQ.Utilities.Licensing;
using TickerQ.Utilities.Managers;
using TickerQ.Utilities.Models;
using TickerQ.Utilities.Temps;
using TickerQ.Promises;
using TickerQ.Utilities.Events;
using TickerQ.Utilities.Promises;

namespace TickerQ.DependencyInjection
{
    public static class TickerQServiceExtensions
    {
        public static IServiceCollection AddTickerQ(this IServiceCollection services, Action<TickerOptionsBuilder<TimeTickerEntity, CronTickerEntity>> optionsBuilder = null)
            => AddTickerQ<TimeTickerEntity, CronTickerEntity>(services, optionsBuilder);

        public static IServiceCollection AddTickerQ<
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] TTimeTicker,
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] TCronTicker>(
            this IServiceCollection services,
            Action<TickerOptionsBuilder<TTimeTicker, TCronTicker>> optionsBuilder = null)
            where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
            where TCronTicker : CronTickerEntity, new()
        {
            var hostedServicesBefore = DesignTimeHost.SnapshotHostedServices(services, DesignTimeHost.ToolName);
            var tickerExecutionContext = new TickerExecutionContext();
            var schedulerOptionsBuilder = new SchedulerOptionsBuilder();
            var optionInstance = new TickerOptionsBuilder<TTimeTicker,TCronTicker>(tickerExecutionContext, schedulerOptionsBuilder);
            optionsBuilder?.Invoke(optionInstance);
            schedulerOptionsBuilder.Validate();
            schedulerOptionsBuilder.ReconciliationEpoch = optionInstance.ReconciliationEpoch;
            // Freeze runtime admission before registering factories that may construct a provider or
            // manager. Scoped protocol APIs remain free to administer other applications' records, but
            // they can never redirect this process's configured execution scope.
            schedulerOptionsBuilder.BindRuntimeActivationScope(
                optionInstance.ApplicationNamespace,
                optionInstance.ReconciliationEpoch,
                optionInstance.RegisterBackgroundServices);
            tickerExecutionContext.RuntimePartition = schedulerOptionsBuilder.RuntimePartition;
            optionInstance.FreezeRuntimeBinding();
            CronScheduleCache.TimeZoneInfo = schedulerOptionsBuilder.SchedulerTimeZone;

            // Apply JSON serializer options for ticker requests if configured during service registration
            if (optionInstance.RequestJsonSerializerOptions != null)
            {
                TickerHelper.RequestJsonSerializerOptions = optionInstance.RequestJsonSerializerOptions;
            }

            // Configure whether ticker request payloads should use GZip compression
            TickerHelper.UseGZipCompression = optionInstance.RequestGZipCompressionEnabled;
            if (optionInstance.RegisterBackgroundServices)
            {
                services.AddSingleton<ITimeTickerManager<TTimeTicker>, TickerManager<TTimeTicker, TCronTicker>>();
                services.AddSingleton<ICronTickerManager<TCronTicker>, TickerManager<TTimeTicker, TCronTicker>>();
            }
            else
            {
                // Queue-only applications advertise their public managers as usable before host startup.
                // Resolve both interfaces through one concrete manager and publish the process-local
                // function registry at that resolution boundary; no persistence startup I/O occurs here.
                services.AddSingleton<QueueOnlyFunctionRegistryReadiness>();
                services.AddSingleton<TickerManager<TTimeTicker, TCronTicker>>();
                services.AddSingleton<ITimeTickerManager<TTimeTicker>>(sp =>
                {
                    sp.GetRequiredService<QueueOnlyFunctionRegistryReadiness>().EnsureBuilt();
                    return sp.GetRequiredService<TickerManager<TTimeTicker, TCronTicker>>();
                });
                services.AddSingleton<ICronTickerManager<TCronTicker>>(sp =>
                {
                    sp.GetRequiredService<QueueOnlyFunctionRegistryReadiness>().EnsureBuilt();
                    return sp.GetRequiredService<TickerManager<TTimeTicker, TCronTicker>>();
                });
            }
            services.AddSingleton<IInternalTickerManager, InternalTickerManager<TTimeTicker, TCronTicker>>();
            services.AddSingleton<ITickerQRedisContext, NoOpTickerQRedisContext>();
            services.AddSingleton<ITickerQNotificationHubSender, NoOpTickerQNotificationHubSender>();
            services.AddSingleton<ITickerClock, TickerSystemClock>();
            services.AddSingleton<ITickerQActivationGate, TickerQActivationGate>();

            // Publish one fail-closed offline-license verdict before any persistence bootstrap,
            // reconciliation, scheduler, recovery, retention, or execution service starts.
            services.AddSingleton<TickerQLicenseStateProvider>();
            services.AddHostedService<TickerQLicenseHostedService>();

            optionInstance.ExecutionLogs.Validate();
            services.AddSingleton(optionInstance.ExecutionLogs);
            services.AddSingleton<InMemoryTickerExecutionLogStore>();
            services.AddSingleton<ITickerExecutionLogStore>(sp => sp.GetRequiredService<InMemoryTickerExecutionLogStore>());
            services.AddSingleton<ExecutionLogReader>();
            services.AddSingleton<TickerLifecycleLogger>();
            services.AddSingleton<TickerQRuntimeDiagnostics>();
            if (optionInstance.ExecutionLogs.Enabled)
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, TickerExecutionLoggerProvider>());
                // Stop after the scheduler drains, so its final lines can be flushed.
                services.AddHostedService<TickerQExecutionLogBackgroundService>();
            }

            // Retention capability validation precedes initialization so an
            // unsupported provider fails before initialization, scheduler, or worker side effects.
            // It remains absent when background services are disabled, preserving queue-only hosts.
            if (optionInstance.RegisterBackgroundServices && optionInstance.JobRetention.IsEnabled)
                services.AddHostedService<TickerQRetentionCapabilityValidator>();

            // Fail closed before initialization when a scheduler host cannot persist/fence activation epochs.
            // Queue-only hosts register no pollers, so forcing this capability there would break otherwise
            // source-compatible third-party providers without protecting any execution path.
            if (optionInstance.RegisterBackgroundServices)
                services.AddHostedService<TickerQReconciliationActivationCapabilityValidator>();

            // Register the initializer hosted service BEFORE scheduler services
            // to guarantee seeding completes before the scheduler starts polling.
            // Registered as a singleton so UseTickerQ can resolve it to set the initialization flag.
            services.AddSingleton<TickerQReconciliationActivator>();
            services.AddSingleton<TickerQInitializerHostedService>();
            services.AddHostedService(sp => sp.GetRequiredService<TickerQInitializerHostedService>());

            // Packages whose functions come from the store (dashboard scripts) load them here: after the
            // initializer built the registry and reconciled, before the scheduler acquires any work.
            optionInstance.PostInitializerServiceAction?.Invoke(services);

            // Failure delivery remains optional. The Integrations package or an
            // application-owned notifier can replace this no-op registration.
            services.TryAddSingleton<ITickerQFailureNotifier, NoOpTickerQFailureNotifier>();

            if (optionInstance.RegisterBackgroundServices)
            {
                // Starts before the scheduler and therefore stops after it. The final heartbeat
                // observes the drained scheduler, while durable cancellation commands remain
                // available throughout shutdown.
                services.AddHostedService<TickerQClusterControlBackgroundService<TTimeTicker, TCronTicker>>();
                // Registered BEFORE the scheduler service on purpose: hosted services
                // stop in reverse registration order, so the lease renewal loop stays
                // alive while the scheduler's StopAsync drains in-flight executions —
                // a long drain must not let running jobs go stale mid-shutdown.
                if (schedulerOptionsBuilder.StaleJobRecoveryEnabled)
                    services.AddHostedService<TickerQStaleJobRecoveryBackgroundService>();

                services.AddSingleton(sp => new AcquiredExecutionQueue(
                    sp.GetRequiredService<IInternalTickerManager>(), sp.GetRequiredService<ITickerExecutionTaskHandler>(),
                    sp.GetRequiredService<ITickerQTaskScheduler>(), sp.GetRequiredService<ILogger<AcquiredExecutionQueue>>(),
                    sp.GetRequiredService<TickerQLicenseStateProvider>()));
                services.AddSingleton<TickerQSchedulerBackgroundService>();
                services.AddSingleton<ITickerQHostScheduler>(provider =>
                    provider.GetRequiredService<TickerQSchedulerBackgroundService>());
                services.AddHostedService(provider =>
                    provider.GetRequiredService<TickerQSchedulerBackgroundService>());
                services.AddHostedService(provider => provider.GetRequiredService<TickerQFallbackBackgroundService>());
                services.AddSingleton<TickerQFallbackBackgroundService>();

                // Without an explicit UseReconciliationEpoch, the monitor follows, resumes, and takes over
                // automatic epochs after startup.
                if (schedulerOptionsBuilder.AutomaticReconciliationEpoch)
                    services.AddHostedService<TickerQActivationMonitorBackgroundService>();

                // Retention maintenance loop. Registered AFTER the scheduler on purpose: hosted services
                // stop in reverse registration order, so retention stops FIRST — it must not be deleting
                // rows while the scheduler drains in-flight executions on shutdown. Registered only when a
                // retention window is configured; the provider-capability check happens at StartAsync.
                if (optionInstance.JobRetention.IsEnabled)
                    services.AddHostedService<TickerQRetentionBackgroundService>();
                services.AddSingleton<ITickerQDispatcher, TickerQDispatcher>();
                services.AddSingleton<ITickerQTaskScheduler>(sp =>
                {
                    var notification = sp.GetRequiredService<ITickerQNotificationHubSender>();
                    var notifyDebounce = new SoftSchedulerNotifyDebounce((value) => notification.UpdateActiveThreads(value));
                    return new TickerQTaskScheduler(schedulerOptionsBuilder, notifyDebounce);
                });
            }
            else
            {
                services.AddSingleton<ITickerQTaskScheduler>(_ => new TickerQTaskScheduler(schedulerOptionsBuilder));
                // Register NoOp implementations when background services are disabled
                services.AddSingleton<ITickerQHostScheduler, NoOpTickerQHostScheduler>();
                services.AddSingleton<ITickerQDispatcher, NoOpTickerQDispatcher>();
            }
            services.AddSingleton<ITickerFunctionConcurrencyGate, TickerFunctionConcurrencyGate>();
            services.AddSingleton<ITickerExecutionTaskHandler, TickerExecutionTaskHandler>();
            services.AddSingleton<ITickerQInstrumentation, LoggerInstrumentation>();
            services.AddSingleton<ITickerDashboardDataService<TTimeTicker, TCronTicker>>(sp =>
                new TickerDashboardDataService<TTimeTicker, TCronTicker>(
                    sp.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>(),
                    sp.GetRequiredService<ITickerQHostScheduler>(),
                    sp.GetRequiredService<ITickerQTaskScheduler>(), schedulerOptionsBuilder,
                    sp.GetRequiredService<ITickerQDispatcher>(),
                    sp.GetRequiredService<ITickerQNotificationHubSender>(),
                    sp.GetService<ILogger<TickerDashboardDataService<TTimeTicker, TCronTicker>>>(),
                    sp.GetRequiredService<TickerLifecycleLogger>()));

            optionInstance.ExternalProviderConfigServiceAction?.Invoke(services);

            // Register in-memory persistence as fallback — only used when no external provider
            // (EF Core, Redis, SDK) has been configured via ExternalProviderConfigServiceAction above.
            services.TryAddSingleton<ITickerPersistenceProvider<TTimeTicker, TCronTicker>, TickerInMemoryPersistenceProvider<TTimeTicker, TCronTicker>>();
            services.TryAddSingleton<ISchedulePolicyStore>(sp =>
            {
                var provider = sp.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>();
                return provider as ISchedulePolicyStore ?? new UnsupportedSchedulePolicyStore(provider.GetType().Name);
            });
            services.TryAddSingleton<SchedulePolicyEvaluator>();
            services.TryAddSingleton<ISchedulePolicyManager, SchedulePolicyManager>();
            services.TryAddSingleton<Utilities.Integrations.ITickerIntegrationSettingsStore>(sp =>
                sp.GetRequiredService<ITickerPersistenceProvider<TTimeTicker, TCronTicker>>());

            optionInstance.DashboardServiceAction?.Invoke(services);

            if (optionInstance.TickerExceptionHandlerType != null)
                services.AddSingleton(typeof(ITickerExceptionHandler), optionInstance.TickerExceptionHandlerType);


            services.AddSingleton(_ => optionInstance);
            services.AddSingleton(_ => tickerExecutionContext);
            services.AddSingleton(_ => schedulerOptionsBuilder);

            // Validate once more here in case windows were set directly on the options object without
            // going through ConfigureJobRetention, then expose the retention options for the sweeper.
            optionInstance.JobRetention.Validate();
            services.AddSingleton(optionInstance.JobRetention);

            // Promises come from options.ConfigurePromises and from MapTicker(...).Promise(...), which registers
            // its definitions directly. The service is resolvable on every host so dashboards read stored results.
            optionInstance.Promises.Validate();
            services.AddSingleton(optionInstance.Promises);
            foreach (var definition in optionInstance.Promises.Definitions)
                services.AddSingleton(definition);
            services.TryAddSingleton<TickerQEventPublisher>();
            services.AddSingleton<ITickerPromiseService, TickerPromiseService<TTimeTicker, TCronTicker>>();

            // Register AFTER initializer and scheduler to ensure it runs last
            services.AddHostedService<TickerQStartupValidator>();
            services.AddHostedService<TickerQPromiseStartupValidator>();
            // Registered last so it stops first, before the scheduler drains.
            if (optionInstance.RegisterBackgroundServices)
                services.AddHostedService<TickerQPromiseBackgroundService>();

            // A design-time tool that starts the host (dotnet-getdocument) must not run startup I/O.
            if (hostedServicesBefore != null)
                DesignTimeHost.SuppressHostedServices(services, hostedServicesBefore, DesignTimeHost.ToolName);

            return services;
        }

        /// <summary>
        /// Initializes TickerQ for generic host applications (Console, MAUI, WPF, Worker Services, etc.).
        ///
        /// This method configures middleware and scheduler settings. All I/O-bound
        /// initialization (function discovery, database seeding, external provider startup)
        /// is deferred to <see cref="TickerQInitializerHostedService"/> which runs when
        /// the host starts. This means design-time tools that build the host without
        /// starting it (OpenAPI generators, EF migration tools, etc.) will not trigger
        /// database operations.
        /// </summary>
        public static IHost UseTickerQ(this IHost host, TickerQStartMode qStartMode = TickerQStartMode.Immediate)
        {
            var serviceProvider = host.Services;
            var tickerExecutionContext = serviceProvider.GetService<TickerExecutionContext>();
            var notificationHubSender = serviceProvider.GetService<ITickerQNotificationHubSender>();
            var backgroundScheduler = serviceProvider.GetService<TickerQSchedulerBackgroundService>();

            // Signal the initializer hosted service that UseTickerQ was called,
            // so it should perform startup I/O when the host starts.
            var initializer = serviceProvider.GetService<TickerQInitializerHostedService>();
            if (initializer != null)
                initializer.InitializationRequested = true;

            // If background services are registered, configure them
            if (backgroundScheduler != null)
            {
                backgroundScheduler.SkipFirstRun = qStartMode == TickerQStartMode.Manual;

                tickerExecutionContext.NotifyCoreAction += (value, type) =>
                {
                    if (type == CoreNotifyActionType.NotifyHostExceptionMessage)
                    {
                        notificationHubSender.UpdateHostException((string)value);
                        tickerExecutionContext.LastHostExceptionMessage = (string)value;
                    }
                    else if (type == CoreNotifyActionType.NotifyNextOccurence)
                        notificationHubSender.UpdateNextOccurrence(value is DateTime dt ? dt : null);
                    else if (type == CoreNotifyActionType.NotifyHostStatus)
                        notificationHubSender.UpdateHostStatus(value is bool b && b);
                    else if (type == CoreNotifyActionType.NotifyThreadCount)
                        notificationHubSender.UpdateActiveThreads((string)value);
                };
            }
            // If background services are not registered (due to DisableBackgroundServices()),
            // silently skip background service configuration. This is expected behavior.

            if (tickerExecutionContext?.DashboardApplicationAction != null)
            {
                // Cast object back to IApplicationBuilder for Dashboard middleware
                tickerExecutionContext.DashboardApplicationAction(host);
                tickerExecutionContext.DashboardApplicationAction = null;
            }

            return host;
        }

        private sealed class QueueOnlyFunctionRegistryReadiness
        {
            private readonly IServiceProvider _serviceProvider;
            private readonly object _gate = new();
            private bool _built;

            public QueueOnlyFunctionRegistryReadiness(IServiceProvider serviceProvider)
                => _serviceProvider = serviceProvider;

            public void EnsureBuilt()
            {
                lock (_gate)
                {
                    if (_built)
                        return;

                    var configuration = _serviceProvider.GetService<IConfiguration>();
                    if (configuration != null)
                        TickerFunctionProvider.UpdateCronExpressionsFromIConfiguration(configuration);
                    TickerFunctionProvider.Build();
                    _built = true;
                }
            }
        }
    }
}
