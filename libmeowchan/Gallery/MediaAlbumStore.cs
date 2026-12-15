using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;

namespace MeowChan.Gallery;

internal sealed record MediaAlbumSnapshot(long Revision, IReadOnlyList<SavedMediaAlbum> Albums, string Identity);

internal sealed class MediaAlbumRevisionException(MediaAlbumSnapshot snapshot) : IOException("Saved media albums changed.")
{
    internal MediaAlbumSnapshot Snapshot { get; } = snapshot;
}

/// <summary>Profile-local metadata for ordered media albums. Writes only the album document.</summary>
internal sealed class MediaAlbumStore(ProfileLease lease)
{
    internal const string FileName = "media-albums.json";
    private const int Version = 1;
    private const int MaximumAlbumCount = ProfileStoreLimits.SavedSearchCeiling;
    internal const int MaximumFileBytes = SavedArchiveSearchStore.MaximumFileBytes;
    private readonly string _path = Path.Combine(lease.ProfileDirectory, FileName);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Document(int SchemaVersion, long Revision, IReadOnlyList<SavedMediaAlbum> Albums);

    internal Task<MediaAlbumSnapshot> ReadAsync(CancellationToken token = default) =>
        Task.Run(() => lease.RunExclusive(Read), token);

    internal Task<MediaAlbumSnapshot> CreateAsync(MediaAlbumSnapshot expected, string name, IEnumerable<MediaAlbumMemberKey> members,
        CancellationToken token = default)
    {
        string albumName = SavedArchiveSearchStore.ValidateName(name);
        IReadOnlyList<MediaAlbumMemberKey> ordered = Array.AsReadOnly(members.Distinct().ToArray());
        return ChangeAsync(expected, albums =>
        {
            albums.Add(new(Guid.NewGuid(), albumName, ordered));
            return true;
        }, token);
    }

    internal Task<MediaAlbumSnapshot> AppendAsync(MediaAlbumSnapshot expected, Guid id, IEnumerable<MediaAlbumMemberKey> members,
        CancellationToken token = default)
    {
        MediaAlbumMemberKey[] appended = members.ToArray();
        return ChangeAsync(expected, albums =>
        {
            int index = Find(albums, id);
            SavedMediaAlbum album = albums[index];
            MediaAlbumMemberKey[] ordered = album.Members.Union(appended).ToArray();
            if (ordered.Length == album.Members.Count) return false;
            albums[index] = album with { Members = Array.AsReadOnly(ordered) };
            return true;
        }, token);
    }

    internal Task<MediaAlbumSnapshot> RemoveAsync(MediaAlbumSnapshot expected, Guid id, IEnumerable<MediaAlbumMemberKey> members,
        CancellationToken token = default)
    {
        HashSet<MediaAlbumMemberKey> removed = members.ToHashSet();
        return ChangeAsync(expected, albums =>
        {
            int index = Find(albums, id);
            SavedMediaAlbum album = albums[index];
            MediaAlbumMemberKey[] retained = album.Members.Where(member => !removed.Contains(member)).ToArray();
            if (retained.Length == album.Members.Count) return false;
            albums[index] = album with { Members = Array.AsReadOnly(retained) };
            return true;
        }, token);
    }

    internal Task<MediaAlbumSnapshot> MoveAsync(MediaAlbumSnapshot expected, Guid id, MediaAlbumMemberKey key, int offset,
        CancellationToken token = default)
    {
        if (offset is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(offset));
        return ChangeAsync(expected, albums =>
        {
            int index = Find(albums, id);
            SavedMediaAlbum album = albums[index];
            MediaAlbumMemberKey[] ordered = album.Members.ToArray();
            int from = Array.IndexOf(ordered, key);
            int to = from + offset;
            if (from < 0 || to < 0 || to >= ordered.Length) return false;
            (ordered[from], ordered[to]) = (ordered[to], ordered[from]);
            albums[index] = album with { Members = Array.AsReadOnly(ordered) };
            return true;
        }, token);
    }

    /// <summary>Moves to the target's former slot, preserving the relative order of all other members.</summary>
    internal Task<MediaAlbumSnapshot> MovePastAsync(MediaAlbumSnapshot expected, Guid id, MediaAlbumMemberKey key,
        MediaAlbumMemberKey target, CancellationToken token = default) => ChangeAsync(expected, albums =>
    {
        int index = Find(albums, id);
        SavedMediaAlbum album = albums[index];
        List<MediaAlbumMemberKey> ordered = album.Members.ToList();
        int from = ordered.IndexOf(key), to = ordered.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return false;
        ordered.RemoveAt(from);
        ordered.Insert(to, key);
        albums[index] = album with { Members = ordered.AsReadOnly() };
        return true;
    }, token);

