using System.Text.Json;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LanguagePackAuditRegressionTests : IDisposable
{
    public LanguagePackAuditRegressionTests() => Texts.Initialize();
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Fact]
    public void BrowserLinkHintShowsAllThreeSchemesInEveryLanguage()
    {
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            foreach (string key in BuiltInCatalog.English.Keys.Where(key => key.StartsWith("settings.browserLinks.", StringComparison.Ordinal)))
            {
                string text = Assert.IsType<string>(Texts.Own(key));
                Assert.False(string.IsNullOrWhiteSpace(text));
                Assert.DoesNotContain(" …", text);
                Assert.DoesNotContain("...", text);
            }
            string hint = Assert.IsType<string>(Texts.Own("settings.browserLinks.acceptHint"));
            Assert.Contains("meow-open://…", hint);
            Assert.Contains("meow-add://…", hint);
            Assert.Contains("meowchan://", hint);
            Assert.DoesNotContain("meowchan://", Texts.T("urlLaunch.browserLinksDisabled"));
        }
    }

    [Fact]
    public void SettingsWorkViewHintNamesTheSharedFooterTabsInEveryLanguage()
    {
        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            string hint = Assert.IsType<string>(Texts.Own("settings.modeHint"));
            foreach (string key in new[] { "nav.downloads", "nav.archive", "nav.media", "nav.settings" })
                Assert.Contains(Texts.T(key), hint, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void BooruDefaultsAndBuildRecoveryHavePackTranslations(string code)
    {
        Texts.SetLanguage(code);
        foreach (string key in new[] { "settings.footer.booruHint", "settings.footer.booruActions.hint",
            "booru.ui.repair.startup", "plugins.installedBuildChanged" })
        {
            Assert.NotEqual(BuiltInCatalog.English[key], Texts.T(key));
            Assert.NotEqual(key, Texts.T(key));
        }
        Assert.Empty(Texts.Warnings);
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void SourceNeutralBooruTextsNameNoSingleProvider(string code)
    {
        Texts.SetLanguage(code);
        foreach (string key in new[] { "workview.page.booru", "command.navigation.booru", "command.navigation.booru.tip",
            "settings.footer.booruActions.hint" })
            Assert.DoesNotContain("Danbooru", Texts.T(key), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void CooldownControlsAreTranslatedButProductNamesAreNot(string code)
    {
        Texts.SetLanguage(code);
        foreach (string key in new[]
        {
            "settings.unitHours", "budgets.booruRetryAfterCooldown", "budgets.booruRetryAfterCooldownHint",
            "booru.ui.watchers.resetCooldown", "booru.ui.watchers.resetCooldownHint", "booru.ui.watcher.msg.cooldownReset"
        })
        {
            Assert.False(string.IsNullOrWhiteSpace(Texts.T(key)));
            Assert.NotEqual(BuiltInCatalog.English[key], Texts.T(key));
        }
        foreach (string key in new[] { "nav.booru", "command.navigation.booru", "workview.page.booru", "booru.ui.title", "booru.media.source", "booru.media.badge", "detail.url", "search.scope.hash" })
            Assert.Equal(BuiltInCatalog.English[key], Texts.T(key));
        Assert.Empty(Texts.Warnings);
    }

    [Theory]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("zh-Hans")]
    public void EveryOmittedSingularUsesTheTranslatedBaseForAllCounts(string code)
    {
        using Stream stream = Texts.OpenBundledPack(code);
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement strings = document.RootElement.GetProperty("strings");
        Texts.SetLanguage(code);
        string[] singularKeys = BuiltInCatalog.English.Keys.Where(key => key.EndsWith(".one", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(singularKeys);
        foreach (string singular in singularKeys)
        {
            string key = singular[..^4];
            Assert.False(strings.TryGetProperty(singular, out _));
            Assert.True(strings.TryGetProperty(key, out JsonElement translation), "Missing translated base: " + key);
            Assert.Equal(translation.GetString(), Texts.T(key));
            foreach (int count in new[] { 0, 1, 2, 4, 21, 100 })
            {
                Assert.Equal(PluralRules.Other, PluralRules.Category(code, count));
                object?[] arguments = Enumerable.Repeat<object?>(count, 10).ToArray();
                Assert.Equal(Texts.T(key, arguments), Texts.Count(key, count, arguments));
            }
        }
        Assert.Empty(Texts.Warnings);
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void InlineTaggingGroupStatusDoesNotCarryTrailingWhitespace(string code)
    {
        Texts.SetLanguage(code);
        string text = Texts.T("tagging.status.group", "demo");

        // TaggingModeText.Start appends this complete sentence after one separator.
        // A trailing space here leaks into the status line (the French preview used to do that).
        Assert.Equal(text.TrimEnd(), text);
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void NoEditSentinelsRemainEmptyInEveryLanguageWithoutInvalidPackEntries(string code)
    {
        using Stream stream = Texts.OpenBundledPack(code);
        using JsonDocument document = JsonDocument.Parse(stream);
        Texts.SetLanguage(code);
        foreach (string key in new[] { "savedSearch.confirm.None", "savedSearch.prompt.None" })
        {
            Assert.Equal("", BuiltInCatalog.English[key]);
            Assert.Equal("", BuiltInCatalog.German[key]);
            Assert.False(document.RootElement.GetProperty("strings").TryGetProperty(key, out _));
            Assert.Equal("", Texts.T(key));
            Assert.Equal("", Texts.T(key, "unused editor name"));
        }
        Assert.Empty(Texts.Warnings);
    }

    [Fact]
    public void GermanAndEnglish120TerminologyStaysConsistent()
    {
        Texts.SetLanguage("en");
        foreach (KeyValuePair<string, string> entry in BuiltInCatalog.German)
        {
            if (entry.Key.StartsWith("shell.tagline.", StringComparison.Ordinal))
                continue;

            Assert.DoesNotContain("watcher", entry.Value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Plugin-Seite", entry.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("Quellen-Plugin", entry.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("Quellenplugins", entry.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("Marketplace", entry.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("Speicher und Limits", entry.Value, StringComparison.Ordinal);
        }

        Assert.Equal("The check was cancelled.", BuiltInCatalog.English["archive.localCheck.canceled"]);
        Assert.DoesNotContain("verifiziert", BuiltInCatalog.German["localTagger.invalid"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Marktplatz-Pakete", BuiltInCatalog.German["budgets.pluginSourcesPerWorkerHint"], StringComparison.Ordinal);
        string verificationHint = Texts.T("downloadStorage.verificationHoursHint", 12, 1, 24);
        Assert.Contains("Missing or altered files are queued for repair as soon as detected.", verificationHint, StringComparison.Ordinal);
        Assert.DoesNotContain("Check local files", verificationHint, StringComparison.Ordinal);
        Assert.DoesNotContain("Lokale Dateien prüfen", BuiltInCatalog.German["downloadStorage.verificationHoursHint"], StringComparison.Ordinal);
        Assert.DoesNotContain("‘", BuiltInCatalog.English["downloadStorage.verificationHoursHint"], StringComparison.Ordinal);
        Assert.DoesNotContain("‘", BuiltInCatalog.English["budgets.verificationBacklogHint"], StringComparison.Ordinal);
        Assert.DoesNotContain("‘", BuiltInCatalog.English["media.collections.threadSet"], StringComparison.Ordinal);
        Assert.Contains(BuiltInCatalog.English["booru.accounts.grantWatcher"], BuiltInCatalog.English["downloads.watcher.accountRequired"], StringComparison.Ordinal);
        Assert.Contains(BuiltInCatalog.German["booru.accounts.grantWatcher"], BuiltInCatalog.German["downloads.watcher.accountRequired"], StringComparison.Ordinal);
        Assert.Contains(BuiltInCatalog.English["settings.storageLimits"], BuiltInCatalog.English["media.collections.limit"], StringComparison.Ordinal);
        Assert.Contains(BuiltInCatalog.German["settings.storageLimits"], BuiltInCatalog.German["media.collections.limit"], StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void CrossReferencedUiLabelsAnd120GlossaryTermsStayAligned(string code)
    {
        Texts.SetLanguage(code);

        Assert.Contains(Texts.T("booru.accounts.grantWatcher"), Texts.T("downloads.watcher.accountRequired"), StringComparison.Ordinal);
        Assert.Contains(Texts.T("booru.accounts.title"), Texts.T("booru.disabledSource.accountSeparate"), StringComparison.Ordinal);
        Assert.Contains(Texts.T("settings.storageLimits"), Texts.T("media.collections.limit", 50), StringComparison.Ordinal);
        Assert.DoesNotContain("Marketplace", Texts.T("budgets.pluginSourcesPerWorkerHint", 4, 1, 16), StringComparison.Ordinal);

        foreach (string key in new[]
        {
            "settings.unitMilliseconds",
            "budgets.completionScanVisibleMilliseconds",
            "budgets.completionScanVisibleMillisecondsHint",
            "budgets.completionScanTrayMilliseconds",
            "budgets.completionScanTrayMillisecondsHint",
            "budgets.downloadTrimAfterJobs",
            "budgets.downloadTrimAfterJobsHint",
            "settings.parallelDownloadsPerSource",
            "settings.parallelDownloadsPerSourceHint",
            "work.confirmLocation",
            "work.unconfirmedFiles",
            "work.confirmLocationSummary"
        })
        {
            string value = Texts.T(key);
            Assert.False(string.IsNullOrWhiteSpace(value));
            Assert.NotEqual(BuiltInCatalog.English[key], value);
            Assert.NotEqual(key, value);
        }

        if (code == "ja")
        {
            Assert.DoesNotContain("ウォッチ", Texts.T("downloads.watcher.tab"), StringComparison.Ordinal);
            Assert.DoesNotContain("ウォッチ", Texts.T("downloads.watcher.accountRequired"), StringComparison.Ordinal);
            Assert.DoesNotContain("ウォッチ", Texts.T("booru.accounts.grantWatcher"), StringComparison.Ordinal);
        }
        else if (code == "fr")
        {
            Assert.Contains("justificatifs de vérification", Texts.T("downloadStorage.verificationHistoryHint", 4096, 1, 65536), StringComparison.Ordinal);
            Assert.DoesNotContain("greffons", Texts.T("budgets.pluginSourcesPerWorker"), StringComparison.OrdinalIgnoreCase);
        }
        else if (code == "it")
        {
            Assert.DoesNotContain("discussione", Texts.T("readerThreadInfo.failed"), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("discussioni", Texts.T("media.collections.threadSet"), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Empty(Texts.Warnings);
    }
}
