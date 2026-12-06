using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed record ArtistOverviewRow(string Name, int MediaCount, MediaFilterTerm Filter)
{
    internal bool IsSource => Filter.Field == MediaFilterField.SourceCategory && Filter.Scope == "artist";
}

internal static class ArtistOverviewSession
{
    internal static IReadOnlyList<ArtistOverviewRow> Build(IReadOnlyList<MediaLibraryEntry> entries, MediaLibraryUserData userData,
        MediaContentBoundary boundary, MediaSourceTagIndex? sourceArtists, CancellationToken token)
    {
        IReadOnlyList<PrivateTagDefinition> definitions = userData.TagSnapshot?.TagsOfKind(PrivateTagKind.Artist) ?? [];
        IReadOnlySet<Guid>? artistIds = userData.TagSnapshot?.TagIdsOfKind(PrivateTagKind.Artist);
        Dictionary<TagId, TileCount> privateArtists = new();
        Dictionary<string, TileCount> providerArtists = new(StringComparer.Ordinal);
        foreach (MediaLibraryEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Presence != MediaLibraryPresence.Present || !boundary.Allows(entry)) continue;
            MediaLibraryByteIdentity? identity = MediaLibraryByteIdentity.Of(entry);
            if (artistIds is { Count: > 0 })
                foreach (Guid id in userData.TagsOf(entry))
                    if (artistIds.Contains(id)) Count(privateArtists, new TagId(id), identity);
            if (sourceArtists is not null)
                foreach (string artist in sourceArtists.TagsOf(entry))
                    Count(providerArtists, artist, identity);
        }

        IEnumerable<ArtistOverviewRow> owned = definitions.Select(tag => new ArtistOverviewRow(tag.Name.Display, privateArtists.GetValueOrDefault(tag.Id)?.Total ?? 0,
                MediaFilterTerm.Tag(tag.Id.Value)));
        IEnumerable<ArtistOverviewRow> source = providerArtists.Select(pair =>
            new ArtistOverviewRow(pair.Key, pair.Value.Total, MediaFilterTerm.SourceArtist(pair.Key)));
        return owned.Concat(source).OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.IsSource).ToArray();
    }

    private static void Count<TKey>(Dictionary<TKey, TileCount> counts, TKey key, MediaLibraryByteIdentity? identity) where TKey : notnull
    {
        if (!counts.TryGetValue(key, out TileCount? count)) counts.Add(key, count = new());
        count.Add(identity);
    }

    private sealed class TileCount
    {
        private HashSet<MediaLibraryByteIdentity>? _seen;
        internal int Total { get; private set; }

        internal void Add(MediaLibraryByteIdentity? identity)
        {
            if (identity is not { } key || (_seen ??= []).Add(key)) Total++;
        }
    }
}
