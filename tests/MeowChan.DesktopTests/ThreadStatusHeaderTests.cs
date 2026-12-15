using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ThreadStatusHeaderTests
{
    [Theory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData("de", false)]
    [InlineData("de", true)]
    public void BothHeadersPresentTheSameSnapshotAndTheReaderTitleStaysPut(string language, bool light) =>
        DownloadWindowFixture.Run(async fixture =>
        {
            MainWindow window = fixture.Window;
            window.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
            BooruReviewTestPlatform.Resize(window, 1380);
            DesktopThreadEntry watching = ThreadStatusPresenterTests.Entry(1);
            fixture.ShowThreads([watching], watching.WatchId);
            fixture.Select(watching.WatchId);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.Layout();

            ThreadStatus inspector = fixture.Find<ThreadStatus>("InspectorThreadStatus");
            Assert.True(inspector.MenuButton.IsEffectivelyVisible && inspector.MenuButton.Bounds.Height >= 28);
            var expected = inspector.Presentation;
            var expectedName = AutomationProperties.GetName(inspector.MenuButton);
            MenuItem[] downloadItems = MenuItems(Assert.IsType<ContextMenu>(inspector.CreateMenu?.Invoke()));
            Assert.Contains(downloadItems, item => AutomationProperties.GetAutomationId(item) == "watch.check");
            Assert.DoesNotContain(downloadItems, item => AutomationProperties.GetAutomationId(item) == "thread.details");

            DesktopThreadEntry failed = ThreadStatusPresenterTests.Entry(7);
            fixture.ShowThreads([failed], failed.WatchId);
            Assert.Equal(ThreadStatusKind.MediaFailed, inspector.Presentation?.Kind);
            Capture(window, "downloads-status-fehler-1380", language, light);
            fixture.ShowThreads([watching], watching.WatchId);

            ArchivePage page = window.ArchivePage;
            page.IsReadable = true;
            ThreadSnapshot snapshot = watching.Snapshot;
            var summary = new ArchiveThreadSummary(snapshot.Id, snapshot.Url, snapshot.Title, snapshot.DownloadDirectory,
                snapshot.SourceState, true, ThreadStatusPresenterTests.Now.AddMinutes(-3), ThreadStatusPresenterTests.Now, 1, 1);
            var archived = new ArchivedThreadView(summary,
                [new CapturedPost("1", 1, PostFieldPresence.All, Subject: summary.Title, Html: "A captured post")],
                decimalPostOrder: false);
            await page.OpenReaderOnThreadAsync(snapshot.Id,
                () => page.OpenReaderRequested?.Invoke(fixture.Threads), archived).WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.True(page.IsLargeReader);
            fixture.Layout();

            var reader = page.FindControl<ThreadStatus>("ArchiveReaderThreadStatus")!;
            var title = page.FindControl<TrimTipTextBlock>("ArchiveReaderTitle")!;
            var header = page.FindControl<HeaderBar>("ReaderHeaderBar")!;
            Assert.Equal(expected, reader.Presentation);
            Assert.Equal(expectedName, AutomationProperties.GetName(reader.MenuButton));
            Assert.Contains(MenuItems(Assert.IsType<ContextMenu>(reader.CreateMenu?.Invoke())),
                item => AutomationProperties.GetAutomationId(item) == "thread.details");

            fixture.SetSessionPaused(true);
            Publish(watching);
            Assert.Equal(ThreadStatusKind.Paused, reader.Presentation?.Kind);
            Assert.Equal(reader.Presentation, inspector.Presentation);
            Assert.EndsWith(" · " + reader.Label, Assert.Single(window.VisibleThreads).Status);
            var origin = fixture.Find<InlineLinkRow>("InspectorOriginLinks").Children.OfType<InlineLinkText>().First(link => link.IsVisible);
            Color originColor = Assert.IsAssignableFrom<ISolidColorBrush>(origin.Foreground).Color;
            foreach (ThreadStatus status in new[] { inspector, reader })
            {
                Assert.Equal(FontWeight.Normal, status.LabelControl.FontWeight);
                Assert.Equal(originColor, Assert.IsAssignableFrom<ISolidColorBrush>(status.LabelControl.Foreground).Color);
            }
            fixture.SetSessionPaused(false);
            Publish(watching);

            foreach (int width in new[] { 1920, 1380, 900, 640 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Publish(watching);
                Rect titleBounds = Bounds(title, header);
                Capture(window, $"reader-status-ruhe-{width}", language, light);

                Publish(ThreadStatusPresenterTests.Entry(3));
                Assert.Equal(ThreadStatusKind.Saving, reader.Presentation?.Kind);
                Assert.Equal(titleBounds, Bounds(title, header));
                bool compact = width < ReaderHeaderDetails.CompactStatusBelow || reader.Bounds.Width < 105;
                Assert.Equal(compact ? "12 / 64" : Texts.T("reader.status.saving", 12, 64), reader.Label);
                Assert.Equal(reader.Presentation!.AutomationName, AutomationProperties.GetName(reader.MenuButton));
                Capture(window, $"reader-status-laden-{width}", language, light);

                // D55: once all 64 of 64 media are saved, the header returns to idle instead of sticking on "Saving 64 of 64".
                Publish(watching with
                {
                    Snapshot = watching.Snapshot with
                    {
                        Activity = ThreadActivity.Downloading,
                        Downloads = new DownloadCounts(0, 1)
                    }
                });
                Assert.Equal(ThreadStatusKind.Watching, reader.Presentation?.Kind);
                Assert.Equal(Texts.T("reader.status.watching"), reader.Label);

                Publish(failed);
                Assert.Equal(ThreadStatusKind.MediaFailed, reader.Presentation?.Kind);
                Assert.Equal(titleBounds, Bounds(title, header));
                Assert.True(reader.MenuButton.IsEffectivelyVisible && reader.MenuButton.Bounds.Height >= 28);
                Assert.True(reader.MenuButton.Bounds.Width >= 28);
                Assert.True(new Rect(header.Bounds.Size).Inflate(0.5).Contains(Bounds(reader.MenuButton, header)));
                Assert.False(Assert.Single(reader.LabelControl.TextLayout.TextLines).HasCollapsed);
                Assert.Contains(summary.Title, Assert.IsType<string>(ToolTip.GetTip(title)));
                Capture(window, $"reader-status-fehler-{width}", language, light);
            }

            Button button = reader.MenuButton;
            foreach ((Key key, PhysicalKey physical, RawInputModifiers modifiers) in new[]
            {
                (Key.Enter, PhysicalKey.Enter, RawInputModifiers.None),
                (Key.Space, PhysicalKey.Space, RawInputModifiers.None),
                (Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt)
            })
            {
                ContextGestures.KeyStroke(button, key, physical, modifiers);
                ContextMenu menu = Assert.IsType<ContextMenu>(button.ContextMenu);
                Assert.True(menu.IsOpen);
                menu.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                fixture.Layout();
                Assert.False(menu.IsOpen);
                Assert.True(button.IsFocused);
            }

            if (Environment.GetEnvironmentVariable("MEOW_R88_CAPTURE") is { Length: > 0 })
            {
                foreach (int width in light || language == "de" ? new[] { 1380 } : new[] { 1920, 1380, 900 })
                {
                    BooruReviewTestPlatform.Resize(window, width);
                    for (int state = 1; state <= 15; state++)
                    {
                        if (state <= 11)
                        {
                            using ThreadRow row = new(ThreadStatusPresenterTests.Entry(state));
                            CaptureState(state, row);
                        }
                        else
                        {
                            CaptureState(state, null);
                        }
                    }

                    void CaptureState(int state, ThreadRow? row)
                    {
                        var source = state switch
                        {
                            13 => MeowChan.Interfaces.ThreadSourceState.Archived,
                            14 => MeowChan.Interfaces.ThreadSourceState.NotFound,
                            _ => MeowChan.Interfaces.ThreadSourceState.Active
                        };
                        var shown = ThreadStatusPresenter.Present(row, state == 5, source, ThreadStatusPresenterTests.Now,
                            loading: state == 15);
                        reader.Present(state, shown, announce: false);
                        fixture.Layout();
                        Assert.True(reader.IsEffectivelyVisible && reader.Label == shown.Label);
                        Capture(window, $"reader-status-{state:D2}-{width}", language, light);
                    }
                }
            }

            void Publish(DesktopThreadEntry entry)
            {
                fixture.ShowThreads([entry], entry.WatchId);
                var published = (Action?)typeof(DesktopSessionHost)
                    .GetField(nameof(DesktopSessionHost.ProjectionPublished), BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(window.SessionHost);
                Assert.NotNull(published);
                published.Invoke();
                fixture.Layout();
            }
        }, language: language);

    [Fact]
    public void TheMenuUsesTheChosenCommandsAndAnExactTimeTooltip() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using ThreadRow row = new(ThreadStatusPresenterTests.Entry(9));
            ThreadStatusMenuNote note = ThreadStatusPresenter.MenuNote(row, false, ThreadStatusPresenterTests.Now);
            var menu = ThreadStatus.BuildMenu(note, ThreadStatusCommand.Retry | ThreadStatusCommand.ShowInDownloads,
                _ => { }, "reader");
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, menu.Placement);
            Assert.Equal(288, menu.Width);
            Assert.Equal(8, menu.VerticalOffset);
            MenuItem[] items = MenuItems(menu);
            Assert.Equal(new[] { "ThreadStatusNote", "watch.retry-media", "thread.details" },
                items.Select(AutomationProperties.GetAutomationId));
            Assert.False(items[0].IsEnabled);
            Assert.False(items[0].Focusable);
            Assert.Contains(TimestampText.Detail(ThreadStatusPresenterTests.Now.AddMinutes(-2)),
                Assert.IsType<string>(ToolTip.GetTip(items[0])));
            Assert.Equal(CommandCatalog.Label("watch.retry-media"), AutomationProperties.GetName(items[1]));
            Assert.Equal(Texts.T("reader.status.confirmInDownloads"), AutomationProperties.GetName(items[2]));
            Assert.All(items.Skip(1), item => Assert.True(item.IsEnabled));

            MenuItem busy = MenuItems(ThreadStatus.BuildMenu(note, ThreadStatusCommand.Retry,
                _ => { }, "reader", busy: true))[1];
            Assert.False(busy.IsEnabled);
            Assert.Contains(Assert.IsType<StackPanel>(busy.Header).Children.OfType<TextBlock>(),
                text => text.Text == Texts.T("archive.command.busy"));
        }
        finally { Texts.SetLanguage(previous); }
    });

    [Fact]
    public void UnwatchedStatesAreTextAndExposeNoMenuButton() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var status = new ThreadStatus();
        foreach (var source in new[]
        {
            MeowChan.Interfaces.ThreadSourceState.Active,
            MeowChan.Interfaces.ThreadSourceState.Archived,
            MeowChan.Interfaces.ThreadSourceState.NotFound
        })
        {
            status.Present(source, ThreadStatusPresenter.Present(null, false, source, ThreadStatusPresenterTests.Now));
            Assert.False(status.MenuButton.IsVisible);
            Assert.False(status.LabelControl.Focusable);
            Assert.Equal(AccessibilityView.Content, AutomationProperties.GetAccessibilityView(status.LabelControl));
            Assert.Contains(TimestampText.Detail(ThreadStatusPresenterTests.Now), AutomationProperties.GetHelpText(status.LabelControl));
        }
        status.Present("starting", ThreadStatusPresenter.Present(null, false, loading: true));
        Assert.False(status.MenuButton.IsVisible);
        Assert.Equal(Texts.T("shell.lastKnownStatus"), status.Label);
    });

    private static MenuItem[] MenuItems(ContextMenu menu) => Assert.IsAssignableFrom<IEnumerable<Control>>(menu.ItemsSource)
        .OfType<MenuItem>().ToArray();

    private static Rect Bounds(Control child, Control root) => new(child.TranslatePoint(default, root)!.Value, child.Bounds.Size);

    private static void Capture(Window window, string name, string language, bool light)
    {
        if (Environment.GetEnvironmentVariable("MEOW_R88_CAPTURE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        window.UpdateLayout();
        using var frame = Assert.IsType<Avalonia.Media.Imaging.WriteableBitmap>(window.CaptureRenderedFrame());
        frame.Save(Path.Combine(directory, name + $"-{language}-{(light ? "hell" : "dunkel")}.png"));
    }
}
