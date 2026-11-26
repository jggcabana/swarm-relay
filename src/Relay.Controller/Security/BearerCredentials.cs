using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Relay.Controller.Security;

internal static partial class BearerCredentials
{
    public const string WorkerEnrollmentsPath = "Relay:WorkerEnrollments";
    private const string WorkerTokenPrefix = "relay-worker-";

    public static string? Read(HttpRequest request)
    {
        if (request.Headers.Authorization.Count != 1
            || !AuthenticationHeaderValue.TryParse(request.Headers.Authorization[0], out var authorization)
            || !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(authorization.Parameter))
        {
            return null;
        }

        return authorization.Parameter;
    }

    public static byte[] Digest(string credential) => SHA256.HashData(Encoding.UTF8.GetBytes(credential));

    public static bool Matches(byte[] digest, string? configured) =>
        !string.IsNullOrWhiteSpace(configured)
        && CryptographicOperations.FixedTimeEquals(digest, Digest(configured));

    public static string IssueWorkerToken() =>
        WorkerTokenPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static bool IsWorkerToken(string credential) =>
        credential.Length == WorkerTokenPrefix.Length + 64
        && credential.StartsWith(WorkerTokenPrefix, StringComparison.Ordinal)
        && WorkerTokenPattern().IsMatch(credential);

    public static bool ContainsCredential(IConfiguration configuration, string? supplied, string?[] fields)
    {
        if (fields.Any(field => field is not null && WorkerTokenPattern().IsMatch(field)))
        {
            return true;
        }

        return Contains(supplied)
            || OperatorBearers(configuration).Any(Contains)
            || BootstrapBearers(configuration).Any(Contains);

        bool Contains(string? credential) =>
            !string.IsNullOrWhiteSpace(credential)
            && fields.Any(field => field?.Contains(credential, StringComparison.Ordinal) == true);
    }

    public static IEnumerable<string?> OperatorBearers(IConfiguration configuration) =>
        configuration.GetSection("Relay:Operators").GetChildren().Select(entry => entry["Bearer"]);

    public static IEnumerable<string?> BootstrapBearers(IConfiguration configuration) =>
        configuration.GetSection(WorkerEnrollmentsPath).GetChildren().Select(entry => entry["BootstrapBearer"]);

    [GeneratedRegex(WorkerTokenPrefix + "[0-9a-f]{64}", RegexOptions.CultureInvariant)]
    private static partial Regex WorkerTokenPattern();
}
