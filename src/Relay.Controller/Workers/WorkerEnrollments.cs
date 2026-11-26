using System.Globalization;
using Relay.Controller.Security;

namespace Relay.Controller.Workers;

internal sealed class WorkerEnrollments(IConfiguration configuration)
{
    public WorkerEnrollment? Resolve(string bearer)
    {
        if (BearerCredentials.IsWorkerToken(bearer))
        {
            return null;
        }

        var digest = BearerCredentials.Digest(bearer);
        if (BearerCredentials.OperatorBearers(configuration).Any(value => BearerCredentials.Matches(digest, value)))
        {
            return null;
        }

        var entries = configuration.GetSection(BearerCredentials.WorkerEnrollmentsPath).GetChildren().ToArray();
        var matches = entries.Where(entry => BearerCredentials.Matches(digest, entry["BootstrapBearer"])).ToArray();
        if (matches.Length != 1)
        {
            return null;
        }

        var match = matches[0];
        var machineId = match["MachineId"];
        var agentId = match["AgentId"];
        var grants = match.GetSection("Capabilities").GetChildren().Select(entry => entry.Value).ToArray();
        if (!IsLabel(match.Key) || !IsLabel(machineId) || !IsLabel(agentId)
            || grants.Any(grant => !IsLabel(grant))
            || ContainsCredential(bearer, [match.Key, machineId, agentId, .. grants])
            || entries.Any(entry => entry != match && string.Equals(entry["MachineId"], machineId, StringComparison.Ordinal)
                                                  && string.Equals(entry["AgentId"], agentId, StringComparison.Ordinal)))
        {
            return null;
        }

        return new WorkerEnrollment(match.Key, machineId!, agentId!, grants.Select(grant => grant!).ToHashSet(StringComparer.Ordinal));
    }

    public int? TokenLifetimeSeconds()
    {
        var value = configuration["Relay:WorkerTokenTtlSeconds"];
        if (value is null)
        {
            return 900;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? seconds
            : null;
    }

    public bool ContainsCredential(string bearer, params string?[] fields) =>
        BearerCredentials.ContainsCredential(configuration, bearer, fields);

    public static bool IsLabel(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value is not ("." or "..")
        && !value.Any(char.IsControl)
        && value.IndexOfAny(['/', '\\', ':']) < 0;
}

internal sealed record WorkerEnrollment(string WorkerId, string MachineId, string AgentId, HashSet<string> Grants);
