using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Transfer;

namespace MeowChan.Tags;

internal sealed partial class MediaPersonStore
{
    internal const string FileName = "media-persons.json";
    internal const int MaximumBytes = PrivateTagStore.MaximumBytes;
    private readonly ProfileLease _lease;
    private readonly string _path;

    internal MediaPersonStore(string profileDirectory, ProfileLease lease)
    {
        lease.EnsureMatches(profileDirectory);
        _lease = lease;
        _path = Path.Combine(lease.ProfileDirectory, FileName);
    }

    internal MediaPersonSnapshot ReadSnapshot() => _lease.RunExclusive(Read);
    private static InvalidDataException Invalid() => new("The media person catalog is invalid.");

    private MediaPersonSnapshot Read()
    {
        // P-062: an unchanged primary (same identity) shares the snapshot validated by any earlier instance.
        var documents = ValidatedProfileDocuments.ForLease(_lease);
        RegularProfileFileIdentity? before = ValidatedProfileDocuments.Capture(_path);
        if (documents.TryGetSnapshot(_path, before, out MediaPersonSnapshot cached)) return cached;
        try
        {
            var snapshot = ParseDocumentBytes(PrivateTagStore.ReadDocumentBytes(_path));
            documents.RememberSnapshot(_path, before, snapshot);
            return snapshot;
        }
        catch (FileNotFoundException)
        {
            try { PrivateTagStore.ReadDocumentBytes(_path + ".bak"); }
            catch (FileNotFoundException) { return new(0, [], [], LocalMediaRegistry.Empty); }
            throw Invalid();
        }
    }

