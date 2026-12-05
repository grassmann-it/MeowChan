using System.Buffers;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;

namespace MeowChan.PluginHost.Compilation;

internal sealed record ToolchainFile(string Path, string Sha256, string Role);
internal sealed record ToolchainManifest(int SchemaVersion, string TargetFramework, string Options,
    string CompilerFingerprint, string SdkFingerprint, string ReferenceFingerprint, ToolchainFile[] Files);
internal sealed record CompilerRequest(byte[] Source, string OriginalPath, string CompilationFingerprint,
    string ToolchainFingerprint, string OutputPath);
internal sealed record CompilerResponse(bool Success, string? FailureKind, CompilerWireDiagnostic[] Diagnostics);
internal sealed record CompilerWireDiagnostic(string Code, string Message, string? FilePath, int? Line, int? Column, string Severity);

internal static class CompilerWire
{
    internal const int MaximumSourceBytes = 4 * 1024 * 1024;
    internal const int MaximumRequestBytes = 8 * 1024 * 1024;
    internal const int MaximumResponseBytes = 1024 * 1024;
    internal const string Options = "net10.0;csharp14;release;deterministic;nullable=enable;unsafe=false;generators=none;v1";
    internal static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = false };
    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static string HashParts(params string[] parts)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string part in parts)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(part);
            hash.AppendData(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(bytes.Length)));
            hash.AppendData(bytes);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static string FileSetHash(IEnumerable<ToolchainFile> files) => HashParts(files.OrderBy(f => f.Path, StringComparer.Ordinal)
        .SelectMany(f => new[] { f.Role, f.Path, f.Sha256 }).ToArray());
    internal static string ToolchainHash(ToolchainManifest manifest) => HashParts(manifest.TargetFramework, manifest.Options,
        manifest.CompilerFingerprint, manifest.SdkFingerprint, manifest.ReferenceFingerprint);
    internal static string ResolvePath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains('\\') || relativePath.Contains(':') ||
            relativePath.Split('/').Any(p => p is "" or "." or ".."))
            throw new InvalidDataException("A manifest path must be a normalized relative path.");
        string fullRoot = Path.GetFullPath(root);
        string result = fullRoot;
        // Reject symlink components as well as lexical traversal. The install/cache tree is never a symlink shortcut.
        if (Directory.Exists(fullRoot) && (File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The manifest root cannot be a symbolic link.");
        foreach (string component in relativePath.Split('/'))
        {
            result = Path.Combine(result, component);
            if ((File.Exists(result) || Directory.Exists(result)) && (File.GetAttributes(result) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("A manifest path cannot traverse symbolic links.");
        }
        return result;
    }
    internal static FileOptions WindowsOpenReadOptions(bool asynchronous) =>
        asynchronous ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.SequentialScan;

    // A normal FileStream open can wait indefinitely on a FIFO before cancellation is observed.
    // Nonblocking, no-follow POSIX opens keep local special-file candidates from trapping inventory/build tasks.
    internal static SafeFileHandle OpenRead(string path, bool asynchronous = true)
    {
        if (OperatingSystem.IsWindows())
            return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, WindowsOpenReadOptions(asynchronous));
        int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x100 | 0x1000000 : 0x800 | 0x20000 | 0x80000;
        int descriptor = OpenUnix(path, flags);
        if (descriptor < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            string message = $"Cannot read {path}: {new System.ComponentModel.Win32Exception(error).Message}";
            if (error == 13) throw new UnauthorizedAccessException(message);
            throw new IOException(message);
        }
        return new SafeFileHandle(new IntPtr(descriptor), ownsHandle: true);
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenUnix([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    internal static async Task<byte[]> ReadBoundedAsync(string path, int maximum, CancellationToken cancellationToken)
    {
        (byte[] bytes, _) = await ReadBoundedWithStampAsync(path, maximum, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>Same bounds and open rules as <see cref="ReadBoundedAsync"/>, plus a native file identity when the
    /// handle's stamp was unchanged across the read.</summary>
    internal static async Task<(byte[] Bytes, FileStamp Stamp)> ReadBoundedWithStampAsync(string path, int maximum, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SafeFileHandle handle = OpenRead(path);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long expectedLength = RandomAccess.GetLength(handle);
            if (expectedLength > maximum) throw new InvalidDataException($"File exceeds {maximum} bytes: {path}");
            FileStamp before = FileStamp.Of(handle, path);
            using MemoryStream output = new((int)Math.Clamp(expectedLength, 0, maximum));
            int count;
            while ((count = await RandomAccess.ReadAsync(handle, buffer, output.Length, cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > maximum) throw new InvalidDataException($"File exceeds {maximum} bytes: {path}");
                output.Write(buffer, 0, count);
            }
            FileStamp after = FileStamp.Of(handle, path);
            FileStamp stable = before.Native && before == after && before.Length == output.Length ? before : default;
            return (output.ToArray(), stable);
        }
        catch (NotSupportedException exception) { throw new IOException($"Only regular seekable files can be read: {path}", exception); }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>Same bounds, open rules and failures as <see cref="ReadBoundedAsync"/>, but hashes while reading
    /// instead of buffering the whole file. The hash covers exactly the bytes a bounded read would return.</summary>
    internal static async Task<(long Length, string Sha256)> HashBoundedAsync(string path, int maximum, CancellationToken cancellationToken)
    {
        (long length, string sha256, _) = await HashBoundedWithStampAsync(path, maximum, cancellationToken).ConfigureAwait(false);
        return (length, sha256);
    }

    /// <summary>Streams and hashes a bounded regular file while capturing a stable native <see cref="FileStamp"/>
    /// from the exact open handle that was hashed.</summary>
    internal static async Task<(long Length, string Sha256, FileStamp Stamp)> HashBoundedWithStampAsync(string path, int maximum, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SafeFileHandle handle = OpenRead(path);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            if (RandomAccess.GetLength(handle) > maximum) throw new InvalidDataException($"File exceeds {maximum} bytes: {path}");
            FileStamp before = FileStamp.Of(handle, path);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length = 0;
            int count;
            while ((count = await RandomAccess.ReadAsync(handle, buffer, length, cancellationToken).ConfigureAwait(false)) != 0)
            {
                length += count;
                if (length > maximum) throw new InvalidDataException($"File exceeds {maximum} bytes: {path}");
                hash.AppendData(buffer, 0, count);
            }
            FileStamp after = FileStamp.Of(handle, path);
            FileStamp stable = before.Native && before == after && before.Length == length ? before : default;
            return (length, Convert.ToHexStringLower(hash.GetHashAndReset()), stable);
        }
        catch (NotSupportedException exception) { throw new IOException($"Only regular seekable files can be read: {path}", exception); }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static async Task<ToolchainManifest> ReadToolchainAsync(string directory, CancellationToken cancellationToken)
    {
        ToolchainManifest manifest = ParseToolchainManifest(
            await ReadBoundedAsync(ResolvePath(directory, "toolchain.json"), MaximumResponseBytes, cancellationToken));
        long total = 0;
        foreach (ToolchainFile file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (long length, string sha256) = await HashBoundedAsync(ResolvePath(directory, file.Path), MaximumToolchainFileBytes, cancellationToken);
            total += length;
            if (total > MaximumToolchainBytes || sha256 != file.Sha256)
                throw new InvalidDataException($"Compiler toolchain integrity check failed: {file.Path}");
        }
        CheckToolchainFingerprints(manifest);
        return manifest;
    }

    internal const int MaximumToolchainFileBytes = 64 * 1024 * 1024;
    internal const long MaximumToolchainBytes = 256 * 1024 * 1024;

    /// <summary>Shape rules of toolchain.json; the caller still has to hash every listed file.</summary>
    internal static ToolchainManifest ParseToolchainManifest(byte[] json)
    {
        ToolchainManifest manifest = JsonSerializer.Deserialize<ToolchainManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("Missing toolchain manifest.");
        if (manifest.SchemaVersion != 1 || manifest.TargetFramework != "net10.0" || manifest.Options != Options ||
            manifest.Files is null || manifest.Files.Length is < 4 or > 512 ||
            manifest.Files.Any(f => f is null || !IsHash(f.Sha256) || f.Role is not ("compiler" or "framework" or "sdk")) ||
            manifest.Files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.Files.Length ||
            manifest.Files.Count(f => f.Role == "sdk") != 1 || manifest.Files.Count(f => f.Role == "compiler") < 3 ||
            manifest.Files.Count(f => f.Role == "framework") < 1)
            throw new InvalidDataException("Unsupported or incomplete compiler toolchain manifest.");
        return manifest;
    }

    /// <summary>The fingerprints toolchain.json claims must follow from its (verified) file hashes.</summary>
    internal static void CheckToolchainFingerprints(ToolchainManifest manifest)
    {
        if (FileSetHash(manifest.Files.Where(f => f.Role == "compiler")) != manifest.CompilerFingerprint ||
            FileSetHash(manifest.Files.Where(f => f.Role != "compiler")) != manifest.ReferenceFingerprint ||
            manifest.Files.Single(f => f.Role == "sdk").Sha256 != manifest.SdkFingerprint)
            throw new InvalidDataException("Compiler toolchain fingerprint mismatch.");
    }
}
