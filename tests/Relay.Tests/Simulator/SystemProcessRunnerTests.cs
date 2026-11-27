using Relay.Simulator.Executors;

/// <summary>Exercises the real process seam with OS commands present on Windows and Linux CI runners.</summary>
public sealed class SystemProcessRunnerTests
{
    private static ProcessSpec Spec(string windows, string[] windowsArgs, string unix, string[] unixArgs, double seconds) =>
        OperatingSystem.IsWindows() ? new(windows, windowsArgs, Path.GetTempPath(), TimeSpan.FromSeconds(seconds))
            : new(unix, unixArgs, Path.GetTempPath(), TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task Stdin_is_closed_so_a_reader_sees_end_of_input_immediately()
    {
        // sort reads stdin to EOF; with stdin left open it would block until the timeout.
        var outcome = await new SystemProcessRunner().RunAsync(Spec("sort", [], "sort", [], 20), CancellationToken.None);
        Assert.False(outcome.TimedOut);
        Assert.Equal(0, outcome.ExitCode);
        Assert.True(outcome.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Timeout_kills_the_process_tree_and_reports_no_exit_code()
    {
        var outcome = await new SystemProcessRunner().RunAsync(
            Spec("cmd.exe", ["/c", "ping -n 30 127.0.0.1 >NUL"], "sh", ["-c", "sleep 30"], 1), CancellationToken.None);
        Assert.True(outcome.TimedOut);
        Assert.Null(outcome.ExitCode);
        Assert.True(outcome.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Credential_shaped_environment_variables_are_not_inherited()
    {
        const string secret = "RELAY_TEST_API_KEY", plain = "RELAY_TEST_PLAIN_SETTING";
        Environment.SetEnvironmentVariable(secret, "synthetic-not-a-key");
        Environment.SetEnvironmentVariable(plain, "visible");
        try
        {
            var outcome = await new SystemProcessRunner().RunAsync(Spec("cmd.exe", ["/c", "set"], "env", [], 20), CancellationToken.None);
            Assert.Contains(plain + "=visible", outcome.StandardOutput);
            Assert.DoesNotContain(secret, outcome.StandardOutput);
        }
        finally
        {
            Environment.SetEnvironmentVariable(secret, null);
            Environment.SetEnvironmentVariable(plain, null);
        }
    }

    [Theory]
    [InlineData("OPENAI_API_KEY", true)]
    [InlineData("ANTHROPIC_API_KEY", true)]
    [InlineData("GITHUB_TOKEN", true)]
    [InlineData("AWS_SECRET_ACCESS_KEY", true)]
    [InlineData("CODEX_HOME", false)]
    [InlineData("PATH", false)]
    [InlineData("USERPROFILE", false)]
    public void Credential_names_are_recognized(string name, bool credential) =>
        Assert.Equal(credential, SystemProcessRunner.IsCredentialName(name));
}
