using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Relay.Contracts.Leases;
using Relay.Contracts.Workers;

public sealed partial class LeaseLifecycleTests
{
    [Theory]
    [InlineData("foreign-owner", HttpStatusCode.Forbidden, "worker-mismatch")]
    [InlineData("wrong-fence", HttpStatusCode.Conflict, "stale-attempt")]
    [InlineData("expired", HttpStatusCode.Conflict, "stale-attempt")]
    [InlineData("reassigned", HttpStatusCode.Conflict, "stale-attempt")]
    public async Task Rejected_progress_preserves_task_attempts_and_event_sequence(
        string scenario, HttpStatusCode status, string code)
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        using var server = CreateServer(database, clock);
        using var client = server.CreateClient();
        var owner = await Register(client, "worker-one");
        var other = await Register(client, "worker-two");
        await Submit(client, Manifest("guarded-progress"));
        var lease = await Claim(client, owner);

        if (scenario is "expired" or "reassigned")
        {
            clock.Advance(TimeSpan.FromSeconds(11));
        }
        if (scenario == "reassigned")
        {
            var replacement = await Claim(client, other);
            Assert.Equal(lease.Task.TaskId, replacement.Task.TaskId);
            Assert.NotEqual(lease.AttemptId, replacement.AttemptId);
            Assert.Equal(lease.FencingToken + 1, replacement.FencingToken);
        }

        var before = await Inspect(client, lease.Task.TaskId);
        Assert.Equal("leased", before.State);
        Assert.Equal(scenario == "reassigned" ? 2 : 1, before.Attempts!.Length);
        var snapshot = JsonSerializer.Serialize(before);
        var sequence = Sequence(database);
        var eventCount = database.Query("SELECT count(*) FROM relay_events;");
        var report = new LeaseProgressRequest(
            scenario == "wrong-fence" ? lease.FencingToken + 1 : lease.FencingToken,
            "Synthetic progress", 25m);

        using var rejected = await Progress(client, scenario == "foreign-owner" ? other : owner, lease, report);
        await AssertError(rejected, status, code);

