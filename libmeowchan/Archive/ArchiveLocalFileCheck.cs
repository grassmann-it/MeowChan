using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.FolderSources;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Archive;

internal enum ArchiveLocalFileState { Verified, Missing, Damaged, Unverifiable, InTrash, DriveUnavailable }

internal sealed record ArchiveLocalFileIssue(ResourceId Thread, string? Name, ArchiveLocalFileState State);

internal sealed record ArchiveLocalFileCheckResult(int Threads, long Verified, long Missing, long Damaged,
    long Unverifiable, long InTrash, IReadOnlyList<ArchiveLocalFileIssue> Issues)
{
    internal long UnavailableLocations { get; init; }

    internal static ArchiveLocalFileCheckResult Empty { get; } = new(0, 0, 0, 0, 0, 0, []);
}

internal static class ArchiveLocalFileCheck
{
    private static readonly StringComparer Paths = LegacyTrashReservations.Paths;

    internal static async Task<ArchiveLocalFileCheckResult> RunAsync(ArchiveReader reader, ResourceId scope,
        IReadOnlyList<ThreadWorkSnapshot> work, IProgress<int>? progress, CancellationToken token,
        Action? requireProfile = null, Func<string, string?>? readVolume = null,
        Func<string, CancellationToken, IReadOnlyList<MediaWork>>? readReceipts = null)
    {
        readVolume ??= path => DownloadVolumeIdentity.Read(path, requireExistingDirectory: true);
        requireProfile?.Invoke();
        var threads = await reader.SelectLocalFileCheckThreadsAsync(scope, token).ConfigureAwait(false);
        var workByUrl = work.ToDictionary(item => item.Url, StringComparer.Ordinal);
        Findings run = new();
        foreach (ResourceId id in threads)
        {
            token.ThrowIfCancellationRequested();
            requireProfile?.Invoke();
            ArchiveLocalFileCheckThread? thread;
            try { thread = await reader.ReadLocalFileCheckThreadAsync(id, token).ConfigureAwait(false); }
            catch (Exception error) when (IsReadFailure(error))
            {
                run.Add(id, null, ArchiveLocalFileState.Unverifiable);
                continue;
            }

            if (thread == null) continue;
            run.Threads++;
            IReadOnlyList<MediaWork> transfers;
            try
            {
                string url = thread.Summary.Url;
                transfers = readReceipts != null ? readReceipts(url, token)
                    : workByUrl.TryGetValue(url, out var snapshot) ? snapshot.Media : [];
            }
            catch (Exception error) when (IsReadFailure(error))
            {
                run.Add(id, null, ArchiveLocalFileState.Unverifiable);
                continue;
            }
            var transfersByParent = transfers
                .Where(item => item.Status == MediaWorkStatus.Succeeded && Path.IsPathFullyQualified(item.DestinationPath))
                .ToLookup(item => Path.GetDirectoryName(item.DestinationPath), Paths);
            var legacyAttachments = thread.LegacyAttachments.ToLookup(item => (item.MediaId, item.Variant));
            Findings checkedThread = new();
            foreach (string directory in thread.Directories.Distinct(Paths))
            {
                token.ThrowIfCancellationRequested();
                requireProfile?.Invoke();
                thread.Registrations.TryGetValue(directory, out var registration);
                try
                {
                    Findings files = await CheckDirectoryAsync(reader.ProfileDirectory, id, directory, registration,
                        transfersByParent[directory], thread.AttachmentRevisions, legacyAttachments, readVolume, token).ConfigureAwait(false);
                    checkedThread.Append(files);
                }
                catch (Exception error) when (IsReadFailure(error))
                {
                    checkedThread.Add(id, null, ArchiveLocalFileState.Unverifiable);
                }
            }
            // Captures, deletion and storage relocation can invalidate the scoped record while
            // files are being hashed. Preserve only a report about the same catalog revision.
            if (await reader.ReadThreadSummaryAsync(id, token).ConfigureAwait(false) == thread.Summary)
                run.Append(checkedThread);
            else run.Add(id, null, ArchiveLocalFileState.Unverifiable);

            progress?.Report(run.Threads);
        }

        requireProfile?.Invoke();
        token.ThrowIfCancellationRequested();
        return run.Result();
    }

