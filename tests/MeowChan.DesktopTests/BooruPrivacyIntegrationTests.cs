using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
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
public sealed class BooruPrivacyIntegrationTests
{
    private const string HistoryAction = "BooruSearchHistory";
    private const string PinsAction = "BooruPinnedSearchTags";
    private const string PrivacyAction = "BooruPreviewPrivacy";
    private const string PublicQuery = "fixture_public";
    private const string FixturePin = "fixture_pin";
    private const string GeneralPost = "101";
    private const string SensitivePost = "102";
    private const string BlacklistedPost = "103";
    private static readonly Guid NarrowProfile = Guid.Parse("64893b3f-4fb9-458a-8732-4cffdf17c0a3");

    [Fact]
    public void PrivacyPersistsTheTagsPreferenceAndExposesContentOnlyWhileRevealed() =>
        WithWorkbench(async (window, page, session, _, ports) =>
        {
            await SubmitSearchAsync(page, PublicQuery);
            SetPrivacy(window, page, enabled: true);
            BooruMediaSidebar sidebar = page.View.MediaSidebarForTests;
            Assert.True(sidebar.SourceTagsAvailable);
            Assert.False(sidebar.ShowsSourceTagContent);
            ContextGestures.Click(sidebar.TagsHeader);
            Assert.True(sidebar.TagsOpen);
            Assert.False(sidebar.ShowsSourceTagContent);
            Assert.Null(sidebar.Tags.Content);
            await BooruTestSupport.WaitAsync(() => session.Config.BooruSourceTagsExpanded, "the saved source tags preference");
            Assert.True(session.Config.BooruPreviewPrivacy);
            Assert.Null(sidebar.Facts.Content);
            int previewsBeforeTags = ports.Previews.Requests;
            sidebar.SetTagsOpen(false);
            ContextGestures.KeyStroke(sidebar.TagsHeader, Key.T, PhysicalKey.T);
            Assert.True(sidebar.TagsOpen);
            Assert.False(sidebar.Tags.IsEffectivelyVisible);
            Assert.True(sidebar.TagsHeader.IsKeyboardFocusWithin);

            var preview = Assert.Single(sidebar.GetVisualDescendants().OfType<BooruPreviewPresentation>());
            Assert.True(preview.Focus(NavigationMethod.Tab));
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
            await BooruTestSupport.WaitAsync(() => sidebar.Tags.IsEffectivelyVisible && sidebar.Tags.Content != null,
                "source tags for the revealed result");
            window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);
            Assert.False(sidebar.Tags.IsEffectivelyVisible);
            Assert.Null(sidebar.Tags.Content);
            Assert.Single(ports.Search.Searches);
            Assert.Equal(previewsBeforeTags, ports.Previews.Requests);
        }, sourceTagsExpanded: false);

    [Fact]
    public void PrivacyShowsItsStateWithoutHoverAndKeepsItThroughAProfileChange() =>
        WithWorkbench(async (window, page, _, content, _) =>
        {
            ToggleButton toggle = ById<ToggleButton>(page.View.Header, PrivacyAction);
            ContentPresenter presenter = Assert.Single(toggle.GetVisualDescendants().OfType<ContentPresenter>(),
                descendant => descendant.Name == "PART_ContentPresenter");
            Assert.Equal("image", IconButtons.KeyOf(toggle));
            Assert.True(toggle.TryFindResource("Workspace.Text", toggle.ActualThemeVariant, out object? text));
            Color foreground = Assert.IsAssignableFrom<ISolidColorBrush>(text).Color;
            AssertIconColor();
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color);
            ContextGestures.Click(toggle);
            window.MouseMove(new Point(window.ClientSize.Width / 2, window.ClientSize.Height / 2));
            ContextGestures.Settle(window);
            AssertActive();

            await SwitchProfile(window, page, content, NarrowProfile);
            BooruReviewTestPlatform.Resize(window, 800);
            AssertActive();

            ContextGestures.KeyStroke(toggle, Key.Space, PhysicalKey.Space);
            Assert.False(content.PreviewPrivacyEnabled);
            Assert.False(toggle.IsChecked);
            Assert.Equal("image", IconButtons.KeyOf(toggle));
            AssertIconColor();

            void AssertActive()
            {
                Assert.False(toggle.IsPointerOver);
                Assert.True(toggle.IsChecked == true && content.PreviewPrivacyEnabled);
                Assert.Equal("eye-off", IconButtons.KeyOf(toggle));
                Assert.Equal(Texts.T("booru.previewPrivacy.toggle"), AutomationProperties.GetName(toggle));
                AssertIconColor();
                Assert.True(toggle.TryFindResource("Workspace.AccentSurface", toggle.ActualThemeVariant, out object? surface));
                Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(surface).Color,
                    Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color);
            }

            void AssertIconColor()
            {
                Border icon = Assert.Single(toggle.GetVisualDescendants().OfType<Border>(),
                    border => border.IsEffectivelyVisible && border.OpacityMask is ImageBrush { Source: not null });
                Assert.Equal(IconButtons.KeyOf(toggle), MenuIcons.KeyOf(icon));
                Assert.Equal(foreground, Assert.IsAssignableFrom<ISolidColorBrush>(icon.Background).Color);
            }
        });

    [Fact]
    public void GermanPrivacyLabelFitsWithTheFullNameStillAvailable() =>
        WithWorkbench((window, page, _, _, _) =>
        {
            string previous = Texts.Language;
            try
            {
                Texts.SetLanguage("de");
                BooruReviewTestPlatform.Resize(window, 1380);
                ContextGestures.Settle(window);

                ToggleButton toggle = ById<ToggleButton>(page.View.Header, PrivacyAction);
                IconLabel label = Assert.IsAssignableFrom<IconLabel>(toggle.Content);
                Assert.True(label.Label.IsEffectivelyVisible);
                Assert.Equal(Texts.T("booru.previewPrivacy.short"), label.Text);
                Assert.All(label.Label.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
                string fullName = Texts.T("booru.previewPrivacy.toggle");
                Assert.Equal(fullName, AutomationProperties.GetName(toggle));
                Assert.Contains(fullName, Assert.IsType<string>(ToolTip.GetTip(toggle)));
                return Task.CompletedTask;
            }
            finally { Texts.SetLanguage(previous); }
        });

    [Fact]
    public void PrivacySuppressesHistoryAndClosesPinListInTheRealShell() =>
        WithWorkbench(async (window, page, session, content, ports) =>
        {
            var store = session.GetBooruSearchMemoryStore();
            BooruSearchMemoryScope scope = new(ports.Search.ProviderId, ports.Search.InstanceId);
            await store.PinAsync(scope, FixturePin);
            await SubmitSearchAsync(page, PublicQuery);
            Assert.Equal(new[] { PublicQuery }, await store.ReadAsync(scope, pins: false));
            OpenPinsFromOverflow(window, page);
            await BooruTestSupport.WaitAsync(() => PinDialog(window) is { IsVisible: true } dialog
                && ById<ListBox>(dialog, PinsAction + "List").Items.Contains(FixturePin), "the seeded pin list");

            // Modal windows temporarily disable the owner. Change the same session state that
            // the normal toggle uses while the dialog is still open.
            content.SetPreviewPrivacy(true);
            ContextGestures.Settle(window);
            Assert.Null(PinDialog(window));

            AssertNoOverflowMemory(window, page);
            await SubmitSearchAsync(page, "fixture_private");
            Assert.Equal("fixture_private", ports.Search.Searches.Last().Query);
            Assert.Equal(new[] { PublicQuery }, await store.ReadAsync(scope, pins: false));

            BooruReviewTestPlatform.Resize(window, 1920);
            SetPrivacy(window, page, enabled: false);
            OpenPinsFromOverflow(window, page);
            await BooruTestSupport.WaitAsync(() => PinDialog(window) is { IsVisible: true } dialog
                && ById<ListBox>(dialog, PinsAction + "List").Items.Contains(FixturePin), "the original pin after returning");
            PinDialog(window)!.Close();
            Assert.Equal(new[] { FixturePin }, await store.ReadAsync(scope, pins: true));
            await SubmitSearchAsync(page, "fixture_public_again");
            Assert.Equal(new[] { "fixture_public_again", PublicQuery }, await store.ReadAsync(scope, pins: false));
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PrivacySuppressesHistoryAcrossEitherSearchBoundary(bool privateAtSubmit) =>
        WithWorkbench(async (window, page, session, _, ports) =>
        {
            var store = session.GetBooruSearchMemoryStore();
            BooruSearchMemoryScope scope = new(ports.Search.ProviderId, ports.Search.InstanceId);
            await SubmitSearchAsync(page, PublicQuery);
            Assert.False(ById<ToggleButton>(page.View.Header, PrivacyAction).IsChecked == true);
            if (privateAtSubmit) SetPrivacy(window, page, enabled: true);
            string query = privateAtSubmit ? "fixture_private_start" : "fixture_private_finish";
            TaskCompletionSource<BooruCallResult<BooruResultPage>> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ports.Search.OnSearch = (_, _, _) => release.Task;
            Task pending = SubmitSearchAsync(page, query);
            try
            {
                await BooruTestSupport.WaitAsync(() => ports.Search.Searches.Any(entry => entry.Query == query),
                    "the search waiting on the in-process fixture");
                SetPrivacy(window, page, !privateAtSubmit);
            }
            finally
            {
                release.TrySetResult(Answer(query, 1, GeneralPost));
                await pending;
            }
            Assert.Equal(query, page.Model.Search.View.ExecutedQuery);
            Assert.Equal(new[] { PublicQuery }, await store.ReadAsync(scope, pins: false));
        });

    [Fact]
    public void NamedRuleSwitchRetiresRestrictedPreviewAndLateResultsAndPrivacyCannotGrantAccess() =>
        WithWorkbench(async (window, page, _, content, ports) =>
        {
            BooruPostView sensitive = BooruUiFixtures.Post(SensitivePost, rating: BooruRating.Sensitive);
            BooruPostView blacklisted = BooruUiFixtures.Post(BlacklistedPost, tags: ["fixture_blocked"]);
            BooruPostView allowed = BooruUiFixtures.Post(GeneralPost);
            ports.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, number, true, sensitive, blacklisted, allowed)));
            await SubmitSearchAsync(page, PublicQuery);
            Assert.Equal(3, page.Model.Search.View.Rows.Length);
            Image openImage = await ReadDecodedPreviewAsync(page, SensitivePost);

            await SwitchProfile(window, page, content, NarrowProfile);
            Assert.True(content.Allows(allowed));
            Assert.False(content.Allows(sensitive));
            Assert.False(content.Allows(blacklisted));
            Assert.True(openImage.Source is null || !openImage.IsEffectivelyVisible || !openImage.IsAttachedToVisualTree());

            BooruContentProfileSnapshot restricted = content.Snapshot;
            SetPrivacy(window, page, enabled: true);
            Assert.Same(restricted, content.Snapshot);
            Assert.Equal(GeneralPost, Assert.Single(page.Model.Search.View.Rows).Post.PostId);
            await page.Model.Search.LoadOriginalAsync(GeneralPost);
            Assert.Equal(GeneralPost, Assert.Single(ports.Queue.Loads).PostId);
            SetPrivacy(window, page, enabled: false);
            Assert.Same(restricted, content.Snapshot);
            Assert.Equal(GeneralPost, Assert.Single(page.Model.Search.View.Rows).Post.PostId);

            await SwitchProfile(window, page, content, BooruContentProfileStore.DefaultProfileId);
            TaskCompletionSource<BooruCallResult<BooruResultPage>> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ports.Search.OnSearch = (_, _, _) => release.Task;
            const string pendingQuery = "fixture_pending_rules";
            Task pending = SubmitSearchAsync(page, pendingQuery);
            int previewsBeforeRelease = 0;
            try
            {
                await BooruTestSupport.WaitAsync(() => ports.Search.Searches.Any(entry => entry.Query == pendingQuery),
                    "the pending metadata fixture");
                await SwitchProfile(window, page, content, NarrowProfile);
                previewsBeforeRelease = ports.Previews.Requests;
            }
            finally
            {
                release.TrySetResult(BooruCallResult<BooruResultPage>.Ok(
                    BooruUiFixtures.Page(pendingQuery, 1, true, sensitive, blacklisted)));
                await pending;
            }

            Assert.DoesNotContain(page.Model.Search.View.Rows, row => row.Post.PostId == SensitivePost || row.Post.PostId == BlacklistedPost);
            Assert.Equal(previewsBeforeRelease, ports.Previews.Requests);
            await page.Model.Search.LoadOriginalAsync(SensitivePost);
            await page.Model.Search.LoadOriginalAsync(BlacklistedPost);
            Assert.Empty(ports.Previews.SampleRequests);
            Assert.Equal(GeneralPost, Assert.Single(ports.Queue.Loads).PostId);
        });

    [Fact]
    public void ReturningToAnInactiveTabCannotRestoreRestrictedCachedPictures() =>
        WithWorkbench(async (window, page, _, content, ports) =>
        {
            BooruPostView sensitive = BooruUiFixtures.Post(SensitivePost, rating: BooruRating.Sensitive);
            BooruPostView blacklisted = BooruUiFixtures.Post(BlacklistedPost, tags: ["fixture_blocked"]);
            BooruPostView allowed = BooruUiFixtures.Post(GeneralPost);
            ports.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, number, true, sensitive, blacklisted, allowed)));
            const string inactive = "fixture_inactive_tab";
            Assert.True(page.View.TryShowQueryInNewTab(inactive));
            int inactiveId = Assert.IsType<int>(page.View.SearchTabs.ActiveId);
            await SubmitSearchAsync(page, inactive);
            Image cached = await ReadDecodedPreviewAsync(page, SensitivePost);
            Assert.True(page.View.TryShowQueryInNewTab("fixture_other_tab"));
            int otherId = Assert.IsType<int>(page.View.SearchTabs.ActiveId);
            Assert.NotEqual(inactiveId, otherId);
            await SwitchProfile(window, page, content, NarrowProfile);
            Assert.Equal(otherId, page.View.SearchTabs.ActiveId);
            Assert.True(page.View.SearchTabs.Select(inactiveId));
            await BooruTestSupport.WaitAsync(() => page.Model.Search.View.ExecutedQuery == inactive,
                "the earlier result returns on the inactive tab");
            Assert.Equal(GeneralPost, Assert.Single(page.Model.Search.View.Rows).Post.PostId);
            Assert.True(cached.Source is null || !cached.IsEffectivelyVisible || !cached.IsAttachedToVisualTree());
            await page.Model.Search.LoadOriginalAsync(SensitivePost);
            await page.Model.Search.LoadOriginalAsync(BlacklistedPost);
            Assert.Empty(ports.Queue.Loads);
        });

    private static void WithWorkbench(Func<MainWindow, BooruPage, DesktopSessionHost, BooruWorkspaceContent, BooruUiHarness, Task> test,
        bool sourceTagsExpanded = true) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, Language = "en",
                WorkspaceMode = "Advanced", ShowBooruTools = true, AutomaticUpdateChecks = false,
                BooruSearchTabs = 3, RestoreBooruSearchTabs = false, BooruPageView = "grid", BooruSourceTagsExpanded = sourceTagsExpanded
            }.SaveConfig(profile.Path);
            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            using (ProfileAdmissionToken writer = lease.Admission.EnterStoreWriter())
            {
                BooruContentProfileStore rules = new(lease);
                BooruContentSettings wide = new(BooruPostClaimRating.Sensitive, string.Empty, []);
                BooruContentProfileSnapshot initial = rules.SaveAdmitted(wide, 0, writer);
                BooruNamedContentProfile narrow = new(NarrowProfile, "QA narrow",
                    new(BooruPostClaimRating.General, string.Empty, [new("danbooru", "default", "fixture_blocked")]));
                rules.SaveProfilesAdmitted(new(initial, initial.ActiveProfileId, [.. initial.Profiles, narrow]), writer);
            }

            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(session.ProfileLeaseForTests);
            BooruUiHarness ports = new();
            ports.Serve(pages: 1, perPage: 1);
            session.BooruServices = new(ports.Search, ports.Queue, ports.Watchers, ports.Previews, ports.Clock)
            {
                Content = content
            };
            await using MainWindow window = new(session) { Width = 1920, Height = 880, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;

            var navigation = Assert.Single(window.GetLogicalDescendants().OfType<Button>(),
                control => control.Name == "BooruNavigationButton");
            await BooruTestSupport.WaitAsync(() => navigation.IsEffectivelyEnabled, "Booru navigation");
            Click(navigation);
            await BooruTestSupport.WaitAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Booru, "the Booru page");
            var page = Assert.IsType<BooruPage>(window.BooruPageForTests);
            await page.SearchTabsReady;
            ContextGestures.Settle(window);
            await test(window, page, session, content, ports);
        });

    private static Task SubmitSearchAsync(BooruPage page, string query)
    {
        page.View.ShowQuery(query);
        return page.View.SubmitSearchAsync();
    }

    private static void AssertNoOverflowMemory(Window window, BooruPage page)
    {
        BooruReviewTestPlatform.Resize(window, 760);
        var overflow = ById<Button>(page, BooruWorkbenchView.SearchOverflowName);
        var menu = Assert.IsType<MenuFlyout>(overflow.Flyout);
        Assert.True(overflow.IsEffectivelyVisible);
        ContextGestures.Click(overflow);
        Assert.True(menu.IsOpen);
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item =>
            item.IsEffectivelyVisible && (AutomationProperties.GetAutomationId(item) == PinsAction + "Overflow"
                || AutomationProperties.GetAutomationId(item) == HistoryAction + "Overflow"));
        menu.Hide();
        ContextGestures.Settle(window);
    }

    private static void OpenPinsFromOverflow(Window window, BooruPage page)
    {
        var overflow = ById<Button>(page, BooruWorkbenchView.SearchOverflowName);
        ContextGestures.Click(overflow);
        ContextGestures.Settle(window);
        var menu = Assert.IsType<MenuFlyout>(overflow.Flyout);
        Assert.True(menu.IsOpen);
        MenuItem history = Assert.Single(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == HistoryAction + "Overflow");
        Assert.True(history.IsEffectivelyVisible && history.IsEffectivelyEnabled);
        MenuItem pins = Assert.Single(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == PinsAction + "Overflow");
        Assert.True(pins.IsEffectivelyVisible && pins.IsEffectivelyEnabled);
        ContextGestures.ClickMenuItem(pins, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(pins)), moveFirst: true);
    }

    private static void SetPrivacy(Window window, BooruPage page, bool enabled)
    {
        var toggle = ById<ToggleButton>(page.View.Header, PrivacyAction);
        Assert.True(toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled);
        Assert.NotEqual(enabled, toggle.IsChecked == true);
        Click(toggle);
        ContextGestures.Settle(window);
        Assert.Equal(enabled, toggle.IsChecked == true);
    }

    private static async Task SwitchProfile(Window window, BooruPage page, BooruWorkspaceContent content, Guid id)
    {
        MenuItem profiles = BooruReviewTestPlatform.OpenContentProfiles(page.View.Header);
        MenuItem option = BooruReviewTestPlatform.ProfileChoice(profiles, id);
        Assert.False(option.IsChecked);
        option.Command!.Execute(null);
        await BooruTestSupport.WaitAsync(() => content.Snapshot.ActiveProfileId == id,
            "the named profile switch");
        ContextGestures.Settle(window);
    }

    private static BooruCallResult<BooruResultPage> Answer(string query, int number, string id) =>
        BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, true, BooruUiFixtures.Post(id)));

    private static async Task<Image> ReadDecodedPreviewAsync(BooruPage page, string id)
    {
        string name = "BooruPreview:" + id;
        await BooruTestSupport.WaitAsync(() => page.GetVisualDescendants().OfType<Image>().Any(image =>
            AutomationProperties.GetAutomationId(image) == name && image.Source is not null), "the decoded preview");
        return ById<Image>(page, name);
    }

    private static Window? PinDialog(Window owner) => owner.OwnedWindows.SingleOrDefault(window =>
        AutomationProperties.GetAutomationId(window) == PinsAction + "Dialog");

    private static T ById<T>(Control root, string id) where T : Control => Assert.Single(
        root.GetVisualDescendants().OfType<T>(), control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
