using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruSearchDestinationTests
{
    [Theory]
    [InlineData(BooruPostKey.DefaultInstance)]
    [InlineData("second-instance")]
    public void WatcherSearchUsesTheExactE926BindingAndPreservesEditsAtTheTabLimit(string instance) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruUiHarness danbooru = new();
            BooruUiHarness e926 = new();
            FakeBooruSearchPort source = new() { ProviderId = "e926", ProviderName = "e926", InstanceId = instance };
            FakeBooruSearchPort otherInstance = new()
            {
                ProviderId = "e926", InstanceId = instance == BooruPostKey.DefaultInstance ? "other" : BooruPostKey.DefaultInstance
            };
            const string watchedQuery = "wolf rating:s";
            e926.Watchers.Seed(BooruUiFixtures.Watcher("w", watchedQuery, clock: e926.Clock));
            BooruWorkbenchServices selected = new(source, e926.Queue, e926.Watchers, e926.Previews, e926.Clock);
            BooruUiHarness foreign = new();
            BooruWorkbenchServices other = new(otherInstance, foreign.Queue, foreign.Watchers, foreign.Previews, foreign.Clock);
            using BooruPage page = new(danbooru.Services, [danbooru.Services, other, selected]);
            Window window = new() { Content = page, Width = 1000, Height = 650 };
            try
            {
                window.Show();
                BooruComponentDispatcher.Wait(page.ActivateAsync());
                BooruWorkbenchView view = page.View;
                view.SearchTabsLimit = () => Config.BooruSearchTabsMinimum;
                Assert.True(view.TryShowQueryInNewTab(watchedQuery, otherInstance));
                int draft = Assert.Single(view.SearchTabs.Ids);
                OpenWatcherSearch();
                Assert.Equal((watchedQuery, 1), Assert.Single(source.Searches));
                Assert.Equal(instance, page.Model.Search.View.InstanceId);
                Assert.Equal(0, otherInstance.Requests);
                Assert.Equal(0, danbooru.Search.Requests);
                Assert.Equal(2, view.SearchTabs.Ids.Count);
                int search = view.SearchTabs.ActiveId!.Value;

                OpenWatcherSearch();
                Assert.Equal(search, view.SearchTabs.ActiveId);
                Assert.Single(source.Searches);
                Assert.Equal(watchedQuery, view.SearchTabs.ViewOf(draft)!.Input);

                view.ShowQuery("unfinished_edit");
                OpenWatcherSearch();
                Assert.Equal("unfinished_edit", page.Model.Search.View.Input);
                Assert.Single(source.Searches);
                Assert.Equal(Texts.T("booru.tabs.limit", 2), FindVisual<TextBlock>(view, BooruWorkbenchView.TabLimitNoticeName).Text);

                view.CanNavigateWatcher = _ => false;
                OpenWatcherSearch();
                Assert.Equal(Texts.T("booru.ui.status.unavailable"), FindVisual<TextBlock>(view, BooruWorkbenchView.LinkNoteName).Text);
                Assert.Single(source.Searches);

                void OpenWatcherSearch()
                {
                    view.ShowWatchers(source);
                    Settle(window);
                    Click(FindVisual<Button>(view, BooruWorkbenchView.WatcherSearchPrefix + "w"));
                    Settle(window);
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AlternateSubmissionPreservesSafebooruOrigin() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        using BooruPage page = new(harness.Services);
        Assert.True(page.View.TryShowQueryInNewTab("wolf", isSafebooru: true));
        BooruComponentDispatcher.Wait(page.View.SubmitSearchAsync(alternate: true));
        Assert.Equal(2, page.View.SearchTabs.Ids.Count);
        Assert.True(page.View.SearchTabs.ActiveIsSafebooru);
        Assert.Equal("Safe: wolf", page.View.SearchTabs.Title(page.View.SearchTabs.ActiveId!.Value,
            new Config(), "New search", id => id));
    });

    [Theory]
    [InlineData(WorkView.Barebones)]
    [InlineData(WorkView.Simple)]
    [InlineData(WorkView.Advanced)]
    public void TabSettingsMenuRoutesToTheExistingFieldsAndTheClickedSource(WorkView workView) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        FakeBooruSearchPort source = new()
        {
            ProviderId = DanbooruPostReference.ProviderId, ProviderName = "Danbooru", InstanceId = "second-instance"
        };
        BooruWorkbenchServices secondInstance = new(source, harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
        using BooruPage page = new(harness.Services, [harness.Services, secondInstance]);
        BooruWorkbenchView view = page.View;
        List<(string FieldId, string? SourceKey)> visits = new();
        view.ShowTabSettings = (fieldId, sourceKey) => visits.Add((fieldId, sourceKey));
        Window window = new() { Content = page, Width = 900, Height = 550 };
        try
        {
            window.Show();
            view.ApplyWorkView(workView, viewChanged: true);
            Assert.True(view.TryShowQueryInNewTab("wolf", source, isSafebooru: true));
            int clicked = view.SearchTabs.ActiveId!.Value;
            Assert.True(view.TryShowQueryInNewTab("cat"));
            int active = view.SearchTabs.ActiveId!.Value;
            Settle(window);
            TabItem tab = Tab(view.Tabs, clicked);

            Invoke("booru.tabs.settings.format");
            Invoke("booru.tabs.settings.prefix");

            string sourceKey = BooruTabTitles.SourceKey(BooruTabTitles.SafeSource, source.InstanceId);
            Assert.Collection(visits,
                visit => Assert.Equal((SettingsFieldId.BooruTabTitleFormat, (string?)null), visit),
                visit => Assert.Equal((SettingsFieldId.BooruTabSourcePrefix, (string?)sourceKey), visit));
            Assert.Equal(active, view.SearchTabs.ActiveId);
            Assert.Equal(0, harness.ProviderRequests);
            Assert.Equal(0, source.Requests);

            void Invoke(string id)
            {
                tab.ContextMenu?.Close();
                OpenTabMenu(tab);
                MenuItem item = Assert.Single(tab.ContextMenu!.Items.OfType<MenuItem>(), entry => Equals(entry.Tag, id));
                Assert.True(item.Command!.CanExecute(item.CommandParameter));
                item.Command.Execute(item.CommandParameter);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("menu")]
    [InlineData("double tap")]
    [InlineData("F2")]
    public void RenameGesturesSetAndClearTheFullTabTitle(string gesture) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 900, Height = 550 };
        try
        {
            window.Show();
            Assert.True(page.View.TryShowQueryInNewTab("wolf"));
            int id = Assert.Single(page.View.SearchTabs.Ids);
            Assert.True(page.View.TryShowQueryInNewTab("fox"));
            int other = page.View.SearchTabs.Ids[1];
            Settle(window);
            TabItem tab = Tab(page.View.Tabs, id);
            TabItem otherTab = Tab(page.View.Tabs, other);
            ContextGestures.Click(tab);
            Assert.Equal(id, page.View.SearchTabs.ActiveId);
            Assert.Equal("Danb: New search", AutomationProperties.GetName(tab));

            tab.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.R, KeyModifiers = KeyModifiers.Meta });
            Assert.Empty(window.OwnedWindows);
            OpenRename();
            string name = new('W', Config.BooruTabNameMaximum);
            SaveName(name);
            Assert.Equal(name, AutomationProperties.GetName(tab));
            string tip = string.Join(Environment.NewLine, name, Texts.T("booru.ui.query.draft", "wolf"),
                Texts.T("booru.tabs.menuHint"));
            Assert.Equal(tip, ToolTip.GetTip(tab));
            Assert.Equal(tip, AutomationProperties.GetHelpText(tab));
            TextBlock label = Assert.Single(Assert.IsAssignableFrom<Panel>(tab.Header).Children.OfType<TextBlock>());
            Assert.True(label.IsEffectivelyVisible);
            Assert.Equal(name, label.Text);
            Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, label.TextTrimming);
            Assert.True(label.Bounds.Width > 0 && label.Bounds.Width < tab.Bounds.Width);
            Assert.True(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
            Assert.Equal("Danb: New search", AutomationProperties.GetName(otherTab));

            OpenRename();
            SaveName(string.Empty);
            Assert.Equal("Danb: New search", AutomationProperties.GetName(tab));
            Assert.Equal("Danb: New search", AutomationProperties.GetName(otherTab));
            Assert.Equal(new[] { id, other }, page.View.SearchTabs.Ids);
            Assert.Equal(0, harness.ProviderRequests);

            void OpenRename()
            {
                if (gesture == "menu")
                {
                    ContextGestures.MenuKey(tab);
                    ContextMenu menu = Assert.IsType<ContextMenu>(tab.ContextMenu);
                    Assert.True(menu.IsOpen);
                    MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), entry => Equals(entry.Tag, "booru.tabs.rename"));
                    ContextGestures.ClickMenuItem(item, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item)), moveFirst: true);
                }
                else if (gesture == "double tap")
                {
                    ContextGestures.DoubleClick(tab);
                }
                else
                {
                    ContextGestures.KeyStroke(tab, Key.F2, PhysicalKey.F2);
                }
                Settle(window);
            }

            void SaveName(string title)
            {
                Window dialog = Assert.Single(window.OwnedWindows, modal => modal.IsVisible);
                TextBox input = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(),
                    control => AutomationProperties.GetAutomationId(control) == "BooruSearchTabTitleInput");
                input.Text = title;
                Click(Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => button.IsDefault));
                Settle(window);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void WatchersButtonKeepsItsTabOpenAndClosingItReturnsToTheSameSearchAndInput() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 900, Height = 550 };
        try
        {
            window.Show();
            window.Activate();
            BooruWorkbenchView view = page.View;
            Assert.True(view.TryShowQueryInNewTab("cat"));
            Settle(window);
            TabControl tabs = FindVisual<TabControl>(view, BooruWorkbenchView.TabsName);
            int id = Assert.Single(view.SearchTabs.Ids);
            TabItem search = Tab(tabs, id);
            Assert.Same(search, tabs.SelectedItem);
            Button button = FindWatchersButton(page);
            ContextGestures.Click(button);
            Settle(window);
            TabItem watchers = FindVisual<TabItem>(view, BooruWorkbenchView.WatchersTabName);
            Assert.Same(watchers, tabs.SelectedItem);
            ContextGestures.Click(button);
            Settle(window);
            Assert.Same(watchers, tabs.SelectedItem);
            Assert.Equal(id, view.SearchTabs.ActiveId);
            ContextGestures.Click(FindVisual<Button>(watchers, BooruWorkbenchView.CloseWatchersName));
            Settle(window);
            Assert.Same(search, tabs.SelectedItem);
            Assert.DoesNotContain(watchers, tabs.Items);
            TextBox input = SearchControl<TextBox>(view, BooruWorkbenchView.InputName);
            Assert.Equal("cat", input.Text);
            Assert.True(input.IsKeyboardFocusWithin);
            Assert.True(button.IsTabStop);
            Assert.True(button.Focus(NavigationMethod.Tab));
            Assert.True(button.IsKeyboardFocusWithin);
            ContextGestures.Click(button);
            Assert.Same(watchers, tabs.SelectedItem);
            ContextGestures.Click(FindVisual<Button>(watchers, BooruWorkbenchView.CloseWatchersName));
            Settle(window);
            Assert.Same(search, tabs.SelectedItem);
            Assert.True(input.IsKeyboardFocusWithin);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void WatchersButtonCountsActiveLocalWatchersAndFollowsLanguageChanges() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        DateTimeOffset now = harness.Clock.GetUtcNow();
        harness.Watchers.Seed(Enumerable.Range(1, 12)
            .Select(number => new BooruWatcherView($"watcher-{number}", $"tag_{number}", BooruWatcherStatus.Active, now)).ToArray());
        harness.Watchers.Seed(new BooruWatcherView("paused", "dog", BooruWatcherStatus.Paused, now),
            new BooruWatcherView("removed", "sky", BooruWatcherStatus.Removed, now));
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1920, Height = 760 };
        Button button = FindWatchersButton(page);
        try
        {
            window.Show();
            Assert.Equal("eye", IconButtons.KeyOf(button));
            AssertLabel("Watchers (0)", 0, 0);

            BooruComponentDispatcher.Wait(page.ActivateAsync());
            AssertLabel("Watchers (13)", 13, 12);

            BooruComponentDispatcher.Wait(page.Model.Watchers.PauseAsync("watcher-1"));
            AssertLabel("Watchers (13)", 13, 11);

            Texts.SetLanguage("de");
            AssertLabel("Suchbeobachtungen (13)", 13, 11);
            Assert.Equal(0, harness.ProviderRequests);
        }
        finally { window.Close(); }

        void AssertLabel(string label, int total, int active)
        {
            Settle(window);
            Assert.Equal(label, Assert.Single(Assert.IsAssignableFrom<Panel>(button.Content).Children.OfType<TextBlock>()).Text);
            Assert.Equal(label, AutomationProperties.GetName(button));
            string tip = Texts.T("booru.tabs.watchersSummary", harness.Search.ProviderName, total, active);
            Assert.Equal(tip, ToolTip.GetTip(button));
            Assert.Equal(tip + Environment.NewLine + Texts.Count("booru.tabs.watchersTip", active), AutomationProperties.GetHelpText(button));
        }
    });

    [Fact]
    public void PageTabsAndActionsSitAboveTheActiveSearchAndAlignedResults() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 2, perPage: 3);
        BooruContentSettings settings = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, settings, new BooruContentFilter(1, settings)));
        BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };
        using BooruPage page = new(services);
        page.View.EditContent = () => { };
        Window window = new() { Content = page, Width = 1280, Height = 760 };
        string previousLanguage = Texts.Language;
        try
        {
            window.Show();
            window.Activate();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            Assert.True(page.View.TryShowQueryInNewTab("car"));
            BooruComponentDispatcher.Wait(page.View.SubmitSearchAsync());
            Settle(window);

            Panel toolbar = Named<Panel>("BooruPageToolbar");
            TextBlock heading = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(),
                text => AutomationProperties.GetHeadingLevel(text) == 1);
            TabControl tabs = page.View.Tabs;
            Button watchers = FindWatchersButton(page);
            ToggleButton privacy = FindVisual<ToggleButton>(toolbar, "BooruPreviewPrivacy");
            Button shield = FindVisual<Button>(toolbar, "BooruContentSettings");
            HelpButton help = Named<HelpButton>(BooruWorkbenchView.SearchHelpName);
            Control search = FindVisual<Control>(page.View.Header, "BooruSearchToolbar");
            // booru-design-final 3.1: the result tools are the trailing slots of toolbar row 2.
            Panel resultTools = Named<Panel>("BooruResultSlots");
            Control pager = Named<Control>("BooruResultNavigation");
            Control viewSlot = Named<Control>("BooruViewSlot");
            ScrollViewer viewport = Named<ScrollViewer>("BooruResultScroll");
            Control band = Named<Control>(BooruWorkbenchView.NoticeBandName);
            double gap = WorkspaceTokens.Space(8);
            Texts.Initialize();
            foreach (var language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                foreach (double width in new[] { 800d, 1280d, 1920d })
                {
                    BooruReviewTestPlatform.Resize(window, width);
                    Settle(window);

                    Assert.Equal(Texts.T("nav.booru"), heading.Text);
                    Assert.Equal(0d, heading.Opacity);
                    Assert.Equal(0d, heading.Bounds.Height);
                    Assert.Equal(heading.Text, AutomationProperties.GetName(page.View));
                    Assert.Equal(Texts.Own("booru.tabs.searchTabs"), AutomationProperties.GetName(tabs));
                    Assert.True(((TabItem)tabs.SelectedItem!).IsSelected);
                    Rect searchBounds = InPage(search), resultBounds = InPage(resultTools);
                    bool wraps = resultBounds.Top > searchBounds.Top + 1;
                    int rows = wraps ? 3 : 2;
                    AssertAligned(tabs.Bounds.Height * rows + gap * (rows - 1), toolbar.Bounds.Height);
                    AssertAligned(InPage(toolbar).Right, resultBounds.Right);
                    AssertAligned(InPage(toolbar).Right, InPage(help).Right);
                    Assert.True(InPage(resultTools).Left < InPage(pager).Left);
                    Assert.True(InPage(pager).Right < InPage(viewSlot).Left);
                    // No result line under the hits; the notice band takes no room without a notice.
                    Assert.False(band.IsVisible);
                    TextBox status = Named<TextBox>("BooruPageNumber");
                    Assert.Contains(BooruText.SearchStatus(page.Model.Search.View, false),
                        Assert.IsType<string>(ToolTip.GetTip(status)));
                    AssertAligned(gap, searchBounds.Top - InPage(tabs).Bottom);
                    if (wraps)
                    {
                        Assert.Equal(800d, width);
                        AssertAligned(gap, resultBounds.Top - searchBounds.Bottom);
                        AssertAligned(InPage(toolbar).Right, searchBounds.Right);
                    }
                    else
                    {
                        AssertAligned(searchBounds.Top, resultBounds.Top);
                        Assert.True(searchBounds.Right <= resultBounds.Left);
                    }
                    AssertAligned(gap, InPage(viewport).Top - resultBounds.Bottom);

                    Control previous = tabs;
                    foreach (Control action in new Control[] { watchers, privacy, shield, help })
                    {
                        Assert.True(action.IsEffectivelyVisible && InPage(action).Width > 0);
                        Assert.True(InPage(previous).Right <= InPage(action).Left);
                        AssertAligned(InPage(tabs).Center.Y, InPage(action).Center.Y);
                        previous = action;
                    }
                    IFocusManager focus = window.FocusManager!;
                    Assert.True(watchers.Focus());
                    foreach (Control action in new Control[] { privacy, shield, help })
                    {
                        Assert.True(focus.TryMoveFocus(NavigationDirection.Next));
                        Assert.Same(action, focus.GetFocusedElement());
                    }
                }
            }

            BooruReviewTestPlatform.Resize(window, 800);
            page.View.SearchTabsLimit = () => 12;
            for (int i = 0; i < 10; i++) Assert.True(page.View.TryShowQueryInNewTab($"long-search-query-{i}"));
            Settle(window);
            ScrollViewer strip = FindVisual<ScrollViewer>(tabs, "BooruTabStrip");
            Assert.True(strip.Extent.Width > strip.Viewport.Width && strip.Offset.X > 0);
            AssertAligned(tabs.Bounds.Height * 2 + gap, toolbar.Bounds.Height);
            AssertAligned(InPage(toolbar).Right, InPage(help).Right);
            Assert.Equal(("car", 1), Assert.Single(harness.Search.Searches));

            T Named<T>(string name) where T : Control => page.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
            Rect InPage(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
            static void AssertAligned(double expected, double actual) => Assert.InRange(actual, expected - 1, expected + 1);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void ProfileMenuFitsTheHeaderAndRejectsADisplacedChoice() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        Guid secondId = Guid.NewGuid();
        BooruContentSettings initialSettings = new(BooruPostClaimRating.Sensitive, string.Empty, []);
        BooruContentSettings strictSettings = new(BooruPostClaimRating.General, "blocked_tag", []);
        BooruNamedContentProfile first = new(BooruContentProfileStore.DefaultProfileId, null, initialSettings);
        BooruNamedContentProfile second = new(secondId, "Strict Filtering for Shared Narrow Displays", strictSettings);
        BooruContentProfileSnapshot snapshot = new(BooruContentProfileState.Ready, initialSettings,
            new BooruContentFilter(1, initialSettings))
        {
            ActiveProfileId = first.Id, Profiles = [first, second], UsesNamedProfiles = true
        };
        BooruWorkspaceContent content = new(snapshot);
        BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };
        harness.Watchers.CatalogUsage = new(80, 2, 100);
        using BooruPage page = new(services);
        page.View.EditContent = () => { };
        List<Guid> switches = [];
        page.View.SwitchContentProfile = (id, revision) =>
        {
            switches.Add(id);
            BooruNamedContentProfile chosen = content.Snapshot.Profiles.Single(profile => profile.Id == id);
            long nextRevision = revision + 1;
            content.Publish(content.Snapshot with
            {
                Settings = chosen.Settings,
                Filter = new BooruContentFilter(nextRevision, chosen.Settings),
                ActiveProfileId = chosen.Id
            });
            return Task.CompletedTask;
        };
        Window window = new() { Content = page, Width = 1360, Height = 600 };
        try
        {
            window.Show();
            window.Activate();
            page.View.ApplyWorkView(WorkView.Barebones, viewChanged: true);
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            Button button = FindWatchersButton(page);
            HelpButton help = page.View.Header.GetVisualDescendants().OfType<HelpButton>()
                .Single(control => control.Name == BooruWorkbenchView.SearchHelpName);
            StackPanel actions = Assert.IsType<StackPanel>(help.GetVisualParent());
            ToggleButton privacy = FindVisual<ToggleButton>(actions, "BooruPreviewPrivacy");
            Button shield = FindVisual<Button>(actions, "BooruContentSettings");
            Button more = FindVisual<Button>(actions, "BooruMore");
            Border browser = page.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "BooruPageBody");

            foreach (string language in new[] { "en", "de", "pl", "ja" })
            {
                Texts.SetLanguage(language);
                foreach (double width in new[] { 800d, 1280d, 1920d })
                {
                    BooruReviewTestPlatform.Resize(window, width);
                    Assert.True(more.IsEffectivelyVisible && more.IsEffectivelyEnabled);
                    Rect browserBox = InPage(browser);
                    Rect actionsBox = InPage(actions);
                    Assert.True(actionsBox.Left >= browserBox.Left && actionsBox.Right <= browserBox.Right + 0.5);
                    Assert.True(InPage(button).Right <= InPage(privacy).Left);
                    Control search = FindVisual<Control>(page.View.Header, "BooruSearchToolbar");
                    Assert.Equal(8d, browserBox.Top - InPage(search).Bottom, 0);
                    Assert.Equal(8d, InPage(search).Top - actionsBox.Bottom, 0);
                    Assert.Equal(browserBox.Right, actionsBox.Right, 0);
                    Assert.True(InPage(page.View.Tabs).Right <= actionsBox.Left);

                    IFocusManager focus = window.FocusManager!;
                    Assert.True(button.Focus());
                    foreach (Control next in new Control[] { privacy, shield, help, more })
                    {
                        Press(PhysicalKey.Tab);
                        Assert.Same(next, focus.GetFocusedElement());
                    }
                    foreach (Control previous in new Control[] { help, shield, privacy, button })
                    {
                        Press(PhysicalKey.Tab, RawInputModifiers.Shift);
                        Assert.Same(previous, focus.GetFocusedElement());
                    }
                }
            }

            Texts.SetLanguage("en");
            BooruReviewTestPlatform.Resize(window, 760);
            IFocusManager keyboardFocus = window.FocusManager!;
            Assert.True(more.Focus());
            Press(PhysicalKey.Enter);
            ContextMenu popup = Assert.IsType<ContextMenu>(more.ContextMenu);
            MenuItem profiles = BooruReviewTestPlatform.ContentProfiles(popup);
            Assert.Contains(BooruNamedContentProfileDialog.DisplayName(first), Assert.IsType<string>(profiles.Header));
            Assert.True(BooruReviewTestPlatform.ProfileChoice(profiles, first.Id).IsChecked);
            MenuItem stale = BooruReviewTestPlatform.ProfileChoice(profiles, second.Id);
            Press(PhysicalKey.Escape);
            Assert.False(popup.IsOpen);
            Assert.Equal(first.Id, content.Snapshot.ActiveProfileId);
            Assert.Empty(switches);
            Assert.Same(more, keyboardFocus.GetFocusedElement());

            page.View.ShowWatchers();
            stale.Command!.Execute(null);
            Assert.Empty(switches);
            MenuItem fresh = BooruReviewTestPlatform.OpenContentProfiles(page.View.Header);
            BooruReviewTestPlatform.ProfileChoice(fresh, second.Id).Command!.Execute(null);
            Settle(window);
            Assert.Equal(second.Id, content.Snapshot.ActiveProfileId);
            Assert.Equal([second.Id], switches);

            Rect InPage(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);

            void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPressQwerty(key, modifiers);
                window.KeyReleaseQwerty(key, modifiers);
                Settle(window);
            }
        }
        finally { window.Close(); }
    });

    private static Button FindWatchersButton(BooruPage page) => page.View.Header.GetVisualDescendants().OfType<Button>()
        .Single(button => AutomationProperties.GetAutomationId(button) == BooruWorkbenchView.OpenWatchersName);

    [Fact]
    public void TheRetiredPreferenceCanStillBeReadFromAnOldProfile()
    {
        Config old = JsonSerializer.Deserialize("""{"BooruNewSearchTarget":"CurrentTab"}""", ConfigJsonContext.Default.Config)!;
        old.Validate();
        Assert.Equal("CurrentTab", old.BooruNewSearchTarget);
        Assert.False(SettingsTransfer.Export(old).ContainsKey(nameof(Config.BooruNewSearchTarget)));
        old.BooruNewSearchTarget = "Unknown";
        old.Validate();
    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void EnterGesturesAreEffectiveAndCollisionFree(ShortcutPlatform platform)
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
        string submit = BooruWorkbenchView.SubmitCommand;
        string alternate = BooruWorkbenchView.AlternateSubmitCommand;
        Assert.DoesNotContain(bindings.Issues, issue => issue.CommandId == submit || issue.CommandId == alternate);
        Assert.True(BooruWorkbenchView.MatchesSearchShortcut(Enter(), submit, bindings));
        Assert.False(BooruWorkbenchView.MatchesSearchShortcut(Enter(KeyModifiers.Shift), submit, bindings));
        Assert.True(BooruWorkbenchView.MatchesSearchShortcut(Enter(KeyModifiers.Shift), alternate, bindings));
        Assert.False(BooruWorkbenchView.MatchesSearchShortcut(Enter(KeyModifiers.Meta), alternate, bindings));
        Assert.NotNull(CommandCatalog.ShortcutTooltipDisplay(alternate, platform == ShortcutPlatform.MacOS, "booru", bindings));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FirstEnterCreatesTheTabAndTheAlternateActionOpensAnother(bool alternate, bool fromButton) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 900, Height = 550 };
        try
        {
            window.Show();
            window.Activate();
            Settle(window);
            BooruWorkbenchView view = page.View;
            Assert.Empty(view.SearchTabs.Ids);
            Assert.Null(view.SearchTabs.ActiveId);
            TextBox input = SearchControl<TextBox>(view, BooruWorkbenchView.InputName);
            Assert.True(input.IsEffectivelyVisible);
            Assert.True(input.Bounds.Width > 0);
            Assert.Empty(harness.Search.Searches);

            input.Text = "cat";
            ContextGestures.KeyStroke(input, Key.Enter, PhysicalKey.Enter);
            Settle(window);
            Assert.Equal(("cat", 1), Assert.Single(harness.Search.Searches));
            int original = Assert.Single(view.SearchTabs.Ids);
            TabItem originalItem = Tab(view.Tabs, original);
            Assert.Equal("Danb: cat", AutomationProperties.GetName(originalItem));

            input.Text = "dog";
            Settle(window);
            Assert.Equal("Danb: cat", AutomationProperties.GetName(originalItem));
            if (fromButton)
            {
                Button options = SearchControl<Button>(view, BooruWorkbenchView.SearchOverflowName);
                ContextGestures.Click(options);
                MenuFlyout menu = Assert.IsType<MenuFlyout>(options.Flyout);
                Assert.True(menu.IsOpen);
                MenuItem searchInNewTab = Assert.Single(menu.Items.OfType<MenuItem>(),
                    item => AutomationProperties.GetAutomationId(item) == BooruWorkbenchView.AlternateSubmitName + "Overflow");
                Assert.True(searchInNewTab.IsEffectivelyVisible && searchInNewTab.IsEffectivelyEnabled);
                Assert.Equal(Texts.T("booru.tabs.searchNewShort"), AutomationProperties.GetName(searchInNewTab));
                ContextGestures.ClickMenuItem(searchInNewTab, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(searchInNewTab)),
                    moveFirst: true);
            }
            else
            {
                ContextGestures.KeyStroke(input, Key.Enter, PhysicalKey.Enter,
                    alternate ? RawInputModifiers.Shift : RawInputModifiers.None);
            }
            Settle(window);
            Assert.Equal(alternate ? 2 : 1, view.SearchTabs.Ids.Count);
            Assert.Equal("dog", page.Model.Search.View.ExecutedQuery);
            Assert.Equal(alternate ? "cat" : "dog", view.SearchTabs.ViewOf(original)?.ExecutedQuery);
            Assert.Equal(new[] { ("cat", 1), ("dog", 1) }, harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void CopyAndHandoffPreserveResultsAtCapacityAndWatchersCanReopenIndependently() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 900, Height = 550 };
        try
        {
            window.Show();
            window.Activate();
            Settle(window);
            BooruWorkbenchView view = page.View;
            view.SearchTabsLimit = () => 2;
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Settle(window);

            TabControl strip = view.Tabs;
            int original = Assert.Single(view.SearchTabs.Ids);
            TabItem originalItem = Tab(strip, original);
            OpenTabMenu(originalItem);
            MenuItem copy = Assert.Single(originalItem.ContextMenu!.Items.OfType<MenuItem>(),
                item => Equals(item.Tag, "booru.tabs.duplicate"));
            copy.Command!.Execute(copy.CommandParameter);
            Settle(window);
            int active = Assert.IsType<int>(view.SearchTabs.ActiveId);
            Assert.NotEqual(original, active);
            Assert.Equal("cat", page.Model.Search.View.ExecutedQuery);
            Assert.Single(page.Model.Search.View.Rows);
            Assert.Single(harness.Search.Searches);

            Button watchersButton = FindWatchersButton(page);
            Click(watchersButton);
            Settle(window);
            TabItem watchers = Assert.IsType<TabItem>(strip.SelectedItem);
            Assert.Equal(BooruWorkbenchView.WatchersTabName, AutomationProperties.GetAutomationId(watchers));
            Assert.False(view.TryShowQueryInNewTab("dog"));
            Assert.Same(watchers, strip.SelectedItem);
            TextBlock notice = FindVisual<TextBlock>(view.Footer, BooruWorkbenchView.TabLimitNoticeName);
            Assert.Equal(Texts.T("booru.tabs.limit", 2), notice.Text);

            Click(FindVisual<Button>(watchers, BooruWorkbenchView.CloseWatchersName));
            Settle(window);
            Assert.DoesNotContain(watchers, strip.Items);
            Assert.Same(Tab(strip, active), strip.SelectedItem);
            Click(watchersButton);
            Assert.Same(watchers, strip.SelectedItem);

            Assert.True(view.SearchTabs.Close(active));
            Assert.True(view.TryShowQueryInNewTab("dog"));
            Assert.Equal("dog", page.Model.Search.View.Input);
            Assert.NotSame(watchers, strip.SelectedItem);
            Assert.Null(page.Model.Search.View.ExecutedQuery);
            Assert.Equal("cat", view.SearchTabs.ViewOf(original)?.ExecutedQuery);
            Assert.Single(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ThePlusFollowsTheLastVisibleTabAndMiddleClickClosesOnlyItsTarget() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 540, Height = 560 };
        try
        {
            window.Show();
            window.Activate();
            Settle(window);
            BooruWorkbenchView view = page.View;
            TabControl tabs = view.Tabs;
            Button plus = FindVisual<Button>(tabs, BooruWorkbenchView.NewSearchTabName);
            Point initial = Center(plus);
            window.MouseDown(initial, MouseButton.Left);
            window.MouseUp(initial, MouseButton.Left);
            Settle(window);
            Assert.True(SearchControl<TextBox>(view, BooruWorkbenchView.InputName).IsFocused);
            int first = Assert.Single(view.SearchTabs.Ids);

            view.SearchTabsLimit = () => 33;
            for (int i = 1; i < 33; i++) Assert.True(view.TryShowQueryInNewTab("draft_" + i));
            view.ShowWatchers();
            Settle(window);
            int last = view.SearchTabs.Ids[^1];
            TabItem watchers = FindVisual<TabItem>(tabs, BooruWorkbenchView.WatchersTabName);
            TabItem lastItem = Tab(tabs, last);
            ScrollViewer scroll = FindVisual<ScrollViewer>(tabs, "BooruTabStrip");
            Assert.True(scroll.Extent.Width > scroll.Viewport.Width);
            TabItem plusItem = plus.GetVisualAncestors().OfType<TabItem>().First();
            foreach (string language in new[] { "en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
            {
                Texts.SetLanguage(language);
                Settle(window);
                Rect lastBox = Bounds(lastItem), plusBox = Bounds(plusItem), watchersBox = Bounds(watchers);
                Assert.InRange(watchersBox.Left - lastBox.Right, 3, 5);
                Assert.InRange(plusBox.Left - watchersBox.Right, 3, 5);
                Assert.Contains("icon-only", plus.Classes);
                Assert.Equal("plus", IconButtons.KeyOf(plus));
                Assert.IsAssignableFrom<Control>(plus.Content);
                Assert.Equal(Texts.T("booru.tabs.new"), AutomationProperties.GetName(plus));
                string? newTabShortcut = CommandCatalog.ShortcutTooltipDisplay(BooruWorkbenchView.NewSearchTabCommand, "booru");
                Assert.NotNull(newTabShortcut);
                Assert.Equal($"{Texts.T("booru.tabs.new")} · {newTabShortcut}", ToolTip.GetTip(plus));
            }
            Assert.True(scroll.Offset.X > 0);
            Assert.InRange(Center(plus).X, 0, window.ClientSize.Width);

            // One crossed gesture, then a complete middle click on the same search header.
            Point target = Center(lastItem);
            Point separate = Center(watchers);
            window.MouseDown(target, MouseButton.Middle);
            window.MouseUp(separate, MouseButton.Middle);
            Assert.Equal(33, view.SearchTabs.Ids.Count);
            window.MouseDown(target, MouseButton.Middle);
            window.MouseUp(target, MouseButton.Middle);
            Settle(window);
            Assert.DoesNotContain(last, view.SearchTabs.Ids);
            Assert.Equal(first, view.SearchTabs.Ids[0]);
            Assert.Equal(32, view.SearchTabs.Ids.Count);
            Assert.Same(watchers, tabs.SelectedItem);

            foreach (int id in view.SearchTabs.Ids.Skip(1)) Assert.True(view.SearchTabs.Close(id));
            view.CloseWatchers();
            Settle(window);
            TabItem firstItem = Tab(tabs, first);
            Button close = FindVisual<Button>(firstItem, BooruWorkbenchView.CloseSearchTabName);
            Point closePoint = Center(close);
            window.MouseDown(closePoint, MouseButton.Left);
            window.MouseUp(closePoint, MouseButton.Left);
            Settle(window);
            Assert.Empty(view.SearchTabs.Ids);
            Assert.True(SearchControl<TextBox>(view, BooruWorkbenchView.InputName).IsEffectivelyVisible);
            Assert.Equal(0, harness.ProviderRequests);

            Rect Bounds(Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);
            Point Center(Control c) => Bounds(c).Center;
        }
        finally { window.Close(); }
    });

    private static TabItem Tab(TabControl strip, int id) => Assert.Single(strip.Items.OfType<TabItem>(), tab => Equals(tab.Tag, id));

    private static T FindVisual<T>(Control root, string automationId) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == automationId);

    private static void OpenTabMenu(TabItem tab) =>
        tab.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps });

    private static void Settle(Window window)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [Fact]
    public void AFullTabStripDoesNotCancelTheRunningRequest()
    {
        BooruComponentDispatcher.Run(() =>
        {
            BooruUiHarness harness = new();
            TaskCompletionSource<BooruCallResult<BooruResultPage>> finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken token = default;
            harness.Search.OnSearch = (_, _, cancellation) => { token = cancellation; return finish.Task; };
            using BooruPage page = new(harness.Services);
            BooruWorkbenchView view = page.View;
            view.SearchTabsLimit = () => 2;
            Assert.True(view.TryShowQueryInNewTab("draft"));
            Assert.True(view.TryShowQueryInNewTab("cat"));
            int activeId = Assert.IsType<int>(view.SearchTabs.ActiveId);
            Task search = page.Model.Search.SubmitAsync();
            try
            {
                Assert.True(page.Model.Search.View.IsBusy);
                Assert.False(view.TryShowQueryInNewTab("dog"));
                Assert.False(token.IsCancellationRequested);
                Assert.Equal(activeId, view.SearchTabs.ActiveId);
                Assert.Equal("cat", page.Model.Search.View.ExecutedQuery);
                Assert.True(page.Model.Search.View.IsBusy);
            }
            finally
            {
                finish.SetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("cat", 1, true)));
                search.GetAwaiter().GetResult();
            }
            Assert.Equal(BooruSearchStatus.Empty, page.Model.Search.View.Status);
        });
    }

    [Fact]
    public void SavedShortcutsReplaceAndYieldInTheEffectiveMacBindings()
    {
        string alternate = BooruWorkbenchView.AlternateSubmitCommand;
        ShortcutBindingsSection profile = new ShortcutBindingsSection()
            .Set("media.tile-size.reset", [ShortcutGesture.Parse("Shift+Enter")]);
        EffectiveShortcutBindings yielded = EffectiveShortcutBindings.Build(profile, ShortcutPlatform.MacOS);
        Assert.Null(CommandCatalog.ShortcutTooltipDisplay(alternate, true, "booru", yielded));
        Assert.False(BooruWorkbenchView.MatchesSearchShortcut(Enter(KeyModifiers.Shift), alternate, yielded));
        Assert.True(yielded.Matches(Enter(KeyModifiers.Shift), "media.tile-size.reset", "booru"));

        EffectiveShortcutBindings rebound = EffectiveShortcutBindings.Build(
            profile.Set(alternate, [ShortcutGesture.Parse("Primary+Enter")]), ShortcutPlatform.MacOS);
        Assert.True(BooruWorkbenchView.MatchesSearchShortcut(Enter(KeyModifiers.Meta), alternate, rebound));
        Assert.Equal("⌘↩", CommandCatalog.ShortcutTooltipDisplay(alternate, true, "booru", rebound));
    }

    private static T SearchControl<T>(BooruWorkbenchView view, string automationId) where T : Control
        => FindVisual<T>(view.Header, automationId);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static KeyEventArgs Enter(KeyModifiers modifiers = KeyModifiers.None) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = modifiers };
}
