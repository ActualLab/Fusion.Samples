using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ActualLab.RestEase;
using ActualLab.Rpc;
using ActualLab.Rpc.Clients;
using ActualLab.Rpc.Infrastructure;
using ActualLab.Rpc.WebSockets;

namespace Samples.RpcBenchmark.Client;

public sealed class ClientFactories
{
    public readonly string BaseUrl;
    public readonly string Http2Url;
    public readonly string RpcTransport;
    public readonly Func<ITestService> Rpc;
    public readonly Func<ITestService> SignalR;
    public readonly Func<ITestService> SignalRJson;
    public readonly Func<ITestService> StreamJsonRpc;
    public readonly Func<ITestService> MagicOnion;
    public readonly Func<ITestService> Grpc;
    public readonly Func<ITestService> Http;

    public (string Name, Func<ITestService> Factory) this[LibraryKind libraryKind]
        => libraryKind switch {
            LibraryKind.ActualLabRpc => ($"ActualLab.Rpc ({RpcTransport})", Rpc),
            LibraryKind.SignalR => ("SignalR", SignalR),
            LibraryKind.SignalRJson => ("SignalR (JSON)", SignalRJson),
            LibraryKind.StreamJsonRpc => ("StreamJsonRpc", StreamJsonRpc),
            LibraryKind.MagicOnion => ("MagicOnion", MagicOnion),
            LibraryKind.Grpc => ("gRPC", Grpc),
            LibraryKind.Http => ("HTTP", Http),
            _ => throw new ArgumentOutOfRangeException(nameof(libraryKind), libraryKind, null)
        };

    public ClientFactories(string baseUrl, string rpcTransport = "ws")
    {
        BaseUrl = baseUrl;
        Http2Url = BenchmarkCommandBase.GetHttp2Url(baseUrl);
        RpcTransport = rpcTransport;
        Rpc = CreateClientFactory<ITestService>();
        SignalR = CreateClientFactory<SignalRTestClient>();
        SignalRJson = CreateClientFactory<SignalRJsonTestClient>();
        StreamJsonRpc = CreateClientFactory<StreamJsonRpcTestClient>();
        // MagicOnion is built on MessagePack v3, which can't run next to Fusion's MessagePack v4
        // MagicOnion = CreateClientFactory<MagicOnionTestClient>();
        MagicOnion = () => throw new NotSupportedException("MagicOnion doesn't support MessagePack v4 yet.");
        Grpc = CreateClientFactory<GrpcTestClient>();
        Http = CreateClientFactory<HttpTestClient>();
    }

    // Private methods

