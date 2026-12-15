using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Persistence;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginHost.Taggers;
using MeowChan.PluginRuntime.Fixture;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

// P-078: a model verified by the store is not hashed a second time at worker start while the file provably is the
// hashed one. Any change, replacement, permission change or missing identity hashes again.
public sealed class ModelVerificationLifetimeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("meowchan-p078-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task AMatchingReceiptReplacesTheSecondHash()
    {
        if (!OperatingSystem.IsLinux()) return;
        (PluginArtifact artifact, string weights) = Artifact(declared: [1, 2, 3], onDisk: [9, 9, 9]);
        // The bytes on disk do not match: only a skipped second hash can accept them, which proves the reuse.
        VerifiedFileReceipt receipt = Receipt(weights, Hash([1, 2, 3]));
        Assert.True(receipt.Stamp.Native);
        Dictionary<string, string> resources = await ArtifactVerifier.VerifyAsync(artifact with { VerifiedResources = [receipt] }, default);
        Assert.Equal(weights, resources["model-weights"]);
        // Without a receipt the same artifact is hashed and rejected.
        await Assert.ThrowsAsync<PluginWorkerException>(() => ArtifactVerifier.VerifyAsync(artifact, default));
    }

    [Fact]
    public async Task AWriteAfterVerificationHashesAgain()
    {
        if (!OperatingSystem.IsLinux()) return;
        (PluginArtifact artifact, string weights) = Artifact(declared: [1, 2, 3], onDisk: [1, 2, 3]);
        VerifiedFileReceipt receipt = Receipt(weights, Hash([1, 2, 3]));
        DateTime written = File.GetLastWriteTimeUtc(weights);
        await File.WriteAllBytesAsync(weights, [1, 2, 4]);
        File.SetLastWriteTimeUtc(weights, written); // Same size and write time: the status-change time still moved.
        Assert.False(ArtifactVerifier.HasReceipt(artifact with { VerifiedResources = [receipt] }, weights, receipt.Sha256));
        await Assert.ThrowsAsync<PluginWorkerException>(() => ArtifactVerifier.VerifyAsync(artifact with { VerifiedResources = [receipt] }, default));
    }

    [Fact]
    public async Task AModelReplacedBetweenVerificationAndWorkerStartHashesAgain()
    {
        if (!OperatingSystem.IsLinux()) return;
        (PluginArtifact artifact, string weights) = Artifact(declared: [1, 2, 3], onDisk: [1, 2, 3]);
        VerifiedFileReceipt receipt = Receipt(weights, Hash([1, 2, 3]));
        string other = weights + ".replacement";
        await File.WriteAllBytesAsync(other, [7, 7, 7]);
        File.Move(other, weights, overwrite: true);
        await Assert.ThrowsAsync<PluginWorkerException>(() => ArtifactVerifier.VerifyAsync(artifact with { VerifiedResources = [receipt] }, default));
        // Identical bytes in a new file are accepted by the full hash, not by the stale receipt.
        await File.WriteAllBytesAsync(other, [1, 2, 3]);
        File.Move(other, weights, overwrite: true);
        Assert.False(ArtifactVerifier.HasReceipt(artifact with { VerifiedResources = [receipt] }, weights, receipt.Sha256));
        await ArtifactVerifier.VerifyAsync(artifact with { VerifiedResources = [receipt] }, default);
    }

    [Fact]
    public void ARevokedPermissionInvalidatesTheReceipt()
    {
        if (!OperatingSystem.IsLinux()) return;
        (PluginArtifact artifact, string weights) = Artifact(declared: [1, 2, 3], onDisk: [1, 2, 3]);
        VerifiedFileReceipt receipt = Receipt(weights, Hash([1, 2, 3]));
        UnixFileMode mode = File.GetUnixFileMode(weights);
        File.SetUnixFileMode(weights, UnixFileMode.None);
        try { Assert.False(ArtifactVerifier.HasReceipt(artifact with { VerifiedResources = [receipt] }, weights, receipt.Sha256)); }
        finally { File.SetUnixFileMode(weights, mode); }
    }

    [Fact]
    public void AReceiptIsBoundToPathHashAndNativeIdentity()
    {
        (PluginArtifact artifact, string weights) = Artifact(declared: [1, 2, 3], onDisk: [1, 2, 3]);
        VerifiedFileReceipt receipt = Receipt(weights, Hash([1, 2, 3]));
        PluginArtifact bound = artifact with { VerifiedResources = [receipt] };
        Assert.Equal(receipt.Stamp.Native, ArtifactVerifier.HasReceipt(bound, weights, receipt.Sha256));
        Assert.False(ArtifactVerifier.HasReceipt(bound, weights, Hash([4])));
        Assert.False(ArtifactVerifier.HasReceipt(bound, weights + ".other", receipt.Sha256));
        Assert.False(ArtifactVerifier.HasReceipt(artifact with { VerifiedResources = [receipt with { Stamp = receipt.Stamp with { Native = false } }] },
            weights, receipt.Sha256));
        Assert.False(ArtifactVerifier.HasReceipt(artifact, weights, receipt.Sha256));
    }

    [Fact]
    public async Task TheStoreIssuesAReceiptOnlyFromAFullVerificationOfTheInstalledWeights()
    {
        string package = WritePackage(Path.Combine(_root, "package"), [204]);
        using ProfileLease lease = ProfileLease.Acquire(Path.Combine(_root, "profile"));
        LocalTaggerModelStore models = new(lease);
        await models.ImportAsync(await models.PreviewAsync(package, default), default);

        LocalTaggerModelPackage? manifestOnly = await models.ReadInstalledManifestAsync(default);
        Assert.Null(manifestOnly!.VerifiedWeights);

        VerifiedFileReceipt? receipt = await models.WithVerifiedModelAsync(model => Task.FromResult(model!.VerifiedWeights), default);
        if (!OperatingSystem.IsLinux()) { Assert.Null(receipt); return; }
        Assert.NotNull(receipt);
        string expected = Path.GetFullPath(Path.Combine(manifestOnly.DirectoryPath, LocalTaggerModelManifest.WeightsFileName));
        Assert.Equal(expected, receipt.FullPath);
        Assert.Equal(FixturePlugin.ModelSha256, receipt.Sha256);
        Assert.Equal(FileStamp.Of(expected), receipt.Stamp);
    }

    private (PluginArtifact Artifact, string Weights) Artifact(byte[] declared, byte[] onDisk)
    {
        string directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string assembly = Path.Combine(directory, "plugin.dll");
        File.WriteAllBytes(assembly, [0x4d, 0x5a]);
        string weights = Path.Combine(directory, "model.bin");
        File.WriteAllBytes(weights, onDisk);
        PluginArtifact artifact = new("compilation", "revision", assembly, Hash([0x4d, 0x5a]), "sdk", "compiler",
            [new PluginArtifactResource("model-weights", "model.bin", Hash(declared))], directory);
        return (artifact, Path.GetFullPath(weights));
    }

    private static VerifiedFileReceipt Receipt(string path, string sha256)
    {
        using Microsoft.Win32.SafeHandles.SafeFileHandle handle = File.OpenHandle(path);
        return new(path, sha256, FileStamp.Of(handle, path));
    }

    private static string WritePackage(string directory, byte[] weights)
    {
        Directory.CreateDirectory(directory);
        LocalTaggerModelManifest manifest = new(LocalTaggerModelManifest.FormatId, 1, "MeowChan test fixture",
            FixturePlugin.ModelId, FixturePlugin.Revision, weights.Length, FixturePlugin.ModelSha256, FixturePlugin.License,
            [new("test_tag", TaggerTagCategory.General)],
            new("input", "scores", "NCHW", 1, 1, "RGB", "stretch", "nearest", null, 1.0 / 255, [0, 0, 0], [1, 1, 1], "identity"));
        string path = Path.Combine(directory, LocalTaggerModelManifest.FileName);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(manifest, LocalTaggerModelManifest.JsonOptions));
        File.WriteAllBytes(Path.Combine(directory, LocalTaggerModelManifest.WeightsFileName), weights);
        return path;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
