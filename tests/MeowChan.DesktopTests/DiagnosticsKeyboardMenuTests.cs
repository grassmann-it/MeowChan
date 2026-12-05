using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

// Menu audit (16 Nov 2026): the keyboard route of the Diagnostics tables ("Open context menu") called ContextMenu.Open, which in Avalonia 12 skips the
// menu's Opening event, the only place the entries were composed. The menu then showed nothing or the entries of an earlier row. It is composed first now.
[Collection("Booru exact navigation")]
public sealed class DiagnosticsKeyboardMenuTests
{
    [Fact]
    public void AReboundContextKeyOpensTheDiagnosticsMenu() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Add(new DataGridSemiTheme());
        ShortcutBindingsSection previous = ShortcutService.CurrentSection;
        using DiagnosticsPage page = new(_ => true, _ => Task.CompletedTask);
        Window window = new() { Width = 1100, Height = 800, Content = page };
        try
        {
            ShortcutService.Publish(previous.Set("menu.context-open", [new("F9", [])]));
            page.Refresh(new DesktopSessionView([], [], [], DesktopSessionState.Ready, null), available: true);
            page.FindControl<Expander>("DiagnosticPlatformSection")!.IsExpanded = true;
            window.Show();
            DataGrid grid = page.FindControl<DataGrid>("PlatformGrid")!;
            grid.SelectedItem = grid.ItemsSource!.Cast<DiagnosticEntry>().First();
            ContextGestures.KeyStroke(grid, Key.F9, PhysicalKey.F9);

            ContextMenu menu = Assert.IsType<ContextMenu>(grid.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.Contains(MenuProbe.Entries(menu), entry => entry.Id == "diagnostics.copy");
        }
        finally { page.EndLifetime(); window.Close(); ShortcutService.Publish(previous); }
    });

    [Fact]
    public void TheContextOpenKeyOnASelectedRowComposesTheMenuBeforeOpeningIt() => Run(page =>
    {
        DataGrid grid = page.FindControl<DataGrid>("PlatformGrid")!;
        Assert.NotEmpty(grid.ItemsSource!.Cast<object>());
        grid.SelectedItem = grid.ItemsSource.Cast<object>().First();
        Assert.IsType<DiagnosticEntry>(grid.SelectedItem);
        Assert.Equal(0, grid.ContextMenu!.ItemCount);

        grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps, Source = grid });
        for (int attempt = 0; attempt < 20; attempt++) Dispatcher.UIThread.RunJobs();

        Assert.Contains("diagnostics.copy", grid.ContextMenu.Items.OfType<MenuItem>().Select(item => (string?)item.Tag));
    });

    [Fact]
    public void SingleMediaFailureCanBeRetriedFromTheFooterAndSuccessIsPolite() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Add(new DataGridSemiTheme());
        using DiagnosticsPage page = new(_ => true, _ => Task.CompletedTask);
        Window window = new() { Width = 1100, Height = 800, Content = page };
        DiagnosticTarget target = new(DiagnosticTargetKind.Thread, 19);
        DiagnosticEntry problem = new("failed-media", "Media", "/g/19", "Failed", "Failed", target)
        {
            Kind = DiagnosticKind.Media,
            ResourceId = new("4chan", "g", "19")
        };
        page.CanRetryMedia = candidate => candidate == target;
        DiagnosticTarget? retried = null;
        page.RetryMediaAsync = candidate =>
        {
            retried = candidate;
            return Task.FromResult(1);
        };
        try
        {
            DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
            DiagnosticsSnapshot snapshot = new(0, 0, 1, 0, [problem]);
            page.Refresh(view, available: true, snapshot: snapshot);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            grid.SelectedItem = problem;
            Assert.Same(problem, grid.SelectedItem);
            page.Refresh(view, available: true, snapshot: snapshot);

            Button retry = page.FindControl<Button>("RetryDiagnosticSelectionButton")!;
            Assert.True(retry.IsVisible);
            Assert.True(retry.IsEnabled);
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(target, retried);
            TextBlock feedback = page.FindControl<TextBlock>("DiagnosticsActionError")!;
            Assert.Contains("workspace-meta", feedback.Classes);
            Assert.DoesNotContain("workspace-error", feedback.Classes);
            Assert.Equal(Avalonia.Automation.AutomationLiveSetting.Polite, Avalonia.Automation.AutomationProperties.GetLiveSetting(feedback));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PlatformSelectionReplacesTheOverviewUntilCleared() => Run(page =>
    {
        var problem = new DiagnosticEntry("disk", "Storage", "/volume", "Disk full", "Disk full", null) { Kind = DiagnosticKind.Storage };
        var view = new DesktopSessionView([], [], [], DesktopSessionState.Ready, null);
        var snapshot = new DiagnosticsSnapshot(0, 0, 0, 0, [problem]);
        void Refresh() => page.Refresh(view, available: true, snapshot: snapshot);
        Refresh();
        var overview = page.FindControl<Expander>("DiagnosticOverviewSection")!;
        var detail = page.FindControl<TextBlock>("DiagnosticSelectionTitle")!;
        DataGrid grid = page.FindControl<DataGrid>("PlatformGrid")!;
        Assert.True(overview.IsVisible);
        grid.SelectedItem = grid.ItemsSource!.Cast<DiagnosticEntry>().First();
        Refresh();
        Assert.True(detail.IsVisible);
        Assert.False(overview.IsVisible);
        grid.SelectedItem = null;
        Refresh();
        Assert.True(overview.IsVisible);
    });

    [Fact]
    public void OverviewCountsCausesAndTheSummaryCountsOnlyAdmittedTargets() => Run(page =>
    {
        DiagnosticEntry Problem(string key, long watch) => new(key, "Check", $"Watch {watch}", "Timeout", key,
            new DiagnosticTarget(DiagnosticTargetKind.Thread, watch))
        {
            Kind = DiagnosticKind.Check, ResourceId = new ResourceId("fixture", "b", watch.ToString())
        };
        var first = Problem("first", 1);
        var duplicate = Problem("duplicate", 1);
        var blocked = Problem("blocked", 2);
        var waiting = Problem("waiting", 3) with { Kind = DiagnosticKind.Request, Category = "Request", Summary = "Waiting" };
        var view = new DesktopSessionView([], [], [], DesktopSessionState.Ready, null);
        void Refresh(params DiagnosticEntry[] entries) =>
            page.Refresh(view, available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 0, entries));

        Refresh(first, duplicate, blocked, waiting);
        var summary = page.FindControl<TextBlock>("DiagnosticFilterSummary")!;
        var overview = page.FindControl<ItemsControl>("DiagnosticOverview")!;
        var section = page.FindControl<Expander>("DiagnosticOverviewSection")!;
        var grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
        Assert.True(summary.IsVisible);
        Assert.Equal("Entries: 4 / 4 · selected: 0 · 1 retry target", summary.Text);
        Assert.Equal("Overview of the current entries", Assert.IsType<TextBlock>(section.Header).Text);
        Assert.Equal(new[] { "Check · Timeout × 3", "Request · Waiting × 1" },
            overview.ItemsSource!.Cast<DiagnosticOverviewRow>().Select(row => row.FullText));
        section.IsExpanded = false;
        grid.SelectedItem = first;
        var updated = first with { Details = "Updated details" };
        Refresh(duplicate, updated, blocked, waiting);
        Assert.Same(updated, grid.SelectedItem);
        Assert.False(section.IsVisible);
        page.FilterSource("missing");
        Assert.Equal("Entries: 0 / 4 · selected: 0 · 0 retry targets", summary.Text);
        page.FindControl<Button>("DiagnosticClearFilters")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(section.IsVisible);
        Assert.False(section.IsExpanded);
        Assert.Equal("Entries: 4 / 4 · selected: 0 · 1 retry target", summary.Text);
    }, canRetry: target => target.WatchId == 1);

    [Fact]
    public void OverviewGroupsStorageConfirmationByVisibleThreadAndNamesBlankMessages() => Run(page =>
    {
        DiagnosticEntry Confirmation(int watch, int selected) =>
            new($"work:{watch}:{selected}", "Media error", $"Watch {watch}", $"Confirm storage location · 0/{selected} saved / selected", "",
                new DiagnosticTarget(DiagnosticTargetKind.Thread, watch))
            {
                Kind = DiagnosticKind.Media, NeedsStorageConfirmation = true,
                ResourceId = new(watch == 1 ? "one" : "many", "b", watch.ToString())
            };
        DiagnosticEntry[] confirmations = Enumerable.Range(1, 87).Select(watch => Confirmation(watch, watch + 111)).ToArray();
        DiagnosticEntry[] blank = Enumerable.Range(1, 354).Select(index =>
            new DiagnosticEntry($"media:{index}", "Media error", "Watch 1", index % 2 == 0 ? " " : "", "", null)
            { Kind = DiagnosticKind.Media }).ToArray();
        DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
        page.Refresh(view, available: true, snapshot: new DiagnosticsSnapshot(0, 0, 87, 0,
            [.. confirmations, Confirmation(1, 201), .. blank]));
        ItemsControl overview = page.FindControl<ItemsControl>("DiagnosticOverview")!;
        Assert.Equal(new[] { "Media error · No message provided × 354", "Confirm storage location × 87 threads" },
            overview.ItemsSource!.Cast<DiagnosticOverviewRow>().Select(row => row.FullText));

        page.FilterSource("one");
        Assert.Equal("Confirm storage location × 1 thread", Assert.Single(overview.ItemsSource!.Cast<DiagnosticOverviewRow>()).FullText);
        Assert.All(page.FindControl<DataGrid>("DiagnosticsGrid")!.ItemsSource!.Cast<DiagnosticEntry>(),
            entry => Assert.Contains("saved / selected", entry.Summary));
    });

    [Theory]
    [InlineData(800, false)]
    [InlineData(1414, true)]
    [InlineData(1920, true)]
    public void LongOverviewKeepsTheTableSizeAndTopAlignment(double width, bool sideBySide) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Add(new DataGridSemiTheme());
        using DiagnosticsPage page = new();
        Window window = new() { Width = width, Height = 800, Content = page };
        DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
        string longMessage = "Response status code does not indicate success: 404 (Not Found). " + new string('x', 500);
        var entry = new DiagnosticEntry("media", "Media error", "Thread", "404", "", null) { Kind = DiagnosticKind.Media };
        DiagnosticEntry[] Entries(Func<int, string> message) => Enumerable.Range(1, 44)
            .Select(index => entry with { Key = $"media:{index}", Summary = message(index) }).ToArray();
        void Refresh(DiagnosticEntry[] entries) => page.Refresh(view, available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 0, entries));

        try
        {
            Refresh(Entries(_ => entry.Summary));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var split = page.FindControl<Grid>("DiagnosticSplit")!;
            var list = page.FindControl<Border>("DiagnosticListPane")!;
            var detail = page.FindControl<Border>("DiagnosticDetailPane")!;
            Rect shortLayout = list.Bounds;

            Refresh(Entries(index => index <= 19 ? longMessage : $"Other failure {index}: {longMessage}"));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(shortLayout, list.Bounds);
            Assert.Equal(0d, list.Bounds.Top);
            Assert.Equal(sideBySide ? 360 : split.Bounds.Width, detail.Bounds.Width, 3);
            if (sideBySide)
            {
                Assert.Equal(list.Bounds.Top, detail.Bounds.Top);
                Assert.Equal(split.Bounds.Width - 360 - split.ColumnSpacing, list.Bounds.Width, 3);
            }
            else
            {
                Assert.True(detail.Bounds.Top > list.Bounds.Bottom);
                Assert.Equal(split.Bounds.Width, list.Bounds.Width, 3);
            }

            ItemsControl overview = page.FindControl<ItemsControl>("DiagnosticOverview")!;
            ScrollViewer overviewScroll = overview.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.InRange(overviewScroll.Bounds.Height, 1, 280);
            string fullMessage = $"Media error · {longMessage} × 19";
            var row = Assert.Single(overview.GetVisualDescendants().OfType<Grid>(), grid => Equals(ToolTip.GetTip(grid), fullMessage));
            var label = Assert.IsType<TextBlock>(row.Children[0]);
            Assert.Equal(2, label.MaxLines);
            Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
            Assert.Contains(label.TextLayout.TextLines, line => line.HasCollapsed);
            Assert.Equal("× 19", Assert.IsType<TextBlock>(row.Children[1]).Text);
        }
        finally { window.Close(); }
    });

    private static void Run(Action<DiagnosticsPage> test, Func<DiagnosticTarget, bool>? canRetry = null) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<Avalonia.Platform.ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        TokenApplication.Bind();
        Texts.Initialize(); Texts.SetLanguage("en");
        Root root = new();
        using DiagnosticsPage page = new(_ => true, _ => Task.CompletedTask, _ => Task.FromResult(CheckRequestStatus.Scheduled), canRetry);
        root.Child = page;
        page.Refresh(new DesktopSessionView([], [], [], DesktopSessionState.Ready, null), available: true);
        try { test(page); }
        finally { root.Child = null; }
    });

    private sealed class Root : Decorator, Avalonia.LogicalTree.ILogicalRoot;
}
