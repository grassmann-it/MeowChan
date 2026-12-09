using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using Semi.Avalonia;
using Ursa.Controls;
using Ursa.Themes.Semi;

namespace MeowChan.DesktopTests;

// The installed toolbar template, original controls, and shared projection.
[Collection("Avalonia global state")]
public sealed class ActionToolBarOverflowContractTests
{
    [Fact]
    public void ZeroActionsCannotExposeOrOpenAnEmptyOverflow() => Run(fixture =>
    {
        Assert.False(fixture.More.IsVisible); // safe even before the first measure
        fixture.Layout();
        fixture.AssertEmpty();
        fixture.More.IsChecked = true; // stale/accessibility activation must also be safe
        fixture.AssertEmpty();
    });

    [Fact]
    public void OneActionRemainsTheSameReachableControlInline() => Run(fixture =>
    {
        Button action = fixture.AddAction();
        int clicks = 0;
        action.Click += (_, _) => clicks++;
        fixture.Layout();
        fixture.AssertEmpty();
        Assert.Same(action, Assert.Single(fixture.Bar.DirectHost!.Children));
        fixture.More.IsChecked = true;
        fixture.AssertEmpty();
        ((IInvokeProvider)new ButtonAutomationPeer(action)).Invoke();
        Assert.Equal(1, clicks);
        Assert.False(fixture.Popup.IsOpen);
    });

