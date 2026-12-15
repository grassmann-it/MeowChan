using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Interop;
using MeowChan.Interop.Sidecars;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.Favorites;

/// <summary>A caller-frozen asset reference and immutable manifest view. No post association is required.</summary>
public sealed record FavoriteExportAsset(FavoriteAssetKey Key, long Length, string? OriginalFileName,
    MediaAssetSnapshot Manifest, string AssetId)
{
    public static FavoriteExportAsset From(ResourceId thread, MediaAssetSnapshot manifest, MediaAssetReference asset)
        => new(FavoriteAssetKey.From(thread, asset), asset.Length,
            asset.OriginalFileName ?? asset.RequestedFileName, manifest, asset.AssetId);
}

public enum FavoriteExportStatus { Copied, AlreadyExists, Missing, Failed, Cancelled }
public sealed record FavoriteExportItem(FavoriteAssetKey Key, FavoriteExportStatus Status, string? Path, string? Error)
{
    internal string? PreservedSidecarPath { get; init; }
}
public sealed record FavoriteExportResult(IReadOnlyList<FavoriteExportItem> Items)
{
    public int Copied => Items.Count(item => item.Status == FavoriteExportStatus.Copied);
    public int AlreadyExists => Items.Count(item => item.Status == FavoriteExportStatus.AlreadyExists);
    public int Missing => Items.Count(item => item.Status == FavoriteExportStatus.Missing);
    public int Failed => Items.Count(item => item.Status == FavoriteExportStatus.Failed);
    public int Cancelled => Items.Count(item => item.Status == FavoriteExportStatus.Cancelled);
}

internal sealed class OriginalExportSidecarOptions
{
    internal const int MinPairLimit = 1;
    internal const int MaxPairLimit = 1000;
    internal const int DefaultPairLimit = MaxPairLimit;

    internal OriginalExportSidecarOptions(int pairLimit = DefaultPairLimit, PrivateTagStoreSnapshot? privateTags = null,
        BooruCatalogSnapshot? sourceTags = null, bool xmp = false,
        IReadOnlyDictionary<FavoriteAssetKey, int>? ratings = null, IReadOnlyDictionary<FavoriteAssetKey, string>? labels = null,
        Func<FavoriteExportAsset, bool>? allowsExport = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pairLimit, MinPairLimit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pairLimit, MaxPairLimit);
        PairLimit = pairLimit;
        PrivateTags = privateTags;
        SourceTags = sourceTags;
        IsXmp = xmp;
        Ratings = ratings;
        Labels = labels;
        AllowsExport = allowsExport;
    }

    internal int PairLimit { get; }
    private PrivateTagStoreSnapshot? PrivateTags { get; }
    private BooruCatalogSnapshot? SourceTags { get; }
    private bool IsXmp { get; }
    private IReadOnlyDictionary<FavoriteAssetKey, int>? Ratings { get; }
    private IReadOnlyDictionary<FavoriteAssetKey, string>? Labels { get; }
    internal Func<FavoriteExportAsset, bool>? AllowsExport { get; }
    internal string Extension => IsXmp ? ".xmp" : ".json";

    internal SidecarExportResult Serialize(FavoriteExportAsset item)
    {
        string[] tags = ChosenTags(item).Take(PassiveSidecarCodec.MaxTags + 1).ToArray();
        if (!IsXmp) return PassiveSidecarCodec.SerializeChosenTags(tags);
        int? rating = Ratings?.TryGetValue(item.Key, out int value) == true ? value : null;
        return DigiKamXmpCodec.Serialize(PrivateTags != null || SourceTags != null ? tags : null,
            rating, Labels?.GetValueOrDefault(item.Key));
    }

    private IEnumerable<string> ChosenTags(FavoriteExportAsset item)
    {
        MediaAssetReference asset = item.Manifest.FindById(item.AssetId)!;
        if (PrivateTags is { } snapshot)
        {
            foreach (PrivateTagDefinition tag in snapshot.TagsOf(item.Key.Thread).Concat(MediaTags(snapshot, item, asset))
                .DistinctBy(tag => tag.Id))
                yield return tag.Name.Display;
        }
        if (SourceTags != null && BooruMediaIdentity.TryGetPostKey(item.Key.Thread, out var identity)
            && SourceTags.VisiblePost(identity) is { } record && record.LocalAssetId == asset.AssetId
            && record.LocalPath == asset.Path && record.OriginalIdentity.StorageId == asset.MediaIdentifier)
        {
            foreach (BooruPostClaimTag tag in record.Post.Tags)
                yield return tag.Category.ToString().ToLowerInvariant() + ":" + tag.Name;
        }
    }

    private static IEnumerable<PrivateTagDefinition> MediaTags(PrivateTagStoreSnapshot snapshot, FavoriteExportAsset item, MediaAssetReference asset)
    {
        MediaAttachmentBinding[] bindings = item.Manifest.AttachmentBindings.Values
            .Where(binding => binding.AssetId == item.AssetId).ToArray();
        if (bindings.Length == 0)
        {
            if (LocalMediaObservation.TryCreate(item.Key.Thread, item.Manifest.Directory, asset.RequestedFileName,
                asset.AssetId, asset.Length, asset.Sha256, out LocalMediaObservation? observation))
                return snapshot.TagsOf(new MediaTagSubject.Local(observation!, null));
            return Array.Empty<PrivateTagDefinition>();
        }
        return bindings.Where(binding => binding.Reference.Resource == item.Key.Thread
                && binding.Provider.MediaId == asset.MediaIdentifier && binding.Provider.Variant == asset.Variant
                && binding.Actual.Sha256 == asset.Sha256)
            .SelectMany(binding => PrivateMediaTagTarget.TryCreate(binding.Reference, asset.MediaIdentifier, asset.Variant,
                TransferMediaRole.Original, asset.Sha256, out PrivateMediaTagTarget? target, out _)
                ? snapshot.TagsOf(target!) : Array.Empty<PrivateTagDefinition>());
    }
}