    private static async Task<Findings> CheckDirectoryAsync(string profile, ResourceId thread, string directory,
        ArchiveExportMediaRegistration? registration, IEnumerable<MediaWork> transfers,
        IReadOnlyDictionary<AttachmentRevisionReference, string?> revisions,
        ILookup<(string?, string), CapturedAttachment> legacyAttachments, Func<string, string?> readVolume,
        CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(directory) || VirtualMediaManifests.OwnsDirectory(directory))
            throw new InvalidDataException("A local registered media directory is required.");

        string[] recordedVolumes = transfers.Where(item => !string.IsNullOrEmpty(item.TargetVolume))
            .Select(item => item.TargetVolume!).Distinct(StringComparer.Ordinal).ToArray();
        FileAttributes attributes;
        try { attributes = File.GetAttributes(directory); }
        catch (Exception error) when (recordedVolumes.Length > 0
            && error is FileNotFoundException or DirectoryNotFoundException)
        {
            string? parent = DownloadVolumeIdentity.FindExistingDirectory(directory);
            string? parentVolume = parent == null ? null : readVolume(parent);
            if (parentVolume == null || !recordedVolumes.Contains(parentVolume, StringComparer.Ordinal))
                return UnavailableLocation(thread);
            throw;
        }

        if (FolderSourceEntries.NeedsRecall(attributes))
            throw new InvalidDataException("A local registered media directory is required.");

        var (physical, identity) = ProfileDirectoryIdentity.ResolvePhysicalDirectory(directory);
        string? volume = readVolume(physical);
        if (volume != null && recordedVolumes.Length > 0 && !recordedVolumes.Contains(volume, StringComparer.Ordinal))
            return UnavailableLocation(thread);

        if (volume == null || registration != null && identity.RelocationToken != registration.DirectoryIdentity)
            throw new IOException("The recorded media location could not be established.");

        // Keep all names relative to the physically attested directory through the read.
        // Rechecking the original spelling also catches a changed mount or directory alias.
        using var root = identity.OpenMatchingDirectory(physical);
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenInDirectoryAsync(directory, root, token, allowRecall: false, throttle: true).ConfigureAwait(false);
        if (manifest.Status != MediaManifestStatus.Available || manifest.Generation is not { } generation)
            throw new InvalidDataException("There is no readable media manifest for this registered directory.");

