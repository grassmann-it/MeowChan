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
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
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
    private static readonly string[] OptionalIds =
        [BooruWorkbenchView.AlternateSubmitName, BooruWorkbenchView.CreateWatcherName, BooruWorkbenchView.DownloadAllName];
    private static readonly char[] Ratings = ['g', 's', 'q', 'e'];

    [Fact]
    public void SearchActionsStayOnOneLineAndOverflowFromTheRight() => WithPage(1920, (window, page, _) =>
    {
        Control row = Find<Control>(page, "BooruSearchToolbar");
        ComboBox picker = Find<ComboBox>(page, "BooruSourcePicker");
        ComboBox mode = Find<ComboBox>(page, BooruWorkbenchView.ModeName);
        Assert.False(picker.IsEffectivelyVisible);
        Assert.Equal(InWindow(row).Left, InWindow(mode).Left, 0);
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        Button[] actions = OptionalIds.Select(id => Find<Button>(page, id)).ToArray();
        Dictionary<Button, double> fullWidths = actions.Append(submit).ToDictionary(button => button, button => button.Bounds.Width);

        Verify(1920, 3);
        Verify(760, 0);
        Verify(820, 1);
        Verify(1920, 3);

        void Verify(int width, int inlineCount)
        {
            BooruReviewTestPlatform.Resize(window, width);
            Rect toolbar = InWindow(row);
            Assert.InRange(input.Bounds.Width, 160, 512);
            string?[] visibleIds = actions.Where(button => button.IsEffectivelyVisible).Select(AutomationProperties.GetAutomationId).ToArray();
            Assert.True(OptionalIds.Take(inlineCount).SequenceEqual(visibleIds),
                $"{width} DIP: expected {inlineCount} inline text actions, found [{string.Join(", ", visibleIds)}]. "
                + $"Toolbar {toolbar}, mode {mode.Bounds}, input {input.Bounds}, search {submit.Bounds}, overflow {overflow.Bounds}.");
            Assert.Equal(inlineCount < actions.Length, overflow.IsEffectivelyVisible);

            Rect prior = InWindow(input);
            foreach (Button button in new[] { submit }.Concat(actions).Append(overflow).Where(button => button.IsEffectivelyVisible))
            {
                Rect bounds = InWindow(button);
                Assert.True(toolbar.Contains(bounds), $"{width} DIP: {AutomationProperties.GetAutomationId(button)} {bounds} outside {toolbar}");
                Assert.True(bounds.Width > 0 && prior.Right <= bounds.Left);
                Assert.InRange(Math.Abs(bounds.Center.Y - prior.Center.Y), 0, 1);
                Assert.True(button.Focusable && button.IsTabStop);
                if (fullWidths.TryGetValue(button, out double fullWidth)) Assert.Equal(fullWidth, bounds.Width, 0);
                prior = bounds;
            }

            if (!overflow.IsEffectivelyVisible) return;
            Button lastInline = inlineCount == 0 ? submit : actions[inlineCount - 1];
            Assert.Equal(8, InWindow(overflow).Left - InWindow(lastInline).Right, 0);
            Assert.Equal(Texts.T("booru.search.options"), ToolTip.GetTip(overflow)); // not a second "More": that is the page's BooruMore
            MenuFlyout menu = Open(window, overflow);
            Assert.Contains("popup-open", overflow.Classes);
            Assert.Equal(Texts.T("shortcuts.group.expanded"), AutomationProperties.GetItemStatus(overflow));
            MenuItem[] entries = menu.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyVisible).ToArray();
            // Paket I1: "Im schmalen Fenster in den ⋯-Überlauf" and "In der Suchleiste bzw. im ⋯-Menü".
            Assert.Equal(OptionalIds.Skip(inlineCount).Append(BooruWorkbenchView.OpenSearchName)
                    .Concat(Ratings.Select(RatingId)).Select(id => id + "Overflow"),
                entries.Select(AutomationProperties.GetAutomationId));
            Assert.Equal(new[] { "search", "plus", "download" }.Skip(inlineCount).Append("external-link"),
                entries.Where(item => item.ToggleType == MenuItemToggleType.None)
                    .Select(item => MenuIcons.KeyOf(Assert.IsType<Border>(item.Icon))));
            PointerClick(overflow, window);
            Assert.False(menu.IsOpen);
            Assert.DoesNotContain("popup-open", overflow.Classes);
            Assert.Equal(Texts.T("shortcuts.group.collapsed"), AutomationProperties.GetItemStatus(overflow));
            Assert.Same(input, window.FocusManager?.GetFocusedElement());
        }

        Rect InWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    });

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
                Assert.Same(mode, window.FocusManager?.GetFocusedElement());
                ContextGestures.KeyStroke(mode, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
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
    public void RussianPostModeShrinksBeforeTheSearchRowWraps() => WithPage(760, (window, page, harness) =>
    {
        Texts.SetLanguage("ru");
        ContextGestures.Settle(window);
        ComboBox mode = Find<ComboBox>(page, BooruWorkbenchView.ModeName);
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        Control row = Find<Control>(page, "BooruSearchToolbar");
        ContextGestures.Click(mode);
        Assert.True(mode.IsDropDownOpen);
        ContextGestures.Click(Assert.Single(mode.Items.OfType<ComboBoxItem>(), item => Equals(item.Tag, BooruInputMode.Post)));
        Assert.Equal(BooruInputMode.Post, page.Model.Search.View.Mode);
        Assert.True(mode.Focus(NavigationMethod.Tab));
        double naturalModeWidth = mode.Bounds.Width;
        Assert.True(naturalModeWidth > mode.MinWidth + 4);

        BooruReviewTestPlatform.Resize(window, 640);
        Assert.True(overflow.IsEffectivelyVisible);
        Assert.InRange(Math.Abs(InRow(mode).Center.Y - InRow(input).Center.Y), 0, 1);
        const double minimumInput = 160;
        double gap = InRow(input).Left - InRow(mode).Right;
        // Put the available mode width strictly between its minimum and natural widths.
        double constrainedModeWidth = Math.Floor((mode.MinWidth + naturalModeWidth) / 2);
        double toolbarWidth = constrainedModeWidth + minimumInput + submit.Bounds.Width + overflow.Bounds.Width + 3 * gap;
        BooruReviewTestPlatform.Resize(window, window.ClientSize.Width - row.Bounds.Width + toolbarWidth);
        Assert.InRange(mode.Bounds.Width, mode.MinWidth, naturalModeWidth - 1);
        Assert.InRange(input.Bounds.Width, minimumInput - 0.5, 512);
        Assert.Same(mode, window.FocusManager?.GetFocusedElement());
        Rect[] bounds = new Control[] { mode, input, submit, overflow }.Select(InRow).ToArray();
        Assert.All(bounds, rect => Assert.True(new Rect(row.Bounds.Size).Inflate(0.5).Contains(rect)));
        for (int i = 1; i < bounds.Length; i++)
        {
            Assert.InRange(bounds[i].Left - bounds[i - 1].Right, gap - 1, gap + 1);
            Assert.InRange(Math.Abs(bounds[i].Center.Y - bounds[0].Center.Y), 0, 1);
        }

        BooruReviewTestPlatform.Resize(window, 760);
        Assert.Equal(naturalModeWidth, mode.Bounds.Width, 0);
        Assert.Same(mode, window.FocusManager?.GetFocusedElement());
        Assert.Equal(0, harness.ProviderRequests);

        Rect InRow(Control control) => new(control.TranslatePoint(default, row)!.Value, control.Bounds.Size);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void SixSourcesShareTheSearchRowAndKeepTheirTabOrderWhenItWraps(string language) => WithPage(1380, (window, page, harness) =>
    {
        Texts.SetLanguage(language);
        Control row = Find<Control>(page, "BooruSearchToolbar");
        ComboBox picker = Find<ComboBox>(page, "BooruSourcePicker");
        ComboBox mode = Find<ComboBox>(page, BooruWorkbenchView.ModeName);
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
        Button cancel = Find<Button>(page, BooruWorkbenchView.CancelName);
        Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        BooruComponentDispatcher.Wait(page.ActivateAsync());
        Settle(window);
        Assert.True(input.IsFocused);
        Assert.Same(picker, Assert.IsAssignableFrom<Panel>(row).Children[0]);
        ComboBoxItem[] sources = picker.Items.OfType<ComboBoxItem>().ToArray();
        Assert.Equal(6, sources.Length);
        picker.SelectedItem = Assert.Single(sources, item => Equals(item.Content, "e926"));
        input.Text = "cat";
        Settle(window);
        Assert.Equal("e926", page.Model.Search.View.ProviderId);
        Assert.InRange(input.Bounds.Width, 320, 512);
        Assert.False(overflow.IsEffectivelyVisible);
        Button[] optional = OptionalIds.Append(BooruWorkbenchView.OpenSearchName).Select(id => Find<Button>(page, id)).ToArray();
        ToggleButton rating = Find<ToggleButton>(page, RatingId('s'));
        CheckRow(picker, mode, input, submit, optional[0], optional[1], optional[2], optional[3], rating);
        CheckTabOrder([picker, mode, input, submit, .. optional, rating]);
        double wideInput = input.Bounds.Width;

        Assert.True(optional[0].Focus());
        BooruReviewTestPlatform.Resize(window, 640);
        Settle(window);
        Assert.True(overflow.IsFocused);
        MenuFlyout menu = Open(window, overflow);
        Assert.Equal(OptionalIds.Append(BooruWorkbenchView.OpenSearchName).Append(RatingId('s')).Select(id => id + "Overflow"),
            menu.Items.OfType<MenuItem>().Where(item => item.IsEffectivelyVisible).Select(AutomationProperties.GetAutomationId));
        menu.Hide();
        Settle(window);

        BooruReviewTestPlatform.Resize(window, 340);
        Assert.True(InRow(mode).Bottom < InRow(input).Top);
        CheckRow(picker, mode);
        bool fitsBesideInput = 160 + InRow(submit).Width + InRow(overflow).Width + 16 <= row.Bounds.Width;
        Assert.True(language != "en" || fitsBesideInput,
            $"English at 340 DIP: Search {InRow(submit)}, overflow {InRow(overflow)}, toolbar {row.Bounds}.");
        if (fitsBesideInput) CheckRow(input, submit, overflow);
        else
        {
            Assert.True(InRow(input).Bottom < InRow(submit).Top);
            CheckRow(submit, overflow);
        }
        Assert.InRange(input.Bounds.Width, 160, 512);
        CheckTabOrder(picker, mode, input, submit, overflow);

        ComboBoxItem longSource = Assert.Single(sources, item => item.Content is string { Length: > 40 });
        picker.SelectedItem = longSource;
        Settle(window);
        TextBlock closedLabel = Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(), block => Equals(block.Text, longSource.Content));
        Assert.Equal(TextTrimming.CharacterEllipsis, closedLabel.TextTrimming);
        Assert.InRange(picker.Bounds.Width, 80, 168);
        foreach (ComboBox combo in new[] { picker, mode })
        {
            Assert.True(combo.Focus());
            combo.IsDropDownOpen = true;
            Settle(window);
            if (combo == picker)
            {
                TextBlock openLabel = Assert.Single(longSource.GetVisualDescendants().OfType<TextBlock>(), block => Equals(block.Text, longSource.Content));
                Assert.Equal(TextTrimming.None, openLabel.TextTrimming);
                Assert.True(longSource.Bounds.Width > picker.Bounds.Width);
            }
            Press(PhysicalKey.Escape);
            Assert.False(combo.IsDropDownOpen);
            Assert.True(combo.IsFocused);
        }
        Assert.Equal(0, harness.ProviderRequests);
        Assert.All(sources.Select(item => Assert.IsType<FakeBooruSearchPort>(item.Tag)), source => Assert.Equal(0, source.Requests));

        picker.SelectedItem = sources[0];
        harness.Search.OnSearch = (_, _, token) => new TaskCompletionSource<BooruCallResult<BooruResultPage>>().Task.WaitAsync(token);
        input.Text = "cat";
        Task pending = page.Model.Search.SubmitAsync();
        Settle(window);
        Assert.True(cancel.IsEffectivelyVisible);
        Assert.True(InRow(input).Bottom < InRow(submit).Top);
        CheckRow(submit, cancel, overflow);
        CheckTabOrder(picker, mode, input, submit, cancel, overflow);
        page.Model.Search.Cancel();
        BooruComponentDispatcher.Wait(pending);
        picker.SelectedItem = Assert.Single(sources, item => Equals(item.Content, "e926"));
        Settle(window);
        Assert.True(overflow.Focus(NavigationMethod.Tab));
        BooruReviewTestPlatform.Resize(window, 1380);
        Settle(window);
        Assert.True(input.IsFocused);
        Assert.False(overflow.IsEffectivelyVisible);
        Assert.Equal(wideInput, input.Bounds.Width, 0);
        CheckRow(picker, mode, input, submit, optional[0], optional[1], optional[2], optional[3], rating);

        void CheckTabOrder(params Control[] controls)
        {
            Control[] enabled = controls.Where(control => control.IsEffectivelyEnabled).ToArray();
            Assert.True(enabled[0].Focus(NavigationMethod.Tab));
            foreach (Control next in enabled.Skip(1))
            {
                Press(PhysicalKey.Tab);
                Assert.Same(next, window.FocusManager!.GetFocusedElement());
            }
            foreach (Control previous in enabled.Reverse().Skip(1))
            {
                Press(PhysicalKey.Tab, RawInputModifiers.Shift);
                Assert.Same(previous, window.FocusManager!.GetFocusedElement());
            }
        }

        void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPressQwerty(key, modifiers);
            window.KeyReleaseQwerty(key, modifiers);
            Settle(window);
        }

        Rect InRow(Control control) => new(control.TranslatePoint(default, row)!.Value, control.Bounds.Size);

        void CheckRow(params Control[] controls)
        {
            Rect? previous = null;
            foreach (Control control in controls)
            {
                Rect bounds = InRow(control);
                Assert.True(control.IsEffectivelyVisible && bounds.Width > 0 && new Rect(row.Bounds.Size).Inflate(0.5).Contains(bounds),
                    $"{control.Name} {bounds} outside {row.Bounds}");
                if (previous is { } left)
                {
                    Assert.InRange(bounds.Left - left.Right, 7, 9);
                    Assert.InRange(Math.Abs(bounds.Center.Y - left.Center.Y), 0, 1);
                }
                previous = bounds;
            }
        }
    }, sixSources: true);

    [Fact]
    public void LatePreviewUpdatesItsExistingCardAndKeepsKeyboardFocus() => WithPage(1100, (window, page, harness) =>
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
        Assert.IsType<TextBlock>(frame.Child);
        BooruComponentDispatcher.WaitUntil(() => harness.Previews.Requests == 1, "the pending preview request");
        Assert.True(card.Focus(NavigationMethod.Tab));
        Assert.Same(card, window.FocusManager?.GetFocusedElement());

        preview.SetResult(BooruUiFixtures.Png(1));
        BooruComponentDispatcher.WaitUntil(() => frame.Child is BooruPreviewPresentation presentation
            && presentation.GetVisualDescendants().OfType<Image>().Any(image => image.IsEffectivelyVisible && image.Source is Bitmap),
            "the decoded preview in the existing frame");
        Assert.Same(frame, Find<Border>(page, "BooruPreviewFrame:101"));
        Assert.Same(card, window.FocusManager?.GetFocusedElement());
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
    [InlineData(640, true)]
    [InlineData(1920, false)]
    public void RatingSwitchesFollowAndEditOnlyTheDraft(int width, bool inMenu) => WithPage(width, (window, page, harness) =>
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
        MenuFlyout? menu = inMenu ? Open(window, overflow) : null;
        foreach (char code in Ratings)
        {
            ToggleButton button = Find<ToggleButton>(page, RatingId(code));
            Assert.Equal(!inMenu, button.IsEffectivelyVisible);
            bool selected = code is 's' or 'e';
            string label = Texts.T("booru.tabs.rating." + code);
            Assert.Equal(selected, button.IsChecked);
            Assert.Equal(label, AutomationProperties.GetName(button));
            Assert.Equal(label, ToolTip.GetTip(button));
            if (menu is null) continue;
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
            if (inMenu)
            {
                menu = menu?.IsOpen == true ? menu : Open(window, overflow);
                PointerClick(FindMenuItem(menu, RatingId(code)), window);
                Assert.False(menu.IsOpen);
            }
            else PointerClick(Find<ToggleButton>(page, RatingId(code)), window);
            Assert.Equal(expected, input.Text);
        }
    });

    [Theory]
    [InlineData(640, true)]
    [InlineData(1920, false)]
    public void BrowserActionOpensTheSubmittedQueryAndCurrentPageOnClick(int width, bool inMenu) =>
        WithPage(width, (window, page, harness) =>
        {
            harness.Search.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, number, false, BooruUiFixtures.Post("101", tags: [], preview: false))));
            TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
            Button submit = Find<Button>(page, BooruWorkbenchView.SubmitName);
            Button browser = Find<Button>(page, BooruWorkbenchView.OpenSearchName);
            Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
            Assert.Equal(!inMenu, browser.IsEffectivelyVisible);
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
            if (inMenu)
            {
                MenuFlyout menu = Open(window, overflow);
                MenuItem item = FindMenuItem(menu, BooruWorkbenchView.OpenSearchName);
                Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled);
                Assert.Equal("Open search in browser", item.Header);
                Assert.Null(item.InputGesture);
                PointerClick(item, window);
                Assert.False(menu.IsOpen);
            }
            else PointerClick(browser, window);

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
    [InlineData(false)]
    [InlineData(true)]
    public void MenuEntriesRunTheButtonActions(bool inMenu) => WithPage(inMenu ? 640 : 1920, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button overflow = Find<Button>(page, BooruWorkbenchView.SearchOverflowName);
        if (inMenu)
        {
            MenuFlyout menu = Open(window, overflow);
            Assert.All(OptionalIds.Append(BooruWorkbenchView.OpenSearchName), id =>
                Assert.False(FindMenuItem(menu, id).IsEffectivelyEnabled));
            // Paket I1: "Umschalten ändert NUR den Suchtext". "Suchtext bleibt Entwurf bis Absenden".
            Assert.All(Ratings, code => Assert.True(FindMenuItem(menu, RatingId(code)).IsEffectivelyEnabled));
            menu.Hide();
            Settle(window);
            Assert.Same(input, window.FocusManager?.GetFocusedElement());
        }

        input.Text = "cat";
        Settle(window);
        Click(Find<Button>(page, BooruWorkbenchView.SubmitName));
        int firstTab = Assert.Single(page.View.SearchTabs.Ids);
        input.Text = "dog";
        Settle(window);
        Activate(BooruWorkbenchView.AlternateSubmitName);
        Assert.Equal(2, page.View.SearchTabs.Ids.Count);
        Assert.Equal("cat", page.View.SearchTabs.ViewOf(firstTab)?.ExecutedQuery);
        Assert.Equal("dog", page.Model.Search.View.ExecutedQuery);
        Assert.Equal(new[] { ("cat", 1), ("dog", 1) }, harness.Search.Searches);

        Activate(BooruWorkbenchView.CreateWatcherName);
        Assert.Single(harness.Watchers.Calls, call => call == "create:dog");
        Activate(BooruWorkbenchView.DownloadAllName);
        Assert.Equal(new[] { ("cat", 1), ("dog", 1), ("dog", 1) }, harness.Search.Searches);
        Assert.Single(harness.Queue.Loads);
        Assert.Equal("dog", Assert.Single(harness.Queue.LoadQueries));

        void Activate(string id)
        {
            Button button = Find<Button>(page, id);
            Assert.Equal(!inMenu, button.IsEffectivelyVisible);
            if (!inMenu)
            {
                Click(button);
                return;
            }

            MenuFlyout menu = Open(window, overflow);
            MenuItem item = Assert.Single(menu.Items.OfType<MenuItem>(), entry => AutomationProperties.GetAutomationId(entry) == id + "Overflow");
            Assert.True(item.IsEffectivelyVisible && item.IsEffectivelyEnabled);
            Assert.Equal(button.Content, item.Header);
            // Blocker 3 requires the Watch and Download/Stop shortcuts in the overflow entries.
            // On a Mac, F7/F8 need Fn and may only be extras (MacShortcutDefaultsTests.NoMacCommandDependsOnFnAsItsOnlyWay): ⌥⌘W / ⌥⌘L come first.
            bool mac = OperatingSystem.IsMacOS();
            KeyModifiers primary = mac ? KeyModifiers.Meta : KeyModifiers.Control;
            KeyGesture expected = id switch
            {
                BooruWorkbenchView.CreateWatcherName => mac ? new(Key.W, primary | KeyModifiers.Alt) : new(Key.F7, primary | KeyModifiers.Shift),
                _ when id == BooruWorkbenchView.DownloadAllName => mac ? new(Key.L, primary | KeyModifiers.Alt) : new(Key.F8, primary | KeyModifiers.Shift),
                _ => new(Key.Enter, KeyModifiers.Shift)
            };
            Assert.Equal(expected, item.InputGesture);
            PointerClick(item, window);
            Assert.False(menu.IsOpen);
            Assert.Same(input, window.FocusManager?.GetFocusedElement());
        }

        void Click(Button button)
        {
            Assert.True(button.IsEffectivelyEnabled && button.IsEffectivelyVisible);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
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
    [InlineData(640, false)]
    [InlineData(1920, true)]
    public void WatchShortcutRunsFromTheFocusedSearchField(int width, bool inline) => WithPage(width, (window, page, harness) =>
    {
        TextBox input = Find<TextBox>(page, BooruWorkbenchView.InputName);
        Button watch = Find<Button>(page, BooruWorkbenchView.CreateWatcherName);
        input.Text = "cat";
        Settle(window);
        Assert.True(input.Focus());
        Assert.Equal(inline, watch.IsEffectivelyVisible);
        Assert.True(watch.IsEffectivelyEnabled);
        Assert.True(watch.Focusable && watch.IsTabStop);

        PressSearchAction(window, PhysicalKey.F7);

        Assert.Single(harness.Watchers.Calls, call => call == "create:cat");
        AssertShortcutTip(watch, "booru.search.watch");
        Assert.Same(input, window.FocusManager?.GetFocusedElement());
    });

    [Theory]
    [InlineData(640, false)]
    [InlineData(1920, true)]
    public void BulkShortcutStartsAndStopsTheCollectionFromTheFocusedSearchField(int width, bool inline) =>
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
        Assert.Equal(inline, bulk.IsEffectivelyVisible);
        Assert.True(bulk.IsEffectivelyEnabled);
        Assert.True(bulk.Focusable && bulk.IsTabStop);

        TaskCompletionSource<BooruCallResult<BooruResultPage>> provider = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Search.OnSearch = (_, _, token) => provider.Task.WaitAsync(token);
        try
        {
            PressSearchAction(window, PhysicalKey.F8);
            Assert.True(page.Model.Search.Bulk.IsRunning);
            Assert.True(bulk.IsEffectivelyVisible);
            Assert.Equal(Texts.T("booru.bulk.stop"), AutomationProperties.GetName(bulk));
            Control toolbar = Find<Control>(page, "BooruSearchToolbar");
            Assert.True(new Rect(toolbar.Bounds.Size).Contains(new Rect(bulk.TranslatePoint(default, toolbar)!.Value, bulk.Bounds.Size)));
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

    private static void WithPage(int width, Action<Window, BooruPage, BooruUiHarness> test, bool sixSources = false) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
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

    private static MenuItem FindMenuItem(MenuFlyout menu, string buttonId) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == buttonId + "Overflow");

    private static void PointerClick(Control control, Window window)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(control));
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
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
