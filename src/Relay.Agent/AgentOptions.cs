using System.Globalization;
using Relay.Contracts.Transport;

namespace Relay.Agent;

public sealed record AgentOptions(Uri Address, string WorkerId, string? CertificatePath, int IntervalSeconds)
{
    public const int DefaultIntervalSeconds = 30;

    public static AgentOptions Parse(string[] args, string? bootstrap)
    {
        if (string.IsNullOrWhiteSpace(bootstrap)) throw new ArgumentException("Bootstrap environment is required.");
        if (args.Length < 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var address))
            throw new ArgumentException("Relay URL and worker ID are required.");
        var id = args[1];
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id.Any(char.IsControl) || id.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new ArgumentException("Invalid worker ID.");
        string? certificate = null;
        var interval = DefaultIntervalSeconds;
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 2; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || !flags.Add(args[i])) throw new ArgumentException("Invalid flags.");
            switch (args[i])
            {
                case "--relay-cert" when !string.IsNullOrWhiteSpace(args[i + 1]): certificate = args[i + 1]; break;
                case "--interval-seconds" when int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out interval)
                    && interval is >= 1 and <= 60: break;
                default: throw new ArgumentException("Invalid flags.");
            }
        }
        var allowed = certificate is null ? address.IsLoopback && address.Scheme == "http"
            : address.Scheme == "https" && (address.IsLoopback || RelayCertificatePin.IsPrivateHost(address));
        if (!allowed || address.AbsolutePath != "/" || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException("Expected loopback HTTP or pinned private HTTPS root.");
        return new(address, id, certificate, interval);
    }
}
