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

        string requestPipe = CreatePipeName("mc-trim-req");
        string responsePipe = CreatePipeName("mc-trim-res");
        using NamedPipeServerStream hostToWorkerWrite = CreatePipeServer(requestPipe);
        using NamedPipeClientStream workerInput = new(".", requestPipe, PipeDirection.In, PipeOptions.Asynchronous);
        using NamedPipeServerStream workerOutput = CreatePipeServer(responsePipe);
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
            Assert.Equal("meowchan.official.4chan", WireJson.Read<PluginDescription>(describeReply.Payload).PluginId);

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

    [Fact]
    public async Task ImmediateSlotUnloadAfterCallReleasesSlotResourcesAndCancelRaceDoesNotCrashServer()
    {
        using CancellationTokenSource timeout = new(Deadline);
        string assemblyPath = Path.Combine(AppContext.BaseDirectory, "plugins", "assemblies", "MeowChan.Plugin.FourChan.dll");
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(assemblyPath, timeout.Token)));
        SettingsSnapshot empty = new("1", []);
        PluginConfiguration configuration = new("cfg-trim", empty, new Dictionary<string, SettingsSnapshot> { ["4chan"] = empty });
        PluginConfiguration invalidConfiguration = new("cfg-bad",
            new("1", [new SettingValue("unknown", SettingKind.Text, "x")]),
            new Dictionary<string, SettingsSnapshot> { ["4chan"] = empty });

        string requestPipe = CreatePipeName("mc-slot-req");
        string responsePipe = CreatePipeName("mc-slot-res");
        using NamedPipeServerStream hostToWorkerWrite = CreatePipeServer(requestPipe);
        using NamedPipeClientStream workerInput = new(".", requestPipe, PipeDirection.In, PipeOptions.Asynchronous);
        using NamedPipeServerStream workerOutput = CreatePipeServer(responsePipe);
        using NamedPipeClientStream hostFromWorkerRead = new(".", responsePipe, PipeDirection.In, PipeOptions.Asynchronous);
        await Task.WhenAll(hostToWorkerWrite.WaitForConnectionAsync(timeout.Token), workerInput.ConnectAsync(timeout.Token),
            workerOutput.WaitForConnectionAsync(timeout.Token), hostFromWorkerRead.ConnectAsync(timeout.Token));

        using WorkerServer server = new(workerInput, workerOutput, idleTrimDelay: TimeSpan.Zero);
        using FrameCodec host = new(hostFromWorkerRead, hostToWorkerWrite);
        Task<int> running = server.RunAsync();

        const int iterations = 12;
        try
        {
            await host.WritePayloadAsync(SlotEnvelope("slot-keep", "hello", "hello-1", new HelloRequest(ProtocolVersion.Operations)), timeout.Token);
            WireEnvelope helloReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
            Assert.Equal("response", helloReply.Direction);

            InitializeRequest init = new(assemblyPath, new Dictionary<string, string>(), configuration, ValidateConfiguration: true, sha256);
            await host.WritePayloadAsync(SlotEnvelope("slot-keep", "describe", "desc-keep", init), timeout.Token);
            WireEnvelope keepDescribe = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
            Assert.Equal("response", keepDescribe.Direction);
            Assert.Equal(1, server.LoadedSlotCount);

            for (int index = 0; index < iterations; index++)
            {
                string tempSlot = $"slot-temp-{index}";
                await host.WritePayloadAsync(SlotEnvelope(tempSlot, "describe", $"desc-{index}", init), timeout.Token);
                WireEnvelope descReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
                Assert.Equal("response", descReply.Direction);

                await host.WritePayloadAsync(SlotEnvelope(tempSlot, "settings", $"set-{index}", new SettingsValidationRequest(SettingScope.Plugin, empty)), timeout.Token);
                WireEnvelope setReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
                Assert.Equal("response", setReply.Direction);

                // Unload immediately after reading the response while ExecuteAsync's finally may still be running.
                await host.WritePayloadAsync(SlotEnvelope(tempSlot, ProtocolVersion.UnloadOperation, $"unload-{index}", new UnloadSlotRequest()), timeout.Token);
                WireEnvelope unloadReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
                Assert.Equal("response", unloadReply.Direction);
                Assert.True(WireJson.Read<UnloadSlotResponse>(unloadReply.Payload).Unloaded);

                // Exercise concurrent and post-completion cancel frames against the sibling slot.
                string keepRequestId = $"keep-set-{index}";
                await host.WritePayloadAsync(SlotEnvelope("slot-keep", "settings", keepRequestId, new SettingsValidationRequest(SettingScope.Plugin, empty)), timeout.Token);
                await host.WriteAsync(new WireEnvelope(ProtocolVersion.Major, "cancel", "settings", keepRequestId,
                    "slot-keep", "build-trim", "cfg-trim", null, null, null, null, null, WireJson.NullElement), timeout.Token);
                WireEnvelope keepReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
                Assert.True(keepReply.Direction is "response" or "error");
                await host.WriteAsync(new WireEnvelope(ProtocolVersion.Major, "cancel", "settings", keepRequestId,
                    "slot-keep", "build-trim", "cfg-trim", null, null, null, null, null, WireJson.NullElement), timeout.Token);
            }

            await WaitUntilAsync(() => server.ReleasedSlotCount == iterations, timeout.Token);
            Assert.Equal(1, server.LoadedSlotCount);

            // Failed describe must also remove and release its temporary slot without harming the sibling.
            InitializeRequest badInit = new(assemblyPath, new Dictionary<string, string>(), invalidConfiguration, ValidateConfiguration: true, sha256);
            await host.WritePayloadAsync(SlotEnvelope("slot-bad", "describe", "desc-bad", badInit, configRevision: "cfg-bad"), timeout.Token);
            WireEnvelope badReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
            Assert.Equal("error", badReply.Direction);
            await WaitUntilAsync(() => server.ReleasedSlotCount == iterations + 1, timeout.Token);
            Assert.Equal(1, server.LoadedSlotCount);

            await host.WritePayloadAsync(SlotEnvelope("slot-keep", "settings", "keep-final", new SettingsValidationRequest(SettingScope.Plugin, empty)), timeout.Token);
            WireEnvelope finalReply = Assert.IsType<WireEnvelope>(await host.ReadAsync(timeout.Token));
            Assert.Equal("response", finalReply.Direction);
            Assert.Empty(WireJson.Read<IReadOnlyList<FieldValidationError>>(finalReply.Payload));
        }
        finally
        {
            hostToWorkerWrite.Dispose();
        }

        Assert.Equal(0, await running.WaitAsync(timeout.Token));
    }

    private static string CreatePipeName(string prefix)
    {
        string name = $"{prefix}-{Guid.NewGuid():N}";
        // Absolute paths bypass the Unix pipe prefix based on the runner's temp directory.
        return OperatingSystem.IsMacOS() ? Path.Combine("/tmp", name) : name;
    }

    private static NamedPipeServerStream CreatePipeServer(string name)
    {
        try
        {
            return new(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
        catch (Exception error) when (OperatingSystem.IsMacOS())
        {
            throw new InvalidOperationException(
                $"Could not create worker test pipe '{name}' with temp directory '{Path.GetTempPath()}'. " +
                $"{error.GetType().Name}: {error.Message}", error);
        }
    }

    private static WireEnvelope<TPayload> Envelope<TPayload>(string operation, string requestId, TPayload payload) =>
        SlotEnvelope("worker-trim", operation, requestId, payload);

    private static WireEnvelope<TPayload> SlotEnvelope<TPayload>(string workerInstance, string operation, string requestId,
        TPayload payload, string configRevision = "cfg-trim") =>
        new(ProtocolVersion.Major, "request", operation, requestId, workerInstance, "build-trim", configRevision,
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
