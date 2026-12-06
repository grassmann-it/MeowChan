using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using MeowChan.Favorites;
using MeowChan.FolderSources;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Gallery;

internal sealed record MediaRejectSnapshot(long Revision, FrozenSet<FavoriteAssetKey> Keys)
{
    internal static MediaRejectSnapshot Empty { get; } = new(0, Array.Empty<FavoriteAssetKey>().ToFrozenSet());
    internal bool Contains(FavoriteAssetKey key) => Keys.Contains(key);
}

/// <summary>Exact original identities only. A mark is neither a file occurrence nor authorization to delete.</summary>
internal sealed class MediaRejectStore(ProfileLease lease)
{
    internal const string FileName = "media-rejects.json";
    internal const string TemporaryFileName = "." + FileName + ".tmp";
    // Reads accept up to the fixed technical ceilings; the configurable limits only stop growth (see ProfileStoreLimits).
    private const int ReadEntryCeiling = ProfileStoreLimits.DeletionMarkEntryCeiling;
    private const int ReadFileCeilingBytes = ProfileStoreLimits.DeletionMarkFileCeilingBytes;
    private const int SchemaVersion = 1;
    private readonly string _path = Path.Combine(lease.ProfileDirectory, FileName);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Document(int SchemaVersion, long Revision, List<FavoriteAssetKey> Entries);

    internal MediaRejectSnapshot Read() => lease.RunExclusive(ReadCore);

    internal (MediaRejectSnapshot Snapshot, bool Changed) Set(FavoriteAssetKey key, bool marked,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter(token);
        return SetAdmitted(key, marked, admission, token);
    }

    internal (MediaRejectSnapshot Snapshot, bool Changed) SetAdmitted(FavoriteAssetKey key, bool marked,
        ProfileAdmissionToken admission, CancellationToken token) => lease.RunStoreWrite(admission, () =>
    {
        token.ThrowIfCancellationRequested();
        if (!IsOriginalKey(key)) throw new ArgumentException("A deletion mark needs a stable original identity.", nameof(key));
        // Never substitute an empty list for invalid data, including on an otherwise idempotent set/remove.
        MediaRejectSnapshot current = ReadCore();
        if (current.Contains(key) == marked) return (current, false);
        if (marked && current.Keys.Count >= lease.StoreLimits.DeletionMarkEntries)
            throw PrivateStoreLimit.Refusal(PrivateStoreLimitKind.DeletionMarkEntries, lease.StoreLimits.DeletionMarkEntries,
                "The deletion marks entry limit has been reached.");

        List<FavoriteAssetKey> entries = marked ? current.Keys.Append(key).ToList()
            : current.Keys.Where(item => item != key).ToList();
        long revision = checked(current.Revision + 1);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(SchemaVersion, revision, entries), Json);
        if (bytes.Length > lease.StoreLimits.DeletionMarkFileBytes && bytes.Length > ProfileStoreLimits.FileLength(_path))
            throw PrivateStoreLimit.Refusal(PrivateStoreLimitKind.DeletionMarkFile, lease.StoreLimits.DeletionMarkFileBytes,
                "The deletion marks file limit has been reached.");
        MediaRejectSnapshot next = new(revision, entries.ToFrozenSet());
        AtomicJsonFile.ReplaceUnderLease(_path, bytes, lease.EnsureDirectoryIdentity, token);
        return (next, true);
    });

    private MediaRejectSnapshot ReadCore()
    {
        lease.EnsureDirectoryIdentity();
        byte[]? bytes = GalleryDiskReadStream.ReadBoundedBytes(_path, ReadFileCeilingBytes);
        // Only the primary is authoritative. An interrupted staging file never resurrects a mark.
        if (bytes == null) return MediaRejectSnapshot.Empty;
        Document? document;
        try { document = JsonSerializer.Deserialize<Document>(bytes, Json); }
        catch (JsonException error) { throw new InvalidDataException("Invalid deletion marks document.", error); }
        if (document == null || document.SchemaVersion != SchemaVersion || document.Revision < 1
            || document.Entries == null || document.Entries.Count > ReadEntryCeiling)
            throw new InvalidDataException("Invalid or unsupported deletion marks document.");
        HashSet<FavoriteAssetKey> keys = new();
        foreach (FavoriteAssetKey key in document.Entries)
            if (!IsOriginalKey(key) || !keys.Add(key))
                throw new InvalidDataException("Invalid or duplicate deletion mark identity.");
        return new(document.Revision, keys.ToFrozenSet());
    }

    // Reuse the prototype's cheap saved-original checks, not its trash-specific post binding requirement.
    internal static FavoriteAssetKey? KeyOf(GalleryEntry entry) =>
        entry.Manifest.Status == MediaManifestStatus.Available && !entry.Asset.PreviewOnly
            && entry.Asset.Length >= 0 && !string.IsNullOrWhiteSpace(entry.Asset.AssetId)
            && entry.Key.AssetId == entry.Asset.AssetId && entry.Manifest.FindById(entry.Asset.AssetId) == entry.Asset
            ? ProjectKey(entry.Key.Thread, entry.Manifest.Directory, entry.Asset.MediaIdentifier, entry.Asset.Variant, entry.Asset.Sha256)
            : null;

    internal static FavoriteAssetKey? KeyOf(MediaLibraryEntry entry) =>
        entry.Presence == MediaLibraryPresence.Present && entry.Length is >= 0 && !string.IsNullOrWhiteSpace(entry.AssetId)
            && (entry.BooruPostId == null || entry.BooruIdentity != null)
            ? ProjectKey(entry.Thread, entry.Directory, entry.MediaId, entry.Variant, entry.Sha256)
            : null;

    private static FavoriteAssetKey? ProjectKey(ResourceId thread, string? directory, string? mediaId, string variant, string? hash)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory)
            || VirtualMediaManifests.OwnsDirectory(directory) || mediaId == null || hash?.Length != 64)
            return null;
        FavoriteAssetKey key = new(thread, mediaId, variant, hash.ToLowerInvariant());
        return IsOriginalKey(key) ? key : null;
    }

    private static bool IsOriginalKey(FavoriteAssetKey? key) => key?.Thread is { } thread
        && !string.IsNullOrWhiteSpace(thread.Source) && !string.IsNullOrWhiteSpace(thread.Board)
        && !string.IsNullOrWhiteSpace(thread.Thread) && !FolderSourceIdentity.IsFolderThread(thread)
        && !string.IsNullOrWhiteSpace(key.MediaIdentifier) && !string.IsNullOrWhiteSpace(key.Variant)
        && !ArchivePreviewMedia.IsPreviewVariant(key.Variant)
        && key.Sha256 is { Length: 64 } hash && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
