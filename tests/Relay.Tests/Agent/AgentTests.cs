using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Relay.Agent;
using Relay.Contracts.Workers;

namespace Relay.Tests.Agent;

public sealed class AgentTests
{
    [Theory]
    [InlineData("http://127.0.0.1:5080", false)]
    [InlineData("http://localhost", false)]
    [InlineData("https://192.168.1.10:5443", true)]
    [InlineData("https://relay.lan", true)]
    [InlineData("https://relay", true)]
    public void Accepts_only_loopback_http_or_pinned_private_https(string url, bool pin)
    {
        var args = new List<string> { url, "device" };
        if (pin) args.AddRange(["--relay-cert", "relay.cer"]);
        Assert.Equal(30, AgentOptions.Parse(args.ToArray(), "fixture-bootstrap").IntervalSeconds);
    }

    [Theory]
    [InlineData("http://192.168.1.10", false)]
    [InlineData("http://192.168.1.10", true)]
    [InlineData("https://8.8.8.8", true)]
    [InlineData("https://relay.example.com", true)]
    [InlineData("https://192.168.1.10", false)]
    [InlineData("https://192.168.1.10/path", true)]
    public void Rejects_unsafe_relay_roots(string url, bool pin)
    {
        var args = new List<string> { url, "device" };
        if (pin) args.AddRange(["--relay-cert", "relay.cer"]);
        Assert.Throws<ArgumentException>(() => AgentOptions.Parse(args.ToArray(), "fixture-bootstrap"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Bootstrap_is_required_without_a_fallback(string? bootstrap) =>
        Assert.Throws<ArgumentException>(() => AgentOptions.Parse(["http://localhost", "device"], bootstrap));

    [Theory]
    [InlineData("0")]
    [InlineData("61")]
    [InlineData("-1")]
    [InlineData("five")]
    public void Rejects_bad_intervals(string interval) => Assert.Throws<ArgumentException>(() =>
        AgentOptions.Parse(["http://localhost", "device", "--interval-seconds", interval], "fixture-bootstrap"));

    [Theory]
    [InlineData("1", 1)]
    [InlineData("5", 5)]
    [InlineData("60", 60)]
    public void Accepts_interval_boundaries(string interval, int expected) => Assert.Equal(expected,
        AgentOptions.Parse(["http://localhost", "device", "--interval-seconds", interval], "fixture-bootstrap").IntervalSeconds);

    [Fact]
    public void Live_offline_window_covers_at_least_three_default_heartbeats()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "demo", "run-live.ps1"))) root = root.Parent;
        Assert.NotNull(root);
        var script = File.ReadAllText(Path.Combine(root.FullName, "demo", "run-live.ps1"));
        var setting = System.Text.RegularExpressions.Regex.Match(script, @"(?m)^\$workerOfflineAfterSeconds\s*=\s*(\d+)\s*$");
        Assert.True(setting.Success, "Live runner must declare its offline window.");
        Assert.True(int.Parse(setting.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
            >= 3 * AgentOptions.DefaultIntervalSeconds, "Live offline window must cover at least three default beats.");
        Assert.Matches(@"Relay__WorkerOfflineAfterSeconds\s*=\s*\$workerOfflineAfterSeconds\s*;", script);
    }

    [Fact]
    public void Whole_machine_counter_deltas_and_unavailable_measurements_are_honest()
    {
        var cpu = new Queue<CpuCounters?>([new(100, 40), new(200, 65), null, new(400, 100)]);
        var ram = new Queue<double?>([80, null, double.NaN]);
        var resources = new SystemResources(() => cpu.Dequeue(), () => ram.Dequeue());
        Assert.Equal(new ResourceSample(75, 80), resources.Sample());
        Assert.Equal(new ResourceSample(null, null), resources.Sample());
        Assert.Equal(new ResourceSample(null, null), resources.Sample());
    }

