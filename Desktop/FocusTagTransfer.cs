using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>Tracks own media tags added during the preceding visit in a focus tagging walk.</summary>
internal sealed class FocusTagTransfer
{
    private Visit? _current;
    private Source? _previous;

    internal GalleryEntryKey? SourceEntry => _previous?.Entry;

    internal void Show(GalleryEntryKey entry, MediaTagSubject? subject, PrivateTagStoreSnapshot? snapshot)
    {
        if (subject != null) subject = MediaTagSubjects.Freeze(subject, snapshot);
        if (_current is { } current && current.Entry == entry && SameOccurrence(current.Subject, subject))
        {
            if (current.Baseline == null && subject != null && snapshot != null)
                _current = BeginVisit(entry, subject, snapshot);
            return;
        }

        _previous = null;
        if (_current is { Subject: { } source, Baseline: { } baseline } departed && departed.Entry != entry
            && subject != null && !SameOccurrence(source, subject) && snapshot != null)
        {
            source = MediaTagSubjects.Freeze(source, snapshot);
            HashSet<TagId> added = snapshot.TagsOf(source).Select(tag => tag.Id).Where(id => !baseline.Contains(id)).ToHashSet();
            if (added.Count > 0) _previous = new Source(departed.Entry, source, added);
        }

        _current = BeginVisit(entry, subject, snapshot);
    }

    internal IReadOnlyList<PrivateTagDefinition> Offer(PrivateTagStoreSnapshot? snapshot)
    {
        if (_previous is not { } previous || snapshot == null) return Array.Empty<PrivateTagDefinition>();
        if (previous.Subject is MediaTagSubject.Local { Expected: { } expected } local
            && snapshot.ResolveLocal(local.Observation).Target != expected)
            return Array.Empty<PrivateTagDefinition>();
        return snapshot.TagsOf(previous.Subject).Where(tag => previous.Added.Contains(tag.Id)).ToArray();
    }

    internal void RetainEntries(IReadOnlySet<GalleryEntryKey> entries)
    {
        if (_current is { } current && !entries.Contains(current.Entry))
            _current = null;
        if (_current == null || _previous is { } previous && !entries.Contains(previous.Entry))
            _previous = null;
    }

    internal void RetainSource(MediaTagSubject? subject, PrivateTagStoreSnapshot? snapshot)
    {
        if (_previous is not { } previous) return;
        if (subject != null) subject = MediaTagSubjects.Freeze(subject, snapshot);
        if (!SameOccurrence(previous.Subject, subject)) _previous = null;
    }

    private static Visit BeginVisit(GalleryEntryKey entry, MediaTagSubject? subject, PrivateTagStoreSnapshot? snapshot) =>
        new(entry, subject, subject == null ? null : snapshot?.TagsOf(subject).Select(tag => tag.Id).ToHashSet());

    private static bool SameOccurrence(MediaTagSubject? first, MediaTagSubject? second) =>
        (first, second) switch
        {
            (MediaTagSubject.Local a, MediaTagSubject.Local b) => a.Observation == b.Observation
                && (a.Expected == null || b.Expected == null || a.Expected == b.Expected),
            _ => first == second
        };

    private sealed record Visit(GalleryEntryKey Entry, MediaTagSubject? Subject, HashSet<TagId>? Baseline);
    private sealed record Source(GalleryEntryKey Entry, MediaTagSubject Subject, HashSet<TagId> Added);
}
