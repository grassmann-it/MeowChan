using MeowChan.Booru;
using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// The only place that turns Booru UI state into localized text. Views call these methods again after
/// a language change, so no translated sentence is ever stored in a model.
/// </summary>
internal static class BooruText
{
    internal static string PreviewPlaceholder(BooruPreviewState state) => Texts.T(state switch
    {
        BooruPreviewState.None => "booru.ui.post.noPreview",
        BooruPreviewState.Pending or BooruPreviewState.Unavailable => "booru.ui.post.previewUnavailable",
        BooruPreviewState.ByteLimit => "booru.ui.post.previewByteLimit",
        BooruPreviewState.PixelLimit => "booru.ui.post.previewPixelLimit",
        _ => "booru.ui.post.previewLoading"
    });

    internal const string Prefix = "booru.ui.";

    /// <summary>
    /// Turns a stable machine code (host failure code, watcher error code) into the text shown inside the
    /// "({0})" of the failure sentences. The UI never shows a host or plugin diagnostic message, only a code.
    /// The default shows the code itself; the integration points it at the shared booru message mapping.
    /// </summary>
    internal static Func<string?, string> CodeText { get; set; } = code => string.IsNullOrWhiteSpace(code) ? "error" : code;

    private static string Code(string? code) => CodeText(code);

    /// <summary>The worker's code for a plugin binary built against another MeowChan.PluginSdk.</summary>
    internal const string SdkMismatchCode = "sdk-mismatch";

    internal static bool CanReviewCurrentBuild(BooruSearchView view) =>
        view.Status == BooruSearchStatus.Failed && view.Code == SdkMismatchCode;

    // ---- repair route (sdk-mismatch) ------------------------------------------------------------

    /// <summary>The page knows that the running Danbooru build cannot bind to this SDK: from a search, or from the session's observation.</summary>
    internal static bool RepairKnown(BooruSearchView view, BooruBuildRepair repair) => CanReviewCurrentBuild(view) || repair.MismatchObserved;

    /// <summary>The Search tab's status shows the repair route instead of the idle prompt or the plain failure.</summary>
    internal static bool SearchShowsRepair(BooruSearchView view, BooruBuildRepair repair) =>
        CanReviewCurrentBuild(view) || repair.MismatchObserved && view.Status == BooruSearchStatus.Idle && !view.IsBusy;

    /// <summary>
    /// One status sentence per stage. The mismatch text states the whole route (the dialog's shared name, confirm, restart);
    /// a pinned build adds what confirming does to the pin. A confirmed repair only asks for the restart.
    /// </summary>
    internal static string RepairStatus(BooruBuildRepair repair, string? providerName = null)
    {
        providerName ??= Texts.T("booru.ui.title");
        return repair.Stage switch
        {
            BooruRepairStage.ConfirmedPending => Texts.T("booru.ui.repair.confirmed", providerName) + " " + Texts.T("booru.ui.repair.confirmedHint"),
            BooruRepairStage.Blocked => Texts.T("booru.ui.repair.blocked",
                Texts.T(repair.BlockedReasonKey ?? BooruBuildRepair.NothingToReviewKey, providerName), providerName),
            _ => Texts.T("booru.ui.status.pluginMismatch", Texts.T("plugins.repair.review"), providerName)
                + (repair.ReleasesPin ? " " + Texts.T("booru.ui.repair.releasesPin", providerName) : string.Empty)
        };
    }

    /// <summary>
    /// A watcher or cooldown time inside a sentence ("Retry at {0}", "Last check: {0}"): local, in the app language and unambiguous
    /// (rule 2.8, B6: "11/12/2026 11:30 AM" read both ways), the time alone today (<see cref="DisplayTime.Compact"/>).
    /// </summary>
    internal static string Time(DateTimeOffset value) => DisplayTime.Compact(value);

    internal static string Time(DateTimeOffset? value, string fallbackKey) =>
        value is { } time ? Time(time) : Texts.T(fallbackKey);

