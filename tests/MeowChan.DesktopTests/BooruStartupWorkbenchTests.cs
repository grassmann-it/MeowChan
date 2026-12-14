using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruStartupWorkbenchTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private static readonly string[] ExpectedEnabledSources =
        ["aibooru", "danbooru", "derpibooru", "e621", "e926", "konachan", "safebooruorg", "yandere"];

    [Fact]
    public void DelayedDanbooruStartupHoldsPlaceholderThenRestoresSavedTabsAcrossWarmRestart() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");
            using TempDirectory profile = new();
            SeedProfile(profile.Path, saveTwoDanbooruTabs: true);

            string switchesPath = Path.Combine(profile.Path, ChanSiteSwitches.FileName);
            string tabsPath = Path.Combine(profile.Path, BooruSearchTabStore.FileName);
            byte[] initialSwitchesBytes = await File.ReadAllBytesAsync(switchesPath);
            byte[] initialTabsBytes = await File.ReadAllBytesAsync(tabsPath);

            // Cold start and second warm-cache start on the same profile.
            for (int run = 0; run < 2; run++)
            {
                using DesktopPluginFixtures transport = new() { RejectAll = true };
                ConcurrentQueue<string> startedOrder = new();
                TaskCompletionSource danbooruEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource releaseDanbooru = new(TaskCreationOptions.RunContinuationsAsynchronously);

                await using DesktopSessionHost host = CreateHost(profile.Path, transport);
                host.OrderBooruBindingsForTests = OrderE621BeforeDanbooru;
                host.BeforeBooruStartForTests = async token =>
                {
                    string? sourceId = host.StartingBooruSourceIdForTests;
                    if (sourceId is not null) startedOrder.Enqueue(sourceId);
                    if (sourceId == DanbooruPostReference.ProviderId)
                    {
                        danbooruEntered.TrySetResult();
                        await releaseDanbooru.Task.WaitAsync(token);
                    }
                };

                await using MainWindow window = new(host) { Width = 1440, Height = 900 };
                try
                {
                    window.Show();
                    window.PlatformImpl!.Activated?.Invoke();
                    // Shell must reach Ready without synchronously waiting for Booru startup.
                    await window.StartupTimingRestoreTask.WaitAsync(Deadline);
                    await danbooruEntered.Task.WaitAsync(Deadline);
                    await DrainUiAsync();

                    string[] seenBeforeRelease = startedOrder.ToArray();
                    Assert.Equal(["e621", "e926", "danbooru"], seenBeforeRelease.Take(3));

                    // Intermediate state: placeholder stays mounted, e621 is never selected, no enabled source has Enable.
                    Assert.Equal(MainWindow.WorkspacePage.Booru, window.SelectedPage);
                    Assert.Equal(DesktopSessionState.Ready, host.State);
                    Assert.False(host.BooruInitialStartCompleted);
                    Assert.Empty(host.ActiveBooruServices);
                    Assert.Null(window.BooruPageForTests);
                    Assert.IsType<StartupPagePlaceholder>(window.FindControl<ContentControl>("BooruPageHost")!.Content);
                    Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                        button => button.Name is { } name
                            && (name.StartsWith(BooruWorkbenchView.NewTabEnableSourcePrefix, StringComparison.Ordinal)
                                || name == BooruWorkbenchView.DisabledSourceEnableName));

                    IReadOnlyList<BooruDisabledSourceInfo> intermediateSources = host.GetInstalledBooruWorkbenchSources();
                    Assert.Equal(["gelbooru"], intermediateSources.Where(item => item.IsDisabled)
                        .Select(item => item.Source.SourceId).Order(StringComparer.Ordinal));
                    Assert.Equal(ExpectedEnabledSources, intermediateSources
                        .Where(item => item.State == BooruInactiveSourceState.Starting)
                        .Select(item => item.Source.SourceId).Order(StringComparer.Ordinal));

                    // Release Danbooru without any user click and wait for automatic promotion and tab restore.
                    releaseDanbooru.TrySetResult();
                    await BooruTestSupport.WaitAsync(
                        () => host.BooruInitialStartCompleted && window.BooruPageForTests is { IsEffectivelyVisible: true },
                        $"promoted Booru page on run {run + 1}");
                    BooruPage page = window.BooruPageForTests!;
                    await page.SearchTabsReady.WaitAsync(Deadline);
                    await DrainUiAsync();
                    window.UpdateLayout();

                    Assert.Equal(8, host.ActiveBooruServices.Count);
                    Assert.Equal(DanbooruPostReference.ProviderId, host.ActiveBooruServices[0].Search.ProviderId);
                    Assert.Equal(ExpectedEnabledSources, page.Model.Sources.Select(s => s.Search.ProviderId).Order(StringComparer.Ordinal));
                    Assert.Empty(page.Model.StartingSources);
                    Assert.Equal("gelbooru", Assert.Single(page.Model.DisabledSources).Source.SourceId);

                    ComboBoxItem[] pickerItems = PickerItems(page);
                    Assert.Equal(8, pickerItems.Count(item => item.Tag is IBooruSearchPort));
                    ComboBoxItem disabledItem = Assert.Single(pickerItems, item => item.Tag is BooruDisabledSourceInfo);
                    Assert.Equal("gelbooru", Assert.IsType<BooruDisabledSourceInfo>(disabledItem.Tag).Source.SourceId);
                    Assert.Contains(Texts.T("plugins.state.disabled"), (string?)disabledItem.Content);

                    Assert.Equal(2, page.View.SearchTabs.Ids.Count);
                    Assert.Equal(page.View.SearchTabs.Ids[1], page.View.SearchTabs.ActiveId);
                    Assert.Equal(DanbooruPostReference.ProviderId, page.Model.Search.View.ProviderId);
                    Assert.Equal("blue_sky", page.Model.Search.View.Input);
                    Assert.Equal("cat_ears", page.View.SearchTabs.ViewOf(page.View.SearchTabs.Ids[0])?.Input);

                    Assert.Equal(initialSwitchesBytes, await File.ReadAllBytesAsync(switchesPath));
                    Assert.Equal(initialTabsBytes, await File.ReadAllBytesAsync(tabsPath));
                    Assert.Empty(transport.Requests);
                }
                finally { releaseDanbooru.TrySetResult(); }
            }
        }, timeout: TimeSpan.FromMinutes(2));

    [Fact]
    public void ReversedOrderAndEmptyTabsSelectDanbooruByDefaultInsteadOfE621() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");

            // 1. Reversed startup order (Danbooru early, e621 held last) produces the exact same final state.
            using (TempDirectory profile = new())
            {
                SeedProfile(profile.Path, saveTwoDanbooruTabs: true);
                using DesktopPluginFixtures transport = new() { RejectAll = true };
                TaskCompletionSource e621Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource releaseE621 = new(TaskCreationOptions.RunContinuationsAsynchronously);

                await using DesktopSessionHost host = CreateHost(profile.Path, transport);
                host.OrderBooruBindingsForTests = bindings => OrderE621BeforeDanbooru(bindings).Reverse().ToArray();
                host.BeforeBooruStartForTests = async token =>
                {
                    if (host.StartingBooruSourceIdForTests == "e621")
                    {
                        e621Entered.TrySetResult();
                        await releaseE621.Task.WaitAsync(token);
                    }
                };
                await using MainWindow window = new(host) { Width = 1440, Height = 900 };
                try
                {
                    window.Show();
                    window.PlatformImpl!.Activated?.Invoke();
                    await window.StartupTimingRestoreTask.WaitAsync(Deadline);
                    await e621Entered.Task.WaitAsync(Deadline);
                    await DrainUiAsync();

                    Assert.Null(window.BooruPageForTests);
                    Assert.IsType<StartupPagePlaceholder>(window.FindControl<ContentControl>("BooruPageHost")!.Content);

                    releaseE621.TrySetResult();
                    await BooruTestSupport.WaitAsync(
                        () => host.BooruInitialStartCompleted && window.BooruPageForTests is { IsEffectivelyVisible: true },
                        "promoted Booru page in reversed order");
                    BooruPage page = window.BooruPageForTests!;
                    await page.SearchTabsReady.WaitAsync(Deadline);
                    await DrainUiAsync();

                    Assert.Equal(8, page.Model.Sources.Count);
                    Assert.Equal("gelbooru", Assert.Single(page.Model.DisabledSources).Source.SourceId);
                    Assert.Equal(2, page.View.SearchTabs.Ids.Count);
                    Assert.Equal(page.View.SearchTabs.Ids[1], page.View.SearchTabs.ActiveId);
                    Assert.Equal("blue_sky", page.Model.Search.View.Input);
                    Assert.Empty(transport.Requests);
                }
                finally { releaseE621.TrySetResult(); }
            }

            // 2. Without saved tabs, Danbooru is the default source even when e621/e926 finish first.
            using (TempDirectory profile = new())
            {
                SeedProfile(profile.Path, saveTwoDanbooruTabs: false);
                using DesktopPluginFixtures transport = new() { RejectAll = true };
                TaskCompletionSource danbooruEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource releaseDanbooru = new(TaskCreationOptions.RunContinuationsAsynchronously);

                await using DesktopSessionHost host = CreateHost(profile.Path, transport);
                host.OrderBooruBindingsForTests = OrderE621BeforeDanbooru;
                host.BeforeBooruStartForTests = async token =>
                {
                    if (host.StartingBooruSourceIdForTests == DanbooruPostReference.ProviderId)
                    {
                        danbooruEntered.TrySetResult();
                        await releaseDanbooru.Task.WaitAsync(token);
                    }
                };
                await using MainWindow window = new(host) { Width = 1440, Height = 900 };
                try
                {
                    window.Show();
                    window.PlatformImpl!.Activated?.Invoke();
                    await window.StartupTimingRestoreTask.WaitAsync(Deadline);
                    await danbooruEntered.Task.WaitAsync(Deadline);
                    await DrainUiAsync();

                    Assert.Null(window.BooruPageForTests);
                    Assert.Empty(host.ActiveBooruServices);

                    releaseDanbooru.TrySetResult();
                    await BooruTestSupport.WaitAsync(
                        () => host.BooruInitialStartCompleted && window.BooruPageForTests is { IsEffectivelyVisible: true },
                        "promoted Booru page without saved tabs");
                    BooruPage page = window.BooruPageForTests!;
                    await page.SearchTabsReady.WaitAsync(Deadline);
                    await DrainUiAsync();

                    Assert.Equal(DanbooruPostReference.ProviderId, page.Model.Search.View.ProviderId);
                    Assert.Equal("gelbooru", Assert.Single(page.Model.DisabledSources).Source.SourceId);
                    Assert.Empty(transport.Requests);
                }
                finally { releaseDanbooru.TrySetResult(); }
            }
        }, timeout: TimeSpan.FromMinutes(2));

    [Fact]
    public void DisabledDanbooruStaysDisabledAndFailedSourceOffersNoFalseEnableSwitch() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");

            // 1. Negative control: explicitly disabled Danbooru stays disabled.
            using (TempDirectory profile = new())
            {
                SeedProfile(profile.Path, saveTwoDanbooruTabs: false);
                Assert.True(new ChanSiteSwitches(profile.Path).SetBooruEnabled(DanbooruPostReference.ProviderId, false));
                using DesktopPluginFixtures transport = new() { RejectAll = true };
                await using DesktopSessionHost host = CreateHost(profile.Path, transport);
                await using MainWindow window = new(host) { Width = 1440, Height = 900 };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(Deadline);
                await BooruTestSupport.WaitAsync(
                    () => host.BooruInitialStartCompleted && window.BooruPageForTests is { IsEffectivelyVisible: true },
                    "Booru page with Danbooru explicitly disabled");
                BooruPage page = window.BooruPageForTests!;
                await page.SearchTabsReady.WaitAsync(Deadline);
                await DrainUiAsync();

                Assert.DoesNotContain(host.ActiveBooruServices, s => s.Search.ProviderId == DanbooruPostReference.ProviderId);
                Assert.Equal(["danbooru", "gelbooru"],
                    page.Model.DisabledSources.Select(item => item.Source.SourceId).Order(StringComparer.Ordinal));
                Assert.Empty(transport.Requests);
            }

            // 2. Service failure on an enabled source completes startup and offers no false Disabled/Enable state.
            using (TempDirectory profile = new())
            {
                SeedProfile(profile.Path, saveTwoDanbooruTabs: true);
                using DesktopPluginFixtures transport = new() { RejectAll = true };
                await using DesktopSessionHost host = CreateHost(profile.Path, transport);
                host.OrderBooruBindingsForTests = OrderE621BeforeDanbooru;
                host.BeforeBooruStartForTests = _ => host.StartingBooruSourceIdForTests == DanbooruPostReference.ProviderId
                    ? Task.FromException(new InvalidOperationException("Synthetic Danbooru start failure."))
                    : Task.CompletedTask;
                await using MainWindow window = new(host) { Width = 1440, Height = 900 };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(Deadline);
                await BooruTestSupport.WaitAsync(
                    () => host.BooruInitialStartCompleted && window.BooruPageForTests is { IsEffectivelyVisible: true },
                    "Booru page after Danbooru service failure");
                BooruPage page = window.BooruPageForTests!;
                await page.SearchTabsReady.WaitAsync(Deadline);
                await DrainUiAsync();
                window.UpdateLayout();

                Assert.DoesNotContain(host.ActiveBooruServices, s => s.Search.ProviderId == DanbooruPostReference.ProviderId);
                BooruDisabledSourceInfo failedDanbooru = Assert.Single(host.GetInstalledBooruWorkbenchSources(),
                    item => item.Source.SourceId == DanbooruPostReference.ProviderId);
                Assert.Equal(BooruInactiveSourceState.Unavailable, failedDanbooru.State);
                Assert.False(failedDanbooru.IsDisabled);
                Assert.Equal(["gelbooru"], page.Model.DisabledSources.Select(item => item.Source.SourceId));
                Assert.Empty(page.Model.StartingSources);

                // The restored Danbooru tab is unavailable, with no Enable button offered.
                Assert.Equal(DanbooruPostReference.ProviderId, page.Model.Search.View.ProviderId);
                Assert.Equal(BooruSearchStatus.Unavailable, page.Model.Search.View.Status);
                Assert.False(ByName<Border>(page, BooruWorkbenchView.DisabledSourcePanelName).IsVisible);
                Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == BooruWorkbenchView.NewTabEnableSourcePrefix + DanbooruPostReference.ProviderId);
                Assert.Empty(transport.Requests);
            }
        }, timeout: TimeSpan.FromMinutes(2));

    [Fact]
    public void EmptyAndAllDisabledBooruSourcesCompleteInitialStartupWithoutHangingPlaceholder() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");

            // 1. All Booru sources disabled -> completion signal fires and disabled workbench opens.
            using (TempDirectory profile = new())
            {
                SeedProfile(profile.Path, saveTwoDanbooruTabs: false);
                ChanSiteSwitches switches = new(profile.Path);
                foreach (string id in ExpectedEnabledSources) Assert.True(switches.SetBooruEnabled(id, false));
                using DesktopPluginFixtures transport = new() { RejectAll = true };
                await using DesktopSessionHost host = CreateHost(profile.Path, transport);
                await using MainWindow window = new(host) { Width = 1440, Height = 900 };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(Deadline);
                await BooruTestSupport.WaitAsync(
                    () => host.BooruInitialStartCompleted && window.BooruPageForTests is { IsEffectivelyVisible: true },
                    "disabled-only Booru workbench after initial start");

                BooruPage page = window.BooruPageForTests!;
                Assert.Empty(page.Model.Sources);
                Assert.NotNull(host.DisabledBooruWorkbenchServices);
                Assert.Equal(9, page.Model.DisabledSources.Count);
                Assert.Empty(transport.Requests);
            }

            // 2. All enabled sources fail with none disabled -> completion signal fires and placeholder falls back to Downloads.
            using (TempDirectory profile = new())
            {
                SeedProfile(profile.Path, saveTwoDanbooruTabs: false);
                Assert.True(new ChanSiteSwitches(profile.Path).SetBooruEnabled("gelbooru", true));
                using DesktopPluginFixtures transport = new() { RejectAll = true };
                await using DesktopSessionHost host = CreateHost(profile.Path, transport);
                host.BeforeBooruStartForTests = _ => Task.FromException(new InvalidOperationException("All Booru sources failed."));
                await using MainWindow window = new(host) { Width = 1440, Height = 900 };
                Assert.Equal(MainWindow.WorkspacePage.Booru, window.SelectedPage);
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(Deadline);
                await BooruTestSupport.WaitAsync(
                    () => host.BooruInitialStartCompleted && window.SelectedPage == MainWindow.WorkspacePage.Downloads,
                    "fallback to Downloads when all Booru sources fail");
                await DrainUiAsync();

                Assert.Empty(host.ActiveBooruServices);
                Assert.Null(host.DisabledBooruWorkbenchServices);
                Assert.Null(window.BooruPageForTests);
                Assert.Empty(transport.Requests);
            }

            // 3. Empty Booru bindings -> completion signal fires without hanging.
            using (TempDirectory profile = new())
            {
                SeedProfile(profile.Path, saveTwoDanbooruTabs: false);
                using DesktopPluginFixtures transport = new() { RejectAll = true };
                await using DesktopSessionHost host = new(profile.Path, providers: [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, transport.Client(), disableEnvironment: () => "1"));
                await using MainWindow window = new(host) { Width = 1440, Height = 900 };
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(Deadline);
                await BooruTestSupport.WaitAsync(() => host.BooruInitialStartCompleted, "empty Booru startup completion");
                await DrainUiAsync();

                Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
                Assert.Null(window.BooruPageForTests);
                Assert.Empty(transport.Requests);
            }
        }, timeout: TimeSpan.FromMinutes(2));

    [Fact]
    public void StartingAndFailedSourcesRenderNeutralStateWithoutEnableButtonAcrossAllLanguages() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");

            BooruUiHarness template = new();
            FakeBooruSearchPort e621Search = new() { ProviderId = "e621", ProviderName = "e621" };
            BooruWorkbenchServices e621Services = new(e621Search, template.Queue, template.Watchers, template.Previews, template.Clock, template.Links.Actions)
            {
                Source = MakeBooruSource("e621", "e621", "e621.net"),
                PluginId = "meowchan.official.e621"
            };
            BooruDisabledSourceInfo startingDanbooru = new(
                MakeBooruSource("danbooru", "Danbooru", "danbooru.donmai.us"),
                "meowchan.official.danbooru",
                State: BooruInactiveSourceState.Starting);
            BooruDisabledSourceInfo failedKonachan = new(
                MakeBooruSource("konachan", "Konachan", "konachan.com"),
                "meowchan.official.moebooru",
                State: BooruInactiveSourceState.Unavailable);
            BooruDisabledSourceInfo disabledGelbooru = new(
                MakeBooruSource("gelbooru", "Gelbooru", "gelbooru.com", BooruAccountAccess.Required),
                "meowchan.official.gelbooru02",
                RequiresAccount: true,
                State: BooruInactiveSourceState.Disabled);

            using BooruPage page = new(e621Services, [e621Services],
                installedSources: [startingDanbooru, failedKonachan, disabledGelbooru]);
            Window window = new() { Width = 1280, Height = 860, Content = page };
            window.Show();
            try
            {
                // Verify neutral state in EN and DE on New Tab grid, Source Picker and restored tabs.
                foreach (string language in new[] { "en", "de" })
                {
                    Texts.SetLanguage(language);
                    Settle(window);

                    Assert.Equal(["e621"], page.View.NewTabEnabledSourceIdsForTests);
                    Assert.Equal(["danbooru"], page.View.NewTabStartingSourceIdsForTests);
                    Assert.Equal(["gelbooru"], page.View.NewTabDisabledSourceIdsForTests);

                    Border startingCard = ByName<Border>(page, BooruWorkbenchView.NewTabStartingSourcePrefix + "danbooru");
                    Assert.Contains(Texts.T("booru.startingSource.state"), AllText(startingCard));
                    Assert.DoesNotContain(Texts.T("plugins.state.disabled"), AllText(startingCard));
                    Assert.Empty(startingCard.GetVisualDescendants().OfType<Button>());

                    Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                        button => button.Name == BooruWorkbenchView.NewTabEnableSourcePrefix + "danbooru"
                            || button.Name == BooruWorkbenchView.NewTabEnableSourcePrefix + "konachan");
                    Assert.NotNull(ByName<Button>(page, BooruWorkbenchView.NewTabEnableSourcePrefix + "gelbooru"));

                    ComboBoxItem[] pickerItems = PickerItems(page);
                    ComboBoxItem startingPickerItem = Assert.Single(pickerItems,
                        item => item.Tag is BooruDisabledSourceInfo info && info.Source.SourceId == "danbooru");
                    Assert.False(startingPickerItem.IsEnabled);
                    Assert.Equal("Danbooru · " + Texts.T("booru.startingSource.state"), (string?)startingPickerItem.Content);
                    Assert.Equal(Texts.T("booru.startingSource.banner", "Danbooru"), ToolTip.GetTip(startingPickerItem));

                    Assert.DoesNotContain(pickerItems,
                        item => item.Tag is BooruDisabledSourceInfo info && info.Source.SourceId == "konachan");
                    ComboBoxItem disabledPickerItem = Assert.Single(pickerItems,
                        item => item.Tag is BooruDisabledSourceInfo info && info.Source.SourceId == "gelbooru");
                    Assert.True(disabledPickerItem.IsEnabled);
                    Assert.Equal("Gelbooru · " + Texts.T("plugins.state.disabled"), (string?)disabledPickerItem.Content);
                }

                // Restored tabs for starting, failed and disabled sources show the right panels without false switches.
                Texts.SetLanguage("en");
                page.View.RestoreSearchTabs(new BooruSearchTabState(0,
                [
                    new BooruSearchTabTarget("danbooru", BooruPostKey.DefaultInstance, null, "cat_ears"),
                    new BooruSearchTabTarget("konachan", BooruPostKey.DefaultInstance, null, "blue_sky"),
                    new BooruSearchTabTarget("gelbooru", BooruPostKey.DefaultInstance, null, "forest")
                ]), tabLimit: 5, resultLimit: 20);
                Settle(window);

                Border panel = ByName<Border>(page, BooruWorkbenchView.DisabledSourcePanelName);
                TextBlock panelText = ByName<TextBlock>(page, BooruWorkbenchView.DisabledSourceTextName);
                Button enableButton = ByName<Button>(page, BooruWorkbenchView.DisabledSourceEnableName);

                // Tab 0 (Danbooru, Starting): calm banner, no Enable button.
                Assert.True(panel.IsVisible);
                Assert.Equal(Texts.T("booru.startingSource.banner", "Danbooru"), panelText.Text);
                Assert.False(enableButton.IsVisible);

                // Tab 1 (Konachan, Failed/Unavailable): no disabled/starting banner, no Enable button.
                page.View.SearchTabs.Select(page.View.SearchTabs.Ids[1]);
                Settle(window);
                Assert.False(panel.IsVisible);

                // Tab 2 (Gelbooru, Disabled): disabled banner and visible Enable button.
                page.View.SearchTabs.Select(page.View.SearchTabs.Ids[2]);
                Settle(window);
                Assert.True(panel.IsVisible);
                Assert.Equal(Texts.T("booru.disabledSource.banner", "Gelbooru"), panelText.Text);
                Assert.True(enableButton.IsVisible);

                // Verify all 11 non-English language packs provide non-English, digit-free translations.
                string enState = BuiltInCatalog.English["booru.startingSource.state"];
                string enBanner = BuiltInCatalog.English["booru.startingSource.banner"];
                foreach (string code in new[] { "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
                {
                    Texts.SetLanguage(code);
                    string state = Texts.T("booru.startingSource.state");
                    string banner = Texts.T("booru.startingSource.banner", "Danbooru");
                    Assert.False(string.IsNullOrWhiteSpace(state), code);
                    Assert.NotEqual(enState, state);
                    Assert.DoesNotContain(state, char.IsDigit);
                    Assert.Contains("Danbooru", banner, StringComparison.Ordinal);
                    Assert.NotEqual(string.Format(enBanner, "Danbooru"), banner);
                    Assert.DoesNotContain(banner, char.IsDigit);
                }
            }
            finally
            {
                Texts.SetLanguage("en");
                window.Close();
            }
        });

    private static void SeedProfile(string profileDirectory, bool saveTwoDanbooruTabs)
    {
        string media = Path.Combine(profileDirectory, "media");
        new Config
        {
            DownloadPath = media,
            DownloadsPaused = true,
            FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false,
            ShowBooruTools = true,
            RestoreBooruSearchTabs = true,
            LastWorkspacePage = Config.LastWorkspacePageBooru,
            WorkspaceMode = "Advanced",
            Language = "en"
        }.SaveConfig(profileDirectory);
        Directory.CreateDirectory(media);

        Assert.True(new ChanSiteSwitches(profileDirectory).EnableBundledDefaultsForNewProfile());

        using ProfileLease lease = ProfileLease.Acquire(profileDirectory);
        lease.Admission.CompleteStartup();
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        new BooruContentProfileStore(lease).SaveAdmitted(new(BooruPostClaimRating.General, string.Empty, []), 0, writer);
        if (saveTwoDanbooruTabs)
        {
            BooruSearchTabTarget first = new(DanbooruPostReference.ProviderId, BooruPostKey.DefaultInstance, null, "cat_ears");
            BooruSearchTabTarget second = new(DanbooruPostReference.ProviderId, BooruPostKey.DefaultInstance, null, "blue_sky");
            new BooruSearchTabStore(lease).Write(new BooruSearchTabState(1, [first, second]));
        }
    }

    private static DesktopSessionHost CreateHost(string profileDirectory, DesktopPluginFixtures transport) =>
        new(profileDirectory, providers: null, pluginTransportFactory: transport.Client,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, transport.Client(), disableEnvironment: () => "1"))
        {
            BooruSchedulerOptionsForTests = new DanbooruWatcherSchedulerOptions
            {
                Interval = TimeSpan.FromMinutes(30),
                CheckStartSpacing = TimeSpan.Zero
            }
        };

    private static BooruProviderBinding[] OrderE621BeforeDanbooru(BooruProviderBinding[] bindings)
    {
        string[] order = ["e621", "e926", "danbooru", "aibooru", "safebooruorg", "gelbooru", "yandere", "konachan", "derpibooru"];
        return bindings.OrderBy(binding =>
        {
            int index = Array.IndexOf(order, binding.Source.SourceId);
            return index >= 0 ? index : order.Length;
        }).ToArray();
    }

    private static SourceDescription MakeBooruSource(string id, string name, string host,
        BooruAccountAccess accountAccess = BooruAccountAccess.None) => new(
        id, name, new Uri("https://" + host + "/"),
        SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia,
        [], [new(host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)],
        new SettingsSchema("1", []), PostOrderKind.DecimalPostId)
    {
        Account = accountAccess == BooruAccountAccess.None
            ? null
            : new BooruAccountDescriptor(accountAccess, BooruAccountScheme.Query, [], BooruAccountOperations.Search | BooruAccountOperations.ReadPost)
    };

    private static ComboBoxItem[] PickerItems(BooruPage page) =>
        Assert.IsType<ComboBoxItem[]>(ByName<ComboBox>(page, "BooruSourcePicker").ItemsSource);

    private static T ByName<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static string AllText(Control root) =>
        string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? string.Empty));

    private static async Task DrainUiAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
        await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
