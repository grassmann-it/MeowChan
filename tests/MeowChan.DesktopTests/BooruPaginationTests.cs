using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
using MeowChan.Desktop.Controls;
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
            PageStepper stepper = Find<PageStepper>("BooruPageStepper");
            ScrollViewer hits = Find<ScrollViewer>("BooruResultScroll");
            // booru-design-final 3.1: the navigation is a slot of toolbar row 2; the results start right under the toolbar.
            Control pager = page.GetVisualDescendants().OfType<Panel>().Single(control => control.Name == "BooruResultSlots");
            Rect pagerBounds = Bounds(pager);
            Assert.True(new Rect(window.ClientSize).Contains(pagerBounds));
            Assert.InRange(Bounds(hits).Top - pagerBounds.Bottom, 7, 9);
            Assert.True(stepper.IsEffectivelyVisible);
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
            Assert.True(number.IsEffectivelyVisible && pagerBounds.Contains(Bounds(number)));
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "BooruFirstPage");
            Assert.Equal("1", number.Text);
            // An unknown last page shows only the page number and keeps the next-page arrow active.
            Assert.Equal("1", stepper.DisplayText);
            Assert.Equal(CommandCatalog.Label("pagination.next"), AutomationProperties.GetName(next));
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
            Assert.Equal("9/9", stepper.DisplayText);
            Assert.Equal(CommandCatalog.Label("pagination.next"), AutomationProperties.GetName(next));
            var back = new KeyEventArgs { Key = Key.PageUp, KeyModifiers = KeyModifiers.Alt, RoutedEvent = InputElement.KeyDownEvent };
            input.RaiseEvent(back);
            Layout();
            Assert.True(back.Handled);
            Assert.Equal(8, page.Model.Search.View.Page);
            // The focused field follows a page change from elsewhere while nothing is typed in it.
            Assert.Equal("8", number.Text);
            Assert.Equal("8/9", stepper.DisplayText);
            number.Text = "2";
            PressEnter(number);
            Layout();
            Assert.Equal(new[] { ("cat", 1), ("cat", 9), ("cat", 8), ("cat", 2) }, harness.Search.Searches);
            Assert.Equal("2", number.Text);
            number.Text = "1";
            PressEnter(number);
            Layout();
            Assert.Equal(("cat", 1), harness.Search.Searches.Last());
            Assert.Empty(stepper.GetVisualDescendants().OfType<Button>().Where(button => button.Flyout is not null));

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
            Assert.Equal(Texts.T("booru.nav.pageField") + " · " + Texts.T("booru.toolbar.page", "1"), AutomationProperties.GetName(number));
            Assert.Contains(BooruText.SearchStatus(page.Model.Search.View, false), AutomationProperties.GetHelpText(number));
            Assert.Contains(Texts.T("booru.toolbar.pageNumberHint"), Assert.IsType<string>(ToolTip.GetTip(number)));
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
            Assert.Contains(Texts.T("booru.toolbar.pageNumberHint"), Assert.IsType<string>(ToolTip.GetTip(number)));
            Assert.False(number.Classes.Contains("workspace-invalid"));
            PressEnter(number);
            Layout();
            Assert.Equal(new[] { ("cat", 1), ("cat", 2) }, harness.Search.Searches);
            Assert.Equal("2", number.Text);
            Assert.Contains(BooruText.SearchStatus(page.Model.Search.View, false), AutomationProperties.GetHelpText(number));

            number.Text = "9";
            PressEnter(number);
            Layout();
            Assert.Equal(new[] { ("cat", 1), ("cat", 2), ("cat", 9) }, harness.Search.Searches);
            Assert.True(page.Model.Search.View.IsEnd);
            Assert.Equal(9, page.Model.Search.View.LastResultPage);
            Assert.EndsWith(Texts.T("booru.toolbar.pageOf", "9", "9"), AutomationProperties.GetName(number));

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

            Button previousPage = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.PreviousName);
            Button nextPage = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.NextName);
            ItemStepper items = SidePanelDesignTests.ById<ItemStepper>(page, "BooruItemStepper");
            Button previousItem = items.Previous;
            Button nextItem = items.Next;
            TextBlock counter = SidePanelDesignTests.ById<TextBlock>(page, "BooruItemStepperValue");
            Assert.False(previousItem.IsEnabled);
            Assert.True(nextItem.IsEnabled);
            Click(nextItem);
            Assert.Equal("102", page.View.Gallery.CurrentPostId);
            Assert.Equal("2/3", counter.Text);
            string itemPosition = Texts.T("detail.postImage", 2, 3);
            Assert.Equal(itemPosition, AutomationProperties.GetName(counter));
            Assert.Equal(itemPosition, AutomationProperties.GetName(items));
            Assert.Equal(itemPosition, ToolTip.GetTip(counter));
            Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(counter));
            Click(nextItem);
            Assert.False(nextItem.IsEnabled);
            Assert.True(previousItem.IsEnabled);
            string? key = CommandCatalog.ShortcutTooltipDisplay("pagination.next", "booru");
            Assert.Contains(key is null ? Texts.T("booru.gallery.pageEnd.nextNoKey") : Texts.T("booru.gallery.pageEnd.next", key),
                Assert.IsType<string>(ToolTip.GetTip(nextItem)));
            Click(nextItem);
            Assert.Equal("103", page.View.Gallery.CurrentPostId);
            Assert.Single(harness.Search.Searches);

            Assert.True(nextPage.IsEnabled);
            Assert.False(previousPage.IsEnabled);
            PageStepper pages = SidePanelDesignTests.ById<PageStepper>(page, "BooruPageStepper");
            Assert.Equal("1", pages.DisplayText);
            Assert.Equal(Texts.T("booru.toolbar.page", 1), AutomationProperties.GetName(pages));
            Click(nextPage);
            Assert.Equal(2, page.Model.Search.View.Page);
            Assert.False(items.IsEffectivelyVisible);
            string pagePosition = failed ? Texts.T("booru.toolbar.page", 2) : Texts.T("booru.toolbar.pageOf", 2, 2);
            Assert.Equal(pagePosition, AutomationProperties.GetName(pages));
            Assert.Equal(new[] { ("cat", 1), ("cat", 2) }, harness.Search.Searches);
            Assert.True(previousPage.IsEffectivelyVisible && previousPage.IsEnabled);
            Click(previousPage);
            Assert.Equal(new[] { ("cat", 1), ("cat", 2), ("cat", 1) }, harness.Search.Searches);
        }
        finally { window.Close(); }

        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
        }
    });

    // The page shortcut makes one request and opens the first item when moving forwards, or the last when moving backwards.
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
            Button next = SidePanelDesignTests.ById<Button>(page, "BooruNextItem");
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
            Assert.Equal("1/3", SidePanelDesignTests.ById<TextBlock>(page, "BooruItemStepperValue").Text);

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
    public void ADirectPostShowsOneItemWithoutPageNavigationAndKeepsRefresh() => BooruComponentDispatcher.Run(() =>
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
            PageStepper stepper = SidePanelDesignTests.ById<PageStepper>(page, "BooruPageStepper");
            Assert.False(stepper.IsEffectivelyVisible);
            Assert.Null(ToolTip.GetTip(stepper.Number));
            Assert.Null(AutomationProperties.GetHelpText(stepper.Number));
            ItemStepper items = SidePanelDesignTests.ById<ItemStepper>(page, "BooruItemStepper");
            Assert.True(items.IsEffectivelyVisible);
            Assert.Equal("1/1", SidePanelDesignTests.ById<TextBlock>(page, "BooruItemStepperValue").Text);
            Assert.False(items.Previous.IsEnabled);
            Assert.False(items.Next.IsEnabled);
            Assert.True(SidePanelDesignTests.ById<Button>(page, "BooruRefresh").IsEnabled);
            Assert.Empty(harness.Search.Searches);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void RefreshHelpUsesTheSavedShortcutAndExplainsProviderPause() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ShortcutBindingsSection previous = ShortcutService.CurrentSection;
        const string command = BooruWorkbenchView.RefreshSearchCommand;
        BooruUiHarness harness = new();
        harness.Serve();
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 670 };
        try
        {
            ShortcutService.Publish(new ShortcutBindingsSection().Set(command, [ShortcutGesture.Parse("Shift+F9")]));
            window.Show();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);

            Button refresh = SidePanelDesignTests.ById<Button>(page, "BooruRefresh");
            Assert.True(refresh.IsEnabled);
            string shortcut = Assert.IsType<string>(CommandCatalog.ShortcutTooltipDisplay(command, "booru"));
            Assert.Equal(ShortcutGesture.Parse("Shift+F9").Display(EffectiveShortcutBindings.CurrentPlatform), shortcut);
            Assert.Equal(shortcut, AutomationProperties.GetAcceleratorKey(refresh));
            AssertHelp(reason: null);

            harness.Search.OnSearch = (_, _, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Of(
                BooruCallStatus.RateLimited, retryAt: harness.Clock.GetUtcNow().AddMinutes(1)));
            BooruComponentDispatcher.Wait(page.Model.Search.RefreshAsync());
            ContextGestures.Settle(window);
            Assert.False(refresh.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(refresh));
            AssertHelp(BooruText.SearchStatus(page.Model.Search.View, paused: true));

            void AssertHelp(string? reason)
            {
                string tip = Assert.IsType<string>(ToolTip.GetTip(refresh));
                Assert.Contains(shortcut, tip);
                if (reason is not null) Assert.Contains(reason, tip);
                Assert.Equal(tip, AutomationProperties.GetHelpText(refresh));
            }
        }
        finally
        {
            window.Close();
            ShortcutService.Publish(previous);
        }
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

            PageStepper stepper = SidePanelDesignTests.ById<PageStepper>(page, "BooruPageStepper");
            Button previous = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.PreviousName);
            Button next = SidePanelDesignTests.ById<Button>(page, BooruWorkbenchView.NextName);
            TextBox number = SidePanelDesignTests.ById<TextBox>(page, "BooruPageNumber");
            Control slot = SidePanelDesignTests.ById<Control>(page, "BooruNavigationSlot");
            Border iconHost = Assert.Single(stepper.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("nav-stepper-icon"));
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "BooruFirstPage");
            // [Icon] ‹ [n] › in this order, inside the fixed navigation slot.
            Control[] row = [iconHost, previous, number, next];
            Assert.All(row, control => Assert.True(control.IsEffectivelyVisible, control.Name));
            for (int i = 1; i < row.Length; i++) Assert.True(Bounds(row[i - 1]).Right <= Bounds(row[i]).Left + 0.5, row[i].Name);
            Assert.True(Bounds(next).Right <= Bounds(slot).Right + 0.5);
            Assert.False(previous.IsEnabled);
            Assert.True(next.IsEnabled);
            Assert.Equal("1", number.Text);
            Assert.Equal("1", stepper.DisplayText);

            Assert.True(number.Focus());
            number.Text = "3";
            PressEnter(number);
            WaitForPage(3);
            Assert.Equal("3", number.Text);
            Assert.True(previous.IsEnabled && next.IsEnabled);

            Click(next);
            WaitForPage(4);
            Assert.Equal("4", number.Text);
            Click(previous);
            WaitForPage(3);
            // First page is reached via the previous-page context menu (or typing "1" and pressing Enter).
            ContextGestures.RightClick(previous);
            ContextMenu menu = Assert.IsType<ContextMenu>(previous.ContextMenu);
            MenuItem first = Assert.Single(menu.Items.OfType<MenuItem>(),
                item => AutomationProperties.GetAutomationId(item) == "booru.page.first");
            Assert.True(first.Command!.CanExecute(null));
            first.Command.Execute(null);
            menu.Close();
            WaitForPage(1);
            Assert.Equal("1", number.Text);
            Assert.False(previous.IsEnabled);
            Assert.Equal(new[] { ("cat", 1), ("cat", 3), ("cat", 4), ("cat", 3), ("cat", 1) }, harness.Search.Searches);

            // The last page becomes known on page 5: the display reads "5/5", the tooltip keeps "Page 5 of 5", and › is off there.
            Assert.True(number.Focus());
            number.Text = "5";
            PressEnter(number);
            WaitForPage(5);
            Assert.Equal("5/5", stepper.DisplayText);
            Assert.Contains(Texts.T("booru.toolbar.pageOf", "5", "5"), Assert.IsType<string>(ToolTip.GetTip(number)));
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

    [Theory]
    [InlineData(nameof(BooruResultView.List))]
    [InlineData(nameof(BooruResultView.Grid))]
    public void SidebarStepsThroughThePageEdgesAndSelectsTheOuterHit(string mode) =>
        BooruMediaSidebarTests.InWindow((harness, model, view, window) =>
        {
            harness.Serve(pages: 2, perPage: 2);
            var serve = harness.Search.OnSearch!;
            TaskCompletionSource? finishPage = null;
            harness.Search.OnSearch = async (query, page, token) =>
            {
                if (finishPage is { } pending) await pending.Task.WaitAsync(token);
                return await serve(query, page, token);
            };
            view.SetResultView(Enum.Parse<BooruResultView>(mode), save: false);
            BooruMediaSidebarTests.Search(model, view);
            var sidebar = BooruMediaSidebarTests.Sidebar(view);
            BooruMediaSidebarTests.SettlePreview(sidebar, window);
            var bar = sidebar.Navigation;
            Assert.False(bar.Previous.IsEnabled);
            ContextGestures.Click(bar.Next);
            Assert.Equal("102", view.CursorPostId);
            Assert.Equal(1, model.Search.View.Page);
            Assert.True(bar.Next.IsEnabled);

            CrossPage(bar.Next, "201", 2);
            Assert.True(bar.Previous.IsEnabled);
            Assert.Equal(CommandCatalog.Label("pagination.previous"), ToolTip.GetTip(bar.Previous));
            ContextGestures.Click(bar.Next);
            Assert.Equal("202", view.CursorPostId);
            Assert.False(bar.Next.IsEnabled);
            ContextGestures.Click(bar.Previous);
            Assert.Equal("201", view.CursorPostId);
            CrossPage(bar.Previous, "102", 1);
            Assert.Equal(3, harness.Search.Requests);
            ContextGestures.Click(bar.Previous);
            Assert.Equal("101", view.CursorPostId);
            Assert.False(bar.Previous.IsEnabled);

            void CrossPage(Button arrow, string postId, int page)
            {
                BooruMediaSidebarTests.SettlePreview(sidebar, window);
                Rect before = sidebar.Bounds;
                Control tags = Assert.IsAssignableFrom<Control>(sidebar.Tags.Content);
                Control[] actions = sidebar.Actions.Children.ToArray();
                var title = BooruMediaSidebarTests.ById<TextBlock>(sidebar, "BooruMediaTitle");
                string? oldTitle = title.Text;
                var preview = BooruMediaSidebarTests.ById<Image>(sidebar, "BooruMediaPreview");
                var oldPicture = Assert.IsAssignableFrom<Avalonia.Media.IImage>(preview.Source);
                finishPage = new(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    ContextGestures.Click(arrow);
                    BooruComponentDispatcher.WaitUntil(() => model.Search.View.IsBusy, "a sidebar page request in flight");
                    BooruMediaSidebarTests.Settle(window);
                    Assert.True(sidebar.IsEffectivelyVisible && sidebar.HasTarget);
                    Assert.True(bar.IsEffectivelyVisible);
                    Assert.Equal(before, sidebar.Bounds);
                    Assert.Equal(oldTitle, title.Text);
                    Assert.Same(oldPicture, preview.Source);
                    Assert.Same(tags, sidebar.Tags.Content);
                    Assert.Equal(actions, sidebar.Actions.Children.ToArray());
                    Assert.Equal("…", bar.Position.Text);
                    Assert.False(bar.Previous.IsEnabled || bar.Next.IsEnabled);
                }
                finally
                {
                    finishPage.SetResult();
                    finishPage = null;
                }
                BooruComponentDispatcher.Wait(view.SidebarPageTask);
                BooruMediaSidebarTests.SettlePreview(sidebar, window);
                Assert.False(model.Search.View.IsBusy);
                Assert.Equal(page, model.Search.View.Page);
                Assert.Equal(postId, view.CursorPostId);
                Assert.True(bar.IsEffectivelyVisible);
                Assert.Equal(Texts.T("booru.ui.post.title", postId), title.Text);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateSidebarPageCannotStealAnEqualIdInAnotherSource(bool fail) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness first = new(), second = new();
        FakeBooruSearchPort provider = new() { ProviderId = "test-source", ProviderName = "Fixture" };
        var other = new BooruWorkbenchServices(provider, second.Queue, second.Watchers, second.Previews, second.Clock);
        var original = BooruUiFixtures.Post("42");
        var alternate = BooruPostView.From(original.Post with { Id = new("test-source", "42") });
        TaskCompletionSource<BooruCallResult<BooruResultPage>> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int pageRequests = 0;
        first.Search.OnSearch = (query, number, _) =>
        {
            if (number == 1) return Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, number, false, original)));
            Assert.Equal(2, number);
            if (++pageRequests == 1) return response.Task;
            return Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, number, true, BooruUiFixtures.Post("201"))));
        };
        provider.OnSearch = (query, number, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, number, true, alternate)));
        using BooruPage page = new(first.Services, [first.Services, other]);
        var view = page.View;
        Window window = new() { Content = page, Width = 1600, Height = 920 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            view.RestoreMediaSidebar(true);
            view.SetResultView(BooruResultView.List, save: false);
            Search();
            var sidebar = BooruMediaSidebarTests.Sidebar(view);
            var next = sidebar.Navigation.Next;
            ContextGestures.Click(next);
            Task pending = view.SidebarPageTask;
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, pageRequests);
            int secondTab = view.SearchTabs.Add(copyCurrent: false);
            var picker = Assert.Single(view.Header.GetVisualDescendants().OfType<ComboBox>(), c => c.Name == "BooruSourcePicker");
            picker.SelectedIndex = 1;
            Search();
            // The sidebar can show a default hit without setting a navigation cursor.
            Assert.True(BooruMediaSidebarTests.Hit(view, "42").Focus(NavigationMethod.Directional));
            ContextGestures.Settle(window);
            Assert.Equal("42", view.CursorPostId);
            BooruComponentDispatcher.Wait(sidebar.PreviewReady);
            var target = Assert.IsType<BooruResultTarget>(sidebar.CurrentTarget);
            Assert.Equal(alternate.Identity, target.Post.Identity);
            var preview = Assert.Single(page.Model.Search.View.Rows).PreviewBytes;
            Assert.NotNull(preview);
            var input = SidePanelDesignTests.ById<TextBox>(page, BooruWorkbenchView.InputName);
            Assert.True(input.Focus(NavigationMethod.Tab));
            response.SetResult(fail ? BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed)
                : BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("cat", 2, true, BooruUiFixtures.Post("201"))));
            BooruComponentDispatcher.Wait(pending);
            ContextGestures.Settle(window);
            Assert.Equal(1, pageRequests);
            Assert.Equal(1, provider.Requests);
            Assert.Equal("42", view.CursorPostId);
            Assert.Equal(1, page.Model.Search.View.Page);
            Assert.Equal(alternate.Identity, Assert.Single(page.Model.Search.View.Rows).Post.Identity);
            Assert.Same(preview, Assert.Single(page.Model.Search.View.Rows).PreviewBytes);
            Assert.Equal(target, sidebar.CurrentTarget);
            Assert.True(input.IsKeyboardFocusWithin);
            Assert.False(next.IsEnabled);
            Assert.Empty(first.Queue.Loads);
            Assert.Empty(second.Queue.Loads);

            Assert.True(view.SearchTabs.Select(BooruSearchTabs.PrimaryId));
            Assert.Equal(BooruSearchStatus.Idle, page.Model.Search.View.Status);
            Search();
            ContextGestures.Click(next);
            BooruComponentDispatcher.Wait(view.SidebarPageTask);
            ContextGestures.Settle(window);
            Assert.Equal(2, pageRequests);
            Assert.Equal("201", view.CursorPostId);
            Assert.True(view.SearchTabs.Select(secondTab));
            ContextGestures.Settle(window);
            Assert.Equal("42", view.CursorPostId);

            void Search()
            {
                BooruMediaSidebarTests.Search(page.Model, view);
                BooruMediaSidebarTests.SettlePreview(BooruMediaSidebarTests.Sidebar(view), window);
            }
        }
        finally
        {
            response.TrySetResult(BooruCallResult<BooruResultPage>.Of(BooruCallStatus.Failed));
            window.Close();
        }
    });

    [Fact]
    public void GalleryEndCardRequiresConfirmationAndEscKeepsTheCurrentPage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 2, perPage: 3);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 670 };
        try
        {
            window.Show();
            window.Activate();
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            Assert.True(page.View.OpenGallery("101"));
            ContextGestures.Settle(window);
            Control card = SidePanelDesignTests.ById<Control>(page, "BooruGalleryEndCard");
            Button confirm = SidePanelDesignTests.ById<Button>(page, "BooruGalleryEndPage");
            Control stage = page.View.Gallery.Stage;
            Assert.True(stage.Focus());
            Press(Key.Left);
            Assert.False(card.IsEffectivelyVisible);
            Press(Key.Right);
            Press(Key.Right);
            Assert.Equal("103", page.View.Gallery.CurrentPostId);

            for (int i = 0; i < 5; i++) Press(Key.Right);
            Assert.True(card.IsEffectivelyVisible && confirm.IsFocused);
            Assert.Single(harness.Search.Searches);
            Press(Key.Escape);
            Assert.False(card.IsEffectivelyVisible);
            Assert.True(stage.IsFocused);
            Assert.Equal("103", page.View.Gallery.CurrentPostId);

            Press(Key.Right);
            ContextGestures.KeyStroke(confirm, Key.Enter, PhysicalKey.Enter);
            ContextGestures.Settle(window);
            Assert.Equal(new[] { ("cat", 1), ("cat", 2) }, harness.Search.Searches);
            Assert.Equal("201", page.View.Gallery.CurrentPostId);
            Assert.False(card.IsEffectivelyVisible);
            Assert.True(stage.IsFocused);

            Press(Key.Left);
            Assert.True(confirm.IsEffectivelyVisible && confirm.IsFocused);
            Assert.Equal(2, harness.Search.Searches.Count);
            Press(Key.Right);
            Assert.False(card.IsEffectivelyVisible);
            Press(Key.Right);
            Press(Key.Right);
            Assert.True(card.IsEffectivelyVisible);
            Assert.False(confirm.IsEffectivelyVisible);
            Assert.Equal(2, harness.Search.Searches.Count);

            void Press(Key key)
            {
                Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement()).RaiseEvent(
                    new KeyEventArgs { Key = key, RoutedEvent = InputElement.KeyDownEvent });
                ContextGestures.Settle(window);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(nameof(BooruResultView.List))]
    [InlineData(nameof(BooruResultView.Grid))]
    [InlineData(nameof(BooruResultView.Gallery))]
    public void ItemStepperShowsFromTheFirstResultsAndFollowsTheCursorAcrossViews(string initialView) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 2, perPage: 20);
        using BooruPage page = new(harness.Services);
        BooruResultView start = BooruResultViews.Parse(initialView);
        page.View.RestoreResultView(start, MediaTileSize.Medium);
        Window window = new() { Content = page, Width = 1280, Height = 670 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            ItemStepper items = SidePanelDesignTests.ById<ItemStepper>(page, "BooruItemStepper");
            PageStepper pages = SidePanelDesignTests.ById<PageStepper>(page, "BooruPageStepper");
            TextBlock counter = SidePanelDesignTests.ById<TextBlock>(page, "BooruItemStepperValue");
            Assert.False(items.IsEffectivelyVisible);
            Assert.False(pages.IsEffectivelyVisible);

            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);
            Assert.Equal(start, page.View.ResultView);
            Assert.True(items.IsEffectivelyVisible);
            Assert.True(pages.IsEffectivelyVisible);
            Assert.Equal("1/20", counter.Text);
            Assert.False(items.Previous.IsEnabled);
            Assert.True(items.Next.IsEnabled);
            if (start != BooruResultView.Gallery) page.View.SetCursor(null);

            Click(items.Next);
            AssertSelected("102", "2/20");
            Assert.True(items.Previous.IsEnabled);
            foreach (BooruResultView mode in Enum.GetValues<BooruResultView>())
            {
                page.View.SetResultView(mode, save: false);
                ContextGestures.Settle(window);
                AssertSelected("102", "2/20");
            }

            page.View.SetResultView(start, save: false);
            ContextGestures.Settle(window);
            Click(items.Previous);
            AssertSelected("101", "1/20");
            Assert.False(items.Previous.IsEnabled);
            Assert.Single(harness.Search.Searches);

            void Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
            }

            void AssertSelected(string postId, string position)
            {
                Assert.True(items.IsEffectivelyVisible);
                Assert.Equal(position, counter.Text);
                Assert.Equal(postId, page.View.CursorPostId);
                if (page.View.ResultView == BooruResultView.Gallery) Assert.Equal(postId, page.View.Gallery.CurrentPostId);
                else Assert.Contains("booru-cursor", SidePanelDesignTests.ById<Border>(page, "BooruResult:" + postId).Classes);
            }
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

    private static void PressEnter(TextBox box) =>
        box.RaiseEvent(new KeyEventArgs { Key = Key.Enter, RoutedEvent = InputElement.KeyDownEvent });

}
