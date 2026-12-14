using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// Tom, 16.11.2026: "Rate and tag sometimes doesn't open on pressing R", "after closing the tagging dialog, arrow up/down no longer works" and "tagging
// must close again with Esc, keyboard-only and mouse-only". The popover's close, focus hand-back and key guard, written as the decisions the popover
// takes (a flyout cannot be shown without an application). Written for the integration stack; not run in the worker's tree.
[Collection("Localization")]
public sealed class RateAndTagPopoverCloseTests : IDisposable
{
    public RateAndTagPopoverCloseTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static readonly DateTimeOffset Day = new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);

    private static MediaLibraryEntry Entry() =>
        new(new ResourceId("s", "b", "r"), "Tr", 1, Day, Day, "1", 1, null, 0,
            "att-v1:" + new string('c', 64), "/dir/r", "asset-r", new string('c', 64), 1, "m1", "original",
            "fr.png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);

    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly ProfileLease _lease;
        private readonly PrivateTagStore _store;
        private readonly MediaLibraryEntry _entry = Entry();
        internal Fixture()
        {
            _lease = ProfileLease.Acquire(_temp.Path);
            _store = new PrivateTagStore(_temp.Path, _lease);
        }
        internal QuickTagSession Session() => new(QuickTagTarget.For(new MediaTagSession(new MediaTagSubject.Bound(MediaLibraryFilterEngine.TagTarget(_entry)!),
            () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, _store.ReadSnapshot(), null),
            (name, subject, token) => Task.FromResult(_store.DefineAndSetMediaSubjects(name, [subject], null, token)),
            (id, subject, assigned, token) => Task.FromResult(_store.SetMediaSubjects(id, [subject], assigned, null, token)))));
        public void Dispose() { _lease.Dispose(); _temp.Dispose(); }
    }

    private static QuickTagPopoverDecision Decision(QuickTagInitialFocus initialFocus = QuickTagInitialFocus.TagInput) => new()
    {
        View = () => new GalleryDecisionView(1, GalleryDecisionCoverage.None, null, false, true),
        SetRating = _ => Task.CompletedTask,
        InitialFocus = initialFocus
    };

    private static KeyEventArgs Key(Key key, KeyModifiers modifiers = KeyModifiers.None, object? source = null) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = source };

    [Fact]
    public void StagePopoverArrowsEditTheTagAndMoveStarFocusBeforeSteppingTheStage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using Fixture fixture = new();
        Button anchor = new() { Content = "Rate and tag", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        Window window = new() { Content = anchor, Width = 900, Height = 700 };
        List<int> steps = [];
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            QuickTagPopover popover = QuickTagPopover.Open(anchor, fixture.Session(), "picture.png", new()
            {
                Decision = Decision(), Step = steps.Add, RestoreFocus = false
            });
            var input = popover.Surface!.Input;
            BooruComponentDispatcher.WaitUntil(() => input.IsKeyboardFocusWithin, "the tag input");
            input.Text = "catgril";
            TextBox editor = Assert.Single(input.GetVisualDescendants().OfType<TextBox>());
            editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex = 7;
            editor.RaiseEvent(Key(Avalonia.Input.Key.Left));
            Assert.False(popover.IsClosed);
            Assert.Equal("catgril", input.Text);
            Assert.Equal(6, editor.CaretIndex);
            editor.RaiseEvent(Key(Avalonia.Input.Key.Right));
            Assert.Equal(7, editor.CaretIndex);

            var stars = popover.DecisionRow!.StarButtons;
            Assert.True(stars[1].Focus());
            stars[1].RaiseEvent(Key(Avalonia.Input.Key.Right));
            Assert.True(stars[2].IsFocused);
            stars[2].RaiseEvent(Key(Avalonia.Input.Key.Left));
            Assert.True(stars[1].IsFocused);
            Assert.False(popover.IsClosed);
            Assert.Empty(steps);

            Assert.True(popover.Surface.CloseButton.Focus());
            popover.Surface.CloseButton.RaiseEvent(Key(Avalonia.Input.Key.Right));
            Assert.True(popover.IsClosed);
            Assert.Equal(1, Assert.Single(steps));
        }
        finally { QuickTagPopover.Current?.Close(); window.Close(); }
    });

    [Fact]
    public void GeneralRateAndTagEntryDoesNotRequestStarFocus() => RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
    {
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return page.IsPanelShown && page.PanelRow?.Entry.PostId == "43"
                && page.Panel is { IsLocalPictureExposed: true, CanExposeStageSections: true };
        }, "the picture in the Media panel");
        ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
        // Kürzelschema §Vorrang: Panelknöpfe nehmen keinen Fokus; der Videorahmen ist das Tastaturziel.
        Assert.True(panel.Frame.Focus());

        RateAndTagWindowFixture.PressR(window);
        QuickTagSurface? editor = null;
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            editor = panel.GetVisualDescendants().OfType<QuickTagSurface>().SingleOrDefault(surface => surface.IsEffectivelyVisible);
            return editor?.Input.IsKeyboardFocusWithin == true;
        }, "the focused tag input in the stage dock");
        QuickTagSurface shown = Assert.IsType<QuickTagSurface>(editor);
        Assert.True(panel.IsInlineTagSource(shown.Input));
        window.KeyTextInput("sample");
        Assert.Equal("sample", shown.Input.Text);
        Assert.True(shown.IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(Avalonia.Input.Key.D0)]
    [InlineData(Avalonia.Input.Key.D1)]
    [InlineData(Avalonia.Input.Key.D2)]
    [InlineData(Avalonia.Input.Key.D3)]
    [InlineData(Avalonia.Input.Key.D4)]
    [InlineData(Avalonia.Input.Key.D5)]
    public void ShiftDigitsWithoutAPlatformSymbolRemainNativeTextWhenTheRatingRouteDeclinesThem(Key digit)
    {
        TextBox field = new();
        KeyEventArgs key = Key(digit, KeyModifiers.Shift, field); // Linux may omit KeySymbol for this chord.
        Assert.Null(TextEntryKeys.TextOf(key)); // Never guess the layout-dependent punctuation.
        Assert.True(TextEntryKeys.TypesText(key));
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.Pass, QuickTagPopover.UnhandledKey(key, hasField: true));
        Assert.Null(QuickTagPopover.GuardedRootKey(key, _ => true, new Border(), hasField: true));
        Assert.False(TextEntryKeys.TypesText(Key(digit, KeyModifiers.Control, field)));
    }

    [Fact]
    public void TaggingRIncludesTheDecisionRowWithoutGivingItInitialFocus()
    {
        string source = Source("Desktop/Views/Tagging/TaggingPage.Tagging.cs");
        Assert.Contains("TagSelectionAsync(anchor, includeRating: true)", source);
        Assert.Contains("new RateAndTagRequest(TagsBlocked: blocked, FocusFallback: FocusGallery)", Source("Desktop/Shell/MainWindow.QuickTags.cs"));
    }

    // ---- Esc: at most two presses, from any element ---------------------------------------------------------------------------

    [Fact]
    public void EscapeClosesTheListThenClearsTextThenClosesThePopover()
    {
        using Fixture fixture = new();
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x",
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = Decision() });
        QuickTagSurface surface = popover.Surface!;
        surface.Input.Text = "cat";

        // With suggestions open the first Escape leaves the draft in the field.
        QuickTagKeyRoute first = QuickTagKeys.Route(Avalonia.Input.Key.Escape, KeyModifiers.None, QuickTagFocus.Field, listOpen: true, fieldEmpty: false,
            navigation: false, ShortcutPlatform.Linux);
        Assert.Equal(QuickTagKeyAction.CloseList, first.Action);
        Assert.True(surface.Execute(first));
        Assert.Equal("cat", surface.Input.Text);
        var clear = QuickTagKeys.Route(Avalonia.Input.Key.Escape, KeyModifiers.None, QuickTagFocus.Field, listOpen: false, fieldEmpty: false,
            navigation: false, ShortcutPlatform.Linux);
        Assert.Equal(QuickTagKeyAction.ClearField, clear.Action);
        Assert.True(surface.Execute(clear));
        Assert.True(string.IsNullOrEmpty(surface.Input.Text));
        Assert.False(popover.IsClosed);

        // The empty field closes the popover.
        QuickTagKeyRoute second = QuickTagKeys.Route(Avalonia.Input.Key.Escape, KeyModifiers.None, QuickTagFocus.Field, listOpen: false, fieldEmpty: true,
            navigation: false, ShortcutPlatform.Linux);
        Assert.Equal(QuickTagKeyAction.Close, second.Action);
        Assert.True(surface.Execute(second));
        Assert.Equal(QuickTagPopoverCloseReason.Closed, popover.Reason);
    }

    [Theory]
    [InlineData(QuickTagFocus.Suggestions)]
    [InlineData(QuickTagFocus.Assigned)]
    [InlineData(QuickTagFocus.Other)] // the stars, the favourite button, the ×, "Advanced…"
    public void EscOutsideTheFieldClosesAtOnce(object focus) =>
        Assert.Equal(QuickTagKeyAction.Close, QuickTagKeys.Route(Avalonia.Input.Key.Escape, KeyModifiers.None, (QuickTagFocus)focus, false, false, false,
            ShortcutPlatform.Linux).Action);

    [Fact]
    public async Task AnEscNothingInsideTookStillClosesThePopoverAtItsFrame()
    {
        using Fixture fixture = new();
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x",
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = Decision() });
        KeyEventArgs escape = Key(Avalonia.Input.Key.Escape);
        popover.Frame.RaiseEvent(escape);
        Assert.True(escape.Handled);
        Assert.Equal(QuickTagPopoverCloseReason.Closed, await popover.Result);
    }

    // ---- no key leaks: what nothing inside took stops at the frame -------------------------------------------------------------

    [Theory]
    [InlineData(Avalonia.Input.Key.Up)]
    [InlineData(Avalonia.Input.Key.Down)]
    [InlineData(Avalonia.Input.Key.PageDown)]
    [InlineData(Avalonia.Input.Key.M)]
    [InlineData(Avalonia.Input.Key.U)]
    [InlineData(Avalonia.Input.Key.R)]
    public void APageKeyInsideThePopoverNeverTravelsOnToThePageBehindIt(Key key)
    {
        QuickTagPopover popover = QuickTagPopover.CreateBlocked(new Border(), "provider.jpg", "reason",
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = Decision(initialFocus: QuickTagInitialFocus.TagInput) });
        try
        {
            // Handled at the frame: every handler further up (the anchor's page, the posts list, the tile grid) skips it.
            KeyEventArgs press = Key(key);
            popover.Frame.RaiseEvent(press);
            Assert.True(press.Handled, key + " left the popover unhandled");
            Assert.True(QuickTagPopover.ConsumesUnhandledKey(Key(key)));
            Assert.False(popover.IsClosed);
        }
        finally { popover.Close(); }
    }

    // ---- typing: text keys reach the field (Tom 17.11.2026, "typing in the input field in tagging does not work") ----------------------------
    // A real keyboard turns a key into text only when its KeyDown comes back UNHANDLED; the frame used to consume every key nothing inside had taken,
    // letters included, so the field showed the caret and got no character. Real keys carry their KeySymbol; the earlier tests built keys without it.

    private static KeyEventArgs Typed(Key key, string? symbol, KeyModifiers modifiers = KeyModifiers.None, object? source = null) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeySymbol = symbol, KeyModifiers = modifiers, Source = source };

    [Theory]
    [InlineData(Avalonia.Input.Key.M, "m", KeyModifiers.None)]
    [InlineData(Avalonia.Input.Key.R, "R", KeyModifiers.Shift)]
    [InlineData(Avalonia.Input.Key.D1, "1", KeyModifiers.None)]
    [InlineData(Avalonia.Input.Key.Space, " ", KeyModifiers.None)]
    [InlineData(Avalonia.Input.Key.OemComma, ",", KeyModifiers.None)]
    [InlineData(Avalonia.Input.Key.ImeProcessed, null, KeyModifiers.None)]
    [InlineData(Avalonia.Input.Key.DeadCharProcessed, null, KeyModifiers.None)]
    public void TextTypedIntoTheFieldLeavesTheFrameUnhandledSoThePlatformMakesItText(Key key, string? symbol, KeyModifiers modifiers)
    {
        using Fixture fixture = new();
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x",
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = Decision() });
        try
        {
            // A text box and a star inside the frame (the surface's own field needs a template, which needs an application): the key bubbles from
            // them to the frame's handlers as a real key does.
            TextBox field = new();
            ToggleButton star = new();
            popover.Frame.Child = new StackPanel { Children = { star, field } };
            KeyEventArgs press = Typed(key, symbol, modifiers);
            Assert.Equal(QuickTagPopover.UnhandledKeyAction.Pass, QuickTagPopover.UnhandledKey(Typed(key, symbol, modifiers, field), hasField: true));
            field.RaiseEvent(press);
            Assert.False(press.Handled, key + " typed into the field was marked handled: the platform would raise no TextInput for it");
            // The same key on the star stops at the frame (it goes into the field there, or is consumed when it types nothing).
            KeyEventArgs onStar = Typed(key, symbol, modifiers);
            star.RaiseEvent(onStar);
            Assert.True(onStar.Handled, key + " typed on the stars left the popover");
            Assert.False(popover.IsClosed);
        }
        finally { popover.Close(); }
    }

    [Theory]
    [InlineData(Avalonia.Input.Key.Up, null, KeyModifiers.None)]
    [InlineData(Avalonia.Input.Key.PageDown, null, KeyModifiers.None)]
    [InlineData(Avalonia.Input.Key.Enter, "\r", KeyModifiers.None)]
    [InlineData(Avalonia.Input.Key.M, "m", KeyModifiers.Control)]
    [InlineData(Avalonia.Input.Key.M, "m", KeyModifiers.Meta)]
    [InlineData(Avalonia.Input.Key.F5, null, KeyModifiers.None)]
    public void ACommandKeyFromTheFieldStillStopsAtTheFrame(Key key, string? symbol, KeyModifiers modifiers)
    {
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.Consume, QuickTagPopover.UnhandledKey(Typed(key, symbol, modifiers, new TextBox()), hasField: true));
        Assert.True(QuickTagPopover.ConsumesUnhandledKey(Typed(key, symbol, modifiers, new TextBox())));
    }

    [Fact]
    public void AltWithALetterTypesNothingOutsideMacOs()
    {
        if (OperatingSystem.IsMacOS()) return; // Option makes characters there (@ on a German layout)
        Assert.Null(TextEntryKeys.TextOf(Typed(Avalonia.Input.Key.Q, "q", KeyModifiers.Alt)));
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.Consume, QuickTagPopover.UnhandledKey(Typed(Avalonia.Input.Key.Q, "q", KeyModifiers.Alt, new TextBox()), hasField: true));
    }

    [Fact]
    public void TextTypedOnTheStarsOrAnotherPartGoesIntoTheFieldAndNeverLeavesThePopover()
    {
        ToggleButton star = new();
        // TG-02: R puts the keyboard on the stars; the letter is handled at the frame and typed into the field.
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.TypeIntoField, QuickTagPopover.UnhandledKey(Typed(Avalonia.Input.Key.Q, "q", source: star), hasField: true));
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.TypeIntoField, QuickTagPopover.UnhandledKey(Typed(Avalonia.Input.Key.D7, "7", source: new Button()), hasField: true));
        // A read-only text is no editor: its text goes into the field as well. A popover without a field (blocked) keeps consuming it; a composition
        // key without text has nothing to type.
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.TypeIntoField, QuickTagPopover.UnhandledKey(Typed(Avalonia.Input.Key.Q, "q", source: new TextBox { IsReadOnly = true }), hasField: true));
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.Consume, QuickTagPopover.UnhandledKey(Typed(Avalonia.Input.Key.Q, "q", source: star), hasField: false));
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.Consume, QuickTagPopover.UnhandledKey(Typed(Avalonia.Input.Key.ImeProcessed, null, source: star), hasField: true));
        Assert.Equal(QuickTagPopover.UnhandledKeyAction.Close, QuickTagPopover.UnhandledKey(Typed(Avalonia.Input.Key.Escape, null, source: star), hasField: true));
    }

    [Fact]
    public void TheWindowsKeyGuardLeavesTextToATextBoxAndSendsOtherTextToTheField()
    {
        Border frame = new();
        Button page = new();
        TextBox search = new();
        bool FromWindow(Visual _) => true;
        Assert.Null(QuickTagPopover.GuardedRootKey(Typed(Avalonia.Input.Key.Q, "q", source: search), FromWindow, frame, hasField: true));
        Assert.Equal(QuickTagPopover.GuardedKeyAction.TypeIntoField, QuickTagPopover.GuardedRootKey(Typed(Avalonia.Input.Key.Q, "q", source: page), FromWindow, frame, hasField: true));
        Assert.Equal(QuickTagPopover.GuardedKeyAction.Consume, QuickTagPopover.GuardedRootKey(Typed(Avalonia.Input.Key.Q, "q", source: page), FromWindow, frame, hasField: false));
        Assert.Equal(QuickTagPopover.GuardedKeyAction.Consume, QuickTagPopover.GuardedRootKey(Typed(Avalonia.Input.Key.Down, null, source: search), FromWindow, frame, hasField: true));
    }

    [Fact]
    public void TheRepeatsOfTheKeyThatOpenedThePopoverAreSwallowedUntilItsKeyUpAndANewPressTypes()
    {
        // The key events travel a real route (root -> field) through the application-wide class handlers, as a keyboard's do; a handled KeyDown means
        // the platform raises no TextInput for it (X11, Win32).
        QuickTagPopover.TrackHeldKeys();
        using Fixture fixture = new();
        TextBox field = new();
        Border root = new() { Child = field };
        KeyEventArgs Down() => Typed(Avalonia.Input.Key.R, "r");
        KeyEventArgs Up() => new() { RoutedEvent = InputElement.KeyUpEvent, Key = Avalonia.Input.Key.R, KeyModifiers = KeyModifiers.None };
        using QuickTagSession session = fixture.Session();
        QuickTagPopover popover = QuickTagPopover.Create(new Border(), session, "x",
            new QuickTagPopoverOptions { RestoreFocus = false, Decision = Decision() });
        try
        {
            // R goes down (it opens the popover) and is still held when the popover latches the keys that are down.
            KeyEventArgs press = Down();
            field.RaiseEvent(press);
            Assert.False(press.Handled);
            popover.LatchOpeningKeys();
            Assert.Contains(Avalonia.Input.Key.R, popover.OpeningKeys);
            // Held past the repeat delay: KeyDowns without a KeyUp, swallowed (no "rrr" in the field), and a TextInput right after one too.
            for (int repeat = 0; repeat < 3; repeat++)
            {
                KeyEventArgs again = Down();
                field.RaiseEvent(again);
                Assert.True(again.Handled, "repeat " + repeat + " of the opening R reached the field");
            }
            TextInputEventArgs text = new() { RoutedEvent = InputElement.TextInputEvent, Text = "r" };
            field.RaiseEvent(text);
            Assert.True(text.Handled);
            // Released, then pressed again on purpose: that R types.
            field.RaiseEvent(Up());
            Assert.DoesNotContain(Avalonia.Input.Key.R, popover.OpeningKeys);
            KeyEventArgs fresh = Down();
            field.RaiseEvent(fresh);
            Assert.False(fresh.Handled, "a new R after the release was swallowed");
            TextInputEventArgs typed = new() { RoutedEvent = InputElement.TextInputEvent, Text = "r" };
            field.RaiseEvent(typed);
            Assert.Equal("r", field.Text);
            field.RaiseEvent(Up());
        }
        finally { popover.Close(); }
        // Closed: no latch any more.
        KeyEventArgs after = Down();
        field.RaiseEvent(after);
        Assert.False(after.Handled);
        field.RaiseEvent(Up());
    }

    [Fact]
    public void TabAndALoneModifierStayWithTheKeyboardNavigationOfThePopover()
    {
        Assert.False(QuickTagPopover.ConsumesUnhandledKey(Key(Avalonia.Input.Key.Tab)));
        Assert.False(QuickTagPopover.ConsumesUnhandledKey(Key(Avalonia.Input.Key.Tab, KeyModifiers.Shift)));
        Assert.False(QuickTagPopover.ConsumesUnhandledKey(Key(Avalonia.Input.Key.LeftAlt)));
        Assert.False(QuickTagPopover.ConsumesUnhandledKey(Key(Avalonia.Input.Key.LeftShift)));
    }

    [Fact]
    public void TheWindowsKeyGuardClosesOnEscBringsTabInsideAndConsumesEveryOtherKeyOfTheWindowWhileOpen()
    {
        Border frame = new();
        Button inside = new();
        frame.Child = inside;
        Button page = new();
        bool FromWindow(Visual _) => true;

        Assert.Equal(QuickTagPopover.GuardedKeyAction.Close, QuickTagPopover.GuardedRootKey(Key(Avalonia.Input.Key.Escape, source: page), FromWindow, frame));
        Assert.Equal(QuickTagPopover.GuardedKeyAction.FocusInside, QuickTagPopover.GuardedRootKey(Key(Avalonia.Input.Key.Tab, source: page), FromWindow, frame));
        Assert.Equal(QuickTagPopover.GuardedKeyAction.Consume, QuickTagPopover.GuardedRootKey(Key(Avalonia.Input.Key.Down, source: page), FromWindow, frame));
        Assert.Equal(QuickTagPopover.GuardedKeyAction.Consume, QuickTagPopover.GuardedRootKey(Key(Avalonia.Input.Key.M, source: page), FromWindow, frame));
        // The popover's own keys (on a route that reaches the window), another popup's or window's keys, handled keys and lone modifiers stay alone.
        Assert.Null(QuickTagPopover.GuardedRootKey(Key(Avalonia.Input.Key.Down, source: inside), FromWindow, frame));
        Assert.Null(QuickTagPopover.GuardedRootKey(Key(Avalonia.Input.Key.Down, source: page), _ => false, frame));
        KeyEventArgs handled = Key(Avalonia.Input.Key.Down, source: page);
        handled.Handled = true;
        Assert.Null(QuickTagPopover.GuardedRootKey(handled, FromWindow, frame));
        Assert.Null(QuickTagPopover.GuardedRootKey(Key(Avalonia.Input.Key.LeftCtrl, source: page), FromWindow, frame));
    }

    // ---- the focus after a close ----------------------------------------------------------------------------------------------

    [Fact]
    public void TheFocusIsLostWhenItIsNowhereInsideThePopoverOnTheAnchorOrItsAncestorsAndKeptElsewhere()
    {
        Border frame = new() { Child = new Button() };
        Button anchor = new();
        ListBox list = new();
        StackPanel card = new() { Children = { anchor } };
        StackPanel page = new() { Children = { card } };
        Button other = new();
        page.Children.Add(other);
        static bool Usable(Control? control) => control != null;

        Assert.True(QuickTagPopover.FocusIsLost(null, anchor, frame, Usable));
        Assert.True(QuickTagPopover.FocusIsLost((Control)frame.Child!, anchor, frame, Usable)); // still inside the closed popover
        Assert.True(QuickTagPopover.FocusIsLost(anchor, anchor, frame, Usable));               // where the flyout's own hand-back put it
        Assert.True(QuickTagPopover.FocusIsLost(card, anchor, frame, Usable));                 // an ancestor of the anchor (the toolbar, the posts list)
        Assert.True(QuickTagPopover.FocusIsLost(other, anchor, frame, _ => false));            // gone or hidden
        Assert.False(QuickTagPopover.FocusIsLost(other, anchor, frame, Usable));               // put elsewhere on purpose: kept
        Assert.False(QuickTagPopover.FocusIsLost(list, anchor, frame, Usable));
    }

    [Fact]
    public void TheNearestFocusableOwnerOfTheAnchorTakesTheKeyboardWhenTheOriginIsGone()
    {
        // A thumbnail (not focusable) inside a post card (focusable): the card takes the keyboard.
        Panel card = new() { Focusable = true };
        Border thumbnail = new() { Focusable = false };
        card.Children.Add(thumbnail);
        StackPanel list = new() { Children = { card } };

        Assert.Same(card, QuickTagPopover.NearestFocusable(thumbnail, control => control != null));
        Assert.Null(QuickTagPopover.NearestFocusable(thumbnail, _ => false)); // nothing usable: the host's fallback decides
        Assert.Same(list.Children[0], card);
    }

    [Theory]
    [InlineData(QuickTagPopoverCloseReason.Closed, true)]
    [InlineData(QuickTagPopoverCloseReason.Dismissed, true)]
    [InlineData(QuickTagPopoverCloseReason.Stale, true)]
    [InlineData(QuickTagPopoverCloseReason.Detached, true)]
    [InlineData(QuickTagPopoverCloseReason.Advanced, false)]
    [InlineData(QuickTagPopoverCloseReason.Replaced, false)]
    public void EveryCloseButAdvancedAndAReplacementGivesTheKeyboardBack(object reason, bool restores) =>
        Assert.Equal(restores, QuickTagPopover.RestoresFocus((QuickTagPopoverCloseReason)reason));

    [Fact]
    public void AnOriginWithoutAWindowOrInAnotherPopupIsNoOrigin()
    {
        Assert.Null(QuickTagPopover.OriginOf(null, new Button()));
        Assert.Null(QuickTagPopover.OriginOf(null, null));
    }

    // ---- toggle: open, close, R again opens ------------------------------------------------------------------------------------

    [Fact]
    public void AHostsOpenFlagEndsSynchronouslyWithTheCloseSoTheNextROpensAgain()
    {
        using Fixture fixture = new();
        bool open = false;
        int opened = 0;
        QuickTagPopover? current = null;
        // The host's gate as the shell, the media page and the tagging page keep it: R is ignored while their popover is open.
        void PressR()
        {
            if (open) return;
            open = true;
            opened++;
            current = QuickTagPopover.Create(new Border(), fixture.Session(), "x",
                new QuickTagPopoverOptions { RestoreFocus = false, Decision = Decision() });
            current.WhenClosed(() => open = false);
        }

        PressR();
        Assert.Equal(1, opened);
        PressR(); // still open: the same popover
        Assert.Equal(1, opened);
        current!.Close(QuickTagPopoverCloseReason.Closed); // Esc or ×
        // No continuation has run yet (nothing awaited Result): the flag is already down.
        Assert.False(open);
        PressR();
        Assert.Equal(2, opened);
        current!.Close(QuickTagPopoverCloseReason.Dismissed); // a click outside
        Assert.False(open);
        PressR();
        Assert.Equal(3, opened);
        current!.Close();

        // A release registered after the close runs at once.
        bool late = false;
        current.WhenClosed(() => late = true);
        Assert.True(late);
    }

    [Fact]
    public void TheMediaHostReleasesItsOpenFlagWhenEscapeClosesThePopover() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
        {
            page.ApplyLayout(page.PageLayout with { Panel = false }, save: false);
            ContextGestures.Settle(window);
            Assert.False(page.IsPanelShown);
            Control tile = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
            Assert.True(tile.Focus());
            QuickTagPopover first = await RateAndTagWindowFixture.OpenEditorAsync(window);
            Assert.Same(first, window.MediaPageTagPopover);
            first.Surface!.Input.Dismiss();

            RateAndTagWindowFixture.Escape(window);
            Assert.Equal(QuickTagPopoverCloseReason.Closed, first.Reason);
            Assert.Null(window.MediaPageTagPopover);
            Assert.True(page.Grid.IsKeyboardFocusWithin);
            // OpenEditorAsync sends R before its first await, in the same dispatcher turn as Escape.
            QuickTagPopover second = await RateAndTagWindowFixture.OpenEditorAsync(window);
            Assert.NotSame(first, second);
            Assert.Same(second, window.MediaPageTagPopover);
        });

    // ---- R with a text selection --------------------------------------------------------------------------------------------

    [Fact]
    public void ATextSelectionInAPostDoesNotKeepABareLetterButKeepsCopyAndTheTextFieldKeepsEverything()
    {
        SelectableTextBlock text = new() { Text = "a post body to select" };
        text.SelectionStart = 0;
        text.SelectionEnd = 6;
        Assert.True(CommandRouter.IsNativeInput(text, Avalonia.Input.Key.R)); // the general rule is unchanged
        Assert.True(CommandRouter.OnlyTextSelectionHoldsKey(Key(Avalonia.Input.Key.R, source: text)));
        Assert.False(CommandRouter.OnlyTextSelectionHoldsKey(Key(Avalonia.Input.Key.C, KeyModifiers.Control, text)));
        Assert.False(CommandRouter.OnlyTextSelectionHoldsKey(Key(Avalonia.Input.Key.A, KeyModifiers.Meta, text)));
        Assert.False(CommandRouter.OnlyTextSelectionHoldsKey(Key(Avalonia.Input.Key.R, source: new TextBox())));
        SelectableTextBlock unselected = new() { Text = "nothing selected" };
        Assert.False(CommandRouter.IsNativeInput(unselected, Avalonia.Input.Key.R));
        Assert.False(CommandRouter.OnlyTextSelectionHoldsKey(Key(Avalonia.Input.Key.R, source: unselected)));
    }

    [Fact]
    public void TheReaderAndTheGalleryLetROutOfATextSelection()
    {
        Assert.Contains("AllowInTextSelection: true", Source("Desktop/Views/Archive/ArchivePage.RatingCommands.cs"));
        Assert.Contains("RequestRateAndTag, Priority: 200, AllowInTextSelection: true", Source("Desktop/GalleryViewer.cs"));
    }

    // ---- Esc on the other light-dismiss popups -------------------------------------------------------------------------------

    [Fact]
    public void EscClosesEveryOpenLightDismissPopupThatNothingInsideHandledItFor()
    {
        Assert.True(PopupEscape.ClosesOnEscape(Key(Avalonia.Input.Key.Escape), open: true, lightDismiss: true));
        Assert.False(PopupEscape.ClosesOnEscape(Key(Avalonia.Input.Key.Escape), open: true, lightDismiss: false)); // the quote preview, the hover enlargement
        Assert.False(PopupEscape.ClosesOnEscape(Key(Avalonia.Input.Key.Escape), open: false, lightDismiss: true));
        Assert.False(PopupEscape.ClosesOnEscape(Key(Avalonia.Input.Key.Escape, KeyModifiers.Shift), open: true, lightDismiss: true));
        KeyEventArgs taken = Key(Avalonia.Input.Key.Escape);
        taken.Handled = true; // a field that cleared its text, a list that closed first
        Assert.False(PopupEscape.ClosesOnEscape(taken, open: true, lightDismiss: true));
        Assert.Contains("MeowChan.Desktop.Controls.PopupEscape.Install();", Source("App.axaml.cs"));
    }

    internal static string Source(string relative, [CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative))).Replace("\r\n", "\n");
}

