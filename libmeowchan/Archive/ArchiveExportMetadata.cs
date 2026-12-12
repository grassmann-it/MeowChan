using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;

namespace MeowChan.Archive;

public sealed record ArchiveExportFile(string Path, long Length, string Sha256);
public sealed record ArchiveExportMetadata(int Version, Guid ExportId, int Generation, ResourceId Thread,
    string SourceUrl, DateTimeOffset ExportedAt, ArchiveHtmlExportOptions Options,
    DateTimeOffset? LastCapturedAt, long? CaptureRevision, int? PostCount,
    IReadOnlyList<ArchiveExportFile> Files)
{
    public bool AdoptedLegacy { get; init; }
}
public sealed record ArchiveExportInspection(ArchiveExportMetadata Metadata, string Directory,
    IReadOnlyList<string> ModifiedPaths, IReadOnlyList<string> ExtraPaths)
{
    public bool RequiresBackup => ModifiedPaths.Count != 0 || ExtraPaths.Count != 0;
    public string ObservedFingerprint { get; init; } = string.Empty;
}
public sealed record ArchiveExportOperationResult(ArchiveHtmlExportResult Export, ArchiveExportMetadata Metadata,
    string? BackupDirectory, bool HistoryRecorded, string? HistoryError);

public static class ArchiveExportMetadataFile
{
    public const string Name = "meowchan-export.json";
    internal const string MarkerSizeError = "Export marker exceeds its size limit.";
    internal const string InventoryPathError = "Export inventory contains an unsafe relative path.";
    private const int MaxMarkerBytes = 2_000_000;
    private const int MaxFiles = 100_000;
    private const long MaxFileBytes = 4L * 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<ArchiveExportMetadata> CreateAsync(string stage, ArchivedThreadView view,
        ArchiveHtmlExportOptions options, Guid id, int generation, CancellationToken token, bool adoptedLegacy = false)
    {
        List<ArchiveExportFile> files = new();
        Stack<string> pending = new();
        pending.Push(stage);
        while (pending.Count != 0)
        {
            foreach (string file in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                token.ThrowIfCancellationRequested();
                RejectLinks(file);
                if (Directory.Exists(file)) { pending.Push(file); continue; }
                string relative = System.IO.Path.GetRelativePath(stage, file).Replace(System.IO.Path.DirectorySeparatorChar, '/');
                ValidateRelative(relative);
                FileInfo info = new(file);
                if (info.Length > MaxFileBytes || files.Count >= MaxFiles)
                    throw new InvalidDataException("Export inventory exceeds its safety limits.");
                files.Add(new ArchiveExportFile(relative, info.Length,
                    Convert.ToHexString(await HashFileAsync(file, token).ConfigureAwait(false))));
            }
        }
        ArchiveExportMetadata metadata = new(1, id, generation, view.Summary.Id, view.Summary.Url,
            DateTimeOffset.UtcNow, options, adoptedLegacy ? null : view.Summary.LastCapturedAt,
            adoptedLegacy ? null : view.Summary.Revision,
            adoptedLegacy ? null : view.PostCount,
            files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()) { AdoptedLegacy = adoptedLegacy };
        await WriteMarkerAsync(stage, metadata, token).ConfigureAwait(false);
        return metadata;
    }

