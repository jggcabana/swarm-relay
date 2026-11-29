using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Relay.Agent;

public sealed record ResourceSample(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? CpuPercent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? RamPercent)
{
    public bool Simulated => false;
}

public interface IResourceSampler { ResourceSample Sample(); }
public sealed record CpuCounters(long Total, long Idle);

public sealed class SystemResources : IResourceSampler
{
    private readonly Func<CpuCounters?> readCpu;
    private readonly Func<double?> readMemory;
    private CpuCounters? previous;
    public SystemResources() : this(ReadCpu, ReadMemory) { }
    public SystemResources(Func<CpuCounters?> readCpu, Func<double?> readMemory)
    {
        this.readCpu = readCpu; this.readMemory = readMemory;
        previous = TryRead(readCpu);
    }
    public ResourceSample Sample()
    {
        var current = TryRead(readCpu);
        double? cpu = null;
        if (current is not null && previous is not null)
        {
            var total = current.Total - previous.Total;
            var idle = current.Idle - previous.Idle;
            if (total > 0 && idle >= 0 && idle <= total) cpu = 100.0 * (total - idle) / total;
        }
        previous = current;
        return new(Valid(cpu), Valid(TryRead(readMemory)));
    }
    private static double? Valid(double? value) => value is { } v && double.IsFinite(v) && v is >= 0 and <= 100 ? v : null;
    private static T TryRead<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException
            or OverflowException or PlatformNotSupportedException) { return default!; }
    }
    private static CpuCounters? ReadCpu()
    {
        if (OperatingSystem.IsWindows())
        {
            // GetSystemTimes covers only the calling processor group. Omit rather than report a partial machine.
            if (GetActiveProcessorGroupCount() != 1) return null;
            return GetSystemTimes(out var idle, out var kernel, out var user) ? new(checked(kernel + user), idle) : null;
        }
        if (!OperatingSystem.IsLinux()) return null;
        var fields = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 9 || fields[0] != "cpu") return null;
        var counters = fields.Skip(1).Take(8).Select(x => long.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        return new(counters.Sum(), counters[3] + counters[4]);
    }
    private static double? ReadMemory()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref status) && status.TotalPhysical > 0
                ? 100.0 * (status.TotalPhysical - status.AvailablePhysical) / status.TotalPhysical : null;
        }
        if (!OperatingSystem.IsLinux()) return null;
        var values = File.ReadLines("/proc/meminfo").Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts[0] is "MemTotal:" or "MemAvailable:")
            .ToDictionary(parts => parts[0], parts => double.Parse(parts[1], CultureInfo.InvariantCulture));
        return values.TryGetValue("MemTotal:", out var total) && total > 0 && values.TryGetValue("MemAvailable:", out var available)
            ? 100.0 * (total - available) / total : null;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
}
