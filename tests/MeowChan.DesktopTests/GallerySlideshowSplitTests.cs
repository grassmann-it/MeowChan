using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

/// <summary>
/// G2: the slideshow is one split control. The main part toggles, the menu button, a Workspace.Size.Control square joined to it (or the context request of the toggle) opens a
/// flyout with the settings; the settings panel is lent from the "⋯" menu while the flyout is open and goes back when it closes.
/// </summary>
[Collection("Localization")]
public sealed class GallerySlideshowSplitTests : IDisposable
{
    public GallerySlideshowSplitTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    // ---- the loan of the settings panel ----

    private static (StackPanel Home, StackPanel Panel, ScrollViewer Host, PanelLoan Loan) Menu()
    {
        StackPanel home = new(), panel = new();
        home.Children.Add(new Button()); home.Children.Add(new Border()); // a row and a separator before the panel
        home.Children.Add(panel);
        home.Children.Add(new Border()); home.Children.Add(new Button()); // a separator and a row after it
        ScrollViewer host = new();
        return (home, panel, host, new PanelLoan(home, panel, host));
    }

    [Fact]
    public void LendingTakesThePanelOutOfTheMenuIntoTheFlyoutAndReturningRestoresItsPlace()
    {
        var (home, panel, host, loan) = Menu();
        loan.Lend();
        Assert.True(loan.IsLent);
        Assert.Same(panel, host.Content);
        Assert.DoesNotContain(panel, home.Children);
        Assert.Equal(4, home.Children.Count);
        loan.Return();
        Assert.False(loan.IsLent);
        Assert.Null(host.Content);
        Assert.Equal(2, home.Children.IndexOf(panel)); // between the two separators again
        Assert.Equal(5, home.Children.Count);
        Assert.Same(home, panel.Parent);
    }

    [Fact]
    public void LendingAndReturningTwiceChangesNothing()
    {
        var (home, panel, host, loan) = Menu();
        loan.Return(); // before any loan: the panel is in its place already
        Assert.Equal(2, home.Children.IndexOf(panel));
        loan.Lend(); loan.Lend();
        Assert.Equal(4, home.Children.Count);
        loan.Return(); loan.Return();
        Assert.Equal(5, home.Children.Count);
        Assert.Equal(2, home.Children.IndexOf(panel));
        Assert.Null(host.Content);
    }

    [Fact]
    public void ARowAddedToTheMenuWhileTheFlyoutIsOpenDoesNotMoveThePanelOutOfPlaceTooFar()
    {
        var (home, panel, _, loan) = Menu();
        loan.Lend();
        home.Children.RemoveAt(0); // the menu lost a row in the meantime
        loan.Return();
        Assert.Contains(panel, home.Children);
        Assert.InRange(home.Children.IndexOf(panel), 0, home.Children.Count - 1);
    }

    [Fact]
    public void APanelThatWasNeverInTheMenuIsAppendedOnReturn()
    {
        StackPanel home = new(), panel = new();
        home.Children.Add(new Button());
        ScrollViewer host = new();
        PanelLoan loan = new(home, panel, host);
        loan.Lend();
        Assert.Same(panel, host.Content);
        loan.Return();
        Assert.Equal(1, home.Children.IndexOf(panel));
    }

    // ---- the menu button ----

