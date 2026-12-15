using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruSearchOverflowTests
{
    private static readonly char[] Ratings = ['g', 's', 'q', 'e'];

    [Fact]
    public void SearchMenuFitsTheWindowWithoutScrolling() => WithPage(1380, (window, page, _) =>
    {
        window.PlatformImpl!.Resize(new Size(1380, 860), WindowResizeReason.User);
        Settle(window);
        Button filter = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        MenuFlyout menu = Open(window, filter);
        var presenter = Assert.IsType<MenuFlyoutPresenter>(PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, filter));
        Rect bounds = new(presenter.TranslatePoint(default, window)!.Value, presenter.Bounds.Size);
        Assert.True(new Rect(window.ClientSize).Contains(bounds), $"Booru search menu {bounds}");
        var scroll = Assert.Single(presenter.GetVisualDescendants().OfType<ScrollViewer>());
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 1);
        menu.Hide();
    }, sixSources: true);

    [Theory]
    [InlineData(800)]
    [InlineData(950)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void FilterIsDirectlyAfterSearchAndOwnsDistinctSearchAndResultScopes(int width) => WithPage(width, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Button filter = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        Control row = Find<Control>(page, "BooruSearchToolbar");
        Assert.True(input.Bounds.Width >= (width < 1000 ? 160 : 320), $"Field width at {width} DIP: {input.Bounds.Width} DIP");
        Assert.InRange(InWindow(row).Right - InWindow(filter).Right, -1, 1);
        Assert.InRange(InWindow(submit).Left - InWindow(input).Right, WorkspaceMetrics.Space8 - 1, WorkspaceMetrics.Space8 + 1);
        Assert.InRange(InWindow(filter).Left - InWindow(submit).Right, WorkspaceMetrics.Space8 - 1, WorkspaceMetrics.Space8 + 1);
        Assert.InRange(Math.Abs(InWindow(filter).Center.Y - InWindow(submit).Center.Y), 0, 1);
        Assert.True(filter.Focusable && filter.IsTabStop);
        Assert.False(Find<Button>(page, BooruWorkbenchView.AlternateSubmitName).IsEffectivelyVisible);

        input.Text = "cat";
        PointerClick(submit, window);
        MenuFlyout menu = Open(window, filter);
        Assert.Contains("popup-open", filter.Classes);
        Assert.Equal(Texts.T("shortcuts.group.expanded"), AutomationProperties.GetItemStatus(filter));
        foreach (string heading in new[] { "booru.toolbar.draft", "booru.toolbar.displayed", "booru.toolbar.searchActions" })
            Entry(menu, heading);
        MenuItem pageDownload = Entry(menu, "booru.search.download-page");
        MenuItem all = Entry(menu, "booru.search.download-all");
        Assert.StartsWith(Texts.T("booru.toolbar.downloadPage"), Assert.IsType<string>(pageDownload.Header));
        Assert.StartsWith(Texts.T("booru.toolbar.downloadSearch"), Assert.IsType<string>(all.Header));
        Assert.True(pageDownload.Command!.CanExecute(null));
        Assert.True(all.Command!.CanExecute(null));
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "BooruResultToolsMenu");

        Assert.True(page.View.TryShowQueryInNewTab("dog"));
        Settle(window);
        Assert.False(menu.IsOpen);
        Assert.False(pageDownload.Command.CanExecute(null));
        Assert.False(all.Command.CanExecute(null));
        Assert.Single(harness.Search.Searches);
        Assert.Empty(harness.Queue.Loads);

        Rect InWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    });

    [Fact]
    public void At1280SearchAndFilterKeepTheirLabels() => WithPage(1280, (window, page, _) =>
    {
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Button filter = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        IconLabel submitLabel = Assert.IsAssignableFrom<IconLabel>(submit.Content);
        IconLabel filterLabel = Assert.Single(Assert.IsAssignableFrom<Panel>(filter.Content).Children.OfType<IconLabel>());

        Assert.True(submitLabel.ShowLabel);
        Assert.Equal(1d, submitLabel.Label.Opacity);
        Assert.True(submitLabel.Label.Bounds.Width > 0);
        Assert.DoesNotContain(submitLabel.Label.TextLayout.TextLines, line => line.HasCollapsed);

        Assert.True(filterLabel.ShowLabel);
        Assert.Equal(1d, filterLabel.Label.Opacity);
        Assert.True(filterLabel.Label.Bounds.Width > 0);
        Assert.DoesNotContain(filterLabel.Label.TextLayout.TextLines, line => line.HasCollapsed);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KonachanFilterRendersOnTheFirstClickAndReopens(bool overlayPopups) => WithPage(1280, (window, page, _) =>
    {
        ComboBox source = Find<ComboBox>(page, "BooruSourcePicker");
        ComboBoxItem konachan = Assert.Single(source.Items.OfType<ComboBoxItem>(), item => Equals(item.Content, "Konachan"));
        var port = Assert.IsType<FakeBooruSearchPort>(konachan.Tag);
        BooruPostView post = BooruPostView.From(new BooruPost(new("konachan", "101"), BooruFieldPresence.All,
            new Uri("https://konachan.com/post/show/101"), Rating: BooruRating.General));
        port.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, post)));
        source.SelectedItem = konachan;
        Assert.Equal("konachan", page.Model.Search.View.ProviderId);
        Find<TextBox>(page, BooruWorkbenchView.InputName).Text = "cat animal_ears";
        BooruComponentDispatcher.Wait(page.View.SubmitSearchAsync());
        Assert.Equal(BooruSearchStatus.Results, page.Model.Search.View.Status);
        Settle(window);

        Button filter = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        Control firstPresenter = OpenAndCheck();
        Assert.Same(firstPresenter, OpenAndCheck());

        Control OpenAndCheck()
        {
            MenuFlyout menu = Open(window, filter);
            Control presenter = PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, filter);
            PopupContentAssertions.ContainsText(presenter, Texts.T("booru.ui.loadFilter.all"));
            PopupContentAssertions.ContainsText(presenter, Texts.T("booru.ui.loadFilter.toLoad"));
            MenuItem all = Entry(menu, "BooruLoadFilter:All");
            Assert.Contains(all, presenter.GetVisualDescendants());
            menu.Hide();
            return presenter;
        }
    }, sixSources: true, overlayPopups: overlayPopups);

    [Theory]
    [InlineData("konachan", null, false)]
    [InlineData("danbooru", "old-instance", true)]
    public void RestoredDraftCanChooseItsOnlyReplacementSource(string source, string? instance, bool keyboard) =>
        WithPage(340, (window, page, harness) =>
        {
            ComboBox picker = Find<ComboBox>(page, "BooruSourcePicker");
            ComboBox mode = Find<ComboBox>(page, BooruWorkbenchView.ModeName);
            TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
            Assert.False(picker.IsEffectivelyVisible);

            BooruSearchTabTarget saved = new(source, instance, null, null,
                Draft: new(BooruTabDraftKind.Tags, Query: "saved_draft"), CustomTitle: "Old tab");
            page.View.RestoreSearchTabs(new(0, [saved]), 2, 0);
            ContextGestures.Settle(window);
            int tab = Assert.IsType<int>(page.View.SearchTabs.ActiveId);
            Assert.Equal(BooruSearchStatus.Unavailable, page.Model.Search.View.Status);
            Assert.Equal("saved_draft", input.Text);
            Assert.True(picker.IsEffectivelyVisible);
            Assert.Null(picker.SelectedItem);
            ComboBoxItem replacement = Assert.IsType<ComboBoxItem>(Assert.Single(picker.Items));
            Assert.Same(harness.Search, replacement.Tag);

            if (keyboard)
            {
                ContextGestures.KeyStroke(input, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
                Assert.False(mode.IsEffectivelyVisible);
                Assert.Same(picker, window.FocusManager?.GetFocusedElement());
                ContextGestures.KeyStroke(picker, Key.F4, PhysicalKey.F4);
                Assert.True(picker.IsDropDownOpen);
                PressAtFocus(Key.Down, PhysicalKey.ArrowDown);
                PressAtFocus(Key.Enter, PhysicalKey.Enter);
            }
            else
            {
                ContextGestures.Click(picker);
                Assert.True(picker.IsDropDownOpen);
                ContextGestures.Click(replacement);
            }

            Assert.False(picker.IsDropDownOpen);
            Assert.False(picker.IsEffectivelyVisible);
            Assert.Same(input, window.FocusManager?.GetFocusedElement());
            Assert.Equal(tab, Assert.Single(page.View.SearchTabs.Ids));
            Assert.Equal(tab, page.View.SearchTabs.ActiveId);
            Assert.Equal(BooruSearchStatus.Idle, page.Model.Search.View.Status);
            Assert.Equal("saved_draft", input.Text);
            BooruSearchTabTarget switched = Assert.IsType<BooruSearchTabTarget>(Assert.Single(page.View.SearchTabs.CaptureTargets().Tabs));
            Assert.Equal((harness.Search.ProviderId, harness.Search.InstanceId, "saved_draft", "Old tab"),
                (switched.Source, switched.Instance, switched.Draft?.Query, switched.CustomTitle));
            Assert.Equal(0, harness.ProviderRequests);

            void PressAtFocus(Key key, PhysicalKey physicalKey) => ContextGestures.KeyStroke(
                Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement()), key, physicalKey);
        });

    [Fact]
    public void RussianPostModeMovesIntoFilterWhileTheQueryRemainsEditable() => WithPage(1920, (window, page, harness) =>
    {
        Texts.SetLanguage("ru");
        Settle(window);
        ComboBox mode = Find<ComboBox>(page, BooruWorkbenchView.ModeName);
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button filter = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        Assert.True(mode.IsEffectivelyVisible && mode.Focus());
        mode.SelectedIndex = 1;
        Assert.Equal(BooruInputMode.Post, page.Model.Search.View.Mode);
        MenuFlyout wideMenu = Open(window, filter);
        Assert.DoesNotContain(wideMenu.Items.OfType<MenuItem>(), item =>
            Equals(item.Header, Texts.T("booru.ui.mode.tags")) || Equals(item.Header, Texts.T("booru.ui.mode.post")));
        input.Text = "101";
        BooruComponentDispatcher.Wait(page.View.SubmitSearchAsync());
        Assert.Equal("101", Assert.Single(harness.Search.PostReads));
        Assert.Empty(harness.Search.Searches);
        wideMenu.Hide();

        BooruReviewTestPlatform.Resize(window, 420);
        Assert.False(mode.IsEffectivelyVisible);
        Assert.InRange(input.Bounds.Width, 160, 512);
        Assert.Equal(Texts.T("booru.ui.input.placeholder.post"), input.PlaceholderText);
        MenuFlyout popup = Open(window, filter);
        MenuItem tags = Assert.Single(popup.Items.OfType<MenuItem>(), item => Equals(item.Header, Texts.T("booru.ui.mode.tags")));
        MenuItem post = Assert.Single(popup.Items.OfType<MenuItem>(), item => Equals(item.Header, Texts.T("booru.ui.mode.post")));
        Assert.True(post.IsChecked);
        PointerClick(tags, window);
        Assert.False(popup.IsOpen);
        Assert.Equal(BooruInputMode.Tags, page.Model.Search.View.Mode);
        Assert.Equal(Texts.T("booru.ui.input.placeholder.tags"), input.PlaceholderText);

        BooruReviewTestPlatform.Resize(window, 1920);
        Assert.True(mode.IsEffectivelyVisible);
        Assert.Equal(0, mode.SelectedIndex);
        input.Text = "cat";
        BooruComponentDispatcher.Wait(page.View.SubmitSearchAsync());
        Assert.Equal(("cat", 1), Assert.Single(harness.Search.Searches));
        Assert.Equal("101", Assert.Single(harness.Search.PostReads));
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void TheSourceAndCancelSlotStayReachableInANarrowHost(string language) => WithPage(1380, (window, page, harness) =>
    {
        Texts.SetLanguage(language);
        ComboBox picker = Find<ComboBox>(page, "BooruSourcePicker");
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Button cancel = Find<Button>(page, BooruWorkbenchView.CancelName);
        Button filter = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        BooruComponentDispatcher.Wait(page.ActivateAsync());
        Settle(window);
        Assert.True(input.IsFocused);
        ComboBoxItem[] sources = picker.Items.OfType<ComboBoxItem>().ToArray();
        Assert.Equal(6, sources.Length);
        ComboBoxItem longSource = Assert.Single(sources, item => item.Content is string { Length: > 40 });
        picker.SelectedItem = longSource;
        BooruReviewTestPlatform.Resize(window, 340);
        Assert.True(picker.IsEffectivelyVisible);
        Assert.True(picker.Bounds.Width > 64);
        Assert.InRange(input.Bounds.Width, 160, 512);
        TextBlock closedLabel = Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(), block => Equals(block.Text, longSource.Content));
        Assert.Equal(TextTrimming.CharacterEllipsis, closedLabel.TextTrimming);
        Assert.Contains((string)longSource.Content!, AutomationProperties.GetName(picker));

        Assert.True(picker.Focus());
        picker.IsDropDownOpen = true;
        Settle(window);
        TextBlock openLabel = Assert.Single(longSource.GetVisualDescendants().OfType<TextBlock>(), block => Equals(block.Text, longSource.Content));
        Assert.Equal(TextTrimming.None, openLabel.TextTrimming);
        ContextGestures.KeyStroke(picker, Key.Escape, PhysicalKey.Escape);
        Assert.False(picker.IsDropDownOpen);
        Assert.True(picker.IsFocused);
        Assert.Equal(0, harness.ProviderRequests);
        Assert.All(sources.Select(item => Assert.IsType<FakeBooruSearchPort>(item.Tag)), source => Assert.Equal(0, source.Requests));

        picker.SelectedItem = sources[0];
        harness.Search.OnSearch = (_, _, token) => new TaskCompletionSource<BooruCallResult<BooruResultPage>>().Task.WaitAsync(token);
        input.Text = "cat";
        Settle(window);
        Rect submitSlot = new(submit.TranslatePoint(default, page)!.Value, submit.Bounds.Size);
        Task pending = page.Model.Search.SubmitAsync();
        Settle(window);
        Assert.True(cancel.IsEffectivelyVisible && filter.IsEffectivelyVisible);
        Assert.False(submit.IsEffectivelyVisible);
        Assert.Equal(submitSlot, new Rect(cancel.TranslatePoint(default, page)!.Value, cancel.Bounds.Size));
        PointerClick(cancel, window);
        BooruComponentDispatcher.Wait(pending);
        Assert.True(submit.IsEffectivelyVisible);
    }, sixSources: true);

    [Theory]
    [InlineData(800)]
    [InlineData(1920)]
    public void LatePreviewKeepsTheCardAndResultToolbarStable(int width) => WithPage(width, (window, page, harness) =>
    {
        TaskCompletionSource<byte[]?> preview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Previews.OnPreviewAsync = (_, token) => preview.Task.WaitAsync(token);
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, BooruUiFixtures.Post("101"))));
        page.Model.Search.SetInput("cat");
        BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
        Settle(window);
        Border frame = Find<Border>(page, "BooruPreviewFrame:101");
        Control card = frame.GetVisualAncestors().OfType<Border>().First(item => item.Name == "BooruResult:101");
        Panel placeholder = Assert.IsType<Panel>(frame.Child);
        Assert.True(Assert.Single(placeholder.Children.OfType<TileLoadingSkeleton>()).IsLoading);
        Assert.Equal(Texts.T("booru.ui.post.previewLoading"), Assert.Single(placeholder.Children.OfType<TextBlock>()).Text);
        BooruComponentDispatcher.WaitUntil(() => harness.Previews.Requests == 1, "the pending preview request");
        Assert.True(card.Focus(NavigationMethod.Tab));
        Assert.Same(card, window.FocusManager?.GetFocusedElement());
        Control toolbar = page.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "BooruResultSlots");
        ToggleButton[] segments = [page.View.ViewToggle.First, page.View.ViewToggle.Second, page.View.ViewToggle.Third];
        Control[] labels = segments.Select(segment => Assert.IsAssignableFrom<Control>(segment.Content)).ToArray();
        Rect[] original = Snapshot();

        preview.SetResult(BooruUiFixtures.Png(1));
        BooruComponentDispatcher.WaitUntil(() => frame.Child is BooruPreviewPresentation presentation
            && presentation.GetVisualDescendants().OfType<Image>().Any(image => image.IsEffectivelyVisible && image.Source is Bitmap),
            "the decoded preview in the existing frame");
        Assert.Same(frame, Find<Border>(page, "BooruPreviewFrame:101"));
        Assert.Same(card, window.FocusManager?.GetFocusedElement());
        Settle(window);
        Assert.Equal(original, Snapshot());
        for (int i = 0; i < labels.Length; i++) Assert.Same(labels[i], segments[i].Content);

        Rect[] Snapshot() => [toolbar.Bounds, .. segments.Select(segment => segment.Bounds)];
    });

    [Fact]
    public void KeyboardCanOpenWatchersAddATabAndReachTheNarrowSearchOverflow() => WithPage(360, (window, page, _) =>
    {
        Button watchers = Find<Button>(page, BooruWorkbenchView.OpenWatchersName);
        Button addTab = Find<Button>(page, BooruWorkbenchView.NewSearchTabName);
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        Assert.InRange(input.Bounds.Width, 160, 512);

        TabTo(watchers);
        Press(PhysicalKey.Enter);
        Assert.Equal(BooruWorkbenchView.WatchersTabName,
            Assert.IsType<TabItem>(Find<TabControl>(page, BooruWorkbenchView.TabsName).SelectedItem).Name);

        TabTo(addTab);
        Press(PhysicalKey.Enter);
        Assert.Single(page.View.SearchTabs.Ids);
        Assert.Same(input, window.FocusManager?.GetFocusedElement());

        TabTo(overflow);
        Press(PhysicalKey.Enter);
        Assert.True(Assert.IsType<MenuFlyout>(overflow.Flyout).IsOpen);
        Press(PhysicalKey.Escape);
        Assert.False(Assert.IsType<MenuFlyout>(overflow.Flyout).IsOpen);
        Assert.Same(overflow, window.FocusManager?.GetFocusedElement());

        void TabTo(Control target)
        {
            Assert.True(target.Focusable && target.IsTabStop);
            for (int attempts = 0; attempts < 30 && !target.IsFocused; attempts++) Press(PhysicalKey.Tab);
            Assert.Same(target, window.FocusManager?.GetFocusedElement());
        }

        void Press(PhysicalKey key)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
            Settle(window);
        }
    });

    [Theory]
    [InlineData(640)]
    [InlineData(1920)]
    public void RatingSwitchesFollowAndEditOnlyTheDraft(int width) => WithPage(width, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        input.Text = "cat";
        Settle(window);
        PointerClick(submit, window);
        Assert.Equal("cat", page.Model.Search.View.ExecutedQuery);

        input.Text = "cat  rating:sensitive,explicit  -dog";
        Settle(window);
        Assert.Equal(Texts.T("booru.toolbar.filterActive"), AutomationProperties.GetName(overflow));
        Assert.Contains(Texts.T("booru.tabs.rating.s"), AutomationProperties.GetHelpText(overflow));
        MenuFlyout menu = Open(window, overflow);
        foreach (char code in Ratings)
        {
            ToggleButton button = Find<ToggleButton>(page, RatingId(code));
            Assert.False(button.IsEffectivelyVisible);
            bool selected = code is 's' or 'e';
            string label = Texts.T("booru.tabs.rating." + code);
            Assert.Equal(selected, button.IsChecked);
            Assert.Equal(label, AutomationProperties.GetName(button));
            Assert.Equal(label, ToolTip.GetTip(button));
            MenuItem item = FindMenuItem(menu, RatingId(code));
            Assert.True(item.IsEffectivelyVisible);
            Assert.Equal(MenuItemToggleType.CheckBox, item.ToggleType);
            Assert.Equal(selected, item.IsChecked);
            Assert.Equal(label, item.Header);
            Assert.Equal(label, ToolTip.GetTip(item));
        }

        Toggle('g', "cat  rating:g,s,e  -dog");
        Toggle('s', "cat  rating:g,e  -dog");
        Toggle('e', "cat  rating:g  -dog");
        Toggle('g', "cat  -dog");
        Assert.Equal(("cat", 1), Assert.Single(harness.Search.Searches));
        Assert.Equal("cat", page.Model.Search.View.ExecutedQuery);
        Assert.Empty(harness.Links.Opened);

        input.Text = "cat -dog";
        Settle(window);
        Toggle('q', "cat -dog rating:q");
        PointerClick(submit, window);
        Assert.Equal(("cat -dog rating:q", 1), harness.Search.Searches.Last());

        input.Text = "-rating:questionable cat";
        Settle(window);
        Assert.False(Find<ToggleButton>(page, RatingId('q')).IsChecked);
        Assert.True(Find<ToggleButton>(page, RatingId('g')).IsChecked);
        Toggle('q', "rating:g,s,q,e cat");
        Assert.Equal(2, harness.Search.Searches.Count);

        void Toggle(char code, string expected)
        {
            if (!menu.IsOpen) menu = Open(window, overflow);
            PointerClick(FindMenuItem(menu, RatingId(code)), window);
            Assert.False(menu.IsOpen);
            Assert.Equal(expected, input.Text);
        }
    });

    [Theory]
    [InlineData(640)]
    [InlineData(1920)]
    public void BrowserActionOpensTheSubmittedQueryAndCurrentPageOnClick(int width) =>
        WithPage(width, (window, page, harness) =>
        {
            harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, number, false, BooruUiFixtures.Post("101", tags: [], preview: false))));
            TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
            Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
            Button browser = Find<Button>(page, BooruWorkbenchView.OpenSearchName);
            Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
            Assert.False(browser.IsEffectivelyVisible);
            Assert.Equal("external-link", IconButtons.KeyOf(browser));
            Assert.False(browser.IsEffectivelyEnabled);
            input.Text = "café -chat rating:g,s";
            Settle(window);
            Assert.False(browser.IsEffectivelyEnabled);
            Assert.Empty(harness.Links.Opened);

            PointerClick(submit, window);
            BooruComponentDispatcher.Wait(page.Model.Search.GoToPageAsync(2));
            input.Text = "unsent rating:e";
            Settle(window);
            Assert.Empty(harness.Links.Opened);
            Assert.True(browser.IsEffectivelyEnabled);
            Assert.Equal("Open search in browser", ToolTip.GetTip(browser));
            MenuFlyout menu = Open(window, overflow);
            MenuItem item = FindMenuItem(menu, BooruWorkbenchView.OpenSearchName);
            Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled);
            Assert.Equal("Open search in browser", item.Header);
            Assert.Null(item.InputGesture);
            PointerClick(item, window);
            Assert.False(menu.IsOpen);

            Assert.Equal("https://danbooru.donmai.us/posts?tags=caf%C3%A9%20-chat%20rating%3Ag%2Cs&page=2",
                Assert.Single(harness.Links.Opened));
            Assert.Equal(new[] { ("café -chat rating:g,s", 1), ("café -chat rating:g,s", 2) }, harness.Search.Searches);
            Assert.Equal("unsent rating:e", input.Text);

            Assert.True(page.View.TryShowQueryInNewTab("another_draft"));
            Settle(window);
            Assert.False(browser.IsEffectivelyEnabled);
            Assert.Single(harness.Links.Opened);
            Assert.Equal(2, harness.ProviderRequests);
        });

    [Theory]
    [InlineData(640)]
    [InlineData(1920)]
    public void FilterEntriesRunTheirOwnActionsAndKeepTheConfiguredShortcuts(int width) => WithPage(width, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        MenuFlyout menu = Open(window, overflow);
        Assert.False(FindMenuItem(menu, BooruWorkbenchView.AlternateSubmitName).IsEffectivelyEnabled);
        Assert.False(FindMenuItem(menu, BooruWorkbenchView.OpenSearchName).IsEffectivelyEnabled);
        Assert.False(Entry(menu, "booru.search.watch").IsEffectivelyEnabled);
        Assert.All(Ratings, code => Assert.True(FindMenuItem(menu, RatingId(code)).IsEffectivelyEnabled));
        menu.Hide();
        Settle(window);
        Assert.Same(input, window.FocusManager?.GetFocusedElement());

        input.Text = "cat";
        Settle(window);
        PointerClick(Find<Button>(page, BooruWorkbenchView.SubmitName), window);
        int firstTab = Assert.Single(page.View.SearchTabs.Ids);
        input.Text = "dog";
        Settle(window);
        Activate(BooruWorkbenchView.AlternateSubmitName + "Overflow", new(Key.Enter, KeyModifiers.Shift));
        Assert.Equal(2, page.View.SearchTabs.Ids.Count);
        Assert.Equal("cat", page.View.SearchTabs.ViewOf(firstTab)?.ExecutedQuery);
        Assert.Equal("dog", page.Model.Search.View.ExecutedQuery);

        bool mac = OperatingSystem.IsMacOS();
        Activate("booru.search.watch", mac ? new(Key.W, KeyModifiers.Meta | KeyModifiers.Alt) : new(Key.F7, KeyModifiers.Control | KeyModifiers.Shift));
        Assert.Single(harness.Watchers.Calls, call => call == "create:dog");
        Activate("booru.search.download-all", mac ? new(Key.L, KeyModifiers.Meta | KeyModifiers.Alt) : new(Key.F8, KeyModifiers.Control | KeyModifiers.Shift));
        Assert.Equal(new[] { ("cat", 1), ("dog", 1), ("dog", 1) }, harness.Search.Searches);
        Assert.Single(harness.Queue.Loads);
        Assert.Equal("dog", Assert.Single(harness.Queue.LoadQueries));

        void Activate(string id, KeyGesture expected)
        {
            MenuFlyout popup = Open(window, overflow);
            MenuItem item = Entry(popup, id);
            Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled);
            Assert.Equal(expected, item.InputGesture);
            PointerClick(item, window);
            Assert.False(popup.IsOpen);
            Assert.Same(input, window.FocusManager?.GetFocusedElement());
        }
    });

    [Fact]
    public void ShiftReturnStillStartsANewTabWithTheButtonHidden() => WithPage(640, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Assert.True(input.Focus());
        Assert.False(Find<Button>(page, BooruWorkbenchView.AlternateSubmitName).IsEffectivelyVisible);
        input.Text = "cat";
        SendReturn(KeyModifiers.None);
        int firstTab = Assert.Single(page.View.SearchTabs.Ids);
        input.Text = "dog";
        SendReturn(KeyModifiers.Shift);
        Assert.Equal(2, page.View.SearchTabs.Ids.Count);
        Assert.Equal("cat", page.View.SearchTabs.ViewOf(firstTab)?.ExecutedQuery);
        Assert.Equal(new[] { ("cat", 1), ("dog", 1) }, harness.Search.Searches);
        Assert.Same(input, window.FocusManager?.GetFocusedElement());

        void SendReturn(KeyModifiers modifiers)
        {
            KeyEventArgs key = new() { Key = Key.Enter, KeyModifiers = modifiers, RoutedEvent = InputElement.KeyDownEvent };
            input.RaiseEvent(key);
            Settle(window);
            Assert.True(key.Handled);
        }
    });

    [Theory]
    [InlineData(640)]
    [InlineData(1920)]
    public void WatchShortcutRunsFromTheFocusedSearchField(int width) => WithPage(width, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        input.Text = "cat";
        Settle(window);
        Assert.True(input.Focus());

        PressSearchAction(window, PhysicalKey.F7);

        Assert.Single(harness.Watchers.Calls, call => call == "create:cat");
        Assert.Same(input, window.FocusManager?.GetFocusedElement());
    });

    [Theory]
    [InlineData(640)]
    [InlineData(1920)]
    public void BulkShortcutStartsAndStopsTheCollectionFromTheFocusedSearchField(int width) =>
        WithPage(width, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button bulk = Find<Button>(page, BooruWorkbenchView.DownloadAllName);
        input.Text = "cat";
        Settle(window);
        Assert.True(input.Focus());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);
        Assert.False(bulk.IsEffectivelyVisible);

        TaskCompletionSource<BooruCallResult<BooruResultPage>> provider = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Search.OnSearch = (_, _, token) => provider.Task.WaitAsync(token);
        try
        {
            PressSearchAction(window, PhysicalKey.F8);
            Assert.True(page.Model.Search.Bulk.IsRunning);
            Assert.True(bulk.IsEffectivelyVisible);
            Assert.Equal(Texts.T("booru.bulk.stop"), AutomationProperties.GetName(bulk));
            Control status = Find<Control>(page, BooruWorkbenchView.BulkStatusName);
            Assert.True(status.IsEffectivelyVisible && status.IsVisualAncestorOf(bulk));
            Assert.Equal(new[] { ("cat", 1), ("cat", 1) }, harness.Search.Searches);
            AssertShortcutTip(bulk, "booru.search.download-all");
            Assert.Same(input, window.FocusManager?.GetFocusedElement());

            PressSearchAction(window, PhysicalKey.F8);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !page.Model.Search.Bulk.IsRunning, "bulk download cancellation"));
            Assert.Equal(BooruBulkEnd.Canceled, page.Model.Search.Bulk.End);
            Assert.Empty(harness.Queue.Loads);
            Assert.Same(input, window.FocusManager?.GetFocusedElement());
        }
        finally { provider.TrySetCanceled(); }
    });

    [Fact]
    public void SearchActionShortcutsRespectImeCompositionOtherInputsAndOpenPopups() => WithPage(1280, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        input.Text = "cat";
        Settle(window);
        PointerClick(submit, window);
        Assert.Equal("cat", page.Model.Search.View.ExecutedQuery);
        Assert.True(input.Focus());
        Settle(window);

        var presenter = Assert.Single(input.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>());
        presenter.SetCurrentValue(Avalonia.Controls.Presenters.TextPresenter.PreeditTextProperty, "candidate");
        try
        {
            Assert.True(ItemActivation.IsComposing(input));
            PressSearchAction(window, PhysicalKey.F7);
            PressSearchAction(window, PhysicalKey.F8);
            Assert.Empty(harness.Watchers.Calls);
            Assert.False(page.Model.Search.Bulk.IsRunning);
        }
        finally
        {
            presenter.SetCurrentValue(Avalonia.Controls.Presenters.TextPresenter.PreeditTextProperty, null);
        }
        Assert.False(ItemActivation.IsComposing(input));

        TextBox pageNumber = Find<TextBox>(page, "BooruPageNumber");
        Assert.True(pageNumber.IsEffectivelyVisible && pageNumber.Focus());
        Settle(window);
        PressSearchAction(window, PhysicalKey.F7);
        PressSearchAction(window, PhysicalKey.F8);
        Assert.Empty(harness.Watchers.Calls);
        Assert.False(page.Model.Search.Bulk.IsRunning);

        MenuFlyout menu = Open(window, overflow);
        try
        {
            PressSearchAction(window, PhysicalKey.F7);
            PressSearchAction(window, PhysicalKey.F8);
            Assert.Empty(harness.Watchers.Calls);
            Assert.False(page.Model.Search.Bulk.IsRunning);
        }
        finally
        {
            menu.Hide();
            Settle(window);
        }

        Assert.True(input.Focus());
        Settle(window);
        PressSearchAction(window, PhysicalKey.F7);
        Assert.Single(harness.Watchers.Calls, call => call == "create:cat");
        Assert.Same(input, window.FocusManager?.GetFocusedElement());
    });

    [Theory]
    [InlineData(ShortcutPlatform.Linux, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.Windows, KeyModifiers.Control)]
    [InlineData(ShortcutPlatform.MacOS, KeyModifiers.Meta)]
    public void SearchActionBindingsResolveWithoutConflicts(ShortcutPlatform platform, KeyModifiers primary)
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
        Assert.Empty(bindings.Issues);
        AssertAction("booru.search.watch", Key.F7, Key.W);
        AssertAction("booru.search.download-all", Key.F8, Key.L);

        ShortcutBindingsSection saved = new ShortcutBindingsSection().Set("input.focus-url", [ShortcutGesture.Parse("Primary+Shift+F7")]);
        EffectiveShortcutBindings upgraded = EffectiveShortcutBindings.Build(saved, platform);
        var press = new KeyEventArgs { Key = Key.F7, KeyModifiers = primary | KeyModifiers.Shift };
        Assert.True(upgraded.Matches(press, "input.focus-url", "shell"));
        Assert.False(upgraded.Matches(press, "booru.search.watch", "booru"));
        Assert.False(Assert.Single(upgraded.Issues).BlocksSave);

        void AssertAction(string id, Key key, Key macLetter)
        {
            KeyModifiers modifiers = primary | KeyModifiers.Shift;
            Assert.True(bindings.Matches(new KeyEventArgs { Key = key, KeyModifiers = modifiers }, id, "booru"));
            bool mac = platform == ShortcutPlatform.MacOS;
            // Shortcut defaults revision 30: “Watch and Download/Stop get ⌥⌘W / ⌥⌘L first”; F7/F8 stay extras.
            if (mac)
                Assert.True(bindings.Matches(new KeyEventArgs { Key = macLetter, KeyModifiers = primary | KeyModifiers.Alt }, id, "booru"));
            string display = mac ? $"⌥⌘{macLetter} / ⇧⌘{key} (Fn)" : $"{Texts.T("key.ctrl")}+{Texts.T("key.shift")}+{key}";
            Assert.Equal(display, CommandCatalog.ShortcutTooltipDisplay(id, mac, "booru", bindings));
        }
    }

    private static void AssertShortcutTip(Button button, string command)
    {
        string shortcut = Assert.IsType<string>(CommandCatalog.ShortcutTooltipDisplay(command, "booru"));
        Assert.Contains(shortcut, Assert.IsType<string>(ToolTip.GetTip(button)));
    }

    private static void PressSearchAction(Window window, PhysicalKey key)
    {
        RawInputModifiers primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.KeyPressQwerty(key, primary | RawInputModifiers.Shift);
        window.KeyReleaseQwerty(key, primary | RawInputModifiers.Shift);
        Settle(window);
    }

    private static void WithPage(int width, Action<Window, BooruPage, BooruUiHarness> test,
        bool sixSources = false, bool overlayPopups = true) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(overlayPopups);
        Texts.SetLanguage("en");
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, BooruUiFixtures.Post("101", tags: [], preview: false))));
        using BooruPage page = sixSources ? new(harness.Services, SixSources(harness)) : new(harness.Services);
        Window window = new() { Content = page, Width = width, Height = 640 };
        try
        {
            window.Show();
            window.Activate();
            Settle(window);
            test(window, page, harness);
        }
        finally { window.Close(); }
    });

    private static BooruWorkbenchServices[] SixSources(BooruUiHarness harness) =>
    [
        harness.Services,
        Source("e621", "e621"),
        Source("e926", "e926"),
        Source("konachan", "Konachan"),
        Source("yandere", "yande.re"),
        Source("safebooruorg", "Safebooru.org · A deliberately long source instance name")
    ];

    private static BooruWorkbenchServices Source(string id, string name)
    {
        BooruUiHarness ports = new();
        return new(new FakeBooruSearchPort { ProviderId = id, ProviderName = name }, ports.Queue, ports.Watchers, ports.Previews, ports.Clock)
        {
            Source = new(id, name, new("https://booru.test/"), SourceCapabilities.PostSearch, [], [], new("1", []))
            {
                BooruProfile = new([], new(4, ["s"]), [], [], 750, 75)
            }
        };
    }

    private static MenuFlyout Open(Window window, Button overflow)
    {
        MenuFlyout menu = Assert.IsType<MenuFlyout>(overflow.Flyout);
        PointerClick(overflow, window);
        Assert.True(menu.IsOpen);
        return menu;
    }

    private static string RatingId(char code) => BooruWorkbenchView.RatingSwitchPrefix + code;

    private static MenuItem FindMenuItem(MenuFlyout menu, string buttonId) => Entry(menu, buttonId + "Overflow");

    private static MenuItem Entry(MenuFlyout menu, string id) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == id);

    private static void PointerClick(Control control, Window window)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(control));
        if (control is MenuItem item)
        {
            ContextGestures.ClickMenuItem(item, root, moveFirst: true);
            Settle(window);
            return;
        }
        root.UpdateLayout();
        Point center = control.TranslatePoint(new Rect(control.Bounds.Size).Center, root)!.Value;
        root.MouseMove(center);
        root.MouseDown(center, MouseButton.Left);
        root.MouseUp(center, MouseButton.Left);
        Settle(window);
    }

    private static T Find<T>(Control root, string id) where T : Control => root.GetVisualDescendants().OfType<T>()
        .Single(control => AutomationProperties.GetAutomationId(control) == id);

    private static void Settle(Window window)
    {
        BooruComponentDispatcher.DrainJobs();
        window.UpdateLayout();
    }
}
