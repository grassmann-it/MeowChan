using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;

namespace MeowChan.Storage;

public sealed partial class MediaStore
{
    private static readonly JsonSerializerOptions ManifestReadOptions = new() { AllowDuplicateProperties = false };
    // Representation inventories require explicit nullable fields in their existing wire contract.
    private static readonly JsonSerializerOptions RepresentationJsonOptions = new();
    private static readonly JsonSerializerOptions CompactManifestOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private const int MaximumCachedWriterManifests = 256;
    internal const int WriterManifestCacheDefaultMiB = 8;
    internal const int WriterManifestCacheMinMiB = 0;
    internal const int WriterManifestCacheMaxMiB = MaximumManifestBytes / (1024 * 1024);
    private long _writerManifestBudget = WriterManifestCacheDefaultMiB * 1024L * 1024;
    private int _verificationHistoryLimit = VerifiedManifestStamp.HistoryDefault;

    internal void SetVerificationHistoryLimit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, VerifiedManifestStamp.HistoryMinimum);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, VerifiedManifestStamp.HistoryMaximum);
        Volatile.Write(ref _verificationHistoryLimit, limit);
    }
    private readonly OrderedDictionary<string, ManifestRead> _writerManifests = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly object _writerManifestSync = new();
    private long _cachedManifestBytes;
    private readonly ConditionalWeakTable<IThread, Dictionary<string, VerifiedManifestStamp>> _verifiedManifests = new();

    // Receipts outlive eviction of the parsed writer manifest. Keep their generations scoped to the live watch.
    private VerifiedManifestStamp? GetVerifiedManifest(DownloadItem item, string directory, RegularProfileFileIdentity? identity)
    {
        if (item.WorkResourceUrl == null || identity is not { } current || current.Inode == 0 && current.InodeHigh == 0) return null;
        var manifests = _verifiedManifests.GetValue(item.Thread, static _ => new(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));
        lock (manifests)
        {
            if (!manifests.TryGetValue(directory, out VerifiedManifestStamp? stamp) || !stamp.IsCurrent(current))
                manifests[directory] = stamp = new VerifiedManifestStamp(current);
            return stamp;
        }
    }

    /// <summary>The live publication record of a watch's media directory, if this writer still follows it.</summary>
    internal VerifiedManifestStamp? FindVerifiedManifest(DownloadItem item)
    {
        if (item.WorkResourceUrl == null || !_verifiedManifests.TryGetValue(item.Thread, out var manifests)) return null;
        string directory = Path.GetDirectoryName(Path.GetFullPath(item.DestinationPath))!; // as keyed by the commit path
        lock (manifests) return manifests.GetValueOrDefault(directory);
    }

    // The directory lease covers these reads and later edits. A caller detaches the
    // object before mutation and returns it to the cache only after a successful save.
    private async Task<ManifestRead> ReadCachedWriterManifestAsync(string directory, CancellationToken token, bool durable,
        RestoreManifestPreflight? preflight = null)
    {
        token.ThrowIfCancellationRequested();
        if (FindCurrentWriterManifest(directory, durable) is { } cached) return cached;

        ManifestRead read = CheckPreparedManifest(directory, ManifestFileName, preflight?.Current, preflight != null, durable)
            ?? await ReadManifestAsync(directory, ManifestFileName, token,
                readHandleIdentity: _readWriterManifestHandleIdentity, durable: durable).ConfigureAwait(false);
        if (!read.Corrupt) RememberWriterManifest(directory, read);
        return read;
    }

    private ManifestRead? FindCurrentWriterManifest(string directory, bool durable)
    {
        string path = Path.Combine(directory, ManifestFileName);
        RegularProfileFileIdentity? identity = RegularProfileFile.TryGetIdentity(path);
        ManifestRead? cached = FindWriterManifest(directory, identity);
        if (cached != null && (!durable || (cached.ReceiptIdentity is { } expected
                ? MediaReceiptFile.Read(path) == expected
                // A Unix file that yields no receipt version now (macOS, network, FUSE, an open writer, a change
                // within the timestamp granularity) gains no proof from a reread either; the cache identity stays the
                // guard, as before. Only a version that could now be captured is worth the reread.
                : !OperatingSystem.IsWindows() && MediaReceiptFile.Read(path) == null)))
            return cached;
        return null;
    }

    private sealed class RetryRestoreManifestException : Exception { }
    private sealed record PreparedManifest(ManifestRead Read, RegularProfileFileIdentity? Before);
    private sealed record RestoreManifestPreflight(PreparedManifest? Current, PreparedManifest? Legacy);

    private async Task<RestoreManifestPreflight> ReadRestoreManifestPreflightAsync(string directory, DownloadItem item,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireTargetVolume(directory, item);
        bool durable = item.WorkResourceUrl != null;
        // A cache hit is only a hint here. The mutable writer cache is consulted again under the lease.
        if (FindCurrentWriterManifest(directory, durable) != null) return new(null, null);
        PreparedManifest current = await ReadAsync(ManifestFileName, durable, _readWriterManifestHandleIdentity).ConfigureAwait(false);
        PreparedManifest? legacy = current.Read.Missing && HasRegularLegacyManifest(directory)
            ? await ReadAsync(LegacyManifestFileName, false, null).ConfigureAwait(false) : null;
        return new(current, legacy);

        async Task<PreparedManifest> ReadAsync(string name, bool captureReceipt,
            Func<FileStream, RegularProfileFileIdentity?>? readHandleIdentity)
        {
            var before = RegularProfileFile.TryGetIdentity(Path.Combine(directory, name));
            var read = await ReadManifestAsync(directory, name, token, readHandleIdentity: readHandleIdentity,
                durable: captureReceipt, throttle: true).ConfigureAwait(false);
            return new(read, before);
        }
    }

    // Called with the corresponding writer lease held, after recovery of a possibly claimed current name.
    private static ManifestRead? CheckPreparedManifest(string directory, string name, PreparedManifest? prepared, bool required,
        bool durable = false)
    {
        if (!required) return null;
        if (prepared == null) throw new RetryRestoreManifestException();
        string path = Path.Combine(directory, name);
        var current = RegularProfileFile.TryGetIdentity(path);
        if (prepared.Read.Missing)
        {
            try { _ = File.GetAttributes(path); }
            catch (FileNotFoundException) { return prepared.Read; }
            throw new RetryRestoreManifestException();
        }
        if (prepared.Read.Identity is { } expected && (expected.Inode != 0 || expected.InodeHigh != 0) && current == expected)
        {
            if (prepared.Read.ReceiptIdentity is { } receipt && MediaReceiptFile.Read(path) != receipt)
                throw new RetryRestoreManifestException();
            if (durable && OperatingSystem.IsWindows() && prepared.Read.ReceiptIdentity == null)
                return null; // A durable Windows read without USN proof must still run under the lease.
            return prepared.Read;
        }

        // Filesystems without a dependable identity cannot reuse an unlocked parse. Preserve the
        // locked read in this exceptional case, but never wait for the background limiter there.
        if (current == prepared.Before && (prepared.Read.Identity == null
            || current is not { } named || named.Inode == 0 && named.InodeHigh == 0))
            return null;
        throw new RetryRestoreManifestException();
    }

    private ManifestRead? FindWriterManifest(string directory, RegularProfileFileIdentity? identity)
    {
        lock (_writerManifestSync)
        {
            if (!_writerManifests.TryGetValue(directory, out ManifestRead? cached)) return null;
            RemoveWriterManifest(directory);
            if (identity is not { } current || cached.Identity != current) return null;
            _writerManifests.Add(directory, cached);
            _cachedManifestBytes += current.Size;
            return cached;
        }
    }

    private void DetachWriterManifest(string directory)
    {
        lock (_writerManifestSync) RemoveWriterManifest(directory);
    }

    private void RemoveWriterManifest(string directory)
    {
        if (_writerManifests.Remove(directory, out ManifestRead? previous))
            _cachedManifestBytes -= previous.Identity!.Value.Size;
    }

    internal void SetWriterManifestCacheMiB(int mebibytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(mebibytes, WriterManifestCacheMinMiB);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(mebibytes, WriterManifestCacheMaxMiB);
        lock (_writerManifestSync)
        {
            _writerManifestBudget = mebibytes * 1024L * 1024;
            while (_cachedManifestBytes > _writerManifestBudget)
                RemoveWriterManifest(_writerManifests.GetAt(0).Key);
        }
    }

    internal void ReleaseWriterManifests()
    {
        lock (_writerManifestSync)
        {
            _writerManifests.Clear();
            _writerManifests.TrimExcess();
            _cachedManifestBytes = 0;
        }
        PruneExpiredVerifiedFiles();
    }

    private void RememberWriterManifest(string directory, ManifestRead read)
    {
        if (read.Identity is not { } identity || identity.Size > MaximumManifestBytes
            || identity.Inode == 0 && identity.InodeHigh == 0) return;
        lock (_writerManifestSync)
        {
            RemoveWriterManifest(directory);
            if (_writerManifestBudget == 0 || identity.Size > _writerManifestBudget) return;
            while (_writerManifests.Count >= MaximumCachedWriterManifests || _cachedManifestBytes + identity.Size > _writerManifestBudget)
                RemoveWriterManifest(_writerManifests.GetAt(0).Key);
            _writerManifests.Add(directory, read);
            _cachedManifestBytes += identity.Size;
        }
    }

    // Called only while the new directory lease is held. The legacy lease spans the entire
    // adoption, including a failed publish, so an old owner cannot change the source mid-copy.
    private async Task<ManifestRead> ReadWriterManifestAsync(string directory, CancellationToken cancellationToken,
        LocalImportTargetVolume? localImportTarget = null, DownloadItem? item = null, SafeFileHandle? localTargetRoot = null,
        RestoreManifestPreflight? preflight = null)
    {
        RequireTargetVolume(directory, item, localImportTarget);
        RecoverClaimedManifest(directory);
        ManifestRead current = localTargetRoot == null
            ? await ReadCachedWriterManifestAsync(directory, cancellationToken, item?.WorkResourceUrl != null, preflight).ConfigureAwait(false)
            : await ReadLocalWriterManifestAsync(directory, localTargetRoot, cancellationToken).ConfigureAwait(false);
        if (current.Corrupt && (current.SourceVersion >= 3 || current.HasRepresentationFields || current.HasStructuredCorruption))
            throw new InvalidDataException("The media manifest has invalid attachment evidence and cannot be replaced.");
        if (!current.Missing) return current;
        if (!TryGetLegacyManifestAttributes(directory, out FileAttributes legacyAttributes)) return current;
        if (localTargetRoot != null) throw new LocalOriginalUnavailableException(targetChanged: true);
        if ((legacyAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("The legacy media manifest path is not a regular file.");

        using FileStream legacyLease = await AcquireDirectoryLeaseAsync(directory,
            LegacyDirectoryLeaseFileName, cancellationToken, item, localImportTarget).ConfigureAwait(false);
        // Recheck after acquiring the old lease; only a valid old manifest may be adopted.
        ManifestRead legacy = CheckPreparedManifest(directory, LegacyManifestFileName, preflight?.Legacy, preflight != null)
            ?? await ReadManifestAsync(directory, LegacyManifestFileName, cancellationToken).ConfigureAwait(false);
        if (legacy.Missing) return current;
        if (legacy.Corrupt)
            throw new InvalidDataException("The legacy media manifest is invalid and cannot be migrated.");
        foreach (KeyValuePair<string, MediaManifestEntry> entry in legacy.Manifest.Entries)
        {
            if (!IsValidAssetEntry(directory, entry.Key, entry.Value))
                throw new InvalidDataException("The legacy media manifest contains an invalid media entry.");
        }
        foreach (KeyValuePair<string, MediaManifestAsset> asset in legacy.Manifest.Assets)
        {
            if (asset.Value == null || !IsValidAssetEntry(directory, asset.Value.RequestedFileName, asset.Value.Entry)
                || asset.Key != GetAssetId(asset.Value.RequestedFileName, asset.Value.Entry))
                throw new InvalidDataException("The legacy media manifest contains an invalid asset inventory.");
        }
        try
        {
            await SaveManifestAsync(directory, legacy with { Missing = true }, CancellationToken.None, localImportTarget, item).ConfigureAwait(false);
        }
        catch (ManifestChangedException) { /* Another publisher supplied the current name during adoption. */ }
        ManifestRead adopted = await ReadCachedWriterManifestAsync(directory, cancellationToken, item?.WorkResourceUrl != null).ConfigureAwait(false);
        if (adopted.Missing || adopted.Corrupt) throw new InvalidDataException("The migrated media manifest changed.");
        return adopted;
    }

    private static bool HasRegularLegacyManifest(string directory) =>
        TryGetLegacyManifestAttributes(directory, out FileAttributes attributes)
        && (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private static bool TryGetLegacyManifestAttributes(string directory, out FileAttributes attributes)
    {
        try { attributes = File.GetAttributes(Path.Combine(directory, LegacyManifestFileName)); return true; }
        catch (FileNotFoundException) { attributes = default; return false; }
        catch (DirectoryNotFoundException) { attributes = default; return false; }
    }

    private static async Task<ManifestRead> ReadManifestAsync(string directory, string fileName,
        CancellationToken cancellationToken, SafeFileHandle? root = null, bool allowRecall = true,
        Func<FileStream, RegularProfileFileIdentity?>? readHandleIdentity = null, bool durable = false, bool storageCheck = false,
        bool throttle = false, Func<Func<FileStream>, FileStream>? guardedOpen = null,
        Func<int, CancellationToken, Task>? chargeRead = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.Combine(directory, fileName);
        ManifestWire? wire;
        string? generation;
        RegularProfileFileIdentity? identity;
        RegularProfileFileIdentity? receipt;
        bool indented;
        try
        {
#pragma warning disable CA2000 // Either open path puts the same stream under this using declaration.
            using FileStream stream = guardedOpen == null
                ? OpenManifestRead(path, root, allowRecall) : guardedOpen(() => OpenManifestRead(path, root, allowRecall));
#pragma warning restore CA2000
            readHandleIdentity ??= RegularProfileFile.TryGetIdentity;
            RegularProfileFileIdentity? opened = readHandleIdentity(stream);
            RegularProfileFileIdentity? proof = durable && opened != null ? MediaReceiptFile.Capture(stream) : null;
            long expectedLength = stream.Length;
            if (expectedLength > MaximumManifestBytes)
                throw new InvalidDataException("The media manifest exceeds the supported size limit.");

            // Storage checks bind this parsed metadata to its unchanged handle identity.
            // Only a writer needs the content generation for manifest publication.
            using IncrementalHash? hash = storageCheck ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var limit = storageCheck || throttle ? IntegrityReadMeter.ReadLimit : null;
            using ManifestReadStream reader = new(stream, hash, expectedLength, limit, cancellationToken, chargeRead);
            JsonException? jsonError = null;
            wire = null;
            try
            {
                wire = await JsonSerializer.DeserializeAsync<ManifestWire>(reader, ManifestReadOptions, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException error)
            {
                jsonError = error;
            }

            await reader.DrainAndVerifyLengthAsync(cancellationToken).ConfigureAwait(false);
            generation = hash == null ? null : Convert.ToHexStringLower(hash.GetHashAndReset());
            indented = reader.HasNewLine;
            identity = opened is { } before && before.Size == expectedLength
                && readHandleIdentity(stream) == before && RegularProfileFile.TryGetIdentity(path) == before
                ? before : null;
            receipt = identity != null && MediaReceiptFile.StillNames(path, stream, proof) ? proof : null;
            PerformanceDiagnostics.Record("media.manifest.parse", value: expectedLength);

            if (jsonError != null)
            {
                // Recover only the schema and corruption boundary on invalid input.
                // Storage checks only consume intact manifests. No second diagnostic pass over damaged bytes is needed.
                ManifestRead unreadable = storageCheck ? NewManifestRead(corrupt: true)
                    : await ClassifyUnreadableManifestAsync(stream, expectedLength, limit, cancellationToken, chargeRead).ConfigureAwait(false);
                return unreadable with { Generation = generation, Identity = identity };
            }
        }
        catch (FileNotFoundException) { return NewManifestRead(corrupt: false, missing: true); }
        catch (DirectoryNotFoundException) { return NewManifestRead(corrupt: false, missing: true); }

        if (wire == null) return NewManifestRead(corrupt: true) with { Generation = generation, Identity = identity };
        int version = wire.Version;
        RequireSupportedManifestVersion(version);
        ManifestRead Corrupt() => NewManifestRead(corrupt: true) with
        {
            Generation = generation, Identity = identity,
            SourceVersion = version,
            HasRepresentationFields = wire.HasRepresentationFields
        };
        if (version < 1 || wire.Entries == null || wire.Assets == null || version >= 3 && wire.AttachmentBindings == null)
            return Corrupt();

        MediaManifest manifest = new()
        {
            Version = version,
            Entries = wire.Entries,
            Assets = wire.Assets,
            AttachmentBindings = wire.AttachmentBindings ?? new(StringComparer.Ordinal)
        };
        // Never let the v1/2 legacy projection erase passive evidence under an old schema.
        if (version < ManifestVersion && manifest.AttachmentBindings.Values.Any(binding =>
            binding != null && (binding.Acceptance?.Kind == MediaAcceptanceKind.PassiveImport || binding.PassiveImport != null)))
            return Corrupt();

        try
        {
            MediaRepresentationWire.Read(wire.OriginalEvidence, wire.DerivedRepresentations, wire.Supersedes,
                version == RepresentationManifestVersion, cancellationToken,
                out MediaOriginalEvidence[]? evidence, out MediaDerivedRepresentation[]? derived, out MediaSupersession[]? supersedes);
            manifest.OriginalEvidence = evidence;
            manifest.DerivedRepresentations = derived;
            manifest.Supersedes = supersedes;
            if (version < 3) manifest.AttachmentBindings.Clear();
            if (version == RepresentationManifestVersion)
            {
                // Check the entire original inventory before legacy projection could replace a malformed entry.
                foreach (var pair in manifest.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsValidAssetEntry(directory, pair.Key, pair.Value)) throw InvalidRepresentations();
                }
                foreach (var pair in manifest.Assets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    MediaManifestAsset? asset = pair.Value;
                    if (asset == null || !IsValidAssetEntry(directory, asset.RequestedFileName, asset.Entry)
                        || pair.Key != GetAssetId(asset.RequestedFileName, asset.Entry)) throw InvalidRepresentations();
                }
            }

            // Version 1 names only its current assets. Never infer ownership of other files.
            if (version == 1) manifest.Assets.Clear();
            foreach (var pair in manifest.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pair.Value != null) AddAsset(manifest, pair.Key, pair.Value);
            }
            ValidateManifestBindings(manifest);
            ValidateManifestSupersession(manifest);
            ValidateManifestRepresentations(manifest, cancellationToken);
        }
        catch (Exception failure) when (failure is InvalidDataException or ArgumentException)
        {
            return Corrupt();
        }

        // The released indented writer emitted raw line breaks. The compact writer escapes all string newlines.
        return new ManifestRead(manifest, false, false, generation, version)
            { Identity = identity, ReceiptIdentity = receipt, Indented = indented };
    }

    private static async Task<ManifestRead> ClassifyUnreadableManifestAsync(FileStream stream, long length,
        BandwidthLimiter? limit, CancellationToken token, Func<int, CancellationToken, Task>? chargeRead)
    {
        stream.Position = 0;
        try
        {
            using ManifestReadStream reader = new(stream, null, length, limit, token, chargeRead);
            using JsonDocument document = await JsonDocument.ParseAsync(reader, cancellationToken: token).ConfigureAwait(false);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return NewManifestRead(corrupt: true);
            int? version = null;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!property.NameEquals("Version") || property.Value.ValueKind != JsonValueKind.Number
                    || !property.Value.TryGetInt32(out int declared)) continue;
                RequireSupportedManifestVersion(declared);
                version = Math.Max(version ?? declared, declared);
            }
            return NewManifestRead(corrupt: true) with
            {
                SourceVersion = version,
                HasRepresentationFields = root.TryGetProperty("OriginalEvidence", out _) || root.TryGetProperty("DerivedRepresentations", out _)
            };
        }
        catch (JsonException)
        {
            stream.Position = 0;
            using ManifestReadStream reader = new(stream, null, length, limit, token, chargeRead);
            byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length);
            await reader.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            await reader.DrainAndVerifyLengthAsync(token).ConfigureAwait(false);
            // Syntactically damaged evidence must never be treated as replaceable legacy garbage.
            return NewManifestRead(corrupt: true) with
            {
                HasStructuredCorruption = MediaRepresentationWire.HasReadableProperty(RegularProfileFile.Utf8JsonMemory(bytes).Span, token)
            };
        }
    }

    // Streams a manifest file directly into System.Text.Json in small SOH chunks so large manifests
    // (85 KiB – 32 MiB) never allocate temporary LOH byte arrays while still computing the exact SHA-256
    // generation, newline indentation flag and length-stability checks in one pass.
    private sealed class ManifestReadStream(FileStream source, IncrementalHash? hash, long expectedLength,
        BandwidthLimiter? limit, CancellationToken token, Func<int, CancellationToken, Task>? chargeRead) : Stream
    {
        private readonly SourceCounters _counters = TransferMeter.For(TransferMeter.LocalKey);
        private long _read;
        internal bool HasNewLine { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            if ((limit != null || chargeRead != null) && buffer.Length > MediaBufferSize) buffer = buffer[..MediaBufferSize];
            int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0) Interlocked.Add(ref _counters.DiskRead, read);
            IntegrityReadMeter.Add(read, chargeRead == null ? MediaReadLane.Catalog : MediaReadLane.FolderAndPhotoHash);
            if (read > 0 && chargeRead != null) await chargeRead(read, cancellationToken).ConfigureAwait(false);
            else if (limit != null) await limit.ThrottleAsync(read, cancellationToken).ConfigureAwait(false);
            Observe(buffer.Span[..read]);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0) return 0;
            if ((limit != null || chargeRead != null) && buffer.Length > MediaBufferSize) buffer = buffer[..MediaBufferSize];
            int read = source.Read(buffer);
            if (read > 0) Interlocked.Add(ref _counters.DiskRead, read);
            IntegrityReadMeter.Add(read, chargeRead == null ? MediaReadLane.Catalog : MediaReadLane.FolderAndPhotoHash);
            if (read > 0 && chargeRead != null) chargeRead(read, token).GetAwaiter().GetResult();
            else if (limit != null) limit.ThrottleAsync(read, token).GetAwaiter().GetResult();
            Observe(buffer[..read]);
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        private void Observe(ReadOnlySpan<byte> slice)
        {
            if (slice.IsEmpty) return;
            if (slice.Length > MaximumManifestBytes - _read)
                throw new InvalidDataException("The media manifest exceeds the supported size limit.");
            _read += slice.Length;
            hash?.AppendData(slice);
            if (!HasNewLine && slice.Contains((byte)'\n')) HasNewLine = true;
        }

        internal async Task DrainAndVerifyLengthAsync(CancellationToken cancellationToken)
        {
            int chunkSize = _read >= expectedLength ? 4096 : MediaBufferSize;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
            try
            {
                while (await ReadAsync(buffer.AsMemory(0, chunkSize), cancellationToken).ConfigureAwait(false) != 0) { }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }

            if (_read != expectedLength || source.Length != expectedLength)
                throw new InvalidDataException("The media manifest changed length while it was being read.");
            cancellationToken.ThrowIfCancellationRequested();
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static void RequireSupportedManifestVersion(int version)
    {
        if (version > RepresentationManifestVersion)
            throw new InvalidDataException("This media manifest was written with an unsupported schema version.");
    }

    private static ManifestRead NewManifestRead(bool corrupt, bool missing = false) =>
        new(new MediaManifest(), corrupt, missing, null, null);

    private static FileStream OpenManifestRead(string path, SafeFileHandle? root, bool allowRecall)
    {
        try { return Open(path); }
        catch (FileNotFoundException) when (Path.GetFileName(path) == ManifestFileName)
        {
            try { return Open(Path.Combine(Path.GetDirectoryName(path)!, ClaimedManifest)); }
            catch (FileNotFoundException) { return Open(path); } // Publication completed between the probes.
        }

        FileStream Open(string name) => root == null
            ? new FileStream(name, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan)
            : RegularProfileFile.OpenReadRelative(root, Path.GetFileName(name), allowRecall);
    }

    private static async Task<byte[]> ReadManifestBytesAsync(string path, CancellationToken cancellationToken, SafeFileHandle? root = null,
        bool allowRecall = true)
    {
        // Readers need no writer lease and may retain the old complete file across atomic replacement.
        await using FileStream stream = OpenManifestRead(path, root, allowRecall);
        return await ReadManifestBytesAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadManifestBytesAsync(FileStream stream, CancellationToken cancellationToken)
    {
        long length = stream.Length;
        if (length > MaximumManifestBytes)
            throw new InvalidDataException("The media manifest exceeds the supported size limit.");
        byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length);
        long start = stream.Position;
        try { await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false); }
        finally
        {
            long read = stream.Position - start;
            if (read > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
        }
        if (stream.Length != length)
            throw new InvalidDataException("The media manifest changed length while it was being read.");
        cancellationToken.ThrowIfCancellationRequested();
        return bytes;
    }

    private static async Task<string> ReadManifestGenerationAsync(string path, CancellationToken token,
        SafeFileHandle? root = null, bool allowRecall = true, bool throttle = false)
    {
        await using FileStream stream = OpenManifestRead(path, root, allowRecall);
        return await HashManifestAsync(stream, token, throttle: throttle).ConfigureAwait(false);
    }

    internal static async Task<string> HashManifestAsync(Stream stream, CancellationToken token, ArrayPool<byte>? pool = null, bool throttle = false)
    {
        token.ThrowIfCancellationRequested();
        long length = stream.Length;
        if (length > MaximumManifestBytes)
            throw new InvalidDataException("The media manifest exceeds the supported size limit.");
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        SourceCounters? counters = stream is FileStream ? TransferMeter.For(TransferMeter.LocalKey) : null;
        BandwidthLimiter? limit = throttle && counters != null ? IntegrityReadMeter.ReadLimit : null;
        int chunkSize = (int)Math.Min(length, MediaBufferSize);
        pool ??= ArrayPool<byte>.Shared;
        byte[]? buffer = chunkSize == 0 ? null : pool.Rent(chunkSize);
        try
        {
            long remaining = length;
            while (remaining > 0)
            {
                int count = (int)Math.Min(remaining, chunkSize);
                int read = await stream.ReadAsync(buffer!.AsMemory(0, count), token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                if (counters != null)
                {
                    Interlocked.Add(ref counters.DiskRead, read);
                    IntegrityReadMeter.Add(read, MediaReadLane.Catalog);
                }
                if (limit != null) await limit.ThrottleAsync(read, token).ConfigureAwait(false);
                hash.AppendData(buffer.AsSpan(0, read));
                remaining -= read;
            }
            if (stream.Length != length)
                throw new InvalidDataException("The media manifest changed length while it was being read.");
            token.ThrowIfCancellationRequested();
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { if (buffer != null) pool.Return(buffer, clearArray: true); }
    }

    private async Task SaveManifestEditAsync(string directory, ManifestRead read, Func<MediaManifest, bool> apply,
        LocalImportTargetVolume? target = null, DownloadItem? item = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            DetachWriterManifest(directory);
            bool changed = apply(read.Manifest);
            try
            {
                await SaveManifestAsync(directory, read, CancellationToken.None, target, item, changed: changed).ConfigureAwait(false);
                return;
            }
            catch (ManifestChangedException) when (attempt < 3)
            {
                read = await ReadWriterManifestAsync(directory, CancellationToken.None, target, item).ConfigureAwait(false);
                if (read.Corrupt) throw new InvalidDataException("The replacement media manifest is damaged.");
            }
        }
    }

    private async Task<(RegularProfileFileIdentity? Identity, RegularProfileFileIdentity? ReceiptIdentity)> SaveManifestAsync(
        string directory, ManifestRead manifestRead, CancellationToken cancellationToken,
        LocalImportTargetVolume? localImportTarget = null, DownloadItem? item = null, Action? verifyLocalPublication = null,
        bool changed = true, VerifiedManifestStamp? verifiedManifest = null, string? changedAssetId = null)
    {
        RequireTargetVolume(directory, item, localImportTarget);
        string destination = Path.Combine(directory, ManifestFileName);
        MediaManifest manifest = manifestRead.Manifest;
        bool canSkipWrite = !changed && !manifestRead.Corrupt && !manifestRead.Missing;
        if (!canSkipWrite || !manifestRead.Canonical)
        {
            DetachWriterManifest(directory);
            ValidateManifestRepresentations(manifest, cancellationToken);
            manifest.Version = manifest.OriginalEvidence != null ? RepresentationManifestVersion
                : manifest.AttachmentBindings.Values.Any(binding => binding.Acceptance.Kind == MediaAcceptanceKind.PassiveImport) ? ManifestVersion : 4;
        }
        // A cold no-op still checks the exact canonical spelling, without creating a temporary
        // or holding the JSON alongside the parsed inventories.
        if (canSkipWrite && (manifestRead.Canonical ||
            (await WriteManifestJsonAsync(Stream.Null, manifest, cancellationToken).ConfigureAwait(false)).Generation == manifestRead.Generation))
        {
            if (verifyLocalPublication != null && item?.ContentProfileLease is { } owner) owner.RunExclusive(() =>
            {
                verifyLocalPublication();
                return true;
            });
            else verifyLocalPublication?.Invoke();
            RegularProfileFileIdentity? current = await ConfirmUnchangedManifestAsync(destination, manifestRead, cancellationToken).ConfigureAwait(false);
            RegularProfileFileIdentity? proof = manifestRead.ReceiptIdentity;
            if (proof != null && MediaReceiptFile.Read(destination) != proof)
                throw new ManifestChangedException();
            RememberWriterManifest(directory, manifestRead with { Canonical = true });
            return (current, proof);
        }

        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(directory, ".meowchan-manifest-" + Guid.NewGuid().ToString("N") + ".part");
        bool ownsTemporary = false;
        RegularProfileFileIdentity? stagedStamp = null;
        try
        {
            RequireTargetVolume(directory, item, localImportTarget);
            (string Generation, long Bytes) serialized;
            await using (FileStream stream = OpenPublicationTemporary(temporaryPath, ref ownsTemporary, bufferSize: 1, captureIdentity: true))
            {
                ownsTemporary = true;
                serialized = await WriteManifestJsonAsync(stream, manifest, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
                stagedStamp = RegularProfileFile.TryGetIdentity(stream);
            }

            RequireTargetVolume(directory, item, localImportTarget);
            bool canAdvanceVerification = false;
            if (verifyLocalPublication != null && item?.ContentProfileLease is { } owner) owner.RunExclusive(() =>
            {
                verifyLocalPublication();
                Publish();
                return true;
            });
            else
            {
                verifyLocalPublication?.Invoke();
                Publish();
            }
            ownsTemporary = false;
            RegularProfileFileIdentity? stamp = ReadRenamedStamp(destination, stagedStamp);
            string generation = serialized.Generation;
            RegularProfileFileIdentity? proof = item?.WorkResourceUrl != null
                ? await ReadPublishedManifestProofAsync(destination, generation, serialized.Bytes, cancellationToken).ConfigureAwait(false) : null;
            if (stamp == null && proof == null)
            {
                try
                {
                    using var named = RegularProfileFile.OpenRead(destination);
                    if (await HashManifestAsync(named, cancellationToken).ConfigureAwait(false) != generation)
                        throw new ManifestChangedException();
                }
                catch (FileNotFoundException) { throw new ManifestChangedException(); }
                catch (DirectoryNotFoundException) { throw new ManifestChangedException(); }
            }
            if (proof is { } published)
            {
                stamp = published.WithoutReceiptVersion;
                if (canAdvanceVerification && published.ChangeJournal == manifestRead.ReceiptIdentity?.ChangeJournal
                    && published.Device == manifestRead.ReceiptIdentity?.Device)
                    verifiedManifest!.Advance(published, changedAssetId, Volatile.Read(ref _verificationHistoryLimit));
            }
            RememberWriterManifest(directory, new ManifestRead(manifestRead.Manifest, false, false, generation, manifestRead.Manifest.Version)
            {
                Identity = stamp, ReceiptIdentity = proof, Canonical = true
            });
            PerformanceDiagnostics.Record("media.manifest.write", value: serialized.Bytes);
            return (stamp, proof);

            void Publish()
            {
                canAdvanceVerification = verifiedManifest != null && manifestRead.ReceiptIdentity is { } expected
                    && MediaReceiptFile.Read(destination) == expected;
                PublishManifest(temporaryPath, destination, manifestRead);
            }
        }
        finally
        {
            if (ownsTemporary && MatchesTargetVolume(directory, item) && localImportTarget?.Matches(directory) != false)
                DeleteOwnTemporaryFile(temporaryPath);
        }
    }

    private static async Task<(string Generation, long Bytes)> WriteManifestJsonAsync(Stream destination, MediaManifest manifest,
        CancellationToken token)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using ManifestWriteStream output = new(destination, hash);
        await JsonSerializer.SerializeAsync(output, manifest,
            manifest.Version == RepresentationManifestVersion ? RepresentationJsonOptions : CompactManifestOptions, token).ConfigureAwait(false);
        return (Convert.ToHexStringLower(hash.GetHashAndReset()), output.Written);
    }

    // Borrows the hash and the destination. Only successfully finished serializations supply a
    // generation to the publisher. An oversized or interrupted temporary is discarded by its owner.
    private sealed class ManifestWriteStream(Stream destination, IncrementalHash hash) : Stream
    {
        internal long Written { get; private set; }

        private void Observe(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > MaximumManifestBytes - Written)
                throw new InvalidDataException("The media manifest exceeds the supported size limit.");
            hash.AppendData(bytes);
            Written += bytes.Length;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Observe(buffer);
            destination.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Observe(buffer.Span);
            return destination.WriteAsync(buffer, cancellationToken);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Flush() => destination.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => destination.FlushAsync(cancellationToken);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Written; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static async Task<RegularProfileFileIdentity?> ConfirmUnchangedManifestAsync(string path, ManifestRead read, CancellationToken token)
    {
        const string changed = "The media manifest changed during publication.";
        if (read.Identity is { } expected && (expected.Inode != 0 || expected.InodeHigh != 0))
        {
            if (RegularProfileFile.TryGetIdentity(path) != expected) throw new InvalidDataException(changed);
            return expected;
        }

        // A path-only stamp cannot corroborate the open handle. Confirm the original bytes
        // under the writer lease and leave the manifest uncached on this filesystem.
        try
        {
            if (await ReadManifestGenerationAsync(path, token).ConfigureAwait(false) != read.Generation)
                throw new InvalidDataException(changed);
            return null;
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException(changed, failure);
        }
    }

    private sealed record ManifestRead(MediaManifest Manifest, bool Corrupt, bool Missing, string? Generation, int? SourceVersion)
    {
        internal RegularProfileFileIdentity? Identity { get; init; }
        internal RegularProfileFileIdentity? ReceiptIdentity { get; init; }
        internal bool Canonical { get; init; }
        internal bool Indented { get; init; }
        internal bool HasRepresentationFields { get; init; }
        internal bool HasStructuredCorruption { get; init; }
    }

    private abstract class ManifestInventory
    {
        public int Version { get; set; }
        public Dictionary<string, MediaManifestEntry> Entries { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, MediaManifestAsset> Assets { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, MediaAttachmentBinding> AttachmentBindings { get; set; } = null!;
    }

    private sealed class ManifestWire : ManifestInventory
    {
        public JsonElement OriginalEvidence { get; set; }
        public JsonElement DerivedRepresentations { get; set; }
        public JsonElement Supersedes { get; set; }
        internal bool HasRepresentationFields => OriginalEvidence.ValueKind != JsonValueKind.Undefined
            || DerivedRepresentations.ValueKind != JsonValueKind.Undefined || Supersedes.ValueKind != JsonValueKind.Undefined;
    }

    private sealed class MediaManifest : ManifestInventory
    {
        public MediaManifest() => AttachmentBindings = new(StringComparer.Ordinal);
        internal ILookup<string, MediaManifestAsset>? AssetsByRequestedName { get; set; }
        internal Dictionary<string, MediaOriginalEvidence>? EvidenceByRevisionKey { get; set; }
        internal Dictionary<string, List<MediaAttachmentBinding>>? BoundOriginalsByFileNameCache { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public MediaOriginalEvidence[]? OriginalEvidence { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public MediaDerivedRepresentation[]? DerivedRepresentations { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public MediaSupersession[]? Supersedes { get; set; }
    }

    private sealed class MediaManifestAsset
    {
        public string RequestedFileName { get; set; } = string.Empty;
        public MediaManifestEntry Entry { get; set; } = new MediaManifestEntry();
    }

    private sealed record MediaManifestEntry
    {
        public MediaManifestEntry() { }
        public string MediaIdentifier { get; set; } = string.Empty;
        public string Variant { get; set; } = "original";
        public string SourceUrl { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long Length { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string Md5 { get; set; } = string.Empty;
        public string? Sha1 { get; set; }
        public string? ExpectedMd5 { get; set; }
        public string? OriginalFileName { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool PreviewOnly { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PreviewForRevisionKeys { get; set; }
    }
}
