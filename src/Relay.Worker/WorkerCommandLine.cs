using System.Globalization;

namespace Relay.Worker;

public static class WorkerCommandLine
{
    public static (Uri Address, WorkerOptions Options) Parse(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("Missing controller URL and worker ID.");
        var address = new Uri(args[0]);
        if (!address.IsLoopback || address.Scheme != "http" || address.AbsolutePath != "/"
            || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException("Expected a loopback HTTP root.");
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
        return (address, options);
    }
}
