using Relay.Worker;

// The standalone demo uses a synthetic enrollment. Embedding hosts supply theirs to RunAsync.
if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: Relay.Worker <localhost-controller-url> <synthetic-worker-id> [behavior] [seed] [--controller] [--capacity N] [--budget N] [--task-timeout-seconds N] [--run-timeout-seconds N] [--http-timeout-seconds N] [--tick-ms N]");
    return 2;
}
try
{
    var (address, options) = WorkerCommandLine.Parse(args);
    using var client = new HttpClient { BaseAddress = address, Timeout = options.HttpTimeout };
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    await new MockWorker(client, TimeProvider.System, options).RunAsync("synthetic-enrollment-" + options.WorkerId,
        Path.Combine(AppContext.BaseDirectory, "ownership"), stop.Token);
    return 0;
}
catch (OperationCanceledException) { return 0; }
catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or IOException or HttpRequestException or InvalidOperationException)
{
    Console.Error.WriteLine("Mock worker stopped: invalid configuration, live ownership, or controller request failure.");
    return 1;
}
