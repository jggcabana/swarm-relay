using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace Relay.Contracts.Transport;

public sealed class RelayCertificatePin
{
    private readonly byte[] thumbprint;

    public RelayCertificatePin(string publicCertificatePath)
    {
        if (!Path.GetExtension(publicCertificatePath).Equals(".cer", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Supply a public .cer certificate.");
        using var certificate = X509CertificateLoader.LoadCertificateFromFile(publicCertificatePath);
        thumbprint = certificate.GetCertHash(HashAlgorithmName.SHA256);
    }

    public bool Matches(X509Certificate2? certificate, SslPolicyErrors errors) => certificate is not null
        && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
        && CryptographicOperations.FixedTimeEquals(thumbprint, certificate.GetCertHash(HashAlgorithmName.SHA256));

    public HttpClientHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        ServerCertificateCustomValidationCallback = (_, certificate, _, errors) => Matches(certificate, errors)
    };

    public static bool IsPrivateHost(Uri address)
    {
        if (IPAddress.TryParse(address.IdnHost.Trim('[', ']'), out var ip))
        {
            var b = ip.GetAddressBytes();
            return b.Length == 4 && (b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168);
        }
        var host = address.IdnHost.TrimEnd('.');
        var labels = host.Split('.');
        return labels.All(label => Regex.IsMatch(label, "^[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?$"))
            && (labels.Length == 1 || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase));
    }
}
