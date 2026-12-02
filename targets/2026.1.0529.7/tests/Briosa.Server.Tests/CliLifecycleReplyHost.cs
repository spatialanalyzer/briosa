using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using Briosa.Cli.CommandLine;
using Briosa.Cli.Engine;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Briosa.Server.Tests;

// Carries recorded coordinator replies through a fresh transport. This lets CLI
// and MCP see the same evidence without repeating a change on the fake process.
// A typed cancellation fixture here is a delivered trailer, never a simulation
// of a remote caller whose own cancellation or deadline won.
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task",
    Justification = "Tests retain xUnit synchronization behavior.")]
internal static class CliLifecycleReplyHost
{
    public static Task<GrpcTestHost> StartAsync(CliLifecycleReply reply) => GrpcTestHost.StartAsync(services =>
        {
            services.AddSingleton(new ReplyDiscovery());
            services.AddSingleton(new ApplicationReplyService(reply));
            services.AddSingleton(new SdkReplyService(reply));
        }, app =>
        {
            app.MapGrpcService<ReplyDiscovery>();
            app.MapGrpcService<ApplicationReplyService>();
            app.MapGrpcService<SdkReplyService>();
        });

    public static async Task<(int ExitCode, JsonObject Result, string Error)> CliAsync(string endpoint, string grant,
        string command, string? generationOption, int generation)
    {
        using var output = new MemoryStream();
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string[] pin = generationOption is null ? [] : [generationOption, generation.ToString(CultureInfo.InvariantCulture)];
        var exitCode = await CliApplication.RunAsync(["lifecycle", command, "--allow", grant, "--endpoint", endpoint, .. pin],
            new CliHost(output, error, BridgeEnvironment.Default), timeout.Token);
        return (exitCode, JsonNode.Parse(output.ToArray())!.AsObject(), error.ToString());
    }

