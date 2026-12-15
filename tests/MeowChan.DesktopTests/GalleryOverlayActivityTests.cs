using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Testing;
using SkiaSharp;

namespace MeowChan.DesktopTests;

public sealed class GalleryOverlayActivityTests
{
    private static GalleryOverlayActivity Idle => new(Overlay: true, AutoHide: true, Available: true,
        ActiveWindow: true, Focused: false, Captured: false, Popup: false, Reading: false, Notice: false);

    [Theory]
    // The default "Hide controls after" is 2000 ms (Config.ControlsIdleHideMs).
    [InlineData(0, false)]
    [InlineData(1999, false)]
    [InlineData(2000, true)]
    [InlineData(60000, true)]
    public void OnlyAnIdleOverlayMayHide(int milliseconds, bool expected) =>
        Assert.Equal(expected, Idle.CanHide(TimeSpan.FromMilliseconds(milliseconds)));

    [Theory]
    [InlineData("docked")]
    [InlineData("auto-hide-off")]
    [InlineData("covered")]
    [InlineData("inactive-window")]
    [InlineData("control-focus")]
    [InlineData("pointer-capture")]
    [InlineData("menu-or-dialog")]
    [InlineData("post-or-help-reading")]
    public void InteractionPreventsHidingEvenAfterLongIdle(string condition)
    {
        var state = condition switch
        {
            "docked" => Idle with { Overlay = false },
            "auto-hide-off" => Idle with { AutoHide = false },
            "covered" => Idle with { Available = false },
            "inactive-window" => Idle with { ActiveWindow = false },
            "control-focus" => Idle with { Focused = true },
            "pointer-capture" => Idle with { Captured = true },
            "menu-or-dialog" => Idle with { Popup = true },
            "post-or-help-reading" => Idle with { Reading = true },
            _ => throw new ArgumentOutOfRangeException(nameof(condition))
        };
        Assert.False(state.CanHide(TimeSpan.FromHours(1)));
    }

    [Fact]
    public void HoverAndFocusEachHoldTheFooter()
    {
        Assert.False((Idle with { Hovered = true }).CanHide(TimeSpan.FromSeconds(9)));
        Assert.True(Idle.CanHide(TimeSpan.FromSeconds(2)));
        Assert.False((Idle with { Focused = true }).CanHide(TimeSpan.FromSeconds(9)));
    }

    [Fact]
    public void TheIdleDelayStartsAfterTheLastInteractionEnds()
    {
        const int delay = 500;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        long last = start;
        bool held = false;
        bool CanHide(GalleryOverlayActivity activity, int seconds) => activity.CanHideAfterHold(
            start + seconds * System.Diagnostics.Stopwatch.Frequency, delay, ref last, ref held);

        Assert.False(CanHide(Idle with { Hovered = true }, 10));
        Assert.False(CanHide(Idle with { Captured = true }, 20));
        Assert.False(CanHide(Idle with { Popup = true }, 30));
        Assert.False(CanHide(Idle with { Focused = true }, 40));
        Assert.False(CanHide(Idle, 50)); // The previous activity ended between polls.
        Assert.True(CanHide(Idle, 51));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(2000)]
    [InlineData(30000)]
    public void EveryConfiguredDelayStartsInFullWhenTheLastHoldEnds(int delay)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        long released = start + 40 * System.Diagnostics.Stopwatch.Frequency;
        long boundary = released + (delay * System.Diagnostics.Stopwatch.Frequency + 999) / 1000;
        long last = start;
        bool held = false;

