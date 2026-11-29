using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Relay.Agent;
using Relay.Server.Persistence;

namespace Relay.Tests.Agent;

public sealed class AgentRoundTripTests
{
    [Fact]
    public async Task Real_agent_protocol_journals_worker_registration_and_non_simulated_heartbeats()
    {
        var database = Path.Combine(AppContext.BaseDirectory, "agent-" + Guid.NewGuid().ToString("N") + ".db");
        var connection = $"Data Source={database};Pooling=False";
        DatabaseReadiness.Initialize(connection);
        try
        {
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Relay"] = connection,
                    ["Relay:Operators:agent-test:Bearer"] = "fixture-agent-operator",
                    ["Relay:WorkerEnrollments:device:BootstrapBearer"] = "fixture-device-bootstrap",
                    ["Relay:WorkerEnrollments:device:MachineId"] = "device-host",
                    ["Relay:WorkerEnrollments:device:AgentId"] = "device-agent"
                })));
            using var client = factory.CreateClient();
            var options = AgentOptions.Parse(["http://localhost", "device"], "fixture-device-bootstrap");
            var agent = new DeviceAgent(client, options, new SystemResources(), TimeProvider.System);
            await agent.TickAsync("fixture-device-bootstrap", TestContext.Current.CancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/events/export");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "fixture-agent-operator");
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();
            var events = (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => { using var doc = JsonDocument.Parse(line); return doc.RootElement.Clone(); }).ToArray();
            var registered = Assert.Single(events, e => e.GetProperty("eventType").GetString() == "AgentRegistered");
            Assert.Equal("device-host", registered.GetProperty("machineId").GetString());
            Assert.Equal("worker", registered.GetProperty("payload").GetProperty("role").GetString());
            var heartbeat = Assert.Single(events, e => e.GetProperty("eventType").GetString() == "HeartbeatReceived");
            Assert.False(heartbeat.GetProperty("payload").GetProperty("simulated").GetBoolean());
            Assert.DoesNotContain(events, e => e.GetProperty("eventType").GetString() is "TaskAssigned" or "TaskProgressReported" or "TaskCompleted" or "UsageReported");
        }
        finally
        {
            foreach (var path in new[] { database, database + "-wal", database + "-shm" }) File.Delete(path);
        }
    }
}
