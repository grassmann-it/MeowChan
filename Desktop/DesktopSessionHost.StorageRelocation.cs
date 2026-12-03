using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private volatile StorageRelocationService? _storageRelocation;

    internal StorageRelocationService? StorageRelocation => State == DesktopSessionState.Ready
        ? _storageRelocation : null;

    private async Task PrepareStorageRelocationAsync(ProfileAdmissionToken admission, CancellationToken token)
    {
        if (_registry.StorageRelocationWorkStore is not { } work || _registry.BooruCatalog is not { } booru) return;
        _storageRelocation = new StorageRelocationService(_profileLease, _content.Catalog, work, booru, ManualImportStore,
            _downloadQueue, () => Volatile.Read(ref _confirmedConfig).DownloadPath,
            () => (long)Volatile.Read(ref _confirmedConfig).MinimumFreeSpaceGiB * 1024 * 1024 * 1024,
            persons: EnsureMediaPersonStore(), onPersonsSwitched: AdoptRelocatedMediaPersons,
            privateTags: EnsurePrivateTagStore(), tagQueue: TagQueue,
            onPrivateTagsSwitched: AdoptRelocatedPrivateTags, onTagQueueSwitched: AdoptRelocatedTagQueue,
            confirmedRoot: () => ConfirmedDownloadRoot);
        await _storageRelocation.RecoverAtStartupAsync(admission, token).ConfigureAwait(false);
    }
}
