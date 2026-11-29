using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
        var overview = page.FindControl<TextBlock>("DiagnosticOverview")!;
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
        var overview = page.FindControl<TextBlock>("DiagnosticOverview")!;
        var section = page.FindControl<Expander>("DiagnosticOverviewSection")!;
        var grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
        Assert.True(summary.IsVisible);
        Assert.Equal("Entries: 4 / 4 · selected: 0 · 1 retry target", summary.Text);
        Assert.Equal("Overview of the current entries", Assert.IsType<TextBlock>(section.Header).Text);
        Assert.Equal("Check · Timeout × 3" + Environment.NewLine + "Request · Waiting × 1", overview.Text);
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
