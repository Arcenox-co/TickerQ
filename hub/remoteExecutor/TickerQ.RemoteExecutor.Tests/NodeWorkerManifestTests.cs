using System.Text.Json;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using TickerQ.RemoteExecutor.WorkerStream;
using TickerQ.RemoteExecutor.TunnelClient;
using TickerQ.Utilities;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.DashboardDtos;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models;
using NSubstitute;
using Xunit;

namespace TickerQ.RemoteExecutor.Tests;

public sealed class NodeWorkerManifestTests
{
    private const string Key = "direct-node-worker-test-key-0123456789";

    [Fact]
    public async Task DirectWorkers_PublishTheirRuntimeAndDoNotConflateSameNamedFunctions()
    {
        var options = new TickerQRemoteExecutionOptions { DirectNodeWorkers = new NodeWorkerOptions().SetApiKey(Key) };
        var registry = new NodeWorkerManifestRegistry(options.DirectNodeWorkers,
            new RemoteFunctionsSyncService(options, (_, _) => Task.CompletedTask, capabilities: new(true, true)), new(true, true));
        await registry.Register(Manifest("billing", "Report"), default, "10.0", "dotnet");
        await registry.Register(Manifest("orders", "Report"), default, "24.0");
        await registry.Register(Manifest("analytics", "Report"), default, "3.12", "python");

        var descriptors = TickerFunctionProvider.Snapshot.Descriptors;
        Assert.Equal("dotnet", descriptors["Report@billing"].RemoteOrigin.Runtime);
        Assert.Equal("nodejs", descriptors["Report@orders"].RemoteOrigin.Runtime);
        Assert.Equal("python", descriptors["Report@analytics"].RemoteOrigin.Runtime);
        Assert.Equal("python", registry.GetWorkers().Single(w => w.Name == "analytics").Runtime);
        Assert.Equal("dotnet", registry.GetWorkers().Single(w => w.Name == "billing").Runtime);
        Assert.Equal(StatusCode.InvalidArgument, (await Assert.ThrowsAsync<RpcException>(
            () => registry.Register(Manifest("unknown", "Report"), default, "", "other"))).StatusCode);
    }

    [Fact]
    public async Task Registration_PreservesResultContracts_AndRejectsTamperedFingerprints()
    {
        var contract = new TickerResultContract("Report", schemaJson: "{\"type\":\"object\"}");
        var sync = new RemoteFunctionsSyncService(new TickerQRemoteExecutionOptions(), (_, _) => Task.CompletedTask, capabilities: new(true, true));
        var registry = new NodeWorkerManifestRegistry(new NodeWorkerOptions().SetApiKey(Key), sync, new(true, true));
        byte[] ManifestWithResult(string fingerprint) => JsonSerializer.SerializeToUtf8Bytes(new
        {
            nodeName = "results", nodeEpoch = Guid.NewGuid(), functions = new[] { new
            {
                functionName = "Report", taskPriority = 2, contractVersion = 1,
                resultContract = new { typeName = contract.TypeName, mediaType = contract.MediaType,
                    schemaDialect = contract.SchemaDialect, schemaJson = contract.Schema!.Value.GetRawText(), fingerprint }
            } }
        });
        await registry.Register(ManifestWithResult(contract.Fingerprint), default);
        await registry.Register(Manifest("second", "Job"), default);
        Assert.Equal(contract.Fingerprint, TickerFunctionProvider.Snapshot.Descriptors["Report@results"].Result.Fingerprint);
        Assert.Equal(StatusCode.InvalidArgument,
            (await Assert.ThrowsAsync<RpcException>(() => registry.Register(ManifestWithResult("tampered"), default))).StatusCode);
        Assert.Equal(contract.Fingerprint, TickerFunctionProvider.Snapshot.Descriptors["Report@results"].Result.Fingerprint);
    }

