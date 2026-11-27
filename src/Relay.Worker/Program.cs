using Relay.Worker;

// The standalone demo uses a synthetic enrollment. Embedding hosts supply theirs to RunAsync.
if (args.Length is < 2 or > 4)
{
    Console.Error.WriteLine("Usage: Relay.Worker <localhost-controller-url> <synthetic-worker-id> [Success|Failure|Stall|Hang|Exhaustion|Seeded] [seed]");
    return 2;
}
try
{
    var address = new Uri(args[0]);
    if (!address.IsLoopback || address.Scheme != "http" || address.AbsolutePath != "/"
        || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
        throw new ArgumentException();
    var options = new WorkerOptions { WorkerId = args[1],
        Behavior = args.Length < 3 || args[2] == "Seeded" ? null : Enum.Parse<MockBehavior>(args[2], true),
        Seed = args.Length < 4 ? 7 : int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) };
    using var client = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };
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
