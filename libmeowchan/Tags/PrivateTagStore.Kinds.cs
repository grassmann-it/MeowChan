using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MeowChan.Persistence;

namespace MeowChan.Tags;

internal sealed partial class PrivateTagStoreSnapshot
{
    private Dictionary<PrivateTagKind, IReadOnlyList<PrivateTagDefinition>>? _byKind;
    private object? _kindIndexLock;
    private ConcurrentDictionary<PrivateTagKind, IReadOnlySet<Guid>>? _idsByKind;

    internal IReadOnlySet<Guid> TagIdsOfKind(PrivateTagKind kind) =>
        LazyInitializer.EnsureInitialized(ref _idsByKind).GetOrAdd(kind, key => TagsOfKind(key).Select(tag => tag.Id.Value).ToHashSet());

    /// <summary>Definitions of this kind, in vocabulary order; does not enumerate or resolve media.</summary>
    internal IReadOnlyList<PrivateTagDefinition> TagsOfKind(PrivateTagKind kind)
    {
        // Older documents have no category information and need no index even when queried by kind.
        if (FormatVersion < PrivateTagStore.KindVersion)
            return kind == PrivateTagKind.Unassigned ? Tags : Array.Empty<PrivateTagDefinition>();
        var index = Volatile.Read(ref _byKind) ?? LazyInitializer.EnsureInitialized(ref _byKind, ref _kindIndexLock, BuildKindIndex);
        return index.TryGetValue(kind, out var tags) ? tags : Array.Empty<PrivateTagDefinition>();
    }

    private Dictionary<PrivateTagKind, IReadOnlyList<PrivateTagDefinition>> BuildKindIndex() => Tags.GroupBy(tag => tag.Kind)
        .ToDictionary(group => group.Key, group => (IReadOnlyList<PrivateTagDefinition>)Array.AsReadOnly(group.ToArray()));
}

internal sealed partial class PrivateTagStore
{
    /// <summary>Defines a typed tag without implicitly reclassifying an existing name or alias.</summary>
    internal PrivateTagCommit DefineWithKind(string? name, PrivateTagKind kind, long? expectedRevision = null,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        return DefineWithKindAdmitted(name, kind, admission, expectedRevision, token);
    }

    internal PrivateTagCommit DefineWithKindAdmitted(string? name, PrivateTagKind kind, ProfileAdmissionToken admission,
        long? expectedRevision = null, CancellationToken token = default)
    {
        PrivateTagName parsed = RequireName(name);
        return Mutate(admission, expectedRevision, token, model =>
        {
            RequireKind(model, kind);
            return Define(model, parsed, kind);
        });
    }

    /// <summary>Explicitly sets (or clears) the kind of an existing tag ID, preserving assignments and review ownership.</summary>
    internal PrivateTagCommit SetKind(TagId tag, PrivateTagKind kind, long? expectedRevision = null,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        return SetKindAdmitted(tag, kind, admission, expectedRevision, token);
    }

    internal PrivateTagCommit SetKindAdmitted(TagId tag, PrivateTagKind kind, ProfileAdmissionToken admission,
        long? expectedRevision = null, CancellationToken token = default) => Mutate(admission, expectedRevision, token, model =>
    {
        RequireKind(model, kind);
        if (!model.Catalog.TrySetKind(tag, kind, model.Catalog.Revision, out PrivateTagCatalog next, out var error))
            throw new PrivateTagStoreException(Map(error));
        if (ReferenceEquals(next, model.Catalog)) return (false, tag);
        model.Catalog = next;
        model.KindChanged = true;
        return (true, tag);
    });

    internal (PrivateTagKind Id, PrivateTagStoreSnapshot Snapshot) CreateCustomKind(string? name, long? expectedRevision = null,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        var (id, commit) = CreateCustomKindAdmitted(name, admission, expectedRevision, token);
        return (id, commit.Snapshot);
    }

