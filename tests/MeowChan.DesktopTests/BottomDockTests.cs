using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BottomDockTests
{
    [Theory]
    [InlineData(1920, 1080, nameof(DockMode.Pinned), 280)]
    [InlineData(1280, 720, nameof(DockMode.Pinned), 280)]
    [InlineData(1280, 800, nameof(DockMode.Pinned), 280)]
    [InlineData(800, 600, nameof(DockMode.Rail), 32)]
    public void WindowSizeTablePinsWideAndRailsCompact(double width, double height, string mode, double extent)
    {
        BottomDockPlan plan = BottomDockPlan.Fit(new Size(width, height),
            new DockWish(DockMode.Pinned, 280), BottomDockLimits.Default);

        Assert.Equal(mode, plan.Placement.Mode.ToString());
        Assert.Equal(extent, plan.Placement.Extent);
        if (mode == nameof(DockMode.Pinned))
        {
            Assert.True(plan.CanPinHalf);
            Assert.True(plan.MainHeight >= BottomDockPlan.MinMainHeight);
        }
        else
        {
            Assert.False(plan.CanPinHalf);
            Assert.True(plan.UsesOverlayWhenOpened);
        }
    }

    [Fact]
    public void CompactWindowOpensHalfAsOverlayInsteadOfPinning()
    {
        BottomDockPlan plan = BottomDockPlan.Fit(new Size(800, 600),
            new DockWish(DockMode.Pinned, 280), BottomDockLimits.Default, overlayOpen: true);

        Assert.Equal(DockMode.AutoHide, plan.Placement.Mode);
        Assert.Equal(280, plan.Placement.Extent);
        Assert.Equal(BottomDockPlan.RailHeight, plan.ReservedHeight);
        Assert.True(plan.IsOverlay);
    }

    [Theory]
    [InlineData(nameof(DockMode.Hidden), 0)]
    [InlineData(nameof(DockMode.Rail), 32)]
    [InlineData(nameof(DockMode.Full), 720)]
    public void StatesReserveTheirHeightAndFullTakesTheViewport(string mode, double reserved)
    {
        BottomDockPlan plan = BottomDockPlan.Fit(new Size(1280, 720),
            new DockWish(Enum.Parse<DockMode>(mode), 280), BottomDockLimits.Default);

        Assert.Equal(reserved, plan.ReservedHeight);
        Assert.Equal(mode, plan.Placement.Mode.ToString());
        if (mode == nameof(DockMode.Full)) Assert.Equal(0, plan.MainHeight);
        if (mode == nameof(DockMode.Hidden)) Assert.Equal(720, plan.MainHeight);
    }

    [Fact]
    public void HalfAlwaysKeepsTheMainFloorAndFallsToRailWhenItCannotFit()
    {
        BottomDockPlan tight = BottomDockPlan.Fit(new Size(1280, 400),
            new DockWish(DockMode.Pinned, 280), BottomDockLimits.Default);
        Assert.Equal(DockMode.Pinned, tight.Placement.Mode);
        Assert.Equal(160, tight.Placement.Extent);
        Assert.Equal(BottomDockPlan.MinMainHeight, tight.MainHeight);

        BottomDockPlan tooLow = BottomDockPlan.Fit(new Size(1280, 350),
            new DockWish(DockMode.Pinned, 280), BottomDockLimits.Default);
        Assert.Equal(DockMode.Rail, tooLow.Placement.Mode);
        Assert.False(tooLow.CanPinHalf);
    }

    [Fact]
    public void MaxHeightPercentCapsTheDockedExtent()
    {
        BottomDockLimits wide = new(600, 120, 70);
        BottomDockPlan plan70 = BottomDockPlan.Fit(new Size(1000, 1000), new DockWish(DockMode.Pinned, 600), wide);
        Assert.Equal(600, plan70.Placement.Extent);

        BottomDockLimits narrow = new(600, 120, 40);
        BottomDockPlan plan40 = BottomDockPlan.Fit(new Size(1000, 1000), new DockWish(DockMode.Pinned, 600), narrow);
        Assert.Equal(400, plan40.Placement.Extent);
    }

    [Fact]
    public void LimitsNormalizeIntoTheirConfiguredRanges()
    {
        BottomDockLimits clamped = new BottomDockLimits(1000, 50, 200).Normalize();
        Assert.Equal(600, clamped.DefaultHeight);
        Assert.Equal(96, clamped.MinHeight);
        Assert.Equal(85, clamped.MaxHeightPercent);

        BottomDockLimits raised = new BottomDockLimits(100, 200, 70).Normalize();
        Assert.Equal(200, raised.DefaultHeight);
        Assert.Equal(200, raised.MinHeight);

        BottomDockLimits defaults = BottomDockLimits.Default;
        Assert.Equal(280, defaults.DefaultHeight);
        Assert.Equal(120, defaults.MinHeight);
        Assert.Equal(70, defaults.MaxHeightPercent);
        Assert.Equal(490, defaults.MaxHeightFor(700));
    }

    [Theory]
    [InlineData(59, true)]
    [InlineData(60, false)]
    [InlineData(61, false)]
    public void DragBelowHalfTheMinimumSnapsToRail(double raw, bool snaps) =>
        Assert.Equal(snaps, BottomDockPlan.ShouldSnapToRail(raw, BottomDockLimits.Default));

    [Fact]
    public void DownloadsStartsHalfAndEveryOtherViewStartsOnTheRail()
    {
        Assert.Equal(DockMode.Pinned, BottomDockPlan.DefaultMode(BottomDockViewKind.Downloads));
        foreach (BottomDockViewKind view in new[] { BottomDockViewKind.Archive, BottomDockViewKind.Media, BottomDockViewKind.Gallery })
            Assert.Equal(DockMode.Rail, BottomDockPlan.DefaultMode(view));
        Assert.Equal(280, BottomDockPlan.DefaultWish(BottomDockViewKind.Downloads, BottomDockLimits.Default).Extent);
    }

    [Fact]
    public void TabContentIsLazyCancelledOnSwitchAndCachedUntilInvalidated()
    {
        TabTracker tracker = new();
        Show((window, host) =>
        {
            Assert.Equal(0, tracker.PostsBuilt);
            Assert.Equal(0, tracker.MediaBuilt);
            Assert.False(host.IsTabRealized("posts"));

            host.Open();
            Settle(window);
            Assert.Equal(1, tracker.PostsBuilt);
            Assert.Equal(0, tracker.MediaBuilt);
            Assert.Equal(new[] { "posts" }, tracker.Activated);
            Assert.False(tracker.LastPostsToken.IsCancellationRequested);

            host.SelectTab("media");
            Settle(window);
            Assert.Equal(1, tracker.PostsBuilt);
            Assert.Equal(1, tracker.MediaBuilt);
            Assert.True(tracker.LastPostsToken.IsCancellationRequested);
            Assert.Equal(new[] { "posts" }, tracker.Deactivated);
            Assert.Equal(new[] { "posts", "media" }, tracker.Activated);

            host.CollapseToRail();
            Settle(window);
            Assert.True(tracker.LastMediaToken.IsCancellationRequested);
            Assert.Equal(new[] { "posts", "media" }, tracker.Deactivated);

            host.Open();
            Settle(window);
            Assert.Equal(1, tracker.PostsBuilt);
            Assert.Equal(1, tracker.MediaBuilt);

            host.InvalidateTab("media");
            host.SelectTab("media");
            Settle(window);
            Assert.Equal(2, tracker.MediaBuilt);
        }, tracker: tracker);
    }

    [Fact]
    public void ClosedDockStartsNoLoadAndBodyHasNoOuterScrollViewer()
    {
        TabTracker tracker = new();
        Show((window, host) =>
        {
            Assert.Empty(tracker.Activated);
            host.Open();
            Settle(window);

            Border body = Find<Border>(host, "BottomDockBody");
            Assert.NotNull(body.Child);
            Assert.DoesNotContain(body.GetVisualAncestors().TakeWhile(a => !ReferenceEquals(a, host)),
                ancestor => ancestor is ScrollViewer);
            Assert.IsType<ListBox>(host.GetVisualDescendants().OfType<ListBox>().Single());
        }, tracker: tracker);
    }

    [Fact]
    public void HidingAnAncestorCancelsTheTabAndRemovesItsContentUntilTheDockIsVisibleAgain()
    {
        TabTracker tracker = new();
        Show((window, host) =>
        {
            host.Open();
            Settle(window);
            var ancestor = Assert.IsType<Border>(window.Content);
            var body = Find<Border>(host, "BottomDockBody");
            var oldContent = Assert.IsType<Border>(body.Child);
            CancellationToken oldLoad = tracker.LastPostsToken;

            ancestor.IsVisible = false;
            Assert.True(host.IsVisible);
            Assert.True(oldLoad.IsCancellationRequested);
            Assert.Null(body.Child);
            Assert.False(oldContent.IsAttachedToVisualTree());
            host.SelectTab("media");
            host.RefreshActiveTab();
            Assert.Equal(new[] { "posts" }, tracker.Activated);
            Assert.False(host.IsTabRealized("media"));

            ancestor.IsVisible = true;
            Settle(window);
            Assert.Equal(new[] { "posts", "media" }, tracker.Activated);
            Assert.Equal(new[] { "posts" }, tracker.Deactivated);
            Assert.Equal("MediaBody", body.Child?.Name);
            Assert.False(tracker.LastMediaToken.IsCancellationRequested);
        }, tracker: tracker);
    }

    [Fact]
    public void ResizingAnOpenDockLeavesItsChromeAndTabPresentationAlone()
    {
        Show((window, host) =>
        {
            host.Open();
            Settle(window);
            Border frame = Find<Border>(host, "BottomDockFrame");
            TextBlock title = Find<TextBlock>(host, "BottomDockTabTitle_posts");
            frame.Background = Brushes.Magenta;
            host.Tabs.Single(tab => tab.Id == "posts").Title = "Updated title";

            host.SetWish(new(DockMode.Pinned, 320));
            Settle(window);
            Assert.Equal(320, host.Plan.Placement.Extent);
            Assert.Same(Brushes.Magenta, frame.Background);
            Assert.Equal("Posts", title.Text);

            host.TabStrip.RefreshText();
            Assert.Equal("Updated title", title.Text);
        });
    }

    [Fact]
    public void ToggleShortcutOpensAndFocusesThenCollapsesAndRestoresFocus()
    {
        Show((window, host) =>
        {
            Button main = Find<Button>(host, "MainButton");
            Assert.True(main.Focus(NavigationMethod.Tab));
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);

            Press(window, Key.B, PhysicalKey.B, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);
            Assert.True(host.IsFocusWithinDock);

            Press(window, Key.B, PhysicalKey.B, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);
            Assert.False(host.IsFocusWithinDock);
            Assert.Same(main, window.FocusManager!.GetFocusedElement());
        });
    }

    [Fact]
    public void MacOsToggleUsesCommandAndIgnoresControlChord()
    {
        Show((window, host) =>
        {
            Press(window, Key.B, PhysicalKey.B, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);

            Press(window, Key.B, PhysicalKey.B, RawInputModifiers.Meta | RawInputModifiers.Shift);
            Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);
            Assert.True(host.IsFocusWithinDock);
            Assert.EndsWith("⇧⌘B", AutomationProperties.GetHelpText(Find<Button>(host, "BottomDockClose")));
        }, macOS: true);
    }

    [Fact]
    public void RebindingUpdatesTheDockHintsAndRoutesOnlyTheEffectiveKeys()
    {
        Show((window, host) =>
        {
            var original = ShortcutService.CurrentSection;
            try
            {
                var close = Find<Button>(host, "BottomDockClose");
                var full = Find<Button>(host, "BottomDockFull");
                Assert.Empty(EffectiveShortcutBindings.Defaults(CommandCatalog.Get(BottomDockHost.ToggleFullCommandId)));
                ShortcutService.Publish(new ShortcutBindingsSection()
                    .Set(BottomDockHost.ToggleCommandId, [ShortcutGesture.Parse("Primary+Shift+F8")])
                    .Set(BottomDockHost.ToggleFullCommandId, [ShortcutGesture.Parse("Primary+Shift+F9")]));
                Assert.Equal(Texts.T("bottomDock.close"), ToolTip.GetTip(close));
                host.Open();
                Assert.Equal(Texts.T("bottomDock.rail") + " · " + CommandCatalog.ShortcutDisplay(BottomDockHost.ToggleCommandId, false),
                    ToolTip.GetTip(close));
                Assert.Equal(Texts.T("bottomDock.full") + " · " + CommandCatalog.ShortcutDisplay(BottomDockHost.ToggleFullCommandId, false),
                    AutomationProperties.GetHelpText(full));

                host.CollapseToRail();
                const RawInputModifiers modifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
                Press(window, Key.B, PhysicalKey.B, modifiers);
                Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);
                Press(window, Key.F8, PhysicalKey.F8, modifiers);
                Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);
                Press(window, Key.F9, PhysicalKey.F9, modifiers);
                Assert.True(host.Plan.IsFull);
                Assert.Equal(Texts.T("bottomDock.full"), ToolTip.GetTip(full));
                Assert.Equal(Texts.T("bottomDock.half") + " · " + CommandCatalog.ShortcutDisplay(BottomDockHost.ToggleFullCommandId, false),
                    ToolTip.GetTip(Find<Button>(host, "BottomDockHalf")));
                Press(window, Key.F9, PhysicalKey.F9, modifiers);
                Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);

                host.CollapseToRail();
                ShortcutService.Publish(new ShortcutBindingsSection().Set(BottomDockHost.ToggleCommandId, []));
                Assert.Equal(Texts.T("bottomDock.close"), ToolTip.GetTip(close));
                Press(window, Key.B, PhysicalKey.B, modifiers);
                Press(window, Key.F8, PhysicalKey.F8, modifiers);
                Assert.True(host.Plan.IsRail);
            }
            finally { ShortcutService.Publish(original); }
        });
    }

    [Fact]
    public void PaletteExecutesBothDockActionsOnlyWhileTheOwnerIsActive()
    {
        Show((window, host) =>
        {
            using CommandRouter router = new(window);
            bool workspaceActive = true;
            host.RegisterCommands(router, () => workspaceActive, "downloads");
            var actions = router.AvailableActions().ToDictionary(action => action.CommandId);
            Assert.True(router.TryExecuteAvailable(actions[BottomDockHost.ToggleCommandId]));
            Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);
            Assert.True(Find<Button>(host, "MainButton").Focus());
            Assert.True(router.TryExecuteAvailable(actions[BottomDockHost.ToggleFullCommandId]));
            Assert.True(host.Plan.IsFull);
            Assert.True(host.IsFocusWithinDock);
            Assert.True(router.TryExecuteAvailable(actions[BottomDockHost.ToggleFullCommandId]));
            Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);

            workspaceActive = false;
            Assert.Empty(router.AvailableActions());
            Assert.False(router.TryExecuteAvailable(actions[BottomDockHost.ToggleCommandId]));
            workspaceActive = true;
            host.Suppressed = true;
            Assert.Empty(router.AvailableActions());
            Assert.False(router.TryExecuteAvailable(actions[BottomDockHost.ToggleFullCommandId]));
        });
    }

    [Fact]
    public void ControlTabCyclesOnlyWhileFocusIsInsideTheDock()
    {
        Show((window, host) =>
        {
            host.Open(focusDock: true);
            Settle(window);
            Assert.Equal("posts", host.ActiveTabId);

            Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control);
            Assert.Equal("media", host.ActiveTabId);
            Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
            Assert.Equal("posts", host.ActiveTabId);

            Button main = Find<Button>(host, "MainButton");
            Assert.True(main.Focus(NavigationMethod.Tab));
            Press(window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control);
            Assert.Equal("posts", host.ActiveTabId);
        });
    }

    [Fact]
    public void GripKeyboardStepsHomeEndAndEnterWithoutTakingMacOsChords()
    {
        Show((window, host) =>
        {
            host.Open();
            Settle(window);
            GridSplitter grip = Find<GridSplitter>(host, "BottomDockGrip");
            Assert.True(grip.IsEffectivelyVisible);
            Assert.True(grip.Focus(NavigationMethod.Tab));

            Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Meta);
            Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Control);
            Assert.Equal(280, host.Wish.Extent);

            Press(window, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(288, host.Wish.Extent);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(280, host.Wish.Extent);
            Press(window, Key.Home, PhysicalKey.Home);
            Assert.Equal(120, host.Wish.Extent);
            Press(window, Key.End, PhysicalKey.End);
            Assert.Equal(host.Plan.Placement.ResizeMaximum, host.Wish.Extent);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(280, host.Wish.Extent);
        }, macOS: true);
    }

    [Fact]
    public void DragBelowHalfMinimumSnapsToRailAndPreservesTheRememberedHeight()
    {
        Show((window, host) =>
        {
            host.SetWish(new DockWish(DockMode.Pinned, 280));
            host.Open();
            Settle(window);
            GridSplitter grip = Find<GridSplitter>(host, "BottomDockGrip");
            Point start = PointInWindow(grip, window);

            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start + new Vector(0, 260), RawInputModifiers.LeftMouseButton);
            Settle(window);
            window.MouseUp(start + new Vector(0, 260), MouseButton.Left);
            Settle(window);

            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);
            Assert.Equal(280, host.Wish.Extent);
        });
    }

    [Fact]
    public void DoubleClickOnGripRestoresTheDefaultHeight()
    {
        Show((window, host) =>
        {
            host.Open();
            Settle(window);
            host.SetWish(new DockWish(DockMode.Pinned, 200));
            Settle(window);
            Assert.Equal(200, host.Plan.Placement.Extent);

            GridSplitter grip = Find<GridSplitter>(host, "BottomDockGrip");
            Point point = PointInWindow(grip, window);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Settle(window);

            Assert.Equal(280, host.Wish.Extent);
        });
    }

    [Fact]
    public void FullIsExplicitOnlyAndNeverReachableByDrag()
    {
        Show((window, host) =>
        {
            host.Open();
            Settle(window);
            Assert.True(Find<GridSplitter>(host, "BottomDockGrip").IsEffectivelyVisible);

            host.ToggleFull();
            Settle(window);
            Assert.True(host.Plan.IsFull);
            Assert.Equal(0, host.Plan.MainHeight);
            Assert.Equal(window.ClientSize.Height, host.Plan.Placement.Extent);
            Assert.False(Find<GridSplitter>(host, "BottomDockGrip").IsEffectivelyVisible);

            host.ToggleFull();
            Settle(window);
            Assert.True(host.Plan.IsPinned);
            Assert.True(Find<GridSplitter>(host, "BottomDockGrip").IsEffectivelyVisible);
        });
    }

    [Fact]
    public void EscapeWalksLightboxPostFullThenFocusAndNeverClosesTheDock()
    {
        bool lightbox = true, openPost = true;
        Show((window, host) =>
        {
            host.TryDismissLightbox = () => { if (lightbox) { lightbox = false; return true; } return false; };
            host.TryDismissOpenPost = () => { if (openPost) { openPost = false; return true; } return false; };
            host.Open(focusDock: true);
            host.ToggleFull();
            Settle(window);
            Assert.True(host.Plan.IsFull);

            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.True(host.Plan.IsFull);
            Assert.False(lightbox);

            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.True(host.Plan.IsFull);
            Assert.False(openPost);

            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.True(host.Plan.IsPinned);

            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(host.IsFocusWithinDock);
            Assert.NotEqual(DockMode.Hidden, host.Plan.Placement.Mode);
        });
    }

    [Fact]
    public void SmallWindowClampsEffectiveHeightWithoutOverwritingTheWish()
    {
        Show((window, host) =>
        {
            host.SetWish(new DockWish(DockMode.Pinned, 400));
            host.Open();
            Settle(window);
            Assert.Equal(400, host.Plan.Placement.Extent);

            Resize(window, 1280, 400);
            Assert.Equal(160, host.Plan.Placement.Extent);
            Assert.Equal(400, host.Wish.Extent);

            GridSplitter grip = Find<GridSplitter>(host, "BottomDockGrip");
            Assert.True(grip.Focus(NavigationMethod.Tab));
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(400, host.Wish.Extent);

            Resize(window, 1440, 720);
            Assert.Equal(400, host.Plan.Placement.Extent);
        });
    }

    [Fact]
    public void CompactOverlayOpensAndDismissesBackToRailAndSignalsOpening()
    {
        int openings = 0;
        Show((window, host) =>
        {
            host.OverlayOpening += () => openings++;
            Resize(window, 800, 600);
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);

            host.Open();
            Settle(window);
            Assert.True(host.Plan.IsOverlay);
            Assert.Equal(1, openings);

            host.DismissOverlay();
            Settle(window);
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);
            Assert.False(host.IsOverlayOpen);
        });
    }

    [Fact]
    public void PerViewStateCapturesModeHeightAndTabAndRestoresThem()
    {
        Show((window, host) =>
        {
            host.Open();
            host.SelectTab("media");
            host.SetWish(new DockWish(DockMode.Pinned, 320));
            Settle(window);

            BottomDockViewState captured = host.CaptureState();
            Assert.Equal(DockMode.Pinned, captured.Mode);
            Assert.Equal(320, captured.Height);
            Assert.Equal("media", captured.ActiveTabId);

            host.ApplyViewDefault(BottomDockViewKind.Gallery);
            Settle(window);
            Assert.Equal(DockMode.Rail, host.Plan.Placement.Mode);

            host.ApplyState(captured);
            Settle(window);
            Assert.Equal(DockMode.Pinned, host.Plan.Placement.Mode);
            Assert.Equal(320, host.Plan.Placement.Extent);
            Assert.Equal("media", host.ActiveTabId);
        });
    }

    [Fact]
    public void DockTextsExistInAllBundledLanguagesAndSwitchLive()
    {
        Show((window, host) =>
        {
            host.Open();
            Settle(window);
            string[] codes = ["en", "de", .. Texts.BundledPackCodes()];
            Assert.Equal(12, codes.Length);
            string[] keys =
            [
                "bottomDock.name", "bottomDock.tabs", "bottomDock.expand", "bottomDock.rail",
                "bottomDock.half", "bottomDock.full", "bottomDock.close", "bottomDock.resize", "bottomDock.resizeHint",
                "command.dock.bottom.toggle-full", "bottomDock.tab.media", "bottomDock.tab.posts",
                "bottomDock.gallery.media.empty", "bottomDock.gallery.posts.empty", "bottomDock.gallery.posts.loading",
                "bottomDock.gallery.posts.failed", "settings.bottomDock.galleryMinPictureHeight",
                "settings.bottomDock.galleryMinPictureHeightHint"
            ];
            foreach (string code in codes)
            {
                Texts.SetLanguage(code);
                Assert.Equal(code, Texts.Language);
                foreach (string key in keys)
                    Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), $"{code}: {key}");
                Assert.Equal(Texts.Own("bottomDock.name"), AutomationProperties.GetName(host.TabStrip));
                Assert.Equal(Texts.Own("bottomDock.rail"), AutomationProperties.GetName(Find<Button>(host, "BottomDockClose")));
            }
        });
    }

    private sealed class TabTracker
    {
        internal int PostsBuilt, MediaBuilt;
        internal readonly List<string> Activated = [];
        internal readonly List<string> Deactivated = [];
        internal CancellationToken LastPostsToken, LastMediaToken;
    }

    private static BottomDockHost BuildHost(TabTracker tracker)
    {
        BottomDockHost host = new();
        host.MainContent = new Border
        {
            Name = "MainArea",
            Child = new Button { Name = "MainButton", Content = "Main", Focusable = true }
        };
        host.SetTabs(new BottomDockTab[]
        {
            new("posts",
                () => { tracker.PostsBuilt++; return new Border { Name = "PostsBody", Child = new ListBox { Name = "PostsList" } }; },
                title: "Posts",
                onActivated: token => { tracker.Activated.Add("posts"); tracker.LastPostsToken = token; },
                onDeactivated: () => tracker.Deactivated.Add("posts")),
            new("media",
                () => { tracker.MediaBuilt++; return new Border { Name = "MediaBody", Child = new Button { Name = "MediaButton", Content = "Media", Focusable = true } }; },
                title: "Media",
                onActivated: token => { tracker.Activated.Add("media"); tracker.LastMediaToken = token; },
                onDeactivated: () => tracker.Deactivated.Add("media")),
        }, "posts");
        return host;
    }

    private static T Find<T>(BottomDockHost host, string name) where T : Control =>
        Assert.Single(host.GetVisualDescendants().OfType<T>(), element => element.Name == name);

    private static Point PointInWindow(Control control, Window window) =>
        control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
        Settle(window);
    }

    private static void Resize(Window window, double width, double height)
    {
        window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Show(Action<Window, BottomDockHost> exercise, bool macOS = false, TabTracker? tracker = null) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: macOS);
            BottomDockHost host = BuildHost(tracker ?? new TabTracker());
            Window window = new() { Content = new Border { Child = host }, Width = 1440, Height = 720 };
            try
            {
                window.Show();
                Settle(window);
                exercise(window, host);
            }
            finally { window.Close(); }
        });
}