    [Fact]
    public void TheMenuButtonIsAButtonThatKeepsTheButtonStyle()
    {
        SplitMenuButton button = new();
        Assert.IsAssignableFrom<Button>(button);
        Assert.Equal(typeof(Button), typeof(SplitMenuButton).GetProperty("StyleKeyOverride",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(button));
    }

    [Fact]
    public void TheMenuButtonAnnouncesCollapsedAndExpandedForItsFlyout()
    {
        SplitMenuButton button = new() { Flyout = new Flyout() };
        AutomationPeer? peer = ControlAutomationPeer.CreatePeerForElement(button);
        Assert.NotNull(peer);
        IExpandCollapseProvider provider = Assert.IsAssignableFrom<IExpandCollapseProvider>(peer);
        Assert.True(provider.ShowsMenu);
        Assert.Equal(Avalonia.Automation.ExpandCollapseState.Collapsed, provider.ExpandCollapseState);
    }

    // ---- wiring (source level: the viewer needs a window) ----

    [Fact]
    public void TheMenuButtonIsOneTabStopRightOfTheToggleInOneSplitGroup()
    {
        string menu = ReadSource("Desktop/GalleryViewer.SlideshowMenu.cs");
        Assert.Contains("Classes = { \"split-menu\" }", menu); // size, edge and corners come from the shared style, no literal width here
        Assert.DoesNotContain("Width = 24", menu);
        Assert.Contains("_slideshowSplit.Children.Add(_slideshowMenuButton);", menu);
        Assert.Contains("_slideshowMenuButton.Flyout = _slideshowFlyout;", menu); // a click, Enter or Space opens it; HasGalleryPopup sees it
        string overflow = ReadSource("Desktop/GalleryViewer.Overflow.cs");
        Assert.Contains("_slideshowSplit.Children.Insert(0, _slideshowToggle);", overflow);
        Assert.Contains("_viewTools.Children.Insert(_viewTools.Children.IndexOf(_layoutButton), _slideshowSplit);", overflow);
        // The toggle leaves the bar: the menu button goes with it, the borrowed rows go back first.
        Assert.Contains("if (!inline) CloseSlideshowMenu();", overflow);
    }

    // Tom's review of 15.11.: the menu button was shorter than "Start slideshow" and too small. Both halves are Workspace.Size.Control high, the menu
    // half is a square of that size, they share one 1-px edge (-1 overlap) and the radius only on the outer corners; the toggle carries the main class
    // while it is on the bar and not while it is a row of "⋯".
    [Fact]
    public void BothHalvesOfTheSplitButtonShareTheControlHeightTheEdgeAndTheOuterCorners()
    {
        System.Xml.Linq.XNamespace a = "https://github.com/avaloniaui", x = "http://schemas.microsoft.com/winfx/2006/xaml";
        System.Xml.Linq.XElement[] styles = System.Xml.Linq.XDocument.Parse(ReadSource("Desktop/WorkspaceStyles.axaml")).Root!.Elements(a + "Style").ToArray();
        string? Setting(string selector, string property) => (string?)styles.Single(style => (string?)style.Attribute("Selector") == selector).Elements(a + "Setter")
            .Single(setter => (string?)setter.Attribute("Property") == property).Attribute("Value");
        const string Shared = "Button.split-main, ToggleButton.split-main, Button.split-menu";
        Assert.Equal("{DynamicResource Workspace.Size.Control}", Setting(Shared, "Height"));
        Assert.Equal("{DynamicResource Workspace.ControlBorder}", Setting(Shared, "BorderBrush"));
        Assert.Equal("{DynamicResource Workspace.Size.SplitMenu}", Setting("Button.split-menu", "Width"));
        Assert.Equal("-1,0,0,0", Setting("Button.split-menu", "Margin"));
        Assert.Equal("{DynamicResource Workspace.Shape.Radius.ControlStart}", Setting("Button.split-main, ToggleButton.split-main", "CornerRadius"));
        Assert.Equal("{DynamicResource Workspace.Shape.Radius.ControlEnd}", Setting("Button.split-menu", "CornerRadius"));
        string overflow = ReadSource("Desktop/GalleryViewer.Overflow.cs");
        Assert.Contains("_slideshowToggle.Classes.Set(\"split-main\", true);", overflow);
        Assert.Contains("_slideshowToggle.Classes.Set(\"split-main\", false);", overflow);
    }

    [Fact]
    public void TheContextRequestOfTheToggleOpensTheSameFlyoutOnlyWhileItIsOnTheBar()
    {
        string menu = ReadSource("Desktop/GalleryViewer.SlideshowMenu.cs");
        Assert.Contains("_slideshowToggle.ContextRequested +=", menu);
        Assert.Contains("if (!SlideshowToggleOnBar || e.Handled) return;", menu);
        Assert.Contains("if (SetSlideshowMenuOpen(true)) e.Handled = true;", menu);
    }

    [Fact]
    public void TheFlyoutHoldsTheSlideshowAndGivesFocusBackToItsOrigin()
    {
        string menu = ReadSource("Desktop/GalleryViewer.SlideshowMenu.cs");
        Assert.Contains("HoldSlideshowAdvance();", menu);
        Assert.Contains("_slideshowLoan.Lend();", menu);
        Assert.Contains("ReturnSlideshowHome();", menu);
        Assert.Contains("RaiseExpandedChanged(true)", menu);
        Assert.Contains("RaiseExpandedChanged(false)", menu);
        // Esc and the arrow keys are the overflow menu's own handler: one rule for both ways.
        Assert.Contains("OnMenuKeyDown(e, _slideshowHome, _slideshowFlyout)", menu);
        Assert.Contains("_slideshowMenuButton : _overflowButton", menu);
    }

    [Fact]
    public void TheShortcutsStayOnTheToggleCommandAndTheSettingsRowsStayUnderMore()
    {
        string playback = ReadSource("Desktop/GalleryViewer.Playback.cs");
        Assert.Contains("(_slideshowToggle, \"gallery.slideshow-toggle\")", playback);
        Assert.Contains("InitializeSlideshowMenu();", playback);
        // Seconds and mode are under More in every view (the flyout lends the same rows); neither has a place on the bar.
        foreach (WorkView view in Enum.GetValues<WorkView>())
            foreach (string id in new[] { "gallery.toolbar.slideshow-seconds", "gallery.toolbar.playback-mode" })
                Assert.DoesNotContain(id, WorkViewPolicy.GalleryBarToolIds(view, slideshowActive: true));
        // The menu button has no policy row of its own: it is part of the slideshow control.
        Assert.DoesNotContain("SetId(_slideshowMenuButton", ReadSource("Desktop/GalleryViewer.WorkView.cs"));
    }

    [Fact]
    public void TheMenuButtonUsesTokensAndAnIconInsteadOfAGlyphCharacter() =>
        WithSlideshowGallery(GalleryPlaybackMode.Manual, (viewer, host, _) =>
    {
        Button button = viewer.SlideshowMenuButton;
        Assert.False(button.Content is string);
        Assert.True(button.TryFindResource("Workspace.Size.SplitMenu", button.ActualThemeVariant, out object? menuWidth));
        Assert.Equal(Assert.IsType<double>(menuWidth), button.Bounds.Width, 0.5);
        AssertChevron(WorkspaceIcons.ChevronDown);

        Assert.True(viewer.SetSlideshowMenuOpen(true));
        host.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        AssertChevron(WorkspaceIcons.ChevronUp);
        Assert.True(viewer.SetSlideshowMenuOpen(false));
        Dispatcher.UIThread.RunJobs();
        AssertChevron(WorkspaceIcons.ChevronDown);

        string menu = ReadSource("Desktop/GalleryViewer.SlideshowMenu.cs");
        Assert.DoesNotContain("Brush.Parse", menu);
        Assert.DoesNotContain("Color.Parse", menu);
        Assert.DoesNotContain("Colors.", menu);

        void AssertChevron(string role)
        {
            IconGlyph icon = Assert.Single(button.GetVisualDescendants().OfType<IconGlyph>(), glyph => glyph.IsEffectivelyVisible);
            Assert.Equal(role, icon.Role);
            Assert.Equal(WorkspaceMetrics.ChevronNormal, icon.SlotSize);
            Assert.True(icon.Bounds.Width > 0 && icon.Bounds.Height > 0);
            Assert.False(icon.IsHitTestVisible);
            var path = Assert.IsType<Avalonia.Controls.Shapes.Path>(icon.Child);
            if (IconRuntime.Replacement(role) is { } mask)
                Assert.Same(mask, Assert.IsType<ImageBrush>(path.OpacityMask).Source);
            else
                Assert.Same(WorkspaceIcons.GeometryOf(role), path.Data);
        }
    });

    // ---- texts ----

    [Fact]
    public void TheMenuTextsExistInEveryPackAndInTheBuiltInLanguages()
    {
        string[] keys = ["viewer.playback.menu", "viewer.playback.menuHelp"];
        foreach (string key in keys)
        {
            Assert.Contains(GalleryPlaybackCatalog.Entries, entry => entry.Key == key);
            Assert.Equal("Slideshow settings", GalleryPlaybackCatalog.Get("viewer.playback.menu"));
        }
        foreach (string code in new[] { "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" })
        {
            using JsonDocument pack = JsonDocument.Parse(ReadSource("Desktop/Localization/Packs/" + code + ".json"));
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach (string key in keys)
            {
                string text = strings.GetProperty(key).GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(text), code + " " + key);
                Assert.NotEqual(GalleryPlaybackCatalog.Get(key), text);
            }
        }
        Texts.SetLanguage("de");
        Assert.Equal("Diashow-Einstellungen", GalleryPlaybackCatalog.Get("viewer.playback.menu"));
    }