    [Fact]
    public void OneDeliberateMenuActionKeepsMoreVisibleEvenWhenItWouldFitInline() => Run(fixture =>
    {
        Button action = fixture.AddAction();
        action.SetValue(ActionToolBar.KeepInOverflowProperty, true);
        fixture.Layout(width: 1280);
        Assert.True(fixture.More.IsVisible);
        Assert.Same(action, Assert.Single(fixture.Bar.OverflowHost!.Children));
        Assert.DoesNotContain(action, fixture.Bar.DirectHost!.Children);
        fixture.More.IsChecked = true;
        Assert.True(fixture.Popup.IsOpen);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLastAutomaticActionUsesTheToolbarAtWideWidths(bool labelPlan) => Run(fixture =>
    {
        if (labelPlan) fixture.Bar.UseLabelPlan(new("FixtureToolbar", [], [], []));
        Button leading = fixture.AddAction();
        ToolBar.SetOverflowMode(leading, OverflowMode.Never);
        Button copy = fixture.AddAction();
        copy.Content = "Copy";
        ToolBar.SetOverflowMode(copy, OverflowMode.AsNeeded);

        fixture.Layout(width: 149);
        Assert.Equal(90 + fixture.Bar.MoreWidth(), fixture.Bar.MeasureMinimumInlineWidth());
        Assert.True(fixture.More.IsVisible);
        Assert.Equal("Copy", Avalonia.Automation.AutomationProperties.GetName(fixture.More));
        Assert.NotEqual(WorkspaceIcons.More, WorkspaceIcons.KeyOf(fixture.More.Content));
        Assert.Same(copy, Assert.Single(fixture.Bar.OverflowHost!.Children));
        Assert.DoesNotContain(copy, fixture.Bar.DirectHost!.Children);

        fixture.Layout(width: 1280);
        fixture.AssertEmpty();
        Assert.Equal(new[] { leading, copy }, fixture.Bar.DirectHost.Children.OfType<Button>());
    });

    [Fact]
    public void TheOverflowToggleDrawsTheSameHorizontalMoreIconAsEveryOtherMoreButton() => Run(fixture =>
    {
        // A4 (P53 polish C, rule 2.3): "…" instead of the template's vertical "⋮".
        fixture.AddAction();
        fixture.Layout();
        Assert.Equal(MeowChan.Desktop.Controls.WorkspaceIcons.More, MeowChan.Desktop.Controls.WorkspaceIcons.KeyOf(fixture.More.Content));
    });

    [Fact]
    public void AnItemUnderMoreIsJudgedByItsInlineWidthEvenWhenItChangesUnderMore() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ActionToolBar bar = new() { Width = 400 };
        Button leading = new() { Width = 160 };
        Button entry = new() { Content = "Action", Classes = { "width-probe" } };
        bar.Styles.Add(new Style(s => s.OfType<Button>().Class("width-probe"))
        {
            Setters = { new Setter(Button.MinWidthProperty, 300d) }
        });
        bar.Styles.Add(new Style(s => s.OfType<Button>().Class("width-probe").Class(ActionToolBarPanel.ReducedPseudoClass))
        {
            Setters = { new Setter(Button.MinWidthProperty, 70d) }
        });
        ToolBar.SetOverflowMode(leading, OverflowMode.Never);
        ToolBar.SetOverflowMode(entry, OverflowMode.AsNeeded);
        bar.Items.Add(leading);
        bar.Items.Add(entry);
        Window window = new() { Width = 640, Height = 240, Content = bar };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Assert.Same(entry, Assert.Single(bar.OverflowHost!.Children));
            Assert.Equal(70, entry.MinWidth);
            Assert.True(bar.More!.IsVisible);

            entry.MinWidth = 350;
            bar.Width = 500;
            ContextGestures.Settle(window);
            Assert.Same(entry, Assert.Single(bar.OverflowHost.Children));

            bar.Width = 560;
            ContextGestures.Settle(window);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.Equal(new[] { leading, entry }, bar.DirectHost!.Children.OfType<Button>());
            Assert.True(entry.Bounds.Width >= 350);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClickingMoreAt1280KeepsTheArrangedActionsWhenTheParentProbesAWiderSlot(bool labelPlan) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ActionToolBar bar = new();
        Button[] actions = Enumerable.Range(1, 6).Select(number => new Button
        {
            Content = $"Action {number}", Width = 200, Height = 32
        }).ToArray();
        foreach (Button action in actions)
        {
            ToolBar.SetOverflowMode(action, OverflowMode.AsNeeded);
            bar.Items.Add(action);
        }
        if (labelPlan) bar.UseLabelPlan(new("FixtureToolbar", [], [], []));
        WideMeasureProbe probe = new() { Child = bar };
        Grid split = new() { ColumnDefinitions = new("440,*"), Children = { probe } };
        Grid.SetColumn(probe, 1);
        Window window = new() { Width = 1280, Height = 240, Content = split };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            Assert.Equal(1280, window.ClientSize.Width, precision: 1);
            Assert.Equal(840, bar.Bounds.Width, precision: 1);
            ActionToolBarPanel inline = Assert.IsType<ActionToolBarPanel>(bar.DirectHost);
            ToggleButton more = Assert.IsType<ToggleButton>(bar.More);
            Panel menu = Assert.IsAssignableFrom<Panel>(bar.OverflowHost);
            Popup popup = Assert.IsAssignableFrom<Panel>(more.Parent).Children.OfType<Popup>().Single();
            Assert.True(more.IsEffectivelyVisible);
            Assert.False(popup.IsOpen);
            Assert.Equal(actions.Take(3), inline.Children.OfType<Button>());
            Assert.Equal(actions.Skip(3), menu.Children.OfType<Button>());
            Rect[] originalBounds = inline.Children.Append(more).Select(BoundsInBar).ToArray();
            int step = bar.SpaceStep;

            ContextGestures.Click(more);
            AssertOpenAndUnchanged();

            // A finite probe can grant the whole window width before the toolbar is arranged back into its column.
            inline.Measure(new Size(window.ClientSize.Width, inline.Bounds.Height));
            AssertOpenAndUnchanged();
            ContextGestures.Settle(window);
            AssertOpenAndUnchanged();

            ContextGestures.KeyStroke(actions[3], Key.Escape, PhysicalKey.Escape);
            Assert.False(popup.IsOpen);
            Assert.Equal(actions.Take(3), inline.Children.OfType<Button>());

            Rect BoundsInBar(Control item) => new(Assert.IsType<Point>(item.TranslatePoint(default, bar)), item.Bounds.Size);

            void AssertOpenAndUnchanged()
            {
                Assert.True(popup.IsOpen);
                Assert.True(menu.IsEffectivelyVisible);
                Assert.False(bar.IsVisualAncestorOf(menu));
                Assert.Equal(step, bar.SpaceStep);
                Assert.Equal(actions.Take(3), inline.Children.OfType<Button>());
                Assert.Equal(actions.Skip(3), menu.Children.OfType<Button>());
                Assert.Equal(originalBounds, inline.Children.Append(more).Select(BoundsInBar));
                Assert.All(inline.Children.Append(more), item =>
                {
                    Rect bounds = BoundsInBar(item);
                    Assert.InRange(bounds.Left, -1, bar.Bounds.Width);
                    Assert.InRange(bounds.Right, bounds.Left, bar.Bounds.Width + 1);
                });
                Assert.All(menu.Children, item => Assert.True(item.IsEffectivelyVisible && item.Bounds.Height > 0));
                Assert.Equal(menu.Children[0].Bounds.X, menu.Children[1].Bounds.X, precision: 1);
                Assert.True(menu.Children[0].Bounds.Bottom <= menu.Children[1].Bounds.Top);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void MoreKeepsItsEntriesUntilTheArrangedSlotCanReturnThemToTheBar() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        ActionToolBar bar = new() { FillAvailableWidth = true, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        Button[] actions = Enumerable.Range(1, 4)
            .Select(i => new Button { Content = $"Action {i}", Width = 100, Height = 32 }).ToArray();
        foreach (Button action in actions)
        {
            ToolBar.SetOverflowMode(action, OverflowMode.AsNeeded);
            bar.Items.Add(action);
        }
        Window window = new() { Width = 320, Height = 240, Content = bar };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            var more = Assert.IsType<ToggleButton>(bar.More);
            Popup popup = Assert.IsAssignableFrom<Panel>(more.Parent).Children.OfType<Popup>().Single();
            var host = bar.DirectHost!;
            var menu = bar.OverflowHost!;
            Control[] inline = host.Children.ToArray(), overflow = menu.Children.ToArray();
            Assert.NotEmpty(overflow);
            List<bool> transitions = [];
            popup.PropertyChanged += (_, e) =>
            {
                if (e.Property == Popup.IsOpenProperty) transitions.Add(popup.IsOpen);
            };

            ContextGestures.Click(more);
            Assert.True(popup.IsOpen);
            Control returning = overflow[0];
            Assert.True(returning.Focus(NavigationMethod.Tab));
            host.Measure(new Size(680, host.Bounds.Height));
            ContextGestures.Settle(window);
            Assert.Equal(new[] { true }, transitions);
            Assert.True(more.IsChecked);
            Assert.Same(more, popup.PlacementTarget);
            Assert.Equal(inline, host.Children);
            Assert.Equal(overflow, menu.Children);
            Assert.Same(returning, window.FocusManager!.GetFocusedElement());

            BooruReviewTestPlatform.Resize(window, 680);
            ContextGestures.Settle(window);
            Assert.Equal(new[] { true }, transitions);
            Assert.Equal(inline, host.Children);
            Assert.Equal(overflow, menu.Children);
            Assert.Same(returning, window.FocusManager.GetFocusedElement());

            ContextGestures.KeyStroke(returning, Key.Escape, PhysicalKey.Escape);
            ContextGestures.Settle(window);
            Assert.Equal(new[] { true, false }, transitions);
            Assert.False(popup.IsOpen);
            Assert.False(more.IsVisible);
            Assert.Empty(menu.Children);
            Assert.Equal(actions, host.Children.OfType<Button>());
            Assert.Same(returning, window.FocusManager.GetFocusedElement());

            int settledFits = host.FitPassCount;
            Rect[] settledSlots = actions.Select(action => action.Bounds).ToArray();
            host.InvalidateMeasure();
            ContextGestures.Settle(window);
            Assert.Equal(settledFits, host.FitPassCount);
            Assert.Equal(settledSlots, actions.Select(action => action.Bounds));

            BooruReviewTestPlatform.Resize(window, 320);
            ContextGestures.Settle(window);
            ContextGestures.Click(more);
            ContextGestures.Click(window, point: new Point(2, window.ClientSize.Height - 2));
            Assert.Equal(new[] { true, false, true, false }, transitions);
            Assert.False(more.IsChecked);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ArrangedSlotDrivesTheFirstFitAndReleasesThePopupProjectionOnClose() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        Button leading = new() { Width = 100 };
        Button following = new() { Width = 100 };
        Button last = new() { Width = 100 };
        Button bookmarks = new() { Content = "Post bookmarks" };
        ToolBar.SetOverflowMode(leading, OverflowMode.Never);
        ToolBar.SetOverflowMode(following, OverflowMode.AsNeeded);
        ToolBar.SetOverflowMode(last, OverflowMode.AsNeeded);
        ToolBar.SetOverflowMode(bookmarks, OverflowMode.Always);
        bookmarks.SetValue(ActionToolBar.KeepInOverflowProperty, true);
        ActionToolBar bar = new() { FillAvailableWidth = true, FitToArrangedWidth = true,
            Items = { leading, following, last, bookmarks } };
        NarrowMeasureProbe probe = new() { Child = bar, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        Window window = new() { Width = 400, Height = 240, Content = probe };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            Assert.Equal(0, probe.FitsBeforeFirstArrange);
            var host = bar.DirectHost!;
            var menu = bar.OverflowHost!;
            var more = Assert.IsType<ToggleButton>(bar.More);
            Popup popup = Assert.IsAssignableFrom<Panel>(more.Parent).Children.OfType<Popup>().Single();
            AssertFitsSlot();
            Assert.Same(bookmarks, Assert.Single(menu.Children));

            ContextGestures.Click(more);
            Assert.True(popup.IsOpen);
            int fits = host.FitPassCount;
            leading.Width = 210;
            ContextGestures.Settle(window);
            Assert.Equal(fits, host.FitPassCount);
            Assert.Same(bookmarks, Assert.Single(menu.Children));
            more.IsChecked = false;
            ContextGestures.Settle(window);
            Assert.False(popup.IsOpen);
            Assert.True(host.FitPassCount > fits);
            Assert.Contains(last, menu.Children);
            AssertFitsSlot();

            ContextGestures.Click(more);
            Assert.True(popup.IsOpen);
            BooruReviewTestPlatform.Resize(window, 540);
            ContextGestures.Settle(window);
            AssertFitsSlot();
            Assert.Same(bookmarks, Assert.Single(menu.Children));
            more.IsChecked = false;
            ContextGestures.Settle(window);
            Assert.Same(bookmarks, Assert.Single(menu.Children));
        }
        finally { window.Close(); }

        void AssertFitsSlot() =>
            Assert.InRange(bar.LabelDecisionWidth, bar.DirectHost!.Bounds.Width - 0.5, bar.DirectHost.Bounds.Width + 0.5);
    });

    [Fact]
    public void MoreKeepsTheRenderedSlotsThroughContentMeasurementAndSmallWidthChanges() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        Border content = new() { Width = 60, Height = 20 };
        Button leading = new() { Content = content };
        Button following = new() { Width = 80 };
        Button overflow = new() { Content = "Overflow" };
        ToolBar.SetOverflowMode(leading, OverflowMode.Never);
        ToolBar.SetOverflowMode(following, OverflowMode.Never);
        ToolBar.SetOverflowMode(overflow, OverflowMode.Always);
        overflow.SetValue(ActionToolBar.KeepInOverflowProperty, true);
        ActionToolBar bar = new() { FillAvailableWidth = true, Items = { leading, following, overflow } };
        Window window = new() { Width = 320, Height = 240, Content = bar };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            var host = bar.DirectHost!;
            var more = Assert.IsType<ToggleButton>(bar.More);
            Popup popup = Assert.IsAssignableFrom<Panel>(more.Parent).Children.OfType<Popup>().Single();
            Rect before = following.Bounds;
            int fits = host.FitPassCount;

            ContextGestures.Click(more);
            content.Width += 50;
            BooruReviewTestPlatform.Resize(window, 320 + ToolbarLabelTiers.OverflowReturnRoom);
            ContextGestures.Settle(window);
            Assert.True(popup.IsOpen);
            Assert.Equal(before, following.Bounds);
            Assert.Equal(fits, host.FitPassCount);

            ContextGestures.Click(more);
            Assert.False(popup.IsOpen);
            Assert.Equal(before, following.Bounds);
            Assert.Equal(fits, host.FitPassCount);

            BooruReviewTestPlatform.Resize(window, 320 + ToolbarLabelTiers.OverflowReturnRoom + 8);
            ContextGestures.Settle(window);
            Assert.True(host.FitPassCount > fits);
            Assert.True(following.Bounds.X > before.X);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AChildThatGrowsBeyondItsCachedInlineWidthMovesIntoMore() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Border content = new() { Width = 60, Height = 20 };
        Button leading = new() { Width = 140 };
        Button action = new() { Content = content };
        ToolBar.SetOverflowMode(leading, OverflowMode.Never);
        ToolBar.SetOverflowMode(action, OverflowMode.AsNeeded);
        ActionToolBar bar = new() { Items = { leading, action } };
        Window window = new() { Width = 360, Height = 240, Content = bar };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Assert.False(bar.More!.IsVisible);
            Assert.Contains(action, bar.DirectHost!.Children);

            content.Width = 320;
            ContextGestures.Settle(window);
            Assert.True(bar.More.IsEffectivelyVisible);
            Assert.Same(action, Assert.Single(bar.OverflowHost!.Children));
            Assert.Same(leading, Assert.Single(bar.DirectHost.Children));

            BooruReviewTestPlatform.Resize(window, 640);
            ContextGestures.Settle(window);
            Assert.Empty(bar.OverflowHost.Children);
            Assert.False(bar.More.IsVisible);
            Assert.Equal(new[] { leading, action }, bar.DirectHost.Children.OfType<Button>());
        }
        finally { window.Close(); }
    });

    [Fact]
    public void HiddenPermissionFilteredAndViewOmittedActionsDoNotCount() => Run(fixture =>
    {
        fixture.AddAction().IsVisible = false; // context/permission filtering owns IsVisible, not IsEnabled
        Button omitted = fixture.AddAction();
        // WorkViewPresenter owns the policy decision; Omitted is its shared
        // projection input (unlike IsVisible it also parks an otherwise visible action).
        ActionToolBar.SetOmitted(omitted, true);
        fixture.Layout();
        fixture.AssertEmpty();
        fixture.More.IsChecked = true;
        fixture.AssertEmpty();
    });

    [Fact]
    public void DisabledExplanatoryActionStaysDiscoverableAccordingToExistingToolbarPolicy() => Run(fixture =>
    {
        // ActionToolBar reparents originals including disabled reasons. Disabled is
        // NOT permission-hidden: the user must still discover why an action is unavailable.
        Button action = fixture.AddAction();
        action.IsEnabled = false;
        ToolTip.SetTip(action, "Select a target first");
        fixture.Layout();
        Assert.True(fixture.Bar.IsVisible);
        fixture.AssertEmpty();
        Assert.Same(action, Assert.Single(fixture.Bar.DirectHost!.Children));
        Assert.False(action.IsEffectivelyEnabled);
        Assert.Equal("Select a target first", ToolTip.GetTip(action));
    });

    [Fact]
    public void RepeatedVisibilityChangesCloseAndRestoreMoreWithTheSameControls() => Run(fixture =>
    {
        Button direct = fixture.AddAction();
        ToolBar.SetOverflowMode(direct, OverflowMode.Never);
        Button filtered = fixture.AddAction();
        Button remaining = fixture.AddAction();
        fixture.Layout();
        ToggleButton more = fixture.More;
        ActionToolBarPanel panel = fixture.Bar.DirectHost!;
        Rect directBounds = direct.Bounds;
        List<bool> visibilityTransitions = [];
        more.PropertyChanged += (_, e) =>
        {
            if (e.Property == Control.IsVisibleProperty) visibilityTransitions.Add(more.IsVisible);
        };
        for (int cycle = 0; cycle < 3; cycle++)
        {
            more.IsChecked = true;
            Assert.True(fixture.Popup.IsOpen);
            filtered.IsVisible = false;
            Assert.False(panel.IsMeasureValid);
            Assert.False(fixture.Popup.IsOpen);
            fixture.Layout();
            fixture.AssertEmpty();
            Assert.Contains(remaining, panel.Children);
            Rect emptyBounds = more.Bounds;
            fixture.Layout();
            Assert.Equal(emptyBounds, more.Bounds);
            filtered.IsVisible = true;
            Assert.False(panel.IsMeasureValid);
            fixture.Layout();
            Assert.True(more.IsVisible);
            Assert.Equal(new[] { filtered, remaining }, fixture.Bar.OverflowHost!.Children.OfType<Button>());
            Assert.Equal(ActionToolBar.OverflowAccessibleName(2), Avalonia.Automation.AutomationProperties.GetName(more));
            Assert.Same(more, fixture.More);
            Assert.Same(panel, fixture.Bar.DirectHost);
            Assert.Equal(directBounds, direct.Bounds);
            Rect visibleBounds = more.Bounds;
            fixture.Layout();
            Assert.Equal(visibleBounds, more.Bounds);
        }
        Assert.Equal(new[] { false, true, false, true, false, true }, visibilityTransitions);
    });

    [Fact]
    public void RemovingAllActionsClosesOverflowWithoutWaitingForLayout() => Run(fixture =>
    {
        fixture.AddAction();
        fixture.AddAction();
        fixture.Layout();
        fixture.More.IsChecked = true;
        Assert.True(fixture.Popup.IsOpen);
        fixture.Bar.Items.Clear();
        fixture.AssertEmpty();
        fixture.Layout();
        fixture.AssertEmpty();
    });

    [Fact]
    public void OmittingOneOfTwoActionsPromotesTheOtherAndRestoresMoreWhenEligibleAgain() => Run(fixture =>
    {
        Button action = fixture.AddAction();
        Button remaining = fixture.AddAction();
        fixture.Layout();
        fixture.More.IsChecked = true;
        ActionToolBar.SetOmitted(action, true);
        Assert.False(fixture.More.IsVisible);
        Assert.False(fixture.Popup.IsOpen);
        fixture.Layout();
        fixture.AssertEmpty();
        Assert.Contains(remaining, fixture.Bar.DirectHost!.Children);
        ActionToolBar.SetOmitted(action, false);
        fixture.Layout();
        Assert.True(fixture.More.IsVisible);
        Assert.Equal(new[] { action, remaining }, fixture.Bar.OverflowHost!.Children.OfType<Button>());
    });

    [Fact]
    public void ChangingOverflowModeRemeasuresProjectionAtUnchangedWidth() => Run(fixture =>
    {
        Button action = fixture.AddAction();
        Button remaining = fixture.AddAction();
        fixture.Layout();
        Assert.True(fixture.More.IsVisible);
        ToolBar.SetOverflowMode(action, OverflowMode.AsNeeded);
        Assert.False(fixture.Bar.DirectHost!.IsMeasureValid);
        fixture.Layout();
        fixture.AssertEmpty();
        Assert.Contains(action, fixture.Bar.DirectHost.Children);
        Assert.Contains(remaining, fixture.Bar.DirectHost.Children);
        ToolBar.SetOverflowMode(action, OverflowMode.Always);
        Assert.False(fixture.Bar.DirectHost.IsMeasureValid);
        fixture.Layout();
        Assert.True(fixture.More.IsVisible);
        Assert.Equal(new[] { action, remaining }, fixture.Bar.OverflowHost!.Children.OfType<Button>());
    });

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void PanelSlotsSurroundActionsAndMoreStaysBeforeViewOptions(int width) => Run(fixture =>
    {
        Button right = fixture.AddAction();
        ActionToolBar.SetPanelSlot(right, ToolBarPanelSlot.Right);
        ActionToolBar.SetOmitted(right, true);
        Button primary = fixture.AddAction();
        ToolBar.SetOverflowMode(primary, OverflowMode.Never);
        fixture.AddAction();
        Button columns = fixture.AddAction();
        ActionToolBar.SetEnd(columns, true);
        ActionToolBar.SetGroup(columns, 1);
        ToolBar.SetOverflowMode(columns, OverflowMode.Never);
        Button left = fixture.AddAction();
        ActionToolBar.SetPanelSlot(left, ToolBarPanelSlot.Left);
        fixture.AddAction();
        fixture.Layout(width);

        Rect Bounds(Control item) => new(item.TranslatePoint(default, fixture.Bar)!.Value, item.Bounds.Size);
        Assert.True(Bounds(left).Right <= Bounds(primary).Left);
        Assert.True(Bounds(primary).Right <= Bounds(fixture.More).Left);
        Assert.True(Bounds(fixture.More).Right <= Bounds(columns).Left);
        Assert.True(Bounds(columns).Right <= Bounds(right).Left);
        Assert.Equal(width, Bounds(right).Right, precision: 1);
        Assert.Equal(2, fixture.Bar.OverflowHost!.Children.Count);

        fixture.Bar.Items.Remove(right);
        fixture.Bar.Items.Insert(0, right);
        fixture.Layout(width);
        Assert.Equal(width, Bounds(right).Right, precision: 1);
        Assert.Same(right, fixture.Bar.DirectHost!.Children[^1]);
    });

    private static void Run(Action<Fixture> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        Application app = new() { RequestedThemeVariant = ThemeVariant.Dark };
        AvaloniaLocator.CurrentMutable.Bind<Application>().ToConstant(app);
        app.Styles.Add(new SemiTheme());
        app.Styles.Add(new UrsaSemiTheme());
        using Fixture fixture = new(app);
        test(fixture);
    });

    private sealed class WideMeasureProbe : Decorator
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            Child!.Measure(availableSize.WithWidth(1280));
            return Child.DesiredSize;
        }
    }

    private sealed class NarrowMeasureProbe : Decorator
    {
        internal int? FitsBeforeFirstArrange { get; private set; }

        protected override Size MeasureOverride(Size availableSize)
        {
            Child!.Measure(availableSize.WithWidth(180));
            return Child.DesiredSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            FitsBeforeFirstArrange ??= ((ActionToolBar)Child!).DirectHost!.FitPassCount;
            return base.ArrangeOverride(finalSize);
        }
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly ActionToolBar Bar = new();
        private readonly Root _root;
        internal ToggleButton More => Bar.More!;
        internal Popup Popup => ((Panel)More.Parent!).Children.OfType<Popup>().Single();

        internal Fixture(Application app)
        {
            _root = new Root { Child = Bar };
            Bar.Theme = (ControlTheme)app.FindResource(typeof(ToolBar))!;
            Bar.ApplyStyling();
            Bar.ApplyTemplate();
            Realize();
        }

        internal Button AddAction()
        {
            Button action = new() { Width = 90, Height = 32 };
            ToolBar.SetOverflowMode(action, OverflowMode.Always);
            Bar.Items.Add(action);
            return action;
        }

        private void Realize()
        {
            for (int pass = 0; pass < 5; pass++)
                foreach (Control control in Bar.GetVisualDescendants().OfType<Control>().ToArray())
                {
                    control.ApplyStyling();
                    if (control is TemplatedControl templated) templated.ApplyTemplate();
                    if (control is ItemsPresenter presenter) presenter.ApplyTemplate();
                }
        }

        internal void Layout(int width = 600)
        {
            Realize();
            for (int pass = 0; pass < 6; pass++)
            {
                // As in ActionToolBarRenderedStretchTests, the logical root has no
                // native layout manager. Invalidation contracts are asserted before
                // driving these explicit passes through the installed template.
                _root.InvalidateMeasure();
                Bar.InvalidateMeasure();
                foreach (Control control in Bar.GetVisualDescendants().OfType<Control>()) control.InvalidateMeasure();
                _root.Measure(new Size(width, 32));
                More.ApplyStyling();
                _root.Arrange(new Rect(0, 0, width, 32));
            }
        }

        internal void AssertEmpty()
        {
            Assert.False(More.IsVisible);
            Assert.NotEqual(true, More.IsChecked);
            Assert.False(Popup.IsOpen);
            Assert.DoesNotContain(Bar.OverflowHost!.Children, item => item.IsVisible);
        }

        public void Dispose()
        {
            More.IsChecked = false;
            Popup.IsOpen = false;
            _root.Child = null;
        }
    }

    private sealed class Root : Decorator, Avalonia.LogicalTree.ILogicalRoot;
}
