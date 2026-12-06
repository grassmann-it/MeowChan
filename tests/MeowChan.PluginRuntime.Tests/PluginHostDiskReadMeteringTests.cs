using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Filters;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginHost.Taggers;
using MeowChan.PluginRuntime.Fixture;
using MeowChan.PluginSdk;
using MeowChan.Storage;

namespace MeowChan.PluginRuntime.Tests;

public sealed class PluginHostDiskReadMeteringTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("meowchan-io-plugin-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task ArtifactVerifierCountsAndThrottlesDiskReads()
    {
        string directory = Path.Combine(_root, "artifact");
        Directory.CreateDirectory(directory);
        byte[] assemblyBytes = CreateBytes(192 * 1024, seed: 6101);
        byte[] resourceBytes = CreateBytes(192 * 1024, seed: 6102);
        string assemblyPath = Path.Combine(directory, "plugin.dll");
        string resourcePath = Path.Combine(directory, "model.bin");
        await File.WriteAllBytesAsync(assemblyPath, assemblyBytes);
        await File.WriteAllBytesAsync(resourcePath, resourceBytes);

        PluginArtifact artifact = new("compile-meter", "exec-meter", assemblyPath, Hash(assemblyBytes), "sdk", "compiler",
            [new PluginArtifactResource("model-weights", "model.bin", Hash(resourceBytes))], directory);

        ManualClock clock = new();
        BandwidthLimiter limiter = new(1024 * 1024, clock);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);

        using IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter);
        Task<Dictionary<string, string>> run = Task.Run(() => ArtifactVerifier.VerifyAsync(artifact, CancellationToken.None));

        await clock.WaitForTimerBetweenAsync(TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(2));
        Assert.False(run.IsCompleted);

        for (int step = 0; step < 32 && !run.IsCompleted; step++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }

        Dictionary<string, string> verified = await run.WaitAsync(TimeSpan.FromSeconds(10));
        long expected = assemblyBytes.Length + resourceBytes.Length;
        Assert.Equal(Path.GetFullPath(resourcePath), verified["model-weights"]);
        Assert.Equal(expected, scope.Bytes);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= expected);
    }

    [Fact]
    public async Task CompilerWireAndToolchainVerificationCountDiskReads()
    {
        string toolchainDir = Path.Combine(_root, "toolchain");
        Directory.CreateDirectory(toolchainDir);

        (string Name, string Role, byte[] Data)[] entries =
        [
            ("sdk.dll", "sdk", CreateBytes(32 * 1024, seed: 6201)),
            ("c1.dll", "compiler", CreateBytes(24 * 1024, seed: 6202)),
            ("c2.dll", "compiler", CreateBytes(24 * 1024, seed: 6203)),
            ("c3.dll", "compiler", CreateBytes(24 * 1024, seed: 6204)),
            ("fw.dll", "framework", CreateBytes(32 * 1024, seed: 6205))
        ];

        ToolchainFile[] files = new ToolchainFile[entries.Length];
        long filesTotal = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(toolchainDir, entries[i].Name), entries[i].Data);
            files[i] = new ToolchainFile(entries[i].Name, Hash(entries[i].Data), entries[i].Role);
            filesTotal += entries[i].Data.Length;
        }

        ToolchainManifest manifest = new(1, "net10.0", CompilerWire.Options,
            CompilerWire.FileSetHash(files.Where(file => file.Role == "compiler")),
            files.Single(file => file.Role == "sdk").Sha256,
            CompilerWire.FileSetHash(files.Where(file => file.Role != "compiler")),
            files);
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, CompilerWire.JsonOptions);
        string manifestPath = Path.Combine(toolchainDir, "toolchain.json");
        await File.WriteAllBytesAsync(manifestPath, manifestBytes);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        string sdkPath = Path.Combine(toolchainDir, "sdk.dll");

        long before = Volatile.Read(ref local.DiskRead);
        using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure())
        {
            byte[] read = await CompilerWire.ReadBoundedAsync(sdkPath, 1024 * 1024, CancellationToken.None);
            Assert.Equal(entries[0].Data.Length, read.Length);
            Assert.Equal(entries[0].Data.Length, scope.Bytes);
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= entries[0].Data.Length);

        before = Volatile.Read(ref local.DiskRead);
        using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure())
        {
            (long length, string sha) = await CompilerWire.HashBoundedAsync(sdkPath, 1024 * 1024, CancellationToken.None);
            Assert.Equal(entries[0].Data.Length, length);
            Assert.Equal(files[0].Sha256, sha);
            Assert.Equal(entries[0].Data.Length, scope.Bytes);
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= entries[0].Data.Length);

        before = Volatile.Read(ref local.DiskRead);
        using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure())
        {
            ToolchainVerification verified = await ToolchainVerification.VerifyAsync(
                toolchainDir, CancellationToken.None, parallelism: 2, scope: ToolchainScope.Full);
            Assert.Equal(ToolchainScope.Full, verified.Scope);
            Assert.Equal(manifestBytes.Length + filesTotal, scope.Bytes);
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= manifestBytes.Length + filesTotal);
    }

    [Fact]
    public async Task LocalTaggerModelStoreStageRecoveryAndProfileStoreCountDiskReads()
    {
        string packageDir = Path.Combine(_root, "tagger-pkg");
        Directory.CreateDirectory(packageDir);
        byte[] weights = CreateBytes(96 * 1024, seed: 6301);
        LocalTaggerModelManifest manifest = new(LocalTaggerModelManifest.FormatId, 1, "MeowChan test fixture",
            FixturePlugin.ModelId, FixturePlugin.Revision, weights.Length, Hash(weights), FixturePlugin.License,
            [new LocalTaggerModelTag("test_tag", TaggerTagCategory.General)],
            new LocalTaggerPreprocessing("input", "scores", "NCHW", 1, 1, "RGB", "stretch", "nearest", null,
                1.0 / 255, [0, 0, 0], [1, 1, 1], "identity"));
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, LocalTaggerModelManifest.JsonOptions);
        string manifestPath = Path.Combine(packageDir, LocalTaggerModelManifest.FileName);
        await File.WriteAllBytesAsync(manifestPath, manifestBytes);
        await File.WriteAllBytesAsync(Path.Combine(packageDir, LocalTaggerModelManifest.WeightsFileName), weights);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        string profileDir = Path.Combine(_root, "profile");
        using (ProfileLease lease = ProfileLease.Acquire(profileDir))
        {
            LocalTaggerModelStore models = new(lease);

            long beforePreview = Volatile.Read(ref local.DiskRead);
            LocalTaggerModelPreview preview = await models.PreviewAsync(manifestPath, CancellationToken.None);
            Assert.True(Volatile.Read(ref local.DiskRead) - beforePreview >= manifestBytes.Length);

            long beforeImport = Volatile.Read(ref local.DiskRead);
            using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure())
            {
                await models.ImportAsync(preview, CancellationToken.None);
                Assert.Equal(weights.Length, scope.Bytes);
            }
            Assert.True(Volatile.Read(ref local.DiskRead) - beforeImport >= manifestBytes.Length + weights.Length);

            long beforeVerify = Volatile.Read(ref local.DiskRead);
            using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure())
            {
                LocalTaggerModelPackage? installed = await models.VerifyInstalledAsync(CancellationToken.None);
                Assert.NotNull(installed);
                Assert.Equal(weights.Length, scope.Bytes);
            }
            Assert.True(Volatile.Read(ref local.DiskRead) - beforeVerify >= manifestBytes.Length + weights.Length);
        }

        string journalPath = Path.Combine(_root, "stage-journal.json");
        byte[] journalBytes = Encoding.UTF8.GetBytes("""{"owner":"test","id":"0123456789abcdef0123456789abcdef"}""");
        await File.WriteAllBytesAsync(journalPath, journalBytes);
        long beforeJournal = Volatile.Read(ref local.DiskRead);
        byte[]? readJournal = StageRecoveryFile.ReadJournal(journalPath);
        Assert.Equal(journalBytes, readJournal);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeJournal >= journalBytes.Length);

        string pluginProfileDir = Path.Combine(_root, "plugin-profile");
        PluginProfileStore profileStore = new(pluginProfileDir);
        PluginProfileSnapshot created = await profileStore.ApplyStartupAsync([], expectedRevision: 0);
        Assert.Equal(1, created.Revision);
        long stateBytes = new FileInfo(profileStore.StorePath).Length;

        long beforeStateRead = Volatile.Read(ref local.DiskRead);
        PluginProfileSnapshot loaded = await profileStore.ReadAsync();
        Assert.Equal(1, loaded.Revision);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeStateRead >= stateBytes);
    }

    private static byte[] CreateBytes(int length, int seed)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