// R on the Media page, raised on the real source element (the tile's container, the grid, another control of the page), over the page fixture of the tile
// Enter tests.
[Collection("Booru exact navigation")]
public sealed class RateAndTagMediaPageKeyTests
{
    private static readonly int[] ThirdTile = [2];
    private static readonly int[] FirstTwoTiles = [0, 1];
    private sealed record Opened(MediaLibraryEntry Entry, Control Anchor, RateAndTagRequest Request);

    private static List<Opened> RecordPopovers(MediaTileEnterTests.Fixture fixture, Task? untilClosed = null)
    {
        List<Opened> opened = new();
        fixture.Page.TagPopoverAsync = (entry, anchor, _, _, request) => { opened.Add(new(entry, anchor, request)); return untilClosed ?? Task.CompletedTask; };
        return opened;
    }

    [Fact]
    public void ROnAFocusedTileThatIsNotSelectedMakesItTheSelectionAndOpensRateAndTagOnIt() => MediaTileEnterTests.Run(fixture =>
    {
        List<Opened> opened = RecordPopovers(fixture);
        fixture.Grid.SelectedIndex = 0; // Ctrl+arrow moved the focus and left the selection where it was

        fixture.Press(fixture.Container(2), Avalonia.Input.Key.R);

        Assert.True(fixture.LastHandled);
        Opened open = Assert.Single(opened);
        Assert.Same(fixture.Entries[2], open.Entry);
        Assert.Equal(QuickTagInitialFocus.TagInput, open.Request.InitialFocus);
        Assert.NotNull(open.Request.FocusFallback); // the grid takes the keyboard when the tile is gone after the close
        Assert.Equal(ThirdTile, fixture.Grid.Selection.SelectedIndexes.ToArray());
    });

