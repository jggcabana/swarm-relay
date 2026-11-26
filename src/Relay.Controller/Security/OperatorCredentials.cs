namespace Relay.Controller.Security;

public sealed class OperatorCredentials(IConfiguration configuration)
{
    public string? Authenticate(HttpRequest request)
    {
        var bearer = BearerCredentials.Read(request);
        if (bearer is null || BearerCredentials.IsWorkerToken(bearer))
        {
            return null;
        }

        var digest = BearerCredentials.Digest(bearer);
        if (BearerCredentials.BootstrapBearers(configuration).Any(value => BearerCredentials.Matches(digest, value)))
        {
            return null;
        }

        string? identity = null;
        foreach (var entry in configuration.GetSection("Relay:Operators").GetChildren())
        {
            if (!BearerCredentials.Matches(digest, entry["Bearer"]))
            {
                continue;
            }

            // A credential must resolve to exactly one independently configured operator.
            if (identity is not null)
            {
                return null;
            }

            identity = entry.Key;
        }

        return identity;
    }

    public bool ContainsCredential(HttpRequest request, params string?[] fields) =>
        BearerCredentials.ContainsCredential(configuration, BearerCredentials.Read(request), fields);
}
