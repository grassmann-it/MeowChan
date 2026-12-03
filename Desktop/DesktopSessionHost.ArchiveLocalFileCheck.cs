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
            return await ArchiveLocalFileCheck.RunAsync(catalog, scope, GetThreadWorkSnapshots(), progress,
                lifetime.Token, _profileLease.EnsureDirectoryIdentity).ConfigureAwait(false);
        }, captureAfter: false);
}
