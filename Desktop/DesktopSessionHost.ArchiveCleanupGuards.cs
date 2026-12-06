using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed record ArchiveCleanupGuards(string ProtectionToken, string MediaAnnotationsProof, string WorkToken, bool Reliable,
    IReadOnlyDictionary<ResourceId, IReadOnlyList<ArchiveCleanupReason>> Protections,
    IReadOnlyCollection<MediaAlbumMemberKey> AlbumMembers, ArchiveCleanupWorkState? Work, IReadOnlyList<string> Errors);

internal sealed partial class DesktopSessionHost
{
    private static readonly UTF8Encoding CleanupUtf8 = new(false, true);

    // Cheap execution guard: validates full protection indexes and the authoritative work journal,
    // without hashing any media or creating optional stores with write-side constructor behavior.
    private async Task<ArchiveCleanupGuards> ReadArchiveCleanupGuardTokensAsync(
        IReadOnlyCollection<ResourceId> openThreadIds, CancellationToken token)
    {
        List<string> errors = new();
        Dictionary<ResourceId, List<ArchiveCleanupReason>> protectedIds = new();
        void Protect(ResourceId id, ArchiveCleanupReason reason)
        {
            if (!protectedIds.TryGetValue(id, out var reasons)) protectedIds[id] = reasons = new();
            if (!reasons.Contains(reason)) reasons.Add(reason);
        }
        string protectionToken;
        string mediaAnnotationsProof = string.Empty;
        IReadOnlyCollection<MediaAlbumMemberKey> albumMembers = Array.Empty<MediaAlbumMemberKey>();
        try
        {
            token.ThrowIfCancellationRequested();
            CleanupProtectionFiles before = ReadCleanupProtectionFiles(token);
            mediaAnnotationsProof = before.MediaAnnotationsProof;
            albumMembers = before.AlbumMembers;
            foreach (ResourceId id in new ThreadFavoriteStore(ProfileDirectory, _profileLease).ReadSnapshot().Threads)
                Protect(id, ArchiveCleanupReason.ThreadFavorite);
            foreach (FavoriteEntry favorite in new FavoriteStore(ProfileDirectory, _profileLease).List())
                Protect(favorite.Key.Thread, ArchiveCleanupReason.MediaFavorite);
            foreach (ResourceId id in before.Rated) Protect(id, ArchiveCleanupReason.MediaRating);
            foreach (ResourceId id in before.Labelled) Protect(id, ArchiveCleanupReason.MediaLabel);
            foreach (ResourceId id in before.PersonOwners) Protect(id, ArchiveCleanupReason.MediaPerson);
            foreach (ResourceId id in before.Queued) Protect(id, ArchiveCleanupReason.OpenTagQueue);
            foreach (ResourceId id in before.Bookmarked)
                Protect(id, ArchiveCleanupReason.PostBookmark);
            foreach (ResourceId id in before.GalleryAnnotated)
                Protect(id, ArchiveCleanupReason.GalleryMetadata);
            ReaderGroupsLoadResult groups = await new ReaderGroupStore(ProfileDirectory, _profileLease).LoadAsync(token).ConfigureAwait(false);
            if (groups.State != ReaderGroupsLoadState.Ready || groups.Snapshot == null)
                throw new InvalidDataException(groups.Error ?? "Reader groups require recovery.");
            foreach (ResourceId id in groups.Snapshot.Groups.SelectMany(group => group.Members))
                Protect(id, ArchiveCleanupReason.ReaderGroup);
            // Own tags protect like every other deliberate private mark, for the thread and for its media.
            PrivateTagStoreSnapshot tags = new PrivateTagStore(ProfileDirectory, _profileLease, _privateTagLimits).ReadSnapshot();
            foreach (PrivateThreadTagAssignment assignment in tags.ThreadAssignments)
                Protect(assignment.Thread, ArchiveCleanupReason.PrivateTag);
            foreach (PrivateMediaTagAssignment assignment in tags.MediaAssignments)
                Protect(assignment.Target.Reference.Resource, ArchiveCleanupReason.PrivateTag);
            // A tagged loose file protects the thread that owns its occurrence. An untagged registration does not.
            foreach (ResourceId owner in PrivateTagStore.LocalAssignmentOwners(tags))
                Protect(owner, ArchiveCleanupReason.PrivateTag);
            byte[]? positionBytes = ReadCleanupOptionalFile("reading-position.json", 16384, token);
            if (positionBytes != null)
            {
                LocalReadingPosition position = JsonSerializer.Deserialize(positionBytes, ReadingPositionJsonContext.Default.LocalReadingPosition)
                    ?? throw new InvalidDataException("The reading position is empty.");
                position.Validate(); Protect(position.ThreadId, ArchiveCleanupReason.ReadingPosition);
            }
            foreach (ResourceId id in openThreadIds) { ThreadFavoriteStore.Validate(id); Protect(id, ArchiveCleanupReason.OpenView); }
            if (before.Fingerprint != ReadCleanupProtectionFiles(token).Fingerprint)
                throw new InvalidDataException("Protection indexes changed during inventory.");
            protectionToken = ArchiveCleanupFingerprint.Of(new { Files = before.Fingerprint,
                Open = OrderedCleanupIds(openThreadIds) });
        }
        catch (Exception error) when (CleanupEvidenceError(error))
        {
            errors.Add("Protection indexes: " + error.Message);
            protectionToken = "unavailable-" + Guid.NewGuid().ToString("N");
        }
        ArchiveCleanupWorkState? work = null;
        string workToken;
        try
        {
            token.ThrowIfCancellationRequested();
            work = _registry.ReadArchiveCleanupWorkState();
            if (work.IsStopping) throw new InvalidOperationException("The registry is stopping.");
            workToken = ArchiveCleanupFingerprint.Of(new { OutputRoot = Path.GetFullPath(Config.DownloadPath), Work = work });
        }
        catch (Exception error) when (CleanupEvidenceError(error))
        {
            errors.Add("Work journal: " + error.Message);
            workToken = "unavailable-" + Guid.NewGuid().ToString("N");
        }
        return new(protectionToken, mediaAnnotationsProof, workToken, errors.Count == 0,
            new ReadOnlyDictionary<ResourceId, IReadOnlyList<ArchiveCleanupReason>>(protectedIds.ToDictionary(
                pair => pair.Key, pair => (IReadOnlyList<ArchiveCleanupReason>)Array.AsReadOnly(pair.Value.Order().ToArray()))),
            albumMembers, work, Array.AsReadOnly(errors.ToArray()));
    }

