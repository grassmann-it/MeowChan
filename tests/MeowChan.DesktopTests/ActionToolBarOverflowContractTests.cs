using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using Semi.Avalonia;
using Ursa.Controls;
using Ursa.Themes.Semi;

namespace MeowChan.DesktopTests;

// The installed toolbar template, original controls, and shared projection. Windowless
// layout tests: Popup.IsOpen verifies the real template binding, not native input.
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
    public void TheOverflowToggleDrawsTheSameHorizontalMoreIconAsEveryOtherMoreButton() => Run(fixture =>
    {
        // A4 (P53 polish C, rule 2.3): "…" instead of the template's vertical "⋮".
        fixture.AddAction();
        fixture.Layout();
        Assert.Equal(MeowChan.Desktop.Controls.WorkspaceIcons.More, MeowChan.Desktop.Controls.WorkspaceIcons.KeyOf(fixture.More.Content));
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