    internal static string ShortFindingTime(DateTimeOffset value, DateTimeOffset now)
    {
        DateTimeOffset local = value.ToLocalTime();
        return local.ToString(local.Date == now.ToLocalTime().Date ? "t" : "M", Texts.Culture);
    }

    internal static string Cooldown(string? reason, DateTimeOffset retryAt, string providerName) =>
        reason == BooruMessages.ProviderChallengeReason ? BooruMessages.Deferred(reason, retryAt)
            : Texts.T("booru.ui.status.cooldown", Time(retryAt), providerName);

    // ---- notices ----------------------------------------------------------------------------

    private static readonly HashSet<string> KnownRejections = new(StringComparer.Ordinal)
    {
        "watcher_removed", "watcher_paused", "check_already_running", "cooldown_active",
        "watcher_already_paused", "watcher_already_active"
    };

    internal static string Notice(BooruNotice notice)
    {
        string key = notice.Key;
        object?[] args = notice.Args.Select(arg => arg is DateTimeOffset time ? Time(time) : arg is null ? string.Empty : arg).ToArray();
        // Known domain rejections have their own sentence; unknown ones show their code.
        if (key == "booru.ui.watcher.reject" && args.Length == 1 && args[0] is string code && KnownRejections.Contains(code))
            return Texts.T(key + "." + code);
        if (key is "booru.ui.watcher.msg.failed" or "booru.ui.watcher.createFailed" or "booru.ui.watcher.reject"
            && args.Length == 1)
            args = new object?[] { Code(args[0] as string) };
        return Texts.T(key, args);
    }

    // ---- search status -----------------------------------------------------------------------

    /// <summary>The sentence for the current search state; <paramref name="paused"/> is the clock-evaluated pause.</summary>
    internal static string SearchStatus(BooruSearchView view, bool paused)
    {
        string query = view.ExecutedQuery ?? string.Empty;
        return view.Status switch
        {
            BooruSearchStatus.Idle when view.NeedsLoad => Texts.T("booru.tabs.restore.load"),
            BooruSearchStatus.Idle => Texts.T(view.Mode == BooruInputMode.Post ? "booru.ui.status.idlePost" : "booru.ui.status.idle"),
            BooruSearchStatus.Searching => view.IsPostResult
                ? Texts.T("booru.ui.status.lookingUp", view.ExecutedPostId)
                : Texts.T("booru.ui.status.searching", query),
            BooruSearchStatus.Results when view.IsPostResult => Texts.T(
                view.VisibleRows.Any(row => row.CanLoad && !row.CanRetry) ? "booru.ui.status.post" : "booru.ui.status.postFound",
                view.ExecutedPostId),
            BooruSearchStatus.Results => Texts.Count("booru.ui.status.results", view.Rows.Length, view.Rows.Length, view.Page, query),
            BooruSearchStatus.Empty => Texts.T("booru.ui.status.empty", query, view.Page),
            BooruSearchStatus.Offline => Texts.T("booru.ui.status.offline"),
            BooruSearchStatus.RateLimited => paused && view.RetryAt is { } until
                ? Texts.T("booru.ui.status.rateLimited", Time(until), view.ProviderName) : Texts.T("booru.ui.status.pauseOver"),
            BooruSearchStatus.Cooldown => paused && view.RetryAt is { } stop
                ? Cooldown(view.Code, stop, view.ProviderName) : Texts.T("booru.ui.status.pauseOver"),
            BooruSearchStatus.Denied => Texts.T("booru.ui.status.denied"),
            BooruSearchStatus.NotFound => Texts.T("booru.ui.status.notFound"),
            BooruSearchStatus.Unavailable => Texts.T("booru.ui.status.unavailable"),
            BooruSearchStatus.InvalidInput => Issue(view.Parsed.Issue),
            BooruSearchStatus.Failed when view.RequiresAccount => Texts.T("booru.accounts.required", view.ProviderName),
            BooruSearchStatus.Failed when view.Code is "malformed" or "not-json" => Texts.T("booru.ui.status.responseFormat", view.ProviderName),
            // The active plugin build does not fit this MeowChan (for example a pinned older build): say what to do.
            BooruSearchStatus.Failed when view.Code == SdkMismatchCode => Texts.T("booru.ui.status.pluginMismatch", Texts.T("plugins.repair.review"), view.ProviderName),
            BooruSearchStatus.Failed when BooruMessages.TryGetGenericHttpStatus(view.Code, out int status) =>
                SearchHttpFailure(status, view.ProviderName),
            _ => Texts.T("booru.ui.status.failed", Code(view.Code))
        };
    }

