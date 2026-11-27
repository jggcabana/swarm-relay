namespace Relay.Worker;

public enum MockBehavior { Success, Failure, Stall, Hang, Exhaustion }

public sealed record WorkerOptions
{
    public required string WorkerId { get; init; }
    public string[] Capabilities { get; init; } = ["mock"];
    public int Seed { get; init; } = 7;
    public MockBehavior? Behavior { get; init; }
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan TaskTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan RunTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public int UsageBudget { get; init; } = 1000;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(WorkerId) || Capabilities is null
            || TickInterval <= TimeSpan.Zero || TaskTimeout <= TickInterval || RunTimeout <= TimeSpan.Zero
            || RunTimeout > TimeSpan.FromDays(1) || UsageBudget <= 0
            || Behavior is { } behavior && !Enum.IsDefined(behavior))
            throw new ArgumentException("Invalid bounded mock worker options.");
    }
}
