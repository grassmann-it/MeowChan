using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    internal async Task<IReadOnlyList<ArtistOverviewRow>> ReadArtistOverviewAsync(CancellationToken token)
    {
        await ActivateAsync().WaitAsync(token);
        if (_snapshot is not { } snapshot || _failed) throw new InvalidDataException();
        MediaLibraryUserData userData = _userData;
        return await Task.Run<IReadOnlyList<ArtistOverviewRow>>(() =>
        {
            var profile = ReadContentProfile?.Invoke();
            BooruCatalogSnapshot? catalog = ReadBooruCatalog?.Invoke();
            MediaContentBoundary boundary = new(profile?.Filter, () => catalog);
            var artists = catalog is null ? null : _sourceArtistCache.For(catalog);
            var rows = ArtistOverviewSession.Build(snapshot.Entries, userData, boundary, artists, token);
            if (!MediaContentBoundary.SameRules(profile, ReadContentProfile?.Invoke())) throw new InvalidDataException();
            return rows;
        }, token);
    }

    internal void ShowArtistInMedia(MediaFilterTerm term)
    {
        if (!_lifetime.IsCancellationRequested) ApplyFilterTerms([term], ArchiveTagMatch.All);
    }
}