    [Fact]
    public async Task Registration_PreservesOtherWorkers_AndDoesNotRewriteStartupSeeds()
    {
        var options = new NodeWorkerOptions().SetApiKey(Key);
        var sync = new RemoteFunctionsSyncService(new TickerQRemoteExecutionOptions(),
            (_, _) => throw new InvalidOperationException("Runtime registration must not rewrite the startup manifest."),
            capabilities: new RemoteExecutorPersistenceCapabilities(true, true));
        var registry = new NodeWorkerManifestRegistry(options, sync, new(true, true));
        await registry.Register(Manifest("node-a", "First"), default);
        await registry.Register(Manifest("node-b", "Other"), default);
        await registry.Register(Manifest("node-a", "Replacement"), default);
        Assert.Contains("Replacement@node-a", TickerFunctionProvider.Snapshot.Functions.Keys);
        Assert.Contains("Other@node-b", TickerFunctionProvider.Snapshot.Functions.Keys);
        Assert.DoesNotContain("First@node-a", TickerFunctionProvider.Snapshot.Functions.Keys);
    }

    [Fact]
    public async Task Registration_RejectsUnsupportedPersistenceAndInvalidManifest()
    {
        var options = new NodeWorkerOptions().SetApiKey(Key);
        var sync = new RemoteFunctionsSyncService(new TickerQRemoteExecutionOptions(), (_, _) => Task.CompletedTask, capabilities: new(true, true));
        var unsupported = new NodeWorkerManifestRegistry(options, sync, new(false, false));
        Assert.Equal(StatusCode.FailedPrecondition, (await Assert.ThrowsAsync<RpcException>(() => unsupported.Register(Manifest("worker", "Job"), default))).StatusCode);
        var registry = new NodeWorkerManifestRegistry(options, sync, new(true, true));
        Assert.Equal(StatusCode.InvalidArgument, (await Assert.ThrowsAsync<RpcException>(() => registry.Register(Manifest("spoof@worker", "Job"), default))).StatusCode);
        options.MaxNodes = 1;
        await registry.Register(Manifest("worker", "Job"), default);
        Assert.Equal(StatusCode.ResourceExhausted, (await Assert.ThrowsAsync<RpcException>(() => registry.Register(Manifest("overflow", "Job"), default))).StatusCode);
    }

    [Fact]
    public async Task SameNamedFunctionsPublishDistinctWorkerOrigins()
    {
        var sync = new RemoteFunctionsSyncService(new TickerQRemoteExecutionOptions(), (_, _) => Task.CompletedTask, capabilities: new(true, true));
        var registry = new NodeWorkerManifestRegistry(new NodeWorkerOptions().SetApiKey(Key), sync, new(true, true));
        foreach (var worker in new[] { "orders", "reports" })
            await registry.Register(Manifest(worker, "SendEmail"), default);

        foreach (var worker in new[] { "orders", "reports" })
        {
            var origin = TickerFunctionProvider.Snapshot.Descriptors[$"SendEmail@{worker}"].RemoteOrigin;
            Assert.Equal(("SendEmail", worker, "nodejs"), (origin.Name, origin.Worker, origin.Runtime));
        }
    }

    [Fact]
    public async Task ClusterPresence_UsesServerHeartbeatsAndIsolatesReplacementStreams()
    {
        var registry = new NodeWorkerManifestRegistry(new NodeWorkerOptions().SetApiKey(Key),
            new RemoteFunctionsSyncService(new TickerQRemoteExecutionOptions(), (_, _) => Task.CompletedTask, capabilities: new(true, true)), new(true, true));
        var now = DateTime.UtcNow;
        var first = await registry.Register(Manifest("worker", "First"), default);
        first.Connected(now);
        first.Heartbeat(new TickerQ.Worker.V1.Heartbeat { UnixMs = 1, ActiveJobs = 2, QueuedJobs = 3 }, now);
        var online = Assert.Single(registry.GetWorkers());
        Assert.Equal(2, online.ActiveJobs);
        Assert.Equal(3, online.QueuedJobs);
        Assert.Equal(now, online.LastHeartbeat);
        Assert.Equal(NodeHealthStatus.Degraded, first.Snapshot(now.AddSeconds(40)).HealthStatus);
        Assert.Null(first.Snapshot(now.AddSeconds(40)).ActiveJobs);
        Assert.Equal(NodeHealthStatus.Down, first.Snapshot(now.AddMinutes(2)).HealthStatus);

        var replacement = await registry.Register(Manifest("worker", "Next"), default, "24.0.0");
        replacement.Connected(now);
        first.Disconnected();
        var latest = Assert.Single(registry.GetWorkers());
        Assert.Equal(NodeHealthStatus.Healthy, latest.HealthStatus);
        Assert.Equal("24.0.0", latest.RuntimeVersion);
        Assert.Null(latest.ActiveJobs);
        Assert.Equal(new[] { "Next" }, registry.GetFunctions("WORKER"));
        replacement.Disconnected();
        Assert.Equal(NodeHealthStatus.Down, Assert.Single(registry.GetWorkers()).HealthStatus);
    }

