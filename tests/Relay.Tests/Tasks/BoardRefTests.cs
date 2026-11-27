using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts;
using Relay.Controller.Persistence;

public sealed class BoardRefTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Invalid_references_leave_no_task_retry_or_event_and_do_not_echo_input()
    {
        using var fixture = new Fixture();
        JsonNode?[] invalid = [null, JsonValue.Create(7), JsonValue.Create(true), new JsonObject(), new JsonArray(),
            "", "  ", "line\nbreak", @"(C:\tmp)", @"\foo", "./x", "../x", "/tmp", "file:///tmp", @"\\host\share",
            "prefix fixture-board-operator suffix", "relay-worker-" + new string('a', 64),
            new string('x', 2049), new string('é', 1025)];
        foreach (var boardRef in invalid)
        {
            using var rejected = await fixture.Submit(boardRef);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var body = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(Cancellation));
            Assert.Equal("invalid-request", body.RootElement.GetProperty("code").GetString());
            Assert.Contains(body.RootElement.GetProperty("message").GetString(), new[]
                { "Correct the task manifest fields.", "Correct the task manifest fields or idempotency key." });
        }
        foreach (var table in new[] { "relay_tasks", "relay_idempotency", "relay_events" })
            Assert.Equal(0L, fixture.Query($"SELECT count(*) FROM {table};"));
        Assert.Equal(0L, fixture.Query("SELECT last_sequence FROM relay_stream;"));
        using var accepted = await fixture.Submit("board-item-one");
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("board-item-one")]
    [InlineData("Done 3 / 4 legs")]
    [InlineData("board/item-one")]
    public async Task Reference_round_trips_after_restart_and_participates_in_idempotency(string? boardRef)
    {
        using var fixture = new Fixture();
        using var created = await fixture.Submit(boardRef, omit: boardRef is null);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var original = await created.Content.ReadAsStringAsync(Cancellation);
        using var createdBody = JsonDocument.Parse(original);
        AssertReference(createdBody.RootElement, boardRef);
        fixture.Restart();
        using var replay = await fixture.Submit(boardRef, omit: boardRef is null);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(original, await replay.Content.ReadAsStringAsync(Cancellation));
        using var conflict = await fixture.Submit("different-item");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var error = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal("idempotency-conflict", error.RootElement.GetProperty("code").GetString());
        using var inspected = JsonDocument.Parse(await fixture.Client.GetStringAsync("/tasks/REL-BOARD", Cancellation));
        AssertReference(inspected.RootElement, boardRef);
        using var snapshot = JsonDocument.Parse(await fixture.Client.GetStringAsync("/snapshot", Cancellation));
        AssertReference(Assert.Single(snapshot.RootElement.GetProperty("tasks").EnumerateArray()), boardRef);
        using var events = JsonDocument.Parse(await fixture.Client.GetStringAsync("/events", Cancellation));
        var item = Assert.Single(events.RootElement.GetProperty("events").EnumerateArray());
        Assert.Equal("TaskCreated", item.GetProperty("eventType").GetString());
        AssertReference(item.GetProperty("payload"), boardRef);
        Assert.Equal(1L, fixture.Query("SELECT count(*) FROM relay_events;"));
    }

    [Fact]
    public async Task Maximum_UTF8_reference_is_accepted()
    {
        using var fixture = new Fixture();
        using var response = await fixture.Submit(new string('é', 1024));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("Done 3 / 4 legs", true)]
    [InlineData(@"(C:\tmp)", false)]
    [InlineData(@"\foo", false)]
    [InlineData("./x", false)]
    [InlineData("../x", false)]
    [InlineData("file:///x", false)]
    [InlineData("/x", false)]
    [InlineData("look /tmp/item", false)]
    [InlineData(@"\\host\share", false)]
    [InlineData("board/item", true)]
    [InlineData("look /item", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("x\ny", false)]
    public void Controller_and_shared_pointer_path_rules_match(string input, bool expected)
    {
        var validation = typeof(Program).Assembly.GetType("Relay.Controller.Tasks.TaskValidation")!;
        var method = validation.GetMethod("IsDisplayValue", BindingFlags.Static | BindingFlags.NonPublic)!;
        var controller = Assert.IsType<bool>(method.Invoke(null, [input]));
        var shared = FleetValidation.Pointer(JsonSerializer.SerializeToElement(input));
        Assert.Equal(expected, controller);
        Assert.Equal(controller, shared);
    }

    private static void AssertReference(JsonElement value, string? expected)
    {
        if (expected is null) Assert.False(value.TryGetProperty("boardRef", out _));
        else Assert.Equal(expected, value.GetProperty("boardRef").GetString());
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string path = Path.Combine(AppContext.BaseDirectory, $"board-{Guid.NewGuid():N}.db");
        private readonly string connectionString;
        private WebApplicationFactory<Program> factory = null!;
        public HttpClient Client { get; private set; } = null!;

        public Fixture()
        {
            connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
            DatabaseReadiness.Initialize(connectionString);
            Restart();
        }

        public void Restart()
        {
            Client?.Dispose();
            factory?.Dispose();
            factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:Relay", connectionString);
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Relay:Operators:board:Bearer"] = "fixture-board-operator",
                    ["Relay:Workspaces:board:WriteRoots:0"] = "src"
                }));
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero)));
                });
            });
            Client = factory.CreateClient();
            Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "fixture-board-operator");
        }

        public async Task<HttpResponseMessage> Submit(JsonNode? boardRef, bool omit = false)
        {
            var manifest = new JsonObject
            {
                ["taskId"] = "REL-BOARD", ["title"] = "Synthetic board assignment", ["baseCommit"] = new string('a', 40),
                ["workspaceId"] = "board", ["writePaths"] = new JsonArray("src/**"),
                ["requiredCapabilities"] = new JsonArray(), ["dependsOn"] = new JsonArray(),
                ["priority"] = 0, ["maxAttempts"] = 1, ["deadline"] = "2026-11-28T00:00:00Z"
            };
            if (!omit) manifest["boardRef"] = boardRef?.DeepClone();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/tasks")
            { Content = new StringContent(manifest.ToJsonString(), Encoding.UTF8, "application/json") };
            request.Headers.Add("Idempotency-Key", "board-key");
            return await Client.SendAsync(request, Cancellation);
        }

        public object? Query(string sql)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = new SqliteCommand(sql, connection);
            return command.ExecuteScalar();
        }

        public void Dispose()
        {
            Client.Dispose();
            factory.Dispose();
            File.Delete(path);
        }
    }
}
