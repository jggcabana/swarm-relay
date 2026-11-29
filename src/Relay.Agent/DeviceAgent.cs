using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Relay.Contracts.Workers;

namespace Relay.Agent;

public sealed class DeviceAgent(HttpClient client, AgentOptions options, IResourceSampler resources, TimeProvider clock)
{
    private WorkerRegistration? registration;
    private DateTimeOffset refreshAt;
    public static string RuntimeLabel => $"relay-agent {typeof(DeviceAgent).Assembly.GetName().Version} on "
        + (OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsMacOS() ? "macOS" : "other OS");

    public async Task RunAsync(string bootstrap, CancellationToken cancellation)
    {
        var failures = 0;
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                await TickAsync(bootstrap, cancellation);
                failures = 0;
            }
            catch (HttpRequestException error) when (error.StatusCode is null or HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests or HttpStatusCode.Unauthorized || (int?)error.StatusCode >= 500)
            { failures = Math.Min(failures + 1, 5); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { failures = Math.Min(failures + 1, 5); }
            var delay = TimeSpan.FromSeconds(failures == 0 ? options.IntervalSeconds : Math.Min(30, 1 << (failures - 1)));
            if (failures == 0 && registration is not null)
            {
                var untilRefresh = refreshAt - clock.GetUtcNow();
                if (untilRefresh < delay) delay = TimeSpan.FromTicks(Math.Max(untilRefresh.Ticks, TimeSpan.FromMilliseconds(50).Ticks));
            }
            await Task.Delay(delay, clock, cancellation);
        }
    }

    // A single run loop owns registration and heartbeat state; no lease routes exist here.
    public async Task TickAsync(string bootstrap, CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(bootstrap)) throw new ArgumentException("Bootstrap environment is required.");
        if (registration is null || clock.GetUtcNow() >= refreshAt)
        {
            using var response = await Send("/workers/register", bootstrap,
                new WorkerRegistrationRequest([], "worker", RuntimeLabel), cancellation);
            var next = await response.Content.ReadFromJsonAsync<WorkerRegistration>(cancellation)
                ?? throw new InvalidOperationException("Registration missing.");
            if (next.WorkerId != options.WorkerId || string.IsNullOrWhiteSpace(next.Token))
                throw new InvalidOperationException("Enrollment identity mismatch.");
            var lifetime = new DateTimeOffset(next.TokenExpiresAt.ToUniversalTime()) - clock.GetUtcNow();
            if (lifetime <= TimeSpan.Zero) throw new InvalidOperationException("Registration expired.");
            refreshAt = clock.GetUtcNow() + lifetime / 2;
            registration = next;
        }
        var worker = registration;
        try
        {
            using var response = await Send($"/workers/{Uri.EscapeDataString(worker.WorkerId)}/heartbeat", worker.Token,
                new { resources = resources.Sample() }, cancellation);
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Unauthorized)
        { registration = null; throw; }
    }

    private async Task<HttpResponseMessage> Send(string route, string bearer, object body, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        var response = await client.SendAsync(request, cancellation);
        if (response.IsSuccessStatusCode) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw new HttpRequestException("Device request rejected.", null, status);
    }
}
