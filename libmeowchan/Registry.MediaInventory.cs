using System;
using System.Threading;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan;

public sealed partial class Registry
{
    internal bool IsChanInventoryInactive(string url)
    {
        if (!Volatile.Read(ref _workCacheByUrl).TryGetValue(url, out var work)) return true;
        IThread? owner = null;
        lock (_state)
        {
            foreach (var watch in _watches.Values)
                if (!watch.Stopping && watch.Thread is { } thread
                    && string.Equals(thread.ThreadUri.AbsoluteUri, url, StringComparison.Ordinal))
                { owner = thread; break; }
        }
        return owner == null || !DownloadQueue.CanRenewWatchedMedia(owner, work.Intent, work.Source,
            work.ArchiveOnce, work.EndObservedAt != null);
    }
}
