using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using MeowChan.Admission;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private bool _admissionBatchCanceled;
    private async Task<BoardAdmissionSelection?> SelectBoardAdmissionsAsync(IReadOnlyList<string> urls, bool forceWizard = false,
        ExternalUrlAdmission? external = null)
    {
        if (urls.Count == 0) return new(new Dictionary<string, BoardAdmissionPolicy>(), !_config.ShowBoardAdmissionWizard);
        if (!_config.ShowBoardAdmissionWizard && !forceWizard)
            return DirectBoardAdmissions(urls, _session.GetBoardAdmissionPolicy, _config.BoardWatcherIntervalMinutes);
        using var dialog = new BoardAdmissionWindow(urls, _session.GetBoardAdmissionPolicy, _session.PreviewBoardAdmissionAsync,
            _config.ShowBoardAdmissionWizard, ConfiguredWorkView, _session.ReadBoardTitleSuggestionsAsync, alreadyWatching: forceWizard,
            defaultWatcherInterval: _config.BoardWatcherIntervalMinutes, allowPreferenceChange: external == null);
        CancellationToken token = external?.Token ?? default;
        using var dismissal = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) dialog.Close();
        }));
        token.ThrowIfCancellationRequested();
        return await dialog.ShowDialog<BoardAdmissionSelection?>(this);
    }

    internal static BoardAdmissionSelection DirectBoardAdmissions(IEnumerable<string> urls, Func<string, BoardAdmissionPolicy> readPolicy,
        int? defaultWatcherInterval = null)
        => new(urls.Distinct(StringComparer.Ordinal).ToDictionary(url => url, url =>
        {
            BoardAdmissionPolicy saved = readPolicy(url);
            int? interval = ReferenceEquals(saved, BoardAdmissionPolicy.All) ? defaultWatcherInterval : saved.WatcherIntervalMinutes;
            return new BoardAdmissionPolicy(Array.Empty<ThreadTextRule>(), saved.Exceptions, saved.WatcherName, interval);
        }, StringComparer.Ordinal), true);

    private async Task<bool> SubmitAdmissionBatchAsync(string? input, InlineExperimentalAdmissions? inline, ExternalUrlAdmission? external)
    {
        _admissionBatchCanceled = false;
        _admissionBooruOpened = false;
        _admissionArchiveOpened = false;
        _admissionDisabledSourceOffered = false;
        IReadOnlyList<string> entries;
        CancellationToken token = external?.Token ?? default;
        if (external != null) entries = external.Urls;
        else
        {
            var pasted = new List<string>();
            await AddInput.SubmitAsync(input, ReadClipboardAsync, url => { pasted.Add(url); return Task.CompletedTask; });
            entries = pasted;
        }
        if (_isClosing) return false;
        var disabledSources = new Dictionary<int, DisabledSourceMatch>();
        for (int index = 0; index < entries.Count; index++)
        {
            if (FindInlineDisabledSource(entries[index]) is { IsExperimental: false } disabled)
                disabledSources.Add(index, disabled);
        }
        if (disabledSources.Count > 0 && external == null)
        {
            _admissionDisabledSourceOffered = true;
            DisabledSourceMatch first = disabledSources.First().Value;
            string pending = !string.IsNullOrWhiteSpace(input) && disabledSources.Count == entries.Count
                ? input : string.Join(Environment.NewLine, disabledSources.Keys.Select(index => entries[index]));
            ShowDownloadsDisabledSourceBar(first, pending, sticky: true);
            if (disabledSources.Count == entries.Count)
                return false;
        }
        // Booru addresses are read as text first: they never reach the chan registry, its logs or the board dialog.
        IReadOnlyDictionary<int, BooruSourceAddress> booru = RecognizeBooruAddresses(entries, disabledSources.Keys);
        IReadOnlyDictionary<int, string> skipped = await FilterExperimentalAdmissionsAsync(entries,
            booru.Keys.Concat(disabledSources.Keys), inline, external);
        var boardUrls = new HashSet<string>(StringComparer.Ordinal);
        var archives = new Dictionary<int, BoardArchiveLocation>();
        for (int index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (_isClosing) throw new OperationCanceledException();
            if (skipped.ContainsKey(index) || booru.ContainsKey(index) || disabledSources.ContainsKey(index)) continue;
            if (_session.FindBoardArchive(entries[index]) is { } archive)
            {
                archives.Add(index, archive);
                continue;
            }
            // Sequential reads keep a large paste within the finite host admission budget.
            if (await _session.ClassifyAdmissionAsync(entries[index]) is { IsBoard: true, AlreadyWatching: false } target)
                boardUrls.Add(target.Url);
        }
        string[] boards = boardUrls.ToArray();
        BoardAdmissionSelection? selection = await SelectBoardAdmissionsAsync(boards, external: external);
        token.ThrowIfCancellationRequested();
        if (selection == null || _isClosing)
        {
            foreach (var item in skipped.OrderBy(item => item.Key))
                _admissionResults.Add(new AdmissionFeedback(entries[item.Key], null, item.Value, Skipped: true));
            _admissionBatchCanceled = true;
            if (external != null)
            {
                foreach (int index in skipped.Keys) external.Results[index] = UrlResult.ConfirmationRequired;
                external.Finish(UrlResult.Canceled);
            }
            return false;
        }
        if (external == null && boards.Length > 0 && _config.ShowBoardAdmissionWizard == selection.DirectFuture)
        {
            Config candidate = _config.Clone(); candidate.ShowBoardAdmissionWizard = !selection.DirectFuture;
            await _session.ApplySettingsAsync(candidate);
        }
        bool allAccepted = skipped.Count == 0 && disabledSources.Count == 0;
        BooruAddressBatch booruPlan = BooruAddressBatch.Plan(booru.Where(item => item.Value.Kind != DanbooruAddressKind.Post).Select(item => item.Key));
        for (int index = 0; index < entries.Count; index++)
        {
            string url = entries[index];
            token.ThrowIfCancellationRequested();
            if (_isClosing) throw new OperationCanceledException();
            if (disabledSources.ContainsKey(index))
            {
                if (external != null)
                {
                    external.Results[index] = UrlResult.ConfirmationRequired;
                    _admissionResults.Add(new AdmissionFeedback(url, null, Texts.T("urlLaunch.confirmInDownloads"), Skipped: true));
                }
                continue;
            }
            if (skipped.TryGetValue(index, out string? reason))
            {
                if (external != null) external.Results[index] = UrlResult.ConfirmationRequired;
                _admissionResults.Add(new AdmissionFeedback(url, null, reason, Skipped: true));
                _admissionBatchCanceled = true;
                continue;
            }
            if (booru.TryGetValue(index, out BooruSourceAddress? address))
            {
                if (booruPlan.Ignored.Contains(index))
                {
                    ReportIgnoredBooruSearch(address);
                    if (external != null) external.Results[index] = UrlResult.Superseded;
                    allAccepted = false;
                    continue;
                }
                UrlResult booruResult = await AdmitBooruAddressAsync(address,
                    index == booruPlan.SearchIndex ? booruPlan.Ignored.Count : 0, external);
                if (external != null) external.Results[index] = booruResult;
                allAccepted &= booruResult is UrlResult.Added or UrlResult.AlreadyPresent or UrlResult.Opened;
                continue;
            }
            if (archives.TryGetValue(index, out BoardArchiveLocation? archive))
            {
                if (!_admissionArchiveOpened)
                {
                    _admissionArchiveOpened = true;
                    await ShowBoardArchiveAsync(archive, archives.Values, waitUntilClosed: external == null);
                }
                if (external != null)
                {
                    external.Results[index] = UrlResult.Opened;
                    _admissionResults.Add(new AdmissionFeedback(url, null, null, Opened: true));
                }
                continue;
            }
            DesktopAdmissionResult? result;
            BoardAdmissionTarget? target = await _session.ClassifyAdmissionAsync(url);
            token.ThrowIfCancellationRequested();
            if (target is { IsBoard: true, AlreadyWatching: false } && selection.Policies.TryGetValue(target.Url, out BoardAdmissionPolicy? policy))
            {
                try
                {
                    result = await _session.ApplyBoardAdmissionAsync(target.Url, policy, selection.Reactivations?.GetValueOrDefault(target.Url));
                    _admissionResults.Add(new AdmissionFeedback(url, result.Status, null, WatchId: result.WatchId));
                }
                catch (Exception exception)
                {
                    Log.Error(exception, "Could not apply board admission for {Url}", DesktopLog.RedactText(url));
                    _admissionResults.Add(new AdmissionFeedback(url, null, exception.Message)); result = null;
                }
            }
            else result = await AddUrlAsync(url);
            if (external != null) external.Results[index] = ToUrlResult(result?.Status);
            allAccepted &= result?.Status is AdmissionStatus.Added or AdmissionStatus.AlreadyPresent;
            if (_admissionResults.Count % 32 == 0)
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        return entries.Count != 0 && allAccepted;
    }

    private async Task OpenBoardAdmissionAsync(BoardRow board)
    {
        if (!_restoreCompleted || _isClosing || _importing || _applyingPreferences) return;
        _importing = true;
        try
        {
            UpdateInteractionState();
            var selection = await SelectBoardAdmissionsAsync(new[] { board.Url }, forceWizard: true);
            if (selection == null || _isClosing) return;
            await _session.ApplyBoardAdmissionAsync(board.Url, selection.Policies[board.Url], selection.Reactivations?.GetValueOrDefault(board.Url));
            if (_config.ShowBoardAdmissionWizard == selection.DirectFuture)
            {
                Config candidate = _config.Clone(); candidate.ShowBoardAdmissionWizard = !selection.DirectFuture;
                await _session.ApplySettingsAsync(candidate);
            }
        }
        catch (Exception exception)
        {
            ShowNotification(Texts.T("notification.error"), Texts.T("boardAdmission.applyFailed", DesktopLog.RedactText(exception.Message)),
                NotificationType.Error, context: DesktopLog.RedactText(board.Url), operation: "board.admission");
        }
        finally { _importing = false; UpdateInteractionState(); }
    }
}