/// <summary>Copies verified originals into stable source/board/thread folders without replacing existing files.</summary>
public static class FavoriteOriginalExporter
{
    /// <summary>Test-only seams for copy, pair publication and completed items.</summary>
    internal sealed class Hooks
    {
        internal Func<FavoriteExportAsset, Stream, Stream>? WrapOutput { get; init; }
        internal Action<FavoriteExportAsset, string>? AfterStagingFlushed { get; init; }
        internal Func<string, string, int>? ExternalRenameError { get; init; }
        internal Action<string>? BeforeDestinationCopy { get; init; }
        internal Action<string, int>? AfterDestinationChunk { get; init; }
        internal Action<string>? AfterDestinationFlushed { get; init; }
        internal Action<string>? BeforePairCompletion { get; init; }
        internal Action<FavoriteExportItem>? AfterItem { get; init; }
    }

    private const int MaxFileNameBytes = 255;
    internal const string PendingFilePrefix = ".favorite-pending-";

    internal static bool IsProfileStagingFile(string name)
    {
        if (!name.StartsWith(PendingFilePrefix, StringComparison.OrdinalIgnoreCase)) return false;
        ReadOnlySpan<char> tail = name.AsSpan(PendingFilePrefix.Length);
        return (tail.Length == 32 || (tail.Length > 32 && (tail[32..].SequenceEqual(".json") || tail[32..].SequenceEqual(".xmp"))))
            && Guid.TryParseExact(tail[..32], "N", out _);
    }

    public static Task<FavoriteExportResult> ExportAsync(IReadOnlyList<FavoriteExportAsset> assets,
        string destinationDirectory, CancellationToken cancellationToken = default)
        => ExportCoreAsync(assets, destinationDirectory, null, null, null, cancellationToken, null, null);

    /// <summary>Copies originals with <paramref name="filenameTemplate"/>. Empty or unusable templates retain the current naming.</summary>
    public static Task<FavoriteExportResult> ExportAsync(IReadOnlyList<FavoriteExportAsset> assets,
        string destinationDirectory, string? filenameTemplate, CancellationToken cancellationToken = default)
        => ExportCoreAsync(assets, destinationDirectory, null, filenameTemplate, null, cancellationToken, null, null);

