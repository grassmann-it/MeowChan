using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MeowChan.FolderSources;
using MeowChan.Gallery;

namespace MeowChan;

// P53-PERF-V6 / P-061: a change of the folder sources alone (new files of a scan, a digest batch of the background hasher) patches the
// folder files of the shown index instead of building the whole index again. Archived threads, provider and import media are not read;
// only the shadow catalog is projected again, and only its new or changed rows become new entries (FolderSourceProjectionCache).
public sealed partial class MediaPage
{
    private readonly FolderSourceProjectionCache _folderProjection = new();

    /// <summary>How often a folder change was applied as a patch instead of a full build; lets a test see the delta path.</summary>
    internal int FolderPatchCount { get; private set; }

    /// <summary>
    /// Brings the folder files of the index up to date after the folder sources changed. Falls back to a full build when there is
    /// nothing to patch yet (no index, a build running) or the catalog cannot be read.
    /// </summary>
    internal Task RefreshFolderSourcesAsync()
    {
        if (_lifetime.IsCancellationRequested) return Task.CompletedTask;
        if (_building != null || _snapshot is not { } current || ReadFolderSources is not { } read) return RebuildAsync();
        return BuildTask = PatchFolderSourcesAsync(current, read);
    }

    private async Task PatchFolderSourcesAsync(MediaLibrarySnapshot current, Func<FolderSourceCatalogSnapshot?> read)
    {
        MediaLibrarySnapshot? patched;
        try
        {
            patched = await Task.Run(() =>
            {
                FolderSourceCatalogSnapshot? catalog = read();
                if (catalog == null) return null;
                IReadOnlyList<MediaLibraryEntry> folders = _folderProjection.EntriesOf(catalog, _lifetime, _manifests.Reservations);
                return MediaLibraryIndexBuilder.WithFolderSources(current, folders);
            }, _lifetime);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
        // A build started meanwhile (or another patch) owns the newer state; it reads the catalog itself.
        if (_lifetime.IsCancellationRequested || SourcesOutdated || _building != null || !ReferenceEquals(_snapshot, current)) return;
        if (patched == null) { await RebuildAsync(); return; }
        if (ReferenceEquals(patched, current)) return;
        FolderPatchCount++;
        SetSnapshot(patched);
        Present(keepView: true);
        // Folder files are never saved in the index cache, so there is nothing to write; new videos still get their sound checked.
        StartAudioProbe(patched);
    }
}