        var bindings = manifest.AttachmentBindings.Values.ToLookup(binding => binding.AssetId, StringComparer.Ordinal);
        var receipts = transfers.Where(item => item.CommittedAssetId != null
            && item.AttachmentReferences.All(reference => reference.Resource == thread))
            .ToLookup(item => item.CommittedAssetId!, StringComparer.Ordinal);
        HashSet<string> resolvedReceipts = new(StringComparer.Ordinal);
        bool hasRegisteredManifest = registration != null && registration.ManifestGeneration == generation;
        Findings result = new();
        var files = new Dictionary<string, (MediaAssetReference Asset, bool CanReportDefect)>(Paths);
        var conflicts = new HashSet<string>(Paths);
        bool uncertainOwnership = false;
        for (int offset = 0; offset < manifest.Count; offset += 500)
            foreach (MediaAssetReference asset in manifest.GetPage(offset, 500))
            {
                token.ThrowIfCancellationRequested();
                var matches = bindings[asset.AssetId];
                bool recordedBinding = false, archivedChecksum = false, belongsElsewhere = false;
                foreach (var binding in matches)
                {
                    if (binding.Reference.Resource != thread) { belongsElsewhere = true; continue; }
                    if (!revisions.TryGetValue(binding.Reference, out string? sha256)) continue;
                    recordedBinding = true;
                    archivedChecksum |= sha256 != null && string.Equals(sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase);
                }
                var assetReceipts = receipts[asset.AssetId];
                string[] assetVolumes = assetReceipts.Where(item => item.MediaIdentifier == asset.MediaIdentifier
                    && item.Variant == asset.Variant && Path.GetFileName(item.DestinationPath) == asset.RequestedFileName
                    && (recordedBinding || (matches.Any()
                        ? matches.Any(binding => item.AttachmentReferences.Contains(binding.Reference))
                        : item.AttachmentReferences.Count == 0)))
                    .Select(item => item.TargetVolume ?? string.Empty).Distinct(StringComparer.Ordinal).ToArray();
                if (assetVolumes.Any(value => value.Length > 0 && value != volume)) continue;

                bool registeredLegacy = hasRegisteredManifest && !matches.Any()
                    && legacyAttachments[(asset.MediaIdentifier, asset.Variant)]
                        .Any(attachment => attachment.Url == asset.SourceUrl && MediaAttachmentResolver.LegacyMatches(attachment, asset));
                bool owned = assetVolumes.Length > 0 || registeredLegacy || recordedBinding && (registration != null || archivedChecksum);
                if (!owned)
                {
                    if (!assetReceipts.Any() && (!belongsElsewhere || matches.Any(binding => binding.Reference.Resource == thread)))
                        uncertainOwnership = true;
                    continue;
                }

                if (assetVolumes.Length > 0) resolvedReceipts.Add(asset.AssetId);
                // A drive authenticated for a different asset cannot authorize this file's negative verdict.
                bool canReportDefect = registration != null || assetVolumes.Contains(volume, StringComparer.Ordinal);
                string name = Path.GetFileName(asset.Path);
                if (!files.TryAdd(name, (asset, canReportDefect)))
                {
                    var existing = files[name];
                    if (existing.Asset.Length != asset.Length
                        || !string.Equals(existing.Asset.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                        conflicts.Add(name);
                    else if (canReportDefect && !existing.CanReportDefect) files[name] = (asset, true);
                }
            }

        // A successful transfer is evidence of a recorded original even after a valid manifest
        // loses its binding. Its requested name is known, but its actual published path is not.
        foreach (var receipt in receipts)
        {
            token.ThrowIfCancellationRequested();
            if (resolvedReceipts.Contains(receipt.Key)) continue;
            string[] requestedNames = receipt.Select(item => Path.GetFileName(item.DestinationPath)).Distinct(Paths).ToArray();
            result.Add(thread, requestedNames.Length == 1 ? requestedNames[0] : null, ArchiveLocalFileState.Unverifiable);
        }

        // A manifest asset without a thread claim is not read. Avoid disclosing even its name.
        if (uncertainOwnership) result.Add(thread, null, ArchiveLocalFileState.Unverifiable);
        foreach (var (name, candidate) in files)
        {
            token.ThrowIfCancellationRequested();
            var state = conflicts.Contains(name) ? ArchiveLocalFileState.Unverifiable
                : await CheckFileAsync(profile, physical, candidate.Asset, root, candidate.CanReportDefect, token).ConfigureAwait(false);
            result.Add(thread, name, state);
        }

        token.ThrowIfCancellationRequested();
        if (ProfileDirectoryIdentity.ResolvePhysicalDirectory(directory).Identity.RelocationToken != identity.RelocationToken
            || readVolume(physical) != volume
            || !await MediaStore.IsAssetSnapshotCurrentAsync(directory, root, generation, token, allowRecall: false, throttle: true).ConfigureAwait(false))
            throw new IOException("The media location changed during the check.");
        return result;
    }

    private static Findings UnavailableLocation(ResourceId thread)
    {
        Findings result = new();
        result.Add(thread, null, ArchiveLocalFileState.DriveUnavailable);
        return result;
    }

    private static async Task<ArchiveLocalFileState> CheckFileAsync(string profile, string physical, MediaAssetReference asset,
        SafeFileHandle root, bool canReportDefect, CancellationToken token)
    {
        try
        {
            if (LegacyTrashStore.IsOriginalReserved(profile, asset.Path)) return ArchiveLocalFileState.InTrash;

            string name = Path.GetFileName(asset.Path);
            string physicalPath = Path.Combine(physical, name);
            ArchiveLocalFileState state;
            try
            {
                // In particular, reading a Windows cloud placeholder must not fetch its contents.
                var attributes = File.GetAttributes(physicalPath);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0
                    || FolderSourceEntries.NeedsRecall(attributes))
                    return ArchiveLocalFileState.Unverifiable;

                await using FileStream file = RegularProfileFile.OpenReadRelative(root, name, allowRecall: false);
                if (RegularProfileFile.TryGetIdentity(file) is not { } before) return ArchiveLocalFileState.Unverifiable;
                bool matches = before.Size == asset.Length
                    && string.Equals(Convert.ToHexString(await HashLocalFileAsync(file, token).ConfigureAwait(false)),
                        asset.Sha256, StringComparison.OrdinalIgnoreCase);
                if (RegularProfileFile.TryGetIdentity(file) != before || RegularProfileFile.TryGetIdentity(physicalPath) != before)
                    return ArchiveLocalFileState.Unverifiable;

                state = matches ? ArchiveLocalFileState.Verified
                    : canReportDefect ? ArchiveLocalFileState.Damaged : ArchiveLocalFileState.Unverifiable;
            }
            catch (FileNotFoundException)
            {
                // Confirm absence through the directory handle, even if an absolute lookup failed.
                if (!canReportDefect) return ArchiveLocalFileState.Unverifiable;
                try
                {
                    using FileStream appeared = RegularProfileFile.OpenReadRelative(root, name, allowRecall: false);
                    return ArchiveLocalFileState.Unverifiable;
                }
                catch (FileNotFoundException) { state = ArchiveLocalFileState.Missing; }
            }

            token.ThrowIfCancellationRequested();
            return LegacyTrashStore.IsOriginalReserved(profile, asset.Path) ? ArchiveLocalFileState.InTrash : state;
        }
        catch (Exception error) when (IsReadFailure(error)) { return ArchiveLocalFileState.Unverifiable; }
    }

