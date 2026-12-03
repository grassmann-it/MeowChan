using System.Threading;
using System.Threading.Tasks;
using MeowChan.Boards.Base;

namespace MeowChan;

public sealed partial class Registry
{
    internal sealed record DownloadLinkLookup(ResourceId Id, string Url, string SourceName);

    // Resolve only the declared routes and current ownership. No catalog, source or worker request is made.
    internal async Task<(AdmissionStatus Status, DownloadLinkLookup? Target)> LookupDownloadLinkAsync(string url, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AdmissionStatus status = Resolve(url, out Resource? resource);
            if (resource == null) return (status, null);
            if (_watches.TryGetValue(resource.Key, out Watch? watch) && !watch.Stopping)
                status = watch.Thread is BaseThread { ArchivesOnce: true }
                    ? AdmissionStatus.ArchiveOncePending : AdmissionStatus.AlreadyPresent;
            else if (_workResources.TryGetValue(resource.Key, out var saved) && HasUnfinishedArchive(saved))
                status = AdmissionStatus.ArchiveOncePending;
            var provider = resource.Thread?.Board.ImageBoard ?? resource.Board!.ImageBoard;
            return (status, new(new ResourceId(resource.Key.Source, resource.Key.Board, resource.Key.Thread),
                resource.Url, provider.NiceName));
        }
        finally { _gate.Release(); }
    }
}
