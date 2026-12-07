using Avalonia;
using Avalonia.Automation;
using Avalonia.LogicalTree;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruPaginationTests
{
    [Theory]
    [InlineData(640, 640)]
    [InlineData(960, 900)]
    [InlineData(1920, 1920)]
    public void ResultsScrollIndependentlyAndThePagerOperatesOnTheExecutedSearch(int width, int height)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        // Exercise full result rows without scheduling image decodes and card rebuilds for each preview.
        harness.Search.OnSearch = (query, number, _) =>
        {
            BooruPostView[] posts = Enumerable.Range(1, number == 9 ? 1 : 20)
                .Select(index => BooruUiFixtures.Post((100 * number + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    tags: [], preview: false)).ToArray();
            return Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, number == 9, posts)));
        };
        using BooruPage page = new(harness.Services);
        page.Model.Search.ReadPagerLimits = () => new(12, 20);
        Window window = new() { Content = page, Width = width, Height = height };
        try
        {
            window.Show();
            page.View.SetResultView(BooruResultView.List, save: false);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Layout();

            Button previous = Find<Button>(BooruWorkbenchView.PreviousName);
            Button next = Find<Button>(BooruWorkbenchView.NextName);
            Button position = Find<Button>("BooruResultPosition");
            ScrollViewer hits = Find<ScrollViewer>("BooruResultScroll");
            // booru-design-final 3.1: the navigation is a slot of toolbar row 2; the results start right under the toolbar.
            Control pager = page.GetVisualDescendants().OfType<Panel>().Single(control => control.Name == "BooruResultSlots");
            Rect pagerBounds = Bounds(pager);
            Assert.True(new Rect(window.ClientSize).Contains(pagerBounds));
            Assert.InRange(Bounds(hits).Top - pagerBounds.Bottom, 7, 9);
            Assert.False(position.IsEffectivelyVisible);
            foreach (Button button in new[] { previous, next })
            {
                Assert.True(button.IsEffectivelyVisible && pagerBounds.Contains(Bounds(button)));
                Assert.True(button.Focusable && button.IsTabStop);
            }
            Assert.Equal(0, hits.Offset.Y);
            Assert.True(hits.ScrollBarMaximum.Y > 0);
            hits.Offset = new Vector(0, hits.ScrollBarMaximum.Y);
            Layout();
            Assert.True(hits.Offset.Y > 0);
            Assert.Equal(pagerBounds, Bounds(pager));
            Assert.False(previous.IsEnabled);
            Assert.True(next.IsEnabled);

            TextBox input = Find<TextBox>(BooruWorkbenchView.InputName);
            input.Text = "dog";
            // The page controls are inline. An unfiltered first page has no page menu.
            TextBox number = Find<TextBox>("BooruPageNumber");
            TextBlock total = Find<TextBlock>("BooruPageTotal");
            Button first = Find<Button>("BooruFirstPage");
            Assert.True(number.IsEffectivelyVisible && pagerBounds.Contains(Bounds(number)));
            if (first.IsEffectivelyVisible) Assert.True(pagerBounds.Contains(Bounds(first)) && !first.IsEnabled);
            Assert.Equal("1", number.Text);
            // The last page is unknown: no "of N", and › says "Load more".
            Assert.False(total.IsVisible);
            Assert.Equal(Texts.T("booru.toolbar.loadMorePage"), AutomationProperties.GetName(next));
            Assert.Equal(20, Assert.Single(harness.Search.SearchLimits));

            Assert.True(number.Focus());
            number.Text = "13";
            PressEnter(number);
            Layout();
            Assert.True(number.Classes.Contains("workspace-invalid"));
            Assert.Single(harness.Search.Searches);
            number.Text = "9";
            Assert.False(number.Classes.Contains("workspace-invalid"));
            PressEnter(number);
            Layout();
            Assert.Equal(("cat", 9), harness.Search.Searches.Last());
            Assert.Equal(9, page.Model.Search.View.LastResultPage);
            Assert.False(next.IsEnabled);
            Assert.True(total.IsVisible);
            Assert.Contains("9", total.Text);
            Assert.Equal(CommandCatalog.Label("pagination.next"), AutomationProperties.GetName(next));
            var back = new KeyEventArgs { Key = Key.PageUp, KeyModifiers = KeyModifiers.Alt, RoutedEvent = InputElement.KeyDownEvent };
            input.RaiseEvent(back);
            Layout();
            Assert.True(back.Handled);
            Assert.Equal(8, page.Model.Search.View.Page);
            // The focused field follows a page change from elsewhere while nothing is typed in it.
            Assert.Equal("8", number.Text);
            number.Text = "2";
            PressEnter(number);
            Layout();
            Assert.Equal(new[] { ("cat", 1), ("cat", 9), ("cat", 8), ("cat", 2) }, harness.Search.Searches);
            Assert.Equal("2", number.Text);
            if (!first.IsEffectivelyVisible)
            {
                Flyout flyout = OpenPager(window, page);
                Assert.False(InPager<StackPanel>(flyout, "BooruMenuPageSteps").IsVisible);
                Button firstChoice = InPager<Button>(flyout, "BooruFirstPageChoice");
                Assert.True(firstChoice.IsEffectivelyVisible && firstChoice.IsEnabled);
                firstChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
                Assert.Equal(("cat", 1), harness.Search.Searches.Last());
                Assert.False(flyout.IsOpen);
                Assert.False(position.IsEffectivelyVisible);
            }

            T Find<T>(string id) where T : Control => page.GetVisualDescendants().OfType<T>()
                .Single(control => AutomationProperties.GetAutomationId(control) == id);
            Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
            void Layout()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheSelectedSourceBoundsThePagerAndRequestsForTheWholeSearch() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        const string sourceId = "test-source";
        SourceDescription source = new(sourceId, "Fixture", new("https://booru.test/"),
            SourceCapabilities.PostSearch, [], [new("booru.test", HttpHostPurpose.Metadata)], new("1", []))
        {
            BooruProfile = BooruEndpointPolicy.Danbooru with { MaximumPage = 2, MaximumLimit = 10 }
        };
        BooruPostView post = BooruPostView.From(BooruUiFixtures.Post("42", tags: [], preview: false).Post with
        {
            Id = new(sourceId, "42"), PostUrl = new("https://booru.test/posts/42"), Media = []
        });
        FakeBooruSearchPort bounded = new() { ProviderId = sourceId, ProviderName = source.Name };
        bounded.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, isEnd: false, post)));
        BooruWorkbenchServices services = new(bounded, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
        { Source = source };
        using BooruPage booru = new(harness.Services, [harness.Services, services]);
        Config profile = new() { BooruSearchPages = 5, BooruSearchPostsPerPage = 20 };
        booru.Model.Search.ReadPagerLimits = () => new(profile.BooruSearchPages, profile.BooruSearchPostsPerPage);
        Window window = new() { Content = booru, Width = 960, Height = 720 };
        try
        {
            window.Show();
            ComboBox picker = Find<ComboBox>("BooruSourcePicker");
            picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(item => ReferenceEquals(item.Tag, bounded));
            booru.ShowQuery("cat");
            BooruComponentDispatcher.Wait(booru.Model.Search.SubmitAsync());
            Layout();

            TextBox number = Find<TextBox>("BooruPageNumber");
            Assert.Equal(new BooruPagerLimits(2, 10), booru.Model.Search.View.PagerLimits);
            Assert.True(number.Focus());
            number.Text = "3";
            PressEnter(number);
            Layout();
            Assert.True(number.Classes.Contains("workspace-invalid"));
            BooruComponentDispatcher.Wait(booru.Model.Search.GoToPageAsync(3));
            Assert.Equal(("cat", 1), Assert.Single(bounded.Searches));

            profile.BooruSearchPages = 1;
            profile.BooruSearchPostsPerPage = 8;
            Assert.True(number.Focus());
            number.Text = "2";
            Assert.False(number.Classes.Contains("workspace-invalid"));
            PressEnter(number);
            Layout();
            Assert.Equal(new[] { ("cat", 1), ("cat", 2) }, bounded.Searches);
            Assert.Equal(new[] { 10, 10 }, bounded.SearchLimits);
            Assert.False(Find<Button>(BooruWorkbenchView.NextName).IsEnabled);
            Assert.Equal(new BooruPagerLimits(2, 10), booru.Model.Search.View.PagerLimits);

            booru.ShowQuery("dog");
            BooruComponentDispatcher.Wait(booru.Model.Search.SubmitAsync());
            Layout();
            Assert.Equal(("dog", 1), bounded.Searches.Last());
            Assert.Equal(8, bounded.SearchLimits.Last());
            Assert.Equal(new BooruPagerLimits(1, 8), booru.Model.Search.View.PagerLimits);
            Assert.False(Find<Button>(BooruWorkbenchView.NextName).IsEnabled);
            Assert.Empty(harness.Search.Searches);

            BooruSearchTabTarget saved = new(sourceId, null, null, "cat", IsEnd: false,
                Rows: [new(post.Post, null)], MaximumPage: 5, PostsPerPage: 20);
            booru.View.SearchTabs.RestoreTargets(new(0, [saved]));
            Layout();
            Assert.Equal(new BooruPagerLimits(2, 10), booru.Model.Search.View.PagerLimits);
            Assert.True(number.Focus());
            number.Text = "3";
            PressEnter(number);
            Layout();
            Assert.True(number.Classes.Contains("workspace-invalid"));
            Assert.Equal(3, bounded.Searches.Count);

            booru.View.SearchTabs.RestoreTargets(new(0, [saved with { Page = 3 }]));
            Layout();
            Assert.Empty(booru.Model.Search.View.Rows);
            Assert.Equal(1, booru.Model.Search.View.Page);
            BooruComponentDispatcher.Wait(booru.Model.Search.RetryAsync());
            Assert.Equal(("cat", 1), bounded.Searches.Last());
            Assert.Equal(10, bounded.SearchLimits.Last());
            Layout();

            // A settings change leaves the open search and its draft intact. Submitting the draft uses the new limit.
            BooruComponentDispatcher.Wait(booru.Model.Search.GoToPageAsync(2));
            Find<TextBox>(BooruWorkbenchView.InputName).Text = "fox";
            profile.BooruSearchPostsPerPage = 6;
            Layout();
            Assert.Equal(("cat", 2), bounded.Searches.Last());
            Assert.Equal("fox", booru.Model.Search.View.Input);
            Assert.Equal(new[] { 10, 10, 8, 10, 10 }, bounded.SearchLimits);
            Assert.Equal(new BooruPagerLimits(2, 10), booru.Model.Search.View.PagerLimits);

            BooruComponentDispatcher.Wait(booru.Model.Search.SubmitAsync());
            Layout();
            Assert.Equal(new[] { 10, 10, 8, 10, 10, 6 }, bounded.SearchLimits);
            Assert.Equal(("fox", 1), bounded.Searches.Last());
            Assert.Equal("fox", booru.Model.Search.View.Input);
            Assert.False(booru.Model.Search.View.HasNextPage);
            Assert.Equal(new BooruPagerLimits(1, 6), booru.Model.Search.View.PagerLimits);
            Assert.Equal(6, bounded.Searches.Count);
        }
        finally { window.Close(); }

        T Find<T>(string id) where T : Control => SidePanelDesignTests.ById<T>(booru, id);
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    });

    [Theory]
    [InlineData(ShortcutPlatform.MacOS, Key.Left, Key.Right, KeyModifiers.Meta | KeyModifiers.Alt)]
    [InlineData(ShortcutPlatform.Windows, Key.PageUp, Key.PageDown, KeyModifiers.Alt)]
    [InlineData(ShortcutPlatform.Linux, Key.PageUp, Key.PageDown, KeyModifiers.Alt)]
    public void PageCommandsResolveInTheBooruContext(ShortcutPlatform platform, Key back, Key next, KeyModifiers modifiers)
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
        Assert.Empty(bindings.Issues);
        Assert.True(bindings.Matches(new KeyEventArgs { Key = back, KeyModifiers = modifiers }, "pagination.previous", "booru"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = next, KeyModifiers = modifiers }, "pagination.next", "booru"));
    }

    [Theory]
    [InlineData(BooruWorkbenchView.InputName, PhysicalKey.J, "J", "j")]
    [InlineData("BooruPageNumber", PhysicalKey.Digit2, "D2", "2")]
    public void SavedBarePageBindingLeavesNativeTextEntryToTheFocusedField(string automationId, PhysicalKey key, string gesture, string text)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ShortcutBindingsSection previous = ShortcutService.CurrentSection;
        ShortcutService.Publish(new ShortcutBindingsSection().Set("pagination.next",
            [ShortcutGesture.Parse(gesture), ShortcutGesture.Parse(OperatingSystem.IsMacOS() ? "Primary+Alt+Right" : "Alt+PageDown")]));
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, isEnd: false, BooruUiFixtures.Post("101", tags: [], preview: false))));
        using BooruPage booru = new(harness.Services);
        Window window = new() { Content = booru, Width = 960, Height = 720 };
        try
        {
            Assert.Empty(ShortcutService.Current.Issues);
            window.Show();
            booru.ShowQuery("cat");
            BooruComponentDispatcher.Wait(booru.Model.Search.SubmitAsync());
            Layout();

            // The inline page field (list view) is native text input: a bare digit bound to "next page" types into it.
            TextBox field = Find<TextBox>(automationId);
            Assert.True(Find<Button>(BooruWorkbenchView.NextName).IsEnabled);
            Assert.True(field.Focus());
            field.SelectAll();
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyTextInput(text);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
            Layout();
            Assert.Equal(new[] { ("cat", 1) }, harness.Search.Searches);
            Assert.Equal(text, field.Text);

            Assert.True(Find<TextBox>(BooruWorkbenchView.InputName).Focus());
            bool mac = OperatingSystem.IsMacOS();
            PhysicalKey pageKey = mac ? PhysicalKey.ArrowRight : PhysicalKey.PageDown;
            RawInputModifiers modifiers = mac ? RawInputModifiers.Meta | RawInputModifiers.Alt : RawInputModifiers.Alt;
            window.KeyPressQwerty(pageKey, modifiers);
            window.KeyReleaseQwerty(pageKey, modifiers);
            Layout();
            Assert.Equal(new[] { ("cat", 1), ("cat", 2) }, harness.Search.Searches);

            T Find<T>(string id) where T : Control => booru.GetVisualDescendants().OfType<T>()
                .Single(control => AutomationProperties.GetAutomationId(control) == id);
            void Layout()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
        finally
        {
            window.Close();
            ShortcutService.Publish(previous);
        }
    });

    [Fact]
    public void PageJumpEvaluationDistinguishesInvalidStatesAndUsesEffectiveMaximum()
    {
        static BooruSearchView SearchView(BooruSearchStatus status, int page, bool isEnd = false,
            int? lastResultPage = null, int pagesLimit = 12) =>
            new("danbooru", "Danbooru", BooruInputMode.Tags, "cat",
                new BooruParsedInput(BooruInputKind.Tags, "cat"), status,
                "cat", null, page, isEnd, [], null, null, null)
            {
                PagerLimits = new(pagesLimit, 20),
                LastResultPage = lastResultPage
            };

        BooruSearchView openLimit = SearchView(BooruSearchStatus.Results, page: 1);
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.Empty, null, 1, 12), BooruWorkbenchView.EvaluateJump(null, openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.Empty, null, 1, 12), BooruWorkbenchView.EvaluateJump("   ", openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.BelowMinimum, null, 1, 12), BooruWorkbenchView.EvaluateJump("0", openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.BelowMinimum, null, 1, 12), BooruWorkbenchView.EvaluateJump("-2", openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.InvalidNumber, null, 1, 12), BooruWorkbenchView.EvaluateJump("abc", openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.InvalidNumber, null, 1, 12), BooruWorkbenchView.EvaluateJump("-", openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.CurrentPage, null, 1, 12), BooruWorkbenchView.EvaluateJump("1", openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.AboveMaximum, null, 1, 12), BooruWorkbenchView.EvaluateJump("13", openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.Valid, 2, 1, 12), BooruWorkbenchView.EvaluateJump("2", openLimit));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.Valid, 12, 1, 12), BooruWorkbenchView.EvaluateJump(" 12 ", openLimit));

        BooruSearchView knownEnd = SearchView(BooruSearchStatus.Results, page: 9, isEnd: true, lastResultPage: 9);
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.AboveMaximum, null, 9, 9), BooruWorkbenchView.EvaluateJump("10", knownEnd));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.CurrentPage, null, 9, 9), BooruWorkbenchView.EvaluateJump("9", knownEnd));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.Valid, 8, 9, 9), BooruWorkbenchView.EvaluateJump("8", knownEnd));

        BooruSearchView singlePage = SearchView(BooruSearchStatus.Results, page: 1, isEnd: true, lastResultPage: 1);
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.BelowMinimum, null, 1, 1), BooruWorkbenchView.EvaluateJump("0", singlePage));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.CurrentPage, null, 1, 1), BooruWorkbenchView.EvaluateJump("1", singlePage));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.AboveMaximum, null, 1, 1), BooruWorkbenchView.EvaluateJump("2", singlePage));

        BooruSearchView offlinePage3 = SearchView(BooruSearchStatus.Offline, page: 3);
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.Valid, 2, 3, 3), BooruWorkbenchView.EvaluateJump("2", offlinePage3));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.CurrentPage, null, 3, 3), BooruWorkbenchView.EvaluateJump("3", offlinePage3));
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.AboveMaximum, null, 3, 3), BooruWorkbenchView.EvaluateJump("4", offlinePage3));

        BooruSearchView pausedPage3 = SearchView(BooruSearchStatus.RateLimited, page: 3);
        Assert.Equal(new BooruPageJumpEvaluation(BooruPageJumpKind.Unavailable, null, 3, 3), BooruWorkbenchView.EvaluateJump("2", pausedPage3));
    }

    [Fact]
    public void PageJumpExplainsInvalidInputsWithoutRequestingAndJumpsOnceForValidPage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, number, _) =>
        {
            BooruPostView[] posts = Enumerable.Range(1, number == 9 ? 1 : 20)
                .Select(index => BooruUiFixtures.Post((100 * number + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    tags: [], preview: false)).ToArray();
            return Task.FromResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, number == 9, posts)));
        };
        using BooruPage page = new(harness.Services);
        page.Model.Search.ReadPagerLimits = () => new(12, 20);
        Window window = new() { Content = page, Width = 960, Height = 720 };
        try
        {
            window.Show();
            page.View.SetResultView(BooruResultView.List, save: false);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Layout();

            TextBox number = SidePanelDesignTests.ById<TextBox>(page, "BooruPageNumber");
            Assert.Equal(Texts.T("booru.ui.page.jump"), number.PlaceholderText);
            Assert.Equal(Texts.T("booru.toolbar.page", "1"), AutomationProperties.GetName(number));
            Assert.Null(AutomationProperties.GetHelpText(number));
            Assert.Equal(Texts.T("booru.toolbar.pageNumberHint"), ToolTip.GetTip(number));
            Assert.False(number.Classes.Contains("workspace-invalid"));
            Assert.True(number.Focus());
            Assert.True(number.IsFocused);
            // Enter on the shown page (or an emptied field) is no mistake and requests nothing.
            PressEnter(number);
            Layout();
            Assert.False(number.Classes.Contains("workspace-invalid"));
            Assert.Single(harness.Search.Searches);

            foreach ((string input, string hint) in new[]
            {
                ("abc", Texts.T("booru.pageJump.invalidNumber")),
                ("0", Texts.T("booru.pageJump.belowMinimum")),
                ("13", Texts.T("booru.pageJump.aboveMaximum", 12))
            })
            {
                number.Text = input;
                Assert.False(number.Classes.Contains("workspace-invalid"));
                PressEnter(number);
                Layout();
                Assert.True(number.Classes.Contains("workspace-invalid"));
                Assert.True(number.TryFindResource("Workspace.Error", number.ActualThemeVariant, out object? errorBrush));
                Assert.Same(errorBrush, number.BorderBrush);
                Border outline = Assert.Single(number.GetVisualDescendants().OfType<Border>(),
                    border => border.Name == "PART_ContentPresenterBorder");
                Assert.Same(errorBrush, outline.BorderBrush);
                Assert.Equal(hint, AutomationProperties.GetHelpText(number));
                Assert.Equal(hint, ToolTip.GetTip(number));
                // A typed number stays while the field has the focus, also across a render.
                Assert.Equal(input, number.Text);
                Assert.Single(harness.Search.Searches);
            }

            // Escape restores the shown page.
            number.RaiseEvent(new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent });
            Assert.Equal("1", number.Text);
            Assert.False(number.Classes.Contains("workspace-invalid"));

            number.Text = "2";
            Assert.Equal(Texts.T("booru.toolbar.pageNumberHint"), ToolTip.GetTip(number));
            Assert.False(number.Classes.Contains("workspace-invalid"));
            PressEnter(number);
            Layout();
            Assert.Equal(new[] { ("cat", 1), ("cat", 2) }, harness.Search.Searches);
            Assert.Equal("2", number.Text);
            Assert.Null(AutomationProperties.GetHelpText(number));

            number.Text = "9";
            PressEnter(number);
            Layout();
            Assert.Equal(new[] { ("cat", 1), ("cat", 2), ("cat", 9) }, harness.Search.Searches);
            Assert.True(page.Model.Search.View.IsEnd);
            Assert.Equal(9, page.Model.Search.View.LastResultPage);
            Assert.Equal(Texts.T("booru.toolbar.pageOf", "9", "9"), AutomationProperties.GetName(number));

            number.Text = "10";
            PressEnter(number);
            Layout();
            Assert.True(number.Classes.Contains("workspace-invalid"));
            Assert.Equal(Texts.T("booru.pageJump.aboveMaximum", 9), ToolTip.GetTip(number));
            Assert.Equal(new[] { ("cat", 1), ("cat", 2), ("cat", 9) }, harness.Search.Searches);

            void Layout()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryArrowsUseVisiblePostsAndThePagerStillRecoversFromAnEmptyOrFailedPage(bool failed) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruPostView[] posts = Enumerable.Range(101, 20).Select(id => BooruUiFixtures.Post(id.ToString(), preview: false)).ToArray();
        foreach (BooruPostView post in posts.Take(3)) harness.Queue.States[post.PostId] = BooruLocalState.Loaded;
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(number == 1
            ? BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, false, posts))
            : failed ? BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed)
                : BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, true)));
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 670 };
        try
        {
            window.Show();
            page.Model.Search.ReadPagerLimits = () => new(5, 20);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            page.Model.Search.SetLoadFilter(BooruLoadFilter.Saved);
            page.View.SetResultView(BooruResultView.Gallery, save: false);
            ContextGestures.Settle(window);

            Button prev = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.PreviousName);
            Button next = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.NextName);
            Button position = SidePanelDesignTests.ById<Button>(page, "BooruResultPosition");
            Assert.False(prev.IsEnabled);
            Assert.True(next.IsEnabled);
            Click(next);
            Assert.Equal("102", page.View.Gallery.CurrentPostId);
            // The counter between the post arrows names their range; the page menu stands apart and says only the page.
            TextBlock counter = SidePanelDesignTests.ById<TextBlock>(page, "BooruGalleryPostCounter");
            Assert.Equal(Texts.T("booru.toolbar.postCounter", 2, 3), counter.Text);
            Assert.Equal(Texts.T("booru.gallery.position", 2, 3), AutomationProperties.GetName(counter));
            Assert.StartsWith(Texts.T("booru.toolbar.page", 1), AutomationProperties.GetName(position));
            Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(position));
            Click(next);
            Assert.False(next.IsEnabled);
            Assert.True(prev.IsEnabled);
            string? key = CommandCatalog.ShortcutTooltipDisplay("pagination.next", "booru");
            Assert.Equal(key is null ? Texts.T("booru.gallery.pageEnd.nextNoKey") : Texts.T("booru.gallery.pageEnd.next", key),
                ToolTip.GetTip(next));
            Click(next);
            Assert.Equal("103", page.View.Gallery.CurrentPostId);
            Assert.Single(harness.Search.Searches);

            // Gallery: the row-2 arrows turn posts, so the page controls are in the page menu; the last page is unknown, so › loads more.
            Flyout pager = OpenPager(window, page);
            Assert.True(InPager<StackPanel>(pager, "BooruMenuPageSteps").IsVisible);
            Assert.Empty(Assert.IsAssignableFrom<Control>(pager.Content).GetLogicalDescendants().OfType<ComboBox>());
            Button more = InPager<Button>(pager, "BooruMenuNextPage");
            Assert.Equal(Texts.T("booru.toolbar.loadMorePage"), AutomationProperties.GetName(more));
            Assert.False(InPager<Button>(pager, "BooruMenuFirstPage").IsEnabled);
            Assert.False(InPager<Button>(pager, "BooruMenuPreviousPage").IsEnabled);
            Assert.False(InPager<TextBlock>(pager, "BooruMenuPageTotal").IsVisible);
            Click(more);
            Assert.False(pager.IsOpen);
            Assert.Equal(2, page.Model.Search.View.Page);
            Assert.True(prev.IsEffectivelyVisible && prev.IsEnabled);
            Click(prev);
            Assert.Equal(new[] { ("cat", 1), ("cat", 2), ("cat", 1) }, harness.Search.Searches);
        }
        finally { window.Close(); }

        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
        }
    });

    // booru-design-final 3.2: the post arrows never turn a page. A page change from the gallery goes through the page menu or the
    // registry's page shortcut (Alt+Page Down by default): exactly one request, then the new page's first post (last when going back).
    [Fact]
    public void ThePageShortcutTurnsTheGalleryPageAndPostArrowsNeverRequestAPage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 3, perPage: 3);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 670 };
        try
        {
            window.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("101"));
            ContextGestures.Settle(window);
            Button next = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.NextName);
            for (int i = 0; i < 5; i++) next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
            Assert.Equal("103", page.View.Gallery.CurrentPostId);
            Assert.False(next.IsEnabled);
            Assert.Single(harness.Search.Searches);

            Assert.True(page.View.Gallery.Stage.Focus());
            KeyEventArgs forward = new() { Key = Key.PageDown, KeyModifiers = KeyModifiers.Alt, RoutedEvent = InputElement.KeyDownEvent };
            page.View.Gallery.Stage.RaiseEvent(forward);
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Page == 2 && page.View.Gallery.CurrentPostId is not null,
                "page 2 in the gallery");
            ContextGestures.Settle(window);
            Assert.True(forward.Handled);
            Assert.Equal(new[] { ("cat", 1), ("cat", 2) }, harness.Search.Searches);
            Assert.Equal("201", page.View.Gallery.CurrentPostId);
            Assert.Equal(Texts.T("booru.toolbar.postCounter", 1, 3),
                SidePanelDesignTests.ById<TextBlock>(page, "BooruGalleryPostCounter").Text);

            KeyEventArgs back = new() { Key = Key.PageUp, KeyModifiers = KeyModifiers.Alt, RoutedEvent = InputElement.KeyDownEvent };
            page.View.Gallery.Stage.RaiseEvent(back);
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Page == 1 && page.View.Gallery.CurrentPostId is not null,
                "page 1 in the gallery");
            ContextGestures.Settle(window);
            Assert.Equal(3, harness.Search.Searches.Count);
            Assert.Equal("103", page.View.Gallery.CurrentPostId);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ADirectPostOnlyShowsItsPostPosition() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Search.OnPost = (id, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(BooruUiFixtures.Post(id, preview: false)));
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 670 };
        try
        {
            window.Show();
            page.Model.Search.SetMode(BooruInputMode.Post);
            page.Model.Search.SetInput("42");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            page.View.SetResultView(BooruResultView.Gallery, save: false);
            ContextGestures.Settle(window);
            Assert.Equal("42", page.View.Gallery.CurrentPostId);
            Assert.False(SidePanelDesignTests.ById<Button>(page, "BooruResultPosition").IsEffectivelyVisible);
            Assert.False(SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.PreviousName).IsEffectivelyVisible);
            // A single post shows only "1/1": no arrows and no page menu.
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible
                && text.Text == Texts.T("booru.toolbar.postCounter", 1, 1)
                && AutomationProperties.GetName(text) == Texts.T("booru.gallery.position", 1, 1));
            Assert.Empty(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    // r27 (Tom, 07.12.): list and grid show the current page, a jump to the first, the previous and the next page and "go to page n"
    // inline, without a menu in between.
    [Fact]
    public void InlinePageControlsJumpToPageThreeAndStepFirstPreviousNext() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 5, perPage: 3);
        using BooruPage page = new(harness.Services);
        page.Model.Search.ReadPagerLimits = () => new(12, 20);
        Window window = new() { Content = page, Width = 1920, Height = 900 };
        try
        {
            window.Show();
            page.View.SetResultView(BooruResultView.List, save: false);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);

            Button first = SidePanelDesignTests.ById<Button>(page, "BooruFirstPage");
            Button previous = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.PreviousName);
            Button next = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.NextName);
            Button options = SidePanelDesignTests.ById<Button>(page, "BooruResultPosition");
            TextBox number = SidePanelDesignTests.ById<TextBox>(page, "BooruPageNumber");
            Control slot = SidePanelDesignTests.ById<Control>(page, "BooruNavigationSlot");
            // ⏮ ‹ [n] › in this order, inside the fixed navigation slot.
            Control[] row = [first, previous, number, next];
            Assert.False(options.IsEffectivelyVisible);
            Assert.All(row, control => Assert.True(control.IsEffectivelyVisible, control.Name));
            for (int i = 1; i < row.Length; i++) Assert.True(Bounds(row[i - 1]).Right <= Bounds(row[i]).Left + 0.5, row[i].Name);
            Assert.True(Bounds(next).Right <= Bounds(slot).Right + 0.5);
            Assert.False(first.IsEnabled);
            Assert.False(previous.IsEnabled);
            Assert.True(next.IsEnabled);
            Assert.Equal("1", number.Text);

            Assert.True(number.Focus());
            number.Text = "3";
            PressEnter(number);
            WaitForPage(3);
            Assert.Equal("3", number.Text);
            Assert.True(first.IsEnabled && previous.IsEnabled && next.IsEnabled);
            Assert.False(options.IsEffectivelyVisible);

            Click(next);
            WaitForPage(4);
            Assert.Equal("4", number.Text);
            Click(previous);
            WaitForPage(3);
            Click(first);
            WaitForPage(1);
            Assert.Equal("1", number.Text);
            Assert.False(first.IsEnabled);
            Assert.Equal(new[] { ("cat", 1), ("cat", 3), ("cat", 4), ("cat", 3), ("cat", 1) }, harness.Search.Searches);

            // The last page becomes known on page 5: the field reads "of 5" beside it and › is off there.
            number.Text = "5";
            PressEnter(number);
            WaitForPage(5);
            TextBlock total = SidePanelDesignTests.ById<TextBlock>(page, "BooruPageTotal");
            Assert.True(total.IsEffectivelyVisible);
            Assert.Equal(Texts.T("booru.toolbar.pageTotal", "5"), total.Text);
            Assert.False(next.IsEnabled);
        }
        finally { window.Close(); }

        void WaitForPage(int number)
        {
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Page == number && !page.Model.Search.View.IsBusy,
                "page " + number);
            ContextGestures.Settle(window);
        }

        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
        }

        Rect Bounds(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    });

    // Tom, 07.12.: the page menu closed as soon as the pointer moved towards it. A row update of the same result (a preview, an original
    // or a sample arriving while the pointer travels) published a new snapshot, and the menu treated it as another result.
    [Fact]
    public void ThePageMenuOpensOnClickAndStaysOpenWhileThePointerMovesInAndTheResultUpdatesARow() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 3, perPage: 3);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 670 };
        try
        {
            window.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("101"));
            ContextGestures.Settle(window);
            Button anchor = SidePanelDesignTests.ById<Button>(page, "BooruResultPosition");
            Flyout flyout = Assert.IsType<Flyout>(anchor.Flyout);

            // Hovering the button opens nothing; a click does.
            Point center = anchor.TranslatePoint(new Point(anchor.Bounds.Width / 2, anchor.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center);
            ContextGestures.Settle(window);
            Assert.False(flyout.IsOpen);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            ContextGestures.Settle(window);
            Assert.True(flyout.IsOpen);

            var presenter = Assert.IsType<FlyoutPresenter>(PopupContentAssertions.Opened<FlyoutPresenter>(window, anchor));
            TopLevel popup = TopLevel.GetTopLevel(presenter)!;
            // The pointer leaves the button downwards, crosses the gap and enters the menu.
            for (int step = 1; step <= 4; step++)
            {
                window.MouseMove(center + new Vector(0, anchor.Bounds.Height / 2 + 2 * step));
                ContextGestures.Settle(window);
            }
            Point inside = presenter.TranslatePoint(new Point(presenter.Bounds.Width / 2, presenter.Bounds.Height / 2), popup)!.Value;
            popup.MouseMove(inside);
            ContextGestures.Settle(window);
            Assert.True(flyout.IsOpen);

            BooruSearchView before = page.Model.Search.View;
            BooruComponentDispatcher.Wait(page.Model.Search.LoadOriginalAsync("102"));
            ContextGestures.Settle(window);
            BooruSearchView after = page.Model.Search.View;
            Assert.NotSame(before, after);
            Assert.True(BooruWorkbenchView.SameSearchResult(before, after));
            Assert.True(flyout.IsOpen);
            Assert.True(SidePanelDesignTests.ById<Control>(popup, "BooruMenuPageSteps").IsEffectivelyVisible);
            Assert.Empty(harness.Search.Searches.Skip(1));

            // A choice closes it.
            SidePanelDesignTests.ById<Button>(popup, "BooruMenuNextPage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.WaitUntil(() => page.Model.Search.View.Page == 2, "page 2");
            ContextGestures.Settle(window);
            Assert.False(flyout.IsOpen);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AMenuOutlivesRowUpdatesButNotAnotherResult()
    {
        BooruSearchView view = new("danbooru", "Danbooru", BooruInputMode.Tags, "cat", new BooruParsedInput(BooruInputKind.Tags, "cat"),
            BooruSearchStatus.Results, "cat", null, 2, false, [new BooruResultRowView(BooruUiFixtures.Post("101"))], null, null, null)
        {
            ResultRevision = new(1, 4), ResultId = 9, PagerLimits = new(12, 20)
        };
        Assert.True(BooruWorkbenchView.SameSearchResult(view, view with { Rows = [new BooruResultRowView(BooruUiFixtures.Post("101")), new BooruResultRowView(BooruUiFixtures.Post("102"))] }));
        Assert.True(BooruWorkbenchView.SameSearchResult(view, view with { Input = "cat dog", HasInputEdit = true }));
        Assert.False(BooruWorkbenchView.SameSearchResult(view, view with { Page = 3 }));
        Assert.False(BooruWorkbenchView.SameSearchResult(view, view with { ResultRevision = new(1, 5) }));
        Assert.False(BooruWorkbenchView.SameSearchResult(view, view with { Status = BooruSearchStatus.Searching }));
        Assert.False(BooruWorkbenchView.SameSearchResult(view, view with { LoadFilter = BooruLoadFilter.Saved }));
        Assert.False(BooruWorkbenchView.SameSearchResult(view, view with { LastResultPage = 2 }));
    }

    private static Flyout OpenPager(Window window, BooruPage page)
    {
        Button anchor = SidePanelDesignTests.ById<Button>(page, "BooruResultPosition");
        Flyout flyout = Assert.IsType<Flyout>(anchor.Flyout);
        Assert.True(anchor.IsEffectivelyVisible && !flyout.IsOpen);
        flyout.ShowAt(anchor);
        ContextGestures.Settle(window);
        Assert.True(flyout.IsOpen);
        return flyout;
    }

    private static void PressEnter(TextBox box) =>
        box.RaiseEvent(new KeyEventArgs { Key = Key.Enter, RoutedEvent = InputElement.KeyDownEvent });

    private static T InPager<T>(Flyout flyout, string id) where T : Control =>
        Assert.Single(Assert.IsAssignableFrom<Control>(flyout.Content).GetLogicalDescendants().OfType<T>(),
            control => AutomationProperties.GetAutomationId(control) == id);
}
