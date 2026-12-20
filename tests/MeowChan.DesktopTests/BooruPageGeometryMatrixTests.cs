using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Logging;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruPageGeometryMatrixTests
{
    [Fact]
    public void TopDockPrecedesTheEntireSearchHeader() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        using BooruPage page = new(harness.Services, [harness.Services]);
        Window window = new() { Content = page, Width = 1380, Height = 940, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            harness.Search.OnSearch = (query, number, _) => Task.FromResult(
                BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, true, BooruUiFixtures.Post("101"))));
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            page.View.RestoreMediaSidebar(true);
            ContextGestures.Settle(window);
            var sidebar = page.GetVisualDescendants().OfType<BooruMediaSidebar>().Single();
            var host = page.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "BooruPageLayout");
            List<MediaSidebarPlacement> saves = [];
            page.View.SaveMediaSidebarDock = (placement, _, _) => saves.Add(placement);
            AdaptiveMediaPanelDockTests.DragDock(window, host, sidebar.HeaderRow, PanelDragEdge.Top, nearTop: true);
            Assert.Equal(MediaSidebarPlacement.Top, page.View.MediaSidebarPlacement);
            Assert.Equal(MediaSidebarPlacement.Top, Assert.Single(saves));
            Rect dock = new(sidebar.TranslatePoint(default, page)!.Value, sidebar.Bounds.Size);
            var header = page.View.Header;
            Rect tools = new(header.TranslatePoint(default, page)!.Value, header.Bounds.Size);
            Assert.True(sidebar.IsEffectivelyVisible && header.IsEffectivelyVisible);
            Assert.True(dock.Bottom <= tools.Top, $"Booru {dock} above {tools}");
            AdaptiveMediaPanelDockTests.CheckEndActions(window, header);
            AdaptiveMediaPanelDockTests.DragDock(window, host, sidebar.HeaderRow, PanelDragEdge.Right, nearTop: true);
            Assert.Equal(MediaSidebarPlacement.Right, page.View.MediaSidebarPlacement);
            Assert.Equal(new[] { MediaSidebarPlacement.Top, MediaSidebarPlacement.Right }, saves);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(1920, "en")]
    [InlineData(1920, "de")]
    [InlineData(1920, "ru")]
    [InlineData(1280, "en")]
    [InlineData(1280, "de")]
    [InlineData(1280, "ru")]
    [InlineData(950, "en")]
    [InlineData(950, "de")]
    [InlineData(950, "ru")]
    public void RowTwoAndTheResultsKeepTheirGeometry(int width, string language) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruWorkbenchServices alternate = new(new FakeBooruSearchPort { ProviderId = "konachan", ProviderName = "Konachan" },
            harness.Queue, harness.Watchers, harness.Previews, harness.Clock);
        using BooruPage page = new(harness.Services, [harness.Services, alternate]);
        Window window = new() { Content = page, Width = width, Height = 940, Classes = { MotionPolicy.OffClass } };
        string previousLanguage = Texts.Language;
        ILogSink? previousSink = Logger.Sink;
        LayoutCycleLog log = new(previousSink);
        List<string> findings = [];
        Logger.Sink = log;
        try
        {
            Texts.SetLanguage(language);
            window.Show();

            TaskCompletionSource<BooruCallResult<BooruResultPage>> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Search.OnSearch = (_, _, token) => response.Task.WaitAsync(token);
            page.ShowQuery("empty");
            Task pending = page.Model.Search.SubmitAsync();
            try { CheckState(BooruSearchStatus.Searching); }
            finally
            {
                response.TrySetResult(BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page("empty", 1, true)));
                BooruComponentDispatcher.Wait(pending);
            }
            CheckState(BooruSearchStatus.Empty);

            BooruPostView[] posts = Enumerable.Range(101, 20)
                .Select(id => BooruUiFixtures.Post(id.ToString(), preview: false)).ToArray();
            harness.Search.OnSearch = (query, number, _) => Task.FromResult(
                BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, false, posts)));
            page.View.SetResultView(BooruResultView.List, save: false);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);
            Assert.True(Find<Border>("BooruResult:101").Focus());
            CheckState(BooruSearchStatus.Results);

            page.Model.Search.SetLoadFilter(BooruLoadFilter.Saved);
            CheckState(BooruSearchStatus.Results, filtered: true);
        }
        finally
        {
            try { window.Close(); }
            finally
            {
                Logger.Sink = previousSink;
                Texts.SetLanguage(previousLanguage);
            }
        }
        Assert.True(log.Cycles.IsEmpty, string.Join(Environment.NewLine, log.Cycles));
        Assert.True(findings.Count == 0, string.Join(Environment.NewLine, findings));

        void CheckState(BooruSearchStatus status, bool filtered = false)
        {
            Assert.Equal(status, page.Model.Search.View.Status);
            bool hasHits = status == BooruSearchStatus.Results && !filtered;
            bool showEmpty = status == BooruSearchStatus.Empty || filtered;
            foreach (bool detailsOpen in new[] { false, true })
            {
                page.View.RestoreMediaSidebar(detailsOpen);
                (Control Control, Rect Bounds)[]? previous = null;
                foreach (BooruResultView mode in Enum.GetValues<BooruResultView>())
                {
                    page.View.SetResultView(mode, save: false);
                    ContextGestures.Settle(window);
                    string scene = $"{status}{(filtered ? " (gefiltert)" : "")}, {mode}, Details {(detailsOpen ? "offen" : "zu")}";
                    string context = $"{width} DIP, {language}, {scene}";

                    Control input = Find<Control>(BooruWorkbenchView.InputName);
                    Control details = Find<Control>("BooruMediaToggle");
                    Control sidebar = Find<Control>("BooruMediaSidebar");
                    Control[] fixedControls =
                    [
                        Find<Control>("BooruSourcePicker"), Find<Control>(BooruWorkbenchView.ModeName), input,
                        Find<Control>(BooruWorkbenchView.SubmitName), Find<Control>(BooruWorkbenchView.CancelName),
                        Find<Control>(BooruWorkbenchView.SearchOverflowName), Find<Control>("BooruRefresh"),
                        Find<Control>("BooruSelectionBar"), Find<Control>("BooruItemStepper"), Find<Control>("BooruPageStepper"),
                        page.View.ViewToggle.First, page.View.ViewToggle.Second, page.View.ViewToggle.Third, details
                    ];
                    var row = fixedControls.Where(control => control.IsEffectivelyVisible)
                        .Select(control => (Control: control, Bounds: Bounds(control)))
                        .OrderBy(entry => Math.Round(entry.Bounds.Center.Y)).ThenBy(entry => entry.Bounds.Left).ToArray();
                    Assert.True(input.IsEffectivelyVisible, context);
                    Rect inputBounds = Bounds(input);
                    if (width <= 960)
                    {
                        Assert.True(inputBounds.Width >= 159, context);
                        Assert.True(Bounds(Find<Control>("BooruSourcePicker")).Width >= 119, context);
                    }
                    for (int i = 0; i < row.Length; i++)
                    {
                        var (control, bounds) = row[i];
                        string part = $"{context}, {control.Name ?? control.GetType().Name}";
                        Assert.True(bounds.Width > 0 && bounds.Height > 0, part);
                        Near(inputBounds.Height, bounds.Height, 0.5, part);
                        if (width > 960) Near(inputBounds.Center.Y, bounds.Center.Y, 0.5, part);
                        if (i > 0 && Math.Abs(row[i - 1].Bounds.Center.Y - bounds.Center.Y) < 1)
                        {
                            var (previousControl, previousBounds) = row[i - 1];
                            bool joined = ReferenceEquals(previousControl.Parent, page.View.ViewToggle)
                                && ReferenceEquals(control.Parent, page.View.ViewToggle);
                            double overlap = joined ? page.View.ViewToggle.SegmentOverlap : 0;
                            Assert.True(previousBounds.Right <= bounds.Left + overlap + 0.5,
                                $"{part}: {previousControl.Name} {previousBounds} ↔ {bounds}");
                        }
                        if (control is NavStepper stepper)
                        {
                            TextBlock value = Find<TextBlock>(stepper is ItemStepper ? "BooruItemStepperValue" : "BooruPageValue");
                            Near(bounds.Center.Y, Bounds(value).Center.Y, 0.5, part);
                            CheckValue(value, part, findings);
                            string description = Assert.IsType<string>(AutomationProperties.GetName(stepper));
                            Assert.False(string.IsNullOrWhiteSpace(description), part);
                            Control tooltipTarget = stepper is PageStepper pageStepper ? pageStepper.Number : value;
                            Assert.Contains(description, Assert.IsType<string>(AutomationProperties.GetName(tooltipTarget)), StringComparison.Ordinal);
                            Assert.Contains(description, Assert.IsType<string>(ToolTip.GetTip(tooltipTarget)), StringComparison.Ordinal);
                        }
                    }
                    if (previous is not null) Assert.Equal(previous, row);
                    previous = row;

                    Assert.Equal(status == BooruSearchStatus.Searching,
                        Find<Control>(BooruWorkbenchView.CancelName).IsEffectivelyVisible);
                    Assert.Equal(hasHits, details.IsEffectivelyVisible);
                    Assert.Equal(hasHits && detailsOpen, sidebar.IsEffectivelyVisible);
                    if (hasHits)
                    {
                        double right = Bounds(Find<Control>("BooruPageLayout")).Right;
                        Near(right, Bounds(details).Right, 1, context);
                        if (detailsOpen) Near(right, Bounds(sidebar).Right, 1, context);
                        Assert.True(Find<Control>("BooruItemStepper").IsEffectivelyVisible, context);
                        Assert.True(Find<Control>("BooruPageStepper").IsEffectivelyVisible, context);
                        if (mode == BooruResultView.List)
                        {
                            Border card = Find<Border>("BooruResult:101");
                            Assert.True(card.IsEffectivelyVisible, context);
                            ScrollViewer scroll = Find<ScrollViewer>("BooruResultScroll");
                            Assert.True(scroll.Extent.Height > scroll.Viewport.Height, context);
                            ScrollBar bar = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollBar>(),
                                candidate => candidate.Orientation == Orientation.Vertical && candidate.IsEffectivelyVisible);
                            ScrollContentPresenter presenter = card.GetVisualAncestors().OfType<ScrollContentPresenter>().First();
                            Near(Bounds(presenter).Right, Bounds(card).Right, 0.5, context);
                            Assert.True(Bounds(card).Right <= Bounds(bar).Left + 0.5,
                                $"{context}: card {Bounds(card)} overlaps scrollbar {Bounds(bar)}");
                        }
                        if (mode == BooruResultView.Gallery) Assert.True(page.View.Gallery.Stage.IsEffectivelyVisible, context);
                    }
                    if (hasHits && mode == BooruResultView.Grid)
                    {
                        BooruTilePanel tiles = Assert.IsType<BooruTilePanel>(page.View.TilePanel);
                        Assert.Equal(20, tiles.Children.Count);
                        double left = Bounds(Find<Control>("BooruSearchToolbar")).Left;
                        foreach (var tileRow in tiles.Children.Select(Bounds).GroupBy(bounds => bounds.Top))
                        {
                            Rect first = tileRow.First();
                            Near(left, first.Left, 1, context);
                            foreach (Rect tile in tileRow) Near(first.Width, tile.Width, 1, context);
                        }
                    }

                    WorkspaceEmptyState empty = Find<WorkspaceEmptyState>("BooruEmptySearchResults");
                    Assert.Equal(showEmpty, empty.IsEffectivelyVisible);
                    if (showEmpty)
                    {
                        Rect viewport = Bounds(Find<Control>("BooruResultScroll"));
                        Button[] actions = empty.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
                        Assert.Equal(filtered ? 1 : 0, actions.Length);
                        Near(viewport.Center.X, Bounds(empty).Center.X, 1, context);
                        Near(viewport.Center.Y, Bounds(empty).Center.Y, 1, context);
                        foreach (Button action in actions) Near(viewport.Center.X, Bounds(action).Center.X, 1, context);
                    }

                    VisualClipGuard.Inspect(window, finding =>
                    {
                        if (finding.Path.Contains("/BooruSearchToolbar/", StringComparison.Ordinal)
                            || finding.Path.Contains("/BooruResultSlots/", StringComparison.Ordinal)
                            || finding.Path.Contains("/BooruEmptySearchResults/", StringComparison.Ordinal))
                            findings.Add(VisualClipGuard.TableRow("Booru", scene, width, language, finding));
                    });
                }
            }
        }

        Rect Bounds(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
        T Find<T>(string name) where T : Control => page.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    });

    private static void CheckValue(TextBlock value, string context, List<string> findings)
    {
        TextLine line = Assert.Single(value.TextLayout.TextLines);
        if (line.HasCollapsed) findings.Add($"{context}: Wert '{value.Text}' gekürzt");
        Thickness padding = value.UseLayoutRounding
            ? LayoutHelper.RoundLayoutThickness(value.Padding, TopLevel.GetTopLevel(value)!.RenderScaling) : value.Padding;
        double x = padding.Left + line.Start;
        double baseline = padding.Top + line.Baseline + Math.Min(0, value.Bounds.Height - value.TextLayout.Height) / 2;
        int shapedLength = 0;
        foreach (ShapedTextRun run in line.TextRuns.OfType<ShapedTextRun>())
        {
            Rect ink = run.GlyphRun.InkBounds.Translate(new Vector(x, baseline - run.Baseline));
            if (ink.Left < -0.5 || ink.Top < -0.5 || ink.Right > value.Bounds.Width + 0.5 || ink.Bottom > value.Bounds.Height + 0.5)
                findings.Add($"{context}: '{value.Text}', Glyphengrenzen {ink}, Wert {value.Bounds.Size}");
            x += run.Size.Width;
            shapedLength += run.Length;
        }
        if (value.Text!.Length != shapedLength)
            findings.Add($"{context}: Nur {shapedLength} von {value.Text.Length} Zeichen in '{value.Text}' gesetzt");
    }

    private static void Near(double expected, double actual, double tolerance, string context) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"{context}: erwartet {expected:0.##}, gemessen {actual:0.##}");

    private sealed class LayoutCycleLog(ILogSink? previous) : ILogSink
    {
        internal ConcurrentQueue<string> Cycles { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area) =>
            (area == "Layout" && level >= LogEventLevel.Warning) || previous?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (area == "Layout" && level >= LogEventLevel.Warning
                && (messageTemplate.Contains("cycle", StringComparison.OrdinalIgnoreCase)
                    || messageTemplate.Contains("loop", StringComparison.OrdinalIgnoreCase)))
                Cycles.Enqueue(messageTemplate + " " + string.Join(", ", propertyValues));
            if (previous?.IsEnabled(level, area) == true)
                previous.Log(level, area, source, messageTemplate, propertyValues);
        }
    }
}
