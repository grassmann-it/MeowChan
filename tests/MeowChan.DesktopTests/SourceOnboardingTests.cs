using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SourceOnboardingTests : IDisposable
{
    public SourceOnboardingTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Theory]
    [InlineData("danbooru")]
    [InlineData("e621")]
    [InlineData("e926")]
    [InlineData("gelbooru.com")]
    [InlineData("safebooru")]
    [InlineData("safebooruorg")]
    [InlineData("konachan")]
    [InlineData("yandere")]
    [InlineData("derpibooru")]
    [InlineData("aibooru")]
    public void DefaultBooruEnabledIsTrueForAllBundledAndFutureSources(string sourceId)
    {
        Assert.True(ChanSiteSwitches.DefaultBooruEnabled(sourceId));
        using TempDirectory profile = new();
        ChanSiteSwitches switches = new(profile.Path);
        Assert.Equal(ChanSiteSwitches.DefaultBooruEnabled(sourceId, bundledDefaults: false), switches.IsBooruEnabled(sourceId));
        switches.EnableBundledDefaultsForNewProfile();
        Assert.True(switches.IsBooruEnabled(sourceId));
        Assert.True(new ChanSiteSwitches(profile.Path).IsBooruEnabled(sourceId));
        if (ChanSiteSwitches.HasBooruSwitch(sourceId))
        {
            Assert.True(switches.SetBooruEnabled(sourceId, false));
            Assert.False(switches.IsBooruEnabled(sourceId));
            ChanSiteSwitches reloaded = new(profile.Path);
            Assert.False(reloaded.IsBooruEnabled(sourceId));
        }
    }

    [Fact]
    public void GelbooruNeedsOptInEvenWithBundledDefaults()
    {
        using TempDirectory profile = new();
        ChanSiteSwitches switches = new(profile.Path);
        Assert.False(switches.IsBooruEnabled("gelbooru"));
        Assert.False(switches.IsBooruEnabled("aibooru"));
        Assert.True(switches.IsBooruEnabled("danbooru"));
        Assert.True(switches.EnableBundledDefaultsForNewProfile());
        Assert.False(switches.IsBooruEnabled("gelbooru"));
        Assert.True(switches.IsBooruEnabled("aibooru"));
        Assert.True(switches.IsBooruEnabled("safebooruorg"));
        Assert.True(switches.SetBooruEnabled("gelbooru", true));
        Assert.True(new ChanSiteSwitches(profile.Path).IsBooruEnabled("gelbooru"));
    }

    [Fact]
    public void FreshProfileUsesBundledDefaultsBeforeSetupAndPersistsOptOut() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using DesktopPluginFixtures transport = new() { RejectAll = true };
        await using (DesktopSessionHost host = new(profile.Path, providers: null, pluginTransportFactory: transport.Client,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, transport.Client(), disableEnvironment: () => "1")))
        {
            await host.StartAsync();
            Assert.True(host.Config.FirstRunSetupPending);
            var sources = host.GetBundledSources();
            BundledSourceInfo kohlchan = Assert.Single(sources, source => source.SourceId == "kohlchan");
            Assert.True(kohlchan.IsExperimental);
            Assert.False(kohlchan.CanEnableInBulk);
            Assert.Contains(sources, source => source.SourceId == "zzzchan");
            Assert.Contains(sources, source => source.SourceId == "konachan");
            foreach (string id in ChanSourceFamilies.NewProfileOnlySources)
            {
                BundledSourceInfo site = Assert.Single(sources, source => source.SourceId == id);
                Assert.Equal((ChanSourceFamilies.ExperimentalImageboards, BundledSourceKind.Chan, true, true, true),
                    (site.PluginId, site.Kind, site.IsEnabledNow, site.HasSiteSwitch, site.IsExperimental));
            }
            BundledSourceInfo dobrochan = Assert.Single(sources, source => source.SourceId == "dobrochan");
            Assert.Equal((ChanSourceFamilies.Vichan, BundledSourceKind.Chan, true, true),
                (dobrochan.PluginId, dobrochan.Kind, dobrochan.IsEnabledNow, dobrochan.HasSiteSwitch));
            PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
            BundledSourceInfo aibooru = Assert.Single(sources, source => source.SourceId == "aibooru");
            Assert.Equal(("meowchan.official.danbooru", "AIBooru", true), (aibooru.PluginId, aibooru.DisplayName, aibooru.HasSiteSwitch));
            Assert.False(aibooru.RequiresAccount);
            var aiAccount = Assert.Single(plugins.GetBooruAccounts(), entry => entry.Source.SourceId == aibooru.SourceId);
            Assert.Equal("https://aibooru.online", aiAccount.Scope.Origin);
            Assert.Equal(BooruAccountScheme.Basic, aiAccount.Descriptor.Scheme);
            BundledSourceInfo derpibooru = Assert.Single(sources, source => source.SourceId == "derpibooru");
            Assert.Equal("meowchan.official.philomena", derpibooru.PluginId);
            Assert.True(derpibooru.HasSiteSwitch);
            Assert.True(plugins.BooruSources["derpibooru"].SupportsWorkbench);
            Assert.False(plugins.BooruSources["derpibooru"].SupportsWatchers);
            var philomenaAccount = Assert.Single(plugins.GetBooruAccounts(), entry => entry.Source.SourceId == derpibooru.SourceId);
            Assert.Equal("https://derpibooru.org", philomenaAccount.Scope.Origin);
            Assert.Equal(BooruAccountAccess.Optional, philomenaAccount.Descriptor.Access);
            BundledSourceInfo gelbooru = Assert.Single(sources, source => source.SourceId == "gelbooru");
            Assert.False(gelbooru.IsEnabledNow);
            Assert.True(gelbooru.RequiresAccount);
            Assert.False(gelbooru.CanEnableInBulk);
            Assert.All(sources.Where(source => source.SourceId != "gelbooru"), source => Assert.True(source.IsEnabledNow, source.SourceId));
            await BooruTestSupport.WaitAsync(() => host.BooruContent is not null, "content rules available during setup");
            var rules = await host.ReadBooruContentForEditAsync();
            await host.SaveBooruContentAsync(new(rules, BooruPostClaimRating.General, ""));
            string downloadPath = Path.Combine(profile.Path, "media");
            Directory.CreateDirectory(downloadPath);
            Assert.True((await host.CompleteFirstRunSetupAsync(new(downloadPath, host.Config.BandwidthLimiter,
                host.Config.MaxParallelDownloads, [new(ChanSourceFamilies.Jschan, "zzzchan", false),
                    new(dobrochan.PluginId, dobrochan.SourceId, false),
                    new(aibooru.PluginId, aibooru.SourceId, false)]))).Persisted);
            Assert.False(host.Plugins.BooruSources[aibooru.SourceId].IsSourceEnabled);
            Assert.True(host.Plugins.BooruSources["danbooru"].IsSourceEnabled);
            Assert.Equal(BooruPostClaimRating.General, (await host.ReadBooruContentForEditAsync()).Settings.MaximumRating);
            Assert.Empty(transport.Requests);
        }
        ChanSiteSwitches reopened = new(profile.Path);
        Assert.True(reopened.UsesBundledDefaults);
        Assert.True(reopened.IsEnabled(ChanSourceFamilies.Vichan, "wizchan"));
        Assert.False(reopened.IsEnabled(ChanSourceFamilies.Vichan, "dobrochan"));
        Assert.False(reopened.IsEnabled(ChanSourceFamilies.Jschan, "zzzchan"));
        Assert.True(reopened.IsBooruEnabled("konachan"));
        Assert.False(reopened.IsBooruEnabled("aibooru"));
        Assert.False(reopened.IsBooruEnabled("gelbooru"));
        Assert.True(reopened.IsBooruEnabled("danbooru"));
        Assert.True(reopened.IsBooruEnabled("derpibooru"));
        Assert.False(Config.LoadConfig(profile.Path).FirstRunSetupPending);
    });

    [Fact]
    public void UnreadableSiteSwitchesStillFailClosed()
    {
        using TempDirectory profile = new();
        File.WriteAllText(Path.Combine(profile.Path, ChanSiteSwitches.FileName), "{damaged");
        ChanSiteSwitches switches = new(profile.Path);
        Assert.False(switches.IsBooruEnabled("e926"));
        Assert.False(switches.IsBooruEnabled("konachan"));
        Assert.False(switches.IsBooruEnabled("derpibooru"));
        Assert.True(switches.IsUnreadable);
    }

    [Fact]
    public async Task FamilySiteStaysOffWhenTheMasterSwitchConflictsOrCannotBeWritten()
    {
        using TempDirectory profile = new();
        using DesktopPluginFixtures transport = new() { RejectAll = true };
        new Config { FirstRunSetupVersion = 1, AutomaticUpdateChecks = false }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = new(profile.Path, providers: null, pluginTransportFactory: transport.Client,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await host.StartAsync();
        PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
        BundledSourceInfo source = Assert.Single(host.GetBundledSources(), item => item.SourceId == "konachan");
        Assert.False(plugins.BooruSiteEnabled(source.PluginId, source.SourceId));
        var initial = await plugins.ProfileStore.ReadAsync();
        var disabled = await plugins.ProfileStore.SetEnabledAsync(source.PluginId, false, initial.Revision);
        var otherPlugin = disabled.Plugins.First(item => item.PluginId != source.PluginId);
        var current = await plugins.ProfileStore.SetEnabledAsync(otherPlugin.PluginId, !otherPlugin.Enabled, disabled.Revision);

        await Assert.ThrowsAsync<PluginProfileConflictException>(() => plugins.SetSourceSwitchesAsync(
            source.PluginId, source.SourceId, true, false, disabled.Revision));
        Assert.False(plugins.BooruSiteEnabled(source.PluginId, source.SourceId));
        Assert.False(new ChanSiteSwitches(profile.Path).IsBooruEnabled(source.SourceId));
        Assert.False(Assert.Single((await plugins.ProfileStore.ReadAsync()).Plugins, item => item.PluginId == source.PluginId).Enabled);

        // Remove the staged master write after a real site write to force the replace to fail.
        await Assert.ThrowsAnyAsync<IOException>(() => plugins.ProfileStore.SetEnabledWithPreparationAsync(
            source.PluginId, true, current.Revision, () =>
            {
                string staged = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(plugins.ProfileStore.StorePath)!, ".state-*.tmp"));
                Assert.True(plugins.SetBooruSiteEnabled(source.SourceId, true));
                File.Delete(staged);
                return () => Assert.True(plugins.SetBooruSiteEnabled(source.SourceId, false));
            }, CancellationToken.None));
        Assert.False(plugins.BooruSiteEnabled(source.PluginId, source.SourceId));
        Assert.False(new ChanSiteSwitches(profile.Path).IsBooruEnabled(source.SourceId));
        Assert.False(Assert.Single((await plugins.ProfileStore.ReadAsync()).Plugins, item => item.PluginId == source.PluginId).Enabled);

        await plugins.SetSourceSwitchesAsync(source.PluginId, source.SourceId, true, false, current.Revision);
        Assert.True(new ChanSiteSwitches(profile.Path).IsBooruEnabled(source.SourceId));
        Assert.True(Assert.Single((await plugins.ProfileStore.ReadAsync()).Plugins, item => item.PluginId == source.PluginId).Enabled);
    }

    [Fact]
    public void BooruSourceAddressRecognizesAllBundledAndFutureBooruUrls()
    {
        (SourceDescription, string?)[] known =
        [
            (MakeBooruSource("danbooru", "Danbooru", "danbooru.donmai.us"), "meowchan.official.danbooru"),
            (MakeBooruSource("e621", "e621", "e621.net"), "meowchan.official.e621"),
            (MakeBooruSource("e926", "e926", "e926.net"), "meowchan.official.e621"),
            (MakeBooruSource("safebooruorg", "Safebooru (safebooru.org)", "safebooru.org"), "meowchan.official.gelbooru02"),
            (MakeBooruSource("gelbooru", "Gelbooru (gelbooru.com)", "gelbooru.com"), "meowchan.official.gelbooru02"),
            (MakeBooruSource("konachan", "Konachan (konachan.com)", "konachan.com"), "meowchan.official.moebooru"),
            (MakeBooruSource("yandere", "yande.re", "yande.re"), "meowchan.official.moebooru"),
            (DanbooruTestPlugin.Plugin.Describe().Sources.Single(source => source.SourceId == "aibooru"), "meowchan.official.danbooru")
        ];

        Assert.True(BooruSourceAddress.TryParse("https://danbooru.donmai.us/posts/42", known, out var dan));
        Assert.Equal(("danbooru", DanbooruAddressKind.Post, "42"), (dan!.SourceId, dan.Kind, dan.PostId));

        Assert.True(BooruSourceAddress.TryParse("https://e621.net/posts?tags=cat", known, out var e621));
        Assert.Equal(("e621", DanbooruAddressKind.Search, "cat"), (e621!.SourceId, e621.Kind, e621.Tags));

        Assert.True(BooruSourceAddress.TryParse("https://safebooru.org/index.php?page=post&s=view&id=99", known, out var sb));
        Assert.Equal(("safebooruorg", DanbooruAddressKind.Post, "99"), (sb!.SourceId, sb.Kind, sb.PostId));

        Assert.True(BooruSourceAddress.TryParse("https://gelbooru.com/index.php?page=post&s=view&id=99", known, out var gb));
        Assert.Equal(("gelbooru", DanbooruAddressKind.Post, "99"), (gb!.SourceId, gb.Kind, gb.PostId));
        Assert.True(BooruSourceAddress.TryParse("https://gelbooru.com/index.php?page=post&s=list&tags=scenery", known, out var gelSearch));
        Assert.Equal(("gelbooru", DanbooruAddressKind.Search, "scenery"), (gelSearch!.SourceId, gelSearch.Kind, gelSearch.Tags));
        Assert.False(BooruSourceAddress.TryParse("https://img3.gelbooru.com/index.php?page=post&s=view&id=99", known, out _));

        Assert.True(BooruSourceAddress.TryParse("https://konachan.com/post/show/77", known, out var ko));
        Assert.Equal(("konachan", DanbooruAddressKind.Post, "77"), (ko!.SourceId, ko.Kind, ko.PostId));

        Assert.True(BooruSourceAddress.TryParse("https://yande.re/post?tags=sky", known, out var yr));
        Assert.Equal(("yandere", DanbooruAddressKind.Search, "sky"), (yr!.SourceId, yr.Kind, yr.Tags));

        Assert.True(BooruSourceAddress.TryParse("https://aibooru.online/posts?tags=landscape", known, out var ai));
        Assert.Equal(("aibooru", DanbooruAddressKind.Search, "landscape"), (ai!.SourceId, ai.Kind, ai.Tags));
        Assert.True(BooruSourceAddress.TryParse("https://aibooru.online/posts/42.json", known, out var aibPost));
        Assert.Equal(("aibooru", "42", "https://aibooru.online/posts/42"),
            (aibPost!.SourceId, aibPost.PostId, aibPost.CanonicalText));
        Assert.False(BooruSourceAddress.TryParse("https://aibooru.ovh/posts/42", known, out _));
        Assert.False(BooruSourceAddress.TryParse("https://cdn.aibooru.download/posts/42", known, out _));

        Assert.False(BooruSourceAddress.TryParse("https://unknown.example/posts/42", known, out _));
    }

    [Fact]
    public void BooruPostPasteMatchesAnIdnWebsiteAndItsSeparateMetadataHost()
    {
        const string sourceId = "custombooru";
        const string pluginId = "test.custombooru";
        SourceDescription source = MakeBooruSource(sourceId, "Custom Booru", "api.example") with
        {
            BaseUri = new("https://bücher.example/"),
            HttpHosts = [new("api.example", HttpHostPurpose.Metadata), new("media.example", HttpHostPurpose.OriginalMedia)]
        };
        (SourceDescription, string?)[] known = [(source, pluginId)];

        foreach (string url in new[]
        {
            "https://bücher.example/posts/42",
            "https://xn--bcher-kva.example/posts/42",
            "https://api.example/posts/42.json"
        })
        {
            Assert.True(BooruSourceAddress.TryParse(url, known, out var address));
            Assert.Equal((sourceId, pluginId, DanbooruAddressKind.Post, "42"),
                (address!.SourceId, address.PluginId, address.Kind, address.PostId));
        }

        Assert.False(BooruSourceAddress.TryParse("https://bücher.example:8443/posts/42", known, out _));
        Assert.False(BooruSourceAddress.TryParse("https://media.example/posts/42", known, out _));
        Assert.False(BooruSourceAddress.TryParse("https://bücher.example.other.example/posts/42", known, out _));
    }

    [Fact]
    public void FirstRunSetupSourcesStepDefaultsAllBundledOnSupportsContentSettingsLinkAndSkip() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        DownloadDestinationValidator validator = new(1, (path, _) => new(DownloadDestinationStatus.Ready, path));
        BundledSourceInfo[] sources =
        [
            new("meowchan.official.4chan", "4chan", "4chan", BundledSourceKind.Chan, true, false),
            new("meowchan.official.8kun", "8kun", "8kun", BundledSourceKind.Chan, true, false),
            new("meowchan.official.danbooru", "danbooru", "Danbooru", BundledSourceKind.Booru, true, false),
            new("meowchan.official.moebooru", "konachan", "Konachan (konachan.com)", BundledSourceKind.Booru, true, true)
        ];
        bool settingsLinkOpened = false;
        FirstRunSetupValues? accepted = null;
        FirstRunSetupWindow window = new(
            new Config { DownloadPath = directory.Path },
            values => { accepted = values; return Task.FromResult(new FirstRunSetupCommitResult(true)); },
            validator,
            bundledSources: sources,
            openContentSettings: _ => { settingsLinkOpened = true; return Task.CompletedTask; });
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(window.HasSourceStep);
            Border section = window.FindControl<Border>("SetupSourcesSection")!;
            Assert.True(section.IsVisible);
            StackPanel booruGroup = window.FindControl<StackPanel>("SetupBooruSourcesGroup")!;
            TextBlock warning = window.FindControl<TextBlock>("SetupSourcesContentWarning")!;
            Assert.Contains(warning, booruGroup.Children);
            Assert.Equal(Texts.T("setup.sources.explicitWarning"), warning.Text);

            CheckBox[] toggles = section.GetVisualDescendants().OfType<CheckBox>().ToArray();
            Assert.Equal(4, toggles.Length);
            Assert.All(toggles, toggle => Assert.True(toggle.IsChecked == true));

            Button settingsLink = window.FindControl<Button>("SetupSourcesSettingsLink")!;
            Assert.Contains(settingsLink, booruGroup.Children);
            Assert.True(settingsLink.IsVisible);
            Click(settingsLink);
            await BooruTestSupport.WaitAsync(() => settingsLinkOpened, "content settings link callback");

            CheckBox konachanToggle = Assert.Single(toggles, t => AutomationProperties.GetAutomationId(t) == "SetupSourceToggle:konachan");
            konachanToggle.IsChecked = false;

            // Language refresh updates labels while preserving the user's unchecked source.
            Texts.SetLanguage("de");
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            Assert.Equal(Texts.T("setup.sources.heading"), window.FindControl<TextBlock>("SetupSourcesHeading")!.Text);
            Assert.False(konachanToggle.IsChecked == true);

            // Skip sources hides the group and restores defaults (all enabled).
            Button skip = window.FindControl<Button>("SetupSourcesSkipButton")!;
            Click(skip);
            Assert.True(window.SourcesSkipped);
            Assert.False(window.FindControl<Panel>("SetupSourcesGroups")!.IsVisible);
            Assert.False(warning.IsEffectivelyVisible);
            Assert.False(settingsLink.IsEffectivelyVisible);
            // Toggle customize back on and uncheck konachan again before accepting.
            Click(skip);
            Assert.False(window.SourcesSkipped);
            konachanToggle.IsChecked = false;

            Click(window.FindControl<Button>("SetupAcceptButton")!);
            await BooruTestSupport.WaitAsync(() => accepted is not null, "first-run setup accept");
            Assert.NotNull(accepted!.SourceChoices);
            FirstRunSourceChoice choice = Assert.Single(accepted.SourceChoices!);
            Assert.Equal("konachan", choice.SourceId);
            Assert.False(choice.Enabled);
        }
        finally { if (window.IsVisible) window.Close(); }
    });

    [Fact]
    public void FirstRunBulkActionKeepsAccountAndExperimentalChoicesManual() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        DownloadDestinationValidator validator = new(1, (path, _) => new(DownloadDestinationStatus.Ready, path));
        BundledSourceInfo[] sources =
        [
            new("chan", "4chan", "4chan", BundledSourceKind.Chan, false, false),
            new("chan", "kohlchan", "Kohlchan", BundledSourceKind.Chan, false, false, IsExperimental: true),
            new("booru", "gelbooru", "Gelbooru.com", BundledSourceKind.Booru, false, true, RequiresAccount: true)
        ];
        FirstRunSetupValues? accepted = null;
        FirstRunSetupWindow window = new(
            new Config { DownloadPath = directory.Path },
            values => { accepted = values; return Task.FromResult(new FirstRunSetupCommitResult(true)); },
            validator, bundledSources: sources);
        try
        {
            window.Show();
            window.UpdateLayout();
            Button bulk = window.FindControl<Button>("SetupSourcesAllButton")!;
            CheckBox[] toggles = window.GetVisualDescendants().OfType<CheckBox>().ToArray();
            CheckBox FindToggle(string id) =>
                Assert.Single(toggles, toggle => AutomationProperties.GetAutomationId(toggle) == "SetupSourceToggle:" + id);
            CheckBox regular = FindToggle("4chan");
            CheckBox experimental = FindToggle("kohlchan");
            CheckBox account = FindToggle("gelbooru");
            TextBlock credentials = window.FindControl<TextBlock>("SetupGelbooruAccountHint")!;

            Assert.True(bulk.IsEnabled);
            Click(bulk);
            Assert.True(regular.IsChecked);
            Assert.False(experimental.IsChecked);
            Assert.False(account.IsChecked);
            Assert.False(bulk.IsEnabled);

            Texts.SetLanguage("de");
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            Assert.Equal(Texts.T("setup.sources.enableRegular"), bulk.Content);
            Assert.Contains(Texts.T("sources.maturity.experimental"), AutomationProperties.GetName(experimental));
            Assert.Equal(Texts.T("booru.accounts.required", "Gelbooru.com"), Assert.IsType<TextBlock>(account.Content).Text);
            Assert.True(credentials.IsEffectivelyVisible);
            Assert.Equal("Gelbooru.com benötigt einen API-Schlüssel und eine numerische Benutzer-ID.", credentials.Text);

            account.IsChecked = true;
            regular.IsChecked = false;
            Click(bulk);
            Assert.True(account.IsChecked);
            Assert.False(experimental.IsChecked);

            Click(window.FindControl<Button>("SetupAcceptButton")!);
            await BooruTestSupport.WaitAsync(() => accepted is not null, "first-run source choices");
            Assert.Equal(new[] { "4chan", "gelbooru" },
                accepted!.SourceChoices!.Where(choice => choice.Enabled).Select(choice => choice.SourceId));
        }
        finally { if (window.IsVisible) window.Close(); }
    });

    [Fact]
    public void FirstRunSetupKeepsSourceDraftWhileContentSettingsBecomeAvailable() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using DesktopPluginFixtures transport = new() { RejectAll = true };
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using DesktopSessionHost host = new(profile.Path, providers: null, pluginTransportFactory: transport.Client,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"))
        {
            BeforeBooruStartForTests = token => release.Task.WaitAsync(token)
        };
        await using MainWindow window = new(host);
        FirstRunSetupWindow? setup = null;
        try
        {
            window.Show();
            await window.StartupTimingRestoreTask;
            await BooruTestSupport.WaitAsync(() => (setup = window.OwnedWindows.OfType<FirstRunSetupWindow>()
                .SingleOrDefault(item => item.IsVisible)) != null, "first-run setup");
            FirstRunSetupWindow dialog = setup!;
            CheckBox konachan = Assert.Single(dialog.GetVisualDescendants().OfType<CheckBox>(),
                item => AutomationProperties.GetAutomationId(item) == "SetupSourceToggle:konachan");
            Button link = dialog.FindControl<Button>("SetupSourcesSettingsLink")!;
            konachan.IsChecked = false;
            Assert.True(link.IsVisible);
            Assert.False(link.IsEnabled);
            Click(link);
            Assert.True(dialog.IsVisible);
            Assert.False(konachan.IsChecked);

            release.TrySetResult();
            await BooruTestSupport.WaitAsync(() => link.IsEnabled, "content settings link enabled");
            Click(link);
            await BooruTestSupport.WaitAsync(() => dialog.OwnedWindows.OfType<BooruContentDialog>()
                .Any(item => item.IsVisible), "content settings dialog");
            Assert.Single(dialog.OwnedWindows.OfType<BooruContentDialog>()).Close();
            Assert.True(dialog.IsVisible);
            Assert.False(konachan.IsChecked);
        }
        finally
        {
            release.TrySetResult();
            if (setup is { IsVisible: true }) setup.Close();
        }
    });

    [Fact]
    public void DownloadsIntakeShowsInlineHintForDisabledSourceReportsErrorAndAdoptsOnSuccess() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(host);
        bool sourceEnabled = false;
        bool failNextEnable = true;
        int enableCalls = 0;
        window.FindDisabledSourceForUrlOverrideForTests = url => !sourceEnabled && url.Contains("boards.4chan.org", StringComparison.OrdinalIgnoreCase)
            ? new DisabledSourceMatch("meowchan.official.4chan", "4chan", "4chan", IsBooru: false, IsExperimental: false, MatchedUrl: url)
            : null;
        window.SetSourceEnabledOverrideForTests = (pluginId, sourceId, enabled) =>
        {
            enableCalls++;
            if (failNextEnable) return Task.FromResult(new SourceToggleResult(false, "Fixture write denied."));
            sourceEnabled = enabled;
            return Task.FromResult(new SourceToggleResult(true));
        };
        window.Show();
        await window.StartupTimingRestoreTask;

        TextBox input = window.FindControl<TextBox>("UrlInput")!;
        Border bar = window.FindControl<Border>("DownloadsDisabledSourceBar")!;
        TextBlock hint = window.FindControl<TextBlock>("DownloadsDisabledSourceText")!;
        Button activate = window.FindControl<Button>("DownloadsDisabledSourceActivate")!;
        TextBlock error = window.FindControl<TextBlock>("DownloadsDisabledSourceError")!;

        // Unknown URL does not show the inline disabled-source bar.
        input.Text = "https://unknown.example/thread/1";
        Dispatcher.UIThread.RunJobs();
        Assert.False(bar.IsVisible);

        // Known disabled source URL shows non-modal inline bar instead of an error.
        input.Text = "https://boards.4chan.org/g/thread/12345";
        Dispatcher.UIThread.RunJobs();
        Assert.True(bar.IsVisible);
        Assert.Equal(Texts.T("downloads.disabledSource.hint", "4chan"), hint.Text);
        Assert.False(input.Classes.Contains("workspace-invalid"));

        // Submitting while disabled keeps the URL and bar without showing an unsupported error.
        Click(window.FindControl<Button>("AddUrlButton")!);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        Assert.True(bar.IsVisible);
        Assert.False(input.Classes.Contains("workspace-invalid"));

        // Failure on enable surfaces error visibly inside the inline bar.
        Click(activate);
        await BooruTestSupport.WaitAsync(() => enableCalls == 1 && error.IsVisible, "inline activation error");
        Assert.Equal("Fixture write denied.", error.Text);

        // Succeeding enable hides the bar and triggers URL adoption.
        failNextEnable = false;
        Click(activate);
        await BooruTestSupport.WaitAsync(() => sourceEnabled && !bar.IsVisible, "inline activation success");
        Assert.Equal(2, enableCalls);
    });

    [Fact]
    public void DownloadsInlineExperimentalSourceRequiresConsentBeforeAdmittingTheUrl() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using DesktopPluginFixtures transport = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, DownloadsPaused = true }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = new(profile.Path, providers: null, pluginTransportFactory: transport.Client,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(host);
        window.Show();
        await window.StartupTimingRestoreTask;
        TextBox input = window.FindControl<TextBox>("UrlInput")!;
        Button activate = window.FindControl<Button>("DownloadsDisabledSourceActivate")!;
        string url = DesktopPluginFixtures.ThreadUrl("kohlchan");
        DisabledSourceMatch match = Assert.IsType<DisabledSourceMatch>(host.FindDisabledSourceForUrl(url));
        DisabledSourceMatch alias = Assert.IsType<DisabledSourceMatch>(host.FindDisabledSourceForUrl(url + "#p123"));
        Assert.Equal(url + "#p123", alias.MatchedUrl);
        Assert.NotNull(match.CanonicalUrl);
        Assert.Equal(match.CanonicalUrl, alias.CanonicalUrl);
        Assert.Equal(match.Board, alias.Board);
        Assert.True(match.IsExperimental);
        input.Text = url;
        await BooruTestSupport.WaitAsync(() => activate.IsEffectivelyVisible, "experimental inline activation");

        ExperimentalActivationDialog cancel = await OpenConsentAsync();
        Assert.Equal(Texts.T("activation.confirm"), cancel.FindControl<TextBlock>("ActivationConfirmLabel")!.Text);
        Assert.Empty(host.GetView().Threads);
        Click(cancel.FindControl<Button>("ActivationCancel")!);
        await BooruTestSupport.WaitAsync(() => !cancel.IsVisible && activate.IsEnabled, "inline consent canceled");
        Assert.Equal(url, input.Text);
        Assert.NotNull(host.FindDisabledSourceForUrl(url));
        Assert.Empty(host.GetView().Threads);
        Assert.Empty(transport.Requests);

        ExperimentalActivationDialog confirm = await OpenConsentAsync();
        Click(confirm.FindControl<Button>("ActivationConfirm")!);
        await BooruTestSupport.WaitAsync(() => !confirm.IsVisible && string.IsNullOrEmpty(input.Text), "confirmed URL admission");
        Assert.Single(host.GetView().Threads);
        Assert.True(host.GetOrCreateSourceMediaIntegrityPolicy(match.PluginId, match.SourceId).GetView(SourceMaturity.Experimental).IsGranted);

        async Task<ExperimentalActivationDialog> OpenConsentAsync()
        {
            Click(activate);
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.OfType<ExperimentalActivationDialog>()
                .Any(item => item.IsVisible), "experimental activation consent");
            return Assert.Single(window.OwnedWindows.OfType<ExperimentalActivationDialog>(), item => item.IsVisible);
        }
    });

    [Fact]
    public void DisabledSourceIntakeKeepsWizchanConsentWhenLainchanEnablesVichan() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using DesktopPluginFixtures transport = new() { RejectAll = true };
        new Config { DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, DownloadsPaused = true }.SaveConfig(profile.Path);
        var sites = new ChanSiteSwitches(profile.Path);
        Assert.True(sites.SetEnabled(ChanSourceFamilies.Vichan, "lainchan", true));
        Assert.True(sites.SetEnabled(ChanSourceFamilies.Vichan, "wizchan", true));
        await using DesktopSessionHost host = new(profile.Path, providers: null, pluginTransportFactory: transport.Client,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(host);
        window.Show();
        await window.StartupTimingRestoreTask;

        PluginSession plugins = Assert.IsType<PluginSession>(host.Plugins);
        var persisted = await plugins.ProfileStore.ReadAsync();
        await plugins.SetPluginEnabledAsync(ChanSourceFamilies.Vichan, false, persisted.Revision, default);
        string lainchan = DesktopPluginFixtures.ThreadUrl("lainchan");
        const string wizchan = "https://wizchan.org/demo/res/123.html";
        Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired,
            (await host.ProjectExperimentalSourceActivationAsync(wizchan)).Status);

        var input = window.FindControl<TextBox>("UrlInput")!;
        var activate = window.FindControl<Button>("DownloadsDisabledSourceActivate")!;
        var hint = window.FindControl<TextBlock>("DownloadsDisabledSourceText")!;
        var add = window.FindControl<Button>("AddUrlButton")!;
        string batch = lainchan + "\n" + wizchan;
        input.Text = batch;
        await BooruTestSupport.WaitAsync(() => activate.IsEffectivelyVisible, "Lainchan inline activation");
        Assert.Equal(Texts.T("downloads.disabledSource.hint", "Lainchan"), hint.Text);
        Click(activate);

        await BooruTestSupport.WaitAsync(() => window.OwnedWindows.OfType<ExperimentalActivationDialog>()
            .Any(item => item.IsVisible) || add.IsEnabled, "Wizchan consent or completed admission");
        var consent = Assert.Single(window.OwnedWindows.OfType<ExperimentalActivationDialog>(), item => item.IsVisible);
        Assert.Equal(Texts.T("activation.title", "Wizchan"), consent.Title);
        Assert.Null(host.FindDisabledSourceForUrl(wizchan));
        Click(consent.FindControl<Button>("ActivationCancel")!);
        await BooruTestSupport.WaitAsync(() => add.IsEnabled, "admission after canceling Wizchan consent");

        Assert.Equal(lainchan, Assert.Single(host.GetView().Threads).Snapshot.Url);
        Assert.Equal(batch, input.Text);
        Assert.False(host.GetOrCreateSourceMediaIntegrityPolicy(ChanSourceFamilies.Vichan, "wizchan")
            .GetView(SourceMaturity.Experimental).IsGranted);
        Assert.Empty(transport.Requests);
    });

    [Fact]
    public void DisabledTabRejectsRemovedReplacedAndActiveSourcesBeforeAddingATab() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness other = new();
        var source = MakeBooruSource("konachan", "Konachan", "konachan.com");
        BooruDisabledSourceInfo opened = new(source, "meowchan.official.moebooru");
        FakeBooruSearchPort search = new() { ProviderId = source.SourceId };
        var active = new BooruWorkbenchServices(search,
            other.Queue, other.Watchers, other.Previews);
        Check([], [other.Services]);
        Check([opened with { PluginId = "other" }], [other.Services]);
        Check([opened with { Source = source with { } }], [other.Services]);
        Check([opened], [other.Services, active]);

        void Check(BooruDisabledSourceInfo[] installed, BooruWorkbenchServices[] sources)
        {
            List<BooruDisabledSourceInfo> current = [opened];
            using BooruPage page = new(other.Services, sources, installedSources: current);
            Assert.True(page.View.TryShowQueryInNewTab("existing_draft", other.Search));
            var before = page.View.SearchTabs.CaptureTargets();
            current.Clear();
            current.AddRange(installed);
            Assert.False(page.View.TryShowDisabledSourceInNewTab(opened, "blue_sky"));
            Assert.True(before.HasSameContent(page.View.SearchTabs.CaptureTargets()));
            Assert.Single(page.View.SearchTabs.Ids);
            Assert.Equal("existing_draft", page.Model.Search.View.Input);
            Assert.Equal(0, other.ProviderRequests);
            Assert.Equal(0, search.Requests);
        }
    });

    [Fact]
    public void BooruWorkbenchAllowsSelectingDisabledSourceEnablesInlineAndShowsInOtherSourceMenu() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        SourceDescription konachan = MakeBooruSource("konachan", "Konachan (konachan.com)", "konachan.com");
        BooruDisabledSourceInfo disabledKonachan = new(konachan, "meowchan.official.moebooru");
        using BooruPage page = new(harness.Services, [harness.Services], installedSources: [disabledKonachan]);
        bool failFirst = true;
        List<(string SourceId, BooruInputMode Mode, string Input, bool AutoSubmit)> enableRequests = new();
        page.View.EnableDisabledSource = (info, mode, input, autoSubmit) =>
        {
            enableRequests.Add((info.Source.SourceId, mode, input, autoSubmit));
            if (failFirst)
            {
                failFirst = false;
                return Task.FromResult(new SourceToggleResult(false, "Plugin enable failed."));
            }
            return Task.FromResult(new SourceToggleResult(true));
        };
        Window window = new() { Width = 1440, Height = 900, Content = page };
        window.Show();
        try
        {
            window.UpdateLayout();
            ComboBox picker = Assert.Single(page.GetVisualDescendants().OfType<ComboBox>(), c => c.Name == "BooruSourcePicker");
            Assert.True(picker.IsEffectivelyVisible);
            ComboBoxItem[] items = Assert.IsType<ComboBoxItem[]>(picker.ItemsSource);
            ComboBoxItem disabledItem = Assert.Single(items, item => item.Tag is BooruDisabledSourceInfo info && info.Source.SourceId == "konachan");
            Assert.True(disabledItem.IsEnabled);
            Assert.True(disabledItem.Opacity < 1.0);
            Assert.Equal("Konachan (konachan.com) · " + Texts.T("plugins.state.disabled"), (string?)disabledItem.Content);

            // Selecting the disabled source shows the inline enable card in the tab.
            picker.SelectedItem = disabledItem;
            Dispatcher.UIThread.RunJobs();
            Border panel = Assert.Single(page.GetVisualDescendants().OfType<Border>(), c => c.Name == BooruWorkbenchView.DisabledSourcePanelName);
            Button enableButton = Assert.Single(page.GetVisualDescendants().OfType<Button>(), c => c.Name == BooruWorkbenchView.DisabledSourceEnableName);
            TextBlock errorLine = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), c => c.Name == BooruWorkbenchView.DisabledSourceErrorName);
            Assert.True(panel.IsVisible);
            Assert.True(enableButton.IsEnabled);

            // First click fails and displays error visibly.
            Click(enableButton);
            await BooruTestSupport.WaitAsync(() => enableRequests.Count == 1 && errorLine.IsVisible, "booru inline enable error");
            Assert.Equal("Plugin enable failed.", errorLine.Text);

            // Opening a disabled source from "Search in another source" / Reader link preserves query and sets autoSubmit.
            Assert.True(page.View.TryShowDisabledSourceInNewTab(disabledKonachan, "sky", BooruInputMode.Tags, autoSubmitOnEnable: true));
            Dispatcher.UIThread.RunJobs();
            Click(enableButton);
            await BooruTestSupport.WaitAsync(() => enableRequests.Count == 2, "booru inline enable success");
            Assert.Equal(("konachan", BooruInputMode.Tags, "sky", true), enableRequests[1]);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ReaderLinkDialogOffersOpenInBooruForInstalledDisabledAndActiveSources() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        Uri? openedInBooru = null;
        page.ResolveBooruLink = uri => uri.Host == "konachan.com" ? ("Konachan (konachan.com)", true) : null;
        page.OpenBooruLinkAsync = uri => { openedInBooru = uri; return Task.FromResult(true); };
        Window window = new() { Width = 1440, Height = 840, Content = page };
        window.Show();
        try
        {
            window.UpdateLayout();
            Button openBooru = page.FindControl<Button>("ReaderLinkOpenBooru")!;

            page.RequestExternalLink(new Uri("https://example.invalid/page"));
            Assert.False(openBooru.IsVisible);
            page.CloseExternalLinkDialog();

            Uri konachanUri = new("https://konachan.com/post/show/42");
            page.RequestExternalLink(konachanUri);
            Assert.True(openBooru.IsVisible);
            Assert.Equal(Texts.T("reader.link.openInBooruDisabled", "Konachan (konachan.com)"), openBooru.Content);
            Click(openBooru);
            await BooruTestSupport.WaitAsync(() => openedInBooru == konachanUri, "reader link open in booru");
            Assert.False(page.IsExternalLinkDialogOpen);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReaderLinkSessionTrustSkipsConfirmationForRecognizedBooruLinks(bool useWorkbench) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        List<Uri> browser = new();
        List<Uri> booru = new();
        page.ExternalLinkLauncher = uri => { browser.Add(uri); return Task.FromResult(true); };
        page.ResolveBooruLink = uri => uri.Host switch
        {
            "konachan.com" => ("Konachan", false),
            "yande.re" => ("yande.re", true),
            AIBooruSource.MetadataHost => (AIBooruSource.Name, false),
            _ => null
        };
        page.OpenBooruLinkAsync = uri => { booru.Add(uri); return Task.FromResult(true); };
        Window window = new() { Content = page };
        window.Show();
        try
        {
            Uri first = new("https://konachan.com/post/show/41");
            page.RequestExternalLink(first);
            page.FindControl<CheckBox>("ReaderLinkRemember")!.IsChecked = true;
            Click(page.FindControl<Button>(useWorkbench ? "ReaderLinkOpenBooru" : "ReaderLinkOpen")!);
            Assert.True(page.ExternalLinksTrusted);

            Uri active = new("https://konachan.com/post/show/42");
            Uri disabled = new("https://yande.re/post/show/43");
            Uri filteredSearch = new("https://aibooru.online/posts?tags=cat%20rating%3Ag&page=2");
            page.RequestExternalLink(active);
            Assert.False(page.IsExternalLinkDialogOpen);
            page.RequestExternalLink(disabled);
            Assert.False(page.IsExternalLinkDialogOpen);
            page.RequestExternalLink(filteredSearch);
            Assert.False(page.IsExternalLinkDialogOpen);
            Uri unknown = new("https://example.invalid/page");
            page.RequestExternalLink(unknown);
            Assert.False(page.IsExternalLinkDialogOpen);
            await BooruTestSupport.WaitAsync(() => browser.Count + booru.Count == 5, "trusted links opened");
            if (useWorkbench)
            {
                Assert.Equal(new[] { first, active, disabled, filteredSearch }, booru);
                Assert.Equal(unknown, Assert.Single(browser));
            }
            else
            {
                Assert.Equal(new[] { first, active, disabled, filteredSearch, unknown }, browser);
                Assert.Empty(booru);
            }
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    private static SourceDescription MakeBooruSource(string id, string name, string host) => new(
        id, name, new Uri("https://" + host + "/"),
        SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia,
        [], [new(host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
        new SettingsSchema("1", []), PostOrderKind.DecimalPostId);

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}
