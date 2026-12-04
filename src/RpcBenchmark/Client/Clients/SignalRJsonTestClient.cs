using Microsoft.AspNetCore.SignalR.Client;

namespace Samples.RpcBenchmark.Client;

public sealed record JsonHubConnection(HubConnection Connection);

public sealed class SignalRJsonTestClient(JsonHubConnection connection)
    : SignalRTestClient(connection.Connection);
