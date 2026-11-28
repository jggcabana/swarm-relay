using System.Net;
using System.Net.Http.Json;
using Relay.Contracts.Leases;
using Relay.Contracts.Messages;
using Relay.Contracts.Workers;

namespace Relay.Simulator;

public sealed partial class MockWorker
{
    // Script state contains no client or credential: only this controller talks to the relay.
    private sealed class Script(LeaseAcquisition lease, MockBehavior behavior, DateTimeOffset started)
    {
        public LeaseAcquisition Lease { get; } = lease;
        public MockBehavior Behavior { get; } = behavior;
        public DateTimeOffset Started { get; } = started;
        public string Id => "subagent-" + Lease.AttemptId;
        public int Step;
        public bool QuestionSent;
        public bool Completed;
        public LeaseCompletionRequest? Result;
    }

    private readonly List<Script> slate = [];
    private long inboxAfter;
    private string? inboxStream;

    private async Task TickController(CancellationToken cancellation)
    {
        var worker = registration ?? throw new InvalidOperationException("Register first.");
        var now = clock.GetUtcNow();
        var live = slate.Where(s => !s.Completed).ToArray();
        var running = live.Where(s => s.Behavior != MockBehavior.IdleWithWork).ToArray();
        var sample = new Dictionary<string, object?>
        {
            ["activeLeases"] = live.Select(s => new LeaseProof(s.Lease.LeaseId, s.Lease.FencingToken)).ToArray(),
            ["load"] = new WorkerLoad(running.Length, live.Length, running.Select(s =>
                new SubagentLoad(s.Id, "sol6.1 (simulated)", s.Lease.Task.TaskId,
                    s.Behavior is MockBehavior.Stall or MockBehavior.Hang ? "stalled" : "running")).ToArray()),
            ["resources"] = new { cpuPercent = running.Length * 5, ramPercent = 12, simulated = true }
        };
        if (lastSample is { } previous && now > previous)
        {
            var delta = Math.Min(live.Sum(s => 13L + Sample(s.Lease.Task.TaskId) % 19), options.UsageBudget - spent);
            spent += delta;
            exhausted |= spent >= options.UsageBudget || live.Any(s => s.Behavior == MockBehavior.Exhaustion);
            sample["usage"] = new { intervalStart = previous.UtcDateTime, intervalEnd = now.UtcDateTime,
                source = "simulated", inputTokens = delta, outputTokens = 0, windowPercent = 100.0 * spent / options.UsageBudget };
        }
        sample["exhausted"] = exhausted;
        using var response = await Send($"/workers/{Uri.EscapeDataString(worker.WorkerId)}/heartbeat", worker.Token, sample, cancellation);
        var beat = (await response.Content.ReadFromJsonAsync<WorkerHeartbeat>(cancellation))!;
        lastSample = now;
        var stale = (beat.LeaseDiagnostics ?? []).Where(d => d.Code == "stale-attempt")
            .Select(d => d.LeaseId).ToHashSet(StringComparer.Ordinal);
        slate.RemoveAll(s => !s.Completed && s.Result is null && stale.Contains(s.Lease.LeaseId));

        foreach (var script in slate.ToArray())
        {
            var lease = script.Lease;
            if (!script.Completed)
            {
                var blocked = script.Behavior is MockBehavior.Stall or MockBehavior.Hang or MockBehavior.IdleWithWork;
                if (blocked && !script.QuestionSent)
                {
                    await PostMessage("QUESTION", script, cancellation);
                    script.QuestionSent = true;
                }
                var timedOut = now - script.Started >= options.TaskTimeout;
                if (script.Result is not null || timedOut || script.Behavior is MockBehavior.Failure or MockBehavior.Exhaustion || script.Step >= 3)
                {
                    var success = !timedOut && script.Behavior == MockBehavior.Success;
                    script.Result ??= new LeaseCompletionRequest(lease.FencingToken, lease.Task.BaseCommit,
                        success ? lease.Task.BaseCommit : null, success ? "succeeded" : "failed", OutcomeSummary(lease.Task.Title, success, timedOut, script.Behavior),
                        [new VerificationLeg("test suite (simulated)", success ? "PASS" : "FAIL", success ? null : FailureReason(timedOut, script.Behavior))],
                        success ? null : FailureReason(timedOut, script.Behavior), success ? null : false);
                    try
                    {
                        using var complete = await Send($"/leases/{Uri.EscapeDataString(lease.LeaseId)}/complete", worker.Token,
                            script.Result, cancellation, "mock-" + lease.AttemptId);
                        script.Completed = true;
                    }
                    catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Conflict && stale.Contains(lease.LeaseId))
                    {
                        // Retry an uncertain completion once against durable idempotency. If expired,
                        // abandon it: the relay owns recovery and this controller has no authority.
                        slate.Remove(script);
                        continue;
                    }
                }
                else if (!blocked)
                {
                    using var progress = await Send($"/leases/{Uri.EscapeDataString(lease.LeaseId)}/progress", worker.Token,
                        new LeaseProgressRequest(lease.FencingToken, ProgressSummary(script.Step), (script.Step + 1) * 25)
                        { SubagentId = script.Id }, cancellation);
                    script.Step++;
                }
            }
            if (script.Completed)
            {
                await PostMessage("STATUS", script, cancellation);
                slate.Remove(script);
            }
        }
        using var inboxResponse = await Send($"/messages/inbox?after={inboxAfter}", worker.Token, null, cancellation, method: HttpMethod.Get);
        var inbox = (await inboxResponse.Content.ReadFromJsonAsync<MessageInbox>(cancellation))!;
        if (inboxStream is not null && inboxStream != inbox.StreamId)
        {
            inboxAfter = 0;
            inboxStream = inbox.StreamId;
            return;
        }
        inboxStream = inbox.StreamId;
        foreach (var message in inbox.Messages)
        {
            // Acknowledge receipt only. Payloads are never interpreted as commands or controls.
            using var ack = await Send($"/messages/{Uri.EscapeDataString(message.MessageId)}/ack", worker.Token, null, cancellation);
        }
        inboxAfter = inbox.NextAfter;
        if (exhausted || beat.State != "online") return;
        while (slate.Count < Math.Min(options.Capacity, worker.LeaseCapacity))
        {
            using var claim = await Send($"/workers/{Uri.EscapeDataString(worker.WorkerId)}/leases/acquire", worker.Token, null, cancellation);
            if (claim.StatusCode == HttpStatusCode.NoContent) break;
            var lease = (await claim.Content.ReadFromJsonAsync<LeaseAcquisition>(cancellation))!;
            slate.Add(new Script(lease, options.Behavior ?? (MockBehavior)(Sample(lease.Task.TaskId) % 5), now));
        }
    }

    private async Task PostMessage(string type, Script script, CancellationToken cancellation)
    {
        using var response = await Send("/messages", registration!.Token,
            new MessageRequest(type, "commander", "commander",
                $"{script.Lease.Task.BoardRef ?? script.Lease.Task.TaskId.ToUpperInvariant()} {script.Lease.Task.Title}: " +
                (type == "QUESTION" ? "the brief is ambiguous; needs a commander decision" :
                    script.Result?.Outcome == "succeeded" ? "finished; tests pass (simulated)" : $"stopped; {script.Result?.Reason}"), script.Lease.Task.TaskId),
            cancellation, "mock-" + type + "-" + script.Lease.AttemptId);
    }
}
