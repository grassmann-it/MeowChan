using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// Danbooru addresses in the Add line (typed, pasted, from the clipboard monitor or dropped: they all arrive in
// SubmitAdmissionBatchAsync). A post address loads that post's original once; a search or the bare site only fills the
// Danbooru window's search field. Both need the Danbooru plugin enabled and composed (BooruServices); a worker is
// started by the first real request, never by recognising an address. The address is never logged: it may carry a query.
public partial class MainWindow
{
    private readonly CancellationTokenSource _booruAddLifetime = new();
    private readonly HashSet<Task> _booruAdmissionWork = new();
    private bool _admissionBooruOpened;

    /// <summary>The entries that are known Booru addresses, by index. Pure text reading; nothing is requested.</summary>
    private Dictionary<int, BooruSourceAddress> RecognizeBooruAddresses(IReadOnlyList<string> entries,
        IEnumerable<int>? ignoredIndexes = null)
    {
        HashSet<int>? ignored = ignoredIndexes is null ? null : new HashSet<int>(ignoredIndexes);
        Dictionary<int, BooruSourceAddress> found = new();
        for (int index = 0; index < entries.Count; index++)
        {
            if (ignored != null && ignored.Contains(index)) continue;
            if (_session.TryParseInstalledBooruAddress(entries[index]) is { } installed)
            {
                found.Add(index, installed);
                continue;
            }
            if (DanbooruAddress.TryParse(entries[index], out DanbooruAddress? danbooru) && danbooru is not null)
                found.Add(index, new BooruSourceAddress(DanbooruPostReference.ProviderId,
                    Texts.T("booru.ui.title"), null, danbooru.Kind, danbooru.PostId, danbooru.Tags,
                    danbooru.IsSafebooru, danbooru.CanonicalText));
        }
        return found;
    }

    /// <summary>
    /// Handles one recognised address; true when it was accepted (post queued or already present, or the window opened).
    /// <paramref name="ignoredSearches"/> is the number of earlier search addresses of the same input that were not used;
    /// the one toast of the search that is used names them.
    /// </summary>
    private async Task<UrlResult> AdmitBooruAddressAsync(BooruSourceAddress address, int ignoredSearches, ExternalUrlAdmission? external)
    {
        if (_isClosing) return UrlResult.Canceled;
        Task<UrlResult> work = AdmitBooruAddressCoreAsync(address, ignoredSearches, external);
        _booruAdmissionWork.Add(work);
        try { return await work; }
        finally { _booruAdmissionWork.Remove(work); }
    }

    private async Task<UrlResult> AdmitBooruAddressCoreAsync(BooruSourceAddress address, int ignoredSearches, ExternalUrlAdmission? external)
    {
        BooruWorkbenchServices? services = CanOpenBooru ? _session.ActiveBooruServices.FirstOrDefault(candidate =>
            candidate.Search.ProviderId == address.SourceId) : null;
        string unavailable = address.SourceId == DanbooruPostReference.ProviderId
            ? Texts.T("booru.ui.add.disabled") : Texts.T("sources.inline.unavailable");
        if (services is null)
        {
            _admissionResults.Add(new AdmissionFeedback(address.CanonicalText, AdmissionStatus.Unsupported, unavailable));
            return UrlResult.Unsupported;
        }
        if (external != null && services.Content?.HasChoice != true)
        {
            _admissionResults.Add(new AdmissionFeedback(address.CanonicalText, null, Texts.T("urlLaunch.confirmInDownloads"), Skipped: true));
            return UrlResult.ConfirmationRequired;
        }
        if (address.Kind == DanbooruAddressKind.Post)
        {
            // The feedback shows the canonical post page, not the pasted text (which may have carried a search).
            string url = BooruPostLinks.TryCanonical(BooruPostKey.FromLegacy(address.SourceId, address.PostId ?? string.Empty), out string canonical)
                ? canonical : address.CanonicalText;
            // No content choice (or an unreadable/missing profile) means no provider request, even for a
            // direct post URL from the clipboard or the Add line. The search path already enforces this.
            if (services.Content?.HasChoice != true)
            {
                _admissionResults.Add(new AdmissionFeedback(url, AdmissionStatus.Unsupported,
                    BooruText.CodeText(BooruCodes.ContentBlocked)));
                return UrlResult.Unsupported;
            }
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_booruAddLifetime.Token, external?.Token ?? default);
            BooruAddPostOutcome outcome = await BooruAddUrl.LoadPostAsync(services, address.PostId!, lifetime.Token);
            _admissionResults.Add(new AdmissionFeedback(url, outcome.Status, outcome.Text));
            return ToUrlResult(outcome.Status);
        }
        string query = address.PrefilledQuery(out bool addedSafeRating);
        (bool opened, int? limit) = await OpenBooruSearchDraftAsync(query, services, address.IsSafebooru, external?.Token);
        if (!opened)
        {
            string reason = limit is { } count ? Texts.T("booru.tabs.limit", count) : unavailable;
            _admissionResults.Add(new AdmissionFeedback(address.CanonicalText, AdmissionStatus.Unsupported, reason));
            return UrlResult.Unsupported;
        }
        if (external != null) _admissionResults.Add(new AdmissionFeedback(address.CanonicalText, null, null, Opened: true));
        _admissionBooruOpened = true;
        string message = Texts.T(addedSafeRating ? "booru.ui.add.openedSafe" : "booru.ui.add.opened");
        if (ignoredSearches > 0) message += " " + Texts.T("booru.ui.add.ignored", ignoredSearches);
        string title = address.SourceId == DanbooruPostReference.ProviderId ? Texts.T("booru.ui.title") : address.SourceName;
        ShowNotification(title, message, ignoredSearches > 0 ? NotificationType.Information : NotificationType.Success, operation: "booru.add.search");
        return UrlResult.Opened;
    }

    /// <summary>Lists a search address of this input that is not used because a later one is. Its query stays out of the text.</summary>
    private void ReportIgnoredBooruSearch(BooruSourceAddress address) =>
        _admissionResults.Add(new AdmissionFeedback(address.CanonicalText, null, Texts.T("booru.ui.add.ignoredRow"), Skipped: true));
}