        // TaskView includes all attempts, including the replacement when present.
        Assert.Equal(snapshot, JsonSerializer.Serialize(await Inspect(client, lease.Task.TaskId)));
        Assert.Equal(sequence, Sequence(database));
        Assert.Equal(eventCount, database.Query("SELECT count(*) FROM relay_events;"));
    }

    [Fact]
    public async Task Progress_starts_the_attempt_once_and_completion_unlocks_its_dependent()
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one");
        var second = await Register(client, "worker-two");
        await Submit(client, Manifest("prerequisite"));
        await Submit(client, Manifest("dependent") with { DependsOn = ["prerequisite"] });
        var lease = await Claim(client, first);
        Assert.Equal("prerequisite", lease.Task.TaskId);
        using (var waiting = await Acquire(client, second))
        {
            Assert.Equal(HttpStatusCode.NoContent, waiting.StatusCode);
        }

        using (var progress = await Progress(client, first, lease, new(lease.FencingToken, "Working", 12.5m)))
        {
            Assert.Equal(HttpStatusCode.NoContent, progress.StatusCode);
            Assert.Empty(await progress.Content.ReadAsStringAsync(Cancellation));
        }
        using (var progress = await Progress(client, first, lease, new(lease.FencingToken, "Still working", null)))
        {
            Assert.Equal(HttpStatusCode.NoContent, progress.StatusCode);
        }

        var running = await Inspect(client, "prerequisite");
        Assert.Equal("running", running.State);
        Assert.Equal("running", Assert.Single(running.Attempts!).State);
        var result = Success(lease) with
        {
            Verification = [new("dotnet test", "PASS", null), new("docker compose config", "NOT-RUN", "Docker unavailable")]
        };
        using (var complete = await Complete(client, first, lease, result, "result-key"))
        {
            Assert.Equal(new LeaseCompletion("prerequisite", lease.AttemptId, "succeeded", "completed"),
                await ReadCompletion(complete));
        }
        Assert.Equal("dependent", (await Claim(client, second)).Task.TaskId);

        var finished = Assert.Single((await Inspect(client, "prerequisite")).Attempts!);
        Assert.Equal("completed", finished.State);
        Assert.Equal("succeeded", finished.Outcome);
        Assert.Equal(Start.UtcDateTime, finished.FinishedAt);
        var journal = EventsFor(database, "prerequisite");
        Assert.Equal(["TaskCreated", "TaskAssigned", "TaskStarted", "TaskProgressReported", "TaskProgressReported",
                "TaskCompleted"], journal.Select(Type));
        Assert.Equal(12.5m, journal[3].GetProperty("payload").GetProperty("progressPercent").GetDecimal());
        Assert.False(journal[4].GetProperty("payload").TryGetProperty("progressPercent", out _));
        Assert.All(journal.Skip(1), item => Assert.Equal(lease.AttemptId, item.GetProperty("attemptId").GetString()));
        var verification = journal[^1].GetProperty("payload").GetProperty("verification");
        Assert.Equal("PASS", verification[0].GetProperty("status").GetString());
        Assert.Equal("Docker unavailable", verification[1].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Exact_completion_replay_survives_rotation_restart_and_unrelated_expiry()
    {
        using var database = new LeaseDatabase();
        var clock = new FakeTimeProvider(Start);
        WorkerRegistration first;
        LeaseAcquisition lease;
        LeaseCompletionRequest request;
        string originalBody;
        using (var server = CreateServer(database, clock))
        using (var client = server.CreateClient())
        {
            first = await Register(client, "worker-one");
            await Submit(client, Manifest("finished"));
            lease = await Claim(client, first);
            request = Success(lease);
            using var success = await Complete(client, first, lease, request, "same-key");
            Assert.Equal(HttpStatusCode.OK, success.StatusCode);
            originalBody = await success.Content.ReadAsStringAsync(Cancellation);
            await Submit(client, Manifest("unrelated-due", deadlineSeconds: 5));
        }

        clock.Advance(TimeSpan.FromSeconds(10));
        using var restarted = CreateServer(database, clock);
        using var restartedClient = restarted.CreateClient();
        var refreshed = await Register(restartedClient, "worker-one");
        var sequence = Sequence(database);
        using (var expiredToken = await Complete(restartedClient, first, lease, request, "same-key"))
        {
            await AssertError(expiredToken, HttpStatusCode.Unauthorized, "unauthorized");
        }

        // Use a different JSON field order and omit the optional null values.
        using (var replay = await Send(restartedClient, HttpMethod.Post, CompletionRoute(lease.LeaseId), refreshed.Token,
            new { request.Outcome, request.FencingToken, request.Verification, request.Summary, request.HeadCommit, request.BaseCommit },
            idempotencyKey: "same-key"))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(originalBody, await replay.Content.ReadAsStringAsync(Cancellation));
        }
        Assert.Equal("queued", (await Inspect(restartedClient, "unrelated-due")).State);
        Assert.Equal(sequence, Sequence(database));

        using (var conflict = await Complete(restartedClient, refreshed, lease, request with { Summary = "Different" }, "same-key"))
        {
            await AssertError(conflict, HttpStatusCode.Conflict, "idempotency-conflict");
        }
        using (var conflict = await Send(restartedClient, HttpMethod.Post, CompletionRoute("different-lease"), refreshed.Token,
            request, idempotencyKey: "same-key"))
        {
            await AssertError(conflict, HttpStatusCode.Conflict, "idempotency-conflict");
        }
        Assert.Equal(sequence, Sequence(database));
        using (var duplicate = await Complete(restartedClient, refreshed, lease, request, "different-key"))
        {
            await AssertError(duplicate, HttpStatusCode.Conflict, "already-completed");
        }
        Assert.Equal(sequence + 1, Sequence(database));
        Assert.Equal("duplicate", EventsFor(database, "finished")[^1].GetProperty("payload").GetProperty("code").GetString());
        Assert.Equal(1L, database.Query("SELECT count(*) FROM relay_idempotency WHERE operation = 'complete';"));
    }

    [Fact]
    public async Task Failure_requeues_then_poisons_and_prior_outcome_precedes_reassignment()
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one");
        var second = await Register(client, "worker-two");
        await Submit(client, Manifest("two-attempts", maxAttempts: 2));
        var lease = await Claim(client, first);
        var failure = Failure(lease, retryable: true);
        using (var failed = await Complete(client, first, lease, failure, "shared-key"))
        {
            Assert.Equal("queued", (await ReadCompletion(failed)).State);
        }

        var replacement = await Claim(client, second);
        Assert.Equal(lease.FencingToken + 1, replacement.FencingToken);
        using (var replay = await Complete(client, first, lease, failure, "shared-key"))
        {
            Assert.Equal("queued", (await ReadCompletion(replay)).State);
        }
        using (var duplicate = await Complete(client, first, lease,
            failure with { BaseCommit = new('c', 40) }, "different-key"))
        {
            await AssertError(duplicate, HttpStatusCode.Conflict, "already-completed");
        }
        using (var stale = await Complete(client, first, lease,
            failure with { FencingToken = replacement.FencingToken, BaseCommit = new('c', 40) }, "different-key"))
        {
            await AssertError(stale, HttpStatusCode.Conflict, "stale-attempt");
        }
        using (var exhausted = await Complete(client, second, replacement, Failure(replacement, retryable: true), "shared-key"))
        {
            Assert.Equal("failed", (await ReadCompletion(exhausted)).State);
        }

        var attempts = (await Inspect(client, "two-attempts")).Attempts!;
        Assert.Equal(2, attempts.Length);
        Assert.All(attempts, attempt => Assert.Equal("failed", attempt.Outcome));
        Assert.Equal(["TaskCreated", "TaskAssigned", "TaskFailed", "TaskRequeued", "TaskAssigned",
            "ResultRejected", "ResultRejected", "TaskFailed", "TaskPoisoned"],
            EventsFor(database, "two-attempts").Select(Type));
        Assert.Equal(2L, database.Query("SELECT count(*) FROM relay_idempotency WHERE operation = 'complete';"));
        Assert.Equal("fixture assertion failed", database.Query("""
            SELECT json_extract(request_json, '$.request.verification[0].reason')
            FROM relay_idempotency WHERE principal_id = 'worker-one' AND operation = 'complete';
            """));

        await Submit(client, Manifest("terminal"));
        var terminal = await Claim(client, first);
        using (var failed = await Complete(client, first, terminal, Failure(terminal, retryable: false), "terminal-key"))
        {
            Assert.Equal("failed", (await ReadCompletion(failed)).State);
        }
        Assert.Equal(["TaskCreated", "TaskAssigned", "TaskFailed"], EventsFor(database, "terminal").Select(Type));
    }

    [Fact]
    public async Task Invalid_foreign_and_stale_base_reports_preserve_authority_and_hide_input()
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();
        var first = await Register(client, "worker-one");
        var second = await Register(client, "worker-two");
        await Submit(client, Manifest("guarded"));
        var lease = await Claim(client, first);
        var request = Success(lease);
        var sequence = Sequence(database);

        using (var missing = await Send(client, HttpMethod.Post, CompletionRoute("unknown-lease"), first.Token,
            request, idempotencyKey: "result"))
        {
            await AssertError(missing, HttpStatusCode.NotFound, "not-found");
        }
        using (var foreign = await Complete(client, second, lease, request, "result"))
        {
            await AssertError(foreign, HttpStatusCode.Forbidden, "worker-mismatch");
        }
        using (var noKey = await Complete(client, first, lease, request, null))
        {
            await AssertError(noKey, HttpStatusCode.BadRequest, "invalid-request");
        }
        using (var progress = await Progress(client, first, lease, new(lease.FencingToken, first.Token, 12)))
        {
            await AssertError(progress, HttpStatusCode.BadRequest, "invalid-request");
            Assert.DoesNotContain(first.Token, await progress.Content.ReadAsStringAsync(Cancellation), StringComparison.Ordinal);
        }
        using (var progress = await Progress(client, first, lease, new(lease.FencingToken, "Working", 101)))
        {
            await AssertError(progress, HttpStatusCode.BadRequest, "invalid-request");
        }
        foreach (var invalid in new[]
        {
            request with { Verification = [new("dotnet test", "FAIL", null)] },
            request with { Verification = [new("dotnet test", "PASS", Operator)] },
            request with { Summary = "Output in /fixture/private" },
            request with { HeadCommit = null },
            request with { Outcome = "failed", Retryable = true },
        })
        {
            using var response = await Complete(client, first, lease, invalid, "result");
            await AssertError(response, HttpStatusCode.BadRequest, "invalid-request");
        }
        using (var invalidKey = await Complete(client, first, lease, request, Bootstrap("worker-two")))
        {
            await AssertError(invalidKey, HttpStatusCode.BadRequest, "invalid-request");
        }
        Assert.Equal(sequence, Sequence(database));

        using (var rejected = await Complete(client, first, lease, request with { BaseCommit = new('c', 40) }, "result"))
        {
            await AssertError(rejected, HttpStatusCode.Conflict, "stale-base");
        }
        Assert.Equal("leased", (await Inspect(client, "guarded")).State);
        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_idempotency WHERE operation = 'complete';"));
        var audit = EventsFor(database, "guarded")[^1];
        Assert.Equal("stale-base", audit.GetProperty("payload").GetProperty("code").GetString());
        Assert.DoesNotContain(new string('c', 40), audit.GetRawText(), StringComparison.Ordinal);

        using var success = await Complete(client, first, lease, request, "result");
        Assert.Equal("completed", (await ReadCompletion(success)).State);
    }

    [Fact]
    public async Task Terminal_journal_failure_rolls_back_task_attempt_key_and_sequence()
    {
        using var database = new LeaseDatabase();
        using var server = CreateServer(database, new FakeTimeProvider(Start));
        using var client = server.CreateClient();
        var worker = await Register(client, "worker-one");
        await Submit(client, Manifest("atomic-result"));
        var lease = await Claim(client, worker);
        var sequence = Sequence(database);

        database.Query("""
            CREATE TRIGGER reject_result BEFORE INSERT ON relay_events
            WHEN json_extract(NEW.event_json, '$.eventType') = 'TaskCompleted'
            BEGIN SELECT RAISE(ABORT, 'fixture journal unavailable'); END;
            """);
        try
        {
            using var failed = await Complete(client, worker, lease, Success(lease), "retry-result");
            await AssertError(failed, HttpStatusCode.ServiceUnavailable, "not-ready");
            var observed = await Inspect(client, "atomic-result");
            Assert.Equal("leased", observed.State);
            var attempt = Assert.Single(observed.Attempts!);
            Assert.Null(attempt.FinishedAt);
            Assert.Null(attempt.Outcome);
            Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_idempotency WHERE operation = 'complete';"));
            Assert.Equal(sequence, Sequence(database));
        }
        finally
        {
            database.Query("DROP TRIGGER reject_result;");
        }

        using var success = await Complete(client, worker, lease, Success(lease), "retry-result");
        Assert.Equal("completed", (await ReadCompletion(success)).State);
        Assert.Equal(sequence + 1, Sequence(database));
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(120, true)]
    public async Task Contended_completion_samples_expiry_under_write_authority(int deadlineSeconds, bool canReassign)
    {
        using var database = new LeaseDatabase();
        using var clock = new ClaimGateClock();
        using var server = CreateServer(database, clock);
        using var firstClient = server.CreateClient();
        using var secondClient = server.CreateClient();
        var first = await Register(firstClient, "worker-one");
        var second = await Register(secondClient, "worker-two");
        await Submit(firstClient, Manifest("boundary", deadlineSeconds: deadlineSeconds));
        var original = await Claim(firstClient, first);
        var sequence = Sequence(database);

        clock.Arm();
        var finishing = Task.Run(() => Complete(firstClient, first, original, Success(original), "at-boundary"), Cancellation);
        try
        {
            await clock.WriteAuthorityAcquired.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
            clock.Advance(original.ExpiresAt - Start.UtcDateTime);
            using var competing = await Acquire(secondClient, second);
            await AssertError(competing, HttpStatusCode.ServiceUnavailable, "not-ready");
            Assert.False(finishing.IsCompleted);
            Assert.Equal(sequence, Sequence(database));
        }
        finally
        {
            clock.Release();
        }

        using (var rejected = await finishing)
        {
            await AssertError(rejected, HttpStatusCode.Conflict, "stale-attempt");
        }

        Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_idempotency WHERE operation = 'complete';"));
        if (canReassign)
        {
            var replacement = await Claim(secondClient, second);
            Assert.Equal(original.FencingToken + 1, replacement.FencingToken);
            using var late = await Complete(firstClient, first, original, Success(original), "after-reassign");
            await AssertError(late, HttpStatusCode.Conflict, "stale-attempt");
            Assert.Equal(replacement.AttemptId, (await Inspect(firstClient, "boundary")).Attempts![1].AttemptId);
        }
        else
        {
            using var ineligible = await Acquire(secondClient, second);
            Assert.Equal(HttpStatusCode.NoContent, ineligible.StatusCode);
            Assert.Equal("expired", (await Inspect(firstClient, "boundary")).State);
            Assert.Single(EventsFor(database, "boundary"), item => Type(item) == "TaskExpired");
        }
        Assert.DoesNotContain(EventsFor(database, "boundary"), item => Type(item) == "TaskCompleted");
    }

    [Fact]
    public async Task Contended_completion_can_retry_after_renewal_extends_the_fence()
    {
        using var database = new LeaseDatabase();
        using var clock = new ClaimGateClock();
        using var server = CreateServer(database, clock);
        using var heartbeatClient = server.CreateClient();
        using var resultClient = server.CreateClient();
        var worker = await Register(heartbeatClient, "worker-one");
        await Submit(heartbeatClient, Manifest("renew-before-complete"));
        var lease = await Claim(heartbeatClient, worker);
        clock.Advance(TimeSpan.FromSeconds(6));

        clock.Arm();
        var renewal = Task.Run(() => Beat(heartbeatClient, worker, new LeaseProof(lease.LeaseId, lease.FencingToken)),
            Cancellation);
        try
        {
            await clock.WriteAuthorityAcquired.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
            using var busy = await Complete(resultClient, worker, lease, Success(lease), "after-renew");
            await AssertError(busy, HttpStatusCode.ServiceUnavailable, "not-ready");
            Assert.False(renewal.IsCompleted);
            Assert.Equal(0L, database.Query("SELECT count(*) FROM relay_idempotency WHERE operation = 'complete';"));
        }
        finally
        {
            clock.Release();
        }

        var heartbeat = await renewal;
        Assert.Equal(Start.AddSeconds(16).UtcDateTime, heartbeat.Renewal?.ExpiresAt);
        clock.Advance(TimeSpan.FromSeconds(4));
        using var accepted = await Complete(resultClient, worker, lease, Success(lease), "after-renew");
        Assert.Equal("completed", (await ReadCompletion(accepted)).State);
        Assert.Equal(["TaskCreated", "TaskAssigned", "HeartbeatReceived", "TaskCompleted"],
            EventsFor(database, "renew-before-complete").Select(Type));
    }

    private static LeaseCompletionRequest Success(LeaseAcquisition lease) =>
        new(lease.FencingToken, lease.Task.BaseCommit, new('b', 40), "succeeded", "Synthetic result",
            [new("dotnet test", "PASS", null)], null, null);

    private static LeaseCompletionRequest Failure(LeaseAcquisition lease, bool retryable) =>
        new(lease.FencingToken, lease.Task.BaseCommit, null, "failed", "Synthetic failure",
            [new("dotnet test", "FAIL", "fixture assertion failed")], "fixture assertion failed", retryable);

    private static Task<HttpResponseMessage> Progress(
        HttpClient client, WorkerRegistration worker, LeaseAcquisition lease, LeaseProgressRequest report) =>
        Send(client, HttpMethod.Post, $"/leases/{lease.LeaseId}/progress", worker.Token, report);

    private static Task<HttpResponseMessage> Complete(
        HttpClient client, WorkerRegistration worker, LeaseAcquisition lease, LeaseCompletionRequest report, string? key) =>
        Send(client, HttpMethod.Post, CompletionRoute(lease.LeaseId), worker.Token, report, idempotencyKey: key);

    private static string CompletionRoute(string leaseId) => $"/leases/{leaseId}/complete";

    private static async Task<LeaseCompletion> ReadCompletion(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<LeaseCompletion>(await response.Content.ReadFromJsonAsync<LeaseCompletion>(Cancellation));
    }

    private static long Sequence(LeaseDatabase database) =>
        Assert.IsType<long>(database.Query("SELECT last_sequence FROM relay_stream;"));

    private static JsonElement[] EventsFor(LeaseDatabase database, string task) =>
        database.Events().Where(item => item.GetProperty("taskId").GetString() == task).ToArray();

    private static string? Type(JsonElement item) => item.GetProperty("eventType").GetString();
}
