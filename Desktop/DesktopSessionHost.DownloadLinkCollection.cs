using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using Microsoft.Data.Sqlite;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal Task<DownloadLinkResolution?[]> ReadDownloadLinkTargetsAsync(IReadOnlyList<string> urls, CancellationToken token) =>
        RunInteractiveAsync(nameof(ReadDownloadLinkTargetsAsync), string.Empty, async () =>
        {
            EnsureReady();
            var targets = new DownloadLinkResolution?[urls.Count];
            Dictionary<string, string> titles = Projection.View.Threads
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Snapshot.Title))
                .ToDictionary(entry => entry.Snapshot.Url, entry => entry.Snapshot.Title, StringComparer.Ordinal);
            ArchiveReader? reader = null;
            bool archiveReadable = true;
            try
            {
                for (int index = 0; index < urls.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    string url = urls[index];
                    if (FindBoardArchive(url) is { } archive)
                    {
                        targets[index] = new(DownloadLinkState.Ready, new(archive.Uri.AbsoluteUri,
                            _registry.FindAdmissionProvider(archive.Uri)?.NiceName ?? archive.Uri.Host, archive.Board));
                        continue;
                    }
                    (AdmissionStatus status, Registry.DownloadLinkLookup? target) = await _registry
                        .LookupDownloadLinkAsync(url, token).ConfigureAwait(false);
                    if (target == null)
                    {
                        targets[index] = new(status == AdmissionStatus.Invalid ? DownloadLinkState.Invalid : DownloadLinkState.Unsupported);
                        continue;
                    }
                    string? title = titles.GetValueOrDefault(target.Url);
                    if (title == null && archiveReadable && target.Id.Thread != null)
                    {
                        try
                        {
                            reader ??= await OpenArchiveReaderAsync(token).ConfigureAwait(false);
                            title = (await reader.ReadThreadSummaryAsync(target.Id, token).ConfigureAwait(false))?.Title;
                        }
                        catch (Exception error) when (error is IOException or SqliteException or UnauthorizedAccessException)
                        {
                            // Routes remain usable when the optional local preview is unavailable.
                            archiveReadable = false;
                        }
                    }
                    DownloadLinkState state = status switch
                    {
                        AdmissionStatus.AlreadyPresent => DownloadLinkState.AlreadyWatching,
                        AdmissionStatus.ArchiveOncePending => DownloadLinkState.ArchiveOncePending,
                        _ => DownloadLinkState.Ready
                    };
                    targets[index] = new(state, new(target.Url, target.SourceName, target.Id.Board, title));
                }
            }
            finally
            {
                if (reader != null) await reader.DisposeAsync().ConfigureAwait(false);
            }
            return targets;
        }, captureAfter: false);
}
