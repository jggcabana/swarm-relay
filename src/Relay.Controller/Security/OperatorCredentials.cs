using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Relay.Controller.Security;

public sealed class OperatorCredentials(IConfiguration configuration)
{
    public string? Authenticate(HttpRequest request)
    {
        if (request.Headers.Authorization.Count != 1
            || !AuthenticationHeaderValue.TryParse(request.Headers.Authorization[0], out var authorization)
            || !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(authorization.Parameter))
        {
            return null;
        }

        var digest = Digest(authorization.Parameter);
        string? identity = null;
        foreach (var entry in configuration.GetSection("Relay:Operators").GetChildren())
        {
            var credential = entry["Bearer"];
            if (string.IsNullOrWhiteSpace(credential)
                || !CryptographicOperations.FixedTimeEquals(digest, Digest(credential)))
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

    private static byte[] Digest(string credential) => SHA256.HashData(Encoding.UTF8.GetBytes(credential));
}
