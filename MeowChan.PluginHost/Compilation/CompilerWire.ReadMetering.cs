using MeowChan.Http;
using MeowChan.Storage;

namespace MeowChan.PluginHost.Compilation;

internal static partial class CompilerWire
{
    static partial void OnFileRead(int count, CancellationToken cancellationToken, ref Task? throttle)
    {
        Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, count);
        IntegrityReadMeter.Add(count);
        throttle = IntegrityReadMeter.ReadLimit?.ThrottleAsync(count, cancellationToken);
    }
}
