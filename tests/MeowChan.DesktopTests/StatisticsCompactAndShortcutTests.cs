using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.WorkViews;
using MeowChan.DesktopTests.Hygiene;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class StatisticsCompactAndShortcutTests
{
    private static IoStatsSnapshot TwoRowSnapshot()
    {
        IoCounts counts = new(NetDown: 2_000_000, NetUp: 0, DiskWritten: 3_000_000, DiskRead: 4_000_000, Requests: 123, Errors: 2);
        IoSourceStats source = new("4chan", counts, counts, counts,
            new IoRates(NetDown: 131072, NetUp: 0, DiskWrite: 65536, DiskRead: 32768, Requests: 1));
        return new IoStatsSnapshot
        {
            RetentionDays = 7,
            Rate = source.Rate,
            HasFreshSample = true,
            Sources = [source],
            Total = source,
            Series = new IoSeries(capacity: 300, count: 4, netDown: [0, 65536, 98304, 131072], netUp: [0, 0, 0, 0],
                diskWrite: [0, 0, 32768, 65536], diskRead: [0, 0, 0, 32768], requests: [0, 1, 1, 1])
        };
    }

    private static ToggleButton HeaderToggle(Expander expander) =>
        expander.GetVisualDescendants().OfType<ToggleButton>()
            .First(button => button.Name == "ExpanderHeader" && button.IsEffectivelyVisible);

    [Fact]
    public void CompactHeadersAlignWithExpanderColumnsAndUseMetaSemiBold() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");
        using StatisticsPage page = new();
        Window window = new() { Width = 640, Height = 760, Content = page };
        try
        {
            page.Apply(TwoRowSnapshot());
            window.Show();
            ContextGestures.Settle(window);

            Control compactSources = page.FindControl<Control>("CompactSources")!;
            Assert.True(compactSources.IsVisible);
            Assert.False(page.RowsGrid.IsVisible);

            TextBlock sourceHeader = page.FindControl<TextBlock>("CompactSourceHeader")!;
            TextBlock rateHeader = page.FindControl<TextBlock>("CompactRateHeader")!;
            TextBlock sessionHeader = page.FindControl<TextBlock>("CompactSessionHeader")!;
            TextBlock errorsHeader = page.FindControl<TextBlock>("CompactErrorsHeader")!;
            TextBlock[] headers = [sourceHeader, rateHeader, sessionHeader, errorsHeader];
            Assert.All(headers, header =>
            {
                Assert.Contains("workspace-meta", header.Classes);
                Assert.Equal(FontWeight.SemiBold, header.FontWeight);
            });

            Grid headerGrid = Assert.IsType<Grid>(sourceHeader.Parent);

            Expander first = page.FindControl<ItemsControl>("StatisticsCompactList")!
                .GetVisualDescendants().OfType<Expander>().First();
            first.IsExpanded = true;
            ContextGestures.Settle(window);

            StackPanel details = Assert.IsType<StackPanel>(first.Content);
            Assert.True(details.IsEffectivelyVisible);
            Assert.True(details.Bounds.Height > 0);
            ToggleButton toggle = HeaderToggle(first);
            Point toggleEnd = Assert.IsType<Point>(toggle.TranslatePoint(new Point(0, toggle.Bounds.Height), first));
            Point detailsStart = Assert.IsType<Point>(details.TranslatePoint(default, first));
            Assert.True(detailsStart.Y - toggleEnd.Y >= 4);
            Assert.True(first.Bounds.Height - detailsStart.Y - details.Bounds.Height >= 4);

            Grid rowGrid = Assert.IsType<Grid>(first.Header);
            Point headerOrigin = Assert.IsType<Point>(headerGrid.TranslatePoint(default, compactSources));
            Point rowOrigin = Assert.IsType<Point>(rowGrid.TranslatePoint(default, compactSources));
            Assert.InRange(Math.Abs(headerOrigin.X - rowOrigin.X), 0, 1);
            double headerRightEdge = headerOrigin.X + headerGrid.Bounds.Width;
            double rowRightEdge = rowOrigin.X + rowGrid.Bounds.Width;
            PathIcon? chevron = first.GetVisualDescendants().OfType<PathIcon>().FirstOrDefault(icon => icon.Name == "PART_PathIcon");
            Assert.True(Math.Abs(headerRightEdge - rowRightEdge) <= 1,
                $"Header ends at {headerRightEdge}, row ends at {rowRightEdge}, header margin {headerGrid.Margin}, " +
                $"expander header padding {toggle.Padding}, border {toggle.BorderThickness}, chevron {chevron?.Bounds}, margin {chevron?.Margin}.");

            TextBlock[] cells = rowGrid.Children.OfType<TextBlock>().ToArray();
            Assert.Equal(4, cells.Length);
            Point sourceHeaderOrigin = Assert.IsType<Point>(sourceHeader.TranslatePoint(default, compactSources));
            Point sourceCellOrigin = Assert.IsType<Point>(cells[0].TranslatePoint(default, compactSources));
            Assert.InRange(Math.Abs(sourceHeaderOrigin.X - sourceCellOrigin.X), 0, 1);
            for (int i = 1; i < 4; i++)
            {
                Point headerRight = Assert.IsType<Point>(headers[i].TranslatePoint(new Point(headers[i].Bounds.Width, 0), compactSources));
                Point cellRight = Assert.IsType<Point>(cells[i].TranslatePoint(new Point(cells[i].Bounds.Width, 0), compactSources));
                Assert.InRange(Math.Abs(headerRight.X - cellRight.X), 0, 1);
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void CompactListKeyboardCopyHandlesCopyRowAndNonTotalCopySource() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");
        ShortcutBindingsSection previous = ShortcutService.CurrentSection;
        using StatisticsPage page = new();
        Window window = new() { Width = 640, Height = 760, Content = page };
        try
        {
            ShortcutService.Publish(previous.Set(StatisticsRowMenu.CopySource, [new("F8", [])]));
            page.Apply(TwoRowSnapshot());
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);

            ItemsControl compactList = page.FindControl<ItemsControl>("StatisticsCompactList")!;
            Expander[] expanders = compactList.GetVisualDescendants().OfType<Expander>().ToArray();
            Assert.Equal(2, expanders.Length);
            Expander sourceExpander = Assert.Single(expanders, expander => expander.DataContext is StatisticsRow { IsTotal: false });
            Expander totalExpander = Assert.Single(expanders, expander => expander.DataContext is StatisticsRow { IsTotal: true });
            StatisticsRow sourceRow = Assert.IsType<StatisticsRow>(sourceExpander.DataContext);
            StatisticsRow totalRow = Assert.IsType<StatisticsRow>(totalExpander.DataContext);

            RawInputModifiers primary = EffectiveShortcutBindings.CurrentPlatform == ShortcutPlatform.MacOS
                ? RawInputModifiers.Meta : RawInputModifiers.Control;

            ToggleButton sourceToggle = HeaderToggle(sourceExpander);
            ContextGestures.KeyStroke(sourceToggle, Key.C, PhysicalKey.C, primary);
            Assert.Equal(StatisticsRowMenu.RowText(sourceRow, 7), BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));

            ContextGestures.KeyStroke(sourceToggle, Key.F8, PhysicalKey.F8);
            Assert.Equal(sourceRow.Name, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));

            ToggleButton totalToggle = HeaderToggle(totalExpander);
            BooruComponentDispatcher.Wait(window.Clipboard!.SetTextAsync("sentinel"));
            ContextGestures.KeyStroke(totalToggle, Key.F8, PhysicalKey.F8);
            Assert.Equal("sentinel", BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));

            ContextGestures.KeyStroke(totalToggle, Key.C, PhysicalKey.C, primary);
            Assert.Equal(StatisticsRowMenu.RowText(totalRow, 7), BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));
        }
        finally
        {
            window.Close();
            ShortcutService.Publish(previous);
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void CopyTableShortcutAndMenuWorkInWideGridAndCompactList() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");
        ShortcutBindingsSection previous = ShortcutService.CurrentSection;
        using StatisticsPage page = new();
        Window window = new() { Width = 1100, Height = 760, Content = page };
        try
        {
            ShortcutService.Publish(previous.Set(StatisticsRowMenu.CopyTable, [new("F7", [])]));
            page.Apply(TwoRowSnapshot());
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);

            Assert.True(page.RowsGrid.IsVisible);
            Assert.Equal(2, page.Rows.Count);
            StatisticsRow sourceRow = Assert.Single(page.Rows, row => !row.IsTotal);
            StatisticsRow totalRow = Assert.Single(page.Rows, row => row.IsTotal);
            string expectedTsv = StatisticsRowMenu.TableText(page.Rows, 7);

            ContextMenuEntry sourceMenuCopyTable = Assert.Single(
                page.ComposeRowMenu(page.RowsGrid, sourceRow)!.ToModel().Entries,
                entry => entry.CommandId == StatisticsRowMenu.CopyTable);
            sourceMenuCopyTable.Invoke!();
            ContextGestures.Settle(window);
            Assert.Equal(expectedTsv, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));

            BooruComponentDispatcher.Wait(window.Clipboard!.SetTextAsync("sentinel"));
            page.RowsGrid.SelectedItem = totalRow;
            ContextGestures.KeyStroke(page.RowsGrid, Key.F7, PhysicalKey.F7);
            Assert.Equal(expectedTsv, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));

            BooruReviewTestPlatform.Resize(window, 640);
            ContextGestures.Settle(window);
            ItemsControl compactList = page.FindControl<ItemsControl>("StatisticsCompactList")!;
            Expander[] expanders = compactList.GetVisualDescendants().OfType<Expander>().ToArray();
            Assert.Equal(2, expanders.Length);
            Expander sourceExpander = Assert.Single(expanders, expander => expander.DataContext is StatisticsRow { IsTotal: false });
            Expander totalExpander = Assert.Single(expanders, expander => expander.DataContext is StatisticsRow { IsTotal: true });

            BooruComponentDispatcher.Wait(window.Clipboard!.SetTextAsync("sentinel"));
            ContextGestures.KeyStroke(HeaderToggle(sourceExpander), Key.F7, PhysicalKey.F7);
            Assert.Equal(expectedTsv, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));

            BooruComponentDispatcher.Wait(window.Clipboard!.SetTextAsync("sentinel"));
            ContextGestures.KeyStroke(HeaderToggle(totalExpander), Key.F7, PhysicalKey.F7);
            Assert.Equal(expectedTsv, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));

            ContextMenuEntry totalMenuCopyTable = Assert.Single(
                page.ComposeRowMenu(compactList, totalRow)!.ToModel().Entries,
                entry => entry.CommandId == StatisticsRowMenu.CopyTable);
            BooruComponentDispatcher.Wait(window.Clipboard!.SetTextAsync("sentinel"));
            totalMenuCopyTable.Invoke!();
            ContextGestures.Settle(window);
            Assert.Equal(expectedTsv, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));
        }
        finally
        {
            window.Close();
            ShortcutService.Publish(previous);
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void ResetButtonBindsStatisticsResetCommandTooltipAndShortcut() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");
        ShortcutBindingsSection previous = ShortcutService.CurrentSection;
        IoManualClock clock = new(DateTimeOffset.UnixEpoch);
        using IoStatsHub hub = new(new IoFakeSource(), clock, new IoStatsOptions { Persist = false });
        using StatisticsPage page = new();
        Window window = new() { Width = 1100, Height = 760, Content = page };
        try
        {
            page.Attach(hub, null);
            page.ApplyWorkView(WorkView.Advanced);
            page.Apply(TwoRowSnapshot());
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);

            Assert.Equal(StatisticsRowMenu.Reset, CommandBindings.ActionId(page.ResetButton));
            Assert.Equal(Texts.T("command.statistics.reset"), ToolTip.GetTip(page.ResetButton) as string);
            Assert.Equal(Texts.T("command.statistics.reset"), AutomationProperties.GetHelpText(page.ResetButton));

            Texts.SetLanguage("de");
            ContextGestures.Settle(window);
            Assert.Equal(Texts.T("command.statistics.reset"), ToolTip.GetTip(page.ResetButton) as string);
            Texts.SetLanguage("en");
            ContextGestures.Settle(window);

            ShortcutService.Publish(previous.Set(StatisticsRowMenu.Reset, [new("F9", [])]));
            string? tipWithShortcut = ToolTip.GetTip(page.ResetButton) as string;
            Assert.NotNull(tipWithShortcut);
            Assert.Contains("F9", tipWithShortcut, StringComparison.Ordinal);

            using (EffectiveShortcutBindings.EnterKeyContext("statistics"))
            {
                KeyEventArgs key = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F9, Source = page.RowsGrid };
                Assert.True(CommandBindings.RouteVisibleActions(window, key));
                Assert.True(key.Handled);
            }
            ContextGestures.Settle(window);
            Assert.True(page.IsResetConfirmationOpen);
            var resetConfirmation = Assert.IsType<Flyout>(FlyoutBase.GetAttachedFlyout(page.ResetButton));
            PopupContentAssertions.Rendered(resetConfirmation.Popup, "Statistics reset");

            page.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(window);
            Assert.False(page.IsResetConfirmationOpen);

            page.ApplyWorkView(WorkView.Simple);
            ContextGestures.Settle(window);
            using (EffectiveShortcutBindings.EnterKeyContext("statistics"))
            {
                KeyEventArgs key = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F9, Source = page.RowsGrid };
                Assert.True(CommandBindings.RouteVisibleActions(window, key));
                Assert.True(key.Handled);
            }
            ContextGestures.Settle(window);
            Assert.True(page.IsResetConfirmationOpen);
        }
        finally
        {
            window.Close();
            ShortcutService.Publish(previous);
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void FocusHandsOffCleanlyBetweenWideGridAndCompactList() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");
        using StatisticsPage page = new();
        Window window = new() { Width = 640, Height = 760, Content = page };
        try
        {
            page.Apply(TwoRowSnapshot());
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);

            Control compactSources = page.FindControl<Control>("CompactSources")!;
            ItemsControl compactList = page.FindControl<ItemsControl>("StatisticsCompactList")!;
            Assert.True(compactSources.IsVisible);

            page.FocusContent();
            ContextGestures.Settle(window);
            Assert.True(compactList.IsKeyboardFocusWithin);
            Assert.IsType<ToggleButton>(window.FocusManager?.GetFocusedElement());

            BooruReviewTestPlatform.Resize(window, 1100);
            ContextGestures.Settle(window);
            Assert.True(page.RowsGrid.IsVisible);
            Assert.False(compactSources.IsVisible);
            Assert.True(page.RowsGrid.IsKeyboardFocusWithin);

            BooruReviewTestPlatform.Resize(window, 640);
            ContextGestures.Settle(window);
            Assert.True(compactSources.IsVisible);
            Assert.False(page.RowsGrid.IsVisible);
            Assert.True(compactList.IsKeyboardFocusWithin);
            Assert.IsType<ToggleButton>(window.FocusManager?.GetFocusedElement());
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void FocusContentFallsBackToFocusableExpanderWhenHeaderToggleIsNotFocusable() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");
        using StatisticsPage page = new();
        Window window = new() { Width = 640, Height = 760, Content = page };
        try
        {
            page.Apply(TwoRowSnapshot());
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);

            ItemsControl compactList = page.FindControl<ItemsControl>("StatisticsCompactList")!;
            Expander firstExpander = compactList.GetVisualDescendants().OfType<Expander>().First();
            foreach (ToggleButton toggle in firstExpander.GetVisualDescendants().OfType<ToggleButton>())
                toggle.Focusable = false;
            firstExpander.Focusable = true;

            page.FocusContent();
            ContextGestures.Settle(window);
            Assert.Same(firstExpander, window.FocusManager?.GetFocusedElement());
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void CopySourceShortcutStartsThroughOpenActionsWithinHygieneBaseline()
    {
        const string relative = "Desktop/Views/Statistics/StatisticsPage.RowMenu.cs";
        string source = File.ReadAllText(Path.Combine(RepoRoot(), relative));
        Assert.Contains("OpenActions.Start(() => CopyMenuTextAsync(owner, row.Name), \"statistics.copy-source\");", source);
        int discards = HygieneScanner.ScanFile(relative, source)
            .Where(finding => finding.Rule == HygieneScanner.DiscardedTask)
            .Sum(finding => finding.Count);
        Assert.InRange(discards, 0, 3);
    }

    private static string RepoRoot([CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../.."));
}
