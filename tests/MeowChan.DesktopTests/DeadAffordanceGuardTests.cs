using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

/// <summary>
/// The guard of the dead-affordance audit (15.11.2026), run on every page and view that can be built without a window: nothing may look like
/// something to press (chip, link, icon square, tag pill, hand cursor) and do nothing. A control passes by being a button that acts, by sitting inside
/// an item that acts, by being a static <c>chip-badge</c>, or by carrying the explicit mark <c>read-only</c> (<see cref="WorkspaceChips.MarkReadOnly{T}"/>).
/// The pages are built empty, so what a page makes from its data later is covered by <see cref="DeadAffordanceGuard.Offenders"/> in the tests
/// that fill a page; windows (the dialogs) need a platform and are covered where they are built.
/// </summary>
[Collection("Gallery viewer construction")]
public sealed class DeadAffordanceGuardTests
{
    // The pages and views built without a window. RequireWiring is false for a view whose owner connects its buttons.
    private static IEnumerable<(string Name, Func<Control> Build, bool RequireWiring)> Pages()
    {
        yield return ("RulesPage", () => new MeowChan.RulesPage(), true);
        yield return ("PluginsPage", () => new MeowChan.PluginsPage(), true);
        yield return ("SettingsEditor", () => new MeowChan.SettingsEditor(), true);
        yield return ("StatisticsPage", () => new MeowChan.StatisticsPage(), true);
        yield return ("StatusPage", () => new MeowChan.StatusPage(), true);
        yield return ("DiagnosticsPage", () => new MeowChan.DiagnosticsPage(), true);
        yield return ("SourcesPage", () => new MeowChan.SourcesPage(), true);
        yield return ("ArchivePage", () => new MeowChan.ArchivePage(), true);
        yield return ("MediaPage", () => new MeowChan.MediaPage(_ => throw new InvalidOperationException("The guard must not open archive data.")), true);
        yield return ("ShortcutBindingsEditor", () => new MeowChan.Desktop.Views.Shortcuts.ShortcutBindingsEditor(), true);
        yield return ("GalleryViewer", () => new MeowChan.Desktop.GalleryViewer(), true);
        yield return ("ReaderMediaSidebar", () => new MeowChan.Desktop.ReaderMediaSidebar(), false);
        // Item views, built without data (their owner binds the data and wires the buttons).
        yield return ("ArchiveAttachmentView", () => new MeowChan.Desktop.ArchiveAttachmentView(), false);
        yield return ("MediaLibraryTileView", () => new MeowChan.Desktop.MediaLibraryTileView(), false);
        yield return ("ArchiveMediaTileView", () => new MeowChan.Desktop.ArchiveMediaTileView(), false);
    }

    public static IEnumerable<object[]> PageNames() => Pages().Select(page => new object[] { page.Name });

    /// <summary>
    /// The design tokens (WorkspaceStyles) as application resources, the way the pages find them in the product; no theme, no window. Always this
    /// test's own application: another test may have left an application without the tokens in the root locator (an AppBuilder setup without
    /// starting), which a "use what is there" check would pick up in a combined run.
    /// </summary>
    private static void EnsureTokens()
    {
        TokenApplication.Bind();
    }

    // Known offenders of pages that other work packages own, as "Page: part of the control's path". Empty while all of them are fixed or marked.
    private static readonly string[] Known = [];

