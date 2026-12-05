using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using MeowChan.Persistence;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Contracts;

namespace MeowChan.PluginHost.Runtime;

internal static class ArtifactVerifier
{
    private const int MaximumCachedStamps = 128;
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
        && TryMatchCachedStamp(Path.GetFullPath(path), expected.ToLowerInvariant());

    public static async Task<Dictionary<string, string>> VerifyAsync(PluginArtifact artifact, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(artifact.ExecutionRevision) || string.IsNullOrWhiteSpace(artifact.CompilationFingerprint))
            throw new PluginWorkerException("artifact", "An artifact must identify its compilation and complete execution revision.");
        string assembly = Path.GetFullPath(artifact.AssemblyPath);
        await VerifyHashAsync(assembly, artifact.AssemblySha256, token).ConfigureAwait(false);
        string root = Path.GetFullPath(artifact.ResourceRootPath ?? Path.GetDirectoryName(assembly)!);
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        Dictionary<string, string> resources = new(StringComparer.Ordinal);
        foreach (PluginArtifactResource resource in artifact.Resources)
        {
            if (resource.Rid != null && resource.Rid != System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier) continue;
            if (string.IsNullOrWhiteSpace(resource.Name) || Path.IsPathRooted(resource.RelativePath))
                throw new PluginWorkerException("resource", "Invalid resource name or rooted resource path.");
            string path = Path.GetFullPath(Path.Combine(root, resource.RelativePath));
            if (!path.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new PluginWorkerException("resource", "A resource path escapes its verified bundle.");
            for (string? current = path; current != null && current.Length >= root.Length; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new PluginWorkerException("resource", "Linked resource paths are not supported.");
            if (!HasReceipt(artifact, path, resource.Sha256)) await VerifyHashAsync(path, resource.Sha256, token).ConfigureAwait(false);
            if (!resources.TryAdd(resource.Name, path)) throw new PluginWorkerException("resource", "Duplicate applicable resource name.");
        }
        return resources;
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

    private static async Task VerifyHashAsync(string path, string expected, CancellationToken token)
    {
        if (expected.Length != 64 || !expected.All(Uri.IsHexDigit)) throw new PluginWorkerException("artifact", "Missing or malformed SHA-256.");
        token.ThrowIfCancellationRequested();
        string normalizedExpected = expected.ToLowerInvariant();
        if (TryMatchCachedStamp(path, normalizedExpected)) return;

        await using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        FileStamp stamp = FileStamp.OfExclusive(file.SafeFileHandle, path);
        Interlocked.Increment(ref s_fullHashes);
        string actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
        if (!string.Equals(normalizedExpected, actual, StringComparison.Ordinal))
            throw new PluginWorkerException("artifact", "The plugin artifact or resource hash does not match its immutable manifest.");
        if (stamp.Native)
        {
            lock (StampCacheGate)
            {
                if (VerifiedStampCache.Count >= MaximumCachedStamps && !VerifiedStampCache.ContainsKey(path))
                    VerifiedStampCache.Clear();
                VerifiedStampCache[path] = (normalizedExpected, stamp);
            }
        }
    }

    private static bool TryMatchCachedStamp(string path, string normalizedExpected)
    {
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
            using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (OperatingSystem.IsWindows())
            {
                return RegularProfileFile.TryGetIdentity(path) is { } pathIdentity
                    && RegularProfileFile.TryGetWindowsHandleIdentity(handle, out RegularProfileFileIdentity? handleIdentity)
                    && handleIdentity == pathIdentity
                    && FileStamp.OfExclusive(handle, path) == expectedStamp;
            }
            return FileStamp.Of(path) == expectedStamp && FileStamp.Of(handle, path) == expectedStamp;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
