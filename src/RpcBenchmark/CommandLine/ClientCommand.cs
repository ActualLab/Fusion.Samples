using System.ComponentModel;
using System.Net.Http;
using Ookii.CommandLine;
using Ookii.CommandLine.Commands;
using Ookii.CommandLine.Validation;
using Samples.RpcBenchmark.Client;
using ActualLab.OS;

namespace Samples.RpcBenchmark;

#pragma warning disable VSTHRD103

[GeneratedParser]
[Command]
[Description("Starts the client part of this benchmark.")]
public partial class ClientCommand : BenchmarkCommandBase
{
    [CommandLineArgument]
    [Description("Benchmark kind to run.")]
    [ValueDescription("Calls or Streams")]
    [Alias("b")]
    public BenchmarkKind Benchmark { get; set; }

    [CommandLineArgument]
    [Description("Libraries/APIs to benchmark.")]
    [ValueDescription("Any subset of Rpc, SignalR, SignalRJson, Grpc, MagicOnion, StreamJsonRpc, Http")]
    [ValidateRange(1, null)]
    [Alias("l")]
    // MagicOnion is built on MessagePack v3, which can't run next to Fusion's MessagePack v4
    public string Libraries { get; set; } = "Rpc, SignalR, Grpc, StreamJsonRpc, Http";

    [CommandLineArgument]
    [Description("Client concurrency - the number of worker tasks using a single client.")]
    [ValueDescription("Number")]
    [ValidateRange(1, null)]
    [Alias("cc")]
    public int? ClientConcurrency { get; set; }
    public int ClientConcurrencyValue => ClientConcurrency ?? (Benchmark == BenchmarkKind.Calls ? 200 : 4);

    [CommandLineArgument]
    [Description("Worker count - the total number of worker tasks.")]
    [ValueDescription("Number")]
    [ValidateRange(1, null)]
    [Alias("w")]
    public int? Workers { get; set; }
    public int WorkersValue => Workers ?? (int)(HardwareInfo.ProcessorCount * (Benchmark == BenchmarkKind.Calls ? 400 : 8));

    [CommandLineArgument]
    [Description("Test duration in seconds.")]
    [ValueDescription("Number")]
    [ValidateRange(0.1d, null)]
    [Alias("d")]
    public double Duration { get; set; } = 5;

    [CommandLineArgument]
    [Description("Pre-test warmup duration in seconds.")]
    [ValidateRange(0d, null)]
    [Alias("wd")]
    public double WarmupDuration { get; set; } = 5;

    [CommandLineArgument]
    [Description("Test (attempt) count.")]
    [ValidateRange(1, null)]
    [Alias("n")]
    public int TryCount { get; set; } = 4;

    [CommandLineArgument]
    [Description("Search for best worker count and client concurrency per framework using the first test.")]
    [Alias("s")]
    public bool Search { get; set; }

    [CommandLineArgument]
    [Description("Wait for a key press when benchmark ends.")]
    public bool Wait { get; set; }

    [CommandLineArgument(IsPositional = true, IsRequired = false)]
    [Description("The server URL to connect to.")]
    public string Url { get; set; } = DefaultUrl;

    public override async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        Url = NormalizeUrl(Url);
        var (transport, format) = ParseSerializationFormat();
        SystemSettings.Apply(MinWorkerThreads, MinIOThreads, transport, format);

        await TcpProbe.WhenReady(Url, cancellationToken);
        Benchmarks.RemoteGCClient = new HttpClient(new HttpClientHandler {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        }) { BaseAddress = new Uri(Url) };
        WriteLine("Client settings:");
        WriteLine($"  Server URL:           {Url}");
        WriteLine($"  TLS:                  {(Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "on" : "off")}");
        WriteLine($"  Test plan:            {WarmupDuration:N}s warmup, {TryCount} x {Duration:N}s runs");
        if (Search) {
            WriteLine($"  Parameter search:     enabled (per-framework auto-tuning)");
        }
        else {
            WriteLine($"  Client count:         {(WorkersValue + ClientConcurrencyValue - 1) / ClientConcurrencyValue}");
            WriteLine($"  Client concurrency:   {ClientConcurrencyValue}");
            WriteLine($"  Total worker count:   {WorkersValue}");
        }
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken); // Let server to complete the startup

        // Run
        WriteLine();
        var clientFactories = new ClientFactories(Url, transport);
        var benchmarkKinds = Libraries.Split(",").Select(LibraryKindExt.Parse).ToArray();
        foreach (var benchmarkKind in benchmarkKinds) {
            var (name, factory) = clientFactories[benchmarkKind];
            var isStreaming = name.Contains("Stream");

            if (Search) {
                WriteLine($"{name} parameter search:");
                var (bestWorkers, bestConcurrency) = await ParameterSearcher.FindBest(
                    this, factory, isStreaming, cancellationToken);
                if (bestWorkers < 0) {
                    WriteLine($"  Skipped (not supported)");
                    continue;
                }
                Workers = bestWorkers;
                ClientConcurrency = bestConcurrency;
                WriteLine($"  Best: workers={bestWorkers}, concurrency={bestConcurrency}");
                // Re-create factory since search may have exhausted connections
                clientFactories = new ClientFactories(Url, transport);
                factory = clientFactories[benchmarkKind].Factory;
            }

            await new BenchmarkRunner(this, factory, isStreaming).RunAll(name, cancellationToken);
        }

        if (Wait) {
            try { ReadKey(); }
            catch (InvalidOperationException) { } // Non-interactive mode
        }
        // ReSharper disable once MethodHasAsyncOverload
        StopTokenSource.Cancel(); // Stops the server if it's running
        return 0;
    }
}
