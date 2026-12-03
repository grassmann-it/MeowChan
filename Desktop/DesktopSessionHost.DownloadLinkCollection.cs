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
    internal Task<DownloadLinkTarget?[]> ReadDownloadLinkTargetsAsync(IReadOnlyList<string> urls, CancellationToken token) =>
        RunInteractiveAsync(nameof(ReadDownloadLinkTargetsAsync), string.Empty, async () =>
        {
            EnsureReady();
            var targets = new DownloadLinkTarget?[urls.Count];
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
                        targets[index] = new(archive.Uri.AbsoluteUri, _registry.FindAdmissionProvider(archive.Uri)?.NiceName
                            ?? archive.Uri.Host, archive.Board);
                        continue;
                    }
                    if (_registry.LookupDownloadLink(url) is not { } target) continue;
                    string? title = titles.GetValueOrDefault(target.Url);
                    if (title == null && archiveReadable && target.Id.Thread != null)
                    {
                        try
                        {
                            reader ??= await _content.OpenReaderAsync(token).ConfigureAwait(false);
                            title = (await reader.ReadThreadSummaryAsync(target.Id, token).ConfigureAwait(false))?.Title;
                        }
                        catch (Exception error) when (error is IOException or SqliteException or UnauthorizedAccessException)
                        {
                            // Routes remain usable when the optional local preview is unavailable.
                            archiveReadable = false;
                        }
                    }
                    targets[index] = new(target.Url, target.SourceName, target.Id.Board, title);
                }
            }
            finally
            {
                if (reader != null) await reader.DisposeAsync().ConfigureAwait(false);
            }
            return targets;
        }, captureAfter: false);
}
