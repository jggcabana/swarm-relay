namespace Relay.Contracts.Workers;

public sealed record WorkerRegistrationRequest(string[] Capabilities, string Role, string Runtime);

public sealed record WorkerRegistration(
    string WorkerId,
    string MachineId,
    string AgentId,
    string[] Capabilities,
    string State,
    string Token,
    DateTime TokenExpiresAt);