    [Theory]
    [MemberData(nameof(PageNames))]
    public void NothingOnAPageLooksPressableAndDoesNothing(string name) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        EnsureTokens();
        var entry = Pages().First(page => page.Name == name);
        Control page = entry.Build();
        try
        {
            string[] offenders = DeadAffordanceGuard.Offenders(page, entry.RequireWiring)
                .Where(line => !Known.Any(known => line.StartsWith(known, StringComparison.Ordinal) || line.Contains(known, StringComparison.Ordinal))).ToArray();
            Assert.True(offenders.Length == 0,
                name + " has controls that look pressable and do nothing (make them act, or mark a decorative chip read-only):\n" + string.Join("\n", offenders));
        }
        finally { (page as IDisposable)?.Dispose(); }
    });

    [Fact]
    public void QuoteCardKeepsItsHitSurfaceAndDynamicThemeBinding() => WithCursors(() =>
    {
        EnsureTokens();
        ArchivePage page = new();
        try
        {
            Border card = page.FindControl<Border>("QuotePreviewCard")!;
            Assert.NotNull(card.Background);
            Assert.True(card.IsHitTestVisible);
            Assert.NotNull(card.Cursor);
            Assert.True(DeadAffordanceGuard.Handles(card, InputElement.PointerReleasedEvent));

            card.Resources["Reader.Card"] = Avalonia.Media.Brushes.Magenta;
            Assert.Same(Avalonia.Media.Brushes.Magenta, card.Background);
            card.Resources["Reader.Card"] = Avalonia.Media.Brushes.Cyan;
            Assert.Same(Avalonia.Media.Brushes.Cyan, card.Background);
        }
        finally { page.EndLifetime(); }
    });

    [Fact]
    public void QuoteMediaReceivesInputEvenWhereItsChildrenDoNotDraw() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: false);
        const string fileName = "quote.png";
        MediaAssetReference asset = new("quote", "quote", "original", fileName, fileName, 1, "", "", fileName, true);
        MediaAssetSnapshot manifest = new("fixture", MediaManifestStatus.Available, 1, "fixture", [asset]);
        GalleryEntry entry = new(new(new("fixture", "b", "42"), manifest.Directory, asset.AssetId),
            manifest, asset, null, null, false, false);
        // Hold the decode so the reserved frame is visible with only its loading text drawn.
        TaskCompletionSource<Bitmap?> decode = new();
        ArchiveAttachmentRow row = new(new CapturedAttachment(0, "quote", OriginalFileName: fileName))
        {
            LoadSized = (_, _, _) => decode.Task
        };
        row.SetDisplayEntry(entry);
        List<(GalleryEntry Entry, Control Origin)> opened = [];
        QuotePreviewMedia preview = new()
        {
            OpenGalleryAsync = (target, origin) =>
            {
                opened.Add((target, origin));
                return Task.CompletedTask;
            }
        };
        SelectableTextBlock quote = new() { Text = "Quoted post", Focusable = true };
        Border card = new() { Background = Brushes.Transparent, Child = new StackPanel { Children = { preview.View, quote } } };
        Window window = new() { Width = 320, Height = 240, Content = card };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            preview.Show(row, 1, new Size(224, 168), 1, ReaderInlineVideoOptions.Default);
            ContextGestures.Settle(window);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            BooruComponentDispatcher.DrainJobs();

            Point blank = new(12, 132);
            Point position = Assert.IsType<Point>(preview.Frame.TranslatePoint(blank, window));
            Assert.Same(preview.Frame, window.InputHitTest(position));
            ContextGestures.DoubleClick(preview.Frame, blank);
            Assert.Same(preview.Frame, window.FocusManager?.GetFocusedElement());
            var pointerOpen = Assert.Single(opened);
            Assert.Same(entry, pointerOpen.Entry);
            Assert.Same(preview.Frame, pointerOpen.Origin);

            ContextGestures.KeyStroke(preview.Frame, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(2, opened.Count);
            Assert.Same(entry, opened[1].Entry);
            Assert.Same(preview.Frame, opened[1].Origin);

            ContextGestures.KeyStroke(quote, Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Assert.Equal("Quoted post", quote.SelectedText);
            Assert.Equal(2, opened.Count);

            preview.ShowNote("Unavailable");
            ContextGestures.Settle(window);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            BooruComponentDispatcher.DrainJobs();
            Assert.False(preview.Frame.IsEffectivelyVisible);
            Assert.Same(card, window.InputHitTest(position));
        }
        finally
        {
            decode.TrySetResult(null);
            BooruComponentDispatcher.RunWithCleanup(() => BooruComponentDispatcher.Wait(preview.CloseForShutdownAsync()), window.Close);
        }
    });

    // ---- the guard itself: what it accepts and what it reports ----

    private static void WithCursors(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        test();
    });

    private static IReadOnlyList<string> Guard(params Control[] children)
    {
        StackPanel root = new();
        foreach (Control child in children) root.Children.Add(child);
        return DeadAffordanceGuard.Offenders(root);
    }

    [Fact]
    public void AChipThatNothingHandlesIsReportedAndTheWaysToActOrToBeStaticAreAccepted() => WithCursors(() =>
    {
        Assert.Single(Guard(new Border { Classes = { "chip" } }));
        Assert.Single(Guard(new TextBlock { Classes = { "link" } }));
        Assert.Single(Guard(new Border { Classes = { "tag-pill" } }));
        // Acting: a pointer handler, a button that is enabled, a chip inside an item that acts.
        Border handled = new() { Classes = { "chip" } };
        handled.Tapped += (_, _) => { };
        Assert.Empty(Guard(handled));
        Assert.Empty(Guard(new Button { Classes = { "chip" } }));
        Assert.Empty(Guard(new ToggleButton { Classes = { "icon-square" } }));
        Border inside = new() { Classes = { "chip" } };
        Assert.Empty(Guard(new Button { Content = inside }));
        Assert.Empty(Guard(new ListBox { Items = { new ListBoxItem { Content = new Border { Classes = { "chip" } } } } }));
        // Static on purpose: the badge, and anything explicitly marked read-only.
        Assert.Empty(Guard(WorkspaceChips.CreateBadge("Fact", "v1")));
        Assert.Empty(Guard(WorkspaceChips.MarkReadOnly(new Border { Classes = { "chip" } })));
    });

    [Fact]
    public void ADisabledButtonIsAcceptedOnlyWhenSomethingIsWiredToIt() => WithCursors(() =>
    {
        Assert.Single(Guard(new Button { Classes = { "icon-square" }, IsEnabled = false }));
        Button clicked = new() { Classes = { "icon-square" }, IsEnabled = false };
        clicked.Click += (_, _) => { };
        Assert.Empty(Guard(clicked));
        Assert.Empty(Guard(new Button { Classes = { "link" }, IsEnabled = false, Command = new MeowChan.Desktop.Commands.DelegateCommand(() => { }) }));
        // A view built without its owner does not have to be wired yet.
        Assert.Empty(DeadAffordanceGuard.Offenders(new Button { Classes = { "icon-square" }, IsEnabled = false }, requireWiring: false));
    });

    [Fact]
    public void AHandCursorNeedsSomethingThatActsUnderIt() => WithCursors(() =>
    {
        Assert.Single(Guard(new Border { Cursor = new Cursor(StandardCursorType.Hand) }));
        Assert.Empty(Guard(new Border { Cursor = new Cursor(StandardCursorType.Arrow) }));
        Border pressed = new() { Cursor = new Cursor(StandardCursorType.Hand), Background = Avalonia.Media.Brushes.Transparent };
        pressed.PointerPressed += (_, _) => { };
        // The frame acts, so the picture inside it with the same cursor is part of it.
        Border picture = new() { Cursor = new Cursor(StandardCursorType.Hand) };
        pressed.Child = picture;
        Assert.Empty(Guard(pressed));
    });

    // Class 1 of the bug-class audit (16.11.): an element with a hand cursor that presses on its own but has no Background is hit only where it draws
    // (the glyphs of a text block), so a click in its padding falls through to the tile or the line behind it.
    [Fact]
    public void APressableControlWithoutABackgroundIsReportedAndATransparentOneIsAccepted() => WithCursors(() =>
    {
        TextBlock bare = new() { Cursor = new Cursor(StandardCursorType.Hand) };
        bare.PointerPressed += (_, _) => { };
        Assert.Single(Guard(bare));
        Border bareBorder = new() { Cursor = new Cursor(StandardCursorType.Hand) };
        bareBorder.PointerPressed += (_, _) => { };
        Assert.Single(Guard(bareBorder));
        TextBlock filled = new() { Cursor = new Cursor(StandardCursorType.Hand), Background = Avalonia.Media.Brushes.Transparent };
        filled.PointerPressed += (_, _) => { };
        Assert.Empty(Guard(filled));
    });

    // The two instances of the audit: the rating segment of the gallery info line and the rating caption of an archive tile.
    [Fact]
    public void TheRatingSegmentAndTheTileCaptionPressOnTheirWholeBox() => WithCursors(() =>
    {
        // The info line's segment is a button now (it presses on its whole box and has a Click handler); the guard accepts it.
        Button status = MeowChan.Desktop.GalleryViewer.MakeRatingStatusInteractive(new TextBlock(), () => { });
        Assert.Equal(Avalonia.Media.Brushes.Transparent, status.Background);
        Assert.Empty(Guard(status));
        TextBlock caption = new MeowChan.Desktop.ArchiveMediaTileView().RatingCaption;
        Assert.NotNull(caption.Background);
        Assert.NotNull(caption.Cursor);
        Assert.Empty(DeadAffordanceGuard.Offenders(caption)); // the caption is a child of its tile: judged on its own
    });

    [Fact]
    public void TheReadOnlyMarkIsPlainAndAClassNothingElseUses()
    {
        Assert.Equal("read-only", WorkspaceChips.ReadOnly);
        Border chip = WorkspaceChips.MarkReadOnly(WorkspaceChips.MarkOwn(new Border()));
        Assert.Contains("read-only", chip.Classes);
        Assert.Contains("chip", chip.Classes);
    }
}
