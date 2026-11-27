using System.Text.Json;
using Relay.Simulator.Executors;

public sealed class CodexRunnerAdapterTests
{
    private sealed class FakeRunner(Func<ProcessSpec, ProcessOutcome> codex, int verifyExit = 0) : IProcessRunner
    {
        public List<ProcessSpec> Calls { get; } = [];
        public async Task<ProcessOutcome> RunAsync(ProcessSpec spec, CancellationToken cancellation)
        {
            Calls.Add(spec);
            if (spec.FileName == "git")
            {
                if (spec.Arguments[0] == "init") Directory.CreateDirectory(Path.Combine(spec.WorkingDirectory, ".git"));
                return new(0, false, "", TimeSpan.Zero);
            }
            if (spec.FileName == "python") return new(verifyExit, false, "", TimeSpan.Zero);
            await Task.Yield();
            return codex(spec);
        }
    }

    private static string Jsonl(params object[] lines) => string.Join('\n', lines.Select(l => JsonSerializer.Serialize(l))) + "\n";
    private static readonly string Usage = Jsonl(
        new { type = "thread.started", thread_id = "t" },
        new { type = "item.completed", item = new { id = "i0", type = "agent_message", text = "Implemented slugify in C:\\Users\\someone\\x\\src\\slug.py with token sk-abcdefghijklmnopqrstuv." } },
        new { type = "turn.completed", usage = new { input_tokens = 1200, cached_input_tokens = 300, output_tokens = 80 } });

