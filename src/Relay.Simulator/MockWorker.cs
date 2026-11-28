using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Relay.Contracts.Leases;
using Relay.Contracts.Workers;

namespace Relay.Simulator;

/// <summary>Serial pull loop. Execution and measurements are synthetic; no commands execute.</summary>
public sealed partial class MockWorker(HttpClient client, TimeProvider clock, WorkerOptions options)
{
    private WorkerRegistration? registration;
    private string? enrollment;
    private LeaseAcquisition? active;
    private MockBehavior behavior;
    private int step;
    private DateTimeOffset started;
    private DateTimeOffset? lastSample;
    private long spent;
    private bool exhausted;
    private int ticking;
    public long Spent => spent;
    public bool Exhausted => exhausted;

    public async Task RunAsync(string bootstrap, string ownershipDirectory, CancellationToken cancellation = default)
    {
        options.Validate();
        using var ownership = WorkerOwnership.Acquire(ownershipDirectory, client.BaseAddress!, options.WorkerId);
        using var timeout = new CancellationTokenSource(options.RunTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try
        {
            enrollment = bootstrap;
            while (true)
            {
                await TickAsync(linked.Token);
                await Task.Delay(options.TickInterval, clock, linked.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested) { }
    }

    // Hosts driving ticks themselves must hold WorkerOwnership before registration.
    public async Task RegisterAsync(string bootstrap, CancellationToken cancellation = default)
    {
        options.Validate();
        enrollment = bootstrap;
        using var response = await Send("/workers/register", bootstrap,
            new WorkerRegistrationRequest(options.Capabilities, options.ControllerMode ? "controller" : "mock",
                options.ControllerMode ? "opus-5.5 medium (simulated)" : "deterministic-mock-v1 (simulated)")
            { LeaseCapacity = options.ControllerMode ? options.Capacity : null }, cancellation);
        registration = await response.Content.ReadFromJsonAsync<WorkerRegistration>(cancellation)
            ?? throw new InvalidOperationException("Missing registration.");
        if (registration.WorkerId != options.WorkerId)
            throw new InvalidOperationException("Enrollment does not match ownership identity.");
        lastSample ??= clock.GetUtcNow();
    }

    public async Task TickAsync(CancellationToken cancellation = default)
    {
        if (Interlocked.Exchange(ref ticking, 1) != 0) throw new InvalidOperationException("Overlapping worker ticks.");
        try
        {
            if (registration is null && enrollment is not null) await RegisterAsync(enrollment, cancellation);
            if (options.ControllerMode) await TickController(cancellation);
            else await TickCore(cancellation);
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Unauthorized && enrollment is not null)
        { registration = null; } // Re-enroll on the next tick; retain pending fenced outcomes.
        catch (HttpRequestException error) when (error.StatusCode is null or HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests || (int?)error.StatusCode >= 500) { }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { } // HttpClient timeout.
        finally { Volatile.Write(ref ticking, 0); }
    }

    private async Task TickCore(CancellationToken cancellation)
    {
        var worker = registration ?? throw new InvalidOperationException("Register first.");
        var now = clock.GetUtcNow();
        var timedOut = active is not null && now - started >= options.TaskTimeout;
        if (active is not null && behavior == MockBehavior.Hang)
        {
            if (!timedOut) return; // Hang stops progress and liveness, but is time bounded.
            active = null; // Abandon authority. Relay server expiry handles recovery; never send a late result.
        }
        var sample = new Dictionary<string, object?>
        {
            ["exhausted"] = exhausted,
            ["resources"] = new { cpuPercent = active is null ? 0 : 25, ramPercent = 12, simulated = true }
        };
        if (active is not null) sample["activeLease"] = new LeaseProof(active.LeaseId, active.FencingToken);
        if (lastSample is { } previous && now > previous)
        {
            var delta = active is null ? 0 : Math.Min(13L + Sample(active.Task.TaskId) % 19, options.UsageBudget - spent);
            spent += delta;
            exhausted |= spent >= options.UsageBudget || active is not null && behavior == MockBehavior.Exhaustion;
            sample["exhausted"] = exhausted;
            sample["usage"] = new { intervalStart = previous.UtcDateTime, intervalEnd = now.UtcDateTime,
                source = "simulated", inputTokens = delta, outputTokens = 0,
                windowPercent = 100.0 * spent / options.UsageBudget };
        }
        using var beatResponse = await Send($"/workers/{Uri.EscapeDataString(worker.WorkerId)}/heartbeat", worker.Token, sample, cancellation);
        var beat = (await beatResponse.Content.ReadFromJsonAsync<WorkerHeartbeat>(cancellation))!;
        lastSample = now;
        if (beat.Diagnostics.Contains("stale-attempt")) active = null;
        if (active is not null)
        {
            if (timedOut || behavior is MockBehavior.Failure or MockBehavior.Exhaustion || step >= 3)
            {
                var success = !timedOut && behavior == MockBehavior.Success;
                var result = new LeaseCompletionRequest(active.FencingToken, active.Task.BaseCommit,
                    success ? active.Task.BaseCommit : null, success ? "succeeded" : "failed", OutcomeSummary(active.Task.Title, success, timedOut, behavior),
                    [new VerificationLeg("test suite (simulated)", success ? "PASS" : "FAIL", success ? null : FailureReason(timedOut, behavior))],
                    success ? null : FailureReason(timedOut, behavior), success ? null : false);
                using var complete = await Send($"/leases/{Uri.EscapeDataString(active.LeaseId)}/complete", worker.Token,
                    result, cancellation, "mock-" + active.AttemptId);
                active = null;
            }
            else if (behavior != MockBehavior.Stall)
            {
                using var progress = await Send($"/leases/{Uri.EscapeDataString(active.LeaseId)}/progress", worker.Token,
                    new LeaseProgressRequest(active.FencingToken, ProgressSummary(step), ++step * 25), cancellation);
            }
            return;
        }
        if (exhausted || beat.State != "online") return;
        using var claim = await Send($"/workers/{Uri.EscapeDataString(worker.WorkerId)}/leases/acquire", worker.Token, null, cancellation);
        if (claim.StatusCode == HttpStatusCode.NoContent) return;
        active = (await claim.Content.ReadFromJsonAsync<LeaseAcquisition>(cancellation))!;
        behavior = options.Behavior ?? (MockBehavior)(Sample(active.Task.TaskId) % 5);
        started = now;
        step = 0;
    }

    public uint Sample(string taskId) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
        SHA256.HashData(Encoding.UTF8.GetBytes(options.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + taskId)));

    private async Task<HttpResponseMessage> Send(string route, string bearer, object? body,
        CancellationToken cancellation, string? key = null, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (body is not null) request.Content = JsonContent.Create(body);
        var response = await client.SendAsync(request, cancellation);
        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            var code = "unknown-error";
            using (response)
            {
                try
                {
                    using var error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation),
                        cancellationToken: cancellation);
                    if (error.RootElement.ValueKind == JsonValueKind.Object
                        && error.RootElement.TryGetProperty("code", out var field) && field.ValueKind == JsonValueKind.String
                        && field.GetString() is { Length: > 0 and <= 64 } value
                        && value.All(c => c is >= 'a' and <= 'z' or '-')) code = value;
                }
                catch (JsonException) { } // Empty/non-JSON errors still retain the HTTP status.
            }
            throw new HttpRequestException($"Mock worker request rejected: HTTP {(int)status}, code {code}.", null, status);
        }
        return response;
    }
}