    private sealed record CleanupProtectionFiles(string Fingerprint, string MediaAnnotationsProof,
        IReadOnlyCollection<ResourceId> Bookmarked, IReadOnlyCollection<ResourceId> GalleryAnnotated,
        IReadOnlyCollection<ResourceId> Rated, IReadOnlyCollection<ResourceId> Labelled, IReadOnlyCollection<ResourceId> Queued,
        IReadOnlyCollection<ResourceId> PersonOwners, IReadOnlyCollection<MediaAlbumMemberKey> AlbumMembers);

    private CleanupProtectionFiles ReadCleanupProtectionFiles(CancellationToken token)
    {
        _profileLease.EnsureDirectoryIdentity();
        HashSet<ResourceId> bookmarkedThreads = new();
        HashSet<ResourceId> galleryAnnotatedThreads = new();
        HashSet<ResourceId> ratedThreads = new();
        HashSet<ResourceId> labelledThreads = new();
        HashSet<ResourceId> personOwners = new();
        HashSet<ResourceId> queuedThreads = new();
        IReadOnlyCollection<MediaAlbumMemberKey> albumMembers = Array.Empty<MediaAlbumMemberKey>();
        var definitions = new[]
        {
            ("thread-favorites.json", "Version", "Threads", 8_000_000, true),
            ("media-favorites.json", "Version", "Entries", 8_000_000, true),
            ("media-ratings.json", "", "", ProfileStoreLimits.FavoriteFileCeilingBytes, true),
            (TagQueueStore.FileName, "", "", ProfileStoreLimits.TagQueueFileCeilingBytes, true),
            ("post-bookmarks.json", "", "", PostBookmarkStore.MaximumDocumentBytes, true),
            (ProfileSnapshot.GalleryFileMetadataName, "", "", ProfileSnapshot.GalleryFileMetadataMaximumBytes, false),
            ("reader-groups.json", "schemaVersion", "groups", 16 * 1024 * 1024, true),
            (PrivateTagStore.FileName, "Version", "Tags", PrivateTagStore.MaximumBytes, true),
            (MediaPersonStore.FileName, "Version", "Persons", MediaPersonStore.MaximumBytes, true),
            (MediaAlbumStore.FileName, "", "", MediaAlbumStore.MaximumFileBytes, false),
            ("reading-position.json", "", "", 16384, false)
        };
        List<string> proofs = new();
        List<string> annotationProofs = new();
        foreach (var (name, version, entries, maximum, backupSupported) in definitions)
        {
            byte[]? primary = ReadCleanupOptionalFile(name, maximum, token);
            byte[]? backup = ReadCleanupOptionalFile(name + ".bak", maximum, token);
            if (primary == null && backup != null || !backupSupported && backup != null)
                throw new InvalidDataException(name + " has unexpected recovery data.");
            foreach (byte[] bytes in new[] { primary, backup }.OfType<byte[]>())
            {
                if (name == "media-favorites.json")
                {
                    // Its real writer now emits an instance/revision fenced v2.
                    // Validate BOTH primary and backup with the canonical parser;
                    // do not widen the generic schema-1 protection check below.
                    FavoriteStore.ValidateDocumentBytes(bytes);
                    continue;
                }
                if (name == "post-bookmarks.json")
                {
                    // Protect identities from both accepted images. Use exactly the
                    // bytes that go into the confirmation fingerprint.
                    bookmarkedThreads.UnionWith(PostBookmarkStore.ReadProtectedThreadIds(bytes));
                    continue;
                }
                if (name == "media-ratings.json")
                {
                    var (ratings, labels) = MediaRatingStore.ReadCleanupIndexes(bytes);
                    if (ReferenceEquals(bytes, primary))
                    {
                        ratedThreads.UnionWith(ratings.Select(entry => entry.Key.Thread));
                        labelledThreads.UnionWith(labels.Select(entry => entry.Key.Thread));
                    }
                    continue;
                }
                if (name == TagQueueStore.FileName)
                {
                    var open = TagQueueStore.ReadOpenThreadIds(bytes);
                    if (ReferenceEquals(bytes, primary)) queuedThreads.UnionWith(open);
                    continue;
                }
                if (name == ProfileSnapshot.GalleryFileMetadataName)
                {
                    galleryAnnotatedThreads.UnionWith(GalleryFileMetadataStore.ReadProtectedThreadIds(bytes));
                    continue;
                }
                if (name == MediaPersonStore.FileName)
                {
                    var owners = MediaPersonStore.ReadProtectedThreadIds(bytes);
                    if (ReferenceEquals(bytes, primary)) personOwners.UnionWith(owners);
                    continue;
                }
                if (name == MediaAlbumStore.FileName)
                {
                    albumMembers = MediaAlbumStore.ReadCleanupMembers(bytes);
                    continue;
                }
                if (name == PrivateTagStore.FileName)
                {
                    // v1, the local-media v2 or the alias v3: the store's own strict parser decides, for primary and backup.
                    PrivateTagStore.ValidateDocumentBytes(bytes);
                    continue;
                }
                using JsonDocument document = JsonDocument.Parse(CleanupUtf8.GetString(bytes));
                RejectCleanupDuplicateFields(document.RootElement);
                if (version.Length > 0 && (document.RootElement.GetProperty(version).GetInt32() != 1
                    || document.RootElement.GetProperty(entries).ValueKind != JsonValueKind.Array))
                    throw new InvalidDataException(name + " has an unsupported or invalid schema.");
            }
            string proof = CleanupFileProof(primary, backup);
            if (name is "media-ratings.json" or TagQueueStore.FileName or "post-bookmarks.json" or ProfileSnapshot.GalleryFileMetadataName or MediaPersonStore.FileName or MediaAlbumStore.FileName)
                annotationProofs.Add(proof);
            proofs.Add(name + ":" + proof);
        }
        _profileLease.EnsureDirectoryIdentity();
        return new(ArchiveCleanupFingerprint.Of(proofs), ArchiveCleanupFingerprint.Of(annotationProofs),
            bookmarkedThreads, galleryAnnotatedThreads, ratedThreads, labelledThreads, queuedThreads, personOwners, albumMembers);
    }