    internal static MediaPersonSnapshot ParseDocumentBytes(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes) throw Invalid();
        try
        {
            ReadOnlyMemory<byte> json = bytes;
            if (json.Span.StartsWith(Encoding.UTF8.Preamble)) json = json[Encoding.UTF8.Preamble.Length..];
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            PrivateTagStore.CheckObject(root, ["Version", "Revision", "Persons", "Assignments", "LocalOccurrences"]);
            long revision = root.GetProperty("Revision").GetInt64();
            if (root.GetProperty("Version").GetInt32() != 1 || revision < 0) throw Invalid();
            var local = new PrivateTagStore.LocalState();
            PrivateTagStore.ReadOccurrences(root, local);
            var registry = new LocalMediaRegistry(local.Occurrences);
            var persons = new Dictionary<Guid, MediaPerson>();
            foreach (var item in PrivateTagStore.Items(root.GetProperty("Persons"), PrivateTagStore.MaximumTags))
            {
                PrivateTagStore.CheckObject(item, ["PersonId", "DisplayName", "Qualifier", "Aliases"]);
                var person = new MediaPerson(Id(item, "PersonId"), Text(item, "DisplayName"), item.GetProperty("Qualifier").GetString(),
                    PrivateTagStore.Items(item.GetProperty("Aliases"), PrivateTagStore.MaximumAliases).Select(PrivateTagStore.Text).ToArray());
                var normalized = person.Normalize();
                if (!person.SameFields(normalized) || !persons.TryAdd(person.PersonId, normalized)) throw Invalid();
            }
            var assignments = new HashSet<MediaPersonAssignment>();
            foreach (var item in PrivateTagStore.Items(root.GetProperty("Assignments"), PrivateTagStore.MaximumMediaAssignments))
            {
                PrivateTagStore.CheckObject(item, ["PersonId", "Role", "Origin", "Target"]);
                Guid id = Id(item, "PersonId");
                if (!persons.ContainsKey(id) || Text(item, "Role") != "performer" || Text(item, "Origin") != "manual") throw Invalid();
                var target = item.GetProperty("Target");
                MediaPersonAssignment assignment;
                if (Text(target, "Kind") == "local")
                {
                    PrivateTagStore.CheckObject(target, ["Kind", "Occurrence", "Revision"]);
                    LocalMediaTagTarget key = new(new(Id(target, "Occurrence")), new(Id(target, "Revision")));
                    if (!registry.Contains(key)) throw Invalid();
                    assignment = new(id, null, key);
                }
                else
                {
                    PrivateTagStore.CheckObject(target, ["Kind", "Source", "Board", "Thread", "Post", "Position", "RevisionKey",
                        "MediaId", "Variant", "Role", "Sha256"]);
                    var reference = new AttachmentRevisionReference(PrivateTagStore.ReadThread(target), Text(target, "Post"),
                        target.GetProperty("Position").GetInt32(), Text(target, "RevisionKey"));
                    TransferMediaRole role = Text(target, "Role") switch
                    {
                        "original" => TransferMediaRole.Original,
                        "preview" => TransferMediaRole.Preview,
                        _ => throw Invalid()
                    };
                    if (Text(target, "Kind") != "bound" || !PrivateMediaTagTarget.TryCreate(reference, Text(target, "MediaId"),
                        Text(target, "Variant"), role, Text(target, "Sha256"), out var bound, out _) || !PrivateTagStore.IsTarget(bound))
                        throw Invalid();
                    assignment = new(id, bound, null);
                }
                if (!assignments.Add(assignment)) throw Invalid();
            }
            return new(revision, persons.Values, assignments, registry);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException
            or OverflowException or KeyNotFoundException or PrivateTagStoreException)
        { throw Invalid(); }
    }

    private static string Text(JsonElement item, string field) => PrivateTagStore.Text(item.GetProperty(field));
    private static Guid Id(JsonElement item, string field) => PrivateTagStore.ReadGuid(item.GetProperty(field));

    internal static IReadOnlyList<ResourceId> ReadProtectedThreadIds(byte[] bytes)
    {
        var snapshot = ParseDocumentBytes(bytes);
        return snapshot.Assignments.Select(item => item.Bound?.Reference.Resource
            ?? snapshot.LocalRegistry.Find(item.Local!.Value.Occurrence)!.Locator.Thread).Distinct().ToArray();
    }

    private static byte[] Serialize(long revision, IEnumerable<MediaPerson> persons, IEnumerable<MediaPersonAssignment> assignments,
        LocalMediaRegistry registry)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("Version", 1);
            writer.WriteNumber("Revision", revision);
            writer.WriteStartArray("Persons");
            foreach (var person in persons)
            {
                writer.WriteStartObject();
                writer.WriteString("PersonId", person.PersonId);
                writer.WriteString("DisplayName", person.DisplayName);
                writer.WriteString("Qualifier", person.Qualifier);
                writer.WriteStartArray("Aliases");
                foreach (string alias in person.Aliases) writer.WriteStringValue(alias);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray("Assignments");
            foreach (var assignment in assignments)
            {
                writer.WriteStartObject();
                writer.WriteString("PersonId", assignment.PersonId);
                writer.WriteString("Role", "performer");
                writer.WriteString("Origin", "manual");
                writer.WriteStartObject("Target");
                if (assignment.Bound is { } bound && assignment.Local == null)
                {
                    writer.WriteString("Kind", "bound");
                    PrivateTagStore.WriteThread(writer, bound.Reference.Resource);
                    writer.WriteString("Post", bound.Reference.PostId);
                    writer.WriteNumber("Position", bound.Reference.Position);
                    writer.WriteString("RevisionKey", bound.Reference.RevisionKey);
                    writer.WriteString("MediaId", bound.MediaId);
                    writer.WriteString("Variant", bound.Variant);
                    writer.WriteString("Role", bound.Role == TransferMediaRole.Original ? "original" : "preview");
                    writer.WriteString("Sha256", bound.Sha256);
                }
                else if (assignment.Local is { } local && assignment.Bound == null)
                {
                    writer.WriteString("Kind", "local");
                    writer.WriteString("Occurrence", local.Occurrence.Value);
                    writer.WriteString("Revision", local.Revision.Value);
                }
                else throw Invalid();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            PrivateTagStore.WriteOccurrences(writer, registry.Occurrences);
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static PrivateTagStore.LocalState EditRegistry(LocalMediaRegistry registry)
    {
        var state = new PrivateTagStore.LocalState();
        foreach (var occurrence in registry.Occurrences)
        {
            state.AddOccurrence(occurrence);
            state.LocalIds.Add(occurrence.Id.Value);
            foreach (var revision in occurrence.Revisions) state.LocalIds.Add(revision.Id.Value);
        }
        return state;
    }

    private MediaPersonSnapshot AtRevision(long expected)
    {
        var snapshot = Read();
        if (snapshot.Revision != expected) throw new PrivateTagStoreException(PrivateTagStoreError.StaleRevision);
        return snapshot;
    }

    private Func<CancellationToken, MediaPersonSnapshot> PrepareChanges(MediaPersonSnapshot prior, IEnumerable<MediaPerson> persons,
        IEnumerable<MediaPersonAssignment> assignments, LocalMediaRegistry registry)
    {
        if (prior.Revision == long.MaxValue) throw new PrivateTagStoreException(PrivateTagStoreError.RevisionOverflow);
        // The backup is validated on its own: a known-valid backup identity skips the full parse (P-062).
        string backup = _path + ".bak";
        var documents = ValidatedProfileDocuments.ForLease(_lease);
        if (!documents.IsBackupValidated(backup, out RegularProfileFileIdentity? backupBefore))
        {
            try
            {
                ParseDocumentBytes(PrivateTagStore.ReadDocumentBytes(backup));
                documents.RememberBackupValidated(backup, backupBefore);
            }
            catch (FileNotFoundException) { }
        }
        byte[] bytes = Serialize(prior.Revision + 1, persons, assignments, registry);
        if (bytes.Length > MaximumBytes) throw new PrivateTagStoreException(PrivateTagStoreError.DocumentLimitReached);
        var next = ParseDocumentBytes(bytes);
        return token =>
        {
            // The primary about to become the backup counts as validated only if its current identity was parsed in full.
            RegularProfileFileIdentity? primary = ValidatedProfileDocuments.Capture(_path);
            bool primaryValidated = documents.HasSnapshot(_path, primary);
            AtomicJsonFile.WriteAllUtf8(_path, bytes, backupCurrentFile: true, token, allowEquivalentWindowsAcl: true);
            if (primaryValidated) documents.RememberRotatedBackup(backup, primary!.Value.Size);
            else documents.ForgetBackup(backup);
            return next;
        };
    }

    private MediaPersonSnapshot CommitChanges(MediaPersonSnapshot prior, IEnumerable<MediaPerson> persons,
        IEnumerable<MediaPersonAssignment> assignments, LocalMediaRegistry registry, CancellationToken token) =>
        PrepareChanges(prior, persons, assignments, registry)(token);

    internal Func<MediaPersonSnapshot>? PrepareStorageDirectorySwitch(IReadOnlySet<ResourceId> threads, string source,
        string destination, IReadOnlySet<string> allowedNames)
    {
        var prior = Read();
        var state = EditRegistry(prior.LocalRegistry);
        if (!state.RelocateOccurrences(threads, source, destination, allowedNames)) return null;
        var publish = PrepareChanges(prior, prior.Persons, prior.Assignments, new LocalMediaRegistry(state.Occurrences));
        return () => publish(CancellationToken.None);
    }

    internal MediaPersonCommit SetAdmitted(Guid personId, MediaPerson? create, IReadOnlyCollection<MediaTagSubject> subjects,
        bool assigned, long expectedRevision, ProfileAdmissionToken admission, CancellationToken token = default,
        IReadOnlyCollection<MediaTagKeyHandover>? handovers = null) =>
        _lease.RunStoreWrite(admission, () =>
        {
            token.ThrowIfCancellationRequested();
            var prior = AtRevision(expectedRevision);
            var persons = prior.Persons.ToList();
            var existing = prior.Find(personId);
            if (create != null)
            {
                create = create.Normalize();
                if (create.PersonId != personId || existing != null && !existing.SameFields(create))
                    throw new PrivateTagStoreException(PrivateTagStoreError.NameCollision);
            }
            else if (existing == null) throw new PrivateTagStoreException(PrivateTagStoreError.UnknownTag);

            var registry = EditRegistry(prior.LocalRegistry);
            var assignments = prior.Assignments.ToHashSet();
            var added = new List<MediaPersonAssignment>();
            var removed = new List<MediaPersonAssignment>();
            var predecessors = !assigned ? handovers?.ToLookup(proof => proof.To) : null;
            foreach (var subject in subjects)
            {
                token.ThrowIfCancellationRequested();
                MediaPersonAssignment item;
                if (subject is MediaTagSubject.Bound bound && PrivateTagStore.IsTarget(bound.Target))
                    item = new(personId, bound.Target, null);
                else if (subject is MediaTagSubject.Local local && local.Observation != null)
                {
                    var resolution = registry.Resolve(local.Observation);
                    if (resolution.State == LocalMediaResolutionState.Conflict ||
                        local.Expected != null && local.Expected != resolution.Target)
                        throw new PrivateTagStoreException(PrivateTagStoreError.StaleTarget);
                    if (resolution.Target == null && !assigned) continue;
                    item = new(personId, null, resolution.Target ?? registry.Adopt(local.Observation));
                }
                else throw new PrivateTagStoreException(PrivateTagStoreError.InvalidTarget);

                if (assigned && assignments.Add(item)) added.Add(item);
                if (!assigned)
                {
                    if (assignments.Remove(item)) removed.Add(item);
                    if (predecessors == null || item.Bound == null) continue;
                    // Reconcile would carry a surviving predecessor forward. Only the freshly proven
                    // manifest chain may participate, even when another version has identical bytes.
                    foreach (var proof in predecessors[item.Bound.Reference])
                    {
                        if (proof.PredecessorOf(item.Bound) is not { } target) continue;
                        var predecessor = item with { Bound = target };
                        if (assignments.Remove(predecessor)) removed.Add(predecessor);
                    }
                }
            }
            if (existing == null)
            {
                if (added.Count == 0) throw new PrivateTagStoreException(PrivateTagStoreError.InvalidTarget);
                persons.Add(create!);
            }
            bool changed = added.Count + removed.Count > 0;
            var next = changed ? CommitChanges(prior, persons, assignments, new LocalMediaRegistry(registry.Occurrences), token) : prior;
            return new MediaPersonCommit(next, added.AsReadOnly(), removed.AsReadOnly(), changed)
            {
                Handovers = removed.Count > 0 && handovers != null ? Array.AsReadOnly(handovers.ToArray()) : []
            };
        });

    internal MediaPersonCommit UpdateAdmitted(MediaPerson person, long expectedRevision, ProfileAdmissionToken admission,
        CancellationToken token = default) => _lease.RunStoreWrite(admission, () =>
    {
        token.ThrowIfCancellationRequested();
        var prior = AtRevision(expectedRevision);
        var existing = prior.Find(person.PersonId) ?? throw new PrivateTagStoreException(PrivateTagStoreError.UnknownTag);
        person = person.Normalize();
        if (existing.SameFields(person)) return new MediaPersonCommit(prior, [], [], false);
        var next = CommitChanges(prior, prior.Persons.Select(p => p.PersonId == person.PersonId ? person : p),
            prior.Assignments, prior.LocalRegistry, token);
        return new MediaPersonCommit(next, [], [], true);
    });

    internal MediaPersonCommit UndoAdmitted(MediaPersonCommit commit, ProfileAdmissionToken admission,
        CancellationToken token = default) => _lease.RunStoreWrite(admission, () =>
    {
        token.ThrowIfCancellationRequested();
        var prior = AtRevision(commit.Snapshot.Revision);
        if (commit.Added.Count + commit.Removed.Count == 0) return new MediaPersonCommit(prior, [], [], false);
        var assignments = prior.Assignments.ToHashSet();
        foreach (var added in commit.Added)
            if (!assignments.Remove(added)) throw new PrivateTagStoreException(PrivateTagStoreError.StaleTarget);
        foreach (var removed in commit.Removed)
            if (!assignments.Add(removed)) throw new PrivateTagStoreException(PrivateTagStoreError.StaleTarget);
        var next = CommitChanges(prior, prior.Persons, assignments, prior.LocalRegistry, token);
        return new MediaPersonCommit(next, commit.Removed, commit.Added, true);
    });
}
