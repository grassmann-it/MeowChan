using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class DiagnosticsPageTests
{
    [Fact]
    public void ActionTooltipsExplainDisabledStatesAndRetainShortcutsWhenEnabledOrRebound() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        ShortcutBindingsSection previousShortcuts = ShortcutService.CurrentSection;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Window? window = null;
        DiagnosticsPage? page = null;
        try
        {
            Texts.SetLanguage("en");
            ShortcutService.Publish(new ShortcutBindingsSection());

            DiagnosticTarget target = new(DiagnosticTargetKind.Thread, 42);
            DiagnosticEntry problem = new("check:42", "Check", "/g/42", "Rate limited", "HTTP 429 details", target)
            {
                Kind = DiagnosticKind.Check,
                ResourceId = new ResourceId("4chan", "g", "42")
            };
            CheckRequestStatus retryResult = CheckRequestStatus.Stale;
            page = new DiagnosticsPage(_ => true, _ => Task.CompletedTask,
                _ => Task.FromResult(retryResult), _ => true);
            window = new Window { Width = 1100, Height = 800, Content = page };
            DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
            DiagnosticsSnapshot snapshot = new(0, 0, 0, 1, [problem]);
            page.Refresh(view, available: true, snapshot: snapshot);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Button copy = page.FindControl<Button>("CopyDiagnosticButton")!;
            Button open = page.FindControl<Button>("OpenDiagnosticWatchButton")!;
            Button retry = page.FindControl<Button>("RetryDiagnosticButton")!;

            // Without a selection, disabled toolbar buttons still show tooltips explaining why.
            Assert.False(copy.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(copy));
            Assert.Equal(Texts.T("diagnostics.copyPrivacy"), ToolTip.GetTip(copy));

            Assert.False(open.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(open));
            Assert.Equal(
                CommandBindings.Tooltip("watch.show-in-downloads", Texts.T("diagnostics.choose"), Texts.T("diagnostics.openWatch"), "diagnostics"),
                ToolTip.GetTip(open));

            Assert.False(retry.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(retry));
            string retryShortcut = Assert.IsType<string>(CommandCatalog.ShortcutTooltipDisplay("watch.check", "diagnostics"));
            string expectedNoSelectionRetry = CommandBindings.Tooltip("watch.check", Texts.T("diagnostics.choose"), Texts.T("check.action"), "diagnostics");
            Assert.Equal(expectedNoSelectionRetry, ToolTip.GetTip(retry));
            Assert.Contains(retryShortcut, expectedNoSelectionRetry, StringComparison.Ordinal);
            Assert.Contains(Texts.T("diagnostics.choose"), expectedNoSelectionRetry, StringComparison.Ordinal);

            // Selecting an actionable row enables both actions and retains the command shortcut in the tooltip.
            DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            grid.SelectedItem = problem;
            Assert.Same(problem, grid.SelectedItem);
            page.Refresh(view, available: true, snapshot: snapshot);

            Assert.True(copy.IsEnabled);
            Assert.True(open.IsEnabled);
            Assert.True(retry.IsEnabled);
            Assert.Equal(
                CommandBindings.Tooltip("watch.show-in-downloads", null, Texts.T("diagnostics.openWatch"), "diagnostics"),
                ToolTip.GetTip(open));
            string activeRetryTip = Assert.IsType<string>(ToolTip.GetTip(retry));
            Assert.Equal(CommandBindings.Tooltip("watch.check", null, Texts.T("check.action"), "diagnostics"), activeRetryTip);
            Assert.Contains(retryShortcut, activeRetryTip, StringComparison.Ordinal);

            // Rebinding updates the active tooltip without losing the diagnostics context or privacy tooltip.
            ShortcutService.Publish(new ShortcutBindingsSection().Set("watch.check", [ShortcutGesture.Parse("F8")]));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(CommandBindings.Tooltip("watch.check", null, Texts.T("check.action"), "diagnostics"), ToolTip.GetTip(retry));
            Assert.Contains("F8", Assert.IsType<string>(ToolTip.GetTip(retry)), StringComparison.Ordinal);
            Assert.Equal(Texts.T("diagnostics.copyPrivacy"), ToolTip.GetTip(copy));

            // A stale retry result marks the watch removed and keeps both shortcut and removed reason in the tooltip.
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(retry.IsEnabled);
            Assert.False(open.IsEnabled);
            Assert.Equal(
                CommandBindings.Tooltip("watch.check", Texts.T("diagnostics.removed"), Texts.T("check.action"), "diagnostics"),
                ToolTip.GetTip(retry));
            Assert.Equal(
                CommandBindings.Tooltip("watch.show-in-downloads", Texts.T("diagnostics.removed"), Texts.T("diagnostics.openWatch"), "diagnostics"),
                ToolTip.GetTip(open));

            // Selecting a platform row explains that watch actions are unavailable for that target.
            page.FindControl<Expander>("DiagnosticPlatformSection")!.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DataGrid platformGrid = page.FindControl<DataGrid>("PlatformGrid")!;
            platformGrid.SelectedItem = platformGrid.ItemsSource!.Cast<DiagnosticEntry>().First();
            Dispatcher.UIThread.RunJobs();
            Assert.False(retry.IsEnabled);
            Assert.False(open.IsEnabled);
            Assert.Equal(
                CommandBindings.Tooltip("watch.check", Texts.T("menu.unavailable.target"), Texts.T("check.action"), "diagnostics"),
                ToolTip.GetTip(retry));
            Assert.Equal(
                CommandBindings.Tooltip("watch.show-in-downloads", Texts.T("menu.unavailable.target"), Texts.T("diagnostics.openWatch"), "diagnostics"),
                ToolTip.GetTip(open));
        }
        finally
        {
            window?.Close();
            page?.Dispose();
            ShortcutService.Publish(previousShortcuts);
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void CopyActionsReportPoliteConfirmationOnSuccessAndCopyFailedOnError() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");

        bool failCopy = false;
        List<string> copied = [];
        DiagnosticTarget target = new(DiagnosticTargetKind.Thread, 77);
        DiagnosticEntry problem = new("check:77", "Check", "/g/77", "Timeout", "Full timeout details", target)
        {
            Kind = DiagnosticKind.Check,
            ResourceId = new ResourceId("4chan", "g", "77")
        };
        SessionFeedbackStore store = new();
        SessionFeedback feedbackEntry = store.Record(FeedbackCategory.Error, "fixture.copy", "ctx-77", "Fixture failure", "Failure detail text")!;

        using DiagnosticsPage page = new(_ => true, text =>
        {
            if (failCopy) return Task.FromException(new IOException("Clipboard blocked"));
            copied.Add(text);
            return Task.CompletedTask;
        });
        page.AttachFeedback(store);
        Window window = new() { Width = 1100, Height = 800, Content = page };
        try
        {
            DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
            DiagnosticsSnapshot snapshot = new(0, 0, 0, 1, [problem]);
            page.Refresh(view, available: true, snapshot: snapshot);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            grid.SelectedItem = problem;
            page.Refresh(view, available: true, snapshot: snapshot);

            Button copyDiagnostic = page.FindControl<Button>("CopyDiagnosticButton")!;
            TextBlock status = page.FindControl<TextBlock>("DiagnosticsActionError")!;

            // Successful diagnostic copy shows polite localized confirmation without error styling.
            copyDiagnostic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Full timeout details", Assert.Single(copied));
            Assert.Equal(Texts.T("startup.messageCopied"), status.Text);
            Assert.Contains("workspace-meta", status.Classes);
            Assert.DoesNotContain("workspace-error", status.Classes);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));

            // Language switch re-translates the retained copy confirmation via its message key.
            Texts.SetLanguage("de");
            page.Refresh(view, available: true, snapshot: snapshot);
            Assert.Equal(Texts.T("startup.messageCopied"), status.Text);
            Texts.SetLanguage("en");
            page.Refresh(view, available: true, snapshot: snapshot);

            // Failed diagnostic copy reports ctxmenu.copyFailed (not the URL-specific clipboard.writeFailed).
            failCopy = true;
            copyDiagnostic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("ctxmenu.copyFailed"), status.Text);
            Assert.Contains("workspace-error", status.Classes);
            Assert.DoesNotContain("workspace-meta", status.Classes);
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(status));

            // Session feedback copy follows the exact same polite-success and ctxmenu.copyFailed contract.
            page.FindControl<Expander>("SessionFeedbackSection")!.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DataGrid feedbackGrid = page.FindControl<DataGrid>("SessionFeedbackGrid")!;
            feedbackGrid.SelectedItem = feedbackGrid.ItemsSource!.Cast<SessionFeedback>().Single(entry => entry.Id == feedbackEntry.Id);
            Dispatcher.UIThread.RunJobs();
            Button copyFeedback = page.FindControl<Button>("CopySessionFeedbackButton")!;

            failCopy = false;
            copyFeedback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, copied.Count);
            Assert.Equal(Texts.T("startup.messageCopied"), status.Text);
            Assert.Contains("workspace-meta", status.Classes);
            Assert.DoesNotContain("workspace-error", status.Classes);

            failCopy = true;
            copyFeedback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Texts.T("ctxmenu.copyFailed"), status.Text);
            Assert.Contains("workspace-error", status.Classes);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void DiagnosticGridCellTextBlocksUseCharacterEllipsis() => BooruComponentDispatcher.Run(() =>
    {
        string previousLanguage = Texts.Language;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");

        DiagnosticEntry problem = new("check:99", "Check", "/very/long/path/" + new string('a', 120),
            "Long summary " + new string('b', 120), "Details", new DiagnosticTarget(DiagnosticTargetKind.Thread, 99))
        {
            Kind = DiagnosticKind.Check,
            ResourceId = new ResourceId("4chan", "g", "99")
        };
        using DiagnosticsPage page = new();
        Window window = new() { Width = 760, Height = 560, Content = page };
        try
        {
            page.Refresh(new DesktopSessionView([], [], [], DesktopSessionState.Ready, null),
                available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 1, [problem]));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            DataGrid grid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            grid.ScrollIntoView(problem, null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            DataGridCell[] cells = grid.GetVisualDescendants().OfType<DataGridCell>().ToArray();
            Assert.NotEmpty(cells);
            TextBlock[] texts = cells.SelectMany(cell => cell.GetVisualDescendants().OfType<TextBlock>()).ToArray();
            Assert.NotEmpty(texts);
            Assert.All(texts, text =>
            {
                Assert.Equal(TextWrapping.NoWrap, text.TextWrapping);
                Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
            });
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });
}