    private void RequireCleanupMediaAnnotations(string expected, CancellationToken token)
    {
        _profileLease.EnsureDirectoryIdentity();
        string Proof(string file, int maximum) => ReadCleanupFileDigest(file, maximum, token)
            + ":" + ReadCleanupFileDigest(file + ".bak", maximum, token);
        string[] proofs = [
            Proof("media-ratings.json", ProfileStoreLimits.FavoriteFileCeilingBytes),
            Proof(TagQueueStore.FileName, ProfileStoreLimits.TagQueueFileCeilingBytes),
            Proof("post-bookmarks.json", PostBookmarkStore.MaximumDocumentBytes),
            Proof(ProfileSnapshot.GalleryFileMetadataName, ProfileSnapshot.GalleryFileMetadataMaximumBytes),
            Proof(MediaPersonStore.FileName, MediaPersonStore.MaximumBytes),
            Proof(MediaAlbumStore.FileName, MediaAlbumStore.MaximumFileBytes)
        ];
        if (ArchiveCleanupFingerprint.Of(proofs) != expected)
            throw new InvalidDataException("Media annotations changed. Create a new cleanup preview.");
        _profileLease.EnsureDirectoryIdentity();
    }

    private string ReadCleanupFileDigest(string file, int maximum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using FileStream stream = RegularProfileFile.OpenRead(Path.Combine(ProfileDirectory, file));
            long length = stream.Length;
            if (length > maximum) throw new InvalidDataException("A cleanup protection file exceeds its limit.");
            try
            {
                string digest = Convert.ToHexString(SHA256.HashData(stream));
                if (stream.Position != length || stream.Length != length)
                    throw new InvalidDataException("A cleanup protection file changed during the check.");
                token.ThrowIfCancellationRequested();
                return digest;
            }
            finally { RegularProfileFile.CountLocalDiskRead(stream.Position); }
        }
        catch (FileNotFoundException) { return "missing"; }
        catch (UnauthorizedAccessException)
        { throw new UnauthorizedAccessException("A cleanup protection file could not be accessed."); }
        catch (IOException)
        { throw new IOException("A cleanup protection file could not be read."); }
    }

    private static string CleanupFileProof(byte[]? primary, byte[]? backup) =>
        (primary == null ? "missing" : Convert.ToHexString(SHA256.HashData(primary)))
        + ":" + (backup == null ? "missing" : Convert.ToHexString(SHA256.HashData(backup)));

    private byte[]? ReadCleanupOptionalFile(string name, int maximum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            // Open only a verified regular handle: a path precheck followed by a
            // blocking FileStream open can hang on a FIFO (including after a swap).
            using FileStream stream = RegularProfileFile.OpenRead(Path.Combine(ProfileDirectory, name));
            token.ThrowIfCancellationRequested();
            long length = stream.Length;
            if (length > maximum) throw new InvalidDataException(name + " exceeds its size limit.");
            try
            {
                byte[] bytes = new byte[checked((int)length)]; stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1 || stream.Length != length)
                    throw new InvalidDataException(name + " changed during inventory.");
                token.ThrowIfCancellationRequested();
                return bytes;
            }
            finally { RegularProfileFile.CountLocalDiskRead(stream.Position); }
        }
        catch (FileNotFoundException) { return null; }
        // Cover the entire IO boundary, not just open: reads, length/EOF checks
        // and disposal can fail too. Never retain path-bearing inner exceptions.
        catch (UnauthorizedAccessException)
        { throw new UnauthorizedAccessException("A cleanup protection file could not be accessed."); }
        catch (IOException)
        { throw new IOException("A cleanup protection file could not be read."); }
    }

    private static void RejectCleanupDuplicateFields(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("A protection document has duplicate fields.");
                RejectCleanupDuplicateFields(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in element.EnumerateArray()) RejectCleanupDuplicateFields(item);
    }

    private static ResourceId[] OrderedCleanupIds(IEnumerable<ResourceId> ids) => ids.Distinct()
        .OrderBy(id => id.Source, StringComparer.Ordinal).ThenBy(id => id.Board, StringComparer.Ordinal)
        .ThenBy(id => id.Thread, StringComparer.Ordinal).ToArray();

    private static bool CleanupEvidenceError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException
        or OverflowException or FormatException or KeyNotFoundException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException;
}
