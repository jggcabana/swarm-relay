using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Relay.Contracts.Workers;
using Relay.Server.Hosting;
using Relay.Server.Persistence;

namespace Relay.Tests.Hosting;

public sealed class RelayHostingTests
{
    [Fact]
    public void Default_is_exactly_loopback_http() =>
        Assert.Equal(["http://127.0.0.1:5080"], RelayHosting.ListenUrls(null));

    [Theory]
    [InlineData("http://localhost:5080")]
    [InlineData("http://[::1]:5080;https://192.168.1.10:5443")]
    [InlineData("https://relay.lan:5443")]
    public void Allows_loopback_http_or_https(string urls) => Assert.NotEmpty(RelayHosting.ListenUrls(urls));

    [Theory]
    [InlineData("")]
    [InlineData("http://192.168.1.10:5080")]
    [InlineData("http://0.0.0.0:5080")]
    [InlineData("http://+:5080")]
    [InlineData("http://127.0.0.1:5080;http://relay.lan:5443")]
    [InlineData("https://relay.lan:5443/path")]
    [InlineData("https://user@relay.lan:5443")]
    [InlineData("https://relay.lan:5443?q=x")]
    [InlineData("https://relay.lan:5443#fragment")]
    [InlineData("ftp://127.0.0.1:5080")]
    [InlineData("http://127.0.0.1:5080;")]
    public void Rejects_unsafe_or_ambiguous_listener_configuration(string urls) =>
        Assert.Throws<InvalidOperationException>(() => RelayHosting.ListenUrls(urls));

    [Fact]
    public async Task Enrollment_file_added_after_server_start_registers_without_restart()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "device-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "relay.devices.json");
        var database = Path.Combine(directory, "relay.db");
        var connection = $"Data Source={database};Pooling=False";
        DatabaseReadiness.Initialize(connection);
        var settings = new ConfigurationManager();
        settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Relay:DevicesFile"] = file,
            ["ConnectionStrings:Relay"] = connection,
            ["Relay:Operators:reload-test:Bearer"] = "synthetic-reload-operator"
        });
        RelayHosting.AddDeviceFile(settings, directory);
        try
        {
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, config) => config.AddConfiguration(settings)));
            using var client = factory.CreateClient(); // Start BEFORE the optional device file exists.
            async Task<HttpResponseMessage> Register()
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/workers/register")
                {
                    Content = JsonContent.Create(new WorkerRegistrationRequest(["mock"], "controller", "test (simulated)") { LeaseCapacity = 3 })
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-added-device");
                return await client.SendAsync(request, TestContext.Current.CancellationToken);
            }
            using (var before = await Register()) Assert.Equal(HttpStatusCode.Unauthorized, before.StatusCode);
            var json = JsonSerializer.Serialize(new { Relay = new { WorkerEnrollments = new Dictionary<string, object>
            {
                ["laptop"] = new { BootstrapBearer = "synthetic-added-device", MachineId = "attic-laptop",
                    AgentId = "attic-controller", LeaseCapacity = 3, Capabilities = new[] { "mock" } }
            } } });
            var temporary = file + ".tmp";
            await File.WriteAllTextAsync(temporary, json, TestContext.Current.CancellationToken);
            File.Move(temporary, file);
            HttpStatusCode status = HttpStatusCode.Unauthorized;
            for (var i = 0; i < 100 && status != HttpStatusCode.OK; i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                using var response = await Register();
                status = response.StatusCode;
                if (status == HttpStatusCode.OK)
                {
                    var worker = await response.Content.ReadFromJsonAsync<WorkerRegistration>(TestContext.Current.CancellationToken);
                    Assert.Equal("laptop", worker!.WorkerId);
                    Assert.Equal(3, worker.LeaseCapacity);
                }
            }
            Assert.Equal(HttpStatusCode.OK, status);
        }
        finally
        {
            // Dispose the watcher before removing only these individually named test files.
            ((IDisposable)settings).Dispose();
            foreach (var path in new[] { file, file + ".tmp", database, database + "-shm", database + "-wal" }) File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
