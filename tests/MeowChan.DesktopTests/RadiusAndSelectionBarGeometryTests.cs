using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

/// <summary>
/// Fable P5 + P6: live layout, keyboard focus and accessibility checks for the unified 3-DIP selection bars
/// and single Workspace.Shape.Radius.* family (0 / 2 / 4 / 6 / 8 / Pill, dialog section cards at 8).
/// </summary>
[Collection("Avalonia global state")]
public sealed class RadiusAndSelectionBarGeometryTests
{
    [Theory, InlineData(false), InlineData(true)]
    public void SelectionBarsUseRoleThicknessAndReserveRoomWithoutShiftingContent(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;

        (ListBox List, ListBoxItem First, TextBlock Label) MakeList(string? cssClass = null, string? name = null)
        {
            TextBlock label = new() { Text = "Item" };
            ListBoxItem first = new() { Content = label };
            ListBoxItem second = new() { Content = new TextBlock { Text = "Other" } };
            ListBox list = new() { Items = { first, second }, SelectedIndex = 1 };
            if (cssClass != null) list.Classes.Add(cssClass);
            if (name != null) list.Name = name;
            return (list, first, label);
        }

        var plain = MakeList();
        var selectionBar = MakeList("workspace-selection-bar");
        var tagging = MakeList("tagging-table");
        var recentPosts = MakeList("inspector-recent-posts");
        var groups = MakeList(name: "Groups");

        TextBlock navLabel = new() { Text = "Archive" };
        Button nav = new() { Classes = { "nav" }, Content = navLabel };
        TextBlock sourceLabel = new() { Text = "Source" };
        Button sourceCard = new() { Classes = { "source-card" }, Content = sourceLabel };
        Border activeCard = new() { Classes = { "workspace-card", "workspace-card-active" }, Child = new TextBlock { Text = "Active card" } };

        TabItem firstTab = new() { Header = "Info", Content = new TextBlock { Text = "Info body" } };
        TabItem secondTab = new() { Header = "Tags", Content = new TextBlock { Text = "Tags body" } };
        TabControl tabs = new() { Items = { firstTab, secondTab }, SelectedIndex = 1 };

        BottomDockHost dock = new() { Height = 120, MainContent = new Border() };
        dock.SetTabs(
        [
            new("posts", () => new Border(), title: "Posts"),
            new("media", () => new Border(), title: "Media")
        ], "posts");

        Window window = new()
        {
            Width = 640,
            Height = 900,
            RequestedThemeVariant = ThemeRuntime.Variant(theme),
            Classes = { MotionPolicy.OffClass },
            Content = new StackPanel
            {
                Spacing = 4,
                Children = { plain.List, selectionBar.List, tagging.List, recentPosts.List, groups.List, nav, sourceCard, activeCard, tabs, dock }
            }
        };
        try
        {
            window.Show();
            dock.Open();
            Settle(window);

            Color accent = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Accent"));
            Thickness bottom = Assert.IsType<Thickness>(window.FindResource(window.ActualThemeVariant, DesignTokenKeys.AccentSelectionBarBottom));
            Assert.Equal(new Thickness(0, 0, 0, 2), bottom);

            // Lists with leading selection bars: 3 DIP bar reserved transparently at rest, 12 DIP total start inset, zero shift on select.
            foreach (var (list, item, label, checkTwelveInset) in new[]
            {
                (plain.List, plain.First, plain.Label, true),
                (tagging.List, tagging.First, tagging.Label, true),
                (recentPosts.List, recentPosts.First, recentPosts.Label, true),
                (groups.List, groups.First, groups.Label, true)
            })
            {
                Assert.Equal(new Thickness(3, 0, 0, 0), item.BorderThickness);
                Assert.Equal(0, ColorOf(item.BorderBrush).A);
                if (checkTwelveInset)
                    Assert.Equal(WorkspaceMetrics.Space12, item.BorderThickness.Left + item.Padding.Left, precision: 2);
                Point rest = Origin(label, item);

                list.SelectedIndex = 0;
                Settle(window);

                Assert.Equal(new Thickness(3, 0, 0, 0), item.BorderThickness);
                Assert.Equal(accent, ColorOf(item.BorderBrush));
                Point selected = Origin(label, item);
                Assert.Equal(rest.X, selected.X, precision: 2);
                Assert.Equal(rest.Y, selected.Y, precision: 2);
            }

            // workspace-selection-bar draws its 3 DIP leading bar on PART_ContentPresenter without shifting content.
            ContentPresenter barPresenter = Part<ContentPresenter>(selectionBar.First, "PART_ContentPresenter");
            Assert.Equal(new Thickness(3, 0, 0, 0), barPresenter.BorderThickness);
            Assert.Equal(0, ColorOf(barPresenter.BorderBrush).A);
            Point barRest = Origin(selectionBar.Label, selectionBar.First);
            selectionBar.List.SelectedIndex = 0;
            Settle(window);
            Assert.Equal(new Thickness(3, 0, 0, 0), barPresenter.BorderThickness);
            Assert.Equal(accent, ColorOf(barPresenter.BorderBrush));
            Point barSelected = Origin(selectionBar.Label, selectionBar.First);
            Assert.Equal(barRest.X, barSelected.X, precision: 2);
            Assert.Equal(barRest.Y, barSelected.Y, precision: 2);

            // Footer buttons reserve their two-DIP selection edge and only change its brush.
            Assert.Equal(bottom, nav.BorderThickness);
            Assert.Equal(0, ColorOf(nav.BorderBrush).A);
            Point navRest = Origin(navLabel, nav);
            nav.Classes.Add("selected");
            Settle(window);
            Assert.Equal(bottom, nav.BorderThickness);
            Assert.Equal(accent, ColorOf(nav.BorderBrush));
            Point navSelected = Origin(navLabel, nav);
            Assert.Equal(navRest.X, navSelected.X, precision: 2);
            Assert.Equal(navRest.Y, navSelected.Y, precision: 2);

            // Button.source-card reserves its 3 DIP start bar transparently at rest: zero shift on selection.
            Assert.Equal(new Thickness(3, 0, 0, 0), sourceCard.BorderThickness);
            Assert.Equal(0, ColorOf(sourceCard.BorderBrush).A);
            Point sourceRest = Origin(sourceLabel, sourceCard);
            sourceCard.Classes.Add("selected");
            Settle(window);
            Assert.Equal(new Thickness(3, 0, 0, 0), sourceCard.BorderThickness);
            Assert.Equal(accent, ColorOf(sourceCard.BorderBrush));
            Point sourceSelected = Origin(sourceLabel, sourceCard);
            Assert.Equal(sourceRest.X, sourceSelected.X, precision: 2);
            Assert.Equal(sourceRest.Y, sourceSelected.Y, precision: 2);

            // Active workspace card carries the 3,1,1,1 CardThickness token.
            Assert.Equal(new Thickness(3, 1, 1, 1), activeCard.BorderThickness);
            Assert.Equal(accent, ColorOf(activeCard.BorderBrush));

            // TabItem reserves its bottom edge transparently at rest: zero vertical shift on selection.
            Border tabRoot = Part<Border>(firstTab, "PART_RootBorder");
            ContentPresenter tabHeader = Part<ContentPresenter>(firstTab, "PART_HeaderPresenter");
            Assert.Equal(bottom, tabRoot.BorderThickness);
            Assert.Equal(0, ColorOf(tabRoot.BorderBrush).A);
            double tabRestY = Origin(tabHeader, firstTab).Y;
            double tabRestHeight = firstTab.Bounds.Height;
            tabs.SelectedIndex = 0;
            Settle(window);
            Assert.Equal(bottom, tabRoot.BorderThickness);
            Assert.Equal(accent, ColorOf(tabRoot.BorderBrush));
            Assert.Equal(tabRestY, Origin(tabHeader, firstTab).Y, precision: 2);
            Assert.Equal(tabRestHeight, firstTab.Bounds.Height, precision: 2);

            // BottomDockTabStrip reserves 3 DIP indicator height via Opacity (0/1) so switching tabs never shifts titles vertically.
            Border postsIndicator = ByName<Border>(dock, "BottomDockTabIndicator_posts");
            Border mediaIndicator = ByName<Border>(dock, "BottomDockTabIndicator_media");
            TextBlock postsTitle = ByName<TextBlock>(dock, "BottomDockTabTitle_posts");
            TextBlock mediaTitle = ByName<TextBlock>(dock, "BottomDockTabTitle_media");
            Assert.True(postsIndicator.IsVisible && mediaIndicator.IsVisible);
            Assert.Equal(3d, postsIndicator.Bounds.Height, precision: 2);
            Assert.Equal(3d, mediaIndicator.Bounds.Height, precision: 2);
            Assert.Equal(1d, postsIndicator.Opacity, precision: 2);
            Assert.Equal(0d, mediaIndicator.Opacity, precision: 2);
            double postsYBefore = Origin(postsTitle, dock.TabStrip).Y;
            double mediaYBefore = Origin(mediaTitle, dock.TabStrip).Y;

            dock.SelectTab("media");
            Settle(window);

            Assert.Equal(3d, postsIndicator.Bounds.Height, precision: 2);
            Assert.Equal(3d, mediaIndicator.Bounds.Height, precision: 2);
            Assert.Equal(0d, postsIndicator.Opacity, precision: 2);
            Assert.Equal(1d, mediaIndicator.Opacity, precision: 2);
            Assert.Equal(postsYBefore, Origin(postsTitle, dock.TabStrip).Y, precision: 2);
            Assert.Equal(mediaYBefore, Origin(mediaTitle, dock.TabStrip).Y, precision: 2);
        }
        finally { window.Close(); }
    });

    [Theory, InlineData(false), InlineData(true)]
    public void SingleRadiusFamilyAppliesAcrossRolesAndDialogCardsKeepEight(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;

        Button windowCaption = new() { Classes = { "window-caption" }, Content = "X" };
        Border selectionRing = new() { Classes = { "tile-selection-ring" }, Width = 40, Height = 40 };
        Border thumbPlaceholder = new() { Classes = { "workspace-thumb-placeholder" }, Width = 24, Height = 24 };
        Border keyBadge = new() { Classes = { "chip-badge", "chip-key" }, Child = new TextBlock { Classes = { "chip-label" }, Text = "1" } };
        Button standardButton = new() { Content = "Apply" };
        ComboBox combo = new() { Items = { "One" }, SelectedIndex = 0 };
        Border card = new() { Classes = { "workspace-card" }, Child = new TextBlock { Text = "Card" } };
        Border dialogBanner = new() { Classes = { "dialog-banner" }, Child = new TextBlock { Text = "Notice" } };
        Border dialogSectionCard = new() { Classes = { "dialog-section-card" }, Child = new TextBlock { Text = "Section" } };
        Border overlay = new() { Classes = { "workspace-overlay" }, Child = new TextBlock { Text = "Overlay" } };

        Button chip = WorkspaceChips.MarkOwn(new Button { Content = "Chip" });
        Button compactChip = WorkspaceChips.MarkOwn(new Button { Content = "Mini" }, compact: true);
        Button tagPill = WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(new Button { Content = "Tag" }));
        Border statusPill = new() { Classes = { "status-pill" }, Child = new TextBlock { Text = "Ready" } };
        Border workspaceStatusChip = new() { Classes = { "workspace-status-chip" }, Child = new TextBlock { Text = "Idle" } };
        ToggleButton tileFavorite = new() { Classes = { "tile-favorite" }, IsChecked = true };

        Button joinedTag = WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(new Button { Content = "Assigned" }), WorkspaceChips.TagPillAssigned);
        joinedTag.Classes.Add("tag-pill-joined");
        Button joinedRemove = new() { Classes = { "icon-square", "tag-pill-remove", WorkspaceChips.TagPillAssigned }, Content = "x" };
        Grid joinedPair = WorkspaceChips.JoinTagPill(joinedTag, joinedRemove);

        Button splitMain = new() { Classes = { "split-main" }, Content = "Slideshow" };
        Button splitMenu = new() { Classes = { "split-menu" }, Content = "v" };
        StackPanel splitPair = new() { Orientation = Orientation.Horizontal, Spacing = 0, Children = { splitMain, splitMenu } };

        Window window = new()
        {
            Width = 640,
            Height = 900,
            RequestedThemeVariant = ThemeRuntime.Variant(theme),
            Classes = { MotionPolicy.OffClass },
            Content = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    windowCaption, selectionRing, thumbPlaceholder, keyBadge,
                    standardButton, combo, card, dialogBanner, dialogSectionCard, overlay,
                    chip, compactChip, tagPill, statusPill, workspaceStatusChip, tileFavorite,
                    joinedPair, splitPair
                }
            }
        };
        try
        {
            window.Show();
            Settle(window);

            // The built-in roles are square, and capsules still match the controls' dimensions.
            Assert.Equal(new CornerRadius(0), windowCaption.CornerRadius);
            Assert.Equal(new CornerRadius(0), selectionRing.CornerRadius);
            Assert.Equal(new CornerRadius(0), thumbPlaceholder.CornerRadius);
            Assert.Equal(new CornerRadius(0), keyBadge.CornerRadius);
            Assert.Equal(new CornerRadius(0), standardButton.CornerRadius);
            Assert.Equal(new CornerRadius(0), combo.CornerRadius);
            Assert.Equal(new CornerRadius(0), card.CornerRadius);
            Assert.Equal(new CornerRadius(0), dialogBanner.CornerRadius);
            Assert.Equal(new CornerRadius(0), dialogSectionCard.CornerRadius);
            Assert.Equal(new CornerRadius(0), overlay.CornerRadius);

            // Chips, pills and circular icon buttons take their radius from their bounds and border.
            Assert.Equal(Capsule(chip), chip.CornerRadius);
            Assert.Equal(Capsule(compactChip), compactChip.CornerRadius);
            Assert.Equal(Capsule(tagPill), tagPill.CornerRadius);
            Assert.Equal(Capsule(statusPill), statusPill.CornerRadius);
            Assert.Equal(Capsule(workspaceStatusChip), workspaceStatusChip.CornerRadius);
            Assert.Equal(Capsule(tileFavorite), tileFavorite.CornerRadius);

            // Joined tag pill and split button keep flush zero inner seams and exact horizontal contact.
            Assert.Equal(new CornerRadius((joinedTag.Bounds.Height - 1) / 2, 0, 0, (joinedTag.Bounds.Height - 1) / 2), joinedTag.CornerRadius);
            Assert.Equal(new CornerRadius(0, (joinedRemove.Bounds.Height - 1) / 2, (joinedRemove.Bounds.Height - 1) / 2, 0), joinedRemove.CornerRadius);
            Assert.Equal(Origin(joinedTag, joinedPair).X + joinedTag.Bounds.Width, Origin(joinedRemove, joinedPair).X, precision: 2);
            Assert.Equal(new CornerRadius(0), splitMain.CornerRadius);
            Assert.Equal(new CornerRadius(0), splitMenu.CornerRadius);

            // Publish a rounded test palette to keep exercising live updates of all derived roles.
            foreach ((int percent, double micro, double ctrl, double crd, double ovl) in new[] { (0, 0d, 0d, 0d, 0d), (150, 3d, 6d, 9d, 12d) })
            {
                PublishShape(window, theme, percent);
                Settle(window);

                Assert.Equal(new CornerRadius(0), windowCaption.CornerRadius);
                Assert.Equal(new CornerRadius(0), selectionRing.CornerRadius);
                Assert.Equal(new CornerRadius(micro), thumbPlaceholder.CornerRadius);
                Assert.Equal(new CornerRadius(micro), keyBadge.CornerRadius);
                Assert.Equal(new CornerRadius(ctrl), standardButton.CornerRadius);
                Assert.Equal(new CornerRadius(ctrl), combo.CornerRadius);
                Assert.Equal(new CornerRadius(crd), card.CornerRadius);
                Assert.Equal(new CornerRadius(crd), dialogBanner.CornerRadius);
                Assert.Equal(new CornerRadius(ovl), dialogSectionCard.CornerRadius);
                Assert.Equal(new CornerRadius(ovl), overlay.CornerRadius);
                Assert.Equal(new CornerRadius(ctrl, 0, 0, ctrl), splitMain.CornerRadius);
                Assert.Equal(new CornerRadius(0, ctrl, ctrl, 0), splitMenu.CornerRadius);
                Assert.Equal(Capsule(chip), chip.CornerRadius);
                Assert.Equal(Capsule(tagPill), tagPill.CornerRadius);
                Assert.Equal(Capsule(statusPill), statusPill.CornerRadius);
                Assert.Equal(Capsule(tileFavorite), tileFavorite.CornerRadius);
                Assert.Equal(new CornerRadius((joinedTag.Bounds.Height - 1) / 2, 0, 0, (joinedTag.Bounds.Height - 1) / 2), joinedTag.CornerRadius);
                Assert.Equal(new CornerRadius(0, (joinedRemove.Bounds.Height - 1) / 2, (joinedRemove.Bounds.Height - 1) / 2, 0), joinedRemove.CornerRadius);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void KeyboardFocusRingFollowsPillSplitAndListRadiiWithoutShiftingBoundsAndPreservesAccessibility() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        WorkspaceFocusInput.Install();

        Button lead = new() { Content = "Lead" };
        Button tagPill = WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(new Button { Content = "Tag" }));
        AutomationProperties.SetName(tagPill, "Tag pill");

        Button splitMain = new() { Classes = { "split-main" }, Content = "Slideshow" };
        AutomationProperties.SetName(splitMain, "Slideshow");
        Button splitMenu = new() { Classes = { "split-menu" }, Content = "v" };
        AutomationProperties.SetName(splitMenu, "Slideshow options");

        Button nav = new() { Classes = { "nav", "selected" }, Content = "Archive" };
        AutomationProperties.SetName(nav, "Archive");

        ListBoxItem row = new() { Content = new TextBlock { Text = "Row 1" } };
        AutomationProperties.SetName(row, "Row 1");
        ListBox list = new() { Items = { row }, SelectedIndex = 0 };

        TabItem tab = new() { Header = "Details", Content = new TextBlock { Text = "Body" } };
        AutomationProperties.SetName(tab, "Details");
        TabControl tabs = new() { Items = { tab }, SelectedIndex = 0 };

        Window window = new()
        {
            Width = 520,
            Height = 480,
            Classes = { MotionPolicy.OffClass },
            Content = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    lead,
                    tagPill,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, Children = { splitMain, splitMenu } },
                    nav,
                    list,
                    tabs
                }
            }
        };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);

            // Real Tab traversal reaches pill chip, split main, split menu and nav button in order.
            Assert.True(lead.Focus());
            foreach ((Control expected, CornerRadius expectedRadius, string expectedName) in new (Control, CornerRadius, string)[]
            {
                (tagPill, Capsule(tagPill), "Tag pill"),
                (splitMain, new CornerRadius(0), "Slideshow"),
                (splitMenu, new CornerRadius(0), "Slideshow options"),
                (nav, new CornerRadius(0), "Archive")
            })
            {
                Rect before = expected.Bounds;
                Tab(window);
                Assert.True(expected.IsFocused, expectedName + " was not reached by Tab.");
                Assert.Contains(":focus-visible", expected.Classes);
                Assert.Equal(before, expected.Bounds);
                Assert.True(expected.Bounds.Height >= DesignTokenBounds.MinimumHitTargetDip,
                    $"{expectedName} height {expected.Bounds.Height} fell below minimum hit target {DesignTokenBounds.MinimumHitTargetDip}.");
                Assert.Equal(expectedName, AutomationProperties.GetName(expected));
                AssertFocusRing(window, expected, expectedRadius);
            }

            // Keyboard focus on selection-bar ListBoxItem and TabItem attaches the focus ring matching their radii without shifting bounds.
            foreach ((TemplatedControl target, CornerRadius expectedRadius, string expectedName) in new (TemplatedControl, CornerRadius, string)[]
            {
                (row, new CornerRadius(0), "Row 1"),
                (tab, new CornerRadius(0), "Details")
            })
            {
                Rect before = target.Bounds;
                Assert.True(target.Focus(NavigationMethod.Tab), expectedName + " refused keyboard focus.");
                ContextGestures.Settle(window);
                Assert.True(target.IsFocused);
                Assert.Contains(":focus-visible", target.Classes);
                Assert.Equal(before, target.Bounds);
                Assert.True(target.Bounds.Height >= DesignTokenBounds.MinimumHitTargetDip);
                Assert.Equal(expectedName, AutomationProperties.GetName(target));
                AssertFocusRing(window, target, expectedRadius);
            }
        }
        finally { window.Close(); }
    });

    private static CornerRadius Capsule(Control control)
    {
        double stroke = control.GetValue(Border.BorderThicknessProperty).Top;
        return new CornerRadius((Math.Min(control.Bounds.Width, control.Bounds.Height) - stroke) / 2);
    }

    private static void AssertFocusRing(Window window, Control target, CornerRadius expectedRadius)
    {
        WorkspaceFocusRing ring = Assert.Single(window.GetVisualDescendants().OfType<WorkspaceFocusRing>().Where(r => r.IsEffectivelyVisible));
        Visual adorned = Assert.IsAssignableFrom<Visual>(AdornerLayer.GetAdornedElement(ring));
        Assert.Contains(target, adorned.GetSelfAndVisualAncestors());
        Thickness focusThickness = Assert.IsType<Thickness>(window.FindResource(window.ActualThemeVariant, "Workspace.FocusRing.InsetThickness"));
        Assert.Equal(new Thickness(2), focusThickness);
        Assert.Equal(focusThickness, ring.BorderThickness);
        Assert.Equal(expectedRadius, ring.CornerRadius);
        Assert.False(ring.IsHitTestVisible);
    }

    private static void PublishShape(Window window, ThemeTokenTheme theme, int shapePercent)
    {
        Config config = new() { PersonalAppearance = new() { ShapePercent = shapePercent } };
        ResolvedDesignTokens tokens = ThemeTokenResolver.Resolve(null, theme, config.PersonalDesignTokens).Tokens!;
        double scale = tokens.Shape.Scale;
        tokens = tokens with { Shape = tokens.Shape with
        {
            MicroDip = 2 * scale, ControlDip = 4 * scale, CardDip = 6 * scale, OverlayDip = 8 * scale
        } };
        ResourceDictionary resources = new();
        DesignTokenRuntime.WriteResources(resources, tokens);
        foreach ((object key, object? value) in resources)
            window.Resources[key] = value;
    }

    private static Point Origin(Visual visual, Visual relativeTo) =>
        Assert.IsType<Point>(visual.TranslatePoint(default, relativeTo));

    private static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static T Part<T>(Control control, string name) where T : Control =>
        Assert.Single(control.GetVisualDescendants().OfType<T>(), part => part.Name == name);

    private static T ByName<T>(Visual root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), element => element.Name == name);

    private static void Tab(Window window)
    {
        TopLevel root = window.FocusManager?.GetFocusedElement() is Visual focused ? TopLevel.GetTopLevel(focused) ?? window : window;
        root.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        ContextGestures.Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
