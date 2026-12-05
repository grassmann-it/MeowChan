using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using MeowChan.PluginProtocol;
using MeowChan.PluginSdk;
using MeowChan.PluginWorker;

namespace MeowChan.DesktopTests;

public sealed class WorkerIdleTrimTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task WorkerCompactsOnceAfterQuietWindowFollowingPluginWorkAndStaysResponsive()
    {
        using CancellationTokenSource timeout = new(Deadline);
        string assemblyPath = Path.Combine(AppContext.BaseDirectory, "plugins", "assemblies", "MeowChan.Plugin.FourChan.dll");
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(assemblyPath, timeout.Token)));
        SettingsSnapshot empty = new("1", []);
        PluginConfiguration configuration = new("cfg-trim", empty, new Dictionary<string, SettingsSnapshot> { ["4chan"] = empty });

        string requestPipe = $"mc-trim-req-{Guid.NewGuid():N}";
        string responsePipe = $"mc-trim-res-{Guid.NewGuid():N}";
        using NamedPipeServerStream hostToWorkerWrite = new(requestPipe, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using NamedPipeClientStream workerInput = new(".", requestPipe, PipeDirection.In, PipeOptions.Asynchronous);
        using NamedPipeServerStream workerOutput = new(responsePipe, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using NamedPipeClientStream hostFromWorkerRead = new(".", responsePipe, PipeDirection.In, PipeOptions.Asynchronous);
        await Task.WhenAll(hostToWorkerWrite.WaitForConnectionAsync(timeout.Token), workerInput.ConnectAsync(timeout.Token),
            workerOutput.WaitForConnectionAsync(timeout.Token), hostFromWorkerRead.ConnectAsync(timeout.Token));

        using WorkerServer server = new(workerInput, workerOutput, idleTrimDelay: TimeSpan.FromMilliseconds(40));
        using FrameCodec host = new(hostFromWorkerRead, hostToWorkerWrite);
        Task<int> running = server.RunAsync();

        try
        {
            await host.WritePayloadAsync(Envelope("hello", "hello-1", new HelloRequest(ProtocolVersion.Operations)), timeout.Token);
            WireEnvelope helloReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
            Assert.Equal("response", helloReply.Direction);

            // Handshake alone must not trigger idle heap compaction.
            await Task.Delay(90, timeout.Token);
            Assert.Equal(0, server.CompletedIdleTrims);

            InitializeRequest init = new(assemblyPath, new Dictionary<string, string>(), configuration, ValidateConfiguration: true, sha256);
            await host.WritePayloadAsync(Envelope("describe", "desc-1", init), timeout.Token);
            WireEnvelope describeReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
            Assert.Equal("response", describeReply.Direction);
            Assert.Equal("meowchan.official.fourchan", WireJson.Read<PluginDescription>(describeReply.Payload).PluginId);

            await WaitUntilAsync(() => server.CompletedIdleTrims == 1, timeout.Token);
            // Once compacted, an idle worker must not keep waking up in a loop.
            await Task.Delay(120, timeout.Token);
            Assert.Equal(1, server.CompletedIdleTrims);

            await host.WritePayloadAsync(Envelope("settings", "set-1", new SettingsValidationRequest(SettingScope.Plugin, empty)), timeout.Token);
            WireEnvelope settingsReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
            Assert.Equal("response", settingsReply.Direction);
            Assert.Empty(WireJson.Read<IReadOnlyList<FieldValidationError>>(settingsReply.Payload));

            await WaitUntilAsync(() => server.CompletedIdleTrims == 2, timeout.Token);
        }
        finally
        {
            hostToWorkerWrite.Dispose();
        }

        Assert.Equal(0, await running.WaitAsync(timeout.Token));
    }

    private static WireEnvelope<TPayload> Envelope<TPayload>(string operation, string requestId, TPayload payload) =>
        new(ProtocolVersion.Major, "request", operation, requestId, "worker-trim", "build-trim", "cfg-trim",
            null, null, null, null, null, payload);

    private static async Task WaitUntilAsync(Func<bool> predicate, CancellationToken token)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (watch.Elapsed >= Deadline)
                throw new TimeoutException("Expected idle trim did not complete within deadline.");
            await Task.Delay(10, token);
        }
    }
}
