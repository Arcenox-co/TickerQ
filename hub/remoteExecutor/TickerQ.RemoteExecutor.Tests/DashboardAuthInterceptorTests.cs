using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using TickerQ.RemoteExecutor.GrpcServices;
using TickerQ.RemoteExecutor.WorkerStream;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Models;
using Xunit;

namespace TickerQ.RemoteExecutor.Tests;

public sealed class DashboardAuthInterceptorTests
{
    private const string Method = "/test.Management/Check";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task MissingHubSecretRejectsCallBeforeHandler(string? secret)
    {
        var interceptor = new DashboardAuthInterceptor(new TickerQRemoteExecutionOptions { WebHookSignature = secret });
        await AssertRejected(interceptor, new Metadata());
    }

    [Fact]
    public async Task CallsUseTheCurrentHubSecretAndRequireValidHeaders()
    {
        var options = new TickerQRemoteExecutionOptions();
        var interceptor = new DashboardAuthInterceptor(options);
        var first = SignedHeaders("first");
        await AssertRejected(interceptor, first);
        options.WebHookSignature = "first";
        await AssertRejected(interceptor, new Metadata());
        await AssertRejected(interceptor, SignedHeaders("wrong"));
        await AssertRejected(interceptor, SignedHeaders("first", long.MinValue));
        Assert.Equal("ok", await interceptor.UnaryServerHandler("ok", Context(first), (request, _) => Task.FromResult(request)));

        options.WebHookSignature = "second";
        await AssertRejected(interceptor, first);
        var current = SignedHeaders("second");
        Assert.Equal("ok", await interceptor.UnaryServerHandler("ok", Context(current), (request, _) => Task.FromResult(request)));
        options.WebHookSignature = null;
        await AssertRejected(interceptor, current);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void BothRegistrationPathsProtectOnlyManagementServices(bool executor, bool dashboard)
    {
        var builder = new TickerOptionsBuilder<TimeTickerEntity, CronTickerEntity>(new TickerExecutionContext(), new SchedulerOptionsBuilder());
        if (executor) builder.AddTickerRemoteExecutor(o => o.SetApiKey("test-key"));
        if (dashboard) builder.AddTickerDashboardGrpc();
        var host = WebApplication.CreateBuilder();
        builder.ExternalProviderConfigServiceAction(host.Services);
        using var app = host.Build();
        app.MapTickerQDashboardGrpc();
        var provider = app.Services;

        InterceptorCollection Interceptors<T>() where T : class =>
            provider.GetRequiredService<IOptions<GrpcServiceOptions<T>>>().Value.Interceptors;

        Assert.Equal(typeof(DashboardAuthInterceptor), Assert.Single(Interceptors<DashboardGrpcService<TimeTickerEntity, CronTickerEntity>>()).Type);
        Assert.Equal(typeof(DashboardAuthInterceptor), Assert.Single(Interceptors<DashboardOperationGrpcService<TimeTickerEntity, CronTickerEntity>>()).Type);
        Assert.Equal(typeof(DashboardAuthInterceptor), Assert.Single(Interceptors<HubWebhookGrpcService>()).Type);
        Assert.Empty(Interceptors<SchedulerWorkerServiceImpl<TimeTickerEntity, CronTickerEntity>>());
        Assert.Empty(provider.GetRequiredService<IOptions<GrpcServiceOptions>>().Value.Interceptors);
    }

    [Fact]
    public void ManualMappingRequiresAuthenticationConfiguration()
    {
        var services = new ServiceCollection();
        services.AddGrpc();
        using var provider = services.BuildServiceProvider();
        var endpoints = Substitute.For<IEndpointRouteBuilder>();
        endpoints.ServiceProvider.Returns(provider);
        var error = Assert.Throws<InvalidOperationException>(() => endpoints.MapTickerQDashboardGrpc());
        Assert.Contains("AddTickerDashboardGrpc", error.Message);
    }

    private static async Task AssertRejected(DashboardAuthInterceptor interceptor, Metadata headers)
    {
        var error = await Assert.ThrowsAsync<RpcException>(() => interceptor.UnaryServerHandler<string, string>(
            "test", Context(headers), (_, _) => throw new InvalidOperationException("Unauthorized call reached the handler.")));
        Assert.Equal(StatusCode.Unauthenticated, error.StatusCode);
    }

    private static ServerCallContext Context(Metadata headers)
    {
        var context = Substitute.For<ServerCallContext>();
        context.Method.Returns(Method);
        context.RequestHeaders.Returns(headers);
        return context;
    }

    private static Metadata SignedHeaders(string secret, long? time = null)
    {
        var timestamp = (time ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture);
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(Method + "\n" + timestamp));
        return new Metadata { { "x-tickerq-timestamp", timestamp }, { "x-tickerq-signature", Convert.ToBase64String(signature) } };
    }
}
