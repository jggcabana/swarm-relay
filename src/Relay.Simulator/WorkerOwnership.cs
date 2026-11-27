using System.Security.Cryptography;
using System.Text;

namespace Relay.Simulator;

public static class WorkerOwnership
{
    // Hold for the whole session; OS releases live ownership even on process death.
    public static FileStream Acquire(string directory, Uri relay, string workerId)
    {
        Directory.CreateDirectory(directory);
        // Canonicalize loopback aliases so localhost and 127.0.0.1 cannot rotate each other's token.
        var host = relay.IsLoopback ? "loopback" : relay.IdnHost.ToLowerInvariant();
        var identity = relay.Scheme + ":" + host + ":" + relay.Port + "\n" + workerId;
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        // Never unlink lock files: that could create separately locked inodes.
        return new FileStream(Path.Combine(directory, name + ".lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }
}
