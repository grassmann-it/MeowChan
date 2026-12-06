using System.Collections.Immutable;
using System.Text.RegularExpressions;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruLocalizationTests : IDisposable
{
    private static readonly string[] Languages = { "en", "de", "es", "fr", "ru" };
    private static readonly Regex Placeholder = new(@"\{\d+\}", RegexOptions.Compiled);

    public BooruLocalizationTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    private static string[] Placeholders(string text) => Placeholder.Matches(text).Select(match => match.Value).Order().ToArray();

    [BooruSharedFact]
    public void TheWatcherTabLabelKeepsItsWordingAtEveryCount()
    {
        const string key = "booru.ui.tab.watchers";
        foreach (string language in new[] { "en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            Texts.SetLanguage(language);
            foreach (int count in new[] { 0, 1, 2, 5, 21 })
                Assert.Equal(Texts.T(key, count), Texts.Count(key, count));
        }

        Texts.SetLanguage("en");
        Assert.Equal("Watchers (1)", Texts.Count(key, 1));
        Texts.SetLanguage("de");
        Assert.Equal("Suchbeobachtungen (1)", Texts.Count(key, 1));
    }

    [BooruSharedFact]
    public void EveryKeyTheUiCanRequestExistsInEnglishAndGerman()
    {
        string[] required = BooruText.RequiredKeys().ToArray();
        Assert.Equal(required.Length, required.Distinct().Count());
        string[] missingEnglish = required.Where(key => !BuiltInCatalog.English.ContainsKey(key)).ToArray();
        string[] missingGerman = required.Where(key => !BuiltInCatalog.German.ContainsKey(key)).ToArray();
        Assert.True(missingEnglish.Length == 0, "Missing English: " + string.Join(", ", missingEnglish));
        Assert.True(missingGerman.Length == 0, "Missing German: " + string.Join(", ", missingGerman));
    }

    [BooruSharedFact]
    public void NoCatalogKeyIsUnusedOrAnOrphanOfTheUi()
    {
        HashSet<string> required = BooruText.RequiredKeys().ToHashSet(StringComparer.Ordinal);
        string[] extra = BooruUiCatalog.Entries.Select(entry => entry.Key).Where(key => !required.Contains(key)).ToArray();
        Assert.True(extra.Length == 0, "Catalog keys the UI never requests: " + string.Join(", ", extra));
    }

    [BooruSharedTheory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("ru")]
    public void EveryLanguageHasEveryKeyWithTheSamePlaceholders(string code)
    {
        Texts.SetLanguage(code);
        Assert.Equal(code, Texts.Language);
        foreach (string key in BooruText.RequiredKeys())
        {
            string english = BuiltInCatalog.English[key];
            string translated = Texts.T(key);
            Assert.False(string.IsNullOrWhiteSpace(translated), key);
            Assert.NotEqual(key, translated);
            Assert.Equal(Placeholders(english), Placeholders(translated));
        }
    }

    [BooruSharedFact]
    public void WatcherLabelsAndFilterCountHaveOwnTranslationsInAllTwelveLanguages()
    {
        string[] keys =
        [
            "downloads.watcher.tabCount", "downloads.watcher.filter", "downloads.watcher.state.All",
            "downloads.watcher.state.withCount", "downloads.watcher.state.Waiting", "downloads.watcher.setup", "downloads.watcher.setupHint",
            "downloads.watcher.more", "downloads.watcher.account", "downloads.watcher.fetchPost", "downloads.watcher.openLatestLocal",
            "downloads.watcher.findingsCount", "downloads.watcher.noFindings", "downloads.watcher.count.Found",
            "downloads.watcher.runSearch",
            "downloads.watcher.count.Local", "downloads.watcher.count.LocalUnavailable", "downloads.watcher.count.Cancelled",
            "downloads.watcher.count.Pending", "downloads.watcher.visit.newRow", "downloads.watcher.visit.onlyNew",
            "downloads.watcher.visit.onlyNewHint", "downloads.watcher.openBooru", "booru.ui.watcher.checkReport.title",
            "booru.ui.watcher.checkNow", "booru.ui.watcher.pause", "booru.ui.watcher.resume", "booru.ui.watcher.remove",
            "booru.ui.loadFilter.summary", "detail.title"
        ];
        Assert.Equal(12, Texts.Languages.Count);
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            foreach (string key in keys)
            {
                string? translated = Texts.Own(key);
                Assert.False(string.IsNullOrWhiteSpace(translated), language.Code + " " + key);
                Assert.Equal(Placeholders(BuiltInCatalog.English[key]), Placeholders(translated!));
            }
        }
    }

    [Theory]
    [InlineData(523, "httpOriginUnreachable")]
    [InlineData(400, "httpUnexpected")]
    [InlineData(404, "httpUnexpected")]
    [InlineData(500, "httpUnexpected")]
    public void HttpFailureStatusIsRenderedDirectlyInAllTwelveLanguages(int status, string suffix)
    {
        string key = "booru.ui.status." + suffix;
        var view = new BooruSearchView("e621", " e621 ", BooruInputMode.Tags, "cat",
            new BooruParsedInput(BooruInputKind.Tags, "cat"), BooruSearchStatus.Failed,
            "cat", null, 1, false, [], null, $"http-{status}", null);
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string language in languages)
        {
            Texts.SetLanguage(language);
            Assert.Equal(language, Texts.Language);
            foreach ((string provider, string expectedKey, bool named) in new[]
            {
                (view.ProviderName, key + "Named", true),
                (" ", key, false),
                ("e621\nnot a display name", key, false)
            })
            {
                string? own = Texts.Own(expectedKey);
                Assert.False(string.IsNullOrWhiteSpace(own), language + " " + expectedKey);
                Assert.Equal(named ? new[] { "{0}", "{1}" } : new[] { "{0}" }, Placeholders(own!));
                if (language != "en") Assert.NotEqual(BuiltInCatalog.English[expectedKey], own);
                string text = BooruText.SearchStatus(view with { ProviderName = provider }, paused: false);
                Assert.Equal(Texts.T(expectedKey, status, "e621"), text);
                Assert.Single(Regex.Matches(text, $"HTTP {status}"));
                Assert.Equal(named, text.Contains("e621", StringComparison.Ordinal));
                Assert.DoesNotMatch(@"[()（）]|\.\s*\.", text);
            }
        }
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    public async Task DenialAndThrottlingKeepTheirOwnSearchStatus(int status)
    {
        var h = new BooruUiHarness();
        using var model = new BooruSearchModel(h.Search, h.Queue, h.Previews, h.Clock);
        DateTimeOffset retryAt = h.Clock.GetUtcNow().AddMinutes(1);
        h.Search.OnSearch = (_, _, _) => Task.FromResult(status == 429
            ? BooruSdkMapper.Map(new BooruSearchDeferred(h.Search.ProviderId, retryAt, "provider-throttled", status))
            : BooruSdkMapper.Map(new BooruSearchFailure(h.Search.ProviderId, new FailureDetail("access-denied", "not UI text", status))));

        await BooruTestSupport.SearchAsync(model, "cat");
        Assert.False(model.View.CanRetry);
        string text = BooruText.SearchStatus(model.View, model.IsPaused);
        if (status == 429)
        {
            Assert.Equal(BooruSearchStatus.RateLimited, model.View.Status);
            Assert.True(model.IsPaused);
            Assert.Equal(retryAt, model.View.RetryAt);
            Assert.Equal(Texts.T("booru.ui.status.rateLimited", BooruText.Time(retryAt), model.View.ProviderName), text);
        }
        else
        {
            Assert.Equal(BooruSearchStatus.Denied, model.View.Status);
            Assert.False(model.IsPaused);
            Assert.Equal(Texts.T("booru.ui.status.denied"), text);
        }
    }

    [BooruSharedTheory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("ru")]
    public void TheWorkbenchAndTheDetailDialogNameTheProviderRatingAndTagCategoryAlike(string code)
    {
        Texts.SetLanguage(code);
        // "Unknown" differs on purpose: the workbench says the provider sent none, the dialog says it is unknown.
        foreach (BooruRating rating in Enum.GetValues<BooruRating>().Where(value => value != BooruRating.Unknown))
            Assert.Equal(BooruMessages.Rating(rating), BooruText.Rating(rating));
        foreach (BooruTagCategory category in Enum.GetValues<BooruTagCategory>())
            Assert.Equal(BooruMessages.TagCategory(category), BooruText.TagCategory(category));
    }

    [BooruSharedFact]
    public void TheBundledPacksCarryTheBooruKeysAsMachineTranslations()
    {
        foreach (string code in new[] { "es", "fr", "ru" })
        {
            Texts.SetLanguage(code);
            int differing = BooruText.RequiredKeys().Count(key => Texts.T(key) != BuiltInCatalog.English[key]);
            // Proper names and technical terms may equal English, but the window text itself is translated.
            Assert.True(differing > BooruText.RequiredKeys().Count() * 0.9, code + " has too few translated texts: " + differing);
        }
    }

    [BooruSharedFact(BooruSharedNeed.OpenCommand)]
    public void TheCommandIsListedWithItsLocalizedLabel()
    {
        Assert.True(CommandCatalog.TryGet("booru.open", out CommandDefinition? definition));
        Assert.Equal(CommandScope.Application, definition!.Scope);
        foreach (string code in Languages)
        {
            Texts.SetLanguage(code);
            Assert.Equal(Texts.T("booru.ui.command.open"), CommandCatalog.Label("booru.open"));
        }
    }

    [BooruSharedFact]
    public void NoBooruTextIntroducesAnAgeGateOrAHiddenRatingFilter()
    {
        Regex forbidden = new(@"\b18\b|adult|age verif|Altersfreigabe|Altersbest|mayor de edad|majeur|18\+|совершеннолет", RegexOptions.IgnoreCase);
        foreach ((string key, string english, string german) in BooruUiCatalog.Entries)
        {
            Assert.DoesNotMatch(forbidden, english);
            Assert.DoesNotMatch(forbidden, german);
        }
        Assert.DoesNotContain(BooruText.RequiredKeys(), key => key.Contains("age", StringComparison.OrdinalIgnoreCase)
            && !key.Contains("page", StringComparison.OrdinalIgnoreCase) && !key.Contains("message", StringComparison.OrdinalIgnoreCase)
            && !key.Contains("msg", StringComparison.OrdinalIgnoreCase));
        // The notes the user sees state that nothing is added to the search.
        Assert.Contains("no rating filter", BuiltInCatalog.English["booru.ui.noFilterNote"]);
        Assert.Contains("no rating filter or extra search terms", BuiltInCatalog.English["booru.ui.noFilterNote"]);
    }

    [BooruSharedFact]
    public void TheRemoveNoteSaysLocalMediaStays()
    {
        Assert.Contains("stay in your library", BuiltInCatalog.English["booru.ui.watchers.removeNote"]);
        Assert.Contains("bleiben in deiner Bibliothek", BuiltInCatalog.German["booru.ui.watchers.removeNote"]);
        Assert.Contains("blieben erhalten", BuiltInCatalog.German["booru.ui.watcher.msg.removed"]);
    }

    // ---- every state renders in every language without a raw key or an unfilled placeholder ----------------

    private static IEnumerable<string> RenderEverything()
    {
        BooruInputMode[] modes = Enum.GetValues<BooruInputMode>();
        BooruPostView post = BooruUiFixtures.Post("1");
        DateTimeOffset now = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);
        foreach (BooruSearchStatus status in Enum.GetValues<BooruSearchStatus>())
            foreach (BooruInputMode mode in modes)
                foreach (bool postResult in new[] { false, true })
                    foreach (bool paused in new[] { false, true })
                    {
                        BooruSearchView view = new("danbooru", "Danbooru", mode, "cat", new BooruParsedInput(BooruInputKind.Invalid, Issue: BooruInputIssue.Rating),
                            status, postResult ? null : "cat", postResult ? "1" : null, 2, false,
                            ImmutableArray.Create(new BooruResultRowView(post)), now.AddMinutes(1), "code", null);
                        yield return BooruText.SearchStatus(view, paused);
                    }
        foreach (BooruInputIssue issue in Enum.GetValues<BooruInputIssue>().Where(issue => issue != BooruInputIssue.None))
            yield return BooruText.Issue(issue);
        foreach (BooruRating rating in Enum.GetValues<BooruRating>()) yield return BooruText.Rating(rating);
        foreach (BooruTagCategory category in Enum.GetValues<BooruTagCategory>()) yield return BooruText.TagCategory(category);
        foreach (BooruOriginalAccess access in Enum.GetValues<BooruOriginalAccess>())
            foreach (bool withdrawn in new[] { false, true })
                yield return BooruText.Original(access, withdrawn, post.SourceId);
        foreach (BooruRowLoad load in Enum.GetValues<BooruRowLoad>())
            if (BooruText.Load(new BooruResultRowView(post, load, "code")) is { } text) yield return text;
        foreach (BooruWatcherStatus status in Enum.GetValues<BooruWatcherStatus>())
            foreach (bool cooling in new[] { false, true })
                yield return BooruText.WatcherStatus(status, cooling);
        foreach (BooruWatcherBlock block in Enum.GetValues<BooruWatcherBlock>().Where(block => block != BooruWatcherBlock.None))
            yield return BooruText.WatcherBlock(block, now);
        foreach (string code in new[] { "watcher_removed", "watcher_paused", "check_already_running", "cooldown_active",
            "watcher_already_paused", "watcher_already_active", "something_new" })
            yield return BooruText.Notice(new BooruNotice(BooruNoticeKind.Warning, "booru.ui.watcher.reject", new object?[] { code }));
        foreach (string key in BooruText.RequiredKeys().Where(key => key.StartsWith("booru.ui.watcher.msg.", StringComparison.Ordinal)
            || key is "booru.ui.watcher.created" or "booru.ui.watcher.duplicate" or "booru.ui.watcher.createFailed"))
            yield return BooruText.Notice(new BooruNotice(BooruNoticeKind.Info, key, new object?[] { now, 3 }));
        yield return BooruText.Notice(new BooruNotice(BooruNoticeKind.Warning, "booru.ui.status.cooldown", new object?[] { now, "e621" }));
    }

    [BooruSharedTheory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("ru")]
    public void EveryStateRendersInTheLiveLanguage(string code)
    {
        Texts.SetLanguage(code);
        foreach (string text in RenderEverything())
        {
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotContain("booru.ui.", text);
            Assert.DoesNotMatch(Placeholder, text);
        }
    }

    [BooruSharedTheory]
    [InlineData("danbooru", "Danbooru")]
    [InlineData("gelbooru", "Gelbooru")]
    public void ARateLimitTextNamesTheTimeAndStatesNothingIsSentUntilThen(string providerId, string providerName)
    {
        DateTimeOffset until = new(2026, 11, 12, 10, 5, 0, TimeSpan.Zero);
        BooruSearchView view = new(providerId, providerName, BooruInputMode.Tags, "cat", new BooruParsedInput(BooruInputKind.Tags, "cat"),
            BooruSearchStatus.RateLimited, "cat", null, 1, false, ImmutableArray<BooruResultRowView>.Empty, until, "x", null);
        string text = BooruText.SearchStatus(view, paused: true);
        Assert.Contains(view.ProviderName, text);
        Assert.DoesNotContain("429", text);
        Assert.Contains(BooruText.Time(until), text);
        Assert.Contains("nothing is sent", text);
        Assert.Contains("pause is over", BooruText.SearchStatus(view, paused: false));
    }

    [BooruSharedFact]
    public void FailureSentencesShowOnlyTheMachineCodeAndTheCodeMappingCanBeReplaced()
    {
        Func<string?, string> original = BooruText.CodeText;
        try
        {
            // MainWindow installs a localized formatter. Start with an explicit raw-code formatter.
            BooruText.CodeText = code => code ?? "error";
            BooruSearchView view = new("danbooru", "Danbooru", BooruInputMode.Tags, "cat", new BooruParsedInput(BooruInputKind.Tags, "cat"),
                BooruSearchStatus.Failed, "cat", null, 1, false, ImmutableArray<BooruResultRowView>.Empty, null, "http-timeout", null);
            Assert.Contains("(http-timeout)", BooruText.SearchStatus(view, false));
            BooruText.CodeText = code => "mapped:" + code;
            Assert.Contains("(mapped:http-timeout)", BooruText.SearchStatus(view, false));
            Assert.Contains("(mapped:store)", BooruText.Notice(new BooruNotice(BooruNoticeKind.Error, "booru.ui.watcher.createFailed", new object?[] { "store" })));
            Assert.Contains("(mapped:x)", BooruText.Load(new BooruResultRowView(BooruUiFixtures.Post("1"), BooruRowLoad.Failed, "x"))!);
        }
        finally { BooruText.CodeText = original; }
    }

    [BooruSharedFact]
    public void OriginalCancellationUsesTheDownloadStatusAndKeepsFailureMessagesSeparate()
    {
        Func<string?, string> original = BooruText.CodeText;
        try
        {
            BooruText.CodeText = BooruCodeTexts.Localized;
            BooruResultRowView cancelled = new(BooruUiFixtures.Post("420102"), BooruRowLoad.Failed, BooruCodes.Cancelled)
            {
                Local = new(BooruLocalState.Cancelled)
            };
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                string? status = Texts.Own("downloads.watcher.finding.Cancelled");
                Assert.NotNull(status);
                Assert.Equal(status, BooruText.LocalLoad(cancelled));
                Assert.Equal(status, BooruText.Load(cancelled with { Local = default })); // A confirmed cancel before the catalog refresh.

                string checkCancelled = Texts.T(BooruCodes.Key(BooruCodes.Cancelled));
                Assert.NotEqual(status, checkCancelled);
                BooruNotice check = new(BooruNoticeKind.Warning, "booru.ui.watcher.msg.failed", [BooruCodes.Cancelled]);
                Assert.Equal(Texts.T(check.Key, checkCancelled), BooruText.Notice(check));

                string notAdmitted = Texts.T(BooruCodes.Key(BooruCodes.NotAdmitted));
                Assert.Equal(Texts.T("booru.ui.load.Failed", notAdmitted),
                    BooruText.Load(cancelled with { LoadCode = BooruCodes.NotAdmitted, Local = new(BooruLocalState.NotAdmitted) }));
                string actionCancelled = Texts.T(BooruCodes.Key(BooruCodes.Canceled));
                Assert.Equal(Texts.T("booru.ui.load.Failed", actionCancelled),
                    BooruText.Load(cancelled with { LoadCode = BooruCodes.Canceled, Local = default }));
            }
        }
        finally { BooruText.CodeText = original; }
    }

    [BooruSharedFact]
    public void OriginalRetryUsesTheRetryActionInsteadOfTheSearchActionInEveryLanguage()
    {
        BooruResultRowView row = new(BooruUiFixtures.Post("42"));
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            string? retry = Texts.Own("action.retry");
            Assert.NotNull(retry);
            Assert.Equal(retry, BooruText.RetryOriginal(row));
        }
    }

    [BooruSharedFact]
    public void APluginBuildForAnotherSdkSaysWhatToDoInsteadOfARawCode()
    {
        BooruSearchView view = new("danbooru", "Danbooru", BooruInputMode.Tags, "blue_eyes", new BooruParsedInput(BooruInputKind.Tags, "blue_eyes"),
            BooruSearchStatus.Failed, "blue_eyes", null, 1, false, ImmutableArray<BooruResultRowView>.Empty, null, BooruText.SdkMismatchCode, null);
        string text = BooruText.SearchStatus(view, false);
        Assert.Equal(Texts.T("booru.ui.status.pluginMismatch", Texts.T("plugins.repair.review"), view.ProviderName), text);
        Assert.Contains("(sdk-mismatch)", text);
        // The whole route in one sentence: the dialog's shared name, confirm, restart.
        Assert.Contains("“Review bundled repairs”", text);
        Assert.Contains("confirm the current bundled Danbooru build", text);
        Assert.Contains("restart MeowChan", text);
        Assert.Contains("Nothing was loaded", text);
        // Every other failure keeps the generic sentence with its code.
        Assert.Contains("(plugin-error)", BooruText.SearchStatus(view with { Code = "plugin-error" }, false));
    }

    [Fact]
    public void SinglePostStatusNamesOnlyAnAvailableDownloadActionAcrossAllTwelveLanguages()
    {
        string[] allLanguages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).Distinct(StringComparer.Ordinal).ToArray();
        Assert.Equal(12, allLanguages.Length);
        string[] misleading =
        {
            "Nothing is loaded", "nichts geladen", "Nic se nenačte", "No se carga nada",
            "Rien n’est chargé", "Non viene caricato nulla", "何も読み込みません",
            "아무것도 불러오지 않습니다", "Nic nie jest wczytywane", "Nada é carregado",
            "Ничего не загружается", "不会加载任何内容"
        };
        BooruSearchView view = new("danbooru", "Danbooru", BooruInputMode.Post, "42",
            new BooruParsedInput(BooruInputKind.Post, PostId: "42"), BooruSearchStatus.Results,
            null, "42", 1, true, ImmutableArray<BooruResultRowView>.Empty, null, null, null);
        BooruResultRowView uncheckedRow = new(BooruUiFixtures.Post("42"));
        BooruResultRowView downloadable = uncheckedRow with { Local = new(BooruLocalState.NotLoaded) };
        foreach (string code in allLanguages)
        {
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            const string neutralKey = "booru.ui.status.postFound";
            Assert.Equal(new[] { "{0}" }, Placeholders(Texts.T("booru.ui.status.post")));
            string neutralTemplate = Texts.T(neutralKey);
            Assert.Equal(new[] { "{0}" }, Placeholders(neutralTemplate));
            if (code != "en") Assert.NotEqual(BuiltInCatalog.English[neutralKey], neutralTemplate);

            string action = Texts.T("booru.ui.load");
            string rendered = BooruText.SearchStatus(view with { Rows = [downloadable] }, paused: false);
            Assert.Contains("42", rendered, StringComparison.Ordinal);
            Assert.Contains(action, rendered, StringComparison.Ordinal);
            foreach (string phrase in misleading)
                Assert.DoesNotContain(phrase, rendered, StringComparison.OrdinalIgnoreCase);

            foreach (BooruSearchView withoutAction in new[]
            {
                view,
                view with { Rows = [uncheckedRow] },
                view with { Rows = [downloadable with { Load = BooruRowLoad.Failed }] },
                view with { Rows = [downloadable], LoadFilter = BooruLoadFilter.Saved }
            })
            {
                string neutral = BooruText.SearchStatus(withoutAction, paused: false);
                Assert.Equal(Texts.T(neutralKey, "42"), neutral);
                Assert.Contains("42", neutral, StringComparison.Ordinal);
                Assert.DoesNotContain(action, neutral, StringComparison.Ordinal);
            }
        }
    }
}
