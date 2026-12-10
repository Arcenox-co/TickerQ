using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TickerQ.Dashboard.Authentication;
using TickerQ.Dashboard.Hubs;
using TickerQ.Dashboard.Infrastructure.Metrics;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Models;

namespace TickerQ.Tests;

public sealed class DashboardNotificationHubSenderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DashboardGroup_AdmitsConnectionOnlyAfterSuccessfulAuthentication(bool succeeds)
    {
        var httpContext = new DefaultHttpContext();
        var httpFeature = Substitute.For<IHttpContextFeature>();
        httpFeature.HttpContext.Returns(httpContext);
        var features = new FeatureCollection();
        features.Set(httpFeature);
        var caller = Substitute.For<HubCallerContext>();
        caller.Features.Returns(features);
        caller.Items.Returns(new Dictionary<object, object?>());
        caller.ConnectionId.Returns("test-connection");
        var groups = Substitute.For<IGroupManager>();
        var auth = Substitute.For<IAuthService>();
        var pending = new TaskCompletionSource<AuthResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        auth.AuthenticateAsync(httpContext).Returns(pending.Task);
        using var hub = new TickerQNotificationHub(NullLogger<TickerQNotificationHub>.Instance,
            auth, Substitute.For<ITickerQDashboardMetrics>()) { Context = caller, Groups = groups };

        var connecting = hub.OnConnectedAsync();
        Assert.False(connecting.IsCompleted);
        await groups.DidNotReceiveWithAnyArgs().AddToGroupAsync(default!, default!, default);

        pending.SetResult(succeeds ? AuthResult.Success() : AuthResult.Failure());
        await connecting;

        if (succeeds)
        {
            await groups.Received(1).AddToGroupAsync("test-connection",
                TickerQNotificationHub.DashboardGroup, caller.ConnectionAborted);
            caller.DidNotReceive().Abort();
        }
        else
        {
            await groups.DidNotReceiveWithAnyArgs().AddToGroupAsync(default!, default!, default);
            caller.Received(1).Abort();
        }
    }

    [Fact]
    public async Task HostException_SendsOnlyAStatusHintToDashboardGroup()
    {
        var (context, proxy) = CreateHubContext();
        using var sender = new TickerQNotificationHubSender(
            context, NullLogger<TickerQNotificationHubSender>.Instance);

        sender.UpdateHostException("test provider diagnostic");

        await proxy.Received(1).SendCoreAsync("UpdateHostExceptionNotification",
            Arg.Is<object?[]>(args => ((JsonElement)args.Single()!).GetString() == "Check the scheduler host status for details."),
            Arg.Any<CancellationToken>());
        _ = context.Clients.DidNotReceive().All;
    }

    [Fact]
    public async Task SendFailure_IsBestEffortAndDoesNotEscapeIntoSchedulerOperations()
    {
        var (context, proxy) = CreateHubContext();
        proxy.SendCoreAsync(
                Arg.Any<string>(), Arg.Any<object?[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("backplane unavailable")));
        using var sender = new TickerQNotificationHubSender(
            context, NullLogger<TickerQNotificationHubSender>.Instance);

        var exception = await Record.ExceptionAsync(() => sender.AddTimeTickerNotifyAsync(Guid.NewGuid()));

        Assert.Null(exception);
    }

    [Fact]
    public async Task Dispose_StopsNewNotificationsAndMakesFinalExecutionUpdatesHarmless()
    {
        var (context, proxy) = CreateHubContext();
        var sender = new TickerQNotificationHubSender(
            context, NullLogger<TickerQNotificationHubSender>.Instance);
        sender.Dispose();

        await sender.AddTimeTickerNotifyAsync(Guid.NewGuid());
        await sender.UpdateTimeTickerFromInternalFunctionContext<TimeTickerEntity>(
            new InternalFunctionContext { TickerId = Guid.NewGuid() });

        await proxy.DidNotReceiveWithAnyArgs()
            .SendCoreAsync(default!, default!, default);
    }

    [Fact]
    public async Task ClearingNextOccurrence_StillInvalidatesConnectedDashboards()
    {
        var (context, proxy) = CreateHubContext();
        using var sender = new TickerQNotificationHubSender(
            context, NullLogger<TickerQNotificationHubSender>.Instance);

        sender.UpdateNextOccurrence(null);

        await proxy.Received(1).SendCoreAsync(
            "GetNextOccurrenceNotification",
            Arg.Is<object?[]>(args => args.Length == 1),
            Arg.Any<CancellationToken>());
    }

    private static (IHubContext<TickerQNotificationHub> Context, IClientProxy Proxy) CreateHubContext()
    {
        var context = Substitute.For<IHubContext<TickerQNotificationHub>>();
        var clients = Substitute.For<IHubClients>();
        var proxy = Substitute.For<IClientProxy>();
        context.Clients.Returns(clients);
        clients.Group(TickerQNotificationHub.DashboardGroup).Returns(proxy);
        proxy.SendCoreAsync(
                Arg.Any<string>(), Arg.Any<object?[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        return (context, proxy);
    }
}
