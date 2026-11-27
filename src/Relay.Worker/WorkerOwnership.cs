using System.Security.Cryptography;
using System.Text;

namespace Relay.Worker;

public static class WorkerOwnership
{
    // Hold for the whole session; OS releases live ownership even on process death.
    public static FileStream Acquire(string directory, Uri controller, string workerId)
    {
        Directory.CreateDirectory(directory);
        // Canonicalize loopback aliases so localhost and 127.0.0.1 cannot rotate each other's token.
        var host = controller.IsLoopback ? "loopback" : controller.IdnHost.ToLowerInvariant();
        var identity = controller.Scheme + ":" + host + ":" + controller.Port + "\n" + workerId;
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        // Never unlink lock files: that could create separately locked inodes.
        return new FileStream(Path.Combine(directory, name + ".lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }
}