        Assert.False((Idle with { Reading = true }).CanHideAfterHold(start, delay, ref last, ref held));
        Assert.False(Idle.CanHideAfterHold(released, delay, ref last, ref held));
        Assert.False(Idle.CanHideAfterHold(boundary - System.Diagnostics.Stopwatch.Frequency / 1000, delay, ref last, ref held));
        Assert.True(Idle.CanHideAfterHold(boundary, delay, ref last, ref held));
    }

    [Theory]
    [InlineData(400, 300, false, false)]
    [InlineData(400, 599, true, false)]
    [InlineData(799, 200, false, true)]
    [InlineData(799, 599, true, false)]
    [InlineData(-1, 200, false, false)]
    [InlineData(800, 200, false, false)]
    public void OnlyBottomAndRightStripsRevealPanels(double x, double y, bool controls, bool post)
    {
        var hit = GalleryEdgeHit.At(new Avalonia.Point(x, y), new Avalonia.Size(800, 600));
        Assert.Equal(controls, hit.Controls);
        Assert.Equal(post, hit.Post);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PlacementAndMediaFocusAreIndependent(bool mediaFocus, bool overlayControls)
    {
        var prefs = new GalleryPlaybackPreferences(MediaFocus: mediaFocus, OverlayControls: overlayControls,
            OverlayPostContext: true);
        var placement = GalleryOverlayPlacement.Resolve(prefs, nativeVideo: false, nativeOverlayActive: false, fallback: false);
        Assert.Equal(overlayControls, placement.Controls);
        Assert.True(placement.PostContext);
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, true)]
    public void NativeFallbackChangesEffectivePlacementNotSavedWishes(bool native, bool overlayActive, bool fallback, bool expected)
    {
        var prefs = new GalleryPlaybackPreferences(OverlayControls: true, OverlayPostContext: true);
        var placement = GalleryOverlayPlacement.Resolve(prefs, native, overlayActive, fallback);
        Assert.Equal(expected, placement.Controls);
        Assert.Equal(expected, placement.PostContext);
        Assert.True(prefs.OverlayControls);
        Assert.True(prefs.OverlayPostContext);
    }

    [Theory]
    [InlineData(799, 550, true, false)] // volume/loop above the bottom 24px band
    [InlineData(799, 599, true, false)] // bottom-right transport corner
    [InlineData(799, 599, false, true)] // post owns bottom strip when controls are collapsed
    [InlineData(799, 200, false, true)]
    public void VisiblePanelOwnsItsWholeRectangleBeforeAnyHotspot(double x, double y, bool inControls, bool inPost)
    {
        var raw = GalleryEdgeHit.At(new Point(x, y), new Size(800, 600));
        Assert.True(raw.Controls || raw.Post);
        Assert.Equal(default, raw.WithoutPanelOverlap(inControls, inPost, inIndicator: false));
    }

    [Fact]
    public void IndicatorDoesNotDisappearUnderThePointerBeforeClickOrTouchActivation()
    {
        var bottom = GalleryEdgeHit.At(new Point(400, 590), new Size(800, 600));
        var right = GalleryEdgeHit.At(new Point(790, 300), new Size(800, 600));
        Assert.Equal(default, bottom.WithoutPanelOverlap(false, false, inIndicator: true));
        Assert.Equal(default, right.WithoutPanelOverlap(false, false, inIndicator: true));
        Assert.Equal(bottom, bottom.WithoutPanelOverlap(false, false, false));
        Assert.Equal(right, right.WithoutPanelOverlap(false, false, false));
    }

    [Theory]
    [InlineData(double.NaN, 600, 24)]
    [InlineData(800, double.PositiveInfinity, 24)]
    [InlineData(800, 600, double.NaN)]
    [InlineData(800, 600, -1)]
    [InlineData(0, 600, 24)]
    public void InvalidLayoutCannotActivateAnEdge(double width, double height, double band) =>
        Assert.Equal(default, GalleryEdgeHit.At(new Point(799, 599), new Size(width, height), band));

    [Theory]
    [InlineData(Key.Left)]
    [InlineData(Key.Right)]
    [InlineData(Key.Up)]
    [InlineData(Key.Down)]
    [InlineData(Key.Space)]
    [InlineData(Key.Enter)]
    [InlineData(Key.Escape)]
    [InlineData(Key.F1)]
    [InlineData(Key.F11)]
    [InlineData(Key.M)]
    [InlineData(Key.L)]
    [InlineData(Key.F9)]
    public void HiddenOverlayDoesNotGateFirstOrRepeatedCommandOrEscape(Key key)
    {
        // Exercise the actual entry hook without constructing a window/player.
        // Command observation must not touch any UI: only Tab requests a reveal.
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        var hidden = typeof(GalleryViewer).GetField("_overlayHidden", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var reveal = typeof(GalleryViewer).GetMethod("RevealForKeyboard", BindingFlags.NonPublic | BindingFlags.Instance)!;
        hidden.SetValue(viewer, true);
        foreach (var modifiers in new[] { KeyModifiers.None, KeyModifiers.Control | KeyModifiers.Shift })
        {
            for (int press = 0; press < 3; press++)
            {
                var e = new KeyEventArgs { Key = key, KeyModifiers = modifiers };
                Assert.False((bool)reveal.Invoke(viewer, new object[] { e })!);
                Assert.False(e.Handled);
                Assert.True((bool)hidden.GetValue(viewer)!);
            }
        }
    }

    [Theory]
    [InlineData(KeyModifiers.None)]
    [InlineData(KeyModifiers.Shift)]
    public void TabRequestsAccessWithoutClaimingTheKey(KeyModifiers modifiers)
    {
        var e = new KeyEventArgs { Key = Key.Tab, KeyModifiers = modifiers };
        Assert.True(GalleryEdgeKeyboard.ShouldReveal(e));
        Assert.False(e.Handled);
        e.Handled = true;
        Assert.False(GalleryEdgeKeyboard.ShouldReveal(e));
        Assert.True(e.Handled);
    }

    [Theory]
    [InlineData(false, "GalleryControlsEdgeIndicator", HorizontalAlignment.Center, VerticalAlignment.Bottom)]
    [InlineData(true, "GalleryPostEdgeIndicator", HorizontalAlignment.Right, VerticalAlignment.Center)]
    public void EdgeIndicatorsHaveStableNamesAccessibleLabelsAndFocusableTouchTargets(bool post, string name,
        HorizontalAlignment horizontal, VerticalAlignment vertical)
    {
        var indicator = GalleryViewer.CreateEdgeIndicator(post);
        Assert.Equal(name, indicator.Name);
        Assert.True(indicator.Focusable);
        Assert.True(indicator.IsHitTestVisible);
        Assert.False(indicator.IsVisible); // enabled only for an effectively collapsed overlay panel
        Assert.Equal(44, indicator.Width);
        Assert.Equal(44, indicator.Height);
        Assert.Equal(horizontal, indicator.HorizontalAlignment);
        Assert.Equal(vertical, indicator.VerticalAlignment);
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(indicator)));
        Assert.Equal(AutomationProperties.GetName(indicator), AutomationProperties.GetHelpText(indicator));
    }

    [Theory]
    [InlineData(false, false, false, false, true)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(true, true, true, true, false)]
    public void HoverCannotInterruptCaptureTextSelectionKeyboardPanelFocusOrHelp(bool captured,
        bool selectedText, bool keyboardPanelFocus, bool helpOpen, bool expected) =>
        Assert.Equal(expected, GalleryEdgeHover.CanReveal(captured, selectedText, keyboardPanelFocus, helpOpen));

    [Fact]
    public void HiddenOverlayObservationLeavesNativeInputAndHandledKeysUntouched()
    {
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        SetField(viewer, "_overlayHidden", true);
        foreach (var source in new Control[] { new Slider(), new TextBox(), new SelectableTextBlock(), new Button() })
        foreach (Key key in new[] { Key.Left, Key.Right, Key.Space, Key.Enter, Key.Escape, Key.F9 })
        foreach (bool handled in new[] { false, true })
        {
            var e = new KeyEventArgs { Source = source, Key = key, Handled = handled };
            Assert.False((bool)Invoke(viewer, "RevealForKeyboard", e)!);
            Assert.Equal(handled, e.Handled);
            Assert.Same(source, e.Source);
            Assert.True((bool)GetField(viewer, "_overlayHidden")!);
        }
    }

    // Actual indicator reparenting requires the UI dispatcher. Its identity,
    // idempotence and no-footer-row assertions live in the registered native
    // GalleryControlTransferChecks rather than invoking UI work on xUnit threads.

    [Fact]
    public void StoppedViewerDetachesIndicatorsFromBothRootsAndNeverRefocusesOrReattachesThem()
    {
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        var controls = GalleryViewer.CreateEdgeIndicator(false);
        var post = GalleryViewer.CreateEdgeIndicator(true);
        var managed = new Grid(); var nativeOverlay = new Grid();
        controls.IsVisible = post.IsVisible = true;
        managed.Children.Add(controls); nativeOverlay.Children.Add(post);
        SetField(viewer, "_controlsEdgeIndicator", controls);
        SetField(viewer, "_postEdgeIndicator", post);
        SetField(viewer, "_viewerInteractionStopped", true);
        SetField(viewer, "_pointerOnControlsIndicator", true);
        SetField(viewer, "_pointerOnPostIndicator", true);
        Invoke(viewer, "UpdateEdgeIndicators");
        Invoke(viewer, "UpdateEdgeIndicators");
        Assert.Null(controls.Parent); Assert.Null(post.Parent);
        Assert.Empty(managed.Children); Assert.Empty(nativeOverlay.Children);
        Assert.False(controls.IsVisible); Assert.False(post.IsVisible);
        Assert.False((bool)GetField(viewer, "_pointerOnControlsIndicator")!);
        Assert.False((bool)GetField(viewer, "_pointerOnPostIndicator")!);
    }

    [Theory]
    [InlineData(KeyModifiers.Control)]
    [InlineData(KeyModifiers.Alt)]
    [InlineData(KeyModifiers.Meta)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift)]
    public void ModifiedTabCommandsAreNotMistakenForFocusTraversal(KeyModifiers modifiers)
    {
        var e = new KeyEventArgs { Key = Key.Tab, KeyModifiers = modifiers };
        Assert.False(GalleryEdgeKeyboard.ShouldReveal(e));
        Assert.False(e.Handled);
    }

    [Fact]
    public void PointerTextSelectionIsProtectedInPostAndEditableControlsButHiddenSelectionIsNotAPin()
    {
        var reading = new SelectableTextBlock { Text = "post context", SelectionStart = 0, SelectionEnd = 4 };
        var editing = new TextBox { Text = "10", SelectionStart = 0, SelectionEnd = 2 };
        Assert.True(GalleryEdgeHover.HasSelection(reading));
        Assert.True(GalleryEdgeHover.HasSelection(editing));
        var panel = new StackPanel { Children = { reading, editing } };
        Assert.True(GalleryEdgeHover.HasSelection(panel));
        reading.SelectionEnd = 0; editing.SelectionEnd = 0;
        Assert.False(GalleryEdgeHover.HasSelection(panel));
        reading.SelectionEnd = 4; reading.IsVisible = false;
        Assert.False(GalleryEdgeHover.HasSelection(panel));
        editing.SelectionEnd = 2; panel.IsVisible = false;
        Assert.False(GalleryEdgeHover.HasSelection(panel));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(699, true)]
    [InlineData(700, false)]
    [InlineData(60000, false)]
    public void MotionHintsExpireWithoutHoverOrPollingRenewal(int milliseconds, bool expected)
    {
        Assert.False(GalleryEdgeMotion.IsVisible(null));
        var age = TimeSpan.FromMilliseconds(milliseconds);
        for (int poll = 0; poll < 3; poll++)
            Assert.Equal(expected, GalleryEdgeMotion.IsVisible(age));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndicatorTemplateIsOnlyATranslucentChevronEvenWhenHoveredOrPressed(bool post)
    {
        var indicator = GalleryViewer.CreateEdgeIndicator(post);
        GalleryEdgeHandleFocusTests.SupplyTokens(indicator); // the app's Workspace.Media.* tokens; no application in this test host
        indicator.ApplyTemplate();
        Assert.Equal(new Thickness(0), indicator.BorderThickness);
        Assert.Null(indicator.FocusAdorner);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(indicator.Background).Color);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(indicator.BorderBrush).Color);
        // The complete custom template contains no theme presenter or state setters
        // that could restore a hover or pressed box. The one transparent Border is
        // intentional: it gives the full 44-DIP handle a native hit-test surface.
        Assert.Empty(indicator.Styles);
        Assert.Single(indicator.GetVisualChildren().OfType<Border>());
        // The chevron is a drawn icon (P6), not the font glyphs "‹" / "⌃".
        var glyph = Assert.Single(indicator.GetVisualDescendants().OfType<IconGlyph>());
        Assert.IsType<Avalonia.Controls.Shapes.Path>(glyph.Child);
        Assert.Empty(indicator.GetVisualDescendants().OfType<TextBlock>());
        byte alpha = Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Foreground).Color.A;
        Assert.InRange(alpha, (byte)1, (byte)127);
        Assert.Equal(0, glyph.Opacity); // no initial/static hint
        Assert.True(indicator.IsHitTestVisible); // invisible artwork is not a lost touch target
    }

    [Fact]
    public void KeyboardFocusShowsGlyphWithoutMouseMotionAndLossRestoresExpiryPolicy()
    {
        Assert.True(GalleryEdgeMotion.IsVisible(null, keyboardFocused: true));
        Assert.True(GalleryEdgeMotion.IsVisible(TimeSpan.FromSeconds(10), keyboardFocused: true));
        Assert.False(GalleryEdgeMotion.IsVisible(null, keyboardFocused: false));
        Assert.False(GalleryEdgeMotion.IsVisible(TimeSpan.FromSeconds(10), keyboardFocused: false));
    }

    [Fact]
    public void OneShotExpiryClearsEvenFreshMotionAndKeepsTransparentTargets()
    {
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        var controls = GalleryViewer.CreateEdgeIndicator(false);
        var post = GalleryViewer.CreateEdgeIndicator(true);
        SetField(viewer, "_controlsEdgeIndicator", controls);
        SetField(viewer, "_postEdgeIndicator", post);
        SetField(viewer, "_lastIndicatorMotion", System.Diagnostics.Stopwatch.GetTimestamp());
        Invoke(viewer, "UpdateEdgeIndicatorArtwork");
        Invoke(viewer, "OnIndicatorExpiry", null!, EventArgs.Empty);
        Assert.Null(GetField(viewer, "_lastIndicatorMotion"));
        foreach (Button indicator in new[] { controls, post })
        {
            Assert.Equal(0, Assert.Single(indicator.GetVisualDescendants().OfType<IconGlyph>()).Opacity);
            Assert.False(indicator.IsHitTestVisible); // an undrawn hint takes no clicks (they reach the media); the keyboard stop stays
            Assert.True(indicator.Focusable);
            Assert.Equal(44, indicator.Width);
            Assert.Equal(44, indicator.Height);
        }
    }

    [Theory]
    [InlineData(-1, 300)] // left
    [InlineData(801, 300)] // right
    [InlineData(400, -1)] // top
    [InlineData(400, 601)] // bottom
    [InlineData(801, -1)] // diagonal
    public void NativeLeaveCannotKeepHoverFromTheLastScreenSample(int x, int y)
    {
        // No live window/pointer: even a sample still INSIDE the right strip is stale.
        // Exercise the actual reconciliation, not just GalleryEdgeHit.At(outside).
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        SetField(viewer, "_lastPointerScreen", new PixelPoint(799, 300));
        foreach (string field in new[] { "_controlsHot", "_postHot", "_pointerInControls", "_pointerInPost",
            "_pointerOnControlsIndicator", "_pointerOnPostIndicator", "_filmstripTopHot", "_pointerInFilmstrip" })
            SetField(viewer, field, true);
        Assert.Equal(default, GalleryEdgeHit.At(new Point(x, y), new Size(800, 600)));
        Invoke(viewer, "RefreshHoverGeometry");
        foreach (string field in new[] { "_controlsHot", "_postHot", "_pointerInControls", "_pointerInPost",
            "_pointerOnControlsIndicator", "_pointerOnPostIndicator", "_filmstripTopHot", "_pointerInFilmstrip" })
            Assert.False((bool)GetField(viewer, field)!);
    }

    [Fact]
    public void PointerLeaveClearsEdgeHintsButKeepsTheFooterUntilItsIdleDelay()
    {
        var viewer = (GalleryViewer)RuntimeHelpers.GetUninitializedObject(typeof(GalleryViewer));
        var footer = new StackPanel { IsVisible = true, IsHitTestVisible = true };
        var controls = GalleryViewer.CreateEdgeIndicator(false);
        var post = GalleryViewer.CreateEdgeIndicator(true);
        controls.IsVisible = post.IsVisible = true;
        SetField(viewer, "_overlayFooter", footer);
        SetField(viewer, "_controlsEdgeIndicator", controls);
        SetField(viewer, "_postEdgeIndicator", post);
        SetField(viewer, "_playbackPreferences", new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
        SetField(viewer, "_lastPointerScreen", new PixelPoint(799, 300));
        SetField(viewer, "_lastIndicatorMotion", System.Diagnostics.Stopwatch.GetTimestamp());
        SetField(viewer, "_pointerInPost", true);
        SetField(viewer, "_keyboardInteraction", true);
        Invoke(viewer, "ReleaseTransientOverlays", false);
        Assert.False((bool)GetField(viewer, "_overlayHidden")!);
        Assert.True(footer.IsVisible);
        Assert.True(footer.IsHitTestVisible);
        Assert.False((bool)GetField(viewer, "_pointerInPost")!);
        Assert.Null(GetField(viewer, "_lastPointerScreen"));
        Assert.Null(GetField(viewer, "_lastIndicatorMotion"));
        Assert.True((bool)GetField(viewer, "_keyboardInteraction")!);
        foreach (var indicator in new[] { controls, post })
        {
            Assert.False(indicator.IsHitTestVisible);
            Assert.False(ToolTip.GetIsOpen(indicator));
            Assert.Equal(0, Assert.Single(indicator.GetVisualDescendants().OfType<IconGlyph>()).Opacity);
        }
    }

    private static object? Invoke(GalleryViewer viewer, string name, params object[] args) =>
        typeof(GalleryViewer).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(viewer, args);
    private static object? GetField(GalleryViewer viewer, string name) =>
        typeof(GalleryViewer).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(viewer);
    private static void SetField(GalleryViewer viewer, string name, object value) =>
        typeof(GalleryViewer).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(viewer, value);

}

