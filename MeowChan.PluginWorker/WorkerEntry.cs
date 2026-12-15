using System;
using System.IO;
using System.Threading.Tasks;
using MeowChan.PluginProtocol;

namespace MeowChan.PluginWorker;

internal static class WorkerEntry
{
    private const int ProtocolBufferBytes = 32 * 1024;

    internal static async Task<int> RunAsync()
    {
        // Preserve private protocol streams before redirecting plugin Console writes to diagnostics.
        ProcessGroup.InitializeWorker();
        try
        {
            using BufferedStream input = new(Console.OpenStandardInput(), ProtocolBufferBytes);
            // FrameCodec flushes each complete frame before releasing the writer lock.
            using BufferedStream output = new(Console.OpenStandardOutput(), ProtocolBufferBytes);
            Console.SetOut(Console.Error);
            WorkspaceQuota.Accept();
            using WorkerServer server = new(input, output);
            return await server.RunAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.GetType().Name + ": " + exception.Message);
            return 1;
        }
    }
}
