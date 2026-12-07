using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan;

public partial class MainWindow
{
    private static readonly StringComparer InspectorDirectoryComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly record struct InspectorThreadInfoKey(InspectorThreadStamp Thread, bool IncludePosts);
    private InspectorThreadInfoKey? _inspectorThreadInfoKey;
    private CancellationTokenSource? _inspectorThreadInfoRead;
    private ArchivedThreadFacts? _inspectorThreadFacts;
    private double? _inspectorStoredBytes;

    private void RefreshInspectorThreadInfo(ThreadRow? row)
    {
        InspectorThreadInfo.IsVisible = row != null;
        if (row == null)
        {
            ClearInspectorThreadInfo();
            return;
        }

        ThreadSnapshot snapshot = row.Snapshot;
        InspectorInfoBoard.Text = row.SourceBoard;
        InspectorInfoLastCheck.Text = TimestampText.Detail(snapshot.LastCheckAtUtc) ?? "—";
        InspectorInfoNextCheck.Text = row.NextCheckText.Length == 0 ? "—" : TimestampText.Detail(snapshot.NextCheckAtUtc) ?? "—";
        bool includePosts = InspectorPostFiltersReady && !BooruMediaIdentity.IsProviderNamespace(snapshot.Id)
            && !InspectorPostFilters.AppliesTo(snapshot.Id);
        InspectorThreadInfoKey key = new(new(new(row.WatchId, snapshot.Id, snapshot.Content?.CaptureRevision),
            snapshot.DownloadDirectory, row.CompletedMedia, snapshot.CompletedMedia), includePosts);
        if (_inspectorThreadInfoKey != key)
        {
            ClearInspectorThreadInfo();
            _inspectorThreadInfoKey = key;
            _inspectorThreadInfoRead = new CancellationTokenSource();
            CancellationToken token = _inspectorThreadInfoRead.Token;
            OpenActions.Start(() => ReadInspectorThreadInfoAsync(key, token), "inspector.thread-info");
        }
        ApplyInspectorThreadFacts(row.KnownMedia);
    }

    private async Task ReadInspectorThreadInfoAsync(InspectorThreadInfoKey key, CancellationToken token)
    {
        ArchivedThreadFacts? facts = null;
        double? bytes = null;
        try
        {
            await using (ArchiveReader reader = await _session.OpenArchiveReaderAsync(token))
                facts = await reader.ReadThreadFactsAsync(key.Thread.Thread, key.IncludePosts, token);
            string directory = key.Thread.Directory;
            string[] directories = facts.MediaDirectories.Append(directory)
                .Where(path => !string.IsNullOrWhiteSpace(path)).Select(Path.GetFullPath).Distinct(InspectorDirectoryComparer).ToArray();
            bytes = await Task.Run(() => ReadInspectorStoredBytesAsync(directories, key.Thread.Saved, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException or FormatException or ArgumentException)
        {
            Serilog.Log.Debug("Could not read the Downloads thread info ({FailureType}).", error.GetType().Name);
        }
        if (token.IsCancellationRequested || _isClosing || _inspectorThreadInfoKey != key) return;
        _inspectorThreadFacts = facts;
        _inspectorStoredBytes = bytes;
        if (GetWorkspaceSelection() is ThreadRow row && row.WatchId == key.Thread.Watch)
            ApplyInspectorThreadFacts(row.KnownMedia);
    }

    private static async Task<double?> ReadInspectorStoredBytesAsync(string[] directories, int saved, CancellationToken token)
    {
        InspectorManifestSet set = await InspectorThreadReads.ReadManifestSetAsync(directories, null,
            (directory, _, cancellation) => MediaAssetReader.OpenForBudgetedPreviewAsync(directory, cancellation), token).ConfigureAwait(false);
        if (set.Failure != null || set.Manifests.Any(manifest => manifest.Status == MediaManifestStatus.Corrupt)) return null;
        if (saved > 0 && !set.Manifests.Any(manifest => manifest.Status == MediaManifestStatus.Available)) return null;

        double bytes = 0;
        foreach (MediaAssetSnapshot manifest in set.Manifests)
            for (int offset = 0; offset < manifest.Count; offset += 500)
            {
                token.ThrowIfCancellationRequested();
                foreach (MediaAssetReference asset in manifest.GetPage(offset, 500))
                    bytes += asset.Length;
            }
        return bytes;
    }

    private void ApplyInspectorThreadFacts(int knownMedia)
    {
        InspectorInfoCreated.Text = TimestampText.Detail(_inspectorThreadFacts?.CreatedAt) ?? "—";
        InspectorInfoLastPost.Text = TimestampText.Detail(_inspectorThreadFacts?.LastPostAt) ?? "—";
        string posts = _inspectorThreadInfoKey is { IncludePosts: true }
            ? _inspectorThreadFacts?.PostCount.ToString("N0", Texts.Culture) ?? "—" : "—";
        InspectorInfoCounts.Text = Texts.T("detail.infoCountsValue", posts, knownMedia);
        InspectorInfoStorage.Text = _inspectorStoredBytes is double bytes ? SizeText.FormatScaled(bytes, fixedMebibytes: false) : "—";
    }

    private void ClearInspectorThreadInfo()
    {
        _inspectorThreadInfoRead?.Cancel();
        _inspectorThreadInfoRead?.Dispose();
        _inspectorThreadInfoRead = null;
        _inspectorThreadInfoKey = null;
        _inspectorThreadFacts = null;
        _inspectorStoredBytes = null;
    }
}