    private static CodexRunnerOptions Options(string root) => new() { WorkspaceRoot = root, CodexPath = "codex", Timeout = TimeSpan.FromSeconds(9) };
    private static string Root() => Path.Combine(Path.GetTempPath(), "relay-runner-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Refuses_any_task_other_than_the_fixed_workload_before_starting_a_process()
    {
        var runner = new FakeRunner(_ => throw new InvalidOperationException("must not run"));
        var adapter = new CodexRunnerAdapter(runner, Options(Root()));
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.RunAsync("rm -rf /"));
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.RunAsync("FIXTURE-SLUGIFY"));
        Assert.Empty(runner.Calls);
        Assert.True(CodexRunnerAdapter.Accepts(CodexRunnerAdapter.WorkloadId));
    }

    [Fact]
    public async Task Runs_the_fixed_prompt_in_a_disposable_workspace_and_reports_runner_usage()
    {
        var root = Root();
        string? workspace = null;
        var runner = new FakeRunner(spec =>
        {
            workspace = spec.WorkingDirectory;
            File.WriteAllText(Path.Combine(workspace, "src", "slug.py"), "def slugify(text):\n    return 'x'\n");
            return new(0, false, Usage, TimeSpan.FromSeconds(4));
        });
        var report = await new CodexRunnerAdapter(runner, Options(root)).RunAsync(CodexRunnerAdapter.WorkloadId);

        var codex = runner.Calls.Single(c => c.FileName == "codex");
        Assert.Equal(["exec", "-m", "gpt-6.1-sol", "-s", "workspace-write", "-C", workspace!, "--json", "--ephemeral", CodexRunnerAdapter.Prompt], codex.Arguments);
        Assert.Equal(TimeSpan.FromSeconds(9), codex.Timeout);
        Assert.StartsWith(root, workspace);
        Assert.DoesNotContain(runner.Calls, c => c.FileName == "git" && c.Arguments.Contains("commit"));
        Assert.Equal(("succeeded", 1200L, 80L, "codex-jsonl turn.completed.usage"), (report.Outcome, report.InputTokens!.Value, report.OutputTokens!.Value, report.UsageSource));
        Assert.Equal(["src/slug.py"], report.ChangedPaths);
        Assert.False(report.TestsModified);
        Assert.Equal("PASS", report.Verification.Status);
        Assert.NotNull(report.ChangeDigest);
        Assert.DoesNotContain("Users", report.Summary);
        Assert.DoesNotContain("sk-", report.Summary);
        Assert.False(Directory.Exists(workspace), "disposable workspace removed");
    }

    [Fact]
    public async Task Timeout_and_missing_usage_are_reported_as_failure_and_null_not_zero()
    {
        var runner = new FakeRunner(_ => new(null, true, "not json\n", TimeSpan.FromSeconds(9)));
        var report = await new CodexRunnerAdapter(runner, Options(Root())).RunAsync(CodexRunnerAdapter.WorkloadId);
        Assert.True(report.TimedOut);
        Assert.Equal("failed", report.Outcome);
        Assert.Null(report.InputTokens);
        Assert.Null(report.OutputTokens);
        Assert.Null(report.UsageSource);
        Assert.Equal("NOT-RUN", report.Verification.Status);
        Assert.DoesNotContain(runner.Calls, c => c.FileName == "python");
    }

    [Fact]
    public async Task Editing_the_tests_fails_the_run_and_skips_host_verification()
    {
        var runner = new FakeRunner(spec =>
        {
            File.WriteAllText(Path.Combine(spec.WorkingDirectory, "tests", "test_slug.py"), "");
            return new(0, false, Usage, TimeSpan.FromSeconds(1));
        });
        var report = await new CodexRunnerAdapter(runner, Options(Root())).RunAsync(CodexRunnerAdapter.WorkloadId);
        Assert.True(report.TestsModified);
        Assert.Equal("failed", report.Outcome);
        Assert.Equal(("NOT-RUN", "tests were modified"), (report.Verification.Status, report.Verification.Reason));
        Assert.DoesNotContain(runner.Calls, c => c.FileName == "python"); // Never execute over tampered tests.
    }

    [Theory]
    [InlineData("see /tmp/relay-runner/x/src/slug.py", "see <path>")]
    [InlineData("in ~/work/slug.py done", "in <path> done")]
    [InlineData(@"share \\host\c$\x ok", "share <path> ok")]
    [InlineData("jwt eyJhbGciOiJI.eyJzdWIiOiIx.c2lnbmF0dXJl end", "jwt <redacted> end")]
    public void Sanitize_removes_paths_and_credential_shapes(string input, string expected) =>
        Assert.Equal(expected, CodexRunnerAdapter.Sanitize(input));

    [Fact]
    public void Sanitize_removes_access_key_shapes()
    {
        // Assembled at runtime so no key-shaped literal sits in the source for secret scanners.
        var shape = string.Concat("AK", "IA", new string('Q', 16));
        Assert.Equal("key <redacted> end", CodexRunnerAdapter.Sanitize($"key {shape} end"));
    }

    [Fact]
    public async Task Reported_changed_paths_are_bounded()
    {
        var runner = new FakeRunner(spec =>
        {
            for (var i = 0; i < 70; i++) File.WriteAllText(Path.Combine(spec.WorkingDirectory, "src", $"f{i}.py"), "");
            return new(0, false, Usage, TimeSpan.FromSeconds(1));
        });
        var report = await new CodexRunnerAdapter(runner, Options(Root())).RunAsync(CodexRunnerAdapter.WorkloadId);
        Assert.Equal(CodexRunnerAdapter.MaxReportedPaths, report.ChangedPaths.Count);
        Assert.Equal(70, report.ChangedPathCount);
    }

    [Fact]
    public void Parses_usage_across_turns_and_ignores_malformed_lines()
    {
        var (input, output, message) = CodexRunnerAdapter.ParseJsonl(Usage + "{broken\n" + Jsonl(
            new { type = "turn.completed", usage = new { input_tokens = 5, output_tokens = 2 } }));
        Assert.Equal((1205L, 82L), (input!.Value, output!.Value));
        Assert.StartsWith("Implemented slugify", message);
        Assert.Equal((null, null, null), CodexRunnerAdapter.ParseJsonl(Jsonl(new { type = "turn.completed" })));
    }

    /// <summary>
    /// Real runner smoke (docs/demo/runner-adapter.md). Off by default: it needs the signed-in Codex CLI and
    /// Python, and spends a few seconds of the owner's runner quota. Set RELAY_RUNNER_SMOKE=1 to run it.
    /// </summary>
    [Fact]
    public async Task Real_runner_smoke_when_enabled()
    {
        if (Environment.GetEnvironmentVariable("RELAY_RUNNER_SMOKE") != "1") return;
        var report = await new CodexRunnerAdapter(new SystemProcessRunner(), new CodexRunnerOptions())
            .RunAsync(CodexRunnerAdapter.WorkloadId);
        var output = Environment.GetEnvironmentVariable("RELAY_RUNNER_SMOKE_REPORT");
        if (!string.IsNullOrEmpty(output))
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Assert.False(report.TimedOut);
        Assert.Equal("succeeded", report.Outcome);
        Assert.Equal("PASS", report.Verification.Status);
        Assert.False(report.TestsModified);
    }
}
