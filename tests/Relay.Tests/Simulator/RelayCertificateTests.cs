using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Relay.Simulator;
using Relay.Contracts.Transport;

namespace Relay.Tests.Simulator;

public sealed class RelayCertificateTests
{
    [Theory]
    [InlineData("https://192.168.1.10:5443")]
    [InlineData("https://10.0.0.5:5443")]
    [InlineData("https://172.16.0.5:5443")]
    [InlineData("https://relay")]
    [InlineData("https://relay.local")]
    [InlineData("https://relay.lan")]
    [InlineData("https://127.0.0.1")]
    public void Pin_flag_allows_https_private_roots(string url)
    {
        var (_, options) = WorkerCommandLine.Parse([url, "synthetic-worker", "--relay-cert", "relay.cer"]);
        Assert.Equal("relay.cer", options.RelayCertificatePath);
    }

    [Theory]
    [InlineData("http://192.168.1.10")]
    [InlineData("http://127.0.0.1")]
    [InlineData("https://8.8.8.8")]
    [InlineData("https://172.32.0.1")]
    [InlineData("https://relay.example.com")]
    [InlineData("https://192.168.1.10/path")]
    [InlineData("https://192.168.1.10?q=x")]
    [InlineData("https://user@192.168.1.10")]
    public void Pin_flag_does_not_allow_public_or_plaintext_roots(string url) => Assert.Throws<ArgumentException>(() =>
        WorkerCommandLine.Parse([url, "synthetic-worker", "--relay-cert", "relay.cer"]));

    [Theory]
    [InlineData("https://127.0.0.1")]
    [InlineData("https://192.168.1.10")]
    [InlineData("http://192.168.1.10")]
    public void Without_pin_legacy_loopback_http_policy_is_unchanged(string url) => Assert.Throws<ArgumentException>(() =>
        WorkerCommandLine.Parse([url, "synthetic-worker"]));

    private static X509Certificate2 Certificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback); san.AddDnsName("localhost");
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Schannel cannot use the ephemeral key created above. DefaultKeySet imports a temporary
        // key container on Windows, removed when the returned certificate is disposed (no PersistKeySet).
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null,
            OperatingSystem.IsWindows() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet);
    }

    [Fact]
    public async Task Mismatched_server_pin_fails_the_request_but_matching_self_signed_leaf_succeeds()
    {
        using var serverCertificate = Certificate();
        using var otherCertificate = Certificate();
        var file = Path.Combine(AppContext.BaseDirectory, "pin-" + Guid.NewGuid().ToString("N") + ".cer");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(serverCertificate)));
        await using var app = builder.Build();
        app.MapGet("/health", () => "ok");
        try
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            await File.WriteAllBytesAsync(file, otherCertificate.Export(X509ContentType.Cert), TestContext.Current.CancellationToken);
            var wrong = new RelayCertificatePin(file);
            Assert.False(wrong.Matches(serverCertificate, SslPolicyErrors.RemoteCertificateChainErrors));
            using (var bad = new HttpClient(wrong.CreateHandler()))
                await Assert.ThrowsAsync<HttpRequestException>(() => bad.GetAsync(address + "/health", TestContext.Current.CancellationToken));
            await File.WriteAllBytesAsync(file, serverCertificate.Export(X509ContentType.Cert), TestContext.Current.CancellationToken);
            var pin = new RelayCertificatePin(file);
            Assert.True(pin.Matches(serverCertificate, SslPolicyErrors.RemoteCertificateChainErrors));
            Assert.False(pin.Matches(serverCertificate, SslPolicyErrors.RemoteCertificateNameMismatch));
            Assert.False(pin.Matches(null, SslPolicyErrors.None));
            using var handler = pin.CreateHandler();
            Assert.False(handler.AllowAutoRedirect);
            using var good = new HttpClient(handler);
            using var response = await good.GetAsync(address + "/health", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally { await app.StopAsync(TestContext.Current.CancellationToken); File.Delete(file); }
    }
}
