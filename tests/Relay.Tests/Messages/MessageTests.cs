using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Events;
using Relay.Contracts.Messages;
using Relay.Contracts.Workers;
using Relay.Server;

public sealed class MessageTests
{
    private const string Operator = "synthetic-inbox-operator";
    private const string Body = """{"type":"STATUS","recipientType":"machine","recipientId":"machine-a","summary":"Synthetic checkpoint"}""";

    [Fact]
    public async Task Concurrent_sends_and_machine_acks_are_single_durable_transitions()
    {
        using var fixture = new Fixture();
        using var server = fixture.Server();
        using var client = server.CreateClient();
        var first = await Register(client, "one");
        var second = await Register(client, "two");
        var sends = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Send(client, "POST", "/messages", first, Body, "shared"), TestContext.Current.CancellationToken)));
        var bodies = await Task.WhenAll(sends.Select(async r => { Assert.Equal(201, (int)r.StatusCode); return await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken); }));
        Assert.Single(bodies.Distinct());
        var message = JsonSerializer.Deserialize<FleetMessage>(bodies[0], new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("one", message.SenderId);
        Assert.Equal("machine-a", message.SenderMachineId);
        Assert.Equal(1L, fixture.Query("SELECT count(*) FROM relay_messages;"));
        var acknowledgements = await Task.WhenAll(new[] { first, second }.Select(token => Task.Run(() => Send(client, "POST", $"/messages/{message.MessageId}/ack", token), TestContext.Current.CancellationToken)));
        var ackBodies = await Task.WhenAll(acknowledgements.Select(async r => { Assert.Equal(200, (int)r.StatusCode); return await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken); }));
        Assert.Single(ackBodies.Distinct());
        Assert.Equal(1L, fixture.Count("MessageAcknowledged"));
        using var anotherSender = await Send(client, "POST", "/messages", second, Body, "shared");
        Assert.Equal(201, (int)anotherSender.StatusCode);
        using var changed = await Send(client, "POST", "/messages", first, Body.Replace("checkpoint", "changed"), "shared");
        await Error(changed, 409, "idempotency-conflict");
        using var reordered = await Send(client, "POST", "/messages", first,
            """{"summary":"Synthetic checkpoint","recipientId":"machine-a","recipientType":"machine","type":"STATUS"}""", "shared");
        Assert.Equal(bodies[0], await reordered.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var restarted = fixture.Server();
        using var next = restarted.CreateClient();
        using var replay = await Send(next, "POST", $"/messages/{message.MessageId}/ack", second);
        Assert.Equal(ackBodies[0], await replay.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var inbox = await Inbox(next, first);
        Assert.Equal(2, inbox.Messages.Length);
        using var export = await Send(next, "GET", "/events/export", Operator);
        var lines = (await export.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            Assert.Equal("accept", EventValidation.Classify(doc.RootElement));
        }
        Assert.Single(lines, line => line.Contains("MessageAcknowledged"));
        using var events = await Send(next, "GET", "/events", Operator);
        Assert.Contains("AgentMessageSent", await events.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.DoesNotContain(first, string.Join("", lines));
        foreach (var response in sends.Concat(acknowledgements)) response.Dispose();
    }

    [Fact]
    public async Task Audience_roles_pagination_and_broadcast_snapshot_are_enforced()
    {
        using var fixture = new Fixture();
        using var server = fixture.Server();
        using var client = server.CreateClient();
        var controller = await Register(client, "one");
        var otherMachine = await Register(client, "three");
        var builder = await Register(client, "two", "builder");
        using var sent = await Send(client, "POST", "/messages", Operator, Body, "direct");
        var direct = (await sent.Content.ReadFromJsonAsync<FleetMessage>(TestContext.Current.CancellationToken))!;
        Assert.Equal("commander", direct.SenderId);
        Assert.Empty((await Inbox(client, otherMachine)).Messages);
        using var wrong = await Send(client, "POST", $"/messages/{direct.MessageId}/ack", otherMachine);
        await Error(wrong, 403, "message-not-addressed");
        foreach (var route in new[] { "/messages/inbox", $"/messages/{direct.MessageId}/ack" })
        {
            using var rejected = await Send(client, route.EndsWith("ack") ? "POST" : "GET", route, builder);
            await Error(rejected, 403, "message-not-addressed");
        }
        using var missing = await Send(client, "POST", "/messages/missing/ack", controller);
        await Error(missing, 404, "not-found");
        using var broadcast = await Send(client, "POST", "/messages", Operator,
            Body.Replace("\"machine\"", "\"broadcast\"").Replace("machine-a", "broadcast"), "broadcast");
        var broadcastMessage = (await broadcast.Content.ReadFromJsonAsync<FleetMessage>(TestContext.Current.CancellationToken))!;
        Assert.Single((await Inbox(client, Operator)).Messages);
        using var commanderAck = await Send(client, "POST", $"/messages/{broadcastMessage.MessageId}/ack", Operator);
        Assert.Equal(200, (int)commanderAck.StatusCode);
        using var machineAck = await Send(client, "POST", $"/messages/{broadcastMessage.MessageId}/ack", otherMachine);
        Assert.Equal(200, (int)machineAck.StatusCode);
        Assert.Equal(2L, fixture.Count("MessageAcknowledged"));
        var page = await Inbox(client, controller, "?limit=1");
        Assert.Equal(direct.Sequence, page.NextAfter);
        var last = await Inbox(client, controller, $"?after={page.NextAfter}&limit=1");
        Assert.Equal(broadcastMessage.MessageId, Assert.Single(last.Messages).MessageId);
        Assert.Equal(last.NextAfter, (await Inbox(client, controller, $"?after={last.NextAfter}")).NextAfter);
        using var laterServer = fixture.Server(true);
        using var laterClient = laterServer.CreateClient();
        var later = await Register(laterClient, "later");
        Assert.Empty((await Inbox(laterClient, later)).Messages);
        foreach (var query in new[] { "?after=-1", "?after=1&after=2", "?limit=0", "?limit=1001", "?after=1.5" })
        {
            using var invalid = await Send(client, "GET", "/messages/inbox" + query, controller);
            await Error(invalid, 400, "invalid-request");
        }
    }

    [Theory]
    [InlineData("commander")]
    [InlineData("broadcast")]
    public async Task Operator_acknowledgements_emit_the_reserved_commander_envelope_pair(string recipient)
    {
        using var fixture = new Fixture();
        using var server = fixture.Server();
        using var client = server.CreateClient();
        var worker = await Register(client, "one");
        using var sent = await Send(client, "POST", "/messages", worker,
            Body.Replace("\"machine\"", "\"" + recipient + "\"").Replace("machine-a", recipient), "commander-context");
        Assert.Equal(201, (int)sent.StatusCode);
        var message = (await sent.Content.ReadFromJsonAsync<FleetMessage>(TestContext.Current.CancellationToken))!;
        using var acknowledged = await Send(client, "POST", $"/messages/{message.MessageId}/ack", Operator);
        Assert.Equal(200, (int)acknowledged.StatusCode);
        using var exported = await Send(client, "GET", "/events/export", Operator);
        Assert.Equal(200, (int)exported.StatusCode);
        var events = (await exported.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => { using var document = JsonDocument.Parse(line); return document.RootElement.Clone(); });
        var ack = Assert.Single(events, item => item.GetProperty("eventType").GetString() == "MessageAcknowledged");
        Assert.Equal("commander", ack.GetProperty("machineId").GetString());
        Assert.Equal("commander", ack.GetProperty("agentId").GetString());
        Assert.Equal("commander", ack.GetProperty("payload").GetProperty("recipientId").GetString());
        Assert.Equal(message.MessageId, ack.GetProperty("payload").GetProperty("messageId").GetString());
        Assert.Equal("accept", EventValidation.Classify(ack));
    }

    [Theory]
    [InlineData("CONTROL", "control-not-allowed")]
    [InlineData("OTHER", "unsupported-message-type")]
    [InlineData("WORK", "message-reference-required")]
    public async Task Closed_types_have_distinct_errors(string type, string code)
    {
        using var fixture = new Fixture();
        using var server = fixture.Server();
        using var client = server.CreateClient();
        using var response = await Send(client, "POST", "/messages", Operator, Body.Replace("STATUS", type), "type");
        await Error(response, 400, code);
        Assert.Equal(0L, fixture.Query("SELECT count(*) FROM relay_events;"));
    }

    [Fact]
    public async Task Validation_caps_redaction_and_authentication_leave_no_state()
    {
        using var fixture = new Fixture();
        using var server = fixture.Server();
        using var client = server.CreateClient();
        foreach (var json in new[] { Body.Replace("checkpoint", Operator), Body.Replace("checkpoint", "C:\\\\fixture\\\\file"),
            Body.Replace("checkpoint", "/fixture/file"), Body[..^1] + ",\"senderId\":\"spoof\"}",
            Body[..^1] + ",\"taskId\":null}", Body[..^1] + ",\"type\":\"STATUS\"}", "{" })
        {
            using var response = await Send(client, "POST", "/messages", Operator, json, "invalid");
            await Error(response, 400, "invalid-request");
        }
        using var unknown = await Send(client, "POST", "/messages", Operator, Body.Replace("machine-a", "unknown"), "target");
        await Error(unknown, 400, "invalid-message-target");
        foreach (var token in new[] { "synthetic-bootstrap-one", "invalid" })
        {
            using var unauthorized = await Send(client, "POST", "/messages", token, Body, "auth");
            await Error(unauthorized, 401, "unauthorized");
        }
        using var noKey = await Send(client, "POST", "/messages", Operator, Body);
        await Error(noKey, 400, "invalid-request");
        var exact = Body + new string(' ', 2048 - Encoding.UTF8.GetByteCount(Body));
        using var oversized = await Send(client, "POST", "/messages", Operator, exact + " ", "cap");
        await Error(oversized, 413, "message-too-large");
        using var accepted = await Send(client, "POST", "/messages", Operator, exact, "cap");
        Assert.Equal(201, (int)accepted.StatusCode);
        using var work = await Send(client, "POST", "/messages", Operator,
            Body.Replace("STATUS", "WORK")[..^1] + ",\"boardRef\":\"synthetic-item\"}", "work");
        Assert.Equal(201, (int)work.StatusCode);
        Assert.Equal(2L, fixture.Query("SELECT count(*) FROM relay_messages;"));
    }

    [Fact]
    public async Task Journal_failures_roll_back_send_audience_retry_and_ack()
    {
        using var fixture = new Fixture();
        using var server = fixture.Server();
        using var client = server.CreateClient();
        fixture.Query("CREATE TRIGGER reject_message BEFORE INSERT ON relay_events BEGIN SELECT raise(ABORT, 'synthetic'); END;");
        using var failed = await Send(client, "POST", "/messages", Operator, Body, "retry");
        await Error(failed, 503, "not-ready");
        Assert.Equal(0L, fixture.Query("SELECT count(*) FROM relay_messages;"));
        Assert.Equal(0L, fixture.Query("SELECT count(*) FROM relay_message_recipients;"));
        Assert.Equal(0L, fixture.Query("SELECT count(*) FROM relay_idempotency;"));
        fixture.Query("DROP TRIGGER reject_message;");
        fixture.Query("CREATE TRIGGER reject_retry BEFORE INSERT ON relay_idempotency BEGIN SELECT raise(ABORT, 'synthetic'); END;");
        using var lateFailure = await Send(client, "POST", "/messages", Operator, Body, "retry");
        await Error(lateFailure, 503, "not-ready");
        Assert.Equal(0L, fixture.Query("SELECT count(*) FROM relay_messages;"));
        Assert.Equal(0L, fixture.Query("SELECT count(*) FROM relay_message_recipients;"));
        Assert.Equal(0L, fixture.Query("SELECT last_sequence FROM relay_stream;"));
        fixture.Query("DROP TRIGGER reject_retry;");
        using var sent = await Send(client, "POST", "/messages", Operator, Body.Replace("\"machine\"", "\"commander\"").Replace("machine-a", "commander"), "retry");
        var message = (await sent.Content.ReadFromJsonAsync<FleetMessage>(TestContext.Current.CancellationToken))!;
        fixture.Query("CREATE TRIGGER reject_ack BEFORE INSERT ON relay_events BEGIN SELECT raise(ABORT, 'synthetic'); END;");
        using var ack = await Send(client, "POST", $"/messages/{message.MessageId}/ack", Operator);
        await Error(ack, 503, "not-ready");
        Assert.Equal(0L, fixture.Query("SELECT count(*) FROM relay_message_recipients WHERE ack_json IS NOT NULL;"));
        Assert.Equal(1L, fixture.Query("SELECT last_sequence FROM relay_stream;"));
    }

    private static async Task Error(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }
    private static async Task<MessageInbox> Inbox(HttpClient client, string token, string query = "")
    {
        using var response = await Send(client, "GET", "/messages/inbox" + query, token);
        Assert.Equal(200, (int)response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MessageInbox>(TestContext.Current.CancellationToken))!;
    }
    private static async Task<string> Register(HttpClient client, string id, string role = "controller")
    {
        using var response = await Send(client, "POST", "/workers/register", "synthetic-bootstrap-" + id,
            JsonSerializer.Serialize(new { capabilities = Array.Empty<string>(), role, runtime = "synthetic" }));
        Assert.Equal(200, (int)response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WorkerRegistration>(TestContext.Current.CancellationToken))!.Token;
    }
    private static async Task<HttpResponseMessage> Send(HttpClient client, string method, string route, string token, string? json = null, string? key = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
    private sealed class Fixture : IDisposable
    {
        private readonly string path = Path.Combine(AppContext.BaseDirectory, $"messages-{Guid.NewGuid():N}.db");
        private string Connection => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        public Fixture() => DatabaseReadiness.Initialize(Connection);
        public long Count(string type) => (long)Query($"SELECT count(*) FROM relay_events WHERE json_extract(event_json, '$.eventType') = '{type}';")!;
        public object? Query(string sql)
        {
            using var connection = new SqliteConnection(Connection);
            connection.Open();
            using var command = new SqliteCommand(sql, connection);
            return command.ExecuteScalar();
        }
        public WebApplicationFactory<Program> Server(bool later = false)
        {
            var config = new Dictionary<string, string?> { ["ConnectionStrings:Relay"] = Connection, ["Relay:Operators:fixture:Bearer"] = Operator };
            foreach (var id in later ? new[] { "one", "two", "three", "later" } : new[] { "one", "two", "three" })
            {
                config[$"Relay:WorkerEnrollments:{id}:BootstrapBearer"] = "synthetic-bootstrap-" + id;
                config[$"Relay:WorkerEnrollments:{id}:MachineId"] = id is "one" or "two" ? "machine-a" : "machine-" + id;
                config[$"Relay:WorkerEnrollments:{id}:AgentId"] = "agent-" + id;
            }
            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(config));
                builder.ConfigureServices(services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero))); });
            });
        }
        public void Dispose() => File.Delete(path);
    }
}
