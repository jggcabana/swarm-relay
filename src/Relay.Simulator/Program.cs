global using Relay.Contracts.Transport;
using Relay.Simulator;
using System.Security.Cryptography;

// The standalone demo uses a synthetic enrollment. Embedding hosts supply theirs to RunAsync.
if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: Relay.Simulator <relay-url> <synthetic-worker-id> [behavior] [seed] [--controller] [--capacity N] [--budget N] [--task-timeout-seconds N] [--run-timeout-seconds N] [--http-timeout-seconds N] [--tick-ms N] [--relay-cert path.cer]");
    return 2;
}
try
{
    var (address, options) = WorkerCommandLine.Parse(args);
    using var handler = options.RelayCertificatePath is null ? new HttpClientHandler()
        : new RelayCertificatePin(options.RelayCertificatePath).CreateHandler();
    using var client = new HttpClient(handler) { BaseAddress = address, Timeout = options.HttpTimeout };
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    var bootstrap = Environment.GetEnvironmentVariable("RELAY_WORKER_BOOTSTRAP_BEARER") ?? "synthetic-enrollment-" + options.WorkerId;
    await new MockWorker(client, TimeProvider.System, options).RunAsync(bootstrap,
        Path.Combine(AppContext.BaseDirectory, "ownership"), stop.Token);
    return 0;
}
catch (OperationCanceledException) { return 0; }
catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or IOException or HttpRequestException or InvalidOperationException or CryptographicException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Mock worker stopped: invalid configuration, live ownership, or relay request failure.");
    return 1;
}