    internal Task<MediaAlbumSnapshot> RenameAsync(MediaAlbumSnapshot expected, Guid id, string name, CancellationToken token = default)
    {
        string albumName = SavedArchiveSearchStore.ValidateName(name);
        return ChangeAsync(expected, albums =>
        {
            int index = Find(albums, id);
            if (albums[index].Name == albumName) return false;
            albums[index] = albums[index] with { Name = albumName };
            return true;
        }, token);
    }

    internal Task<MediaAlbumSnapshot> DeleteAsync(MediaAlbumSnapshot expected, Guid id, CancellationToken token = default) =>
        ChangeAsync(expected, albums =>
        {
            albums.RemoveAt(Find(albums, id));
            return true;
        }, token);

    internal void RemoveMemberAdmitted(MediaAlbumMemberKey member, ProfileAdmissionToken admission) =>
        lease.RunStoreWrite(admission, () =>
        {
            MediaAlbumSnapshot current = Read();
            if (current.Albums.Any(album => album.Members.Contains(member)))
                Commit(current, current.Albums.Select(album =>
                    album with { Members = album.Members.Where(item => item != member).ToArray() }).ToArray(),
                    CancellationToken.None);
            return true;
        });

    private Task<MediaAlbumSnapshot> ChangeAsync(MediaAlbumSnapshot expected, Func<List<SavedMediaAlbum>, bool> change,
        CancellationToken token)
    {
        ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter(token);
        // The worker must release the admission even if the request is cancelled before it starts.
        return Task.Run(() =>
        {
            using (admission)
            {
                return lease.RunStoreWrite(admission, () =>
                {
                    token.ThrowIfCancellationRequested();
                    MediaAlbumSnapshot current = Read();
                    if (current.Revision != expected.Revision || current.Identity != expected.Identity)
                        throw new MediaAlbumRevisionException(current);
                    List<SavedMediaAlbum> albums = current.Albums.ToList();
                    if (!change(albums)) return current;
                    return Commit(current, albums, token);
                });
            }
        }, CancellationToken.None);
    }

    private MediaAlbumSnapshot Commit(MediaAlbumSnapshot current, IReadOnlyList<SavedMediaAlbum> albums, CancellationToken token)
    {
        Document next = new(Version, checked(current.Revision + 1), albums);
        Validate(next);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json);
        if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("Saved media albums are too large.");
        MediaAlbumSnapshot committed = Snapshot(next, bytes);
        AtomicJsonFile.ReplaceUnderLease(_path, bytes, lease.EnsureDirectoryIdentity, token);
        return committed;
    }

    private MediaAlbumSnapshot Read()
    {
        lease.EnsureDirectoryIdentity();
        string? text = GalleryDiskReadStream.ReadBoundedText(_path, MaximumFileBytes);
        if (text is null) return new(0, [], string.Empty);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return Snapshot(ParseDocument(bytes), bytes);
    }

    internal static IReadOnlyCollection<MediaAlbumMemberKey> ReadCleanupMembers(byte[] bytes) =>
        ParseDocument(bytes).Albums.SelectMany(album => album.Members).ToHashSet();

    private static Document ParseDocument(byte[] bytes)
    {
        ReadOnlySpan<byte> content = bytes;
        if (content.StartsWith(Encoding.UTF8.Preamble)) content = content[Encoding.UTF8.Preamble.Length..];
        Document? document;
        try { document = JsonSerializer.Deserialize<Document>(content, Json); }
        catch (JsonException error) { throw new InvalidDataException("Invalid saved media albums.", error); }
        Validate(document);
        return document!;
    }

    private static void Validate(Document? document)
    {
        if (document is not { SchemaVersion: Version, Revision: >= 0, Albums: { Count: <= MaximumAlbumCount } })
            throw new InvalidDataException("Unsupported saved media albums.");
        HashSet<Guid> ids = [];
        foreach (SavedMediaAlbum album in document.Albums)
        {
            if (album is null || album.Id == Guid.Empty || !ids.Add(album.Id) || !IsStoredName(album.Name) || album.Members is null)
                throw new InvalidDataException("Invalid saved media album.");
            HashSet<MediaAlbumMemberKey> keys = [];
            foreach (MediaAlbumMemberKey key in album.Members)
                if (!key.IsValid() || !keys.Add(key)) throw new InvalidDataException("Invalid media album member.");
        }
    }

    private static bool IsStoredName(string? name)
    {
        if (name == null) return false;
        try { return SavedArchiveSearchStore.ValidateName(name) == name; }
        catch (ArgumentException) { return false; }
    }

    private static MediaAlbumSnapshot Snapshot(Document document, byte[] bytes) =>
        new(document.Revision, Array.AsReadOnly(document.Albums
            .Select(album => album with { Members = Array.AsReadOnly(album.Members.ToArray()) }).ToArray()),
            Convert.ToHexString(SHA256.HashData(bytes)));

    private static int Find(List<SavedMediaAlbum> albums, Guid id)
    {
        int index = albums.FindIndex(album => album.Id == id);
        return index >= 0 ? index : throw new InvalidOperationException("The selected media album no longer exists.");
    }
}
