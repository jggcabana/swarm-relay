namespace Relay.Contracts.Workers;

public sealed record WorkerControlRequest(string Action);
public sealed record WorkerControl(string WorkerId, string State);