    internal static async Task WriteMarkerAsync(string stage, ArchiveExportMetadata metadata, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(metadata, JsonOptions);
        if (bytes.Length > MaxMarkerBytes) throw new InvalidDataException(MarkerSizeError);
        string marker = System.IO.Path.Combine(stage, Name);
        string pendingMarker = marker + ".pending-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(pendingMarker, bytes, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(pendingMarker, marker);
        }
        finally { if (File.Exists(pendingMarker)) File.Delete(pendingMarker); }
    }

    public static async Task<ArchiveExportInspection> InspectAsync(string directory, ResourceId? expectedThread = null,
        CancellationToken token = default)
    {
        string root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(directory));
        RejectLinks(root);
        FileInfo marker = new(System.IO.Path.Combine(root, Name));
        if (!marker.Exists || marker.LinkTarget != null || marker.Length > MaxMarkerBytes)
            throw new InvalidDataException("No supported export marker exists at this destination.");
        ArchiveExportMetadata? metadata;
        byte[] markerBytes;
        try
        {
            await using FileStream input = new(marker.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
            if (input.Length > MaxMarkerBytes) throw new InvalidDataException(MarkerSizeError);
            markerBytes = new byte[(int)input.Length];
            await input.ReadExactlyAsync(markerBytes, token).ConfigureAwait(false);
            if (markerBytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, markerBytes.Length);
            metadata = JsonSerializer.Deserialize<ArchiveExportMetadata>(markerBytes);
        }
        catch (JsonException ex) { throw new InvalidDataException("Export marker JSON is invalid.", ex); }
        if (metadata == null || metadata.Version != 1 || metadata.ExportId == Guid.Empty || metadata.Generation < 1 ||
            metadata.Thread == null || string.IsNullOrWhiteSpace(metadata.Thread.Source) ||
            string.IsNullOrWhiteSpace(metadata.Thread.Board) || string.IsNullOrWhiteSpace(metadata.Thread.Thread) ||
            string.IsNullOrWhiteSpace(metadata.SourceUrl) || metadata.Files == null ||
            metadata.Files.Count > MaxFiles || (expectedThread != null && metadata.Thread != expectedThread))
            throw new InvalidDataException("Export marker identity or version is invalid.");
        if (metadata.Options == null)
            metadata = metadata with { Options = new(false) };
        else if (metadata.AdoptedLegacy)
            // Older associations recorded true as a placeholder without a user choice.
            metadata = metadata with { Options = metadata.Options with { IncludeMedia = false } };
        HashSet<string> paths = new(StringComparer.Ordinal);
        foreach (ArchiveExportFile file in metadata.Files)
        {
            if (file == null) throw new InvalidDataException("Export inventory is invalid.");
            ValidateRelative(file.Path);
            if (!paths.Add(file.Path) || file.Length < 0 || file.Length > MaxFileBytes ||
                file.Sha256 == null || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Export inventory is invalid.");
        }
        if (!paths.Contains("index.html")) throw new InvalidDataException("Export HTML is absent from inventory.");
        string htmlPath = System.IO.Path.Combine(root, "index.html");
        RejectLinks(htmlPath);
        if (new FileInfo(htmlPath) is not { Exists: true, Length: <= MaxFileBytes })
            throw new InvalidDataException("Export HTML is unavailable.");
        using (FileStream htmlFile = new(htmlPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            byte[] sample = new byte[65_536];
            int count = htmlFile.Read(sample);
            if (count > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, count);
            string header = System.Text.Encoding.UTF8.GetString(sample, 0, count);
            string identity = WebUtility.HtmlEncode(metadata.Thread.Source + " /" + metadata.Thread.Board + "/ " + metadata.Thread.Thread);
            if (!header.Contains(identity, StringComparison.Ordinal))
                throw new InvalidDataException("Export HTML does not match its declared thread identity.");
        }
        List<string> modified = new();
        StringBuilder observed = new();
        observed.Append(Convert.ToHexString(SHA256.HashData(markerBytes)));
        foreach (ArchiveExportFile file in metadata.Files)
        {
            token.ThrowIfCancellationRequested();
            string path = System.IO.Path.Combine(root, file.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
            RejectLinks(path);
            FileInfo info = new(path);
            if (!info.Exists)
            {
                modified.Add(file.Path);
                observed.Append(file.Path).Append(":missing;");
                continue;
            }
            if (info.Length > MaxFileBytes) throw new InvalidDataException("An export file exceeds its safety limit.");
            if (info.Length != file.Length) modified.Add(file.Path);
            string hash = Convert.ToHexString(await HashFileAsync(path, token).ConfigureAwait(false));
            observed.Append(file.Path).Append(':').Append(hash).Append(';');
            if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase) && !modified.Contains(file.Path)) modified.Add(file.Path);
        }
        List<string> extra = new();
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(root);
        int traversed = 0;
        List<string> extraObservations = new();
        while (pendingDirectories.Count != 0)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(pendingDirectories.Pop()))
            {
                token.ThrowIfCancellationRequested();
                if (++traversed > MaxFiles * 2) throw new InvalidDataException("Export contains too many entries.");
                RejectLinks(path);
                string relative = System.IO.Path.GetRelativePath(root, path).Replace(System.IO.Path.DirectorySeparatorChar, '/');
                if (Directory.Exists(path))
                {
                    pendingDirectories.Push(path);
                    if (relative != "media" && !paths.Any(known => known.StartsWith(relative + "/", StringComparison.Ordinal)))
                    {
                        extra.Add(relative + "/");
                        extraObservations.Add(relative + "/");
                    }
                    continue;
                }
                if (relative != Name && !paths.Contains(relative))
                {
                    extra.Add(relative);
                    FileInfo info = new(path);
                    extraObservations.Add(relative + ":" + info.Length + ":" + info.LastWriteTimeUtc.Ticks);
                }
            }
        }
        foreach (string item in extraObservations.OrderBy(item => item, StringComparer.Ordinal)) observed.Append(item).Append(';');
        return new ArchiveExportInspection(metadata, root, modified, extra.OrderBy(path => path, StringComparer.Ordinal).ToArray())
        { ObservedFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(observed.ToString()))) };
    }

    internal static async Task<byte[]> HashFileAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        return await HashFileAsync(input, token).ConfigureAwait(false);
    }

    internal static async Task<byte[]> HashFileAsync(FileStream input, CancellationToken token)
    {
        const int bufferSize = 64 * 1024;
        SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = await input.ReadAsync(buffer.AsMemory(0, bufferSize), token).ConfigureAwait(false);
                if (read == 0) break;
                Interlocked.Add(ref counters.DiskRead, read);
                hash.AppendData(buffer, 0, read);
            }
            token.ThrowIfCancellationRequested();
            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    internal static void RejectLinks(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        string? current = full;
        while (current != null)
        {
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget != null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
                throw new InvalidDataException($"A symbolic link or reparse point cannot be used as an export target: '{current}' (requested path '{full}').");
            string? parent = System.IO.Path.GetDirectoryName(current);
            if (parent == current) break;
            current = parent;
        }
    }

    internal static void ValidateRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || System.IO.Path.IsPathRooted(path) || path.Contains('\\') ||
            path.Split('/').Any(part => part is "" or "." or ".." || part.Contains(':') || part.Any(char.IsControl)) ||
            path == Name)
            throw new InvalidDataException(InventoryPathError);
    }
}
