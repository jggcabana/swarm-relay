using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Relay.Simulator.Executors;

/// <summary>
/// Bounded adapter for one real local runner (REL-012). It runs exactly one fixed synthetic
/// workload, <see cref="WorkloadId"/>, in a fresh disposable git workspace through the
/// already signed-in Codex CLI (<c>codex exec</c>, workspace-write sandbox, stdin closed,
/// hard timeout). The prompt and verification are constants: nothing from a task payload is
/// ever executed or forwarded. Not the default executor; the deterministic simulator is.
/// </summary>
public sealed partial class CodexRunnerAdapter(IProcessRunner processes, CodexRunnerOptions options)
{
    public const string WorkloadId = "fixture-slugify";
    public const string Prompt =
        "Implement the slugify function in src/slug.py so that every test in tests/test_slug.py passes. " +
        "Do not modify anything under tests/. Do not add dependencies or use the network. Keep the change minimal.";

    private static readonly IReadOnlyDictionary<string, string> Fixture = new Dictionary<string, string>
    {
        ["src/slug.py"] = "def slugify(text: str) -> str:\n    \"\"\"Lowercase, ASCII words joined by single hyphens.\"\"\"\n    raise NotImplementedError\n",
        ["src/__init__.py"] = "",
        ["tests/__init__.py"] = "",
        ["tests/test_slug.py"] =
            "import unittest\nfrom src.slug import slugify\n\n\nclass SlugTests(unittest.TestCase):\n" +
            "    def test_words(self):\n        self.assertEqual(slugify('Hello World'), 'hello-world')\n\n" +
            "    def test_punctuation_and_spaces(self):\n        self.assertEqual(slugify('  Relay: lease & fence!  '), 'relay-lease-fence')\n\n" +
            "    def test_repeated_separators(self):\n        self.assertEqual(slugify('a--b__c'), 'a-b-c')\n\n" +
            "    def test_empty(self):\n        self.assertEqual(slugify('!!!'), '')\n",
        ["README.md"] = "# Synthetic slugify fixture\n\nDisposable workspace created by the Relay runner adapter (REL-012).\n",
    };

    public const int MaxReportedPaths = 50;

    /// <summary>False when the last run's disposable workspace could not be deleted (reported, never thrown).</summary>
    public bool WorkspaceRemoved { get; private set; } = true;

    /// <summary>Only the fixed workload is accepted; any other task id is refused before a process starts.</summary>
    public static bool Accepts(string taskId) => string.Equals(taskId, WorkloadId, StringComparison.Ordinal);

    public async Task<RunnerReport> RunAsync(string taskId, CancellationToken cancellation = default)
    {
        if (!Accepts(taskId)) throw new ArgumentException("The runner adapter executes only its fixed fixture workload.", nameof(taskId));
        var workspace = Path.Combine(options.WorkspaceRoot, "relay-runner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            foreach (var (path, content) in Fixture)
            {
                var file = Path.Combine(workspace, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, content, new UTF8Encoding(false), cancellation);
            }
            // A git repository with the fixture staged, never committed: no identity, hooks or history involved.
            await Git(workspace, cancellation, "init", "-q");
            await Git(workspace, cancellation, "add", "-A");
            var before = Snapshot(workspace);

            var arguments = new List<string> { "exec", "-m", options.Model, "-s", "workspace-write", "-C", workspace, "--json", "--ephemeral", Prompt };
            var run = await processes.RunAsync(new ProcessSpec(options.CodexPath, arguments, workspace, options.Timeout), cancellation);
            var (input, output, agentMessage) = ParseJsonl(run.StandardOutput);

            var after = Snapshot(workspace);
            var changed = after.Keys.Union(before.Keys).Where(k => !before.TryGetValue(k, out var b) || !after.TryGetValue(k, out var a) || a != b)
                .Order(StringComparer.Ordinal).ToArray();
            var testsTouched = changed.Any(p => p.StartsWith("tests/", StringComparison.Ordinal));
            // Verification executes model-written code on the host, outside the runner sandbox (documented).
            // Never run it over tampered tests or after a timeout.
            var verification = run.TimedOut ? new RunnerVerification(options.VerifyCommandDisplay, "NOT-RUN", "runner timed out")
                : testsTouched ? new RunnerVerification(options.VerifyCommandDisplay, "NOT-RUN", "tests were modified")
                : await Verify(workspace, cancellation);
            var succeeded = run is { TimedOut: false, ExitCode: 0 } && verification.Status == "PASS" && !testsTouched;
            return new RunnerReport(
                WorkloadId, options.Model, "codex exec -m " + options.Model + " -s workspace-write -C <disposable> --json --ephemeral <fixed prompt>",
                run.ExitCode, run.TimedOut, run.Elapsed, options.Timeout,
                input, output, input is null && output is null ? null : "codex-jsonl turn.completed.usage",
                changed.Take(MaxReportedPaths).ToArray(), changed.Length, testsTouched, verification, succeeded ? "succeeded" : "failed",
                Sanitize(agentMessage), DiffDigest(after, changed));
        }
        finally
        {
            if (!options.KeepWorkspace) WorkspaceRemoved = TryDelete(workspace);
        }
    }

