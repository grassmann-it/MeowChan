using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TaggingPageProgressLayoutTests
{
    private static readonly double[] Widths = [800, 950, 1280, 1920];
    private static readonly string[] ProgressKeys =
        ["tagging.page.progress.compact", "tagging.page.progress.reviewed", "tagging.page.progress", "tagging.page.progressName", "tagging.page.percent"];

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void TheHostedProgressFitsAndFollowsTheLanguage(double scale) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        AvaloniaLocator.CurrentMutable.Bind<FontManagerOptions>().ToConstant(ReaderFonts.ManagerOptions());
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            TaggingPagePanel = false, TaggingPagePanelClosedWide = true
        }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await session.StartAsync();
            TagQueueItem[] items = Enumerable.Range(1, 201).Select(Item).ToArray();
            await session.EnqueueTagQueueAsync(items);
            await session.SetTagQueueStatesAsync([KeyValuePair.Create(items[0].Key, TagQueueState.Done),
                KeyValuePair.Create(items[1].Key, TagQueueState.Skipped)]);
            await using MainWindow window = new(session) { Height = 640, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.SetRenderScaling(scale);
            Assert.Equal(scale, window.RenderScaling);
            Button footer = window.FindControl<Button>("TaggingNavigationButton")!;
            await BooruTestSupport.WaitAsync(() => footer.IsEffectivelyEnabled, "Tagging navigation is enabled");
            footer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => window.TaggingPage is { IsBusy: false, Queue.Count: 201 }, "Tagging queue is loaded");

            TaggingPage page = window.TaggingPage!;
            TaggingHeader header = page.Header;
            ProgressBar bar = header.GetVisualDescendants().OfType<ProgressBar>()
                .Single(control => AutomationProperties.GetAutomationId(control) == "TaggingProgressBar");
            ToolTip.SetShowDelay(bar, 0);
            TextBlock count = page.ProgressText;
            string[] languages = ["en", "de", .. Texts.BundledPackCodes()];
            Assert.Equal(12, languages.Distinct().Count());

            foreach (double width in Widths)
            {
                BooruReviewTestPlatform.Resize(window, width);
                Assert.InRange(window.Bounds.Width, width - 1 / scale, width + 1 / scale);
                page.StartButton.Focus(NavigationMethod.Tab);
                Assert.True(page.StartButton.IsFocused);
                bool translatedWhileOpen = false;
                foreach (string language in languages)
                {
                    HoverTrack();
                    ToolTip before = VisibleTip();
                    string beforeText = Assert.IsType<string>(before.Content);

                    ReaderFonts.Apply(Application.Current!, language);
                    Texts.SetLanguage(language);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();

                    Assert.Equal(language, Texts.Language);
                    foreach (string key in ProgressKeys)
                        Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), language + " · " + key);
                    string label = Texts.T("tagging.page.progress.reviewed", 2, 201);
                    string compact = Texts.T("tagging.page.progress.compact", 2, 201);
                    string breakdown = Texts.T("tagging.page.progress", 199, 1, 1);
                    string percent = Texts.T("tagging.page.percent", 0d);
                    string name = Texts.T("tagging.page.progressName");
                    Assert.Equal(compact, count.Text);
                    Assert.Equal(name + " · " + label, AutomationProperties.GetName(count));
                    Assert.Equal(breakdown, AutomationProperties.GetHelpText(count));
                    Assert.Equal(breakdown, ToolTip.GetTip(count));
                    Assert.Equal(name, AutomationProperties.GetName(bar));
                    Assert.Equal(percent + " · " + breakdown, ToolTip.GetTip(bar));
                    Assert.Equal(label + " · " + percent + " · " + breakdown, AutomationProperties.GetHelpText(bar));
                    Assert.Equal(200d / 201, bar.Value, 8);
                    // A font or language change can move the track away from the pointer and retire its popup.
                    bool stayedOpen = ToolTip.GetIsOpen(bar);
                    if (!stayedOpen) HoverTrack();
                    ToolTip openTip = VisibleTip();
                    Assert.Equal(percent + " · " + breakdown, openTip.Content);
                    translatedWhileOpen |= stayedOpen && ReferenceEquals(before, openTip) && !Equals(beforeText, openTip.Content);

                    CheckGeometry(header, bar, count, page.StartButton, $"{language}/{width}/{scale}");
                    if (width == 950) Assert.True(bar.Bounds.Width >= TaggingHeaderSettings.ProgressTrackMin - 1);
                    if (width == 1920 && language == "en") Assert.InRange(bar.Bounds.Width, 359, 361);
                    if (width == 800)
                    {
                        if (language == "en")
                        {
                            DockPanel progress = Assert.IsAssignableFrom<DockPanel>(count.GetVisualParent());
                            Rect slot = progress.Bounds;
                            double initialWidth = count.Bounds.Width;
                            count.Text = Texts.T("tagging.page.progress.compact", 200, 201);
                            header.InvalidateMeasure(); // The queue render invalidates the header after setting the count.
                            window.UpdateLayout();
                            Assert.Equal(slot, progress.Bounds);
                            Assert.Equal(initialWidth, count.Bounds.Width, precision: 1);
                            CheckGeometry(header, bar, count, page.StartButton, $"{language}/{width}/{scale} (count grew in the same slot)");
                        }

                        // Exercise the widest numeric format in the arranged header without persisting a 50,000-row queue.
                        // Changing the denominator also changes the reserved slot, as in TaggingPage.Render.
                        var counter = Assert.IsType<TaggingHeaderCounter>(count);
                        string maximum = Texts.T("tagging.page.progress.compact",
                            Config.TagQueueLimitMaximum, Config.TagQueueLimitMaximum);
                        counter.Text = maximum;
                        counter.Reserve(maximum);
                        header.InvalidateMetrics();
                        window.UpdateLayout();
                        CheckGeometry(header, bar, count, page.StartButton, $"{language}/{width}/{scale} (queue limit)");
                        counter.Text = compact;
                        counter.Reserve(Texts.T("tagging.page.progress.compact", 201, 201));
                        header.InvalidateMetrics();
                        window.UpdateLayout();
                    }
                }
                Assert.True(translatedWhileOpen, $"No visible tooltip changed language at {width} DIP and scale {scale}.");
                window.MouseMove(new Point(1, 1));
            }

            void HoverTrack()
            {
                window.MouseMove(new Point(1, 1));
                window.MouseMove(BoundsIn(bar, window).Center);
                Assert.True(bar.IsPointerOver);
                Assert.True(ToolTip.GetIsOpen(bar));
            }

            ToolTip VisibleTip()
            {
                Popup popup = Assert.Single(window.OpenedPopups, popup => ReferenceEquals(popup.PlacementTarget, bar));
                return Assert.IsType<ToolTip>(popup.Child);
            }
        }
    });

    private static void CheckGeometry(TaggingHeader header, ProgressBar bar, TextBlock count, Button startButton, string stage)
    {
        Rect track = BoundsIn(bar, header);
        Rect number = BoundsIn(count, header);
        Rect start = BoundsIn(startButton, header);
        Rect available = new Rect(header.Bounds.Size).Inflate(1);
        Assert.True(bar.IsEffectivelyVisible && count.IsEffectivelyVisible, stage);
        Assert.InRange(track.Height, 3, 5);
        Assert.True(available.Contains(track), $"{stage} · {track}");
        Assert.InRange(track.Width, TaggingHeaderSettings.ProgressTrackFloor - 1, TaggingHeaderSettings.ProgressTrackMax + 1);
        Assert.True(available.Contains(number), $"{stage} · {number}");
        Assert.InRange(number.X - track.Right, 3, 5);
        Assert.True(Math.Abs(track.Center.Y - start.Center.Y) <= 1, $"{stage} start {start} track {track} count {number}");
        Assert.InRange(track.X - start.Right, 7, 9);
        Assert.InRange(Math.Abs(number.Center.Y - track.Center.Y), 0, 1);
        TextLayout layout = count.TextLayout;
        Assert.True(layout.WidthIncludingTrailingWhitespace >= 1 && layout.WidthIncludingTrailingWhitespace <= number.Width + 1,
            $"{stage} · '{count.Text}' · {count.FontFamily} at {count.FontSize} DIP · text {layout.WidthIncludingTrailingWhitespace:0.##} DIP "
            + $"({layout.Width:0.##} without trailing whitespace), desired {count.DesiredSize.Width:0.##}, allocated {number.Width:0.##} DIP");
        Assert.False(Assert.Single(count.TextLayout.TextLines).HasCollapsed, stage);
    }

    private static Rect BoundsIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static TagQueueItem Item(int number) => new(new ResourceId("4chan", "g", "123"), "/tagging/fixture",
        "asset-" + number, number.ToString("x64"), number, "media-" + number, "original", "1", null, null, null,
        false, null, "file-" + number + ".png", SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UnixEpoch.AddSeconds(number));
}
