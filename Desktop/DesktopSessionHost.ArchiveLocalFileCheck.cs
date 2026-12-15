using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal Task<ArchiveLocalFileCheckResult> CheckArchiveLocalFilesAsync(ResourceId scope,
        IProgress<int>? progress, CancellationToken token) =>
        RunInteractiveAsync(nameof(CheckArchiveLocalFilesAsync), "archive", async () =>
        {
            EnsureReady();
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _startupCancellation.Token);
            _profileLease.EnsureDirectoryIdentity();
            ArchiveReader reader;
            try { reader = await OpenArchiveReaderAsync(lifetime.Token).ConfigureAwait(false); }
            catch (FileNotFoundException) { return ArchiveLocalFileCheckResult.Empty; }
            await using var catalog = reader;
            var journal = _registry.StorageRelocationWorkStore;
            using var reads = _downloadQueue.MeasureVerificationReads();
            return await ArchiveLocalFileCheck.RunAsync(catalog, scope, journal == null ? GetThreadWorkSnapshots() : [], progress,
                lifetime.Token, _profileLease.EnsureDirectoryIdentity,
                readReceipts: journal == null ? null : journal.ReadCompletedArchiveReceipts).ConfigureAwait(false);
        }, captureAfter: false);
}
