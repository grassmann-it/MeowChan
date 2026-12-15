using System.Buffers;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Contracts;
using MeowChan.Storage;

namespace MeowChan.PluginHost.Runtime;

internal static class ArtifactVerifier
{
    private const int MaximumCachedStamps = 256;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly object StampCacheGate = new();
    private static readonly Dictionary<string, (string ExpectedLower, FileStamp Stamp)> VerifiedStampCache = new(PathComparer);
    private static long s_fullHashes;

    /// <summary>Full SHA-256 reads performed across the host process (diagnostics and tests).</summary>
    internal static long FullHashCount => Interlocked.Read(ref s_fullHashes);

    internal static bool HasCachedStampForTest(string path, string expected) =>
        expected.Length == 64 && expected.All(Uri.IsHexDigit)
        && TryMatchCachedStamp(Path.GetFullPath(path), expected.ToLowerInvariant(), out _);

    internal static void RecordVerifiedStamp(string path, string expectedSha256, FileStamp stamp)
    {
        if (!stamp.Native || expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit)) return;
        string fullPath = Path.GetFullPath(path);
        string normalizedExpected = expectedSha256.ToLowerInvariant();
        lock (StampCacheGate)
        {
            if (VerifiedStampCache.Count >= MaximumCachedStamps && !VerifiedStampCache.ContainsKey(fullPath))
                VerifiedStampCache.Clear();
            VerifiedStampCache[fullPath] = (normalizedExpected, stamp);
        }
    }

    internal static bool TryMatchVerifiedStamp(string path, string expectedSha256, out long length)
    {
        length = 0;
        if (expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit)) return false;
        return TryMatchCachedStamp(Path.GetFullPath(path), expectedSha256.ToLowerInvariant(), out length);
    }

    public static async Task<Dictionary<string, string>> VerifyAsync(PluginArtifact artifact, CancellationToken token)
    {
        (Dictionary<string, string> resources, _) = await VerifyWithHashCountForTestAsync(artifact, token).ConfigureAwait(false);
        return resources;
    }

    internal static async Task<(Dictionary<string, string> Resources, int FullHashes)> VerifyWithHashCountForTestAsync(
        PluginArtifact artifact, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(artifact.ExecutionRevision) || string.IsNullOrWhiteSpace(artifact.CompilationFingerprint))
            throw new PluginWorkerException("artifact", "An artifact must identify its compilation and complete execution revision.");
        int fullHashes = 0;
        string assembly = Path.GetFullPath(artifact.AssemblyPath);
        if (await VerifyHashAsync(assembly, artifact.AssemblySha256, token).ConfigureAwait(false)) fullHashes++;
        string root = Path.GetFullPath(artifact.ResourceRootPath ?? Path.GetDirectoryName(assembly)!);
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        Dictionary<string, string> resources = new(StringComparer.Ordinal);
        foreach (PluginArtifactResource resource in artifact.Resources)
        {
            if (resource.Rid != null && resource.Rid != System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier) continue;
            if (string.IsNullOrWhiteSpace(resource.Name) || Path.IsPathRooted(resource.RelativePath))
                throw new PluginWorkerException("resource", "Invalid resource name or rooted resource path.");
            string path = Path.GetFullPath(Path.Combine(root, resource.RelativePath));
            if (!path.StartsWith(prefix, PathComparison))
                throw new PluginWorkerException("resource", "A resource path escapes its verified bundle.");
            for (string? current = path; current != null && current.Length >= root.Length; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new PluginWorkerException("resource", "Linked resource paths are not supported.");
            if (!HasReceipt(artifact, path, resource.Sha256)
                && await VerifyHashAsync(path, resource.Sha256, token).ConfigureAwait(false))
                fullHashes++;
            if (!resources.TryAdd(resource.Name, path)) throw new PluginWorkerException("resource", "Duplicate applicable resource name.");
        }
        return (resources, fullHashes);
    }
    // A receipt replaces the second hash only while the file provably is the hashed one: same path, same expected
    // hash, a native identity (device, inode, size, modification and status-change time; a write, replacement or
    // permission change moves it). Any doubt hashes again, so a failure here is never an error by itself.
    internal static bool HasReceipt(PluginArtifact artifact, string path, string expected)
    {
        foreach (VerifiedFileReceipt receipt in artifact.VerifiedResources)
        {
            if (!receipt.Stamp.Native || !string.Equals(receipt.FullPath, path, PathComparison)
                || !string.Equals(receipt.Sha256, expected, StringComparison.OrdinalIgnoreCase)) continue;
            try { return FileStamp.Of(path) == receipt.Stamp; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            { return false; }
        }
        return false;
    }

    private static async Task<bool> VerifyHashAsync(string path, string expected, CancellationToken token)
    {
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit)) throw new PluginWorkerException("artifact", "Missing or malformed SHA-256.");
        token.ThrowIfCancellationRequested();
        string normalizedExpected = expected.ToLowerInvariant();
        if (TryMatchCachedStamp(path, normalizedExpected, out _)) return false;

        await using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        FileStamp before = FileStamp.OfExclusive(file.SafeFileHandle, path);
        Interlocked.Increment(ref s_fullHashes);
        string actual = await HashArtifactAsync(file, token).ConfigureAwait(false);
        if (!string.Equals(normalizedExpected, actual, StringComparison.Ordinal))
            throw new PluginWorkerException("artifact", "The plugin artifact or resource hash does not match its immutable manifest.");
        FileStamp after = FileStamp.OfExclusive(file.SafeFileHandle, path);
        if (before.Native && before == after)
            RecordVerifiedStamp(path, normalizedExpected, before);
        return true;
    }

    private static async Task<string> HashArtifactAsync(FileStream file, CancellationToken token)
    {
        SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
        BandwidthLimiter? limiter = IntegrityReadMeter.ReadLimit;
        using IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        long total = 0;
        try
        {
            int read;
            while ((read = await file.ReadAsync(buffer.AsMemory(0, 65536), token).ConfigureAwait(false)) != 0)
            {
                total += read;
                Interlocked.Add(ref counters.DiskRead, read);
                sha.AppendData(buffer, 0, read);
                if (limiter != null) await limiter.ThrottleAsync(read, token).ConfigureAwait(false);
            }
            return Convert.ToHexStringLower(sha.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (total > 0) IntegrityReadMeter.Add(total);
        }
    }

    private static bool TryMatchCachedStamp(string path, string normalizedExpected, out long length)
    {
        length = 0;
        FileStamp expectedStamp;
        lock (StampCacheGate)
        {
            if (!VerifiedStampCache.TryGetValue(path, out (string ExpectedLower, FileStamp Stamp) entry)
                || !entry.Stamp.Native || !string.Equals(entry.ExpectedLower, normalizedExpected, StringComparison.Ordinal))
                return false;
            expectedStamp = entry.Stamp;
        }
        try
        {
            using SafeFileHandle handle = CompilerWire.OpenRead(path, asynchronous: false);
            if (OperatingSystem.IsWindows())
            {
                if (RegularProfileFile.TryGetIdentity(path) is not { } pathIdentity
                    || !RegularProfileFile.TryGetWindowsHandleIdentity(handle, out RegularProfileFileIdentity? handleIdentity)
                    || handleIdentity != pathIdentity || FileStamp.OfExclusive(handle, path) != expectedStamp)
                    return false;
            }
            else if (FileStamp.Of(path) != expectedStamp || FileStamp.Of(handle, path) != expectedStamp)
                return false;
            length = expectedStamp.Length;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
