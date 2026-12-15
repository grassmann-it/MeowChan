using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruTagBlacklistTests
{
    private const string ConfirmDialogId = "BooruBlacklistTagConfirm";

    private static readonly Guid SharedScreenProfileId = Guid.Parse("7e1e7b8a-9c3c-4d7d-95c1-027f8c30f7b1");

    private static BooruContentProfileSnapshot Snapshot(BooruContentProfileState state, string blacklist = "")
    {
        BooruContentSettings settings = new(BooruPostClaimRating.Sensitive, blacklist, []);
        return new BooruContentProfileSnapshot(state, settings, new BooruContentFilter(1, settings));
    }

    private static T ById<T>(Control root, string id) where T : Control => Assert.Single(
        root.GetVisualDescendants().OfType<T>(),
        control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button BooruNavigation(MainWindow window) => Assert.Single(
        window.GetLogicalDescendants().OfType<Button>(),
        button => ControlAutomationPeer.CreatePeerForElement(button).GetAutomationId() == "BooruNavigationButton");

    private static DesktopSessionHost CreateSession(string profile, string? rules = null, bool seedNamedProfiles = false)
    {
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, Language = "en",
            WorkspaceMode = "Advanced", ShowBooruTools = true, AutomaticUpdateChecks = false,
            BooruSearchTabs = 3, RestoreBooruSearchTabs = false, BooruPageView = "list"
        }.SaveConfig(profile);
        if (rules is not null)
            File.WriteAllText(Path.Combine(profile, BooruContentProfileStore.FileName), rules);
        if (seedNamedProfiles) SeedNamedProfiles(profile);
        return new(profile, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
    }

    private static async Task<BooruPage> OpenWorkbenchAsync(MainWindow window)
    {
        Button navigation = BooruNavigation(window);
        await BooruTestSupport.WaitAsync(() => navigation.IsEffectivelyEnabled, "the Booru navigation button");
        Click(navigation);
        await BooruTestSupport.WaitAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Booru, "the Booru workspace");
        BooruPage page = Assert.IsType<BooruPage>(window.BooruPageForTests);
        await page.SearchTabsReady;
        ContextGestures.Settle(window);
        return page;
    }

    private static async Task<Button> WaitForChipAsync(MainWindow window, BooruPage page, string automationId)
    {
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return page.View.GetVisualDescendants().OfType<Button>()
                .Any(button => (button.Name == automationId || AutomationProperties.GetAutomationId(button) == automationId)
                    && button.IsEffectivelyVisible && button.Focusable && button.Bounds.Width > 0);
        }, "tag chip " + automationId);
        return ById<Button>(page.View, automationId);
    }

    private static void ActivateBlacklistMenuOnChip(MainWindow window, Button chip)
    {
        window.Activate();
        window.PlatformImpl!.Activated?.Invoke();
        ContextGestures.MenuKey(chip);
        ContextMenu menu = Assert.IsType<ContextMenu>(chip.ContextMenu);
        Assert.True(menu.IsOpen);
        IReadOnlyList<MenuProbe.Entry> entries = MenuProbe.Entries(menu);
        MenuProbe.Entry blacklist = Assert.Single(entries, entry => entry.Id == BooruWorkbenchView.MenuTagBlacklist);
        Assert.True(blacklist.Enabled);
        Assert.True(blacklist.HasIcon("eye-off"));
        Assert.Equal(entries.Max(entry => entry.Section), blacklist.Section);
        Assert.Single(entries, entry => entry.Section == blacklist.Section);
        blacklist.Activate();
    }

    private static async Task<Window> WaitForConfirmDialogAsync(MainWindow window)
    {
        await BooruTestSupport.WaitAsync(
            () => window.OwnedWindows.Any(candidate => candidate.IsVisible
                && AutomationProperties.GetAutomationId(candidate) == ConfirmDialogId),
            "the tag blacklist confirmation dialog");
        return Assert.Single(window.OwnedWindows,
            candidate => candidate.IsVisible && AutomationProperties.GetAutomationId(candidate) == ConfirmDialogId);
    }

    private static void SeedNamedProfiles(string profileDirectory)
    {
        using ProfileLease lease = ProfileLease.Acquire(profileDirectory);
        using ProfileAdmissionToken writer = lease.Admission.EnterStoreWriter();
        BooruContentProfileStore store = new(lease);
        BooruContentProfileSnapshot initial = store.SaveAdmitted(
            new(BooruPostClaimRating.General, "keep_default", []), 0, writer);
        BooruNamedContentProfile sharedScreen = new(
            SharedScreenProfileId,
            "Shared screen",
            new(BooruPostClaimRating.Questionable, "old_tag", [new("e621", "default", "bird")])
            {
                SensitivePreviewTreatment = BooruPreviewTreatment.Blur
            });
        store.SaveProfilesAdmitted(new(initial, SharedScreenProfileId, [initial.Profiles[0], sharedScreen]), writer);
    }

    private static BooruUiHarness CreateTwoHitHarness()
    {
        BooruUiHarness harness = new();
        harness.Previews.OnPreview = _ => null;
        BooruPostView tagged = BooruUiFixtures.Post("101", BooruOriginalAccess.NotOffered, tags: ["spoiler_tag", "sky"], preview: false);
        BooruPostView clean = BooruUiFixtures.Post("102", BooruOriginalAccess.NotOffered, tags: ["sky"], preview: false);
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, tagged, clean)));
        return harness;
    }

    [Fact]
    public void TagMenuShowsBlacklistEntryOnlyWhenHostContentAndTagAreReady() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            BooruUiHarness withoutContent = new();
            using (BooruWorkbenchModel model = new(withoutContent.Services))
            using (BooruWorkbenchView view = new(model, ownsModel: false))
            {
                view.SearchTabs.Add(copyCurrent: false);
                view.AddTagToBlacklist = _ => Task.FromResult(BooruTagBlacklistOutcome.Cancelled);
                ContextMenuModel menu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("spoiler_tag")).ToModel();
                Assert.DoesNotContain(menu.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagBlacklist);
            }

            foreach (BooruContentProfileState state in new[]
                     {
                         BooruContentProfileState.Missing,
                         BooruContentProfileState.Unreadable,
                         BooruContentProfileState.Unsupported
                     })
            {
                BooruUiHarness nonReady = new();
                BooruWorkbenchServices services = new(nonReady.Search, nonReady.Queue, nonReady.Watchers, nonReady.Previews, nonReady.Clock, nonReady.Links.Actions)
                {
                    Content = new BooruWorkspaceContent(Snapshot(state))
                };
                using BooruWorkbenchModel model = new(services);
                using BooruWorkbenchView view = new(model, ownsModel: false);
                view.SearchTabs.Add(copyCurrent: false);
                view.AddTagToBlacklist = _ => Task.FromResult(BooruTagBlacklistOutcome.Cancelled);
                ContextMenuModel menu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("spoiler_tag")).ToModel();
                Assert.DoesNotContain(menu.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagBlacklist);
            }

            BooruUiHarness ready = new();
            BooruWorkbenchServices readyServices = new(ready.Search, ready.Queue, ready.Watchers, ready.Previews, ready.Clock, ready.Links.Actions)
            {
                Content = new BooruWorkspaceContent(Snapshot(BooruContentProfileState.Ready))
            };
            using (BooruWorkbenchModel model = new(readyServices))
            using (BooruWorkbenchView view = new(model, ownsModel: false))
            {
                view.SearchTabs.Add(copyCurrent: false);
                // Without the host callback wired, the menu entry stays hidden.
                ContextMenuModel unwired = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("spoiler_tag")).ToModel();
                Assert.DoesNotContain(unwired.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagBlacklist);

                view.AddTagToBlacklist = _ => Task.FromResult(BooruTagBlacklistOutcome.Added);
                foreach (string invalid in new[] { "", "two words", "-spoiler", "rating:safe", "score:<5", "tag:meta", "wild*" })
                {
                    ContextMenuModel invalidMenu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu(invalid)).ToModel();
                    Assert.DoesNotContain(invalidMenu.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagBlacklist);
                }

                ContextMenuModel menu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("spoiler_tag")).ToModel();
                ContextMenuEntry blacklist = Assert.Single(menu.Sections[^1]);
                Assert.Equal(BooruWorkbenchView.MenuTagBlacklist, blacklist.Id);
                Assert.Equal("Add to blacklist…", blacklist.Label);
                Assert.Equal("eye-off", blacklist.Icon);
                Assert.True(blacklist.Available);
                Assert.True(blacklist.Availability!());

                Texts.SetLanguage("de");
                ContextMenuModel germanMenu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("spoiler_tag")).ToModel();
                Assert.Equal("Zur Blacklist…", Assert.Single(germanMenu.Sections[^1]).Label);

                view.AddTagToBlacklist = null;
                Assert.False(blacklist.Availability());
            }
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    [Fact]
    public void CancelingOrPressingEscapeInConfirmationLeavesRulesAndResultsUnchanged() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory profile = new();
            await using DesktopSessionHost session = CreateSession(profile.Path, seedNamedProfiles: true);
            string rulesPath = Path.Combine(profile.Path, BooruContentProfileStore.FileName);
            string beforeBytes = await File.ReadAllTextAsync(rulesPath);
            BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(session.ProfileLeaseForTests);
            BooruUiHarness harness = CreateTwoHitHarness();
            BooruWorkbenchServices ports = harness.Services;
            session.BooruServices = new(ports.Search, ports.Queue, ports.Watchers, ports.Previews, ports.Clock, ports.Links) { Content = content };

            await using MainWindow window = new(session) { Width = 1440, Height = 920, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;

            BooruPage page = await OpenWorkbenchAsync(window);
            await BooruTestSupport.SearchAsync(page.Model.Search, "sky");
            Assert.Equal(["101", "102"], page.Model.Search.View.Rows.Select(row => row.Post.PostId));

            Button chip = await WaitForChipAsync(window, page, BooruWorkbenchView.ResultTagPrefix + "101:spoiler_tag");
            TextBlock note = ById<TextBlock>(page.View, BooruWorkbenchView.LinkNoteName);

            // Cancel button closes without changes and keeps default focus on Cancel.
            ActivateBlacklistMenuOnChip(window, chip);
            Window confirm = await WaitForConfirmDialogAsync(window);
            Assert.Equal(Texts.T("booru.content.blacklistTag.title"), confirm.Title);
            Assert.Equal(Texts.T("booru.content.blacklistTag.confirm", "spoiler_tag", "Shared screen"),
                ById<TextBlock>(confirm, ConfirmDialogId + ".message").Text);
            Button accept = ById<Button>(confirm, ConfirmDialogId + ".accept");
            Button cancel = Assert.Single(confirm.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, Texts.T("booru.ui.cancel")));
            Assert.Contains("danger", accept.Classes);
            Assert.False(accept.IsDefault);
            await BooruTestSupport.WaitAsync(() => cancel.IsFocused, "Cancel focused by default");
            Assert.False(accept.IsFocused);
            Click(cancel);
            await BooruTestSupport.WaitAsync(() => !confirm.IsVisible && window.IsEnabled, "Cancel to close the prompt");
            ContextGestures.Settle(window);

            Assert.Equal(["101", "102"], page.Model.Search.View.Rows.Select(row => row.Post.PostId));
            Assert.Equal(beforeBytes, await File.ReadAllTextAsync(rulesPath));
            Assert.False(note.IsVisible);

            // Escape closes without changes.
            ActivateBlacklistMenuOnChip(window, chip);
            Window secondConfirm = await WaitForConfirmDialogAsync(window);
            Button secondCancel = Assert.Single(secondConfirm.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, Texts.T("booru.ui.cancel")));
            await BooruTestSupport.WaitAsync(() => secondCancel.IsFocused, "Cancel focused before Escape");
            secondConfirm.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await BooruTestSupport.WaitAsync(() => !secondConfirm.IsVisible && window.IsEnabled, "Escape to close the prompt");

            Assert.Equal(["101", "102"], page.Model.Search.View.Rows.Select(row => row.Post.PostId));
            Assert.Equal(beforeBytes, await File.ReadAllTextAsync(rulesPath));
            Assert.False(note.IsVisible);
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    [Fact]
    public void ConfirmingTagBlacklistSavesAtomicallyPreservesOtherRulesAndHidesMatchingHitsImmediately() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory profile = new();
            await using DesktopSessionHost session = CreateSession(profile.Path, seedNamedProfiles: true);
            BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(session.ProfileLeaseForTests);
            long initialRevision = content.Snapshot.Revision;
            BooruUiHarness harness = CreateTwoHitHarness();
            BooruWorkbenchServices ports = harness.Services;
            session.BooruServices = new(ports.Search, ports.Queue, ports.Watchers, ports.Previews, ports.Clock, ports.Links) { Content = content };

            await using MainWindow window = new(session) { Width = 1440, Height = 920, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;

            BooruPage page = await OpenWorkbenchAsync(window);
            await BooruTestSupport.SearchAsync(page.Model.Search, "sky");
            Assert.Equal(["101", "102"], page.Model.Search.View.Rows.Select(row => row.Post.PostId));

            Button chip = await WaitForChipAsync(window, page, BooruWorkbenchView.ResultTagPrefix + "101:spoiler_tag");
            TextBlock note = ById<TextBlock>(page.View, BooruWorkbenchView.LinkNoteName);

            ActivateBlacklistMenuOnChip(window, chip);
            Window confirm = await WaitForConfirmDialogAsync(window);
            Click(ById<Button>(confirm, ConfirmDialogId + ".accept"));

            await BooruTestSupport.WaitAsync(
                () => !confirm.IsVisible && page.Model.Search.View.Rows.Length == 1 && note.IsVisible,
                "the blacklisted hit to vanish and the confirmation note to appear");

            Assert.Equal(["102"], page.Model.Search.View.Rows.Select(row => row.Post.PostId));
            Assert.Equal(Texts.T("booru.content.blacklistTag.added", "spoiler_tag"), note.Text);
            Assert.DoesNotContain("workspace-error", note.Classes);

            BooruContentProfileSnapshot persisted = new BooruContentProfileStore(session.ProfileLeaseForTests).Load();
            Assert.Equal(initialRevision + 1, persisted.Revision);
            Assert.Equal(persisted.Revision, content.Snapshot.Revision);
            Assert.Equal(SharedScreenProfileId, persisted.ActiveProfileId);
            Assert.Equal("old_tag\nspoiler_tag", persisted.Settings.GlobalBlacklist);
            Assert.Equal(BooruPostClaimRating.Questionable, persisted.Settings.MaximumRating);
            Assert.Equal(BooruPreviewTreatment.Blur, persisted.Settings.SensitivePreviewTreatment);
            Assert.Equal(new BooruContentSourceBlacklist("e621", "default", "bird"),
                Assert.Single(persisted.Settings.SourceBlacklists));

            BooruNamedContentProfile defaultProfile = Assert.Single(persisted.Profiles,
                item => item.Id == BooruContentProfileStore.DefaultProfileId);
            Assert.Equal(BooruPostClaimRating.General, defaultProfile.Settings.MaximumRating);
            Assert.Equal("keep_default", defaultProfile.Settings.GlobalBlacklist);
            Assert.Equal(BooruPreviewTreatment.Show, defaultProfile.Settings.SensitivePreviewTreatment);
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    [Fact]
    public void MediaSidebarTagChipAlsoConfirmsAndBlacklistsTag() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory profile = new();
            const string initial = """{"schemaVersion":1,"revision":1,"settings":{"maximumRating":"explicit","globalBlacklist":"","sourceBlacklists":[]}}""";
            await using DesktopSessionHost session = CreateSession(profile.Path, initial);
            BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(session.ProfileLeaseForTests);
            BooruUiHarness harness = CreateTwoHitHarness();
            BooruWorkbenchServices ports = harness.Services;
            session.BooruServices = new(ports.Search, ports.Queue, ports.Watchers, ports.Previews, ports.Clock, ports.Links) { Content = content };

            await using MainWindow window = new(session) { Width = 1440, Height = 920, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;

            BooruPage page = await OpenWorkbenchAsync(window);
            page.View.RestoreMediaSidebar(open: true);
            page.View.SetResultView(BooruResultView.Grid, save: false);
            await BooruTestSupport.SearchAsync(page.Model.Search, "sky");
            ContextGestures.Settle(window);
            BooruMediaSidebar sidebar = BooruMediaSidebarTests.Sidebar(page.View);
            if (!sidebar.TagsOpen) BooruMediaSidebarTests.ToggleSourceTags(sidebar);

            Button sidebarChip = await WaitForChipAsync(window, page, "BooruPanelTag:spoiler_tag");
            TextBlock note = ById<TextBlock>(page.View, BooruWorkbenchView.LinkNoteName);

            ActivateBlacklistMenuOnChip(window, sidebarChip);
            Window confirm = await WaitForConfirmDialogAsync(window);
            Assert.Equal(Texts.T("booru.content.blacklistTag.confirm", "spoiler_tag", Texts.T("booru.content.profiles.default")),
                ById<TextBlock>(confirm, ConfirmDialogId + ".message").Text);
            Click(ById<Button>(confirm, ConfirmDialogId + ".accept"));

            await BooruTestSupport.WaitAsync(
                () => !confirm.IsVisible && page.Model.Search.View.Rows.Length == 1 && note.IsVisible,
                "the sidebar blacklist action to hide matching hits");

            Assert.Equal(["102"], page.Model.Search.View.Rows.Select(row => row.Post.PostId));
            Assert.Equal("spoiler_tag", content.Snapshot.Settings.GlobalBlacklist);
            Assert.Equal(Texts.T("booru.content.blacklistTag.added", "spoiler_tag"), note.Text);
            Assert.DoesNotContain("workspace-error", note.Classes);
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    [Fact]
    public void AlreadyBlacklistedTagShowsQuietNoteWithoutOpeningConfirmationOrDuplicating() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory profile = new();
            string rulesPath = Path.Combine(profile.Path, BooruContentProfileStore.FileName);
            const string initial = """{"schemaVersion":1,"revision":1,"settings":{"maximumRating":"explicit","globalBlacklist":"","sourceBlacklists":[]}}""";
            await using DesktopSessionHost session = CreateSession(profile.Path, initial);
            BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(session.ProfileLeaseForTests);
            BooruUiHarness harness = CreateTwoHitHarness();
            BooruWorkbenchServices ports = harness.Services;
            session.BooruServices = new(ports.Search, ports.Queue, ports.Watchers, ports.Previews, ports.Clock, ports.Links) { Content = content };

            await using MainWindow window = new(session) { Width = 1440, Height = 920, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;

            BooruPage page = await OpenWorkbenchAsync(window);
            await BooruTestSupport.SearchAsync(page.Model.Search, "sky");
            Button chip = await WaitForChipAsync(window, page, BooruWorkbenchView.ResultTagPrefix + "101:spoiler_tag");
            TextBlock note = ById<TextBlock>(page.View, BooruWorkbenchView.LinkNoteName);

            const string alreadyPresent = """{"schemaVersion":1,"revision":2,"settings":{"maximumRating":"explicit","globalBlacklist":"SPOILER_TAG","sourceBlacklists":[]}}""";
            await File.WriteAllTextAsync(rulesPath, alreadyPresent);

            ActivateBlacklistMenuOnChip(window, chip);
            await BooruTestSupport.WaitAsync(
                () => note.IsVisible && note.Text == Texts.T("booru.content.blacklistTag.already", "spoiler_tag"),
                "the already-blacklisted note");

            Assert.Empty(window.OwnedWindows);
            Assert.DoesNotContain("workspace-error", note.Classes);
            Assert.Equal(alreadyPresent, await File.ReadAllTextAsync(rulesPath));
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    [Fact]
    public void ExternalRuleChangeDuringConfirmationReportsConflictWithoutOverwriting() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory profile = new();
            string rulesPath = Path.Combine(profile.Path, BooruContentProfileStore.FileName);
            const string initial = """{"schemaVersion":1,"revision":1,"settings":{"maximumRating":"explicit","globalBlacklist":"existing_tag","sourceBlacklists":[]}}""";
            await using DesktopSessionHost session = CreateSession(profile.Path, initial);
            BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(session.ProfileLeaseForTests);
            BooruUiHarness harness = CreateTwoHitHarness();
            BooruWorkbenchServices ports = harness.Services;
            session.BooruServices = new(ports.Search, ports.Queue, ports.Watchers, ports.Previews, ports.Clock, ports.Links) { Content = content };

            await using MainWindow window = new(session) { Width = 1440, Height = 920, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;

            BooruPage page = await OpenWorkbenchAsync(window);
            await BooruTestSupport.SearchAsync(page.Model.Search, "sky");
            Button chip = await WaitForChipAsync(window, page, BooruWorkbenchView.ResultTagPrefix + "101:spoiler_tag");
            TextBlock note = ById<TextBlock>(page.View, BooruWorkbenchView.LinkNoteName);

            ActivateBlacklistMenuOnChip(window, chip);
            Window confirm = await WaitForConfirmDialogAsync(window);

            const string concurrentUpdate = """{"schemaVersion":1,"revision":2,"settings":{"maximumRating":"explicit","globalBlacklist":"external_tag_changed","sourceBlacklists":[]}}""";
            await File.WriteAllTextAsync(rulesPath, concurrentUpdate);

            Click(ById<Button>(confirm, ConfirmDialogId + ".accept"));
            await BooruTestSupport.WaitAsync(
                () => !confirm.IsVisible && note.IsVisible && note.Text == Texts.T("booru.content.blacklistTag.changed"),
                "the conflict notice after confirming");

            Assert.Contains("workspace-error", note.Classes);
            Assert.Equal(concurrentUpdate, await File.ReadAllTextAsync(rulesPath));
            BooruContentProfileSnapshot onDisk = new BooruContentProfileStore(session.ProfileLeaseForTests).Load();
            Assert.Equal(2L, onDisk.Revision);
            Assert.Equal("external_tag_changed", onDisk.Settings.GlobalBlacklist);
            Assert.Equal(1L, content.Snapshot.Revision);
            Assert.Equal(["101", "102"], page.Model.Search.View.Rows.Select(row => row.Post.PostId));
        }
        finally { Texts.SetLanguage(previousLanguage); }
    });
}
