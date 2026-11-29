using System.Globalization;

namespace Relay.Simulator;

public static class WorkerCommandLine
{
    public static (Uri Address, WorkerOptions Options) Parse(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("Missing relay URL and worker ID.");
        var address = new Uri(args[0]);
        var options = new WorkerOptions { WorkerId = args[1] };
        var index = 2;
        if (index < args.Length && !args[index].StartsWith("--", StringComparison.Ordinal))
        {
            var behavior = args[index++];
            options = options with { Behavior = behavior.Equals("Seeded", StringComparison.OrdinalIgnoreCase)
                ? null : Enum.Parse<MockBehavior>(behavior, true) };
        }
        if (index < args.Length && !args[index].StartsWith("--", StringComparison.Ordinal))
            options = options with { Seed = int.Parse(args[index++], CultureInfo.InvariantCulture) };
        while (index < args.Length)
        {
            var flag = args[index++];
            if (flag == "--controller") { options = options with { ControllerMode = true }; continue; }
            if (index == args.Length) throw new ArgumentException("Missing flag value.");
            if (flag == "--relay-cert")
            {
                if (options.RelayCertificatePath is not null || string.IsNullOrWhiteSpace(args[index]))
                    throw new ArgumentException("Supply one public relay certificate.");
                options = options with { RelayCertificatePath = args[index++] };
                continue;
            }
            var value = int.Parse(args[index++], CultureInfo.InvariantCulture);
            options = flag switch
            {
                "--capacity" => options with { Capacity = value },
                "--budget" => options with { UsageBudget = value },
                "--task-timeout-seconds" => options with { TaskTimeout = TimeSpan.FromSeconds(value) },
                "--run-timeout-seconds" => options with { RunTimeout = TimeSpan.FromSeconds(value) },
                "--http-timeout-seconds" => options with { HttpTimeout = TimeSpan.FromSeconds(value) },
                "--tick-ms" => options with { TickInterval = TimeSpan.FromMilliseconds(value) },
                _ => throw new ArgumentException("Unknown mock worker flag.")
            };
        }
        options.Validate();
        var allowed = options.RelayCertificatePath is null ? address.IsLoopback && address.Scheme == "http"
            : address.Scheme == "https" && (address.IsLoopback || RelayCertificatePin.IsPrivateHost(address));
        if (!allowed || address.AbsolutePath != "/" || address.UserInfo.Length != 0
            || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException("Expected loopback HTTP, or pinned HTTPS on loopback/private LAN.");
        return (address, options);
    }
}
