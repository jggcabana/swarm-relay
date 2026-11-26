using System.Globalization;

namespace Relay.Controller.Leases;

internal sealed class LeaseTiming(IConfiguration configuration)
{
    public TimeSpan Lifetime => GetDuration("Relay:LeaseTtlSeconds", 30);
    public TimeSpan WorkerFreshness => GetDuration("Relay:WorkerOfflineAfterSeconds", 120);

    private TimeSpan GetDuration(string key, int fallback)
    {
        var value = configuration[key];
        if (value is null)
        {
            return TimeSpan.FromSeconds(fallback);
        }

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
        {
            throw new InvalidOperationException("Lease timing configuration is invalid.");
        }

        return TimeSpan.FromSeconds(seconds);
    }
}
