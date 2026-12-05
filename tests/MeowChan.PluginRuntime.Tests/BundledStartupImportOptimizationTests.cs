using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

public sealed class BundledStartupImportOptimizationTests
{
    [Fact]
    public async Task WarmImportSeedsNativeStampsForRecordDeliveredAndWorkerVerifyAndRejectsTampering()
    {
        using TempRoot root = new();
        string toolchainDir = Path.Combine(root.Path, "toolchain");
        string shippedDir = Path.Combine(root.Path, "plugins");
        string cacheDir = Path.Combine(root.Path, "cache");
        Directory.CreateDirectory(toolchainDir);
        Directory.CreateDirectory(Path.Combine(shippedDir, "assemblies"));
        Directory.CreateDirectory(Path.Combine(shippedDir, "resources"));

        string sdkSha = WriteAndHash(Path.Combine(toolchainDir, "MeowChan.PluginSdk.dll"), [0x53, 0x44, 0x4b, 0x01]);
        string compilerSha = WriteAndHash(Path.Combine(toolchainDir, "MeowChan.PluginCompiler.dll"), [0x43, 0x4d, 0x50, 0x01]);
        string roslynCoreSha = WriteAndHash(Path.Combine(toolchainDir, "Microsoft.CodeAnalysis.dll"), [0x43, 0x4d, 0x50, 0x02]);
        string roslynCsSha = WriteAndHash(Path.Combine(toolchainDir, "Microsoft.CodeAnalysis.CSharp.dll"), [0x43, 0x4d, 0x50, 0x03]);
        string frameworkSha = WriteAndHash(Path.Combine(toolchainDir, "System.Runtime.dll"), [0x52, 0x45, 0x46, 0x01]);
        ToolchainFile[] toolchainFiles =
        [
            new("MeowChan.PluginSdk.dll", sdkSha, "sdk"),
            new("MeowChan.PluginCompiler.dll", compilerSha, "compiler"),
            new("Microsoft.CodeAnalysis.dll", roslynCoreSha, "compiler"),
            new("Microsoft.CodeAnalysis.CSharp.dll", roslynCsSha, "compiler"),
            new("System.Runtime.dll", frameworkSha, "framework")
        ];
        string compilerFingerprint = CompilerWire.FileSetHash(toolchainFiles.Where(f => f.Role == "compiler"));
        string referenceFingerprint = CompilerWire.FileSetHash(toolchainFiles.Where(f => f.Role != "compiler"));
        ToolchainManifest toolchain = new(1, "net10.0", CompilerWire.Options, compilerFingerprint, sdkSha, referenceFingerprint, toolchainFiles);
        await File.WriteAllBytesAsync(Path.Combine(toolchainDir, "toolchain.json"),
            JsonSerializer.SerializeToUtf8Bytes(toolchain, CompilerWire.JsonOptions));

        string assemblyPath = Path.Combine(shippedDir, "assemblies", "MeowChan.Plugin.Sample.dll");
        string resourcePath = Path.Combine(shippedDir, "resources", "data.bin");
        byte[] assemblyBytes = [0x4d, 0x5a, 0x90, 0x00, 0x11, 0x22, 0x33, 0x44];
        byte[] resourceBytes = [0xaa, 0xbb, 0xcc, 0xdd];
        string assemblySha = WriteAndHash(assemblyPath, assemblyBytes);
        string resourceSha = WriteAndHash(resourcePath, resourceBytes);

        PluginBundleManifest manifest = new(1, "assemblies/MeowChan.Plugin.Sample.dll", assemblySha, sdkSha, compilerFingerprint,
            [new PluginArtifactResource("data", "resources/data.bin", resourceSha)]);
        string manifestPath = Path.Combine(shippedDir, "MeowChan.Plugin.Sample.plugin.json");
        await File.WriteAllBytesAsync(manifestPath, JsonSerializer.SerializeToUtf8Bytes(manifest, CompilerWire.JsonOptions));

        PluginInventory inventory = await new PluginInstallationInventory().ScanAsync(shippedDir);
        PluginInstallationCandidate candidate = Assert.Single(inventory.Candidates.Where(c => c.Kind == PluginCandidateKind.PrebuiltManifest));
        Assert.Empty(candidate.Diagnostics);

        await using PluginCompilationService service = new(new PluginCompilerOptions(
            Path.Combine(root.Path, "unused-compiler"), toolchainDir, cacheDir));

        PluginBuildResult cold = await service.ImportBundleAsync(manifestPath);
        Assert.Equal(PluginBuildStatus.Success, cold.Status);
        Assert.False(cold.CacheHit);
        PluginArtifact artifact = Assert.IsType<PluginArtifact>(cold.Artifact);

        // Warm import runs the streaming verification path and seeds stamps for both delivered and cached files.
        PluginBuildResult warm = await service.ImportBundleAsync(manifestPath);
        Assert.Equal(PluginBuildStatus.Success, warm.Status);
        Assert.True(warm.CacheHit);

        if (OperatingSystem.IsLinux())
        {
            Assert.True(ArtifactVerifier.HasCachedStampForTest(assemblyPath, assemblySha));
            Assert.True(ArtifactVerifier.HasCachedStampForTest(resourcePath, resourceSha));
            Assert.True(ArtifactVerifier.HasCachedStampForTest(artifact.AssemblyPath, assemblySha));
            Assert.True(ArtifactVerifier.HasCachedStampForTest(Path.Combine(artifact.ResourceRootPath!, "resources", "data.bin"), resourceSha));
        }

        // Worker verification after warm import reuses the seeded native stamps without re-hashing on Linux.
        (Dictionary<string, string> verifiedResources, int fullHashes) = await ArtifactVerifier.VerifyWithHashCountForTestAsync(
            artifact, CancellationToken.None);
        Assert.True(verifiedResources.ContainsKey("data"));
        if (OperatingSystem.IsLinux())
            Assert.Equal(0, fullHashes);

        PluginDescription description = new("meowchan.test.sample", "Sample", "1.0.0", SdkContract.Version,
            "Sample test plugin", [], [], new SettingsSchema("1", []), []);
        DeliveredCandidateProvenance provenance = await PluginInstallationInventory.RecordDeliveredAsync(
            shippedDir, candidate, artifact, description, CancellationToken.None);
        Assert.Equal(artifact.ExecutionRevision, provenance.ExecutionRevision);

        // Modifying the delivered assembly even with identical size and restored mtime invalidates the native stamp
        // (via ctime advance) and must fail closed in RecordDeliveredAsync.
        DateTime written = File.GetLastWriteTimeUtc(assemblyPath);
        await Task.Delay(25);
        byte[] tampered = [0x4d, 0x5a, 0x90, 0x00, 0x11, 0x22, 0x33, 0xff];
        await File.WriteAllBytesAsync(assemblyPath, tampered);
        File.SetLastWriteTimeUtc(assemblyPath, written);

        Assert.False(ArtifactVerifier.HasCachedStampForTest(assemblyPath, assemblySha));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PluginInstallationInventory.RecordDeliveredAsync(shippedDir, candidate, artifact, description, CancellationToken.None));
    }

    private static string WriteAndHash(string path, byte[] bytes)
    {
        File.WriteAllBytes(path, bytes);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed class TempRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "meowchan-bundle-startup-" + Guid.NewGuid().ToString("N"));
        public TempRoot() => Directory.CreateDirectory(Path);
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
