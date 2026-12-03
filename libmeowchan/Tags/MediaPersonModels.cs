using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Tags;

internal sealed record MediaPerson(Guid PersonId, string DisplayName, string? Qualifier, IReadOnlyList<string> Aliases)
{
    internal static PrivateTagName Name(string? value) =>
        PrivateTagName.TryCreate(value, out var name, out _) ? name! : throw new PrivateTagStoreException(PrivateTagStoreError.InvalidName);

    internal MediaPerson Normalize()
    {
        if (PersonId == Guid.Empty || Aliases == null)
            throw new PrivateTagStoreException(PrivateTagStoreError.InvalidName);
        return new(PersonId, Name(DisplayName).Display, Qualifier == null ? null : Name(Qualifier).Display,
            Array.AsReadOnly(Aliases.Select(Name).DistinctBy(name => name.Key).Select(name => name.Display).ToArray()));
    }

    internal bool SameFields(MediaPerson other) => PersonId == other.PersonId && DisplayName == other.DisplayName
        && Qualifier == other.Qualifier && Aliases.SequenceEqual(other.Aliases);
}

internal sealed record MediaPersonAssignment(Guid PersonId, PrivateMediaTagTarget? Bound, LocalMediaTagTarget? Local);

internal sealed class MediaPersonSnapshot
{
    private readonly Dictionary<Guid, MediaPerson> _byId;
    private readonly ILookup<string, MediaPerson> _byName;
    private readonly HashSet<MediaPersonAssignment> _assigned;
    private readonly HashSet<(string, string?)> _ambiguousLabels;

    internal MediaPersonSnapshot(long revision, IEnumerable<MediaPerson> persons, IEnumerable<MediaPersonAssignment> assignments,
        LocalMediaRegistry registry)
    {
        Revision = revision;
        Persons = Array.AsReadOnly(persons.ToArray());
        Assignments = Array.AsReadOnly(assignments.ToArray());
        LocalRegistry = registry;
        _byId = Persons.ToDictionary(p => p.PersonId);
        _byName = Persons.SelectMany(person => person.Aliases.Prepend(person.DisplayName).Select(text => MediaPerson.Name(text).Key)
            .Distinct().Select(key => (key, person))).ToLookup(entry => entry.key, entry => entry.person, StringComparer.Ordinal);
        _assigned = Assignments.ToHashSet();
        _ambiguousLabels = Persons.GroupBy(LabelKey).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
    }

    internal long Revision { get; }
    internal IReadOnlyList<MediaPerson> Persons { get; }
    internal IReadOnlyList<MediaPersonAssignment> Assignments { get; }
    internal LocalMediaRegistry LocalRegistry { get; }
    internal MediaPerson? Find(Guid id) => _byId.GetValueOrDefault(id);
    internal IReadOnlyList<MediaPerson> Resolve(string? text) => PrivateTagName.TryCreate(text, out var name, out _)
        ? _byName[name!.Key].ToArray() : Array.Empty<MediaPerson>();
    private static (string, string?) LabelKey(MediaPerson p) =>
        (MediaPerson.Name(p.DisplayName).Key, p.Qualifier == null ? null : MediaPerson.Name(p.Qualifier).Key);

    internal string Label(MediaPerson person)
    {
        string label = person.Qualifier == null ? person.DisplayName : $"{person.DisplayName} ({person.Qualifier})";
        return _ambiguousLabels.Contains(LabelKey(person)) ? $"{label} [{person.PersonId:D}]" : label;
    }

    internal bool Carries(Guid id, MediaTagSubject subject) => subject switch
    {
        MediaTagSubject.Bound bound => _assigned.Contains(new(id, bound.Target, null)),
        MediaTagSubject.Local local when LocalRegistry.Resolve(local.Observation).Target is { } target
            && (local.Expected == null || local.Expected == target) => _assigned.Contains(new(id, null, target)),
        _ => false
    };
}

internal sealed record MediaPersonCommit(MediaPersonSnapshot Snapshot, IReadOnlyList<MediaPersonAssignment> Added,
    IReadOnlyList<MediaPersonAssignment> Removed, bool Changed)
{
    internal IReadOnlyList<MediaTagKeyHandover> Handovers { get; init; } = [];
}
