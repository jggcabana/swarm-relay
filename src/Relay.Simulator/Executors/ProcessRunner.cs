using System.Diagnostics;
using System.Text;

namespace Relay.Simulator.Executors;

public sealed record ProcessSpec(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory, TimeSpan Timeout);

public sealed record ProcessOutcome(int? ExitCode, bool TimedOut, string StandardOutput, TimeSpan Elapsed);

/// <summary>Runs one child process with stdin closed and a hard timeout. Seam for tests.</summary>
public interface IProcessRunner
{
    Task<ProcessOutcome> RunAsync(ProcessSpec spec, CancellationToken cancellation);
}

public sealed class SystemProcessRunner : IProcessRunner
{
    /// <summary>
    /// Credential-shaped variables are removed from every child environment, so a runner can only use its
    /// own signed-in session (for codex, the files under CODEX_HOME), never a key that happens to be set.
    /// </summary>
    public static bool IsCredentialName(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name,
            @"(?i)(API_?KEY|TOKEN|SECRET|PASSWORD|PASSWD|CREDENTIAL|_PAT$|^GH_|^GITHUB_|^AWS_|^AZURE_|^OPENAI_|^ANTHROPIC_|^NPM_CONFIG__AUTH)");

    public async Task<ProcessOutcome> RunAsync(ProcessSpec spec, CancellationToken cancellation)
    {
        var info = new ProcessStartInfo(spec.FileName)
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in spec.Arguments) info.ArgumentList.Add(argument);
        foreach (var name in info.Environment.Keys.Where(IsCredentialName).ToArray()) info.Environment.Remove(name);
        var watch = Stopwatch.StartNew();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Process did not start.");
        process.StandardInput.Close(); // Interactive input is closed: the runner can never prompt.
        var output = process.StandardOutput.ReadToEndAsync(cancellation);
        var error = process.StandardError.ReadToEndAsync(cancellation); // Drained, never surfaced.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(spec.Timeout);
        var timedOut = false;
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            timedOut = !cancellation.IsCancellationRequested;
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None);
            if (!timedOut) throw;
        }
        string stdout;
        try { stdout = await output; _ = await error; }
        catch (OperationCanceledException) { stdout = ""; }
        return new ProcessOutcome(timedOut ? null : process.ExitCode, timedOut, stdout, watch.Elapsed);
    }
}
