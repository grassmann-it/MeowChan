using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// TP3: the quick tag popover's lifetime, command routing and interaction in a hosted flyout.
[Collection("Localization")]
public sealed class QuickTagPopoverTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 11, 14, 0, 0, 0, TimeSpan.Zero);

    public QuickTagPopoverTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static MediaLibraryEntry Entry(string thread, char hash) =>
        new(new ResourceId("s", "b", thread), "T" + thread, 1, Day, Day, "1", 1, null, 0,
            "att-v1:" + new string(hash, 64), "/dir/" + thread, "asset-" + thread, new string(hash, 64), 1, "m1", "original",
            "f" + thread + ".png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);

    private static MediaTagSession Single(PrivateTagStore store, MediaLibraryEntry entry) =>
        new(new MediaTagSubject.Bound(MediaLibraryFilterEngine.TagTarget(entry)!),
            () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
            (name, subject, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, [subject], null, token)),
            (id, subject, assigned, token) => Task.FromResult(store.SetMediaSubjects(id, [subject], assigned, null, token)));

    private static IReadOnlyList<string> NamesOn(PrivateTagStore store, MediaLibraryEntry entry) =>
        store.ReadSnapshot().TagsOf(MediaLibraryFilterEngine.TagTarget(entry)!).Select(tag => tag.Name.Display).Order(StringComparer.Ordinal).ToArray();

    private sealed class Fixture : IDisposable
    {
        internal readonly TempDirectory Temp = new();
        internal readonly ProfileLease Lease;
        internal readonly PrivateTagStore Store;
        internal readonly MediaLibraryEntry Entry = QuickTagPopoverTests.Entry("a", 'a');
        internal Fixture()
        {
            Lease = ProfileLease.Acquire(Temp.Path);
            Store = new PrivateTagStore(Temp.Path, Lease);
        }
        internal QuickTagSession Session() => new(QuickTagTarget.For(Single(Store, Entry)));
        public void Dispose() { Lease.Dispose(); Temp.Dispose(); }
    }

    private static KeyEventArgs Key(Key key, KeyModifiers modifiers) => new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };

    // ---- construction -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ACreateFailureDisposesItsSessionAndLeavesTheNextPopoverUsable()
    {
        using Fixture fixture = new();
        using QuickTagSession session = fixture.Session();
        bool applied = false;
        session.Applied += _ => applied = true;

        Assert.Throws<InvalidOperationException>(() => QuickTagPopover.Create(new Border(), session, "x",
            new QuickTagPopoverOptions { RestoreFocus = false }, () => throw new InvalidOperationException("create")));

        await session.AddAsync("late");
        Assert.False(applied, "a failed create must dispose the transferred session");

        using QuickTagSession ownedSession1 = fixture.Session();
        QuickTagPopover next = QuickTagPopover.Create(new Border(), ownedSession1, "x", new QuickTagPopoverOptions { RestoreFocus = false });
        next.Close();
        Assert.Null(QuickTagPopover.Current);
    }

    [Fact]
    public void AShowAtFailureClosesOnceAndAllowsAReplacement()
    {
        using Fixture fixture = new();
        using QuickTagSession ownedSession2 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), ownedSession2, "x", new QuickTagPopoverOptions { RestoreFocus = false });
        int closed = 0;
        popover.Closed += _ => closed++;

        Assert.Throws<InvalidOperationException>(() => popover.ShowAt((_, _) => throw new InvalidOperationException("show")));

        Assert.True(popover.IsClosed);
        Assert.False(popover.IsOpen);
        Assert.Equal(1, closed);
        Assert.Null(QuickTagPopover.Current);

        using QuickTagSession ownedSession3 = fixture.Session();
        QuickTagPopover next = QuickTagPopover.Create(new Border(), ownedSession3, "x", new QuickTagPopoverOptions { RestoreFocus = false });
        next.ShowAt((_, _) => { });
        Assert.Same(next, QuickTagPopover.Current);
        next.Close();
        Assert.Null(QuickTagPopover.Current);
    }

    [Fact]
    public void ACreatedPopoverIsClosedFramedAndCyclesTabInsideAndPutsTheSurfaceInTheFlyout()
    {
        using Fixture fixture = new();
        Border anchor = new();
        using QuickTagSession ownedSession4 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(anchor, ownedSession4, "fa.png", new QuickTagPopoverOptions { Name = "T3Popover" });

        Assert.False(popover.IsOpen);
        Assert.False(popover.IsClosed);
        Assert.Null(popover.Reason);
        Assert.Same(anchor, popover.Anchor);
        Assert.Equal(440, QuickTagPopover.Width); // wider than the 360 of the first design: Tom, 16.11.2026 ("quite narrow")
        Assert.Equal(QuickTagPopover.Width, popover.Frame.Width);
        Assert.Equal(new Avalonia.Thickness(12), popover.Frame.Padding);
        Assert.Equal(QuickTagPopover.FallbackMaximumHeight, popover.Frame.MaxHeight);
        Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(popover.Frame));
        Assert.Same(popover.Surface, popover.Frame.Child);
        Assert.Same(popover.Frame, popover.Flyout.Content);
        Assert.Equal("T3PopoverFrame", popover.Frame.Name);
        Assert.Contains("quick-tag-popover", popover.Flyout.FlyoutPresenterClasses);
        Assert.True(popover.Surface!.AdvancedButton.IsVisible);
        Assert.False(popover.Surface.NavigationEnabled);
        Assert.Contains("fa.png", popover.Surface.TargetLabel);
        popover.Close();
    }

    // The width is a layout constant (not a setting). It never exceeds the window minus a 16 dip margin on both sides, so the narrow reader and gallery
    // still hold the whole popover; the floor keeps the five star cells and the remove button usable.
    [Theory]
    [InlineData(1380.0, 440.0)]
    [InlineData(760.0, 440.0)]   // the window minimum
    [InlineData(472.0, 440.0)]   // the narrowest window that still holds the default (440 + 2 x 16)
    [InlineData(471.0, 439.0)]
    [InlineData(400.0, 368.0)]
    [InlineData(320.0, 288.0)]
    [InlineData(300.0, 280.0)]   // the floor
    [InlineData(100.0, 280.0)]
    [InlineData(0.0, 440.0)]     // not measured yet: the default
    [InlineData(double.NaN, 440.0)]
    [InlineData(double.PositiveInfinity, 440.0)]
    public void TheWidthIsTheDefaultNarrowedToTheWindowAndNeverBelowTheFloor(double host, double expected)
    {
        Assert.Equal(expected, QuickTagPopover.WidthFor(host));
        Assert.InRange(QuickTagPopover.WidthFor(host), QuickTagPopover.MinimumWidth, QuickTagPopover.Width);
        Assert.Equal(16, QuickTagPopover.HostMargin);
    }

    [Theory]
    [InlineData(320)]
    [InlineData(900)]
    public void OpenNewTagSuggestionsLeaveBothChipGroupsClickable(int width) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Fixture fixture = new();
        QuickTagSuggestion offered = Suggestion(fixture.Store, "offered");
        using QuickTagSession session = fixture.Session();
        await session.AddAsync("existing");
        Button anchor = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Window window = new() { Width = width, Height = 700, Content = anchor };
        window.Show();
        try
        {
            QuickTagPopover popover = QuickTagPopover.Open(anchor, session, "photo", new QuickTagPopoverOptions
            {
                Name = "TestQuickTag",
                RestoreFocus = false,
                Suggestions = new DelegateQuickTagSuggestions(_ => [offered])
            });
            try
            {
                Pump();
                PopupContentAssertions.Rendered(popover.Flyout.Popup, "Quick tag editor");
                IdentitySuggestionBox input = Find<IdentitySuggestionBox>("TestQuickTagInput");
                TextBox editor = Find<TextBox>("TestQuickTagInputEditor");
                ListBox matches = Find<ListBox>("TestQuickTagInputSuggestions");
                TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(editor));

                await OpenListAsync();
                ClickChip("TestQuickTagAssigned1Remove");
                await BooruTestSupport.WaitAsync(() => NamesOn(fixture.Store, fixture.Entry).Count == 0, "the assigned tag removed");

                await OpenListAsync();
                ClickChip("TestQuickTagSuggestion1");
                await BooruTestSupport.WaitAsync(() => NamesOn(fixture.Store, fixture.Entry).Contains("offered"), "the offered tag added");

                await OpenListAsync();
                root.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                root.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                Assert.NotNull(input.HighlightedCandidate);
                root.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                root.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await BooruTestSupport.WaitAsync(() => NamesOn(fixture.Store, fixture.Entry).Contains("ora"), "the new tag added with Enter");
                Assert.True(popover.IsOpen);

                async Task OpenListAsync()
                {
                    Assert.True(editor.Focus());
                    editor.SelectAll();
                    root.KeyTextInput("ora");
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        Pump();
                        return input.IsDropDownOpen && matches.IsEffectivelyVisible && matches.Bounds.Height > 0;
                    }, "the New tag suggestion");
                    Assert.Equal("ora", input.Text);
                }

                void ClickChip(string id)
                {
                    Button chip = Find<Button>(id);
                    Assert.True(chip.IsEffectivelyVisible);
                    Rect listBounds = new(matches.TranslatePoint(default, root)!.Value, matches.Bounds.Size);
                    Rect chipBounds = new(chip.TranslatePoint(default, root)!.Value, chip.Bounds.Size);
                    Assert.True(listBounds.Bottom <= chipBounds.Top);
                    Point hit = chipBounds.Center;
                    root.MouseMove(hit);
                    Assert.Contains(chip, Assert.IsAssignableFrom<Visual>(root.InputHitTest(hit)).GetSelfAndVisualAncestors());
                    root.MouseDown(hit, MouseButton.Left);
                    Pump();
                    Assert.True(chip.IsPressed);
                    // A pending viewport-width refit can run while the button is held.
                    // Exercise that ordering at both widths without waiting on the debounce timer.
                    popover.Surface!.RefitStrip();
                    Assert.True(chip.IsPressed);
                    Assert.Contains(chip, Assert.IsAssignableFrom<Visual>(root.InputHitTest(hit)).GetSelfAndVisualAncestors());
                    root.MouseUp(hit, MouseButton.Left);
                    Pump();
                }

                T Find<T>(string id) where T : Control => Assert.Single(popover.Frame.GetVisualDescendants().OfType<T>(),
                    control => AutomationProperties.GetAutomationId(control) == id);
            }
            finally { popover.Close(); }
        }
        finally { window.Close(); }

        void Pump()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    });

    [Theory]
    [InlineData(320, 288)]
    [InlineData(720, 440)]
    public void TheFrameIsFittedToTheWindowWhenTheFlyoutOpensAndTheSurfaceHostsAreNotTouched(int hostWidth, double expectedWidth) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Fixture fixture = new();
        Button anchor = new() { Content = "Edit tags", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Window window = new() { Width = hostWidth, Height = 700, Content = anchor };
        window.Show();
        try
        {
            ContextGestures.Settle(window);
            Assert.Equal(hostWidth, window.ClientSize.Width);
            QuickTagPopover popover = QuickTagPopover.Open(anchor, fixture.Session(), "photo", new QuickTagPopoverOptions { RestoreFocus = false });
            try
            {
                ContextGestures.Settle(window);
                Assert.True(popover.IsOpen);
                Assert.Equal(expectedWidth, popover.Frame.Width);
                Assert.Equal(expectedWidth, popover.Frame.Bounds.Width);
                Assert.Same(anchor, window.Content);
                Assert.Equal(hostWidth, window.ClientSize.Width);
            }
            finally { popover.Close(); }
        }
        finally { window.Close(); }
    });

    [Theory, InlineData(1), InlineData(1.25), InlineData(1.5), InlineData(2)]
    public void TheOverflowingPopoverKeepsItsInputAndContentClearOfTheScrollbar(double scale) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Fixture fixture = new();
        var target = MediaLibraryFilterEngine.TagTarget(fixture.Entry)!;
        for (int i = 0; i < 60; i++) fixture.Store.SetMedia(fixture.Store.Define($"assigned_{i:00}").Tag, target, true);

        Button anchor = new() { Content = "Edit tags", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Window window = new() { Width = 380, Height = 400, Content = anchor };
        window.Show();
        try
        {
            window.SetRenderScaling(scale);
            ContextGestures.Settle(window);
            QuickTagPopover popover = QuickTagPopover.Open(anchor, fixture.Session(), "photo", new QuickTagPopoverOptions { RestoreFocus = false });
            try
            {
                ContextGestures.Settle(window);
                QuickTagSurface surface = popover.Surface!;
                Grid layout = Assert.IsType<Grid>(surface.Content);
                ScrollViewer scroll = Assert.Single(layout.Children.OfType<ScrollViewer>());
                ScrollBar bar = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollBar>(),
                    part => part.Name == "PART_VerticalScrollBar" && ReferenceEquals(part.TemplatedParent, scroll));
                ScrollContentPresenter viewport = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollContentPresenter>(),
                    part => ReferenceEquals(part.TemplatedParent, scroll));
                TextBox editor = Assert.Single(surface.Input.GetVisualDescendants().OfType<TextBox>());
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                Assert.True(bar.IsEffectivelyVisible && bar.Bounds.Width > 0);
                double barLeft = bar.TranslatePoint(default, scroll)!.Value.X;
                var gutter = Assert.IsType<Thickness>(surface.FindResource("Workspace.Scroll.VerticalGutter"));
                Assert.Equal(gutter, viewport.Margin);
                Assert.InRange(RightOf(viewport) + gutter.Right, barLeft - 1, barLeft);
                Assert.True(RightOf(surface.Input) <= barLeft - 2);
                Assert.True(RightOf(editor) <= barLeft - 2);
                Assert.True(RightOf((Control)scroll.Content!) <= barLeft - 2);
                Assert.True(surface.Footer.Bounds.Top >= scroll.Bounds.Bottom);
                Assert.InRange(surface.Footer.Bounds.Bottom, surface.Footer.Bounds.Top + 1, surface.Bounds.Height);
                Rect footer = surface.Footer.Bounds;
                scroll.Offset = new Vector(0, scroll.Extent.Height - scroll.Viewport.Height);
                ContextGestures.Settle(window);
                Assert.True(scroll.Offset.Y > 0);
                Assert.Equal(footer, surface.Footer.Bounds);

                double RightOf(Control control) => control.TranslatePoint(new Point(control.Bounds.Width, 0), scroll)!.Value.X;
            }
            finally { popover.Close(); }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ThePopoverSaysTheRatingCaptionPolitelyAndTheBlockedOneToo()
    {
        using Fixture fixture = new();
        DecisionHost host = new() { Rating = 3 };
        using QuickTagSession ownedSession5 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), ownedSession5, "x",
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = host.Make() });
        Assert.Equal(Avalonia.Automation.AutomationLiveSetting.Polite, Avalonia.Automation.AutomationProperties.GetLiveSetting(popover.DecisionRow!.RatingBar));
        popover.Close();
        QuickTagPopover blocked = QuickTagPopover.CreateBlocked(new Border(), "p.jpg", "reason", new QuickTagPopoverOptions { RestoreFocus = false, Decision = host.Make() });
        Assert.Equal(Avalonia.Automation.AutomationLiveSetting.Polite, Avalonia.Automation.AutomationProperties.GetLiveSetting(blocked.DecisionRow!.RatingBar));
        blocked.Close();
        // The gallery panel announces through its own status line: its row has no live caption.
        Assert.Equal(Avalonia.Automation.AutomationLiveSetting.Off, Avalonia.Automation.AutomationProperties.GetLiveSetting(new GalleryDecisionRow("PanelRow").RatingBar));
    }

    [Fact]
    public void AdvancedCanBeHiddenForAHostWithoutAFullDialog()
    {
        using Fixture fixture = new();
        using QuickTagSession ownedSession6 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), ownedSession6, "x", new QuickTagPopoverOptions { AdvancedAvailable = false });
        Assert.False(popover.Surface!.AdvancedButton.IsVisible);
        popover.Close();
    }

    // ---- close reasons and ownership ----------------------------------------------------------------------------

    [Fact]
    public async Task TheCloseButtonClosesWithClosedAndReleasesSessionAndSurfaceOnce()
    {
        using Fixture fixture = new();
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x", new QuickTagPopoverOptions { RestoreFocus = false });
        List<QuickTagPopoverCloseReason> raised = new();
        popover.Closed += raised.Add;
        bool applied = false;
        session.Applied += _ => applied = true;

        popover.Surface!.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.True(popover.IsClosed);
        Assert.False(popover.IsOpen);
        Assert.Equal(QuickTagPopoverCloseReason.Closed, popover.Reason);
        Assert.Equal(QuickTagPopoverCloseReason.Closed, await popover.Result);
        Assert.Equal(new[] { QuickTagPopoverCloseReason.Closed }, raised);
        popover.Close(QuickTagPopoverCloseReason.Stale);            // a second close is ignored
        Assert.Equal(QuickTagPopoverCloseReason.Closed, popover.Reason);
        Assert.Single(raised);
        // The session was disposed with the popover: its subscribers are gone.
        await session.AddAsync("late");
        Assert.False(applied, "the session must not report to anyone after the popover closed");
    }

    [Fact]
    public async Task AdvancedClosesWithAdvancedSoTheHostCanOpenTheFullDialog()
    {
        using Fixture fixture = new();
        using QuickTagSession ownedSession7 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), ownedSession7, "x", new QuickTagPopoverOptions { RestoreFocus = false });
        popover.Surface!.AdvancedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(QuickTagPopoverCloseReason.Advanced, await popover.Result);
        Assert.True(popover.IsClosed);
    }

    [Fact]
    public async Task ALostTargetClosesThePopoverAsStaleOnTheNextSessionUpdate()
    {
        using Fixture fixture = new();
        bool current = true;
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x",
            new QuickTagPopoverOptions { IsCurrent = () => current, RestoreFocus = false });

        await session.AddAsync("kept");
        Assert.False(popover.IsClosed, "a write must not close the popover while the host's guard still holds");
        Assert.Equal(new[] { "kept" }, NamesOn(fixture.Store, fixture.Entry));

        current = false;
        await session.AddAsync("other");
        Assert.Equal(QuickTagPopoverCloseReason.Stale, await popover.Result);
    }

    [Fact]
    public async Task ADetachedAnchorEndsThePopoverBeforeItWasShownWithoutLeavingItAsTheCurrentOne()
    {
        using Fixture fixture = new();
        using QuickTagSession ownedSession8 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), ownedSession8, "x", new QuickTagPopoverOptions { RestoreFocus = false });
        popover.Close(QuickTagPopoverCloseReason.Detached);
        Assert.Equal(QuickTagPopoverCloseReason.Detached, await popover.Result);
        Assert.NotSame(popover, QuickTagPopover.Current);
        Assert.False(popover.Show().IsOpen, "a closed popover is never shown again");
    }

    // ---- blocked --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ABlockedPopoverStatesTheReasonAsTextHasNoSurfaceAndClosesWithTheButtonOrEsc()
    {
        Border anchor = new();
        string reason = Texts.T("booru.media.tags.unavailable");
        QuickTagPopover popover = QuickTagPopover.CreateBlocked(anchor, "provider.jpg", reason, new QuickTagPopoverOptions { RestoreFocus = false });

        Assert.Null(popover.Surface);
        Assert.Equal(reason, popover.BlockedReason);
        StackPanel content = Assert.IsType<StackPanel>(popover.Frame.Child);
        Assert.Contains(content.Children.OfType<TextBlock>(), text => text.Text == reason);
        Assert.NotNull(popover.BlockedClose);
        popover.BlockedClose!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(QuickTagPopoverCloseReason.Closed, await popover.Result);

        QuickTagPopover second = QuickTagPopover.CreateBlocked(anchor, "provider.jpg", reason, new QuickTagPopoverOptions { RestoreFocus = false });
        KeyEventArgs escape = Key(Avalonia.Input.Key.Escape, KeyModifiers.None);
        second.Frame.RaiseEvent(escape);
        Assert.True(escape.Handled);
        Assert.Equal(QuickTagPopoverCloseReason.Closed, await second.Result);
    }

    // ---- "Rate and tag…": the favourite and stars row on top ---------------------------------------------------------------------

    private sealed class DecisionHost
    {
        internal int? Rating;
        internal bool Favorite;
        internal int Released;
        internal bool Changed;
        internal QuickTagPopoverDecision Make(QuickTagInitialFocus initialFocus = QuickTagInitialFocus.TagInput, bool withFavorite = true) => new()
        {
            View = () => new GalleryDecisionView(1, Favorite ? GalleryDecisionCoverage.All : GalleryDecisionCoverage.None, Rating, false, true),
            SetRating = value => { Rating = value; Changed = true; return Task.CompletedTask; },
            SetFavorite = withFavorite ? (selected => { Favorite = selected; Changed = true; return Task.CompletedTask; }) : null,
            InitialFocus = initialFocus,
            HasChanged = () => Changed,
            Release = () => Released++
        };
    }

    [Fact]
    public void ThePopoverCarriesTheFavouriteAndStarsRowAboveTheFieldAndWritesThroughTheHost()
    {
        using Fixture fixture = new();
        DecisionHost host = new() { Rating = 2 };
        using QuickTagSession ownedSession9 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), ownedSession9, "x",
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = host.Make() });
        GalleryDecisionRow row = popover.DecisionRow!;
        Assert.NotNull(row);
        Assert.Equal("QuickTagPopoverDecision", row.Name);
        Assert.True(row.FavoriteVisible);
        Assert.Equal(2, row.View.Rating);
        Assert.True(row.StarButtons[1].IsChecked);
        Assert.Same(row, popover.Surface!.DecisionContent);

        row.StarButtons[3].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(4, host.Rating);
        Assert.Equal(4, row.View.Rating); // the row shows what the host stores now
        row.ClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(host.Rating);
        row.FavoriteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(host.Favorite);
        Assert.Equal(GalleryDecisionCoverage.All, row.View.Favorite);

        popover.Close();
        Assert.Equal(1, host.Released);
        Assert.True(host.Changed);
    }

    [Fact]
    public void ExplicitStarFocusIsStillAvailableButGeneralRateAndTagDefaultsToTheField() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Assert.Equal(QuickTagInitialFocus.TagInput, new RateAndTagRequest().InitialFocus);
        using Fixture fixture = new();
        Button anchor = new() { Content = "Edit tags" };
        Window window = new() { Width = 720, Height = 640, Content = anchor };
        window.Show();
        try
        {
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            foreach (QuickTagInitialFocus focus in new[] { QuickTagInitialFocus.Rating, new RateAndTagRequest().InitialFocus })
            {
                ContextGestures.CommitRender(window);
                Assert.True(anchor.Focus(NavigationMethod.Tab));
                using QuickTagSession session = fixture.Session();
                QuickTagPopover popover = QuickTagPopover.Open(anchor, session, "photo", new QuickTagPopoverOptions
                {
                    RestoreFocus = false, Decision = new DecisionHost().Make(initialFocus: focus, withFavorite: false)
                });
                try
                {
                    // CommitRender drains Input first. Arrange the new overlay before
                    // the popover's one initial-focus callback gets that turn.
                    window.UpdateLayout();
                    ContextGestures.CommitRender(window);
                    PopupContentAssertions.Rendered(popover.Flyout.Popup, "Quick tag editor");
                    ToggleButton star = popover.DecisionRow!.FocusStar;
                    Assert.True(star.IsEffectivelyVisible && star.IsEffectivelyEnabled && star.Bounds is { Width: > 0, Height: > 0 });
                    await BooruTestSupport.WaitAsync(() => focus == QuickTagInitialFocus.Rating
                        ? popover.DecisionRow?.IsRatingFocused == true : popover.Surface?.Input.IsKeyboardFocusWithin == true,
                        $"initial {focus} focus in the rendered tag editor");
                    Assert.False(popover.DecisionRow!.FavoriteVisible);
                    Assert.False(popover.Surface!.FocusOnAttach);
                    if (focus == QuickTagInitialFocus.Rating) Assert.True(star.IsFocused);
                }
                finally { popover.Close(); }
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ABlockedPopoverStillOffersTheStarsAboveItsReason()
    {
        DecisionHost host = new() { Rating = 5 };
        string reason = Texts.T("booru.media.tags.unavailable");
        QuickTagPopover popover = QuickTagPopover.CreateBlocked(new Border(), "provider.jpg", reason,
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = host.Make() });
        StackPanel content = Assert.IsType<StackPanel>(popover.Frame.Child);
        Assert.Equal(new object[] { content.Children[0], popover.DecisionRow!, content.Children[2] }, content.Children.Cast<object>().ToArray());
        Assert.Equal(reason, ((TextBlock)content.Children[2]).Text);
        Assert.True(popover.DecisionRow!.StarButtons[4].IsChecked);
        popover.Close();
        Assert.Equal(1, host.Released);
    }

    [Fact]
    public void AFocusedStarRovesWithTheArrowKeysInsideThePopover()
    {
        using Fixture fixture = new();
        using QuickTagSession ownedSession12 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), ownedSession12, "x",
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = new DecisionHost().Make() });
        // Without a focused star the frame's tunnel leaves Left and Right alone (the field's caret keeps them; the star route is gated on a focused star).
        // What nothing inside took then stops at the frame and never moves anything behind the popover (audit 16.11.2026).
        Assert.False(popover.DecisionRow!.IsRatingFocused);
        KeyEventArgs right = Key(Avalonia.Input.Key.Right, KeyModifiers.None);
        Assert.False(popover.TryRouteDecisionKey(right, ShortcutService.Current));
        popover.Frame.RaiseEvent(right);
        Assert.True(right.Handled);
        Assert.False(popover.IsClosed);
        popover.Close();
    }

    // ---- wired commands ---------------------------------------------------------------------------------------------

    private static QuickTagSuggestion Suggestion(PrivateTagStore store, string name)
    {
        TagId id = store.Define(name).Tag;
        return new QuickTagSuggestion(store.ReadSnapshot().Find(id)!.Name, id, 3, QuickTagReason.Frequent, 1);
    }

    [Fact]
    public void TheDefaultGesturesToggleASuggestionAndUndoItThroughTheCommandRoute()
    {
        using Fixture fixture = new();
        QuickTagSuggestion first = Suggestion(fixture.Store, "alpha");
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x", new QuickTagPopoverOptions
        {
            Suggestions = new DelegateQuickTagSuggestions(_ => new[] { first }),
            RestoreFocus = false
        });
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(null, ShortcutPlatform.Linux);
        Assert.Single(popover.Surface!.Shown);

        // The test store answers synchronously, so a routed key has written when TryRouteCommand returns.
        Assert.True(QuickTagPopover.TryRouteCommand(popover.Surface, Key(Avalonia.Input.Key.D1, KeyModifiers.Alt), bindings));
        Assert.Equal(new[] { "alpha" }, NamesOn(fixture.Store, fixture.Entry));

        Assert.True(QuickTagPopover.TryRouteCommand(popover.Surface, Key(Avalonia.Input.Key.Z, KeyModifiers.Control), bindings));
        Assert.Empty(NamesOn(fixture.Store, fixture.Entry));

        Assert.False(QuickTagPopover.TryRouteCommand(popover.Surface, Key(Avalonia.Input.Key.Q, KeyModifiers.Control), bindings));
        popover.Close();
    }

    [Fact]
    public void ARebindingOfASuggestionCommandCountsInsideThePopoverAndTheOldGestureNoLongerDoes()
    {
        using Fixture fixture = new();
        QuickTagSuggestion first = Suggestion(fixture.Store, "alpha");
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x", new QuickTagPopoverOptions
        {
            Suggestions = new DelegateQuickTagSuggestions(_ => new[] { first }),
            RestoreFocus = false
        });
        var section = new ShortcutBindingsSection().Set(QuickTagCommands.Suggestion(1), [ShortcutGesture.Parse("Primary+Shift+J")]);
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(section, ShortcutPlatform.Linux);

        Assert.False(QuickTagPopover.TryRouteCommand(popover.Surface!, Key(Avalonia.Input.Key.D1, KeyModifiers.Alt), bindings));
        Assert.True(QuickTagPopover.TryRouteCommand(popover.Surface!, Key(Avalonia.Input.Key.J, KeyModifiers.Control | KeyModifiers.Shift), bindings));
        Assert.Equal(new[] { "alpha" }, NamesOn(fixture.Store, fixture.Entry));
        popover.Close();
    }

    [Theory]
    [InlineData(ShortcutPlatform.Linux, "J", Avalonia.Input.Key.J, KeyModifiers.None, "j")]
    [InlineData(ShortcutPlatform.Linux, "Shift+J", Avalonia.Input.Key.J, KeyModifiers.Shift, "J")]
    [InlineData(ShortcutPlatform.Linux, "OemComma", Avalonia.Input.Key.OemComma, KeyModifiers.None, ",")]
    [InlineData(ShortcutPlatform.MacOS, "Alt+1", Avalonia.Input.Key.D1, KeyModifiers.Alt, null)]
    public void SuggestionShortcutLeavesTheTagEditorAloneButWorksOutsideIt(
        ShortcutPlatform platform, string gesture, Key key, KeyModifiers modifiers, string? symbol)
    {
        using Fixture fixture = new();
        QuickTagSuggestion first = Suggestion(fixture.Store, "alpha");
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x", new QuickTagPopoverOptions
        {
            Suggestions = new DelegateQuickTagSuggestions(_ => new[] { first }),
            RestoreFocus = false
        });
        try
        {
            var section = new ShortcutBindingsSection().Set(QuickTagCommands.Suggestion(1), [ShortcutGesture.Parse(gesture)]);
            var bindings = EffectiveShortcutBindings.Build(section, platform);
            var press = new KeyEventArgs { Key = key, KeyModifiers = modifiers, KeySymbol = symbol, Source = new TextBox() };
            Assert.False(QuickTagPopover.TryRouteCommand(popover.Surface!, press, bindings));
            Assert.Empty(NamesOn(fixture.Store, fixture.Entry));
            press.Source = popover.Frame;
            Assert.True(QuickTagPopover.TryRouteCommand(popover.Surface!, press, bindings));
            Assert.Equal(new[] { "alpha" }, NamesOn(fixture.Store, fixture.Entry));
        }
        finally { popover.Close(); }
    }

    [Fact]
    public void TheRankingAdapterIsTheStripIsReleasedWithThePopoverAndTheShellBindsTheSavedLimits()
    {
        using Fixture fixture = new();
        // The popover uses the gallery panel's adapter (TP2); it is warmed with the popover and disposed with it.
        TagRecentList recent = new();
        GalleryTagPanelSuggestions source = new();
        using QuickTagSession ownedSession13 = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), ownedSession13, "x",
            new QuickTagPopoverOptions { Suggestions = source, Recent = recent, RestoreFocus = false });
        Assert.Same(source, popover.Surface!.Suggestions);
        popover.Close();
        // Disposed with the popover: a warm-up requested afterwards starts nothing and cannot reach the closed surface.
        bool raised = false;
        source.Ready += () => raised = true;
        PrivateTagStoreSnapshot snapshot = fixture.Store.ReadSnapshot();
        source.Warm(snapshot);
        source.NotifyReady();
        Assert.False(raised);
        Assert.False(source.IsWarm(snapshot));
        // The shell's options carry the saved limits and the same recent list.
        Config config = new() { QuickTagSuggestionCount = 7, QuickTagUndoDepth = 12 };
        QuickTagPopoverOptions bound = QuickTagSettings.PopoverOptions(config, TagContext.Empty, recent);
        Assert.Equal((12, 7), (bound.Quick!.UndoDepth, bound.Quick.SuggestionCount));
        Assert.Same(recent, bound.Recent);
        Assert.Equal(7, Assert.IsType<GalleryTagPanelSuggestions>(bound.Suggestions).Options.SuggestionCount);
    }
}
