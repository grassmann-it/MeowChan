using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.FolderSources;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Gallery;

internal sealed record GalleryVideoMark(Guid Id, long PositionMs, string Name);
internal delegate Task<IReadOnlyList<GalleryVideoMark>> UndoVideoMarkRemoval(CancellationToken token);
internal sealed class GalleryMetadataRelocationException(string message) : IOException(message);

/// <summary>Private viewer settings for a particular verified original in its manifest directory.</summary>
internal sealed class GalleryFileMetadataStore(ProfileLease lease)
{
    internal const int MaximumMarkNameLength = 100;
    private const int Version = 1;
    private const string FolderItemDirectory = "folder-source-item";
    private const int MaximumMarksPerFile = 200;
    private readonly string _path = Path.Combine(lease.ProfileDirectory, ProfileSnapshot.GalleryFileMetadataName);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record FileKey(ResourceId Thread, string Directory, string AssetId, string PublishedName, long Length, string Sha256)
    {
        internal FileKey ComparisonKey => OperatingSystem.IsWindows() ? this with { Directory = Directory.ToUpperInvariant() } : this;
    }

    private sealed record FileMetadata(FileKey File, int Rotation, GalleryVideoMark[] Marks);
    private sealed record Document(int SchemaVersion, FileMetadata[] Entries);
    private sealed record RotationIndex(RegularProfileFileIdentity Identity, long? ChangeSequence, Dictionary<FileKey, int> Angles);

    // All accesses are serialized by the profile lease. Writes and video marks always read the current document.
    private RotationIndex? _rotations;
    internal int RotationDocumentParses { get; private set; }

    internal bool CanUse(GalleryEntry entry) => KeyFor(entry) is not null;

    internal Task<int> ReadRotationAsync(GalleryEntry entry, CancellationToken token)
    {
        FileKey key = RequireKey(entry, SavedMediaKind.Image).ComparisonKey;
        return Task.Run(() => lease.RunExclusive(() => ReadRotation(key, token)), token);
    }

    private int ReadRotation(FileKey key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lease.EnsureDirectoryIdentity();
        bool windows = OperatingSystem.IsWindows();
        RegularProfileFileIdentity? named = windows ? null : RegularProfileFile.TryGetIdentity(_path);
        if (!windows && _rotations is { } cached && named == cached.Identity)
            return cached.Angles.GetValueOrDefault(key);

        RotationIndex? previous = _rotations;
        _rotations = null;
        using FileStream? file = TryOpenRotationDocument();
        if (file is null)
            return 0;
        {
            var stable = windows ? RegularProfileFile.TryGetStableWindowsHandleIdentity(file, deniesWriters: true) : null;
            RegularProfileFileIdentity? opened = windows ? stable?.Identity : RegularProfileFile.TryGetIdentity(file);
            if (windows && stable is { } current && previous is { } index && current.Identity == index.Identity
                && current.ChangeSequence == index.ChangeSequence && RegularProfileFile.TryGetIdentity(_path) == index.Identity)
            {
                _rotations = index;
                return index.Angles.GetValueOrDefault(key);
            }

            string text = GalleryDiskReadStream.ReadBoundedText(file, ProfileSnapshot.GalleryFileMetadataMaximumBytes);
            RotationDocumentParses++;
            List<FileMetadata> entries = Validate(JsonSerializer.Deserialize<Document>(text, Json));
            token.ThrowIfCancellationRequested();
            if (opened is { } identity && (windows ? stable == RegularProfileFile.TryGetStableWindowsHandleIdentity(file, deniesWriters: true)
                    : named == identity && RegularProfileFile.TryGetIdentity(file) == identity)
                && RegularProfileFile.TryGetIdentity(_path) == identity)
            {
                var angles = entries.Where(metadata => metadata.Rotation != 0)
                    .ToDictionary(metadata => metadata.File.ComparisonKey, metadata => metadata.Rotation);
                _rotations = new(identity, stable?.ChangeSequence, angles);
                return angles.GetValueOrDefault(key);
            }
            return entries.Find(metadata => metadata.File.ComparisonKey == key)?.Rotation ?? 0;
        }
    }