    [Fact]
    public async Task Heartbeats_have_only_measured_resources_and_never_execute_work()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var handler = new CaptureHandler(request => request.Path == "/workers/register"
            ? Registration(clock) : new(HttpStatusCode.OK));
        using var client = new HttpClient(handler) { BaseAddress = new("http://localhost") };
        var agent = new DeviceAgent(client, Options(), new FixedResources(new(12, null)), clock);
        await agent.TickAsync("fixture-bootstrap", TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(5));
        await agent.TickAsync("fixture-bootstrap", TestContext.Current.CancellationToken);
        var registration = handler.Requests[0].Body;
        Assert.Equal("worker", registration.GetProperty("role").GetString());
        Assert.Empty(registration.GetProperty("capabilities").EnumerateArray());
        Assert.DoesNotContain("simulated", registration.GetProperty("runtime").GetString()!);
        Assert.DoesNotContain("/", registration.GetProperty("runtime").GetString()!);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.True(request.Path is "/workers/register" or "/workers/device/heartbeat"));
        foreach (var request in handler.Requests.Skip(1))
        {
            Assert.Equal("resources", Assert.Single(request.Body.EnumerateObject()).Name);
            var resources = request.Body.GetProperty("resources");
            Assert.False(resources.GetProperty("simulated").GetBoolean());
            Assert.Equal(12, resources.GetProperty("cpuPercent").GetDouble());
            Assert.False(resources.TryGetProperty("ramPercent", out _));
            Assert.Equal(2, resources.EnumerateObject().Count());
        }
    }

    [Fact]
    public async Task Unauthorized_heartbeat_re_registers_and_expiry_refreshes_before_lapse()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var beats = 0;
        using var handler = new CaptureHandler(request => request.Path == "/workers/register" ? Registration(clock)
            : new(++beats == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));
        using var client = new HttpClient(handler) { BaseAddress = new("http://localhost") };
        var agent = new DeviceAgent(client, Options(), new FixedResources(new(null, 50)), clock);
        await Assert.ThrowsAsync<HttpRequestException>(() => agent.TickAsync("fixture-bootstrap", TestContext.Current.CancellationToken));
        await agent.TickAsync("fixture-bootstrap", TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Requests.Count(r => r.Path == "/workers/register"));
        clock.Advance(TimeSpan.FromSeconds(31)); // Token expires at 60 seconds; refresh halfway through its lifetime.
        await agent.TickAsync("fixture-bootstrap", TestContext.Current.CancellationToken);
        Assert.Equal(3, handler.Requests.Count(r => r.Path == "/workers/register"));
        Assert.Equal(3, handler.Requests.Count(r => r.Path == "/workers/device/heartbeat"));
    }

    [Fact]
    public async Task Run_loop_refreshes_short_lived_tokens_before_a_long_heartbeat_interval()
    {
        var clock = new TimerClock();
        var expires = clock.GetUtcNow().AddSeconds(2);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var registrations = 0;
        using var handler = new CaptureHandler(request =>
        {
            if (request.Path != "/workers/register") return new(HttpStatusCode.OK);
            if (++registrations == 2) { Assert.True(clock.GetUtcNow() < expires); stop.Cancel(); }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new WorkerRegistration("device", "machine",
                "device-agent", [], "online", "fixture-issued-token", expires.UtcDateTime)) };
        });
        using var client = new HttpClient(handler) { BaseAddress = new("http://localhost") };
        var agent = new DeviceAgent(client, Options() with { IntervalSeconds = 60 }, new FixedResources(new(null, null)), clock);
        var running = agent.RunAsync("fixture-bootstrap", stop.Token);
        await clock.Scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(2, registrations);
    }

    [Fact]
    public async Task Transient_registration_failure_retries_after_backoff()
    {
        var clock = new TimerClock();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var attempts = 0;
        using var handler = new CaptureHandler(_ =>
        {
            if (++attempts == 1) return new(HttpStatusCode.ServiceUnavailable);
            stop.Cancel();
            return Registration(clock);
        });
        using var client = new HttpClient(handler) { BaseAddress = new("http://localhost") };
        var agent = new DeviceAgent(client, Options(), new FixedResources(new(null, null)), clock);
        var running = agent.RunAsync("fixture-bootstrap", stop.Token);
        await clock.Scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(1, attempts);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(2, attempts);
        Assert.All(handler.Requests, r => Assert.Equal("/workers/register", r.Path));
    }

    private static AgentOptions Options() => AgentOptions.Parse(["http://localhost", "device"], "fixture-bootstrap");
    private static HttpResponseMessage Registration(TimeProvider clock) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new WorkerRegistration("device", "machine", "device-agent", [], "online",
            "fixture-issued-token", clock.GetUtcNow().AddSeconds(60).UtcDateTime))
    };
    private sealed class FixedResources(ResourceSample sample) : IResourceSampler { public ResourceSample Sample() => sample; }
    private sealed class TimerClock : TimeProvider
    {
        private readonly FakeTimeProvider inner = new(DateTimeOffset.UtcNow);
        public TaskCompletionSource Scheduled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();
        public void Advance(TimeSpan amount) => inner.Advance(amount);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = inner.CreateTimer(callback, state, dueTime, period);
            Scheduled.TrySetResult();
            return timer;
        }
    }
    private sealed record Captured(string Path, JsonElement Body);
    private sealed class CaptureHandler(Func<Captured, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation));
            var captured = new Captured(request.RequestUri!.AbsolutePath, document.RootElement.Clone());
            Requests.Add(captured);
            return respond(captured);
        }
    }
}