    private static string SearchHttpFailure(int status, string? providerName)
    {
        string key = status == 523 ? "booru.ui.status.httpOriginUnreachable" : "booru.ui.status.httpUnexpected";
        // The name is source metadata, not part of the HTTP response. Only use a single-line display name.
        return !string.IsNullOrWhiteSpace(providerName)
            && !providerName.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029')
            ? Texts.T(key + "Named", status, providerName.Trim())
            : Texts.T(key, status);
    }

    internal static string Issue(BooruInputIssue issue) => Texts.T(Prefix + "issue." + issue);

    /// <summary>True for the states that are a plain error/limit message rather than neutral progress.</summary>
    internal static bool IsProblem(BooruSearchStatus status) => status is not (BooruSearchStatus.Idle
        or BooruSearchStatus.Searching or BooruSearchStatus.Results);

    // ---- rows ------------------------------------------------------------------------------------

    internal static string? PreviewKind(BooruPostView post) => (post.Playback?.Extension ?? post.Original?.Extension)?.TrimStart('.').ToLowerInvariant() switch
    {
        "gif" => Texts.T("media.tile.kind.gif"),
        "mp4" or "webm" or "zip" or "ugoira" => Texts.T("media.tile.kind.video"),
        _ => null
    };

    internal static string ProviderName(string sourceId) => sourceId switch
    {
        DanbooruPostReference.ProviderId => Texts.T("booru.ui.title"),
        AIBooruSource.Id => AIBooruSource.Name,
        "safebooruorg" => "Safebooru (safebooru.org)",
        "gelbooru" => "Gelbooru (gelbooru.com)",
        "konachan" => "Konachan (konachan.com)",
        "yandere" => "yande.re",
        DerpibooruRules.SourceId => "Derpibooru",
        _ when SzurubooruSource.Host(sourceId) is { } host => $"Szurubooru ({host})",
        _ => sourceId
    };

    internal static string ProviderDisplayName(BooruPostKey post, string? displayName = null)
    {
        string source = string.IsNullOrWhiteSpace(displayName) ? ProviderName(post.SourceId) : displayName;
        return post.InstanceId == BooruPostKey.DefaultInstance ? source : $"{source} ({post.InstanceId})";
    }

    internal static string SavedPostLabel(BooruPostKey post) =>
        post.IsLegacyDanbooru ? Texts.T("booru.media.tile.post", post.PostId)
            : Texts.T("booru.media.detail.title", post.PostId, ProviderDisplayName(post));

    internal static string SavedGalleryScope(IReadOnlyCollection<BooruPostKey> posts)
    {
        BooruPostKey first = posts.First();
        string count = Texts.T("media.menu.details.posts", posts.Count);
        if (posts.Any(post => post.SourceId != first.SourceId || post.InstanceId != first.InstanceId)) return count;
        return first.IsLegacyDanbooru ? Texts.Count("booru.media.gallery.scope", posts.Count)
            : ProviderDisplayName(first) + " · " + count;
    }

    internal static string ProviderRating(BooruPostView post) =>
        Texts.T("booru.ui.post.providerRating", Rating(post.Rating), ProviderName(post.SourceId));

    internal static string ProviderRatingAndScore(BooruPostView post)
    {
        string rating = ProviderRating(post);
        return post.Score is { } score
            ? rating + " · " + Texts.T("booru.media.provider.score", score.ToString(Texts.Culture))
            : rating;
    }

    internal static string Rating(BooruRating rating) => Texts.T(Prefix + "rating." + rating);