    private FileStream? TryOpenRotationDocument()
    {
        try { return RegularProfileFile.OpenRead(_path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal Task SetRotationAsync(GalleryEntry entry, int degrees, CancellationToken token)
    {
        if (!IsRotation(degrees)) throw new ArgumentOutOfRangeException(nameof(degrees));
        return ChangeAsync(RequireKey(entry, SavedMediaKind.Image), metadata => metadata with { Rotation = degrees }, token);
    }

    internal async Task<IReadOnlyList<GalleryVideoMark>> ReadVideoMarksAsync(GalleryEntry entry, CancellationToken token) =>
        Array.AsReadOnly((await ReadAsync(RequireKey(entry, SavedMediaKind.Video), token).ConfigureAwait(false)).Marks);

    internal async Task<IReadOnlyList<GalleryVideoMark>> AddVideoMarkAsync(
        GalleryEntry entry, long positionMs, string name, CancellationToken token)
    {
        name = name.Trim();
        if (!ValidName(name)) throw new ArgumentException("Invalid video mark name.", nameof(name));
        if (positionMs < 0) throw new ArgumentOutOfRangeException(nameof(positionMs));
        GalleryVideoMark mark = new(Guid.NewGuid(), positionMs, name);
        FileMetadata next = await ChangeAsync(RequireKey(entry, SavedMediaKind.Video), metadata =>
        {
            if (metadata.Marks.Length >= MaximumMarksPerFile) throw new InvalidOperationException("The video mark limit is reached.");
            return metadata with { Marks = metadata.Marks.Append(mark).OrderBy(item => item.PositionMs).ToArray() };
        }, token).ConfigureAwait(false);
        return Array.AsReadOnly(next.Marks);
    }

    internal async Task<(IReadOnlyList<GalleryVideoMark> Marks, UndoVideoMarkRemoval? Undo)>
        RemoveVideoMarkAsync(GalleryEntry entry, Guid id, CancellationToken token)
    {
        FileKey key = RequireKey(entry, SavedMediaKind.Video);
        GalleryVideoMark? removed = null;
        FileMetadata next = await ChangeAsync(key, metadata =>
        {
            removed = Array.Find(metadata.Marks, mark => mark.Id == id);
            return removed == null ? metadata : metadata with { Marks = metadata.Marks.Where(mark => mark.Id != id).ToArray() };
        }, token).ConfigureAwait(false);
        // The inverse carries the exact original key and the mark read inside the successful write.
        UndoVideoMarkRemoval? undo = removed is { } deleted ? ct => RestoreVideoMarkAsync(key, deleted, ct) : null;
        return (Array.AsReadOnly(next.Marks), undo);
    }

    private async Task<IReadOnlyList<GalleryVideoMark>> RestoreVideoMarkAsync(FileKey key, GalleryVideoMark mark, CancellationToken token)
    {
        FileMetadata next = await ChangeAsync(key, metadata =>
        {
            if (Array.Find(metadata.Marks, item => item.Id == mark.Id) is { } existing)
            {
                if (existing == mark) return metadata;
                throw new InvalidOperationException("The video mark ID already exists.");
            }
            if (metadata.Marks.Length >= MaximumMarksPerFile) throw new InvalidOperationException("The video mark limit is reached.");
            return metadata with { Marks = metadata.Marks.Append(mark).OrderBy(item => item.PositionMs).ToArray() };
        }, token).ConfigureAwait(false);
        return Array.AsReadOnly(next.Marks);
    }

    private FileKey? KeyFor(GalleryEntry entry)
    {
        if (entry.Kind is not (SavedMediaKind.Image or SavedMediaKind.Video)
            || entry.Manifest.Status != MediaManifestStatus.Available
            || !ProfileSnapshot.PathComparer.Equals(entry.Manifest.ProfileDirectory, lease.ProfileDirectory)
            || !ProfileSnapshot.PathComparer.Equals(entry.Key.Directory, entry.Manifest.Directory)
            || entry.Key.AssetId != entry.Asset.AssetId || entry.Manifest.FindById(entry.Key.AssetId) != entry.Asset
            || entry.Asset.Variant != "original" || entry.Asset.Length <= 0 || !IsSha256(entry.Asset.Sha256))
            return null;
        // The folder catalog already gives each file a stable occurrence ID. Its virtual manifest directory changes with the profile root.
        string directory = FolderSourceIdentity.TryParseVirtualDirectory(FolderSourceIdentity.VirtualRoot(lease.ProfileDirectory),
                entry.Manifest.Directory, out Guid folderRoot, out Guid folderItem)
            && FolderSourceIdentity.TryGetRootId(entry.Key.Thread, out Guid root) && root == folderRoot
            && entry.Asset.AssetId == FolderSourceIdentity.AssetId(folderItem)
            ? FolderItemDirectory
            : ProfileLease.NormalizeDirectory(entry.Manifest.Directory);
        return new(entry.Key.Thread, directory, entry.Asset.AssetId, Path.GetFileName(entry.Asset.Path),
            entry.Asset.Length, entry.Asset.Sha256.ToLowerInvariant());
    }

    private FileKey RequireKey(GalleryEntry entry, SavedMediaKind kind) =>
        entry.Kind == kind && KeyFor(entry) is { } key ? key : throw new InvalidOperationException("A verified gallery original is required.");

    private Task<FileMetadata> ReadAsync(FileKey key, CancellationToken token) => Task.Run(() => lease.RunExclusive(() =>
    {
        token.ThrowIfCancellationRequested();
        return Read().Find(metadata => metadata.File.ComparisonKey == key.ComparisonKey) ?? new(key, 0, []);
    }), token);

    private async Task<FileMetadata> ChangeAsync(FileKey key, Func<FileMetadata, FileMetadata> change, CancellationToken token)
    {
        // Do not cancel scheduling after accepting admission. The worker must always release it.
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter(token);
        return await Task.Run(() => lease.RunStoreWrite(admission, () =>
        {
            token.ThrowIfCancellationRequested();
            if (key.Directory != FolderItemDirectory)
                LegacyTrashStore.RequireDirectoryAvailable(lease, key.Directory);
            List<FileMetadata> entries = Read();
            int index = entries.FindIndex(metadata => metadata.File.ComparisonKey == key.ComparisonKey);
            FileMetadata current = index < 0 ? new(key, 0, []) : entries[index];
            FileMetadata next = change(current);
            if (next == current) return current;

            if (next.Rotation == 0 && next.Marks.Length == 0)
            {
                if (index < 0) return next;
                entries.RemoveAt(index);
            }
            else if (index < 0) entries.Add(next);
            else entries[index] = next;

            Write(entries, token);
            return next;
        })).ConfigureAwait(false);
    }

    // The catalog already committed these deletions. A canceled caller must not skip cleanup.
    internal void RemoveDeletedThreadsAdmitted(IReadOnlyCollection<ResourceId> deletedThreads, ProfileAdmissionToken admission)
    {
        if (deletedThreads.Count == 0) return;
        HashSet<ResourceId> deleted = deletedThreads.ToHashSet();
        lease.RunStoreWrite(admission, () =>
        {
            List<FileMetadata> entries = Read();
            if (entries.RemoveAll(entry => deleted.Contains(entry.File.Thread)) > 0)
                Write(entries, CancellationToken.None);
            return true;
        });
    }

    // Prepare from verified files before switching references. Both preparation and publication hold the profile write lease.
    internal Action? PrepareStorageDirectorySwitch(string source, string destination, IReadOnlySet<ResourceId> threads,
        IReadOnlyList<RelocationFile> verifiedFiles)
    {
        if (threads.Count == 0) return null;
        List<FileMetadata> entries;
        try { entries = Read(); }
        catch (Exception error) when (error is JsonException or InvalidDataException or ProfileDocumentTooLargeException)
        {
            // Keep the user's malformed metadata intact. It does not own the original files.
            return null;
        }

        Dictionary<string, RelocationFile> files = verifiedFiles.ToDictionary(file => file.Name, ProfileSnapshot.PathComparer);
        var existing = entries.ToDictionary(entry => entry.File.ComparisonKey);
        bool changed = false;
        foreach (FileMetadata entry in entries)
        {
            FileKey key = entry.File;
            if (!threads.Contains(key.Thread) || !ProfileSnapshot.PathComparer.Equals(source, key.Directory)
                || !files.TryGetValue(key.PublishedName, out RelocationFile? file) || file.Length != key.Length
                || !string.Equals(file.Sha256, key.Sha256, StringComparison.OrdinalIgnoreCase))
                continue;
            FileKey relocated = key with { Directory = destination };
            if (relocated.ComparisonKey == key.ComparisonKey) continue;

            existing.Remove(key.ComparisonKey);
            FileMetadata moved = entry with { File = relocated };
            FileKey targetKey = relocated.ComparisonKey;
            existing[targetKey] = existing.TryGetValue(targetKey, out FileMetadata? target) ? Merge(moved, target) : moved;
            changed = true;
        }
        if (!changed) return null;
        byte[] bytes = Serialize(existing.Values);
        if (bytes.Length > ProfileSnapshot.GalleryFileMetadataMaximumBytes)
            throw new GalleryMetadataRelocationException("The relocated gallery metadata would exceed the store size limit.");
        return () => AtomicJsonFile.ReplaceUnderLease(_path, bytes, lease.EnsureDirectoryIdentity, CancellationToken.None);
    }

    private static FileMetadata Merge(FileMetadata source, FileMetadata target)
    {
        if (source.Rotation != 0 && target.Rotation != 0 && source.Rotation != target.Rotation)
            throw new GalleryMetadataRelocationException("The source and destination have conflicting gallery rotations.");
        var marks = target.Marks.ToDictionary(mark => mark.Id);
        foreach (GalleryVideoMark mark in source.Marks)
            if (!marks.TryAdd(mark.Id, mark) && marks[mark.Id] != mark)
                throw new GalleryMetadataRelocationException("The source and destination have conflicting video marks with the same ID.");
        if (marks.Count > MaximumMarksPerFile)
            throw new GalleryMetadataRelocationException("Combining the source and destination video marks would exceed the per-file limit.");
        return target with
        {
            Rotation = target.Rotation == 0 ? source.Rotation : target.Rotation,
            Marks = marks.Values.OrderBy(mark => mark.PositionMs).ToArray()
        };
    }

    private void Write(List<FileMetadata> entries, CancellationToken token)
    {
        byte[] bytes = Serialize(entries);
        if (bytes.Length > ProfileSnapshot.GalleryFileMetadataMaximumBytes)
            throw new InvalidDataException("The gallery metadata store is full.");
        AtomicJsonFile.ReplaceUnderLease(_path, bytes, lease.EnsureDirectoryIdentity, token);
    }

    private static byte[] Serialize(IEnumerable<FileMetadata> entries) =>
        JsonSerializer.SerializeToUtf8Bytes(new Document(Version, entries.ToArray()), Json);

    private List<FileMetadata> Read()
    {
        lease.EnsureDirectoryIdentity();
        string? text = GalleryDiskReadStream.ReadBoundedText(_path, ProfileSnapshot.GalleryFileMetadataMaximumBytes);
        return text is null ? [] : Validate(JsonSerializer.Deserialize<Document>(text, Json));
    }

    internal static IReadOnlyCollection<ResourceId> ReadProtectedThreadIds(byte[] bytes)
    {
        ReadOnlySpan<byte> content = bytes;
        if (content.StartsWith(Encoding.UTF8.Preamble)) content = content[Encoding.UTF8.Preamble.Length..];
        List<FileMetadata> entries = Validate(JsonSerializer.Deserialize<Document>(content, Json));
        ResourceId[] protectedThreads = entries.Where(entry => entry.Rotation != 0 || entry.Marks.Length != 0)
            .Select(entry => entry.File.Thread).Distinct().ToArray();
        foreach (ResourceId id in protectedThreads) ArchiveValidation.ValidateId(id);
        return protectedThreads;
    }

    private static List<FileMetadata> Validate(Document? data)
    {
        if (data is not { SchemaVersion: Version, Entries: not null })
            throw new InvalidDataException("Unsupported gallery metadata.");

        HashSet<FileKey> keys = [];
        foreach (FileMetadata entry in data.Entries)
        {
            if (entry is not { File: { Thread: { Source.Length: > 0, Board.Length: > 0 },
                    Directory.Length: > 0, AssetId.Length: > 0, PublishedName.Length: > 0, Length: > 0 } key,
                    Marks: { Length: <= MaximumMarksPerFile } }
                || !ValidDirectory(key) || Path.GetFileName(key.PublishedName) != key.PublishedName
                || !IsSha256(key.Sha256) || !keys.Add(key.ComparisonKey) || !IsRotation(entry.Rotation))
                throw new InvalidDataException("Invalid gallery metadata.");

            HashSet<Guid> ids = [];
            long previous = -1;
            foreach (GalleryVideoMark mark in entry.Marks)
            {
                if (mark is null || mark.Id == Guid.Empty || !ids.Add(mark.Id)
                    || mark.PositionMs < 0 || mark.PositionMs < previous || !ValidName(mark.Name))
                    throw new InvalidDataException("Invalid video mark.");
                previous = mark.PositionMs;
            }
        }
        return data.Entries.ToList();
    }

    private static bool ValidDirectory(FileKey key) => Path.IsPathFullyQualified(key.Directory)
        || key.Directory == FolderItemDirectory && FolderSourceIdentity.IsFolderThread(key.Thread);

    private static bool IsRotation(int degrees) => degrees is 0 or 90 or 180 or 270;
    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static bool ValidName(string? name) =>
        name is { Length: > 0 and <= MaximumMarkNameLength } && name == name.Trim() && !name.Any(char.IsControl);
}
