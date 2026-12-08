using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.Rules;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class RulesEarlyDraftTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task StartEarlyLocalReadsLoadsFullRulesTemplatesAndChanSourcesReadOnly()
    {
        using TempDirectory profile = new();
        Configure(profile.Path);

        MediaRuleScope boardScope = MediaRuleScope.ForBoard("4chan", "g");
        MediaRule globalRule = new(MediaRuleScope.Global, enabled: true,
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "jpg", "png" }),
            sizeLimit: new MediaSizeLimit(MediaSizeLimitMode.Limited, 10L * 1024 * 1024));
        MediaRule boardRule = new(boardScope, enabled: true,
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "webm" }),
            sizeLimit: MediaSizeLimit.Unlimited);
        RuleTemplate seededTemplate = new(Guid.NewGuid(), "Images only",
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "jpg", "png" }));

        string expectedRuleRevision;
        using (ProfileLease seedLease = ProfileLease.Acquire(profile.Path))
        {
            MediaRuleStore ruleStore = new(profile.Path, seedLease);
            MediaRuleLoadResult initialRules = await ruleStore.LoadAsync();
            MediaRuleSet savedRules = await ruleStore.SaveAsync(new[] { globalRule, boardRule }, initialRules.RuleSet.Revision);
            expectedRuleRevision = savedRules.Revision;

            RuleTemplateStore templateStore = new(profile.Path, seedLease);
            RuleTemplateLoadResult initialTemplates = await templateStore.LoadAsync();
            await templateStore.SaveAsync(new[] { seededTemplate }, initialTemplates.Catalog.Revision);
        }

        var switches = new ChanSiteSwitches(profile.Path);
        Assert.True(switches.EnableBundledDefaultsForNewProfile());
        Assert.True(switches.SetEnabled(ChanSourceFamilies.Vichan, "wizchan", true));
        string sourceFile = Path.Combine(profile.Path, ChanSiteSwitches.FileName);
        byte[] sourceBytes = await File.ReadAllBytesAsync(sourceFile);

        await using DesktopSessionHost host = new(profile.Path, pluginTransportFactory: () => new HttpClient(new Offline()));
        Assert.Equal(DesktopSessionState.Starting, host.State);
        Assert.False(host.RulesReadable);
        Assert.Null(host.TryGetConfirmedMediaRules());

        host.StartEarlyLocalReadsForTests();
        await host.WaitForEarlyLocalReadsAsync().WaitAsync(Deadline);

        Assert.Equal(DesktopSessionState.Starting, host.State);
        Assert.True(host.RulesReadable);
        Assert.False(host.RulesLoadFailed);
        Assert.Null(host.EarlyRulesLoadError);
        Assert.True(host.ChanSourcesEarlyReadable);
        Assert.False(host.EarlyChanSourcesUnreadable);
        Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(sourceFile));

        MediaRuleSet confirmed = Assert.IsType<MediaRuleSet>(host.TryGetConfirmedMediaRules());
        Assert.Equal(expectedRuleRevision, confirmed.Revision);
        Assert.Equal(2, confirmed.Rules.Count);
        Assert.Contains(confirmed.Rules, rule => rule.Scope == MediaRuleScope.Global);
        Assert.Contains(confirmed.Rules, rule => rule.Scope == boardScope);

        RuleTemplateLoadResult templates = await host.LoadRuleTemplatesReadOnlyAsync();
        Assert.Single(templates.Catalog.Templates);
        Assert.Equal(seededTemplate.Id, templates.Catalog.Templates[0].Id);
    }

    [Fact]
    public async Task CorruptMediaRulesAndUnreadableChanSourcesFailClosedInsteadOfShowingEmpty()
    {
        using TempDirectory profile = new();
        Configure(profile.Path);

        await File.WriteAllTextAsync(Path.Combine(profile.Path, "media_rules.json"), "{ invalid json");
        await File.WriteAllTextAsync(Path.Combine(profile.Path, ChanSiteSwitches.FileName), "{ invalid json");

        await using DesktopSessionHost host = new(profile.Path, pluginTransportFactory: () => new HttpClient(new Offline()));
        host.StartEarlyLocalReadsForTests();
        await host.WaitForEarlyLocalReadsAsync().WaitAsync(Deadline);

        Assert.False(host.RulesReadable);
        Assert.True(host.RulesLoadFailed);
        Assert.False(string.IsNullOrWhiteSpace(host.EarlyRulesLoadError));
        Assert.Null(host.TryGetConfirmedMediaRules());
        Assert.False(host.ChanSourcesEarlyReadable);
        Assert.True(host.EarlyChanSourcesUnreadable);

        string loadError = host.EarlyRulesLoadError!;
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            RulesPage page = new(() => throw new InvalidDataException(loadError),
                (_, _) => throw new InvalidOperationException("Must never save on corrupt rules."),
                deferInitialLoad: true);
            try
            {
                page.SetEarlyState(rulesReadable: false, pluginsReady: false, sessionReady: false, rulesLoadError: loadError);
                Assert.True(page.HasError);
                Assert.Contains(loadError, page.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
                Assert.False(page.IsEditable);
                Assert.False(page.CanPersistRules);
                Assert.False(page.CanSave);
                Assert.False(page.FindControl<Button>("CreateFirstRuleButton")!.IsVisible);
            }
            finally
            {
                page.EndLifetime();
            }
        });
    }

    [Fact]
    public void EarlyDraftEditsBeforeReadyRefuseSaveAndPreserveDraftOnExternalRevisionConflict() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaRuleScope boardScope = MediaRuleScope.ForBoard("4chan", "g");
            MediaRuleScope unrelatedScope = MediaRuleScope.ForBoard("4chan", "a");

            MediaRuleSet live = new("rev-1", new[]
            {
                new MediaRule(MediaRuleScope.Global, enabled: true,
                    types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "jpg" }),
                    sizeLimit: MediaSizeLimit.Unlimited),
                new MediaRule(boardScope, enabled: true,
                    types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "png" }),
                    sizeLimit: new MediaSizeLimit(MediaSizeLimitMode.Limited, 10L * 1024 * 1024))
            });

            int writes = 0;
            string? savedExpectedRevision = null;
            MediaRule[]? savedRules = null;

            RulesPage page = new(() => live, (rules, expectedRevision) =>
            {
                writes++;
                savedExpectedRevision = expectedRevision;
                savedRules = rules.ToArray();
                live = new MediaRuleSet("rev-saved-" + writes, savedRules);
                return Task.FromResult(live);
            }, deferInitialLoad: true);

            try
            {
                // Before RulesReadable: honest loading state, no error, no edit/save.
                page.SetEarlyState(rulesReadable: false, pluginsReady: false, sessionReady: false);
                Assert.False(page.HasError);
                Assert.False(page.IsEditable);
                Assert.False(page.CanPersistRules);
                Assert.False(page.CanSave);

                // RulesReadable arrives before SessionReady: local drafting works, persistence stays blocked.
                page.SetEarlyState(rulesReadable: true, pluginsReady: false, sessionReady: false);
                Assert.True(page.IsRulesReadable);
                Assert.True(page.IsEditable);
                Assert.False(page.CanPersistRules);
                Assert.False(page.CanSave);

                page.EditScope(boardScope);
                page.TypesMode = (int)MediaTypeSelectionMode.Selected;
                page.ExtensionsText = "webp";
                page.SizeMode = (int)MediaSizeLimitMode.Limited;
                page.MegabytesText = "12";

                Assert.False(page.CanSave);
                Assert.False(await page.SaveCurrentAsync());
                await page.ToggleRuleAsync(MediaRuleScope.Global);
                await page.DeleteRuleAsync(MediaRuleScope.Global);
                Assert.Equal(0, writes);

                // Unrelated scope changes externally before Ready: draft rebases silently with all user edits intact.
                live = new MediaRuleSet("rev-2", live.Rules.Append(new MediaRule(unrelatedScope, enabled: false)));
                page.SetEarlyState(rulesReadable: true, pluginsReady: true, sessionReady: true);

                Assert.True(page.CanPersistRules);
                Assert.True(page.CanSave);
                Assert.Equal("webp", page.ExtensionsText);
                Assert.Equal("12", page.MegabytesText);

                // Conflicting external change on the drafted scope itself: draft is preserved, conflict is explained, save is refused.
                live = new MediaRuleSet("rev-3", live.Rules.Where(rule => rule.Scope != boardScope).Append(
                    new MediaRule(boardScope, enabled: true,
                        types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, new[] { "gif" }),
                        sizeLimit: new MediaSizeLimit(MediaSizeLimitMode.Limited, 5L * 1024 * 1024))));
                page.RefreshConfirmedRules();

                Assert.False(page.CanSave);
                Assert.True(page.HasValidationError);
                Assert.Equal(RulesPluginsEarlyCatalog.T("rules.early.draftPreservedConflict"), page.ValidationMessage);
                Assert.Equal("webp", page.ExtensionsText);
                Assert.Equal("12", page.MegabytesText);
                Assert.False(await page.SaveCurrentAsync());
                Assert.Equal(0, writes);

                // Explicit rebase keeps the user's draft intact and saves against rev-3.
                Assert.True(page.RebaseStaleDraftToConfirmed());
                Assert.True(page.CanSave);
                Assert.Equal("webp", page.ExtensionsText);
                Assert.Equal("12", page.MegabytesText);
                Assert.True(await page.SaveCurrentAsync());
                Assert.Equal(1, writes);
                Assert.Equal("rev-3", savedExpectedRevision);
                Assert.NotNull(savedRules);
                Assert.Contains(savedRules!, rule => rule.Scope == unrelatedScope);
                Assert.Contains(savedRules!, rule => rule.Scope == boardScope && rule.Types.Extensions.SequenceEqual(new[] { ".webp" }));
            }
            finally
            {
                page.EndLifetime();
            }
        });

    [Fact]
    public void EarlyCatalogKeysExistInAllTenBundledLanguagePacksWithOwnedPrefixes()
    {
        string[] expectedKeys = RulesPluginsEarlyCatalog.Entries.Select(entry => entry.Key).ToArray();
        Assert.NotEmpty(expectedKeys);
        Assert.All(expectedKeys, key => Assert.True(
            key.StartsWith("rules.early.", StringComparison.Ordinal) || key.StartsWith("plugins.early.", StringComparison.Ordinal),
            "Unexpected key prefix: " + key));
        Assert.All(RulesPluginsEarlyCatalog.Entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.English));
            Assert.False(string.IsNullOrWhiteSpace(entry.German));
        });

        string packsDirectory = PacksDirectory();
        string[] packFiles = Directory.GetFiles(packsDirectory, "*.json").OrderBy(path => path, StringComparer.Ordinal).ToArray();
        Assert.Equal(10, packFiles.Length);

        foreach (string file in packFiles)
        {
            using FileStream stream = File.OpenRead(file);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement strings = document.RootElement.GetProperty("strings");
            foreach (string key in expectedKeys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value),
                    $"Missing key '{key}' in {Path.GetFileName(file)}");
                Assert.False(string.IsNullOrWhiteSpace(value.GetString()),
                    $"Empty translation for '{key}' in {Path.GetFileName(file)}");
            }
        }
    }

    private static string PacksDirectory([CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../../Desktop/Localization/Packs"));

    private static void Configure(string profile) => new Config
    {
        DownloadPath = Path.Combine(profile, "media"),
        DownloadsPaused = true,
        SaveUrlsOnExit = true,
        AutomaticUpdateChecks = false,
        RecheckTimer = 3600,
        MinimumFreeSpaceGiB = 0
    }.SaveConfig(profile);

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("offline test transport"));
    }
}