[Collection("Avalonia global state")]
public sealed class GalleryOverlayPointerPerformanceTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void FiveHundredMouseMovesArmIndicatorTimerOnceWithZeroPopupOrSelectionTreeWalksAndExpireAfterLastMove() =>
        WithHostedGallery((viewer, host) =>
        {
            long baseTicks = Stopwatch.GetTimestamp();
            long now = baseTicks;
            SetField(viewer, "_indicatorTimestampForTests", (Func<long>)(() => now));
            long AtMilliseconds(long milliseconds) => baseTicks + milliseconds * Stopwatch.Frequency / 1000;

            // Prime initial TopLevel seeds once before measuring the 500-event hot path.
            host.MouseMove(new Point(280, 200));
            Layout(host);
            Invoke(viewer, "ReleaseTransientOverlays", false);
            Assert.Same(host, TopLevel.GetTopLevel(viewer));
            Assert.False(CommandRouter.HasOpenPopup(viewer));
            Assert.False(GalleryTextSelectionTracker.HasSelection(viewer));

            CommandRouter.OpenPopups.TreeWalks = 0;
            GalleryTextSelectionTracker.TreeWalks = 0;
            int startsBefore = viewer.IndicatorExpiryTimerStarts;

            for (int i = 0; i < 500; i++)
            {
                now = AtMilliseconds(i);
                host.MouseMove(new Point(300 + (i % 200), 200 + (i / 200) * 10));
            }

            Assert.Equal(1, viewer.IndicatorExpiryTimerStarts - startsBefore);
            Assert.Equal(0, CommandRouter.OpenPopups.TreeWalks);
            Assert.Equal(0, GalleryTextSelectionTracker.TreeWalks);
            Assert.Equal(AtMilliseconds(499), Assert.IsType<long>(GetField(viewer, "_lastIndicatorMotion")));

            // First scheduled tick at 700 ms (only 201 ms after the 500th move at 499 ms): must reschedule, not clear early.
            now = AtMilliseconds(700);
            Invoke(viewer, "OnIndicatorExpiry", null!, EventArgs.Empty);
            Assert.NotNull(GetField(viewer, "_lastIndicatorMotion"));
            Assert.Equal(2, viewer.IndicatorExpiryTimerStarts - startsBefore);

            // A fresh move right before a queued tick runs must not be dropped by the stale tick.
            now = AtMilliseconds(1198);
            host.MouseMove(new Point(420, 260));
            now = AtMilliseconds(1199);
            Invoke(viewer, "OnIndicatorExpiry", null!, EventArgs.Empty);
            Assert.NotNull(GetField(viewer, "_lastIndicatorMotion"));

            // 700 ms after the last move: clears deterministically.
            now = AtMilliseconds(1198 + 700);
            Invoke(viewer, "OnIndicatorExpiry", null!, EventArgs.Empty);
            Assert.Null(GetField(viewer, "_lastIndicatorMotion"));
            Assert.Equal(0, CommandRouter.OpenPopups.TreeWalks);
            Assert.Equal(0, GalleryTextSelectionTracker.TreeWalks);
        });

    [Fact]
    public void DetachedNativeOverlaySkipsPopupWalksWhileAttachedOverlayPopupStillReportsOpen() =>
        WithHostedGallery((viewer, host) =>
        {
            // Seed main window once.
            _ = GetProperty<bool>(viewer, "HasGalleryPopup");
            CommandRouter.OpenPopups.TreeWalks = 0;

            // Normal image mode: _nativeVideoOverlay is detached, so repeated queries perform zero walks.
            for (int i = 0; i < 100; i++)
                Assert.False(GetProperty<bool>(viewer, "HasGalleryPopup"));
            Assert.Equal(0, CommandRouter.OpenPopups.TreeWalks);

            // When _nativeVideoOverlay is actually attached to an overlay window with an open popup, it is detected.
            Grid overlay = (Grid)GetField(viewer, "_nativeVideoOverlay")!;
            ComboBox combo = new() { ItemsSource = new[] { "1x", "2x" } };
            Window overlayWindow = new() { Width = 320, Height = 240, Content = overlay };
            try
            {
                overlay.Children.Add(combo);
                SetField(viewer, "_nativeOverlayActive", true);
                overlayWindow.Show();
                Layout(overlayWindow);
                combo.IsDropDownOpen = true;
                Layout(overlayWindow);

                Assert.True(GetProperty<bool>(viewer, "HasGalleryPopup"));
            }
            finally
            {
                combo.IsDropDownOpen = false;
                overlay.Children.Remove(combo);
                SetField(viewer, "_nativeOverlayActive", false);
                overlayWindow.Content = null;
                overlayWindow.Close();
            }
        });

    [Fact]
    public void SelectionTrackerPreservesVisibleControlSelectionGuardWithoutRepeatedTreeWalks() =>
        WithHostedGallery((viewer, host) =>
        {
            Border infoOverlay = (Border)GetField(viewer, "_infoOverlay")!;
            SelectableTextBlock caption = new() { Text = "gallery caption" };
            TextBox editor = new() { Text = "10" };
            StackPanel content = new() { Children = { caption, editor } };
            infoOverlay.Child = content;
            infoOverlay.IsVisible = true;
            Layout(host);

            // Seed selection tracker once on this TopLevel.
            Assert.False(GalleryTextSelectionTracker.HasSelection(infoOverlay));
            GalleryTextSelectionTracker.TreeWalks = 0;

            for (int i = 0; i < 200; i++)
                Assert.False(GalleryTextSelectionTracker.HasSelection(infoOverlay));
            Assert.Equal(0, GalleryTextSelectionTracker.TreeWalks);

            // Visible controls with selected text must still block clock renewal on mouse motion.
            caption.SelectionStart = 0;
            caption.SelectionEnd = 7;
            Assert.True(GalleryTextSelectionTracker.HasSelection(infoOverlay));
            Assert.Equal(0, GalleryTextSelectionTracker.TreeWalks);

            Assert.False((bool)GetField(viewer, "_overlayHidden")!);
            const long sentinel = 12345L;
            SetField(viewer, "_lastOverlayActivity", sentinel);
            Invoke(viewer, "RevealControlsOnMotion");
            Assert.Equal(sentinel, (long)GetField(viewer, "_lastOverlayActivity")!);

            // Hiding the selected control removes the hold; TextBox selection is tracked identically.
            caption.IsVisible = false;
            Assert.False(GalleryTextSelectionTracker.HasSelection(infoOverlay));
            editor.SelectionStart = 0;
            editor.SelectionEnd = 2;
            Assert.True(GalleryTextSelectionTracker.HasSelection(infoOverlay));
            editor.SelectionEnd = 0;
            Assert.False(GalleryTextSelectionTracker.HasSelection(infoOverlay));

            // Without selection, motion renews the visible controls' idle clock again.
            Invoke(viewer, "RevealControlsOnMotion");
            Assert.NotEqual(sentinel, (long)GetField(viewer, "_lastOverlayActivity")!);
            Assert.Equal(0, GalleryTextSelectionTracker.TreeWalks);
        });

    private static void WithHostedGallery(Action<GalleryViewer, Window> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task<bool> ExerciseAsync()
        {
            string directory = TemporaryWorkspacePaths.CreateDirectory("gallery-overlay-perf-");
            try
            {
                await using GalleryViewer viewer = new();
                viewer.ApplyWorkView(WorkView.Advanced);
                viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
                viewer.SetPosition("1 of 1", false, false);
                Window host = new() { Width = 1280, Height = 800, Content = viewer, Classes = { MotionPolicy.OffClass } };
                try
                {
                    host.Show();
                    host.PlatformImpl!.Activated?.Invoke();
                    Layout(host);
                    Assert.True(host.IsActive);
                    GalleryEntry entry = ImageEntry(directory);
                    await viewer.ShowAsync(entry, [entry], 1, CancellationToken.None);
                    Layout(host);
                    test(viewer, host);
                }
                finally { host.Close(); }
            }
            finally { Directory.Delete(directory, recursive: true); }
            return true;
        }
    });

    private static GalleryEntry ImageEntry(string directory)
    {
        using SKBitmap bitmap = new(320, 180);
        bitmap.Erase(SKColors.SteelBlue);
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        byte[] bytes = png.ToArray();
        string path = Path.Combine(directory, "picture.png");
        File.WriteAllBytes(path, bytes);
        MediaAssetReference asset = new("picture", "picture", "original", "picture.png", path, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), "", "picture.png", true);
        MediaAssetSnapshot manifest = new(directory, MediaManifestStatus.Available, 1, "fixture", [asset]);
        return new(new(new("fixture", "g", "42"), directory, asset.AssetId), manifest, asset, null, null, false, false);
    }

    private static void Layout(Window host)
    {
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static object? Invoke(GalleryViewer viewer, string name, params object[] args) =>
        typeof(GalleryViewer).GetMethod(name, Private)!.Invoke(viewer, args);
    private static object? GetField(GalleryViewer viewer, string name) =>
        typeof(GalleryViewer).GetField(name, Private)!.GetValue(viewer);
    private static void SetField(GalleryViewer viewer, string name, object? value) =>
        typeof(GalleryViewer).GetField(name, Private)!.SetValue(viewer, value);
    private static T GetProperty<T>(GalleryViewer viewer, string name) =>
        (T)typeof(GalleryViewer).GetProperty(name, Private)!.GetValue(viewer)!;
}