    internal static Task<FavoriteExportResult> ExportAsync(IReadOnlyList<FavoriteExportAsset> assets, string destinationDirectory,
        string? filenameTemplate, OriginalExportSidecarOptions? sidecar, CancellationToken cancellationToken,
        Action<FavoriteExportAsset, Action?>? publishWithContentCheck = null, string? contentStagingDirectory = null)
        => ExportCoreAsync(assets, destinationDirectory, null, filenameTemplate, sidecar, cancellationToken, publishWithContentCheck, contentStagingDirectory);

    internal static Task<FavoriteExportResult> ExportWithHooksAsync(IReadOnlyList<FavoriteExportAsset> assets,
        string destinationDirectory, Hooks hooks, CancellationToken cancellationToken = default)
        => ExportCoreAsync(assets, destinationDirectory, hooks, null, null, cancellationToken, null, null);

    internal static Task<FavoriteExportResult> ExportWithHooksAsync(IReadOnlyList<FavoriteExportAsset> assets,
        string destinationDirectory, Hooks hooks, string? filenameTemplate, OriginalExportSidecarOptions? sidecar = null,
        CancellationToken cancellationToken = default, Action<FavoriteExportAsset, Action?>? publishWithContentCheck = null,
        string? contentStagingDirectory = null)
        => ExportCoreAsync(assets, destinationDirectory, hooks, filenameTemplate, sidecar, cancellationToken, publishWithContentCheck, contentStagingDirectory);

