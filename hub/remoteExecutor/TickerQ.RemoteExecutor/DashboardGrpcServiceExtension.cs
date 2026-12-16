using Grpc.AspNetCore.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TickerQ.RemoteExecutor.GrpcServices;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;

namespace TickerQ.RemoteExecutor;

/// <summary>
/// Standalone registration for the Hub dashboard gRPC service. Use alongside
/// <see cref="RemoteExecutionServiceExtension.AddTickerRemoteExecutor"/> — the
/// HMAC signature this dashboard validates against is auto-supplied by the Hub
/// at runtime (initial value via gRPC sync, rotations via tunnel push).
/// </summary>
public static class DashboardGrpcServiceExtension
{
    public static TickerOptionsBuilder<TimeTickerEntity, CronTickerEntity> AddTickerDashboardGrpc(
        this TickerOptionsBuilder<TimeTickerEntity, CronTickerEntity> tickerConfiguration)
        => AddTickerDashboardGrpc<TimeTickerEntity, CronTickerEntity>(tickerConfiguration);

    public static TickerOptionsBuilder<TTimeTicker, TCronTicker> AddTickerDashboardGrpc<TTimeTicker, TCronTicker>(
        this TickerOptionsBuilder<TTimeTicker, TCronTicker> tickerConfiguration)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        tickerConfiguration.ExternalProviderConfigServiceAction += services =>
        {
            // Ensure an options instance exists for the dashboard gRPC pipeline.
            // AddTickerRemoteExecutor (when wired) registers the same singleton
            // first; this branch only fires in the standalone-without-executor
            // case, which then has no Hub to source a signature from anyway.
            services.TryAddSingleton<TickerQRemoteExecutionOptions>();
            services.AddHubManagementGrpc<TTimeTicker, TCronTicker>();
        };

        return tickerConfiguration;
    }

    internal static void AddHubManagementGrpc<TTimeTicker, TCronTicker>(this IServiceCollection services)
        where TTimeTicker : TimeTickerEntity<TTimeTicker>, new()
        where TCronTicker : CronTickerEntity, new()
    {
        static void RequireSignature(GrpcServiceOptions options)
        {
            if (!options.Interceptors.Any(i => i.Type == typeof(DashboardAuthInterceptor)))
                options.Interceptors.Add<DashboardAuthInterceptor>();
        }

        services.AddGrpc()
            .AddServiceOptions<DashboardGrpcService<TTimeTicker, TCronTicker>>(RequireSignature)
            .AddServiceOptions<DashboardOperationGrpcService<TTimeTicker, TCronTicker>>(RequireSignature)
            .AddServiceOptions<HubWebhookGrpcService>(RequireSignature);
        services.TryAddSingleton<DashboardAuthInterceptor>();
        services.TryAddScoped<DashboardGrpcService<TTimeTicker, TCronTicker>>();
        services.TryAddScoped<DashboardOperationGrpcService<TTimeTicker, TCronTicker>>();
        services.TryAddScoped<HubWebhookGrpcService>();
    }
}
