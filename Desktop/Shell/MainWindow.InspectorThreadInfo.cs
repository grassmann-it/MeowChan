using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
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
        InspectorInfoWatchCard.IsVisible = row != null;
        if (row == null)
        {
            ClearInspectorThreadInfo();
            SetInspectorInfoMetric(InspectorInfoLastCheck, null);
            SetInspectorInfoMetric(InspectorInfoNextCheck, null);
            ApplyInspectorThreadFacts(null);
            return;
        }

        ThreadSnapshot snapshot = row.Snapshot;
        SetInspectorInfoMetric(InspectorInfoLastCheck, TimestampText.Detail(snapshot.LastCheckAtUtc));
        SetInspectorInfoMetric(InspectorInfoNextCheck, row.NextCheckText.Length == 0 ? null : TimestampText.Detail(snapshot.NextCheckAtUtc));
        SetInspectorInfoFact(InspectorInfoInterval, snapshot.Content != null && _config.GetAdaptiveRecheckSettings() is { } interval
            ? Texts.T("detail.infoAdaptiveInterval", interval.Minimum.TotalSeconds, FormatSeconds(interval.Maximum.TotalSeconds))
            : FormatSeconds(_config.RecheckTimer));
        SetInspectorInfoFact(InspectorInfoRulesSummary, FormatInspectorRules(snapshot.Id));
        bool includePosts = CanIncludeInspectorInfoPosts(snapshot.Id);
        SetInspectorInfoFact(InspectorInfoCapture, snapshot.Content is { } content
            ? Texts.T(content.CaptureEnabled ? "readerThreadInfo.capture.on" : "readerThreadInfo.capture.off") : null);
        InspectorThreadInfoKey key = new(new(new(row.WatchId, snapshot.Id, snapshot.Content?.CaptureRevision),
            snapshot.DownloadDirectory, row.CompletedMedia, snapshot.CompletedMedia), includePosts, ReaderSettingsPreferences.Spoilers(_config));
        bool changed = _inspectorThreadInfoKey != key;
        if (changed)
        {
            if (_inspectorThreadInfoKey?.Thread.Watch != row.WatchId) InspectorInfoBody.Offset = default;
            ClearInspectorThreadInfo();
            _inspectorThreadInfoKey = key;
        }
        ApplyInspectorThreadFacts(row.KnownMedia);
        if (!changed) return;
        _inspectorThreadInfoRead = new CancellationTokenSource();
        CancellationToken token = _inspectorThreadInfoRead.Token;
        OpenActions.Start(() => ReadInspectorThreadInfoAsync(key, token), "inspector.thread-info");
    }

    private bool CanIncludeInspectorInfoPosts(ResourceId id) => InspectorPostFiltersReady
        && !BooruMediaIdentity.IsProviderNamespace(id) && !InspectorPostFilters.AppliesTo(id);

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
        if (token.IsCancellationRequested || _isClosing || _inspectorThreadInfoKey != key
            || key.IncludePosts != CanIncludeInspectorInfoPosts(key.Thread.Thread)
            || key.Spoilers != ReaderSettingsPreferences.Spoilers(_config)) return;
        _inspectorThreadFacts = facts;
        _inspectorStoredBytes = bytes;
        _inspectorOpeningExcerpt = excerpt;
        // A sliced Downloads row update can temporarily withhold the selection. Its final refresh will apply the same facts.
        if (GetWorkspaceSelection() is ThreadRow row && row.WatchId == key.Thread.Watch && row.Snapshot.Id == key.Thread.Thread)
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

    private void ApplyInspectorThreadFacts(int? knownMedia)
    {
        ArchivedThreadFacts? facts = _inspectorThreadInfoKey is { IncludePosts: true } ? _inspectorThreadFacts : null;
        SetInspectorInfoFact(InspectorInfoCreated, TimestampText.Detail(facts?.CreatedAt));
        SetInspectorInfoFact(InspectorInfoLastPost, TimestampText.Detail(facts?.LastPostAt));
        SetInspectorInfoMetric(InspectorInfoPosts, FormatCount(facts?.PostCount));
        SetInspectorInfoMetric(InspectorInfoMedia, FormatCount(knownMedia));
        SetInspectorInfoMetric(InspectorInfoStorage, _inspectorStoredBytes switch
        {
            double bytes when bytes < 1024 => (bytes / 1024).ToString("0.###", Texts.Culture) + " KiB",
            double bytes => SizeText.FormatScaled(bytes, fixedMebibytes: false),
            _ => null
        });
        InspectorInfoExcerpt.Text = _inspectorOpeningExcerpt;
        InspectorInfoExcerptSection.IsVisible = !string.IsNullOrWhiteSpace(_inspectorOpeningExcerpt);
        UpdateInspectorInfoMetricsLayout();
        UpdateInspectorInfoSectionsLayout();

        static string? FormatCount(int? count) => count?.ToString("N0", Texts.Culture);
    }

    private static void SetInspectorInfoMetric(TextBlock value, string? text) =>
        SetInspectorInfoValue((Control)value.Parent!.Parent!, value, text);

    private static void SetInspectorInfoFact(TextBlock value, string? text) =>
        SetInspectorInfoValue((Control)value.Parent!, value, text);

    private static void SetInspectorInfoValue(Control container, TextBlock value, string? text)
    {
        SetInspectorText(value, text);
        SetInspectorTip(value, text);
        container.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private static string FormatSeconds(double seconds) =>
        Texts.T("perf.duration.seconds", seconds.ToString("N0", Texts.Culture));

    private string? FormatInspectorRules(ResourceId id)
    {
        if (id.Thread is not { } thread) return null;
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

    /// <summary>The Posts and Media counts open their tab: the mini reader or the media tiles of this thread.</summary>
    private void OnInspectorInfoTileClick(object? sender, RoutedEventArgs e)
    {
        InspectorPreviewTabs.SelectedItem = ReferenceEquals(sender, InspectorInfoMediaTile) ? InspectorMediaTab : InspectorPostTab;
        FocusInspectorPreviewTabs();
    }

    private void OnInspectorInfoOpenPostClick(object? sender, RoutedEventArgs e) =>
        OpenActions.Start(OpenInspectorOriginalPostAsync, "inspector.read-opening-post");

    private async Task OpenInspectorOriginalPostAsync()
    {
        if (_inspectorThreadInfoKey is not { IncludePosts: true } key || _inspectorThreadInfoRead is not { } read
            || CaptureDownloadMenu(false) is not { Threads.Length: 1 } target
            || target.LeadWatch != key.Thread.Watch || target.Lead != key.Thread.Thread) return;

        CancellationToken token = read.Token;
        var filters = InspectorPostFilters;
        bool FiltersCurrent() => ReferenceEquals(filters, InspectorPostFilters) && CanIncludeInspectorInfoPosts(key.Thread.Thread)
            && AllowsInspectorThread(key.Thread.Thread) && key.Spoilers == ReaderSettingsPreferences.Spoilers(_config);
        bool Current() => !token.IsCancellationRequested && CanShowInspectorPreviews()
            && InspectorInfoOpenPost.IsEffectivelyVisible && _inspectorThreadInfoKey == key && FiltersCurrent()
            && SingleSelectedThread() is { } row && row.WatchId == key.Thread.Watch && row.Snapshot.Id == key.Thread.Thread
            && InspectorLocalActionReason(row) == null;

        if (!Current()) return;
        ArchivedThreadView? thread = await ReadInspectorArchiveThreadAsync(key.Thread.Thread, token);
        if (!Current() || thread == null || ArchivePresentation.OpeningPostId(thread) is not { } post) return;
        await ArchivePage.OpenReaderAtPostAsync(thread, post, () =>
        {
            OpenLargeReader(InspectorInfoOpenPost, target.Scope);
            return _largeReaderOpen;
        }, FiltersCurrent);
    }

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