    private static async Task<byte[]> HashLocalFileAsync(FileStream file, CancellationToken token)
    {
        const int bufferSize = 64 * 1024;
        SourceCounters counters = TransferMeter.For(TransferMeter.LocalKey);
        BandwidthLimiter? readLimit = IntegrityReadMeter.ReadLimit;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        long total = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = await file.ReadAsync(buffer.AsMemory(0, bufferSize), token).ConfigureAwait(false);
                if (read == 0) break;
                Interlocked.Add(ref counters.DiskRead, read);
                total += read;
                if (readLimit != null) await readLimit.ThrottleAsync(read, token).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
            }
            token.ThrowIfCancellationRequested();
            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            PageCacheAdvice.ReleaseRead(file);
            IntegrityReadMeter.Add(total);
        }
    }

    internal static bool IsReadFailure(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or SqliteException or JsonException or ArgumentException or NotSupportedException;

    private sealed class Findings
    {
        internal int Threads;
        private long _verified, _missing, _damaged, _unverifiable, _inTrash, _unavailableLocations;
        private readonly List<ArchiveLocalFileIssue> _issues = new();

        internal void Add(ResourceId thread, string? name, ArchiveLocalFileState state)
        {
            switch (state)
            {
                case ArchiveLocalFileState.Verified: _verified++; return;
                case ArchiveLocalFileState.Missing: _missing++; break;
                case ArchiveLocalFileState.Damaged: _damaged++; break;
                case ArchiveLocalFileState.Unverifiable: _unverifiable++; break;
                case ArchiveLocalFileState.InTrash: _inTrash++; break;
                case ArchiveLocalFileState.DriveUnavailable: _unavailableLocations++; break;
            }
            _issues.Add(new(thread, name, state));
        }

        internal void Append(Findings other)
        {
            _verified += other._verified;
            _missing += other._missing;
            _damaged += other._damaged;
            _unverifiable += other._unverifiable;
            _inTrash += other._inTrash;
            _unavailableLocations += other._unavailableLocations;
            _issues.AddRange(other._issues);
        }

        internal ArchiveLocalFileCheckResult Result() =>
            new(Threads, _verified, _missing, _damaged, _unverifiable, _inTrash, _issues.AsReadOnly())
            { UnavailableLocations = _unavailableLocations };
    }
}
