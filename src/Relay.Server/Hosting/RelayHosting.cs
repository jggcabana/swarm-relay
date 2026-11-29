using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace Relay.Server.Hosting;

public static class RelayHosting
{
    public const string DefaultListenUrl = "http://127.0.0.1:5080";

    public static string[] ListenUrls(string? value)
    {
        var urls = (value ?? DefaultListenUrl).Split(';', StringSplitOptions.TrimEntries);
        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var address)
                || address.Scheme is not ("http" or "https") || address.AbsolutePath != "/"
                || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0
                || address.HostNameType == UriHostNameType.Unknown
                || !address.IsLoopback && address.Scheme != "https")
                throw new InvalidOperationException("Relay:ListenUrls requires root HTTP/HTTPS URLs; non-loopback requires HTTPS.");
        }
        return urls.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static void AddDeviceFile(ConfigurationManager configuration, string contentRoot)
    {
        var path = Path.GetFullPath(configuration["Relay:DevicesFile"] ?? "relay.devices.json", contentRoot);
        var source = new JsonConfigurationSource { Path = path, Optional = true, ReloadOnChange = true };
        source.ResolveFileProvider();
        // Device file overrides appsettings, but environment and command-line values keep priority.
        var index = configuration.Sources.ToList().FindIndex(s =>
            s is EnvironmentVariablesConfigurationSource env && string.IsNullOrEmpty(env.Prefix));
        configuration.Sources.Insert(index < 0 ? 0 : index, source);
    }

    public static X509Certificate2? Configure(WebApplicationBuilder builder)
    {
        AddDeviceFile(builder.Configuration, builder.Environment.ContentRootPath);
        var urls = ListenUrls(builder.Configuration["Relay:ListenUrls"]);
        if (builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
            throw new InvalidOperationException("Configure listeners through Relay:ListenUrls, not Kestrel:Endpoints.");
        builder.WebHost.UseUrls(urls).PreferHostingUrls(true);
        // Do not let a later configuration reload introduce an unvalidated Kestrel endpoint.
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
        });
        if (!urls.Any(url => url.StartsWith("https:", StringComparison.OrdinalIgnoreCase))) return null;
        var path = builder.Configuration["Relay:Https:CertificatePath"];
        var password = builder.Configuration["Relay:Https:CertificatePassword"];
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("HTTPS requires the configured relay certificate path and password.");
        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12FromFile(
                Path.GetFullPath(path, builder.Environment.ContentRootPath), password,
                // Windows Schannel requires a key container; without PersistKeySet it is removed on disposal.
                OperatingSystem.IsWindows() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet);
            if (!certificate.HasPrivateKey) { certificate.Dispose(); throw new CryptographicException(); }
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Cannot load the configured relay HTTPS certificate.");
        }
        builder.WebHost.ConfigureKestrel(options => options.ConfigureHttpsDefaults(https => https.ServerCertificate = certificate));
        return certificate;
    }
}