    public static async Task<(JsonObject Result, bool IsError, string Error)> McpAsync(string endpoint, string grant,
        string tool, string? generationArgument, int generation)
    {
        var input = new Pipe();
        var output = new Pipe();
        using var clock = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        await using var inputStream = input.Reader.AsStream();
        await using var outputStream = output.Writer.AsStream();
        using var reader = new StreamReader(output.Reader.AsStream());
        await using var writer = new StreamWriter(input.Writer.AsStream(), new UTF8Encoding(false));
        var host = new CliHost(outputStream, error, BridgeEnvironment.Default) { OpenStandardInput = () => inputStream };
        var running = CliApplication.RunAsync(["mcp", "--allow", grant, "--endpoint", endpoint], host, clock.Token);
        try
        {
            _ = await ExchangeAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"coordinator-reply-test","version":"1"}}}""");
            await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            if (generationArgument is not null)
            {
                var status = await ExchangeAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"briosa_lifecycle_status","arguments":{}}}""");
                Assert.Equal("succeeded", status["structuredContent"]!["outcome"]!.GetValue<string>());
            }

            var arguments = generationArgument is null ? new JsonObject() : new JsonObject { [generationArgument] = generation };
            var result = await ExchangeAsync($$"""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"{{tool}}","arguments":{{arguments.ToJsonString()}} } }""");
            await writer.DisposeAsync();
            Assert.Equal(0, await running.WaitAsync(clock.Token));
            return (result["structuredContent"]!.AsObject(), result["isError"]!.GetValue<bool>(), error.ToString());
        }
        finally
        {
            await clock.CancelAsync();
            await running.WaitAsync(TimeSpan.FromSeconds(5));
        }

        async Task SendAsync(string message)
        {
            await writer.WriteLineAsync(message.AsMemory(), clock.Token);
            await writer.FlushAsync(clock.Token);
        }

        async Task<JsonObject> ExchangeAsync(string message)
        {
            await SendAsync(message);
            var line = await reader.ReadLineAsync(clock.Token);
            Assert.NotNull(line);
            var reply = JsonNode.Parse(line)!.AsObject();
            Assert.Null(reply["error"]);
            return reply["result"]!.AsObject();
        }
    }

    internal sealed class ReplyDiscovery : DiscoveryService.DiscoveryServiceBase
    {
        public override Task<GetServerInfoResponse> GetServerInfo(GetServerInfoRequest request, ServerCallContext context) =>
            Task.FromResult(new GetServerInfoResponse
            {
                Version = new VersionCoordinates
                {
                    BriosaVersion = "0.10.2",
                    SpatialAnalyzerTarget = BridgeContract.SpatialAnalyzerTarget,
                    ProtocolPackage = BridgeContract.ProtocolPackage
                },
                Compatibility = new CompatibilityContract
                {
                    Major = BridgeContract.CompatibilityMajor,
                    Revision = BridgeContract.MinimumExecutionRevision
                }
            });

        public override Task<ListCapabilitiesResponse> ListCapabilities(ListCapabilitiesRequest request, ServerCallContext context) =>
            Task.FromResult(new ListCapabilitiesResponse
            {
                SpatialAnalyzerTarget = BridgeContract.SpatialAnalyzerTarget,
                ProtocolPackage = BridgeContract.ProtocolPackage
            });
    }

    internal sealed class ApplicationReplyService(CliLifecycleReply reply) : SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleBase
    {
        public override Task<LaunchSpatialAnalyzerResponse> LaunchSpatialAnalyzer(LaunchSpatialAnalyzerRequest request,
            ServerCallContext context)
        {
            reply.Arrivals.Enqueue(context.Method);
            Assert.Equal(LaunchSpatialAnalyzerRequest.InitialContentOneofCase.None, request.InitialContentCase);
            throw reply.ErrorFor(context.Method);
        }

        public override Task<CloseOwnedSpatialAnalyzerResponse> CloseOwnedSpatialAnalyzer(CloseOwnedSpatialAnalyzerRequest request,
            ServerCallContext context)
        {
            reply.Arrivals.Enqueue(context.Method);
            Assert.Equal(reply.Generation, request.ExpectedApplicationGeneration);
            throw reply.ErrorFor(context.Method);
        }

        public override Task<GetSpatialAnalyzerStateResponse> GetSpatialAnalyzerState(GetSpatialAnalyzerStateRequest request,
            ServerCallContext context) => Task.FromResult(new GetSpatialAnalyzerStateResponse
        {
            State = new SpatialAnalyzerLifecycleState
            {
                ApplicationState = SpatialAnalyzerApplicationState.Running,
                Ownership = SpatialAnalyzerOwnership.ServerLaunched,
                ApplicationGeneration = int.Max(1, reply.Generation),
                StateRevision = 1,
                DiagnosticCode = "spatial-analyzer-running"
            }
        });
    }

    internal sealed class SdkReplyService(CliLifecycleReply reply) : SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleBase
    {
        public override Task<GetSpatialAnalyzerSdkStateResponse> GetSpatialAnalyzerSdkState(GetSpatialAnalyzerSdkStateRequest request,
            ServerCallContext context) => Task.FromResult(new GetSpatialAnalyzerSdkStateResponse
        {
            State = reply.BeforeSdk ?? new SpatialAnalyzerSdkLifecycleState
            {
                SdkState = SpatialAnalyzerSdkState.Stopped, StateRevision = 1,
                RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired,
                ConnectionState = SpatialAnalyzerConnectionState.Disconnected,
                ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.Unverified
            }
        });

        public override Task<StartSpatialAnalyzerSdkResponse> StartSpatialAnalyzerSdk(StartSpatialAnalyzerSdkRequest request,
            ServerCallContext context)
        {
            reply.Arrivals.Enqueue(context.Method);
            throw reply.ErrorFor(context.Method);
        }

        public override Task<ConnectToSpatialAnalyzerResponse> ConnectToSpatialAnalyzer(ConnectToSpatialAnalyzerRequest request,
            ServerCallContext context)
        {
            reply.Arrivals.Enqueue(context.Method);
            throw ErrorFor(context, request.ExpectedSdkGeneration);
        }

        public override Task<ReconnectToSpatialAnalyzerResponse> ReconnectToSpatialAnalyzer(ReconnectToSpatialAnalyzerRequest request,
            ServerCallContext context)
        {
            reply.Arrivals.Enqueue(context.Method);
            throw ErrorFor(context, request.ExpectedSdkGeneration);
        }

        public override Task<RecoverSpatialAnalyzerSdkResponse> RecoverSpatialAnalyzerSdk(RecoverSpatialAnalyzerSdkRequest request,
            ServerCallContext context)
        {
            reply.Arrivals.Enqueue(context.Method);
            Assert.Equal(SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay, request.Mode);
            throw ErrorFor(context, request.ExpectedSdkGeneration);
        }

        public override Task<StopSpatialAnalyzerSdkResponse> StopSpatialAnalyzerSdk(StopSpatialAnalyzerSdkRequest request,
            ServerCallContext context)
        {
            reply.Arrivals.Enqueue(context.Method);
            throw ErrorFor(context, request.ExpectedSdkGeneration);
        }

        private RpcException ErrorFor(ServerCallContext context, int generation)
        {
            Assert.Equal(reply.Generation, generation);
            return reply.ErrorFor(context.Method);
        }
    }
}

internal sealed record CliLifecycleReply(string Method, int Generation, Status Status, Metadata Trailers,
    SpatialAnalyzerSdkLifecycleState? BeforeSdk = null)
{
    // Record each arrival at handler entry so a failed expectation cannot hide it from the test.
    public ConcurrentQueue<string> Arrivals { get; } = new();

    public RpcException ErrorFor(string method)
    {
        Assert.Equal(Method, method);
        return new RpcException(Status, Trailers);
    }
}
