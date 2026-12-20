using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class StatisticsCurrentRatesLayoutTests
{
    [Theory]
    [InlineData(440, 1, false)]
    [InlineData(640, 2, true)]
    [InlineData(760, 3, false)]
    [InlineData(950, 3, true)]
    [InlineData(1280, 3, false)]
    [InlineData(1920, 3, true)]
    public void CardsKeepEqualWidthsAndAlignedPairsAtEachWindowWidth(double width, int columns, bool light) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AvaloniaLocator.CurrentMutable.Bind<FontManagerOptions>().ToConstant(ReaderFonts.ManagerOptions());
        using StatisticsPage page = new();
        page.SetHosted(true);
        string previousLanguage = Texts.Language;
        Window window = new() { Width = width, Height = 600, Content = page, RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark };
        try
        {
            window.Show();
            UniformGrid row = page.FindControl<UniformGrid>("CurrentRates")!;
            Border[] cards = [page.FindControl<Border>("NetworkRates")!, page.FindControl<Border>("DiskRates")!, page.FindControl<Border>("RequestRate")!];
            TextBlock[] titles = [FindText("NetworkRatesTitle"), FindText("DiskRatesTitle"), FindText("RequestsTitle")];
            TextBlock[] values =
                [FindText("NetValue"), FindText("NetUpValue"), FindText("DiskReadValue"), FindText("DiskWriteValue"), FindText("RequestsValue")];
            TextBlock[] captions =
                [FindText("NetCaption"), FindText("NetUpCaption"), FindText("DiskReadCaption"), FindText("DiskWriteCaption"), FindText("RequestsCaption")];
            TextBlock history = FindText("HistoryTitle");
            TextBlock peak = FindText("PeakText");
            TextBlock[] scales = [FindText("NetScale"), FindText("DiskWriteScale"), FindText("DiskReadScale")];
            Assert.All(values, value => Assert.Equal("—", value.Text));

            string[] languages = ["en", "de", .. Texts.BundledPackCodes()];
            IoSeries sampled = new(1, 1, [0], [0], [0], [0], [0]);
            IoSeries traffic = new(2, 2, [0, 10240], [0, 0], [0, 4096], [0, 2048], [0, 1]);
            foreach (string language in languages)
            {
                ReaderFonts.Apply(Application.Current!, language);
                Texts.SetLanguage(language);
                string[] titleKeys = ["stats.header.networkTitle", "stats.header.diskTitle", "stats.metric.requests"];
                string[] captionKeys = ["stats.header.down", "stats.header.up", "stats.header.read", "stats.header.write", "stats.requestsPerSecond"];
                Assert.Equal(titleKeys.Select(key => Texts.T(key)), titles.Select(title => title.Text));
                Assert.Equal(captionKeys.Select(key => Texts.T(key)), captions.Select(caption => caption.Text));
                if (language == "ru") Assert.Equal("В секунду", captions[^1].Text);

                page.Apply(new IoStatsSnapshot { RetentionDays = 30 });
                CheckValues("—", "—", "—", "—", "—");
                page.Apply(new IoStatsSnapshot { RetentionDays = 30, Series = sampled, HasFreshSample = true });
                CheckValues("0 B/s", "0 B/s", "0 B/s", "0 B/s", IoStatsDisplay.RequestRate(0));

                page.Apply(new IoStatsSnapshot
                {
                    RetentionDays = 30, Series = traffic, HasFreshSample = true,
                    Rate = new(NetDown: double.MaxValue, NetUp: 2048, DiskRead: 3 * 1024 * 1024, DiskWrite: 4L * 1024 * 1024 * 1024, Requests: 1234)
                });
                CheckValues(">999 YiB/s", "2 KiB/s", "3 MiB/s", "4 GiB/s", IoStatsDisplay.RequestRate(1234));
                if (width >= 950) CheckHistoryAlignment();

                page.Apply(new IoStatsSnapshot
                {
                    RetentionDays = 30, Series = sampled, HasFreshSample = true,
                    Rate = new(NetDown: 5, NetUp: 1536, DiskRead: 7, DiskWrite: double.MaxValue, Requests: 8.5)
                });
                CheckValues("5 B/s", 1.5.ToString(Texts.Culture) + " KiB/s", "7 B/s", ">999 YiB/s", IoStatsDisplay.RequestRate(8.5));
            }

            if (columns > 1)
            {
                TextBlock[] rateValues = values[..4];
                if (width >= 1280)
                    foreach (TextBlock value in rateValues) value.FontSize = 28;
                page.Apply(new IoStatsSnapshot { RetentionDays = 30, Series = sampled, HasFreshSample = true });
                window.UpdateLayout();
                Rect[] slots = rateValues.Select(BoundsInRow).ToArray();

                page.Apply(new IoStatsSnapshot
                {
                    RetentionDays = 30, Series = sampled, HasFreshSample = true,
                    Rate = new(NetDown: 9.99 * 1048576, NetUp: double.MaxValue,
                        DiskRead: 99.9 * 1048576, DiskWrite: 999 * 1048576, Requests: 0)
                });
                window.UpdateLayout();
                Assert.Equal(slots, rateValues.Select(BoundsInRow));
                Assert.All(rateValues, value => Assert.True(value.TextLayout.Width <= value.Bounds.Width + 1));
            }

            TextBlock FindText(string name) => page.FindControl<TextBlock>(name)!;

            void CheckValues(params string[] expected)
            {
                window.UpdateLayout();
                Assert.Equal(expected, values.Select(value => value.Text));
                Assert.Equal(columns, row.Columns);
                Rect rowBounds = InPage(row);
                Assert.True(rowBounds.Left >= 0 && rowBounds.Right <= page.Bounds.Width + 1);
                for (int i = 0; i < cards.Length; i++)
                {
                    Border card = cards[i];
                    Assert.InRange(card.Bounds.Width - cards[0].Bounds.Width, -1, 1);
                    Assert.True(card.Bounds.Width > 0 && card.Bounds.Right <= row.Bounds.Width + 1);
                    Assert.NotNull(card.Background);
                    Assert.NotNull(card.BorderBrush);
                    Assert.True(card.Bounds.Contains(BoundsInRow(titles[i])));
                    if (i >= columns) Assert.True(card.Bounds.Top - cards[i - columns].Bounds.Bottom >= 7.5);
                    if (i % columns != 0)
                    {
                        Assert.Equal(cards[i - 1].Bounds.Top, card.Bounds.Top);
                        Assert.True(card.Bounds.Left - cards[i - 1].Bounds.Right >= 7.5);
                    }
                }
                for (int i = 0; i < values.Length; i++)
                {
                    TextBlock label = captions[i], value = values[i];
                    Rect labelBounds = BoundsInRow(label), valueBounds = BoundsInRow(value);
                    Rect card = cards[i / 2].Bounds;
                    Assert.Equal(TextAlignment.Left, label.TextAlignment);
                    Assert.Equal(label.TextAlignment, value.TextAlignment);
                    Assert.Equal(labelBounds.Left, valueBounds.Left);
                    Assert.True(labelBounds.Bottom <= valueBounds.Top);
                    Assert.True(card.Contains(labelBounds) && card.Contains(valueBounds));
                    Assert.NotNull(value.FontFeatures);
                    Assert.Contains(value.FontFeatures, feature => feature.Tag == "tnum");
                }
                CheckSideBySide(values[0], values[1]);
                CheckSideBySide(values[2], values[3]);
                Assert.All(values.Concat(captions).Concat(titles), CheckTextFits);
            }

            void CheckSideBySide(TextBlock first, TextBlock second)
            {
                Rect leading = BoundsInRow(first), trailing = BoundsInRow(second);
                Assert.Equal(leading.Top, trailing.Top);
                Assert.True(leading.Right <= trailing.Left);
            }

            void CheckHistoryAlignment()
            {
                Control bar = page.FindControl<Control>("HistoryBar")!;
                Control reset = page.FindControl<Control>("StatisticsActions")!;
                Rect historyBounds = InPage(history), resetBounds = InPage(reset), peakBounds = InPage(peak);
                Assert.True(peak.IsVisible && page.ResetIsReachable);
                Assert.True(historyBounds.Right <= resetBounds.Left && resetBounds.Right <= peakBounds.Left);
                Assert.InRange(historyBounds.Center.Y - resetBounds.Center.Y, -1, 1);
                Assert.InRange(peakBounds.Center.Y - resetBounds.Center.Y, -1, 1);
                Assert.InRange(InPage(bar).Right - peakBounds.Right, -1, 1);
                Assert.All(scales, scale =>
                {
                    Assert.InRange(InPage(scale).Right - peakBounds.Right, -1, 1);
                    CheckTextFits(scale);
                });
                CheckTextFits(history);
                CheckTextFits(peak);
            }

            static void CheckTextFits(TextBlock text)
            {
                Assert.True(text.TextLayout.Width <= text.Bounds.Width + 1 && text.TextLayout.Height <= text.Bounds.Height + 1,
                    $"Clipped text: {text.Text}; bounds: {text.Bounds}; language: {Texts.Language}");
                Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed);
            }

            Rect InPage(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
            Rect BoundsInRow(TextBlock text) => new(text.TranslatePoint(default, row)!.Value, text.Bounds.Size);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void CurrentRatesFollowTheHubThroughCadenceChangesDelayedTicksAndMeasuredIdle() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        IoManualClock clock = new(DateTimeOffset.UnixEpoch);
        IoFakeSource source = new();
        using IoStatsHub hub = new(source, clock, new IoStatsOptions { Persist = false, SampleIntervalMs = 1000 });
        using IoStatsSubscription claim = hub.Subscribe(IoStatsVisibility.Window);
        using StatisticsPage page = new();
        page.Attach(hub, null);

        Assert.Equal(0, ShowRate(false, "—").Series.Count);
        source.Add("4chan", net: 1024);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, ShowRate(true, "1 KiB/s").Series.Count);

        hub.Configure(hub.Options with { SampleIntervalMs = 2000 });
        Assert.Equal(0, ShowRate(false, "—").Series.Count);
        source.Add("4chan", net: 4096);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, ShowRate(true, "2 KiB/s").Series.Count);

        clock.AdvanceWithoutCallbacks(TimeSpan.FromSeconds(7));
        Assert.Equal(1, ShowRate(false, "—").Series.Count);
        clock.Advance(TimeSpan.Zero);
        Assert.Equal(2, ShowRate(true, "0 B/s").Series.Count);

        IoStatsSnapshot ShowRate(bool fresh, string displayed)
        {
            IoStatsSnapshot snapshot = hub.Snapshot();
            Assert.Equal(fresh, snapshot.HasFreshSample);
            page.Apply(snapshot);
            Assert.Equal(displayed, page.FindControl<TextBlock>("NetValue")!.Text);
            return snapshot;
        }
    });

    [Fact]
    public void StatisticsRoutesKeysInItsContextUntilThePageEnds() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using StatisticsPage page = new();
        Window window = new() { Content = page };
        try
        {
            window.Show();
            KeyEventArgs activeKey = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 };
            page.ResetButton.RaiseEvent(activeKey);
            Assert.Equal("statistics", KeyContextHost.ContextOf(activeKey));
            Assert.Contains("statistics", EffectiveShortcutBindings.ExecutionContexts("menu.context-open"));
            Assert.Null(KeyContextHost.Current);

            page.Dispose();
            KeyEventArgs retiredKey = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 };
            page.ResetButton.RaiseEvent(retiredKey);
            Assert.Null(KeyContextHost.ContextOf(retiredKey));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void NarrowStatusViewportKeepsThreeRateCardsInOneRowWithEightDipGapAndUnclippedHistoryEmptyState(string language) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AvaloniaLocator.CurrentMutable.Bind<FontManagerOptions>().ToConstant(ReaderFonts.ManagerOptions());
        string previousLanguage = Texts.Language;
        using StatisticsPage page = new();
        page.SetHosted(true);
        // 760×368 matches the Statistics segment viewport inside a 760×500 MainWindow.
        Window window = new() { Width = 760, Height = 368, Content = page, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            ReaderFonts.Apply(Application.Current!, language);
            Texts.SetLanguage(language);
            IoSeries idle = new(2, 2, [0, 0], [0, 0], [0, 0], [0, 0], [0, 0]);
            page.Apply(new IoStatsSnapshot { RetentionDays = 30, Series = idle, HasFreshSample = true });
            window.Show();

            void ResizeTo(double width, double height)
            {
                window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
                for (int pass = 0; pass < 3; pass++)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
            }

            ResizeTo(760, 368);
            UniformGrid row = page.FindControl<UniformGrid>("CurrentRates")!;
            Border[] cards = [page.FindControl<Border>("NetworkRates")!, page.FindControl<Border>("DiskRates")!, page.FindControl<Border>("RequestRate")!];
            ScrollViewer scroll = page.FindControl<ScrollViewer>("StatisticsScroll")!;
            TextBlock historyEmpty = page.FindControl<TextBlock>("HistoryEmpty")!;

            // At 760×500 all three rate cards sit in one compact row with an 8 DIP gap, leaving the empty graph state unclipped.
            Assert.Equal(3, row.Columns);
            Assert.Contains("stats-card-compact", row.Classes);
            Assert.Equal(cards[0].Bounds.Top, cards[1].Bounds.Top);
            Assert.Equal(cards[1].Bounds.Top, cards[2].Bounds.Top);
            Assert.InRange(cards[1].Bounds.Left - cards[0].Bounds.Right, 7.5, 8.5);
            Assert.InRange(cards[2].Bounds.Left - cards[1].Bounds.Right, 7.5, 8.5);
            Assert.True(historyEmpty.IsVisible);
            Point emptyOrigin = historyEmpty.TranslatePoint(default, scroll)!.Value;
            Assert.True(emptyOrigin.Y >= 0 && emptyOrigin.Y + historyEmpty.Bounds.Height <= scroll.Bounds.Height + 1,
                $"HistoryEmpty clipped at 760×368 ({language}): origin={emptyOrigin}, size={historyEmpty.Bounds.Size}, viewport={scroll.Bounds.Size}");

            Assert.False(page.Graph.IsEffectivelyVisible);
            Assert.False(page.ReadGraph.IsEffectivelyVisible);
            Assert.False(page.WriteGraph.IsEffectivelyVisible);
            foreach (string scale in new[] { "DiskReadScale", "DiskWriteScale" })
                Assert.Equal(Texts.T("stats.history.idle"), page.FindControl<TextBlock>(scale)!.Text);
            IoSeries reading = new(2, 2, [0, 0], [0, 0], [0, 0], [0, 4096], [0, 0]);
            page.Apply(new IoStatsSnapshot { RetentionDays = 30, Series = reading, HasFreshSample = true });
            window.UpdateLayout();
            Assert.True(page.ReadGraph.IsEffectivelyVisible);
            Assert.False(page.WriteGraph.IsEffectivelyVisible);
            Assert.NotEqual(Texts.T("stats.history.idle"), page.FindControl<TextBlock>("DiskReadScale")!.Text);
            Assert.True(historyEmpty.IsEffectivelyVisible);

            // Narrower viewports wrap cleanly with 8 DIP spacing between both columns and rows.
            ResizeTo(640, 368);
            Assert.Equal(2, row.Columns);
            Assert.InRange(cards[1].Bounds.Left - cards[0].Bounds.Right, 7.5, 8.5);
            Assert.InRange(cards[2].Bounds.Top - cards[0].Bounds.Bottom, 7.5, 8.5);

            ResizeTo(440, 368);
            Assert.Equal(1, row.Columns);
            Assert.InRange(cards[1].Bounds.Top - cards[0].Bounds.Bottom, 7.5, 8.5);
            Assert.InRange(cards[2].Bounds.Top - cards[1].Bounds.Bottom, 7.5, 8.5);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });
}