    // ---- deferred open focus guard (r15-a-g2) ----

    [Fact]
    public void ClosingTheSlideshowMenuBeforeLoadedDoesNotMoveFocusIntoReturnedSettings() =>
        WithSlideshowGallery(GalleryPlaybackMode.Slideshow, (viewer, host, outside) =>
        {
            Assert.True(viewer.SlideshowMenuButton.Focus(NavigationMethod.Tab));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            Assert.True(viewer.IsSlideshowMenuOpen);
            Assert.True(viewer.IsSlideshowSettingsLent);

            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Assert.False(viewer.IsSlideshowMenuOpen);
            Assert.False(viewer.IsSlideshowSettingsLent);

            Assert.True(outside.Focus(NavigationMethod.Tab));
            Assert.Same(outside, host.FocusManager!.GetFocusedElement());

            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewer.IsSlideshowMenuOpen);
            Assert.False(viewer.IsSlideshowSettingsLent);
            Assert.False(viewer.SlideshowSettingsPanel.IsKeyboardFocusWithin);
            Assert.Same(outside, host.FocusManager.GetFocusedElement());

            // Also when the returned panel immediately becomes visible inside the "⋯" overflow menu before Loaded runs,
            // the stale slideshow open callback must not move focus into the returned settings panel.
            Assert.True(viewer.SlideshowMenuButton.Focus(NavigationMethod.Tab));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Assert.False(viewer.IsSlideshowSettingsLent);

            bool returnedSettingsFocused = false;
            EventHandler<FocusChangedEventArgs> onGotFocus = (_, _) => returnedSettingsFocused = true;
            viewer.SlideshowSettingsPanel.GotFocus += onGotFocus;
            try
            {
                viewer.SetOverflowOpen(true);
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                Assert.False(viewer.IsSlideshowMenuOpen);
                Assert.False(viewer.IsSlideshowSettingsLent);
                Assert.False(returnedSettingsFocused);
                Assert.False(viewer.SlideshowSettingsPanel.IsKeyboardFocusWithin);
            }
            finally
            {
                viewer.SlideshowSettingsPanel.GotFocus -= onGotFocus;
                viewer.SetOverflowOpen(false);
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ClosingAndReopeningTheSlideshowMenuBeforeLoadedInvalidatesTheStaleCallback() =>
        WithSlideshowGallery(GalleryPlaybackMode.Slideshow, (viewer, host, outside) =>
        {
            // First open captures `outside` as focusAtOpen; closing and reopening under a new focus origin must
            // invalidate the first callback by revision even when focus returns to `outside` before Loaded runs.
            Assert.True(outside.Focus(NavigationMethod.Tab));
            Assert.Same(outside, host.FocusManager!.GetFocusedElement());
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            Assert.True(viewer.SetSlideshowMenuOpen(false));

            Assert.True(viewer.SlideshowMenuButton.Focus(NavigationMethod.Tab));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            host.UpdateLayout();

            Assert.True(outside.Focus(NavigationMethod.Tab));
            Assert.Same(outside, host.FocusManager.GetFocusedElement());

            Dispatcher.UIThread.RunJobs();
            Assert.True(viewer.IsSlideshowMenuOpen);
            Assert.True(viewer.IsSlideshowSettingsLent);
            Assert.Same(outside, host.FocusManager.GetFocusedElement());
            Assert.False(viewer.SlideshowSettingsPanel.IsKeyboardFocusWithin);

            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Dispatcher.UIThread.RunJobs();

            // When reopened without an intervening focus move, only the newest open callback runs and focuses seconds.
            Assert.True(viewer.SlideshowMenuButton.Focus(NavigationMethod.Tab));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            NumericUpDown seconds = Assert.Single(
                viewer.SlideshowSettingsPanel.GetVisualDescendants().OfType<NumericUpDown>(),
                control => control.Name == "GallerySlideshowSecondsInput");
            Assert.True(viewer.IsSlideshowMenuOpen);
            Assert.True(seconds.IsKeyboardFocusWithin);

            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Dispatcher.UIThread.RunJobs();
        });

    [Fact]
    public void FocusingAnotherControlBeforeLoadedPreventsTheSlideshowMenuFromStealingFocus() =>
        WithSlideshowGallery(GalleryPlaybackMode.Slideshow, (viewer, host, outside) =>
        {
            Assert.True(viewer.SlideshowMenuButton.Focus(NavigationMethod.Tab));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            host.UpdateLayout();

            Assert.True(outside.Focus(NavigationMethod.Tab));
            Assert.Same(outside, host.FocusManager!.GetFocusedElement());

            Dispatcher.UIThread.RunJobs();
            Assert.True(viewer.IsSlideshowMenuOpen);
            Assert.True(viewer.IsSlideshowSettingsLent);
            Assert.Same(outside, host.FocusManager.GetFocusedElement());
            Assert.False(viewer.SlideshowSettingsPanel.IsKeyboardFocusWithin);

            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Dispatcher.UIThread.RunJobs();

            // Another control inside the gallery toolbar keeps focus as well.
            Assert.True(viewer.SlideshowMenuButton.Focus(NavigationMethod.Tab));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            host.UpdateLayout();

            Assert.True(viewer.OverflowButton.Focus(NavigationMethod.Tab));
            Assert.Same(viewer.OverflowButton, host.FocusManager.GetFocusedElement());

            Dispatcher.UIThread.RunJobs();
            Assert.True(viewer.IsSlideshowMenuOpen);
            Assert.Same(viewer.OverflowButton, host.FocusManager.GetFocusedElement());
            Assert.False(viewer.SlideshowSettingsPanel.IsKeyboardFocusWithin);

            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Dispatcher.UIThread.RunJobs();
        });

    [Fact]
    public void RegularSlideshowMenuOpenFocusesSecondsInSlideshowModeAndFirstRowInManualMode()
    {
        WithSlideshowGallery(GalleryPlaybackMode.Slideshow, (viewer, host, _) =>
        {
            Assert.True(viewer.SlideshowMenuButton.Focus(NavigationMethod.Tab));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            NumericUpDown seconds = Assert.Single(
                viewer.SlideshowSettingsPanel.GetVisualDescendants().OfType<NumericUpDown>(),
                control => control.Name == "GallerySlideshowSecondsInput");
            Assert.True(viewer.IsSlideshowMenuOpen);
            Assert.True(viewer.IsSlideshowSettingsLent);
            Assert.True(seconds.IsEffectivelyVisible);
            Assert.True(seconds.IsKeyboardFocusWithin);
            Assert.True(viewer.SlideshowSettingsPanel.IsKeyboardFocusWithin);

            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Dispatcher.UIThread.RunJobs();
        });

        WithSlideshowGallery(GalleryPlaybackMode.Manual, (viewer, host, _) =>
        {
            Assert.True(viewer.SlideshowMenuButton.Focus(NavigationMethod.Tab));
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            ToggleButton repeat = Assert.Single(
                viewer.SlideshowSettingsPanel.GetVisualDescendants().OfType<ToggleButton>(),
                control => control.Name == "GalleryVideoRepeatToggle");
            Assert.True(viewer.IsSlideshowMenuOpen);
            Assert.True(viewer.IsSlideshowSettingsLent);
            Assert.False(repeat.IsEffectivelyVisible);
            CascadingMenu mode = Assert.Single(
                viewer.SlideshowSettingsPanel.GetVisualDescendants().OfType<CascadingMenu>(),
                control => control.Name == "GalleryPlaybackModeSelector");
            Assert.True(mode.Row.IsEffectivelyVisible);
            Assert.True(mode.Row.IsKeyboardFocusWithin);
            Assert.Same(mode.Row, TopLevel.GetTopLevel(mode.Row)!.FocusManager!.GetFocusedElement());

            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Dispatcher.UIThread.RunJobs();
        });
    }

    [Fact]
    public void SlideshowMenuFocusGuardAllowsOriginAndFlyoutTreeButPreservesOtherControls() =>
        WithSlideshowGallery(GalleryPlaybackMode.Slideshow, (viewer, host, outside) =>
        {
            Assert.True(viewer.SetSlideshowMenuOpen(true));
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            ScrollViewer flyoutHost = Assert.IsType<ScrollViewer>(viewer.SlideshowSettingsPanel.FindAncestorOfType<ScrollViewer>());
            IInputElement toggle = Assert.IsAssignableFrom<IInputElement>(viewer.SlideshowSplit.Children[0]);

            Assert.True(viewer.ShouldFocusSlideshowMenu(viewer.SlideshowMenuButton, null));
            Assert.True(viewer.ShouldFocusSlideshowMenu(outside, outside));
            Assert.True(viewer.ShouldFocusSlideshowMenu(null, viewer.SlideshowMenuButton));
            Assert.True(viewer.ShouldFocusSlideshowMenu(null, toggle));
            Assert.True(viewer.ShouldFocusSlideshowMenu(null, flyoutHost));
            Assert.True(viewer.ShouldFocusSlideshowMenu(null, viewer));
            Assert.True(viewer.ShouldFocusSlideshowMenu(null, viewer.SlideshowSettingsPanel));
            Assert.True(viewer.ShouldFocusSlideshowMenu(null, host));

            Assert.False(viewer.ShouldFocusSlideshowMenu(viewer.SlideshowMenuButton, outside));
            Assert.False(viewer.ShouldFocusSlideshowMenu(viewer.SlideshowMenuButton, viewer.OverflowButton));

            Assert.True(viewer.SetSlideshowMenuOpen(false));
            Dispatcher.UIThread.RunJobs();
        });

    private static void WithSlideshowGallery(GalleryPlaybackMode mode, Action<GalleryViewer, Window, Button> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            await using var viewer = new GalleryViewer();
            viewer.ApplyWorkView(WorkView.Advanced);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(Mode: mode, OverlayControls: false));
            viewer.SetPosition("1 of 8", true, true);
            Button outside = new() { Name = "OutsideFocusTarget", Content = "Outside" };
            Grid content = new() { RowDefinitions = new RowDefinitions("Auto,*") };
            content.Children.Add(outside);
            content.Children.Add(viewer);
            Grid.SetRow(viewer, 1);
            Window host = new() { Width = 1440, Height = 900, Content = content, Classes = { MotionPolicy.OffClass } };
            try
            {
                host.Show();
                host.PlatformImpl!.Activated?.Invoke();
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                test(viewer, host, outside);
            }
            finally
            {
                host.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
    });

    private static string ReadSource(string path)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, path);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException(path);
    }
}
