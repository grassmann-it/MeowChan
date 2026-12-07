using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Rules;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan;

public partial class MainWindow
{
    private static readonly StringComparer InspectorDirectoryComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly record struct InspectorThreadInfoKey(InspectorThreadStamp Thread, bool IncludePosts, ReaderSpoilerMode Spoilers);
    private InspectorThreadInfoKey? _inspectorThreadInfoKey;
    private CancellationTokenSource? _inspectorThreadInfoRead;
    private ArchivedThreadFacts? _inspectorThreadFacts;
    private double? _inspectorStoredBytes;
    private string? _inspectorOpeningExcerpt;

    private void RefreshInspectorThreadInfo(ThreadRow? row)
    {
        InspectorThreadInfo.IsVisible = row != null;
        if (row == null)
        {
            ClearInspectorThreadInfo();
            InspectorInfoExcerptSection.IsVisible = false;
            InspectorInfoExcerpt.Text = null;
            return;
        }

        ThreadSnapshot snapshot = row.Snapshot;
        InspectorInfoBoard.Text = row.SourceBoard;
        InspectorInfoLastCheck.Text = TimestampText.Detail(snapshot.LastCheckAtUtc) ?? "—";
        InspectorInfoNextCheck.Text = row.NextCheckText.Length == 0 ? "—" : TimestampText.Detail(snapshot.NextCheckAtUtc) ?? "—";
        InspectorInfoInterval.Text = snapshot.Content != null && _config.GetAdaptiveRecheckSettings() is { } interval
            ? Texts.T("detail.infoAdaptiveInterval", interval.Minimum.TotalSeconds, FormatSeconds(interval.Maximum.TotalSeconds))
            : FormatSeconds(_config.RecheckTimer);
        InspectorInfoRulesSummary.Text = FormatInspectorRules(snapshot.Id);
        bool includePosts = InspectorPostFiltersReady && !BooruMediaIdentity.IsProviderNamespace(snapshot.Id)
            && !InspectorPostFilters.AppliesTo(snapshot.Id);
        InspectorInfoCapture.Text = snapshot.Content is { } content
            ? Texts.T(content.CaptureEnabled ? "readerThreadInfo.capture.on" : "readerThreadInfo.capture.off") : "—";
        InspectorThreadInfoKey key = new(new(new(row.WatchId, snapshot.Id, snapshot.Content?.CaptureRevision),
            snapshot.DownloadDirectory, row.CompletedMedia, snapshot.CompletedMedia), includePosts, ReaderSettingsPreferences.Spoilers(_config));
        if (_inspectorThreadInfoKey != key)
        {
            if (_inspectorThreadInfoKey?.Thread.Watch != row.WatchId) InspectorInfoBody.Offset = default;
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
        string? excerpt = null;
        try
        {
            await using (ArchiveReader reader = await _session.OpenArchiveReaderAsync(token))
                facts = await reader.ReadThreadFactsAsync(key.Thread.Thread, key.IncludePosts, token);
            string[] directories = facts.MediaDirectories.Append(key.Thread.Directory)
                .Where(path => !string.IsNullOrWhiteSpace(path)).Select(Path.GetFullPath).Distinct(InspectorDirectoryComparer).ToArray();
            string? html = facts.OpeningHtml;
            bytes = await Task.Run(async () =>
            {
                excerpt = ArchivePage.ShortenText(InspectorPostProjection.VisibleText(html, key.Spoilers), 4, 480);
                return await ReadInspectorStoredBytesAsync(directories, key.Thread.Saved, token).ConfigureAwait(false);
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException or FormatException or ArgumentException)
        {
            Serilog.Log.Debug("Could not read the Downloads thread info ({FailureType}).", error.GetType().Name);
        }
        if (token.IsCancellationRequested || _isClosing || _inspectorThreadInfoKey != key) return;
        _inspectorThreadFacts = facts;
        _inspectorStoredBytes = bytes;
        _inspectorOpeningExcerpt = excerpt;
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
        ArchivedThreadFacts? facts = _inspectorThreadInfoKey is { IncludePosts: true } ? _inspectorThreadFacts : null;
        InspectorInfoCounts.Text = Texts.T("detail.infoCountsValue", FormatCount(facts?.PostCount), knownMedia, FormatCount(facts?.ReplyCount));
        InspectorInfoStorage.Text = _inspectorStoredBytes switch
        {
            null => "—",
            < 1024 => (_inspectorStoredBytes.Value / 1024).ToString("0.###", Texts.Culture) + " KiB",
            double bytes => SizeText.FormatScaled(bytes, fixedMebibytes: false)
        };
        InspectorInfoExcerpt.Text = _inspectorOpeningExcerpt;
        InspectorInfoExcerptSection.IsVisible = !string.IsNullOrWhiteSpace(_inspectorOpeningExcerpt);

        static string FormatCount(int? count) => count?.ToString("N0", Texts.Culture) ?? "—";
    }

    private static string FormatSeconds(double seconds) =>
        Texts.T("perf.duration.seconds", seconds.ToString("N0", Texts.Culture));

    private string FormatInspectorRules(ResourceId id)
    {
        if (id.Thread is not { } thread) return "—";
        EffectiveMediaRule rule = _session.ResolveRules(MediaRuleScope.ForThread(id.Source, id.Board, thread));
        string? activeFilter = rule.ImageFilter.Mode == MediaImageFilterMode.Plugin
            ? Texts.T("rules.overview.filter", rule.ImageFilter.FilterKey) : null;
        return string.Join(" · ", new[] { RulesOverviewModel.TypesChip(rule.Types),
            RulesOverviewModel.SizeChip(rule.SizeLimit), activeFilter }.OfType<string>());
    }

    private void OnInspectorInfoRulesClick(object? sender, RoutedEventArgs e)
    {
        if (CaptureInspectorMenuSelection() is { Target.WatchIds.Length: 1 } selection)
            EditFrozenRules(selection.Target.Lead);
    }

    private void OnInspectorInfoWatchSettingsClick(object? sender, RoutedEventArgs e) => ShowSettingsAt(SettingsFieldId.RecheckTimer);

    private void ClearInspectorThreadInfo()
    {
        _inspectorThreadInfoRead?.Cancel();
        _inspectorThreadInfoRead?.Dispose();
        _inspectorThreadInfoRead = null;
        _inspectorThreadInfoKey = null;
        _inspectorThreadFacts = null;
        _inspectorStoredBytes = null;
        _inspectorOpeningExcerpt = null;
    }
}