    private HubConnection NewHubConnection(bool useMessagePack)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl($"{BaseUrl}hubs/testService", options => {
                options.Transports = HttpTransportType.WebSockets;
                options.HttpMessageHandlerFactory = _ => new SocketsHttpHandler() {
                    PooledConnectionLifetime = TimeSpan.FromDays(1),
                    EnableMultipleHttp2Connections = true,
                    MaxConnectionsPerServer = 20_000,
                    SslOptions = new SslClientAuthenticationOptions() {
                        RemoteCertificateValidationCallback = (_, _, _, _) => true,
                    },
                };
                options.WebSocketConfiguration = ws => {
                    ws.HttpVersion = HttpVersion.Version11;
                    ws.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
                    ws.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                };
            });
        if (useMessagePack)
            connection.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHubProtocol, MessagePackV4HubProtocol>());
        return connection.Build();
    }

    private Func<ITestService> CreateClientFactory<TClient>()
        where TClient : class, ITestService
    {
        var services = CreateBaseServiceCollection();
#if false
        services.AddLogging(logging => logging
            .AddDebug()
            .SetMinimumLevel(LogLevel.Debug)
            .AddFilter("Microsoft", LogLevel.Debug)
        );
#endif

        if (typeof(TClient) == typeof(ITestService))
            services.AddRpc().AddClient<ITestService>();
        else
            services.AddSingleton<TClient>();
        return () => {
            var c = services.BuildServiceProvider();
            var client = c.GetRequiredService<TClient>();
            ClientProviders.Add(client, c); // So the provider can be disposed together with the client
            return client;
        };
    }

    // Each Invoke of a client factory builds its own ServiceProvider (= its own RpcClientPeer
    // and connection). Disposing the client proxy alone leaks the provider and everything it
    // owns, so we map client -> provider here and dispose the provider in DisposeClient.
    public static readonly ConditionalWeakTable<object, IServiceProvider> ClientProviders = new();

    public static async Task DisposeClient(object client)
    {
        if (ClientProviders.TryGetValue(client, out var provider)) {
            ClientProviders.Remove(client);
            if (provider is IAsyncDisposable ad)
                await ad.DisposeAsync().ConfigureAwait(false);
            else if (provider is IDisposable d)
                d.Dispose();
        }
        else if (client is IAsyncDisposable ad)
            await ad.DisposeAsync().ConfigureAwait(false);
        else if (client is IDisposable d)
            d.Dispose();
    }

    private IServiceCollection CreateBaseServiceCollection()
    {
        var services = new ServiceCollection();
        services.AddSingleton(this);

        // Rpc
        var rpc = services.AddRpc().UseBenchmarkWireFormats();
        if (string.Equals(RpcTransport, "http", StringComparison.OrdinalIgnoreCase))
            rpc.AddHttpClient(c => RpcHttpClientOptions.Default with {
                HostUrlResolver = _ => BaseUrl,
                HttpClientFactory = _ => new HttpClient(new SocketsHttpHandler {
                    EnableMultipleHttp2Connections = true,
                    SslOptions = new SslClientAuthenticationOptions {
                        RemoteCertificateValidationCallback = (_, _, _, _) => true,
                    },
                }),
            });
        else
            rpc.AddWebSocketClient(c => RpcWebSocketClientOptions.Default with {
                HostUrlResolver = _ => BaseUrl,
                WebSocketOwnerFactory = peer => {
                    var ws = new ClientWebSocket();
                    ws.Options.HttpVersion = HttpVersion.Version11;
                    ws.Options.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
                    ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                    return new WebSocketOwner(peer.Ref.Address, ws, c);
                },
            });

        // SignalR
        services.AddSingleton(_ => NewHubConnection(useMessagePack: true));
        services.AddSingleton(_ => new JsonHubConnection(NewHubConnection(useMessagePack: false)));

        // gRPC
        services.AddSingleton(c => {
            var channelOptions = new GrpcChannelOptions() {
                // HttpClient = httpClient,
                HttpHandler = new SocketsHttpHandler {
                    PooledConnectionLifetime = TimeSpan.FromDays(1),
                    EnableMultipleHttp2Connections = true,
                    MaxConnectionsPerServer = 20_000,
                    SslOptions = new SslClientAuthenticationOptions() {
                        RemoteCertificateValidationCallback = (_, _, _, _) => true,
                    },
                }
            };
            return GrpcChannel.ForAddress(Http2Url, channelOptions);
        });

        // StreamJsonRpc
        services.AddTransient(c => {
            var ws = new ClientWebSocket();
            ws.Options.HttpVersion = HttpVersion.Version11;
            ws.Options.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            return ws;
        });

        // RestEase/HTTP
        var baseAddress = new Uri(BaseUrl);
        services.AddRestEase();
        services.AddSingleton(c => {
            var handler = new SocketsHttpHandler() {
                PooledConnectionLifetime = TimeSpan.FromDays(1),
                EnableMultipleHttp2Connections = true,
                MaxConnectionsPerServer = 20_000,
                SslOptions = new SslClientAuthenticationOptions() {
                    RemoteCertificateValidationCallback = (_, _, _, _) => true,
                },
            };
            var hc = new HttpClient(handler);
            hc.BaseAddress = baseAddress;
            hc.DefaultRequestVersion = HttpVersion.Version20;
            hc.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            var restEaseClient = RestEaseBuilder.CreateRestClient(c, hc).For<ITestServiceClientDef>();
            return restEaseClient;
        });

        return services;
    }
}