    internal (PrivateTagKind Id, PrivateTagCommit Commit) CreateCustomKindAdmitted(string? name, ProfileAdmissionToken admission,
        long? expectedRevision = null, CancellationToken token = default)
    {
        PrivateTagName parsed = RequireName(name);
        PrivateTagKind id = PrivateTagKind.Custom(Guid.NewGuid());
        PrivateTagCommit commit = Mutate(admission, expectedRevision, token, model =>
        {
            var kinds = model.CustomKinds ??= new();
            if (kinds.Exists(item => item.Name.Key == parsed.Key))
                throw new PrivateTagStoreException(PrivateTagStoreError.KindNameCollision);
            if (kinds.Count >= Limits.CustomKindLimit)
                throw new PrivateTagStoreException(PrivateTagStoreError.CustomKindLimitReached);
            while (kinds.Exists(item => item.Id == id)) id = PrivateTagKind.Custom(Guid.NewGuid());
            kinds.Add(new(id, parsed));
            model.KindChanged = true;
            return (true, default);
        });
        return (id, commit);
    }

    internal PrivateTagCommit RenameCustomKind(PrivateTagKind id, string? name, long? expectedRevision = null,
        CancellationToken token = default)
    {
        using ProfileAdmissionToken admission = _lease.Admission.EnterStoreWriter(token);
        return RenameCustomKindAdmitted(id, name, admission, expectedRevision, token);
    }

    internal PrivateTagCommit RenameCustomKindAdmitted(PrivateTagKind id, string? name, ProfileAdmissionToken admission,
        long? expectedRevision = null, CancellationToken token = default)
    {
        PrivateTagName parsed = RequireName(name);
        return Mutate(admission, expectedRevision, token, model =>
        {
            var kinds = model.CustomKinds;
            var index = kinds?.FindIndex(item => item.Id == id) ?? -1;
            if (kinds == null || index < 0)
                throw new PrivateTagStoreException(PrivateTagStoreError.UnknownKind);
            if (kinds[index].Name.Display == parsed.Display) return (false, default);
            if (kinds.Exists(item => item.Id != id && item.Name.Key == parsed.Key))
                throw new PrivateTagStoreException(PrivateTagStoreError.KindNameCollision);
            kinds[index] = kinds[index] with { Name = parsed };
            return (true, default);
        });
    }

    private static void RequireKind(Model model, PrivateTagKind kind)
    {
        if (kind.IsCustom && model.CustomKinds?.Exists(item => item.Id == kind) != true)
            throw new PrivateTagStoreException(PrivateTagStoreError.UnknownKind);
    }

    private static List<PrivateTagKindDefinition> ReadCustomKinds(JsonElement root)
    {
        List<PrivateTagKindDefinition> kinds = new();
        HashSet<PrivateTagKind> ids = new();
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (JsonElement item in Items(root.GetProperty("CustomKinds"), PrivateTagLimits.MaximumCustomKindLimit))
        {
            CheckObject(item, ["Id", "Name"]);
            string text = Text(item.GetProperty("Name"));
            if (!PrivateTagKind.TryParse(Text(item.GetProperty("Id")), out PrivateTagKind id) || !id.IsCustom || !ids.Add(id)
                || !PrivateTagName.TryCreate(text, out PrivateTagName? name, out _) || name is null || name.Display != text || !keys.Add(name.Key))
                throw new InvalidDataException(Invalid);
            kinds.Add(new(id, name));
        }
        return kinds;
    }

    private static void WriteCustomKinds(Utf8JsonWriter writer, List<PrivateTagKindDefinition>? kinds)
    {
        writer.WriteStartArray("CustomKinds");
        if (kinds != null)
            foreach (var kind in kinds)
            {
                writer.WriteStartObject();
                writer.WriteString("Id", kind.Id.Key);
                writer.WriteString("Name", kind.Name.Display);
                writer.WriteEndObject();
            }
        writer.WriteEndArray();
    }

    private void KeepUpgradeBackup(string fileName, int newVersion, byte[] prior, CancellationToken token)
    {
        string path = Path.Combine(_lease.ProfileDirectory, fileName);
        if (Occupied(path))
        {
            // A pre-commit interruption can leave a candidate backup. Retrying after a normal legacy write
            // must secure the actual predecessor, not the older candidate. Never overwrite unusable data.
            byte[] previousCandidate = ReadDocumentBytes(path);
            if (prior.AsSpan().SequenceEqual(previousCandidate)) return;
            if (Parse(previousCandidate).Version >= newVersion) throw new InvalidDataException(Invalid);
        }
        AtomicJsonFile.ReplaceUnderLease(path, prior, checkAuthority: null, token, flushDirectory: true);
    }
}