    internal static string RatingBrush(BooruRating rating) => rating switch
    {
        BooruRating.General => "Workspace.Success",
        BooruRating.Sensitive => "Workspace.Accent",
        BooruRating.Questionable => "Workspace.Warning",
        BooruRating.Explicit => "Workspace.Error",
        _ => "Workspace.Muted"
    };

    internal static string TagCategory(BooruTagCategory category) => Texts.T(Prefix + "tagCategory." + category);

    internal static string Original(BooruOriginalAccess access, bool withdrawn, string sourceId) =>
        !withdrawn && access == BooruOriginalAccess.Restricted && sourceId == DerpibooruRules.SourceId
            ? Texts.T(Prefix + "original.integrity")
            : Texts.T(Prefix + "original." + (withdrawn ? "Withdrawn" : access.ToString()), ProviderName(sourceId));

    /// <summary>The line under a result: the load state, or null while nothing happened yet.</summary>
    internal static string? Load(BooruResultRowView row) => row.Load switch
    {
        BooruRowLoad.Idle => null,
        BooruRowLoad.Failed when row.LoadCode == BooruCodes.Cancelled => Texts.T("downloads.watcher.finding.Cancelled"),
        BooruRowLoad.Failed => Texts.T(Prefix + "load.Failed", Code(row.LoadCode)),
        BooruRowLoad.RefusalPending => Texts.T(BooruCodes.Key(BooruCodes.RefusalPending)),
        _ => Texts.T(Prefix + "load." + row.Load, ProviderName(row.Post.SourceId))
    };

    internal static string? LocalLoad(BooruResultRowView row) => Load(row)
        ?? (row.Post.OriginalAccess == BooruOriginalAccess.Available && row.LocalState == BooruLocalState.Unknown
            ? Texts.T("booru.ui.loadFilter.unknown") : null);

    internal static string RetryOriginal(BooruResultRowView row) =>
        Texts.T(row.Load == BooruRowLoad.RefusalPending ? Prefix + "load.saveRefusal" : "action.retry");

    // ---- watchers -----------------------------------------------------------------------------------

    internal static string WatcherStatus(BooruWatcherStatus status, bool coolingDown) =>
        status == BooruWatcherStatus.Cooldown && !coolingDown
            ? Texts.T(Prefix + "watcher.status.CooldownOver")
            : Texts.T(Prefix + "watcher.status." + status);

    internal static string WatcherCheckName(BooruWatcherView watcher) => watcher.Status == BooruWatcherStatus.Paused
        ? "downloads.watcher.checkWhilePausedFor" : "booru.ui.watcher.checkNowFor";

    internal static string WatcherBlock(BooruWatcherBlock block, DateTimeOffset? cooldownUntil) => block switch
    {
        BooruWatcherBlock.None => string.Empty,
        BooruWatcherBlock.CoolingDown => Texts.T(Prefix + "watcher.why.CoolingDown", cooldownUntil is { } until ? Time(until) : string.Empty),
        _ => Texts.T(Prefix + "watcher.why." + block)
    };

    // ---- completeness (tests) -----------------------------------------------------------------------------