    /// <summary>Sums usage across turn.completed events; absent usage stays null, never zero.</summary>
    public static (long? Input, long? Output, string? LastAgentMessage) ParseJsonl(string jsonl)
    {
        long? input = null, output = null;
        string? message = null;
        foreach (var line in jsonl.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument document;
            try { document = JsonDocument.Parse(line); } catch (JsonException) { continue; }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type)) continue;
                if (type.ValueEquals("turn.completed") && root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    if (usage.TryGetProperty("input_tokens", out var i) && i.TryGetInt64(out var iv)) input = (input ?? 0) + iv;
                    if (usage.TryGetProperty("output_tokens", out var o) && o.TryGetInt64(out var ov)) output = (output ?? 0) + ov;
                }
                else if (type.ValueEquals("item.completed") && root.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("type", out var itemType) && itemType.ValueEquals("agent_message")
                    && item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    message = text.GetString();
                }
            }
        }
        return (input, output, message);
    }

    /// <summary>Bounded, single-line summary with path- and credential-shaped text removed.</summary>
    public static string? Sanitize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = WindowsPath().Replace(text, "<path>");
        clean = UncPath().Replace(clean, "<path>");
        clean = UnixPath().Replace(clean, "<path>");
        clean = SecretShape().Replace(clean, "<redacted>");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return clean.Length <= 300 ? clean : clean[..300] + "…";
    }

    private async Task<RunnerVerification> Verify(string workspace, CancellationToken cancellation)
    {
        try
        {
            var run = await processes.RunAsync(new ProcessSpec(options.PythonPath, ["-I", "-m", "unittest", "discover", "-s", "tests", "-t", "."],
                workspace, TimeSpan.FromSeconds(60)), cancellation);
            return run.TimedOut ? new(options.VerifyCommandDisplay, "FAIL", "verification timed out")
                : run.ExitCode == 0 ? new(options.VerifyCommandDisplay, "PASS", null)
                : new(options.VerifyCommandDisplay, "FAIL", "unit tests failed");
        }
        catch (System.ComponentModel.Win32Exception) { return new(options.VerifyCommandDisplay, "NOT-RUN", "python not found"); }
    }

    private async Task Git(string workspace, CancellationToken cancellation, params string[] arguments)
    {
        var run = await processes.RunAsync(new ProcessSpec("git", arguments, workspace, TimeSpan.FromSeconds(30)), cancellation);
        if (run.ExitCode != 0) throw new InvalidOperationException("Disposable workspace setup failed.");
    }

    private static Dictionary<string, string> Snapshot(string workspace) =>
        Directory.EnumerateFiles(workspace, "*", SearchOption.AllDirectories)
            .Select(f => (Full: f, Rel: Path.GetRelativePath(workspace, f).Replace('\\', '/')))
            .Where(f => !f.Rel.StartsWith(".git/", StringComparison.Ordinal) && !f.Rel.Contains("__pycache__", StringComparison.Ordinal))
            .ToDictionary(f => f.Rel, f => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f.Full))), StringComparer.Ordinal);

    private static string? DiffDigest(Dictionary<string, string> after, string[] changed) => changed.Length == 0 ? null
        : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', changed.Select(p => p + ":" + after.GetValueOrDefault(p, "deleted"))))));

    private static bool TryDelete(string workspace)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(workspace, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(workspace, recursive: true);
            return true;
        }
        catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
    }

    [GeneratedRegex(@"[A-Za-z]:\\[^\s`'""]+")] private static partial Regex WindowsPath();
    [GeneratedRegex(@"\\[^\s`'""]+")] private static partial Regex UncPath();
    [GeneratedRegex(@"(?:~|/(?:home|Users|tmp|var|private|root|mnt))/[^\s`'""]*")] private static partial Regex UnixPath();
    [GeneratedRegex(@"(?i)\b(?:sk-[A-Za-z0-9_-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|bearer\s+[A-Za-z0-9._-]{16,}|relay-worker-[0-9a-f]{64}|AKIA[0-9A-Z]{16}|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,})")] private static partial Regex SecretShape();
}

public sealed record CodexRunnerOptions
{
    public string CodexPath { get; init; } = "codex";
    public string Model { get; init; } = "gpt-6.1-sol";
    public string PythonPath { get; init; } = "python";
    public string VerifyCommandDisplay => "python -I -m unittest discover -s tests -t .";
    public string WorkspaceRoot { get; init; } = Path.Combine(Path.GetTempPath(), "relay-runner");
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);
    public bool KeepWorkspace { get; init; }
}

public sealed record RunnerVerification(string Command, string Status, string? Reason);

public sealed record RunnerReport(
    string Workload, string Model, string Command, int? ExitCode, bool TimedOut, TimeSpan Elapsed, TimeSpan Limit,
    long? InputTokens, long? OutputTokens, string? UsageSource, IReadOnlyList<string> ChangedPaths, int ChangedPathCount, bool TestsModified,
    RunnerVerification Verification, string Outcome, string? Summary, string? ChangeDigest);
