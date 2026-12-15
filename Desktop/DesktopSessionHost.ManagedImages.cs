using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Lifecycle;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private const string ManagedImagesTarget = "managed-images";
    private static ReadOnlySpan<byte> ManagedPngSignature => [137, 80, 78, 71, 13, 10, 26, 10];
    private static ReadOnlySpan<byte> ManagedJpegSignature => [255, 216, 255];
    private ManagedMediaStore? _managedImages;
    internal Func<Task>? BeforeManagedImageSourcePublishForTests { get; set; }

    private ManagedMediaStore ManagedImages => LazyInitializer.EnsureInitialized(ref _managedImages,
        () => new(_profileLease, () => Math.Max(0, Config.MinimumFreeSpaceGiB) * 1024L * 1024 * 1024));

    internal Task<IReadOnlyList<ManagedMediaEntry>> ListManagedImagesAsync(bool trashed, CancellationToken token)
    {
        RequireManagedImagesReady();
        return Task.Run(() => ManagedImages.ListAsync(trashed, token), token);
    }

    internal Task<ManagedMediaEntry> ImportManagedImageAsync(IStorageFile file, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(file);
        return ImportManagedImagePathAsync(LocalPath(file), token);
    }

    internal Task<ManagedMediaEntry> ImportManagedImagePathAsync(string path, CancellationToken token)
    {
        RequireManagedImagesReady();
        return RunInteractiveWithAdmissionAsync(nameof(ImportManagedImageAsync), ManagedImagesTarget, async admission =>
        {
            token.ThrowIfCancellationRequested();
            string full = Path.GetFullPath(path);
            RegularProfileFileIdentity chosen = RegularProfileFile.TryGetIdentity(full)
                ?? throw new InvalidDataException("The selected image is not a regular file.");
            await using FileStream input = RegularProfileFile.OpenRead(full);
            if (RegularProfileFile.TryGetIdentity(input) != chosen)
                throw new InvalidDataException("The selected image changed while opening it.");
            long length = input.Length;
            string mediaType = await ReadManagedImageTypeAsync(input, length, token).ConfigureAwait(false);
            string sha256 = await ReadManagedImageDigestAsync(input, length, token).ConfigureAwait(false);
            if (RegularProfileFile.TryGetIdentity(input) != chosen || RegularProfileFile.TryGetIdentity(full) != chosen)
                throw new InvalidDataException("The selected image changed while checking it.");
            return await ManagedImages.ImportAsync(input, Path.GetFileName(full), mediaType, length, sha256,
                admission, token).ConfigureAwait(false);
        }, captureAfter: false);
    }

    internal Task<ManagedMediaEntry> CopyImportToManagedImageAsync(GalleryEntry entry, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RequireManagedImagesReady();
        return RunInteractiveWithAdmissionAsync(nameof(CopyImportToManagedImageAsync), ManagedImagesTarget, async admission =>
        {
            token.ThrowIfCancellationRequested();
            if (entry.Kind != SavedMediaKind.Image || !ManualImportIdentity.TryGetBatchId(entry.Key.Thread, out Guid batchId)
                || !ManualImportIdentity.TryParseId(entry.Asset.MediaIdentifier, out Guid itemId)
                || ManualImportStore.Read().Find(batchId) is not { } batch
                || !string.Equals(batch.Directory, entry.Key.Directory, StringComparison.Ordinal)
                || batch.Find(itemId) is not { State: ManualImportItemState.Committed, Kind: SavedMediaKind.Image } item
                || item.AssetId != entry.Key.AssetId || item.AssetId != entry.Asset.AssetId)
                throw new InvalidDataException("The selected image is no longer a registered import.");

            ProfileDirectoryIdentity directory = ProfileDirectoryIdentity.Capture(batch.Directory);
            using var directoryHandle = directory.OpenMatchingDirectory(batch.Directory);
            MediaAssetSnapshot manifest = await MediaStore.ReadAssetSnapshotAsync(batch.Directory, token, directoryHandle)
                .ConfigureAwait(false);
            if (manifest.Status != MediaManifestStatus.Available || manifest.Generation is not { } generation
                || generation != entry.Manifest.Generation
                || ManualImportMediaProjection.Matching(manifest, item) is not { } asset || asset != entry.Asset)
                throw new InvalidDataException("The selected import revision changed.");
            RequireManagedImageLength(asset.Length);
            await using FileStream input = _profileLease.RunExclusive(() =>
            {
                directory.EnsureMatches(batch.Directory);
                LegacyTrashMediaAccess.RequireAvailable(ProfileDirectory, asset.Path);
                return RegularProfileFile.OpenReadRelative(directoryHandle, Path.GetFileName(asset.Path));
            });
            RegularProfileFileIdentity selected = RegularProfileFile.TryGetIdentity(input)
                ?? throw new InvalidDataException("The selected import is no longer a verifiable regular file.");
            string sha256 = await ReadManagedImageDigestAsync(input, asset.Length, token).ConfigureAwait(false);
            if (!string.Equals(sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase)
                || RegularProfileFile.TryGetIdentity(input) != selected || RegularProfileFile.TryGetIdentity(asset.Path) != selected)
                throw new InvalidDataException("The selected import no longer contains its committed bytes.");
            string mediaType = await ReadManagedImageTypeAsync(input, asset.Length, token).ConfigureAwait(false);
            if (BeforeManagedImageSourcePublishForTests is { } checkpoint)
                await checkpoint().ConfigureAwait(false);

            // The archive reference records provenance only. The new row and its bytes are owned entirely by this profile.
            string sourceReference = $"manual-import:{batchId:N}:{itemId:N}:{asset.AssetId}";
            Guid operationId = new(SHA256.HashData(Encoding.UTF8.GetBytes(sourceReference)).AsSpan(0, 16));
            return await ManagedImages.ImportAsync(input, item.Name, mediaType, asset.Length, sha256, admission, token,
                sourceReference, operationId, verifySourceBeforePublish: VerifySource).ConfigureAwait(false);

            void VerifySource()
            {
                // This runs on the profile store writer, with relocation switches excluded.
                LegacyTrashMediaAccess.RequireAvailable(ProfileDirectory, asset.Path);
                if (ManualImportStore.Read(token).Find(batchId) is not { } current
                    || current.Directory != batch.Directory || current.Find(itemId) != item)
                    throw new InvalidDataException("The selected import registration changed.");
                directory.EnsureMatches(batch.Directory);
                if (!MediaStore.IsAssetSnapshotCurrentAsync(batch.Directory, directoryHandle, generation, token)
                        .GetAwaiter().GetResult()
                    || RegularProfileFile.TryGetIdentity(input) != selected || RegularProfileFile.TryGetIdentity(asset.Path) != selected)
                    throw new InvalidDataException("The selected import revision changed.");
                directory.EnsureMatches(batch.Directory);
            }
        }, captureAfter: false);
    }

    internal Task<Stream> OpenManagedImageAsync(ManagedMediaEntry entry, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RequireManagedImagesReady();
        return Task.Run(() => ManagedImages.OpenOriginalAsync(entry.Id, entry.Revision, token), token);
    }

    internal Task<ManagedMediaEntry> MoveManagedImageToTrashAsync(ManagedMediaEntry entry, CancellationToken token) =>
        RunManagedImageCommandAsync(nameof(MoveManagedImageToTrashAsync), entry,
            admission => ManagedImages.ParkAsync(entry.Id, entry.Revision, admission, token));

    internal Task<ManagedMediaEntry> RestoreManagedImageAsync(ManagedMediaEntry entry, CancellationToken token) =>
        RunManagedImageCommandAsync(nameof(RestoreManagedImageAsync), entry,
            admission => ManagedImages.RestoreAsync(entry.Id, entry.Revision, admission, token));

    internal Task<ManagedMediaCompressionPreview> PreviewManagedImageCompressionAsync(ManagedMediaEntry entry,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RequireManagedImagesReady();
        return Task.Run(() => ManagedImages.PreviewCompressionAsync(entry.Id, entry.Revision, token), token);
    }

    internal Task<ManagedMediaChange> CompressManagedImageAsync(ManagedMediaEntry entry, CancellationToken token) =>
        RunManagedImageCommandAsync(nameof(CompressManagedImageAsync), entry,
            admission => ManagedImages.CompressAsync(entry.Id, entry.Revision, admission, token));

    internal Task<ManagedMediaChange> PurgeManagedImageAsync(ManagedMediaEntry entry, CancellationToken token) =>
        RunManagedImageCommandAsync(nameof(PurgeManagedImageAsync), entry,
            admission => ManagedImages.PurgeAsync(entry.Id, entry.Revision, admission, token));

    private Task<T> RunManagedImageCommandAsync<T>(string action, ManagedMediaEntry entry,
        Func<ProfileAdmissionToken, Task<T>> run)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RequireManagedImagesReady();
        return RunInteractiveWithAdmissionAsync(action, entry.Id.ToString("N"), run, captureAfter: false);
    }

    private void RequireManagedImagesReady()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (State != DesktopSessionState.Ready) throw new DesktopSessionBusyException(ManagedImagesTarget);
    }

    private static string LocalPath(IStorageFile file) => file.TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path)
        ? path : throw new InvalidDataException("This operation requires a local file.");

    private static void RequireManagedImageLength(long length)
    {
        if (length <= 0 || length > ManagedMediaStore.MaximumPayloadBytes)
            throw new InvalidDataException("The image exceeds the managed file size limit or is empty.");
    }

    private static async Task<string> ReadManagedImageDigestAsync(Stream input, long length, CancellationToken token)
    {
        if (input.Length != length) throw new InvalidDataException("The image changed length while opening it.");
        bool countDisk = input is FileStream;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            for (long remaining = length; remaining > 0;)
            {
                int count = (int)Math.Min(buffer.Length, remaining);
                int read = await input.ReadAtLeastAsync(buffer.AsMemory(0, count), count, throwOnEndOfStream: false, token).ConfigureAwait(false);
                if (countDisk) GalleryDiskReadStream.Count(read);
                if (read < count) throw new EndOfStreamException();
                hash.AppendData(buffer.AsSpan(0, count));
                remaining -= count;
            }
            int extra = await input.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false);
            if (countDisk) GalleryDiskReadStream.Count(extra);
            if (extra != 0)
                throw new InvalidDataException("The image grew while checking it.");
            input.Position = 0;
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static async Task<string> ReadManagedImageTypeAsync(Stream input, long length, CancellationToken token)
    {
        RequireManagedImageLength(length);
        byte[] header = new byte[(int)Math.Min(length, 12)];
        int read = await input.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, token).ConfigureAwait(false);
        if (input is FileStream) GalleryDiskReadStream.Count(read);
        if (read < header.Length) throw new EndOfStreamException();
        input.Position = 0;
        if (header.AsSpan().StartsWith(ManagedPngSignature)) return "image/png";
        if (header.AsSpan().StartsWith(ManagedJpegSignature)) return "image/jpeg";
        if (header.AsSpan().StartsWith("BM"u8)) return "image/bmp";
        if (header.AsSpan().StartsWith("GIF87a"u8) || header.AsSpan().StartsWith("GIF89a"u8)) return "image/gif";
        if (header.Length == 12 && header.AsSpan(0, 4).SequenceEqual("RIFF"u8) && header.AsSpan(8, 4).SequenceEqual("WEBP"u8))
            return "image/webp";
        throw new InvalidDataException("The selected file is not a supported image format.");
    }
}