    [Fact]
    public void ROnAFocusedTileWithNothingSelectedOpensRateAndTagOnItInsteadOfDoingNothing() => MediaTileEnterTests.Run(fixture =>
    {
        // The return from the gallery focuses a tile and selects none: R did nothing there.
        List<Opened> opened = RecordPopovers(fixture);
        fixture.Grid.SelectedIndex = -1;

        fixture.Press(fixture.Container(1), Avalonia.Input.Key.R);

        Assert.Same(fixture.Entries[1], Assert.Single(opened).Entry);
    });

    [Theory]
    [InlineData("media.rating.edit")]
    [InlineData("media.tags.edit")]
    public void PanelEntryFocusesTheTagInputAndKeepsItsOwnTargetDespiteGridSelection(string command) => MediaTileEnterTests.Run(fixture =>
    {
        TaskCompletionSource closed = new();
        List<Opened> opened = RecordPopovers(fixture, closed.Task);
        fixture.Grid.Selection.SelectRange(0, 1);
        Control origin = fixture.ShowPanelOn(2, withPicture: true);
        ReaderMediaSidebar panel = fixture.PanelView!;
        BooruComponentDispatcher.Wait(panel.MetadataTask, "the displayed panel revision");
        panel.ConfigureInfo(ReaderMediaPreferences.Default with { MediaSidebarInfo = "Off" });
        List<Action<Config>> settingsWrites = [];
        panel.SaveSidebarSetting = settingsWrites.Add;
        Assert.True(panel.Bounds.Height > 0 && panel.CanExposeStageSections);
        Assert.False(panel.Details.IsVisible);
        Assert.False(panel.InfoToggle.IsChecked);
        KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture(command));
        fixture.Press(origin, gesture.Key, gesture.KeyModifiers);

        Assert.True(fixture.LastHandled);
        Opened open = Assert.Single(opened);
        Assert.Same(fixture.Entries[2], open.Entry);
        Assert.Contains(panel, open.Anchor.GetVisualAncestors());
        Assert.True(open.Anchor.IsEffectivelyVisible);
        Assert.False(panel.Details.IsVisible);
        Assert.Equal(QuickTagInitialFocus.TagInput, open.Request.InitialFocus);
        Assert.Equal(FirstTwoTiles, fixture.Grid.Selection.SelectedIndexes.ToArray());
        closed.SetResult();
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.Details.IsVisible);
        Assert.False(panel.InfoToggle.IsChecked);
        Assert.Empty(settingsWrites);
    }, showWindow: true);

    [Fact]
    public void ROnATileWhoseFileIsNotSavedSaysSo() => MediaTileEnterTests.Run(fixture =>
    {
        List<Opened> opened = RecordPopovers(fixture);
        fixture.Press(fixture.Container(MediaTileEnterTests.Fixture.MissingIndex), Avalonia.Input.Key.R);
        Assert.Empty(opened);
        Assert.Equal(MediaMenuReasons.NotSaved, fixture.SelectionNote);
    });

    [Fact]
    public void ROnTheGridWithoutATileSaysWhyInsteadOfSilence() => MediaTileEnterTests.Run(fixture =>
    {
        List<Opened> opened = RecordPopovers(fixture);
        fixture.Grid.SelectedIndex = -1;
        fixture.Press(fixture.Grid, Avalonia.Input.Key.R);
        Assert.True(fixture.LastHandled);
        Assert.Empty(opened);
        Assert.Equal(MediaMenuReasons.Unavailable, fixture.SelectionNote);
    });

    // The key is raised by a control inside the page, so that it reaches the page's handler by its route with that control as the source
    // (RaiseEvent on the page itself would make the page the source, whatever the arguments say).
    private static KeyEventArgs KeyFrom(MediaTileEnterTests.Fixture fixture, Control source)
    {
        // The fixture hand-templates the tiles only; the page's own presenter is applied here so that its content is below the page in the visual tree.
        fixture.Page.ApplyTemplate();
        foreach (ContentPresenter presenter in fixture.Page.GetVisualDescendants().OfType<ContentPresenter>().Where(p => p.Parent == fixture.Page).ToArray()) presenter.UpdateChild();
        Panel host = fixture.Grid.GetVisualAncestors().OfType<Panel>().First();
        host.Children.Add(source);
        KeyEventArgs press = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.R, Source = source };
        Assert.Contains(fixture.Page, source.GetVisualAncestors());
        source.RaiseEvent(press);
        return press;
    }

    [Fact]
    public void ROnAnotherControlOfThePageLikeAFilterChipOpensRateAndTagForTheSelectedTile() => MediaTileEnterTests.Run(fixture =>
    {
        List<Opened> opened = RecordPopovers(fixture);
        fixture.Grid.SelectedIndex = 1;
        Button chip = new() { Name = "MediaFilterChip" }; // a chip, a sort or layout button: outside the grid's own route
        KeyEventArgs press = KeyFrom(fixture, chip);
        for (int attempt = 0; attempt < 50; attempt++) Dispatcher.UIThread.RunJobs();

        Assert.True(press.Handled);
        Assert.Same(fixture.Entries[1], Assert.Single(opened).Entry);
    });

    [Fact]
    public void RInATextFieldOfThePageStaysTyping() => MediaTileEnterTests.Run(fixture =>
    {
        List<Opened> opened = RecordPopovers(fixture);
        fixture.Grid.SelectedIndex = 1;
        KeyEventArgs press = KeyFrom(fixture, new TextBox());
        for (int attempt = 0; attempt < 50; attempt++) Dispatcher.UIThread.RunJobs();

        Assert.False(press.Handled);
        Assert.Empty(opened);
    });

    [Fact]
    public void RAfterThePopoverClosedOpensItAgain() => MediaTileEnterTests.Run(fixture =>
    {
        // Open → close (the host's task completes when the popover closed) → R again opens: no stale "open" state on the page.
        List<Opened> opened = RecordPopovers(fixture);
        fixture.Grid.SelectedIndex = 1;
        fixture.Press(fixture.Container(1), Avalonia.Input.Key.R);
        fixture.Press(fixture.Container(1), Avalonia.Input.Key.R);
        Assert.Equal(2, opened.Count);
        Assert.All(opened, open => Assert.Same(fixture.Entries[1], open.Entry));
    });

    [Fact]
    public void RWhileTheIndexIsBeingBuiltSaysSo() => MediaTileEnterTests.Run(fixture =>
    {
        List<Opened> opened = RecordPopovers(fixture);
        FieldInfo building = typeof(MediaPage).GetField("_building", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object? before = building.GetValue(fixture.Page);
        using CancellationTokenSource indexing = new();
        building.SetValue(fixture.Page, indexing);
        try
        {
            fixture.Grid.SelectedIndex = 1;
            fixture.Press(fixture.Container(1), Avalonia.Input.Key.R);
            Assert.Empty(opened);
            Assert.Equal(Texts.T("media.selection.reason.building"), fixture.SelectionNote);
        }
        finally { building.SetValue(fixture.Page, before); }
    });
}

