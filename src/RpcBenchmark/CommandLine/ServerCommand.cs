using System.ComponentModel;
using System.Diagnostics;
using System.Security.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ookii.CommandLine;
using Ookii.CommandLine.Commands;
using Samples.RpcBenchmark.Server;
using ActualLab.Rpc;
using ActualLab.Rpc.Server;

namespace Samples.RpcBenchmark;

[GeneratedParser]
[Command]
[Description("Starts the server part of this benchmark.")]
public partial class ServerCommand : BenchmarkCommandBase
{
    [CommandLineArgument(IsPositional = true, IsRequired = false)]
    [Description("The URL to bind to.")]
    public string Url { get; set; } = DefaultUrl;

    public override async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        Url = NormalizeUrl(Url);
        var (transport, format) = ParseSerializationFormat();
        SystemSettings.Apply(MinWorkerThreads, MinIOThreads, transport, format);
        var http2Url = GetHttp2Url(Url);
        var http2Port = new Uri(http2Url).Port;
        var hasHttp2Url = !string.Equals(http2Url, Url, StringComparison.Ordinal);
        WriteLine(hasHttp2Url
            ? $"Starting server @ {Url} (HTTP/1.1) and {http2Url} (HTTP/2), no TLS"
            : $"Starting server @ {Url}");

        var builder = WebApplication.CreateBuilder();
        WebApplication app;

        // Configure services
        try {
            builder.Logging.ClearProviders();
            if (Debugger.IsAttached)
                builder.Logging.AddDebug().SetMinimumLevel(LogLevel.Debug);

            // Core services
            var services = builder.Services;
            services.AddSignalR(hub => {
                hub.MaximumParallelInvocationsPerClient = 1000; // Can't be too high, otherwise SignalR fails!
                hub.DisableImplicitFromServicesParameters = true;
            }).Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHubProtocol, MessagePackV4HubProtocol>());
            var rpc = services.AddRpc().UseBenchmarkWireFormats();
            rpc.AddWebSocketServer();
            rpc.AddHttpServer();
            services.AddGrpc(o => o.IgnoreUnknownServices = true);
            // MagicOnion is built on MessagePack v3, which can't run next to Fusion's MessagePack v4
            // services.AddMagicOnion();
            services.Configure<RouteOptions>(c => c.SuppressCheckForUnhandledSecurityMetadata = true);

            // Benchmark services
            services.AddSingleton<TestService>();
            services.AddSingleton<JsonRpcTestService>();
            rpc.AddServer<ITestService, TestService>();

            // Kestrel
            builder.WebHost.ConfigureKestrel(kestrel => {
                kestrel.AddServerHeader = false;
                kestrel.ConfigureEndpointDefaults(listen => {
                    if (!hasHttp2Url)
                        listen.Protocols = HttpProtocols.Http1 | HttpProtocols.Http2;
                    else if (listen.IPEndPoint?.Port == http2Port)
                        listen.Protocols = HttpProtocols.Http2;
                    else
                        listen.Protocols = HttpProtocols.Http1;
                });
                var limits = kestrel.Limits;
                limits.MaxConcurrentConnections = 20_000;
                limits.MaxConcurrentUpgradedConnections = 20_000;
                kestrel.AddServerHeader = false;
                kestrel.ConfigureHttpsDefaults(https => {
                    https.AllowAnyClientCertificate();
                    https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                    https.HandshakeTimeout = TimeSpan.FromSeconds(30);
                });
                var http2 = limits.Http2;
                http2.InitialConnectionWindowSize = 10 * 1024 * 1024;
                http2.InitialStreamWindowSize = 10 * 768 * 1024;
                http2.MaxStreamsPerConnection = 20_000;
            });
            app = builder.Build();

        }
        catch (Exception error) {
            await Error.WriteLineAsync($"WebApplication build failed: {error.Message}");
            return 1;
        }

        // Configure app
        await using var _ = app.ConfigureAwait(false);
        try {
            // Map services
            app.UseWebSockets();
            app.UseMiddleware<AppServicesMiddleware>();
            app.MapRpcWebSocketServer();
            app.MapRpcHttpServer();
            // app.UseGrpcWeb(new GrpcWebOptions { DefaultEnabled = true });
            app.MapGrpcService<GrpcTestService>();
            app.MapHub<TestHub>("hubs/testService", o => {
                o.Transports = HttpTransportType.WebSockets;
                o.AllowStatefulReconnects = false;
            });
            // app.MapMagicOnionService();
            // There is a bug in MO that triggers "Ambiguous match found for MapGrpcService" error
            // due to new overloads of MapGrpcService method in .NET 10.
            // We fix it by manually registering MagicOnion service on the next line.
            // app.MapGrpcServiceFixed<MagicOnionTestService>();
            app.MapStreamJsonRpcService<JsonRpcTestService>("stream-json-rpc");
            app.MapTestService<TestService>("/api/testService");
            app.MapGet("/gc-collect", async () => {
                for (var i = 0; i < 3; i++) {
                    GC.Collect();
                    await Task.Delay(25);
                }
                return Microsoft.AspNetCore.Http.Results.Ok();
            });
            app.Urls.Add(Url);
            if (hasHttp2Url)
                app.Urls.Add(http2Url);
        }
        catch (Exception error) {
            await Error.WriteLineAsync($"WebApplication configuration failed: {error}");
            return 1;
        }

        // Run app
        try {
            await app.RunAsync().WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) {
            await Error.WriteLineAsync($"Server failed: {error.Message}");
            return 1;
        }
        return 0;
    }
}
