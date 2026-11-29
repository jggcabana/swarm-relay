using Relay.Agent;
using Relay.Contracts.Transport;
using System.Security.Cryptography;

if (args.Length < 2)
{
    Console.Error.WriteLine($"Usage: Relay.Agent <relay-url> <worker-id> [--relay-cert path.cer] [--interval-seconds N (1-60, default {AgentOptions.DefaultIntervalSeconds})]");
    return 2;
}

try
{
    var bootstrap = Environment.GetEnvironmentVariable("RELAY_WORKER_BOOTSTRAP_BEARER");
    var options = AgentOptions.Parse(args, bootstrap);
    using var handler = options.CertificatePath is null ? new HttpClientHandler { AllowAutoRedirect = false }
        : new RelayCertificatePin(options.CertificatePath).CreateHandler();
    using var client = new HttpClient(handler) { BaseAddress = options.Address, Timeout = TimeSpan.FromSeconds(10) };
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    await new DeviceAgent(client, options, new SystemResources(), TimeProvider.System).RunAsync(bootstrap!, stop.Token);
    return 0;
}
catch (OperationCanceledException) { return 0; }
catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException
    or UnauthorizedAccessException or CryptographicException or HttpRequestException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine("Device agent stopped: check enrollment, relay URL, certificate and connectivity. Credentials are not displayed.");
    return 1;
}