    [Fact]
    public void DirectMode_DoesNotRegisterCloudTunnel_OrReplaceDashboardNotifications()
    {
        var builder = new TickerOptionsBuilder<TimeTickerEntity, CronTickerEntity>(new TickerExecutionContext(), new SchedulerOptionsBuilder());
        builder.AddNodeWorkers(o => o.SetApiKey(Key));
        var services = new ServiceCollection();
        var notifications = Substitute.For<ITickerQNotificationHubSender>();
        services.AddSingleton(notifications);
        builder.ExternalProviderConfigServiceAction(services);
        builder.DashboardServiceAction(services);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(TunnelClientHostedService));
        Assert.Same(notifications, services.Single(d => d.ServiceType == typeof(ITickerQNotificationHubSender)).ImplementationInstance);
    }

    [Fact]
    public void CredentialComparison_FailsClosed()
    {
        var options = new NodeWorkerOptions();
        Assert.False(options.Authenticate(Key));
        options.SetApiKey(Key);
        Assert.True(options.Authenticate(Key));
        Assert.False(options.Authenticate(Key + "x"));
        Assert.False(options.Authenticate(""));
        Assert.Throws<ArgumentException>(() => options.SetApiKey("short"));
    }

    [Fact]
    public void Named_credentials_rotate_and_revoke_only_the_affected_sessions()
    {
        var options = new NodeWorkerOptions().SetApiKey(Key)
            .SetWorkerKey("orders", Key + "-orders", WorkerPermissions.Schedule)
            .SetWorkerKey("reports", Key + "-reports", WorkerPermissions.ReadRequests);
        Assert.True(options.Authorize("orders", Key + "-orders", out var orders));
        Assert.True(options.Authorize("reports", Key + "-reports", out var reports));
        Assert.False(options.Authorize("orders", Key, out _));
        Assert.Throws<ArgumentException>(() => options.SetApiKey(Key + "-orders"));
        Assert.Throws<ArgumentException>(() => options.SetWorkerKey("other", Key + "-orders"));
        var original = options.SigningSecret("orders");
        using var disconnected = new CancellationTokenSource();
        using var registration = orders!.Lifetime.Token.Register(disconnected.Cancel);
        options.SetWorkerKey("orders", Key + "-rotated");
        Assert.True(disconnected.IsCancellationRequested);
        Assert.False(reports!.Lifetime.IsCancellationRequested);
        Assert.False(options.Authorize("orders", Key + "-orders", out _));
        Assert.True(options.Authorize("ORDERS", Key + "-rotated", out var rotated));
        Assert.Equal(WorkerPermissions.Execute, rotated!.Permissions);
        Assert.NotEqual(original, options.SigningSecret("orders"));
        options.RevokeWorker("orders");
        Assert.True(rotated.Lifetime.IsCancellationRequested);
        Assert.False(options.Authorize("orders", Key + "-rotated", out _));
        Assert.False(options.Authorize("orders", Key, out _));
        Assert.True(options.Authorize("reports", Key + "-reports", out _));
    }

    private static byte[] Manifest(string node, string function) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        nodeName = node, nodeEpoch = Guid.NewGuid(),
        functions = new[] { new { functionName = function, taskPriority = 2, contractVersion = 1 } }
    });
}
