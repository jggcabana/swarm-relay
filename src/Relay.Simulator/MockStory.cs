namespace Relay.Simulator;

public sealed partial class MockWorker
{
    // Text only: the existing three progress reports and completion cadence stay unchanged.
    private static string ProgressSummary(int step) => step switch
    {
        0 => "Reading the code (simulated)",
        1 => "Making the change (simulated)",
        2 => "Running the tests (simulated)",
        _ => "Preparing the result (simulated)"
    };
    private static string FailureReason(bool timedOut, MockBehavior behavior) => timedOut
        ? "sub-agent timed out" : behavior == MockBehavior.Exhaustion ? "usage window exhausted" : "tests failed (simulated)";
    private static string OutcomeSummary(string title, bool success, bool timedOut, MockBehavior behavior) => success
        ? $"{title}: change ready; tests pass (simulated)" : $"{title}: stopped; {FailureReason(timedOut, behavior)}";
}
