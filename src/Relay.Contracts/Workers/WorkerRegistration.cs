namespace Relay.Contracts.Workers;

public sealed record WorkerRegistrationRequest(string[] Capabilities, string Role, string Runtime)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? LeaseCapacity { get; init; }
}

public sealed record WorkerEnrollment(string WorkerId, string MachineId, string AgentId,
    string[] Capabilities, int LeaseCapacity = 1);

public sealed record WorkerRegistration(
    string WorkerId,
    string MachineId,
    string AgentId,
    string[] Capabilities,
    string State,
    string Token,
    DateTime TokenExpiresAt)
{
    public int LeaseCapacity { get; init; } = 1;
}