    /// <summary>Every key the Danbooru UI can request, including the enum-derived and model-notice ones.</summary>
    internal static IEnumerable<string> RequiredKeys()
    {
        foreach (string key in new[]
        {
            "booru.ui.title", "booru.ui.command.open", "booru.ui.intro", "booru.ui.intro.searchOnly", "booru.ui.intro.philomena",
            "booru.ui.provider", "booru.ui.noFilterNote",
            "booru.ui.tab.search", "booru.ui.tab.watchers", "booru.ui.tab.watchers.one",
            "booru.ui.mode.label", "booru.ui.mode.tags", "booru.ui.mode.post",
            "booru.ui.input.label", "booru.ui.input.placeholder.tags", "booru.ui.input.placeholder.post", "booru.ui.search",
            "booru.ui.lookup", "booru.ui.cancel", "booru.ui.search.refresh", "booru.ui.query.sent", "booru.ui.query.draft", "booru.ui.query.draftEmpty", "booru.ui.query.hint.tagLimit",
            "booru.ui.query.hint.philomena", "booru.ui.query.aibooruGeneralOnly", "booru.ui.post.sent",
            "booru.ui.page.jump", "booru.ui.page.loadMore", "booru.ui.page.providerLimit",
            "booru.ui.page.previous", "booru.ui.page.next", "booru.ui.page.limit",
            "booru.ui.loadFilter.name", "booru.ui.loadFilter.all", "booru.ui.loadFilter.toLoad", "booru.ui.loadFilter.saved",
            "booru.ui.loadFilter.summary", "booru.ui.loadFilter.noMatches", "booru.ui.loadFilter.unknown",
            "booru.ui.status.idle", "booru.ui.status.idlePost", "booru.ui.status.searching", "booru.ui.status.lookingUp",
            "booru.ui.status.results", "booru.ui.status.post", "booru.ui.status.postFound", "booru.ui.status.empty", "booru.ui.status.offline",
            "booru.ui.status.rateLimited", "booru.ui.status.cooldown", "booru.ui.status.pauseOver", "booru.ui.status.denied",
            "booru.ui.status.notFound", "booru.ui.status.unavailable", "booru.ui.status.failed", "booru.ui.status.pluginMismatch", "booru.ui.status.retry",
            "booru.ui.status.responseFormat", "booru.ui.status.httpOriginUnreachable", "booru.ui.status.httpOriginUnreachableNamed",
            "booru.ui.status.httpUnexpected", "booru.ui.status.httpUnexpectedNamed",
            "booru.ui.repair.releasesPin", "booru.ui.repair.confirmed", "booru.ui.repair.confirmedHint", "booru.ui.repair.blocked",
            "booru.ui.repair.nothing", "booru.ui.repair.openPlugin", "booru.ui.repair.notReady", "booru.ui.repair.startup",
            "booru.ui.repair.busy", "booru.ui.repair.notOpened",
            "booru.ui.post.title", "booru.ui.post.providerRating", "booru.ui.post.score", "booru.ui.post.favorites",
            "booru.ui.post.created", "booru.ui.post.urlLabel", "booru.ui.post.noPreview", "booru.ui.post.previewLoading",
            "booru.ui.post.previewUnavailable", "booru.ui.post.previewByteLimit", "booru.ui.post.previewPixelLimit",
            "booru.ui.tags.label", "booru.ui.tags.none", "booru.ui.tags.more",
            "booru.ui.post.field.rating", "booru.ui.post.field.score", "booru.ui.post.field.favorites", "booru.ui.post.field.created",
            "booru.ui.post.field.file", "booru.ui.tags.addFor", "booru.ui.tags.addedToSearch", "booru.ui.tags.alreadyInSearch",
            "booru.ui.attribution.artist", "booru.ui.attribution.source", "booru.ui.attribution.copy", "booru.ui.attribution.copied",
            "booru.ui.original.integrity",
            "booru.ui.tags.searchFull", "booru.ui.tags.unusable", "booru.ui.tags.menuAdd", "booru.ui.tags.menuExclude",
            "booru.ui.tags.follow",
            "booru.ui.tags.copied", "booru.ui.tags.showAll",
            "booru.ui.tags.openWiki", "booru.ui.tags.openWikiTip", "booru.ui.tags.openWikiFailed",
            "booru.ui.load", "booru.ui.loadFor", "booru.ui.load.saveRefusal", "action.retry", "downloads.watcher.finding.Cancelled",
            "booru.ui.result.hitName", "booru.ui.result.localYes", "booru.ui.result.localNo",
            "booru.ui.view.listHint", "booru.ui.view.gridHint", "booru.ui.tile.sizeName", "booru.ui.tile.local", "booru.ui.tile.listName",
            "booru.ui.watcher.create", "booru.ui.watcher.createHint", "booru.ui.watcher.created", "booru.ui.watcher.duplicate",
            "booru.ui.watcher.createNeedsTags", "booru.ui.watcher.createInvalidTags", "booru.ui.watcher.createWithheld", "booru.ui.watcher.creating", "booru.ui.watcher.createFailed",
            "booru.ui.watchers.intro", "booru.ui.watchers.removeNote", "booru.ui.watchers.emptySearchHint", "booru.ui.watchers.loading",
            "booru.ui.watchers.loadFailed", "booru.ui.watchers.retry", "booru.ui.watchers.resetCooldown", "booru.ui.watchers.resetCooldownHint",
            "booru.ui.watcher.lastCheck", "booru.ui.watcher.nextCheck", "booru.ui.watcher.never", "booru.ui.watcher.notScheduled",
            "booru.ui.watcher.pausedNext", "booru.ui.watcher.hits", "booru.ui.watcher.baseline", "booru.ui.watcher.budget",
            "booru.ui.watcher.cooldown", "booru.ui.watcher.error", "booru.ui.watcher.checkNow", "booru.ui.watcher.pause",
            "booru.ui.watcher.resume", "booru.ui.watcher.remove", "booru.ui.watcher.checkNowFor", "booru.ui.watcher.pauseFor",
            "booru.ui.watcher.resumeFor", "booru.ui.watcher.removeFor", "booru.ui.watcher.removeAsk",
            "booru.ui.watcher.removeConfirm", "booru.ui.watcher.msg.checked", "booru.ui.watcher.msg.checkedNone", "booru.ui.watcher.msg.checkedPaused",
            "booru.ui.watcher.msg.paused", "booru.ui.watcher.msg.resumed", "booru.ui.watcher.msg.removed",
            "booru.ui.watcher.msg.rateLimited", "booru.ui.watcher.msg.cooldown", "booru.ui.watcher.msg.offline",
            "booru.ui.watcher.msg.failed", "booru.ui.watcher.msg.cooldownReset", "booru.ui.watcher.reject",
            "booru.ui.watcher.restart", "booru.ui.watcher.restartFor", "booru.ui.watcher.msg.restarted",
            "booru.ui.post.open", "booru.ui.post.openFor", "booru.ui.post.openTip", "booru.ui.post.copy", "booru.ui.post.copyFor", "booru.ui.link.copied", "booru.ui.link.openFailed", "booru.ui.link.copyFailed", "booru.ui.watcher.latest", "booru.ui.watcher.latestOpenFor", "booru.ui.watcher.latestCopyFor", "booru.ui.notify.queued.title", "booru.ui.notify.queued",
            "booru.ui.add.disabled", "booru.ui.add.opened", "booru.ui.add.openedSafe", "booru.ui.add.ignored", "booru.ui.add.ignoredRow", "booru.ui.add.post"
        })
            yield return key;
        foreach (BooruInputIssue issue in Enum.GetValues<BooruInputIssue>().Where(issue => issue != BooruInputIssue.None))
            yield return Prefix + "issue." + issue;
        foreach (BooruRating rating in Enum.GetValues<BooruRating>())
            yield return Prefix + "rating." + rating;
        foreach (BooruTagCategory category in Enum.GetValues<BooruTagCategory>())
            yield return Prefix + "tagCategory." + category;
        foreach (string access in new[] { "Available", "NotOffered", "Restricted", "Withdrawn" })
            yield return Prefix + "original." + access;
        foreach (BooruRowLoad load in Enum.GetValues<BooruRowLoad>().Where(load => load is not (BooruRowLoad.Idle or BooruRowLoad.RefusalPending)))
            yield return Prefix + "load." + load;
        yield return BooruCodes.Key(BooruCodes.RefusalPending);
        foreach (BooruWatcherStatus status in Enum.GetValues<BooruWatcherStatus>())
            yield return Prefix + "watcher.status." + status;
        yield return Prefix + "watcher.status.CooldownOver";
        foreach (BooruWatcherBlock block in Enum.GetValues<BooruWatcherBlock>().Where(block => block != BooruWatcherBlock.None))
            yield return Prefix + "watcher.why." + block;
        foreach (string code in KnownRejections)
            yield return Prefix + "watcher.reject." + code;
        yield return Prefix + "watchers.catalogSize";
    }
}