    private static async Task<FavoriteExportResult> ExportCoreAsync(IReadOnlyList<FavoriteExportAsset> assets,
        string destinationDirectory, Hooks? hooks, string? filenameTemplate, OriginalExportSidecarOptions? sidecar,
        CancellationToken cancellationToken, Action<FavoriteExportAsset, Action?>? publishWithContentCheck, string? contentStagingDirectory)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        FavoriteExportAsset[] frozen = assets.DistinctBy(asset => asset.Key).ToArray();
        foreach (FavoriteExportAsset item in frozen) Validate(item);
        string root = Path.GetFullPath(destinationDirectory);
        if (contentStagingDirectory != null)
            FavoriteExportPendingJournal.Recover(Path.GetFullPath(contentStagingDirectory));
        if (frozen.Length == 0) return new FavoriteExportResult(Array.Empty<FavoriteExportItem>());
        List<FavoriteExportItem> results = new(frozen.Length);
        foreach (FavoriteExportAsset item in frozen)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                results.Add(new FavoriteExportItem(item.Key, FavoriteExportStatus.Cancelled, null, null));
                continue;
            }
            try
            {
                publishWithContentCheck?.Invoke(item, null);
                SidecarExportResult? sidecarData = PrepareSidecar(item, sidecar, results.Count);
                results.Add(await CopyOneAsync(item, root, hooks, filenameTemplate, sidecarData, sidecar,
                    cancellationToken, publishWithContentCheck, contentStagingDirectory).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { results.Add(new FavoriteExportItem(item.Key, FavoriteExportStatus.Cancelled, null, null)); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { results.Add(new FavoriteExportItem(item.Key, FavoriteExportStatus.Missing, null, ex.Message)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { results.Add(new FavoriteExportItem(item.Key, FavoriteExportStatus.Failed, null, ex.Message)); }
            hooks?.AfterItem?.Invoke(results[^1]);
        }
        return new FavoriteExportResult(results);
    }

    private static SidecarExportResult? PrepareSidecar(FavoriteExportAsset item, OriginalExportSidecarOptions? sidecar, int index)
    {
        if (sidecar == null) return null;
        if (index >= sidecar.PairLimit) throw new InvalidDataException("The original is beyond the sidecar pair limit.");
        if (sidecar.AllowsExport?.Invoke(item) == false)
            throw new InvalidDataException("This medium is outside the current content boundary.");
        SidecarExportResult data = sidecar.Serialize(item);
        if (data.Error != SidecarError.None)
            throw new InvalidDataException("The selected metadata cannot be written as a sidecar: " + data.Error);
        return data;
    }

    private static void Validate(FavoriteExportAsset item)
    {
        ArgumentNullException.ThrowIfNull(item);
        FavoriteStore.Validate(item.Key);
        ArgumentNullException.ThrowIfNull(item.Manifest);
        if (item.Length < 0 || string.IsNullOrWhiteSpace(item.AssetId) || item.Key.Variant != "original")
            throw new ArgumentException("The export asset is incomplete.", nameof(item));
        MediaAssetReference asset = item.Manifest.FindById(item.AssetId)
            ?? throw new ArgumentException("The asset is absent from its frozen manifest.", nameof(item));
        if (asset.PreviewOnly || asset.Length != item.Length || asset.MediaIdentifier != item.Key.MediaIdentifier
            || asset.Variant != item.Key.Variant
            || !string.Equals(asset.Sha256, item.Key.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The export identity does not match its frozen manifest.", nameof(item));
    }

    private static async Task<FavoriteExportItem> CopyOneAsync(FavoriteExportAsset item, string root, Hooks? hooks, string? filenameTemplate,
        SidecarExportResult? sidecar, OriginalExportSidecarOptions? options, CancellationToken token,
        Action<FavoriteExportAsset, Action?>? publishWithContentCheck, string? contentStagingDirectory)
    {
        string directory = EnsureSafeDirectory(root, item.Key.Thread.Source, item.Key.Thread.Board,
            item.Key.Thread.Thread!);
        string name = TemplatedFileName(item, filenameTemplate) ?? SafeFileName(item.OriginalFileName);
        if (sidecar != null && !FitsSidecar(ExportFilenameTemplate.WithContentSuffix(name, item.Key.Sha256), options!.Extension))
            name = SafeFileName(item.OriginalFileName);
        bool contentGuarded = publishWithContentCheck != null && BooruMediaIdentity.IsBooruThread(item.Key.Thread);
        // Prefer staging outside the destination tree. Only a native cross-volume error permits
        // the journaled fallback that writes temporary plaintext into the export tree.
        string staging = contentGuarded ? RequireExternalStaging(root, contentStagingDirectory) : directory;
        string temporary = Path.Combine(staging, PendingFilePrefix + Guid.NewGuid().ToString("N"));
        try
        {
            await using (Stream source = await item.Manifest.OpenVerifiedReadAsync(item.AssetId, token).ConfigureAwait(false))
            await using (FileStream file = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                Stream output = hooks?.WrapOutput?.Invoke(item, file) ?? file;
                await CopyMeteredAsync(source, output, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            hooks?.AfterStagingFlushed?.Invoke(item, temporary);
            await using (FileStream check = new(temporary, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (check.Length != item.Length ||
                    !string.Equals(await HashFileAsync(check, token).ConfigureAwait(false),
                        item.Key.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Copied bytes no longer match the original manifest.");
            }
            try
            {
                return await PublishStagedAsync(temporary, foreignVolume: false).ConfigureAwait(false);
            }
            catch (CrossVolumeRenameException) when (contentGuarded)
            {
                string pending = Path.Combine(directory, PendingFilePrefix + Guid.NewGuid().ToString("N"));
                using var entry = new FavoriteExportPendingJournal.Entry(staging, pending, token);
                await using (FileStream source = new(temporary, FileMode.Open, FileAccess.Read, FileShare.Read,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    await CopyToDestinationPendingAsync(entry, source, pending).ConfigureAwait(false);
                if (!await SameBytesAsync(pending, item.Length, item.Key.Sha256, token).ConfigureAwait(false))
                    throw new InvalidDataException("Copied bytes no longer match the original manifest.");
                return await PublishStagedAsync(pending, foreignVolume: true).ConfigureAwait(false);
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }

        async Task<FavoriteExportItem> PublishStagedAsync(string pending, bool foreignVolume)
        {
            // Include the content identity from the start: choosing A before B must not decide
            // which of two equally named originals gets the unsuffixed name.
            string identityDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(TemplateIdentity(item))));
            for (int extraLength = 0; extraLength <= 64; extraLength = extraLength == 0 ? 16 : Math.Min(64, extraLength + 8))
            {
                token.ThrowIfCancellationRequested();
                string suffix = item.Key.Sha256.ToLowerInvariant()
                    + (extraLength == 0 ? "" : "-" + identityDigest[..extraLength]);
                string candidate = Path.Combine(directory, ExportFilenameTemplate.WithContentSuffix(name, suffix));
                if (sidecar != null)
                {
                    if (!FitsSidecar(candidate, options!.Extension)) break;
                    if (options?.AllowsExport?.Invoke(item) == false)
                        throw new InvalidDataException("This medium is outside the current content boundary.");
                    FavoriteExportItem? pair = await TryPublishPairAsync(item, pending, candidate, sidecar, options!.Extension,
                        hooks, token, Publish, Move, foreignVolume ? staging : null,
                        foreignVolume ? CopyToDestinationPendingAsync : null).ConfigureAwait(false);
                    if (pair != null) return pair;
                    if (extraLength == 64) break;
                    continue;
                }
                if (File.Exists(candidate) || Directory.Exists(candidate))
                {
                    if (await SameBytesAsync(candidate, item.Length, item.Key.Sha256, token).ConfigureAwait(false))
                    {
                        Publish(null);
                        return new(item.Key, FavoriteExportStatus.AlreadyExists, candidate, null);
                    }
                    if (extraLength == 64) break;
                    continue;
                }
                try
                {
                    Publish(() => Move(pending, candidate));
                    return new(item.Key, FavoriteExportStatus.Copied, candidate, null);
                }
                catch (IOException ex) when (ex is not CrossVolumeRenameException && File.Exists(candidate))
                {
                    if (await SameBytesAsync(candidate, item.Length, item.Key.Sha256, token).ConfigureAwait(false))
                    {
                        Publish(null);
                        return new(item.Key, FavoriteExportStatus.AlreadyExists, candidate, null);
                    }
                }
                if (extraLength == 64) break;
            }
            throw new IOException("No collision-free destination name is available.");

            void Move(string from, string to)
            {
                if (!contentGuarded) { File.Move(from, to); return; }
                int injectedError = foreignVolume ? 0 : hooks?.ExternalRenameError?.Invoke(from, to) ?? 0;
                if (foreignVolume && OperatingSystem.IsWindows())
                {
                    File.SetAttributes(from, FileAttributes.Normal);
                    try { MoveWithoutCopy(from, to, injectedError); }
                    catch (IOException)
                    {
                        File.SetAttributes(from, FileAttributes.Hidden);
                        throw;
                    }
                    return;
                }
                MoveWithoutCopy(from, to, injectedError);
            }
        }

        async Task CopyToDestinationPendingAsync(FavoriteExportPendingJournal.Entry entry, Stream source, string pending)
        {
            // Do not hold the profile lock across I/O: a rule or catalog update must be able to
            // revoke the export. Check before the first byte and between bounded writes.
            hooks?.BeforeDestinationCopy?.Invoke(pending);
            Publish(null);
            await using (FileStream output = entry.OpenWrite())
            {
                byte[] buffer = new byte[256 * 1024];
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
                {
                    if (source is FileStream)
                        Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
                    ValueTask write = default;
                    Publish(() => write = output.WriteAsync(buffer.AsMemory(0, read), token));
                    await write.ConfigureAwait(false);
                    hooks?.AfterDestinationChunk?.Invoke(pending, read);
                    Publish(null);
                }
                output.Flush(flushToDisk: true);
                Publish(null);
            }
            hooks?.AfterDestinationFlushed?.Invoke(pending);
        }

        void Publish(Action? moveFiles)
        {
            token.ThrowIfCancellationRequested();
            void MoveFiles()
            {
                token.ThrowIfCancellationRequested();
                moveFiles?.Invoke();
            }
            if (publishWithContentCheck != null) publishWithContentCheck(item, moveFiles == null ? null : MoveFiles);
            else MoveFiles();
        }
    }

    private static string RequireExternalStaging(string exportRoot, string? stagingDirectory)
    {
        if (stagingDirectory == null) throw new IOException();
        string staging = EnsureSafeDirectory(Path.GetFullPath(stagingDirectory));
        // Compare actual directory identities as well as avoiding symlink/junction traversal:
        // a different spelling (e.g. a Windows short name) must not put staging under the target.
        var exportIdentity = ProfileDirectoryIdentity.Capture(exportRoot);
        for (DirectoryInfo? ancestor = new(staging); ancestor != null; ancestor = ancestor.Parent)
        {
            var identity = ProfileDirectoryIdentity.Capture(ancestor.FullName);
            if (exportIdentity.SameDirectory(identity)) throw new IOException();
        }
        return staging;
    }

    private sealed class CrossVolumeRenameException(string message) : IOException(message) { }

    private static void MoveWithoutCopy(string from, string to, int error)
    {
        // File.Move can fall back to a cross-volume copy, leaving a partially published file
        // on interruption. Only rename here; the caller owns the journaled copy fallback.
        if (OperatingSystem.IsWindows())
        {
            if (error == 0)
            {
                if (MoveFileEx(RegularProfileFile.WindowsReadPath(from), RegularProfileFile.WindowsReadPath(to), 0)) return;
                error = Marshal.GetLastPInvokeError();
            }
        }
        else if (error == 0)
        {
            using var source = ProfileDirectoryIdentity.OpenDirectory(Path.GetDirectoryName(from)!);
            using var target = ProfileDirectoryIdentity.OpenDirectory(Path.GetDirectoryName(to)!);
            error = PosixExclusiveRename.Move(source, Path.GetFileName(from), target, Path.GetFileName(to));
            if (error == 0) return;
        }
        string message = new System.ComponentModel.Win32Exception(error).Message;
        if (error == (OperatingSystem.IsWindows() ? 17 /* ERROR_NOT_SAME_DEVICE */ : 18 /* EXDEV */))
            throw new CrossVolumeRenameException(message);
        throw new IOException(message);
    }

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string from, string to, uint flags);

    private static bool FitsSidecar(string original, string extension) =>
        Encoding.UTF8.GetByteCount(Path.GetFileName(original)) <= MaxFileNameBytes - extension.Length;

    private static async Task<FavoriteExportItem?> TryPublishPairAsync(FavoriteExportAsset item, string temporary, string original,
        SidecarExportResult data, string extension, Hooks? hooks, CancellationToken token, Action<Action?> publish,
        Action<string, string> move, string? journalProfile,
        Func<FavoriteExportPendingJournal.Entry, Stream, string, Task>? copyPending)
    {
        string sidecar = original + extension;
        bool originalExists = Path.Exists(original);
        if (originalExists && !await SameBytesAsync(original, item.Length, item.Key.Sha256, token).ConfigureAwait(false))
            return null;
        if (Path.Exists(sidecar))
        {
            if (originalExists && await SameBytesAsync(sidecar, data.Utf8.Length,
                Convert.ToHexStringLower(SHA256.HashData(data.Utf8.AsSpan())), token).ConfigureAwait(false))
            {
                publish(null);
                return new(item.Key, FavoriteExportStatus.AlreadyExists, original, null);
            }
            return null;
        }

        string staged = journalProfile == null ? temporary + extension
            : Path.Combine(Path.GetDirectoryName(temporary)!, PendingFilePrefix + Guid.NewGuid().ToString("N") + extension);
        bool published = false;
        using var entry = journalProfile == null ? null : new FavoriteExportPendingJournal.Entry(journalProfile, staged, token);
        try
        {
            if (entry != null)
            {
                using MemoryStream source = new(data.Utf8.ToArray(), writable: false);
                await copyPending!(entry, source, staged).ConfigureAwait(false);
            }
            else
            {
                await using FileStream file = new(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await file.WriteAsync(data.Utf8.AsMemory(), token).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            publish(() =>
            {
                move(staged, sidecar);
                published = true;
                // Finish this pair even if cancellation arrives. The published sidecar path can already belong to another writer.
                hooks?.BeforePairCompletion?.Invoke(original);
                if (!originalExists) move(temporary, original);
            });
            return new(item.Key, originalExists ? FavoriteExportStatus.AlreadyExists : FavoriteExportStatus.Copied, original, null);
        }
        catch (IOException ex) when (ex is not CrossVolumeRenameException && !published && Path.Exists(sidecar))
        {
            return null;
        }
        catch (Exception ex) when (published && ex is (IOException or UnauthorizedAccessException))
        {
            return new(item.Key, FavoriteExportStatus.Failed, null, ex.Message) { PreservedSidecarPath = sidecar };
        }
        finally
        {
            if (entry == null && !published && File.Exists(staged)) File.Delete(staged);
        }
    }

    private static async Task<bool> SameBytesAsync(string path, long length, string sha256, CancellationToken token)
    {
        FileInfo info = new(path);
        if (!info.Exists || info.LinkTarget != null || info.Length != length) return false;
        await using FileStream existing = new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return string.Equals(await HashFileAsync(existing, token).ConfigureAwait(false),
            sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task CopyMeteredAsync(Stream source, Stream destination, CancellationToken token)
    {
        SourceCounters? counters = source is FileStream ? TransferMeter.For(TransferMeter.LocalKey) : null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, 65536), token).ConfigureAwait(false)) != 0)
            {
                if (counters != null) Interlocked.Add(ref counters.DiskRead, read);
                await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static async Task<string> HashFileAsync(FileStream stream, CancellationToken token)
    {
        SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
        using IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, 65536), token).ConfigureAwait(false)) != 0)
            {
                Interlocked.Add(ref counters.DiskRead, read);
                sha.AppendData(buffer, 0, read);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static string EnsureSafeDirectory(string root, params string[] identity)
    {
        string current = Path.GetPathRoot(root)!;
        foreach (string part in Path.GetRelativePath(current, root).Split(Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue; // Path.GetRelativePath returns "." for a volume root.
            current = Path.Combine(current, part);
            EnsureRealDirectory(current);
        }
        foreach (string part in identity)
        {
            current = Path.Combine(current, SafeComponent(part));
            EnsureRealDirectory(current);
        }
        return current;
    }

    private static void EnsureRealDirectory(string path)
    {
        if (File.Exists(path) || (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
            throw new InvalidDataException("An export path is a file or symbolic link.");
        if (!Directory.Exists(path)) Directory.CreateDirectory(path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("An export path is a symbolic link.");
    }

    private static string SafeComponent(string original)
    {
        string clean = Clean(original, 32);
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(original))).ToLowerInvariant();
        return clean + "-" + digest;
    }

    /// <summary>
    /// The name the filename template gives this file, or null to keep <see cref="SafeFileName"/>: no template, no usable extension, or a
    /// name the template cannot produce safely. The identity is the same string that decides collisions below, so a name never depends on the batch.
    /// </summary>
    private static string? TemplatedFileName(FavoriteExportAsset item, string? template)
    {
        if (!ExportFilenameTemplate.IsActive(template)) return null;
        string extension = Path.GetExtension((item.OriginalFileName ?? string.Empty).Replace('\\', '/').Split('/').LastOrDefault() ?? string.Empty).TrimStart('.');
        string safeExtension = Clean(extension, 12);
        if (extension.Length == 0 || safeExtension == "item" || safeExtension.Any(ch => !char.IsAsciiLetterOrDigit(ch))) return null;
        return ExportFilenameTemplate.TryRender(template, TemplateIdentity(item), Clean(item.Key.Thread.Source, 40),
            Clean(item.Key.Thread.Thread!, 40), "original", item.Key.Sha256, safeExtension, FilenameMd5(item));
    }

    private static string TemplateIdentity(FavoriteExportAsset item) => ExportFilenameTemplate.ItemIdentity(
        item.Key.Thread.Source, item.Key.Thread.Board, item.Key.Thread.Thread!, item.Key.MediaIdentifier, item.Key.Variant);

    private static string? FilenameMd5(FavoriteExportAsset item)
    {
        string? value = item.Manifest.FindById(item.AssetId)?.Md5;
        Span<byte> bytes = stackalloc byte[16];
        return value is not null && Convert.TryFromBase64String(value, bytes, out int written) && written == bytes.Length
            ? Convert.ToHexStringLower(bytes) : null;
    }

    private static string SafeFileName(string? original)
    {
        string raw = original ?? "original";
        string leaf = raw.Replace('\\', '/').Split('/').LastOrDefault() ?? "original";
        string extension = Path.GetExtension(leaf);
        string stem = extension.Length == 0 ? leaf : leaf[..^extension.Length];
        string safeExtension = Clean(extension.TrimStart('.'), 12);
        return Clean(stem, 80) + (extension.Length == 0 || safeExtension == "item" ? "" : "." + safeExtension);
    }

    private static string Clean(string value, int limit)
    {
        string clean = new(value.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_')
            .Take(limit).ToArray());
        clean = clean.Trim('_', '.', ' ');
        if (clean.Length == 0) clean = "item";
        string upper = clean.ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL" ||
            (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))
             && upper[3] is >= '1' and <= '9')) clean = "_" + clean;
        return clean;
    }
}
