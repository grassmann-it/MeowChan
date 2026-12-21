using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// Toolbar UX review 15.11.2026: flat bar items with an 8-dip gap owned by ActionToolBarPanel, 16 with the group line between groups, the
/// List/Table toggle as the one joined segment pair, no local margin patches. The look is the toolbar smokes'; here the contract of the
/// tokens, the XAML and the styles.
/// </summary>
[Collection("Avalonia global state")]
public sealed class ToolbarGapPatternTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string Root(string path, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));

    private static XElement Toolbar(string file, string name) => XDocument.Load(Root(file)).Descendants()
        .Single(element => element.Name.LocalName == "ActionToolBar" && (string?)element.Attribute(X + "Name") == name);

    private static XElement[] Items(XElement toolbar) => toolbar.Elements().Where(element => !element.Name.LocalName.Contains('.')).ToArray();

    private static string? Attribute(XElement element, string localName) =>
        element.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == localName)?.Value;

    internal static void AssertJoinedToggleClasses(IEnumerable<string> classes, string edge)
    {
        Assert.Contains("toolbar-toggle", classes);
        Assert.Contains("segment", classes);
        Assert.Equal(edge, Assert.Single(classes, name => name is "segment-first" or "segment-last" or "segment-single"));
    }

    [Fact]
    public void TheBarTokensAreThePanelsGaps()
    {
        string styles = File.ReadAllText(Root("Desktop/WorkspaceStyles.axaml"));
        Assert.Contains($"<x:Double x:Key=\"Workspace.Space.BarGap\">{ActionToolBarPanel.ItemGap}</x:Double>", styles);
        Assert.Contains($"<x:Double x:Key=\"Workspace.Space.BarGroupGap\">{ActionToolBarPanel.GroupGap}</x:Double>", styles);
    }

    [Fact]
    public void TheArchiveResultsBarKeepsPrimaryActionsLeftAndPresentationControlsJoinedOnTheRight() => ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
    {
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        try
        {
            ActionToolBar bar = page.FindControl<ActionToolBar>("ArchiveResultActions")!;
            Control[] items = bar.Items.Cast<Control>().ToArray();
            Assert.Equal(["ArchiveResultsGallery", "ArchiveResultsOpenInMedia", "ArchiveFavoritesOverview",
                "ArchiveResultsExport", "ArchiveSavedSearches", "ArchiveReaderGroups", "ArchiveThreadColumnsButton"],
                items.Select(item => item.Name));
            Assert.Equal([1, 1, 1, 2, 2, 2, 3], items.Select(ActionToolBar.GetGroup));
            Assert.Same(items[^1], Assert.Single(items.Where(ActionToolBar.GetEnd)));
            Assert.NotNull(page.FindControl<Button>("ArchivePageMenu"));
            Assert.Contains(page.PostBookmarksButton, page.FindControl<ActionToolBar>("ReaderToolbar")!.Items);
        }
        finally { page.EndLifetime(); }
    });

    [Fact]
    public void TheArchiveMenuUsesExclusiveViewChoicesAndSavesTheSetting() => ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
    {
        ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
        try
        {
            string? saved = null;
            page.SaveViewPreferencesAsync = (layout, _) => { saved = layout; return Task.CompletedTask; };
            MenuItem Choice(string layout)
            {
                ContextMenu menu = Assert.IsType<ContextMenu>(page.BuildArchivePageMenu());
                Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "post-bookmarks.open-manager"));
                return Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "archive.view." + layout));
            }

            Assert.Equal("List", page.ArchiveLayoutPreference);
            Assert.True(Choice("list").IsChecked);
            MenuItem table = Choice("table");
            Assert.Equal(MenuItemToggleType.Radio, table.ToggleType);
            Assert.False(table.IsChecked);
            table.Command!.Execute(table.CommandParameter);
            Assert.Equal("Table", page.ArchiveLayoutPreference);
            Assert.Equal("Table", saved);
            Assert.True(Choice("table").IsChecked);
            Assert.False(Choice("list").IsChecked);
        }
        finally { page.EndLifetime(); }
    });

    [Theory]
    [InlineData("ReaderToolbar")]
    [InlineData("ReaderMediaTools")]
    [InlineData("ReaderMediaActions")]
    [InlineData("ArchiveResultActions")]
    public void NoArchiveBarPatchesTheGapWithALocalMargin(string name)
    {
        XElement toolbar = Toolbar("Desktop/Views/Archive/ArchivePage.axaml", name);
        Assert.DoesNotContain(toolbar.Descendants(), element => element.Name.LocalName == "Setter" && (string?)element.Attribute("Property") == "Margin");
        Assert.All(Items(toolbar), item => Assert.Null(item.Attribute("Margin")));
    }

    [Fact]
    public void TheReaderBarKeepsItsControlSizeWithoutTheMargin()
    {
        XElement[] setters = Toolbar("Desktop/Views/Archive/ArchivePage.axaml", "ReaderToolbar").Descendants().Where(element => element.Name.LocalName == "Setter").ToArray();
        Assert.Equal(["MinWidth", "Height"], setters.Where(setter =>
            (string?)setter.Parent?.Attribute("Selector") is string selector && selector.StartsWith("ursa|ToolBar#ReaderToolbar", StringComparison.Ordinal))
            .Select(setter => (string)setter.Attribute("Property")!));
    }

    [Fact]
    public void TheDownloadsBarIsFlat()
    {
        XElement[] items = Items(Toolbar("Desktop/Shell/MainWindow.axaml", "WorkspaceListActions"));
        Assert.Equal(5, items.Length);
        Assert.All(items, item => Assert.DoesNotContain("subtle", ((string?)item.Attribute("Classes") ?? "").Split(' ')));
    }

    [Fact]
    public void TheFlatItemStylesLeaveTheOutlinedTheJoinedAndThePopupRowsAlone() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        // Give the workspace hover a distinct color so the native popup theme can be distinguished from it.
        Application.Current!.Resources["Workspace.Hover"] = Brushes.Magenta;
        Button plain = new() { Content = "Plain" };
        Button outlined = new() { Content = "Outlined", Classes = { "bar-button" } };
        ToggleButton toggle = new() { Content = "Toggle" };
        ToggleButton toolbarToggle = new() { Content = "Sidebar", Classes = { "toolbar-toggle" }, IsChecked = true };
        TextBlock segmentLabel = new() { Text = "List" };
        ToggleButton segment = new() { Content = segmentLabel, Classes = { "toolbar-toggle", "segment", "segment-first" } };
        SplitButton split = new() { Content = "Split" };
        ActionToolBar bar = new() { Items = { plain, outlined, toggle, toolbarToggle, segment, split } };
        Window window = new() { Width = 1000, Height = 200, Content = bar, RequestedThemeVariant = ThemeVariant.Dark, Classes = { MotionPolicy.OffClass } };

        static ContentPresenter Presenter(Control control) => control.GetVisualDescendants().OfType<ContentPresenter>()
            .First(presenter => presenter.Name == "PART_ContentPresenter");
        static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
        static object? Resource(object key)
        {
            Assert.True(Application.Current!.TryGetResource(key, ThemeVariant.Dark, out object? resource), $"Missing resource {key}");
            return resource;
        }
        static Color Token(string key) => ColorOf(Assert.IsAssignableFrom<IBrush>(Resource(key)));

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Colors.Transparent, ColorOf(Presenter(plain).Background));
            Assert.Equal(Colors.Transparent, ColorOf(Presenter(toggle).Background));
            Assert.Equal(Colors.Transparent, ColorOf(split.Background));
            Assert.Equal(Colors.Transparent, ColorOf(Presenter(toolbarToggle).BorderBrush));
            Assert.Equal(Token("Workspace.ToolbarToggleSurface"), ColorOf(Presenter(toolbarToggle).Background));
            var toolbarToggleState = (IPseudoClasses)toolbarToggle.Classes;
            toolbarToggleState.Set(":pointerover", true);
            Assert.Equal(Token("Workspace.Accent"), ColorOf(Presenter(toolbarToggle).BorderBrush));
            toolbarToggleState.Set(":pointerover", false);
            Assert.Equal(Colors.Transparent, ColorOf(Presenter(toolbarToggle).BorderBrush));
            Assert.Equal(0, segment.CornerRadius.TopLeft);
            Assert.Equal(0, segment.CornerRadius.TopRight);
            Assert.Equal(0, segment.CornerRadius.BottomRight);
            ControlTheme outlinedTheme = Assert.IsType<ControlTheme>(Resource(typeof(Button)));
            Assert.Same(outlinedTheme, outlined.Theme);

            var state = (IPseudoClasses)plain.Classes;
            state.Set(":pointerover", true);
            Assert.Equal(Colors.Magenta, ColorOf(Presenter(plain).Background));
            state.Set(":pointerover", false);
            state.Set(":pressed", true);
            Assert.Equal(Token("Workspace.AccentSurface"), ColorOf(Presenter(plain).Background));
            state.Set(":pressed", false);
            plain.IsEnabled = false;
            Assert.Equal(Token("Workspace.Muted"), ColorOf(Presenter(plain).Foreground));
            plain.IsEnabled = true;

            toolbarToggle.IsEnabled = false;
            Assert.Equal(0.75, toolbarToggle.Opacity);
            Assert.Equal(Colors.Transparent, ColorOf(Presenter(toolbarToggle).Background));
            Assert.Equal(Token("Workspace.Muted"), ColorOf(Presenter(toolbarToggle).Foreground));

            var segmentState = (IPseudoClasses)segment.Classes;
            segmentState.Set(":pressed", true);
            Assert.Equal(Token("Workspace.SegmentPressed"), ColorOf(Presenter(segment).Background));
            Assert.Equal(Token("Workspace.ControlBorder"), ColorOf(Presenter(segment).BorderBrush));
            segment.IsChecked = true;
            Assert.Equal(Token("Workspace.SegmentPressed"), ColorOf(Presenter(segment).Background));
            Assert.Equal(Token("Workspace.ControlBorder"), ColorOf(Presenter(segment).BorderBrush));
            Assert.Equal(Token("Workspace.Text"), ColorOf(segmentLabel.Foreground));
            segmentState.Set(":pressed", false);
            Assert.Equal(Token("Workspace.AccentSurface"), ColorOf(Presenter(segment).Background));
            Assert.Equal(Token("Workspace.Text"), ColorOf(segmentLabel.Foreground));
            segment.IsChecked = false;
            segmentState.Set(":pressed", true);
            segment.IsEnabled = false;
            Assert.Equal(Token("Workspace.Raised"), ColorOf(Presenter(segment).Background));
            Assert.Equal(Token("Workspace.Muted"), ColorOf(Presenter(segment).Foreground));
            segment.IsChecked = true;
            Assert.Equal(Token("Workspace.AccentSurface"), ColorOf(Presenter(segment).Background));

            ToolBar.SetOverflowMode(plain, OverflowMode.Always);
            ToolBar.SetOverflowMode(outlined, OverflowMode.Always);
            window.UpdateLayout();
            Assert.Contains(plain, bar.OverflowHost!.Children);
            Assert.Contains(outlined, bar.OverflowHost.Children);
            bar.More!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.NotSame(outlinedTheme, outlined.Theme);
            state.Set(":pointerover", true);
            Assert.NotEqual(Colors.Magenta, ColorOf(Presenter(plain).Background));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheGalleryModeSwitchUsesTheBarGap()
    {
        string viewer = File.ReadAllText(Root("Desktop/GalleryViewer.cs"));
        Assert.Contains("InitializeModeSwitch(ToolGroup(\"GalleryModeTools\", leftSide));", viewer);
        Assert.Contains("Name = name, Classes = { \"workspace-tool-group\" }", viewer);
        XElement styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;
        XElement style = Assert.Single(styles.Descendants(), element => element.Name.LocalName == "Style"
            && ((string?)element.Attribute("Selector"))?.Contains("StackPanel.workspace-tool-group", StringComparison.Ordinal) == true
            && element.Elements().Any(setter => (string?)setter.Attribute("Property") == "Spacing"));
        Assert.Contains(style.Elements(), setter => (string?)setter.Attribute("Property") == "Spacing"
            && (string?)setter.Attribute("Value") == "{StaticResource Workspace.Space.8}");
        XElement token = Assert.Single(styles.Descendants(), element => (string?)element.Attribute(X + "Key") == "Workspace.Space.8");
        Assert.Equal(ActionToolBarPanel.ItemGap.ToString(System.Globalization.CultureInfo.InvariantCulture), token.Value);
    }

    [Fact]
    public void TaggingActionsKeepTheirOutlinesAndGroupManagementStaysInThePageToolbar() => TaggingLayoutRhythmTests.WithPage(page =>
    {
        Assert.All(new[] { page.SelectionTagButton, page.SelectionDoneButton, page.SelectionClearButton },
            button => Assert.Contains("bar-button", button.Classes));
        Assert.Equal(new Control[] { page.GroupManageButton, page.ClearDoneButton, page.ClearButton },
            page.Actions.Children);
        Assert.Equal(OverflowMode.Always, ToolBar.GetOverflowMode(page.GroupManageButton));
        Assert.DoesNotContain("Margin = new Thickness(16", File.ReadAllText(Root("Desktop/Views/Tagging/TaggingPage.cs")));
    });

    // ---- UX-LEDGER-01: primary actions left, layout/secondary actions right, one gap token, no empty "…" -------------------------------

    [Theory]
    [InlineData(new[] { false, false, true, true }, 2)]
    [InlineData(new[] { true, false, true }, 2)]
    [InlineData(new[] { false, true, false }, -1)]
    [InlineData(new[] { true, true }, 0)]
    [InlineData(new bool[0], -1)]
    public void TheTrailingEndRunIsFoundAmongTheShownItems(bool[] ends, int expected) =>
        Assert.Equal(expected, ActionToolBarPanel.EndRunStart(ends));

    [Theory]
    [InlineData(500, 300, 200)]
    [InlineData(300, 300, 0)]
    [InlineData(200, 300, 0)]
    [InlineData(double.NaN, 300, 0)]
    [InlineData(double.PositiveInfinity, 300, 0)]
    public void TheEndRunTakesOnlyTheSpareRoomAndNeverANegativeShift(double right, double natural, double expected) =>
        Assert.Equal(expected, ActionToolBarPanel.EndShift(right, natural));

    [Fact]
    public void TheEndPropertyIsAnOptInOfTheItemAndOffByDefault()
    {
        Avalonia.Controls.Button item = new();
        Assert.False(ActionToolBar.GetEnd(item));
        ActionToolBar.SetEnd(item, true);
        Assert.True(ActionToolBar.GetEnd(item));
    }

    [Fact]
    public void TheDownloadsBarDocksCopyColumnsAndDetailsAtTheRight()
    {
        XElement[] items = Items(Toolbar("Desktop/Shell/MainWindow.axaml", "WorkspaceListActions"));
        string[] ends = items.Where(item => Attribute(item, "ActionToolBar.End") == "True").Select(item => (string)item.Attribute(X + "Name")!).ToArray();
        Assert.Equal(["CopyListUrlsButton", "DownloadsColumnsButton", "DownloadsSidebarToggles"], ends);
        Assert.DoesNotContain(items, item => Attribute(item, "ActionToolBar.PanelSlot") is not null);
        XElement group = items[^1];
        Assert.Equal("SidebarToggleGroup", group.Name.LocalName);
        Assert.Equal("Never", Attribute(group, "ToolBar.OverflowMode"));
        Assert.Equal("DetailsToggleButton", (string?)Assert.Single(group.Elements()).Attribute(X + "Name"));
        Assert.Equal(["DownloadSearchButton", "DownloadFilterButton", "CopyListUrlsButton", "DownloadsColumnsButton", "DownloadsSidebarToggles"],
            items.Select(item => (string)item.Attribute(X + "Name")!));
    }

    [Fact]
    public void TheTaggingHeaderOwnsTheSharedOverflowAndJoinedViewControls() => TaggingLayoutRhythmTests.WithPage(page =>
    {
        StackPanel FindGroup(string id) => Assert.Single(page.Header.Children.OfType<StackPanel>(),
            group => AutomationProperties.GetAutomationId(group) == id);
        StackPanel presentation = FindGroup("TaggingListPresentation");
        StackPanel actions = FindGroup("TaggingActions");
        var slot = Assert.IsType<SidebarToggleGroup>(presentation.Children[^1]);
        Assert.Equal(new Control[] { page.ViewSwitch, page.ColumnsButton, slot }, presentation.Children);
        Assert.Same(page.PanelToggle, Assert.Single(slot.Children));
        Assert.Same(page.Actions, actions);
        Assert.Same(page.SelectionMoreButton, page.Header.Children[(int)TaggingHeaderGroup.More]);
        Assert.Equal(new Control[] { page.GroupManageButton, page.ClearDoneButton, page.ClearButton }, actions.Children);
    });

    [Fact]
    public void MediaRowsUseTheBarItemGapTokenInsteadOfALocalEight()
    {
        string toolbar = File.ReadAllText(Root("Desktop/Views/Media/MediaPage.Toolbar.cs"));
        Assert.Contains("private const double ToolbarGap = ActionToolBarPanel.ItemGap;", toolbar);
        Assert.DoesNotContain("Spacing = 8", toolbar);
        Assert.DoesNotContain("new Thickness(8, 0, 0, 0)", toolbar);
    }

    [Fact]
    public void MediaMoreButtonsFollowTheirRemainingActionsWhenMovingToolsToTheBar() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, _) =>
        {
            await MediaPageSelectionLayoutTests.WaitForSelectionRowAsync(page);
            ToolbarLayoutSet previous = ToolbarCustomization.Current;
            Button header = Find("MediaMore");
            Button selection = Find("MediaSelectionMore");
            const string pageAction = "media.toolbar.refresh";
            const string selectionAction = "media.selection.contact-sheet";
            try
            {
                SetLayout(ToolbarPlacement.Menu);
                Assert.Contains(pageAction, page.HeaderMoreIds);
                Assert.Contains(selectionAction, page.SelectionMoreIds);
                Assert.Contains("media.selection.export", page.SelectionMoreIds);
                Assert.Contains("media.toolbar.queue-walk", page.HeaderMoreIds);
                string[] remainingHeader = page.HeaderMoreIds.Where(id => id != pageAction).ToArray();
                string[] remainingSelection = page.SelectionMoreIds.Where(id => id != selectionAction).ToArray();
                AssertMenu(header);
                AssertMenu(selection);

                SetLayout(ToolbarPlacement.Bar);
                Assert.Equal(remainingHeader, page.HeaderMoreIds);
                Assert.Equal(remainingSelection, page.SelectionMoreIds);
                Assert.True(Find("MediaRefresh").IsEffectivelyVisible);
                Assert.True(Find("MediaSelectionContactSheet").IsEffectivelyVisible);
                AssertMenu(header);
                if (remainingSelection.Length > 0) AssertMenu(selection);
                else
                {
                    Assert.False(selection.IsEffectivelyVisible);
                    MenuFlyout menu = Assert.IsType<MenuFlyout>(selection.Flyout);
                    menu.ShowAt(selection);
                    Assert.False(menu.IsOpen);
                }
            }
            finally { ToolbarCustomization.Load(previous.Format()); }

            Button Find(string name) => Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == name);

            void AssertMenu(Button button)
            {
                Assert.True(button.IsEffectivelyVisible);
                MenuFlyout menu = Assert.IsType<MenuFlyout>(button.Flyout);
                menu.ShowAt(button);
                Assert.True(menu.IsOpen);
                Assert.NotEmpty(menu.Items.OfType<MenuItem>());
                menu.Hide();
            }

            void SetLayout(ToolbarPlacement placement)
            {
                // SelectionFit can promote Export into spare room when the contact sheet leaves.
                // Keep that neighbour in More for both projections, with every other tool at its default.
                ToolbarItemChoice[] items = [new(pageAction, placement, false), new(selectionAction, placement, false),
                    new("media.selection.export", ToolbarPlacement.Menu, false)];
                var layout = new ToolbarLayout(ToolbarLabels.Icons, [], items);
                ToolbarCustomization.Load(ToolbarLayoutSet.Empty.With("MediaToolbar", layout).Format());
                page.ApplyToolbarLayouts();
                ContextGestures.Settle(window);
            }
        }, duplicateBytes: false, width: 1920);

    [Fact]
    public void HidingTheLastOverflowActionHidesMoreClosesItsPopupAndKeepsFocusReachable() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button inlineAction = new() { Width = 90, Height = 32 };
        Button menuAction = new() { Width = 90, Height = 32 };
        ToolBar.SetOverflowMode(inlineAction, OverflowMode.Never);
        ToolBar.SetOverflowMode(menuAction, OverflowMode.Always);
        menuAction.SetValue(ActionToolBar.KeepInOverflowProperty, true);
        ActionToolBar bar = new() { Items = { inlineAction, menuAction } };
        Window window = new() { Width = 600, Height = 200, Content = bar };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            ToggleButton more = Assert.IsType<ToggleButton>(bar.More);
            Panel overflow = Assert.IsAssignableFrom<Panel>(bar.OverflowHost);
            Popup popup = Assert.Single(Assert.IsAssignableFrom<Panel>(more.Parent).Children.OfType<Popup>());
            Assert.True(more.IsEffectivelyVisible);
            Assert.Same(menuAction, Assert.Single(overflow.Children));
            Assert.False(popup.IsOpen);
            Assert.True(more.Focus(NavigationMethod.Tab));
            Assert.Same(more, window.FocusManager?.GetFocusedElement());

            menuAction.IsVisible = false;
            Assert.False(more.IsVisible);
            ContextGestures.Settle(window);
            Assert.False(more.IsEffectivelyVisible);
            Assert.Empty(overflow.Children);
            Assert.Same(inlineAction, window.FocusManager?.GetFocusedElement());

            menuAction.IsVisible = true;
            ContextGestures.Settle(window);
            Assert.Same(menuAction, Assert.Single(overflow.Children));
            ContextGestures.KeyStroke(more, Key.Space, PhysicalKey.Space);
            Assert.True(popup.IsOpen);

            menuAction.IsVisible = false;
            Assert.False(more.IsVisible);
            Assert.False(popup.IsOpen);
            ContextGestures.Settle(window);
            Assert.False(more.IsEffectivelyVisible);
            Assert.False(more.IsChecked);
            Assert.Empty(overflow.Children);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void HidingTheFocusedOverflowActionMovesFocusToARemainingAction() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button departing = new() { Content = "Departing", Width = 90, Height = 32 };
        Button remaining = new() { Content = "Remaining", Width = 90, Height = 32 };
        ToolBar.SetOverflowMode(departing, OverflowMode.Always);
        ToolBar.SetOverflowMode(remaining, OverflowMode.Always);
        departing.SetValue(ActionToolBar.KeepInOverflowProperty, true);
        remaining.SetValue(ActionToolBar.KeepInOverflowProperty, true);
        ActionToolBar bar = new() { Items = { departing, remaining } };
        Window window = new() { Width = 600, Height = 200, Content = bar };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            ToggleButton more = Assert.IsType<ToggleButton>(bar.More);
            Panel overflow = Assert.IsAssignableFrom<Panel>(bar.OverflowHost);
            ContextGestures.KeyStroke(more, Key.Space, PhysicalKey.Space);
            ContextGestures.Settle(window);
            Assert.True(departing.Focus(NavigationMethod.Tab));
            Assert.Same(departing, window.FocusManager?.GetFocusedElement());

            departing.IsVisible = false;
            ContextGestures.Settle(window);

            Assert.True(more.IsChecked);
            Assert.False(departing.IsEffectivelyVisible);
            Assert.Same(remaining, Assert.Single(overflow.Children, child => child.IsEffectivelyVisible));
            Assert.Same(remaining, window.FocusManager?.GetFocusedElement());

            // The open popup holds its projection. Closing releases it for the next layout.
            ContextGestures.KeyStroke(remaining, Key.Escape, PhysicalKey.Escape);
            ContextGestures.Settle(window);
            Assert.False(more.IsChecked);
            Assert.Same(remaining, Assert.Single(overflow.Children));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SharedAlignmentStylesCenterToolbarCheckboxesAndGridCellsAndKeepTextFromScrollingSideways()
    {
        string styles = File.ReadAllText(Root("Desktop/WorkspaceStyles.axaml"));
        Assert.Contains(
            "WrapPanel[Orientation=Horizontal] > CheckBox, StackPanel[Orientation=Horizontal] > CheckBox",
            styles);
        Assert.Contains("<Setter Property=\"VerticalAlignment\" Value=\"Center\" />", styles);
        Assert.Contains("<Style Selector=\"DataGridCell\"><Setter Property=\"Padding\" Value=\"12,0\" /><Setter Property=\"ClipToBounds\" Value=\"True\" /><Setter Property=\"VerticalContentAlignment\" Value=\"Center\" />", styles);
        Assert.Contains("<Setter Property=\"ScrollViewer.HorizontalScrollBarVisibility\" Value=\"Disabled\" />", styles);
    }
}
