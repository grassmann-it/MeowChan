using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ThreadFavoriteHeaderTests
{
    private static readonly DesktopThreadEntry Entry = DownloadWindowFixture.Thread(42);
    private static readonly ResourceId ThreadId = Entry.Snapshot.Id;
    private static readonly string LongTitle = string.Join(" ", Enumerable.Repeat("Long thread title", 24));

    [Fact]
    public void SavingTheTitleFavoritePreservesFocusOnAnotherControl() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaskCompletionSource saved = new();
        ThreadFavoriteAction action = new(ThreadId);
        action.SetState(marked: false, available: true, error: null);
        action.ToggleAsync = async () =>
        {
            action.SetState(marked: false, available: false, error: null);
            await saved.Task;
            action.SetState(marked: true, available: true, error: null);
        };
        ArchiveThreadFavoriteButton heart = new() { UseTitlePresentation = true, DataContext = action };
        Button next = new();
        Window window = new() { Content = new StackPanel { Children = { heart, next } } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        try
        {
            Assert.True(heart.Focus(NavigationMethod.Tab));
            Press(window, Key.Space);
            Assert.False(heart.IsEnabled);
            Assert.True(next.Focus(NavigationMethod.Tab));

            saved.SetResult();
            BooruComponentDispatcher.DrainJobs();

            Assert.True(heart.IsEnabled);
            Assert.True(FavoriteStar.MarkOf(heart.Content));
            Assert.Same(next, window.FocusManager!.GetFocusedElement());
        }
        finally { window.Close(); }
    });

    [Fact]
    public void HeaderHeartsToggleAndTrackTheShortcutAndArchiveCardAtNarrowWidths() =>
        DownloadWindowFixture.Run(async fixture =>
        {
            MainWindow window = fixture.Window;
            window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
            fixture.ShowThreads([Entry with { Snapshot = Entry.Snapshot with { Title = LongTitle } }, DownloadWindowFixture.Thread(43)]);
            fixture.Select(42);
            fixture.CallWindow("OpenWorkspaceDetails");
            Grid workspace = fixture.Find<Grid>("WorkspaceContentGrid");
            workspace.ColumnDefinitions[2].Width = new GridLength(Config.DownloadsInspectorDockWidthMinimum);
            fixture.Layout();

            var inspector = fixture.Find<ArchiveThreadFavoriteButton>("InspectorThreadFavorite");
            var inspectorTitle = fixture.Find<InlineLinkText>("InspectorThreadTitleLink");
            var inspectorHeader = fixture.Find<Control>("InspectorTitleRow");
            Assert.Equal(Config.DownloadsInspectorDockWidthMinimum, fixture.Find<Border>("WorkspaceInspector").Bounds.Width, 1);
            Assert.Null(fixture.WindowField<ArchivePage?>("_archivePage"));
            AssertHeart(inspector, marked: true);
            Assert.True(Assert.Single(inspectorTitle.TextLayout.TextLines).HasCollapsed);
            AssertHeartBeforeTitle(inspectorHeader, inspector, inspectorTitle, expectedWidth: 28);
            Assert.True(inspector.Focus(NavigationMethod.Tab));

            ClickHeart(inspector);
            await WaitForMark(inspector, marked: false);
            AssertHeart(inspector, marked: false);

            var read = fixture.Find<Button>("InspectorReadPosts");
            Assert.True(read.IsEnabled);
            Click(read);
            ArchivePage page = window.ArchivePage;
            await BooruTestSupport.WaitAsync(() => page.IsLargeReader && page.CurrentThread?.Summary.Id == ThreadId && !page.IsBusy,
                "the Downloads reader");
            Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
            pane.Width = 320;
            fixture.Layout();

            var favorite = page.FindControl<ArchiveThreadFavoriteButton>("ArchiveReaderTitleFavorite")!;
            var readerTitle = page.FindControl<TrimTipTextBlock>("ArchiveReaderTitle")!;
            var readerHeader = page.FindControl<HeaderBar>("ReaderHeaderBar")!;
            Button downloadStatus = Assert.Single(readerHeader.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "ReaderDownloadStatus");
            Assert.True(downloadStatus.IsEffectivelyVisible && downloadStatus.Focusable);
            Assert.Equal(new CornerRadius(0), downloadStatus.CornerRadius);
            Assert.DoesNotContain("chip", downloadStatus.Classes);
            Assert.Contains(downloadStatus.GetVisualDescendants().OfType<IconGlyph>(), glyph => glyph.Role == WorkspaceIcons.ChevronDown);
            Assert.Equal(320, pane.Bounds.Width, 1);
            AssertHeart(favorite, marked: false);
            Assert.True(readerTitle.IsTrimmed);
            AssertHeartBeforeTitle(readerHeader, favorite, readerTitle, expectedWidth: 24);
            Assert.True(BoundsIn(readerTitle, readerHeader).Right <= BoundsIn(downloadStatus, readerHeader).Left);

            var back = page.FindControl<Button>("ArchiveCloseReader")!;
            Assert.True(BoundsIn(back, readerHeader).Right <= BoundsIn(favorite, readerHeader).Left);
            Assert.True(back.Focus(NavigationMethod.Tab));
            Press(window, Key.Tab);
            Assert.True(favorite.IsFocused);
            ClickHeart(favorite);
            await WaitForMark(favorite, marked: true);
            AssertHeart(favorite, marked: true);
            Assert.True(FavoriteStar.MarkOf(inspector.Content));

            ShortcutBindingsSection before = ShortcutService.CurrentSection;
            try
            {
                ShortcutService.Publish(before.Set("thread.favorite-toggle", [ShortcutGesture.Parse("Ctrl+Shift+F")]));
                Assert.True(favorite.Focus(NavigationMethod.Tab));
                Press(window, Key.F, RawInputModifiers.Control | RawInputModifiers.Shift);
                await WaitForMark(favorite, marked: false);
                AssertHeart(favorite, marked: false);
            }
            finally { ShortcutService.Publish(before); }

            pane.ClearValue(Layoutable.WidthProperty);
            Click(back);
            fixture.Layout();
            AssertHeart(inspector, marked: false);

            Click(fixture.Find<Button>("ArchiveNavigationButton"));
            page.ArchiveLayoutPreference = "List";
            ListBox threads = page.FindControl<ListBox>("ArchiveThreads")!;
            ArchiveThreadFavoriteButton? CardHeart() => threads.GetVisualDescendants().OfType<ArchiveThreadFavoriteButton>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && button.IsEnabled
                    && button.DataContext is ArchiveThreadRow row && row.Summary.Id == ThreadId);
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return CardHeart() != null;
            }, "the archive list favorite action");
            ArchiveThreadFavoriteButton cardFavorite = CardHeart()!;
            Click(cardFavorite);
            await WaitForMark(cardFavorite, marked: true);

            Click(fixture.Find<Button>("DownloadsNavigationButton"));
            fixture.Select(42);
            fixture.Layout();
            AssertHeart(inspector, marked: true);
            fixture.Select(42, 43);
            Assert.False(inspector.IsEffectivelyVisible);
            fixture.Select(43);
            AssertHeart(inspector, marked: false);

            async Task WaitForMark(ArchiveThreadFavoriteButton button, bool marked)
            {
                await BooruTestSupport.WaitAsync(() => button.IsEnabled && FavoriteStar.MarkOf(button.Content) == marked,
                    $"favorite mark {marked} on {button.Name}");
                Assert.Equal(marked, window.SessionHost.GetPublishedThreadFavoriteSnapshot().Snapshot!.Threads.Contains(ThreadId));
            }
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), seed: SeedAsync);

    private static async Task SeedAsync(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new(ThreadId, Entry.Snapshot.Url, LongTitle, ThreadSourceState.Archived,
            DateTimeOffset.UtcNow, Path.Combine(profile, "fixture-media"),
            [new CapturedPost("42", 1, PostFieldPresence.All, Subject: LongTitle, Html: "Saved post")]));
        File.WriteAllText(Path.Combine(profile, "thread-favorites.json"),
            JsonSerializer.Serialize(new { Version = 1, Revision = 1, Threads = new[] { ThreadId } }));
    }

    private static void AssertHeart(ArchiveThreadFavoriteButton button, bool marked)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable && button.IsTabStop);
        var icon = Assert.IsType<Border>(button.Content);
        Assert.Equal(marked, FavoriteStar.MarkOf(icon));
        Assert.Equal(16, icon.Width);
        Assert.Equal(16, icon.Height);
        Assert.Equal(marked ? WorkspaceIcons.HeartFilled : WorkspaceIcons.Heart, Assert.IsType<IconGlyph>(icon.Child).Role);
        string label = marked ? "Remove thread from favorites" : "Add thread to favorites";
        Assert.Equal(label, ToolTip.GetTip(button));
        Assert.Equal(label, AutomationProperties.GetName(button));
    }

    private static void AssertHeartBeforeTitle(Control header, Control favorite, Control title, double expectedWidth)
    {
        Rect titleBox = BoundsIn(title, header), favoriteBox = BoundsIn(favorite, header);
        Assert.Equal(expectedWidth, favoriteBox.Width, 1);
        Assert.InRange(titleBox.Left - favoriteBox.Right, 3, 5);
        Assert.InRange(Math.Abs(favoriteBox.Center.Y - titleBox.Center.Y), 0, 1);
        Assert.True(new Rect(header.Bounds.Size).Inflate(1).Contains(favoriteBox));
    }

    private static Rect BoundsIn(Control control, Visual root) =>
        new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void ClickHeart(Button button)
    {
        TopLevel root = TopLevel.GetTopLevel(button)!;
        Point center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), root)!.Value;
        root.MouseMove(center);
        root.MouseDown(center, MouseButton.Left);
        root.MouseUp(center, MouseButton.Left);
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
    }
}