// The gallery, the tagging page and the reader: what can run without a window, plus the routing contracts of the reader's R.
[Collection("Gallery viewer construction")]
public sealed class RateAndTagSurfaceTests : IDisposable
{
    public RateAndTagSurfaceTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string Source(string relative, [CallerFilePath] string sourcePath = "") => RateAndTagPopoverCloseTests.Source(relative, sourcePath);

    // ---- the reader -------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheReadersRWaitsForTheSelectedMediumAndExplainsAnEmptyPost() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var media = BooruComponentDispatcher.Wait(ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false));
        ArchivedThreadView view = RateAndTagWindowFixture.View(media);
        TaskCompletionSource<MediaAssetSnapshot> inventory = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using TempDirectory profile = new();
        BooruComponentDispatcher.Wait(RateAndTagWindowFixture.SeedAsync(profile.Path, view));
        ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token),
            (_, _) => Task.CompletedTask, _ => { }, (_, token) => inventory.Task.WaitAsync(token)) { IsAvailable = true };
        page.ApplyReaderMediaPreferences(ReaderMediaPreferences.Default with { Sidebar = false });
        Window window = new() { Width = 1200, Height = 800, Content = page };
        using TempDirectory tags = new();
        using ProfileLease lease = ProfileLease.Acquire(tags.Path);
        PrivateTagStore store = new(tags.Path, lease);
        List<GalleryEntry> targets = [];
        page.TagPopoverAsync = (entry, anchor, _, current, request) =>
        {
            targets.Add(entry);
            var target = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(entry));
            QuickTagSession session = new(QuickTagTarget.For(new MediaTagSession(target,
                () => new(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
                (_, _, _) => throw new InvalidOperationException("Unexpected tag write."),
                (_, _, _, _) => throw new InvalidOperationException("Unexpected tag write."))));
            return QuickTagPopover.Open(anchor, session, entry.Asset.OriginalFileName!, new QuickTagPopoverOptions
            {
                IsCurrent = current, RestoreFocus = true, FocusFallback = request.FocusFallback,
                Decision = new() { View = () => new(1, GalleryDecisionCoverage.None, null, false, true),
                    SetRating = _ => Task.CompletedTask, InitialFocus = request.InitialFocus }
            }).Result;
        };

        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(view.Summary.Id, preparedThread: view));
            window.UpdateLayout();
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            Assert.Equal(2, posts.ItemCount);
            FocusPost(0);
            RateAndTagWindowFixture.PressR(window);
            Assert.False(page.MediaLoadTask.IsCompleted);
            Assert.Empty(targets);
            Assert.Null(QuickTagPopover.Current);

            inventory.SetResult(media.Snapshot);
            BooruComponentDispatcher.Wait(page.MediaLoadTask);
            BooruComponentDispatcher.WaitUntil(() => QuickTagPopover.Current is { IsOpen: true, Surface.Input.IsKeyboardFocusWithin: true },
                "the reader's tag editor after the inventory arrives");
            GalleryEntry target = Assert.Single(targets);
            Assert.Equal(media.Asset.AssetId, target.Asset.AssetId);
            Assert.Equal("43", target.Post?.PostId);

            QuickTagPopover editor = QuickTagPopover.Current!;
            editor.Surface!.Input.Dismiss();
            RateAndTagWindowFixture.Escape(window);
            Assert.Equal(QuickTagPopoverCloseReason.Closed, editor.Reason);
            Assert.Null(QuickTagPopover.Current);
            Assert.True(posts.IsKeyboardFocusWithin);
            Assert.Equal("43", (posts.SelectedItem as ArchivePostRow)?.Id);

            FocusPost(1);
            RateAndTagWindowFixture.PressR(window);
            Assert.Equal(MediaMenuReasons.Unavailable, page.FindControl<TextBlock>("ArchiveMessage")!.Text);
            Assert.Single(targets);
            Assert.Null(QuickTagPopover.Current);

            void FocusPost(int index)
            {
                posts.SelectedIndex = index;
                posts.ScrollIntoView(index);
                BooruComponentDispatcher.WaitUntil(() =>
                {
                    window.UpdateLayout();
                    return posts.ContainerFromIndex(index) is Control card && (card.IsFocused || card.Focus());
                }, $"keyboard focus on reader post {index + 1}");
            }
        }
        finally
        {
            QuickTagPopover.Current?.Close();
            page.EndLifetime();
            window.Close();
            BooruComponentDispatcher.Wait(page.MediaLoadTask);
        }
    });

    [Fact]
    public void ReaderAndSidebarRouteRatingInTheTunnelBeforeSelectingControlsCanTypeAhead()
    {
        string rating = Source("Desktop/Views/Archive/ArchivePage.RatingCommands.cs");
        int tunnel = rating.IndexOf("pane.AddHandler(KeyDownEvent", StringComparison.Ordinal);
        Assert.True(tunnel >= 0);
        Assert.Contains("RoutingStrategies.Tunnel", rating[tunnel..]);
        Assert.DoesNotContain("pane.KeyDown +=", rating);

        string sidebar = Source("Desktop/Views/Archive/ArchivePage.MediaSidebar.cs");
        int sidebarRating = sidebar.IndexOf("RouteSidebarRatingKey(e)", StringComparison.Ordinal);
        int sidebarTunnel = sidebarRating < 0 ? -1 : sidebar.LastIndexOf("sidebar.AddHandler(KeyDownEvent", sidebarRating, StringComparison.Ordinal);
        int sidebarBubble = sidebarRating < 0 ? -1 : sidebar.IndexOf("RoutingStrategies.Bubble", sidebarRating, StringComparison.Ordinal);
        Assert.True(sidebarRating >= 0 && sidebarTunnel >= 0 && sidebarBubble > sidebarRating,
            "The sidebar must give R a tunnel route before its ListBox/type-ahead bubble route.");
        Assert.Contains("ReaderSelectionOwnsActivationKey(e)", sidebar[sidebarTunnel..sidebarBubble]);

        // The route is deliberately broad for reader controls (including a mouse-focused star/button),
        // but the shared router still leaves actual editors and dropdowns native.
        Assert.False(CommandRouter.IsNativeInput(new ListBoxItem(), Avalonia.Input.Key.R));
        Assert.False(CommandRouter.IsNativeInput(new Button(), Avalonia.Input.Key.R));
        Assert.True(CommandRouter.IsNativeInput(new TextBox(), Avalonia.Input.Key.R));
        Assert.True(CommandRouter.IsNativeInput(new ComboBox(), Avalonia.Input.Key.R));
    }

    [Fact]
    public void ReaderMediaAndPostFilterRoutesAreTunnelOnlyForOwnedKeys()
    {
        string reader = Source("Desktop/Views/Archive/ArchivePage.Reader.cs");
        int posts = reader.IndexOf("posts.AddHandler(KeyDownEvent", StringComparison.Ordinal);
        int postsEnd = posts < 0 ? -1 : reader.IndexOf("posts.AddHandler(PointerWheelChangedEvent", posts, StringComparison.Ordinal);
        Assert.True(posts >= 0 && postsEnd > posts);
        string postRoute = reader[posts..postsEnd];
        Assert.Contains("RoutingStrategies.Tunnel", postRoute);
        Assert.Contains("CommandRouter.IsRoutingContextActive(posts, e.Source)", postRoute);
        Assert.Contains("TryRouteFavoriteKey(posts, e)", postRoute);
        Assert.Contains("TryRouteArchiveMediaShortcut(posts, e)", postRoute);
        Assert.Contains("ReaderSelectionOwnsActivationKey(e)", postRoute);
        Assert.DoesNotContain("RoutingStrategies.Bubble", postRoute);

        string sidebar = Source("Desktop/Views/Archive/ArchivePage.MediaSidebar.cs");
        int selector = sidebar.IndexOf("TryRouteSidebarSelectionShortcut", StringComparison.Ordinal);
        int selectorEnd = selector < 0 ? -1 : sidebar.IndexOf("private void MoveMediaSidebarTo(Grid host)", selector, StringComparison.Ordinal);
        Assert.True(selector >= 0 && selectorEnd > selector);
        string sidebarRoute = sidebar[selector..selectorEnd];
        Assert.Contains("CommandRouter.IsRoutingContextActive(sidebar, e.Source)", sidebar[..selector]);
        Assert.Contains("TryRouteSidebarVideoKey(e)", sidebarRoute);
        Assert.Contains("TryRouteFavoriteKey(sidebar, e)", sidebarRoute);
        Assert.Contains("TryRouteArchiveMediaShortcut(sidebar, e)", sidebarRoute);
        Assert.Contains("sidebar.Strip", sidebarRoute);
        int helper = sidebar.IndexOf("private bool TryRouteSidebarSelectionShortcut", StringComparison.Ordinal);
        Assert.Contains("OnReaderViewKeyDown(sidebar, e);", sidebar[helper..selectorEnd]);
        Assert.Contains("return e.Handled;", sidebar[helper..selectorEnd]);
        Assert.Contains("ReaderSelectionOwnsActivationKey(e)", sidebarRoute);
        Assert.Contains("CommandRouter.IsNativeInput(e.Source, e.Key)", Source("Desktop/Views/Archive/ArchivePage.InlineVideo.cs"));

        string filters = Source("Desktop/Views/Archive/ArchivePage.PostFilter.cs");
        Assert.Contains("ArchiveReaderPane.AddHandler(KeyDownEvent, OnPostFilterKeyDown, RoutingStrategies.Tunnel);", filters);
        Assert.Contains("CommandRouter.IsRoutingContextActive(sender as Control ?? ArchiveReaderPane, e.Source)", filters);
        Assert.Contains("ReaderSelectionOwnsActivationKey(e)", filters);
    }

    public static IEnumerable<object[]> NativeInputBoundaries() =>
    [
        ["TextBox", Key.F, true], ["ComboBox", Key.F, true], ["NumericUpDown", Key.F, true],
        ["TextBox", Key.L, true], ["ComboBox", Key.L, true],
        ["ListBoxItem", Key.F, false], ["ListBoxItem", Key.L, false], ["Button", Key.F, false]
    ];

    [Theory, MemberData(nameof(NativeInputBoundaries))]
    public void TunnelRoutesUseNativeEditorsButRemainEligibleForSelectionItems(string controlName, Key key, bool native)
    {
        Control control = controlName switch
        {
            "TextBox" => new TextBox(),
            "ComboBox" => new ComboBox(),
            "NumericUpDown" => new NumericUpDown(),
            "ListBoxItem" => new ListBoxItem(),
            "Button" => new Button(),
            _ => throw new ArgumentOutOfRangeException(nameof(controlName))
        };
        Assert.Equal(native, CommandRouter.IsNativeInput(control, key));
    }

    // ---- the gallery ------------------------------------------------------------------------------------------------------

    private static GalleryEntry LooseImage()
    {
        var asset = new MediaAssetReference("asset", "image", "original", "loose.png", "/fixture/loose.png", 7,
            new string('a', 64), "https://fixture.invalid/loose.png", "loose.png", true);
        var manifest = new MediaAssetSnapshot("fixture", MediaManifestStatus.Available, 1, "generation", [asset]);
        return new(new(new("fixture", "b", "42"), manifest.Directory, asset.AssetId), manifest, asset, null, null, false, true);
    }

    [Fact]
    public void RInTheGalleryWhoseStarsCannotTakeTheKeyboardSaysWhyInsteadOfNothing() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        GalleryViewer viewer = new();
        List<string> said = new();
        viewer.MenuExplanationRequested += said.Add;
        typeof(GalleryViewer).GetField("_entry", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(viewer, LooseImage());
        viewer.SetRating(null, null, available: true); // the stars could rate it, but no window gives them the keyboard
        Assert.True(viewer.CanRateAndTag);

        viewer.RequestRateAndTag();
        for (int attempt = 0; attempt < 50; attempt++) Dispatcher.UIThread.RunJobs();

        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(said)));
    });

    // ---- the tagging page -------------------------------------------------------------------------------------------------

    private static void WithTaggingPage(Action<MeowChan.TaggingPage> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        string profile = Directory.CreateTempSubdirectory("meowchan-rate-and-tag-").FullName;
        DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        MeowChan.TaggingPage page = new(host);
        try { test(page); }
        finally
        {
            page.End();
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            try { Directory.Delete(profile, true); } catch (IOException) { }
        }
    });

    [Fact]
    public void RIsACommandOfTheTaggingPageAndSaysWhyWhenNothingCanBeRatedAndTagged() => WithTaggingPage(page =>
    {
        Assert.Contains("tagging", EffectiveShortcutBindings.ExecutionContexts("media.rating.edit"));
        page.RateAndTagByKeyAsync(null).GetAwaiter().GetResult();
        Assert.True(page.StatusText.IsVisible);
        Assert.False(string.IsNullOrWhiteSpace(page.StatusText.Text));
        Assert.Null(page.TagPopover);
    });

    [Fact]
    public void TheTaggingListRoutesRBeforeItsOwnCommandsAndTheStarsComeFromTheShell() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, media, host) =>
        {
            MediaLibraryTileRow source = Assert.IsType<MediaLibraryTileRow>(media.Grid.SelectedItem);
            TagQueueItem target = Assert.IsType<TagQueueItem>(TagQueueItem.From(source.Entry, DateTimeOffset.UnixEpoch));
            TagQueueItem other = target with { AssetId = "other-fixture-asset", MediaId = "other-fixture-media" };
            await host.EnqueueTagQueueAsync([other, target]);
            Assert.True(window.ShowTaggingPage());
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            await BooruTestSupport.WaitAsync(() => !page.IsBusy && page.Rows.Count == 2, "tagging queue visible");
            page.RestorePanelEnabled(false);
            ContextGestures.Settle(window);
            Assert.False(page.IsPanelShown);
            page.ShownList.SelectedItem = page.Rows.Single(row => row.Key == other.Key);
            TaggingQueueRow focused = Assert.Single(page.Rows, row => row.Key == target.Key);
            page.ShownList.ScrollIntoView(focused);
            ContextGestures.Settle(window);
            Control row = Assert.IsAssignableFrom<Control>(page.ShownList.ContainerFromItem(focused));
            Assert.True(row.Focus(NavigationMethod.Tab));

            QuickTagPopover editor = await RateAndTagWindowFixture.OpenEditorAsync(window);
            Assert.Same(focused, page.ShownList.SelectedItem);
            GalleryDecisionRow decisions = Assert.IsType<GalleryDecisionRow>(editor.DecisionRow);
            Assert.Equal(5, decisions.StarButtons.Count);
            Assert.All(decisions.StarButtons, star => Assert.True(star.IsEffectivelyVisible && star.IsEffectivelyEnabled));
            editor.Close();
        }, duplicateBytes: false);

}
