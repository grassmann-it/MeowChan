using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.Downloader;
using MeowChan.Rules;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ToastHostTests
{
    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void ShellAnchorsEachPositionWithAndWithoutTheRightInspector(int width) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", ThreadPreviewPlacement = ThreadPreviewPlacement.Right
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = width, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        BooruReviewTestPlatform.Resize(window, width);
        Assert.Equal(width, window.ClientSize.Width);
        window.CloseAllNotifications();

        ToastHost host = window.FindControl<ToastHost>("WorkspaceToasts")!;
        Control footer = window.FindControl<Border>("WorkspaceNavigation")!;
        Control inspector = window.FindControl<Border>("WorkspaceInspector")!;
        Control header = window.FindControl<Border>("DownloadsListHeader")!;
        Control close = window.FindControl<Button>("InspectorCloseButton")!;
        var toggle = window.FindControl<Button>("DetailsToggleButton")!;
        session.Config.ApplicationToastLevel = ToastLevel.All;
        var publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;
        publish.Invoke(window, ["Appearance", "Review this information before continuing.", NotificationType.Information, null, "fixture.toast"]);
        Settle(window);

        foreach (bool panelOpen in new[] { false, true, false })
        {
            if (panelOpen != inspector.IsVisible) toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Equal(panelOpen, inspector.IsEffectivelyVisible);
            foreach (ToastPosition position in Enum.GetValues<ToastPosition>())
            {
                session.Config.ToastPosition = position;
                host.Configure(session.Config);
                Settle(window);
                NotificationCard card = Assert.Single(host.GetVisualDescendants().OfType<NotificationCard>());
                Assert.Equal(1d, card.Opacity);
                Rect bounds = InWindow(card);
                Assert.InRange(bounds.Width, Config.ToastMinimumWidthDefault - 1, Config.ToastMaximumWidthDefault + 1);
                Rect overlay = InWindow(host);
                double right = panelOpen ? InWindow(inspector).Left : overlay.Right;
                if (position == ToastPosition.BottomCenter) Near((overlay.Left + right) / 2, bounds.Center.X);
                else Near(right - WorkspaceMetrics.ToastInset, bounds.Right);
                if (position == ToastPosition.TopRight) Near(InWindow(header).Bottom + WorkspaceMetrics.ToastInset, bounds.Top);
                else Near(InWindow(footer).Top - WorkspaceMetrics.ToastInset, bounds.Bottom);
                if (panelOpen)
                {
                    Assert.True(close.IsEffectivelyVisible);
                    Assert.False(bounds.Intersects(InWindow(close)));
                    Assert.True(bounds.Right < InWindow(inspector).Left);
                }
            }
        }

        int discoveries = window.ToastChromeDiscoveries;
        window.InvalidateArrange();
        Settle(window);
        Assert.Equal(discoveries, window.ToastChromeDiscoveries);

        Rect InWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        static void Near(double expected, double actual) => Assert.InRange(actual, expected - 1, expected + 1);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstTransientToastClearsTheWholePageFooterBeforeDispatcherJobs(bool rules) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", ToastPosition = ToastPosition.BottomRight
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 800, Height = 620, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        window.FindControl<Button>(rules ? "RulesNavigationButton" : "SettingsNavigationButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Border footer;
        if (rules)
        {
            Assert.Equal(MainWindow.WorkspacePage.Rules, window.SelectedPage);
            window.RulesPage.EditScope(MediaRuleScope.Global);
            footer = window.RulesPage.FindControl<Border>("RulesFooterBar")!;
        }
        else
        {
            Assert.True(window.SettingsPageVisible);
            footer = Assert.IsType<Border>(window.SettingsEditor.FindControl<Grid>("SettingsFooter")!.Parent);
        }
        window.CloseAllNotifications();
        Settle(window);
        Assert.True(footer.IsEffectivelyVisible);
        Assert.True(footer.Bounds.Height > 0);

        var host = window.FindControl<ToastHost>("WorkspaceToasts")!;
        Assert.False(host.HasNotices);
        var publish = typeof(MainWindow).GetMethod("ShowTransientActionNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Func<(string Title, string Message)> text = () => ("Appearance", "The work view has changed.");
        FeedbackToastAction[] actions = [new("Undo", () => Task.CompletedTask)];
        Action onClose = () => { };
        int discoveries = window.ToastChromeDiscoveries;
        Assert.IsType<FeedbackToastContent>(publish.Invoke(window, [text, TimeSpan.FromMinutes(1), actions, onClose, "fixture.toast"]));
        Assert.Equal(discoveries + 1, window.ToastChromeDiscoveries);
        window.UpdateLayout();
        AssertPlacement();
        Settle(window);
        AssertPlacement();

        void AssertPlacement()
        {
            var card = Assert.Single(host.GetVisualDescendants().OfType<NotificationCard>());
            double toastBottom = card.TranslatePoint(new Point(0, card.Bounds.Height), window)!.Value.Y;
            double footerTop = footer.TranslatePoint(default, window)!.Value.Y;
            Assert.InRange(toastBottom, footerTop - WorkspaceMetrics.ToastInset - 1, footerTop - WorkspaceMetrics.ToastInset + 1);
        }
    });

    [Fact]
    public void LanguageChangeRefreshesAnActiveToastInPlaceAndInOverflow() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previous = Texts.Language;
        ToastHost host = new();
        host.Configure(new Config { ToastVisibleCount = 1 });
        Window window = new() { Content = host, Width = 800, Height = 650, Classes = { MotionPolicy.OffClass } };
        try
        {
            Texts.SetLanguage("en");
            window.Show();
            DiffSummary diff = WorkViewPolicy.Diff(WorkView.Advanced, WorkView.Barebones);
            var (title, message) = GetText();
            int undoRuns = 0, closed = 0;
            FeedbackToastContent toast = new(title, message, null, host.Close,
                [
                    new(() => Texts.T("workview.switch.undo"), () => { undoRuns++; return Task.CompletedTask; }, "rotate-ccw"),
                    new(() => Texts.T("workview.switch.details"), () => Task.CompletedTask, "info")
                ], getText: GetText);
            host.Show(toast, NotificationType.Information, null, onClose: () => closed++);
            Settle(window);
            NotificationCard card = Assert.Single(host.GetVisualDescendants().OfType<NotificationCard>());
            Button undoButton = toast.ActionButtons[0];
            Assert.Equal("Undo", undoButton.Content);

            Texts.SetLanguage("de");
            Assert.Same(card, Assert.Single(host.GetVisualDescendants().OfType<NotificationCard>()));
            Assert.Same(undoButton, toast.ActionButtons[0]);
            Assert.Equal("Rückgängig", undoButton.Content);
            Assert.Equal("Rückgängig", AutomationProperties.GetName(undoButton));
            Assert.Equal("Arbeitsansicht gewechselt", toast.Title);
            Assert.Equal(WorkViewSwitchCatalog.CompactSummary(diff), toast.Message);
            Assert.Equal(FeedbackToastContent.AccessibleName(toast.Title, toast.Message), AutomationProperties.GetName(toast));

            FeedbackToastContent newer = new("A newer notice", "A message.", null, host.Close);
            host.Show(newer, NotificationType.Information, null);
            Settle(window);
            Button overflow = Assert.Single(host.GetVisualDescendants().OfType<Button>(), button => button.Name == "ToastOverflow");
            MenuFlyout menu = Assert.IsType<MenuFlyout>(overflow.Flyout);
            menu.ShowAt(overflow);
            PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, overflow);
            Assert.StartsWith("Arbeitsansicht gewechselt.", OverflowLabel());

            Texts.SetLanguage("en");
            Assert.StartsWith("Work view changed.", OverflowLabel());
            menu.Hide();
            host.Close(newer);
            Settle(window);
            Assert.Same(toast, Assert.Single(host.GetVisualDescendants().OfType<FeedbackToastContent>()));
            Assert.Equal("Undo", undoButton.Content);
            Assert.Equal(0, closed);
            await toast.RunActionAsync();
            Assert.Equal(1, undoRuns);
            Assert.Equal(1, closed);
            Assert.False(host.HasNotices);

            (string, string) GetText() => (Texts.T("workview.switch.title"), WorkViewSwitchCatalog.CompactSummary(diff));
            string? OverflowLabel() => Assert.IsType<TextBlock>(Assert.IsType<MenuItem>(Assert.Single(menu.Items)).Header).Text;
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previous);
        }
    });

    [Fact]
    public void AFailureBurstKeepsOnlyVisibleControlsAndOneOverflowPage() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ToastHost host = new();
        host.Configure(new Config { ToastVisibleCount = 1 });
        Window window = new() { Content = host, Width = 700, Height = 750, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            FeedbackToastContent undo = new("Undo", "Restore the removed target", null, host.Close,
                [new FeedbackToastAction("Restore", () => Task.CompletedTask)]);
            host.Show(undo, NotificationType.Information, null, essential: true);
            int created = 0;
            SessionFeedbackStore history = new();
            for (int i = 0; i < 200; i++)
            {
                string message = $"Failure {i}";
                SessionFeedback? entry = history.Record(FeedbackCategory.Error, "fixture", null, message);
                host.Show("Error", message, entry, NotificationType.Error, null, () =>
                {
                    created++;
                    return new FeedbackToastContent("Error", message, entry, host.Close);
                });
            }

            Settle(window);
            Assert.Equal(0, created);
            Assert.Same(undo, Assert.Single(host.GetVisualDescendants().OfType<FeedbackToastContent>()));
            Assert.Equal(200, history.Entries.Count);
            Assert.All(history.Entries, entry => Assert.False(history.IsDismissed(entry)));

            Button overflow = Assert.Single(host.GetVisualDescendants().OfType<Button>(), button => button.Name == "ToastOverflow");
            Assert.Equal(Texts.T("toast.overflow", ToastHost.OrdinaryNoticeLimit), overflow.Content);
            MenuFlyout menu = Assert.IsType<MenuFlyout>(overflow.Flyout);
            menu.ShowAt(overflow);
            PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, overflow);
            Assert.Equal(ToastHost.OverflowPageSize + 1, menu.Items.Count);
            Assert.Equal(0, created);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public void OlderToastsCollapseAndAnUndoSurvivesAFullStack(int limit) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ToastHost host = new();
        host.Configure(new Config { ToastVisibleCount = limit });
        Window window = new() { Content = host, Width = 800, Height = 1000, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            FeedbackToastContent undo = new("Undo", "Restore the removed target", null, host.Close,
                [new FeedbackToastAction("Restore", () => Task.CompletedTask)]);
            host.Show(undo, NotificationType.Information, null, essential: true);
            for (int i = 1; i <= 7; i++)
                host.Show(new FeedbackToastContent(i.ToString(), "A notification", null, host.Close), NotificationType.Information, null);
            Settle(window);
            Button overflow = Assert.Single(host.GetVisualDescendants().OfType<Button>(), button => button.Name == "ToastOverflow");
            FeedbackToastContent[] shown = host.GetVisualDescendants().OfType<FeedbackToastContent>().ToArray();
            Assert.Equal(limit, shown.Length);
            Assert.Contains(undo, shown);
            Assert.Equal(Texts.T("toast.overflow", 8 - limit), overflow.Content);
            Assert.Equal(Enumerable.Range(9 - limit, limit - 1).Select(i => i.ToString()), shown.Where(toast => toast != undo).Select(toast => toast.Title));
            undo.DismissButton.Command!.Execute(null);
            Settle(window);
            Assert.Equal(limit, host.GetVisualDescendants().OfType<FeedbackToastContent>().Count());
            Assert.Equal(Texts.T("toast.overflow", 7 - limit), overflow.Content);
            MenuFlyout menu = Assert.IsType<MenuFlyout>(overflow.Flyout);
            menu.ShowAt(overflow);
            PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, overflow);
            Assert.Equal(7 - limit, menu.Items.Count);
            MenuItem oldest = Assert.IsType<MenuItem>(menu.Items.Last());
            Assert.StartsWith("1.", Assert.IsType<TextBlock>(oldest.Header).Text);
            oldest.Command!.Execute(null);
            menu.Hide();
            Settle(window);
            Assert.Contains(host.GetVisualDescendants().OfType<FeedbackToastContent>(), toast => toast.Title == "1");
            Assert.Equal(limit, host.GetVisualDescendants().OfType<FeedbackToastContent>().Count());
            host.CloseAll();
            Assert.Empty(host.GetVisualDescendants().OfType<FeedbackToastContent>());
            Assert.False(overflow.IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void EachOccurrenceShowsInOneChannelWithAccurateBannerCountsActionsAndDiagnostics() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string originalLanguage = Texts.Language;
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en",
            ShowInformationNotifications = true, ShowWarningNotifications = true, ShowErrorNotifications = true,
            ApplicationToastLevel = ToastLevel.All
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        try
        {
            Texts.SetLanguage("en");
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            window.CloseAllNotifications();

            ToastHost toasts = window.FindControl<ToastHost>("WorkspaceToasts")!;
            WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
            TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
            SessionFeedbackStore store = (SessionFeedbackStore)typeof(MainWindow)
                .GetField("_feedback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo publishAction = typeof(MainWindow).GetMethod("ShowActionNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;

            // One-time info and success: toast only, never banner or diagnostics.
            publish.Invoke(window, ["Info", "One-time info notice.", NotificationType.Information, null, "fixture.info"]);
            publish.Invoke(window, ["Done", "One-time success notice.", NotificationType.Success, null, "fixture.success"]);
            Settle(window);
            Assert.False(banner.IsVisible);
            Assert.Equal(2, toasts.GetVisualDescendants().OfType<NotificationCard>().Count());
            Assert.Empty(store.Entries);
            window.CloseAllNotifications();
            Settle(window);

            // Warning: banner only, zero duplicate toasts, recorded in diagnostics.
            publish.Invoke(window, ["Warning", "Folder unavailable.", NotificationType.Warning, "folder-A", "fixture.warn"]);
            Settle(window);
            Assert.True(banner.IsVisible);
            Assert.Equal(NotificationType.Warning, banner.Type);
            Assert.Equal("Folder unavailable.", bannerText.Text);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(bannerText));
            Assert.False(toasts.HasNotices);
            Assert.Empty(toasts.GetVisualDescendants().OfType<NotificationCard>());
            Assert.Equal(1, window.ActiveShellBannerCount);
            SessionFeedback warnEntry = Assert.Single(store.Entries);
            Assert.Equal(1, warnEntry.Count);

            // Repeat same warning: updates repeat count in banner, still zero toasts.
            publish.Invoke(window, ["Warning", "Folder unavailable.", NotificationType.Warning, "folder-A", "fixture.warn"]);
            Settle(window);
            Assert.Equal("Folder unavailable. ×2", bannerText.Text);
            Assert.Equal(1, window.ActiveShellBannerCount);
            Assert.Equal(2, Assert.Single(store.Entries).Count);
            Assert.False(toasts.HasNotices);

            // Distinct error with action: combined count in banner, highest severity, action preserved, still zero toasts.
            int actionRuns = 0;
            FeedbackToastAction[] actions = [new(() => "Repair now", () => { actionRuns++; return Task.CompletedTask; })];
            publishAction.Invoke(window, ["Error", "Storage write failed.", NotificationType.Error, actions, "disk-B", "fixture.err"]);
            Settle(window);
            Assert.True(banner.IsVisible);
            Assert.Equal(NotificationType.Error, banner.Type);
            Assert.Equal("Storage write failed. · +1 more message", bannerText.Text);
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(bannerText));
            Assert.Equal(2, window.ActiveShellBannerCount);
            Assert.Equal(2, store.Entries.Count);
            Assert.False(toasts.HasNotices);

            Button customAction = Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ShellFeedbackActionButton");
            Assert.True(customAction.IsEffectivelyVisible);
            Assert.Equal("Repair now", customAction.Content);
            customAction.Command!.Execute(null);
            await BooruTestSupport.WaitAsync(() => actionRuns == 1, "banner custom action execution");

            // Dismissing the error reveals the remaining warning and preserves all diagnostics entries.
            SessionFeedback errEntry = store.Entries.Single(entry => entry.Operation == "fixture.err");
            window.DismissShellFeedback(errEntry);
            Settle(window);
            Assert.True(banner.IsVisible);
            Assert.Equal(NotificationType.Warning, banner.Type);
            Assert.Equal("Folder unavailable. ×2", bannerText.Text);
            Assert.Equal(1, window.ActiveShellBannerCount);
            Assert.Equal(2, store.Entries.Count);

            // Dismissing the remaining warning hides the banner without deleting diagnostics.
            window.DismissShellFeedback(warnEntry);
            Settle(window);
            Assert.False(banner.IsVisible);
            Assert.Equal(0, window.ActiveShellBannerCount);
            Assert.Equal(2, store.Entries.Count);

            // Suppressed popups still surface warnings/errors in the banner once.
            session.Config.ShowWarningNotifications = false;
            session.Config.ShowErrorNotifications = false;
            publish.Invoke(window, ["Error", "Suppressed popup error.", NotificationType.Error, "disk-C", "fixture.suppressed"]);
            Settle(window);
            Assert.True(banner.IsVisible);
            Assert.Equal("Suppressed popup error.", bannerText.Text);
            Assert.False(toasts.HasNotices);
            Assert.Equal(3, store.Entries.Count);
        }
        finally { Texts.SetLanguage(originalLanguage); }
    });

    [Fact]
    public void DefensiveBannerCleanupClosesStaleToastAndDropsMatchingStartupQueueEntry() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en",
            ShowWarningNotifications = true, ShowErrorNotifications = true
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 1000, Height = 800, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        window.CloseAllNotifications();

        ToastHost toasts = window.FindControl<ToastHost>("WorkspaceToasts")!;
        WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
        TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
        const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
        SessionFeedbackStore store = (SessionFeedbackStore)typeof(MainWindow).GetField("_feedback", nonPublic)!.GetValue(window)!;
        MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", nonPublic)!;
        MethodInfo render = typeof(MainWindow).GetMethod("RenderNotification", nonPublic)!;
        object queue = typeof(MainWindow).GetField("_startupNotifications", nonPublic)!.GetValue(window)!;
        Type pendingType = queue.GetType().GetGenericArguments()[0];

        // Seed an open toast and a queued startup entry for the same occurrence.
        SessionFeedback initial = store.Record(FeedbackCategory.Warning, "fixture.escalate", "ctx-1", "Shared warning")!;
        toasts.Show(new FeedbackToastContent("Warning", initial.Summary, initial, toasts.Close), NotificationType.Warning, null);
        object queuedPending = pendingType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(ctor => ctor.GetParameters().Length == 8)
            .Invoke(["Warning", initial.Summary, NotificationType.Warning, FeedbackCategory.Warning, "fixture.escalate", initial, null, false]);
        queue.GetType().GetMethod("AddLast", [pendingType])!.Invoke(queue, [queuedPending]);
        Settle(window);
        Assert.Single(toasts.GetVisualDescendants().OfType<NotificationCard>());
        Assert.Equal(1, (int)queue.GetType().GetProperty("Count")!.GetValue(queue)!);

        // Escalate the same occurrence through ShowNotification -> banner closes the matching toast and drops startup queue entries.
        publish.Invoke(window, ["Warning", "Shared warning", NotificationType.Warning, "ctx-1", "fixture.escalate"]);
        Settle(window);
        Assert.True(banner.IsVisible);
        Assert.Equal("Shared warning ×2", bannerText.Text);
        Assert.False(toasts.HasNotices);
        Assert.Empty(toasts.GetVisualDescendants().OfType<NotificationCard>());
        Assert.Equal(0, (int)queue.GetType().GetProperty("Count")!.GetValue(queue)!);

        // Even replaying the previously captured startup item through RenderNotification must not reopen a popup.
        render.Invoke(window, [queuedPending]);
        Settle(window);
        Assert.False(toasts.HasNotices);
        Assert.Empty(toasts.GetVisualDescendants().OfType<NotificationCard>());
    });

    [Fact]
    public void OpenDiagnosticsActionHidesOnlyWhileDiagnosticsIsOpenAndKeepsRepairAndTrashActions() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string originalLanguage = Texts.Language;
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en"
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        try
        {
            Texts.SetLanguage("en");
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);

            WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
            Button diagnosticsButton = window.FindControl<Button>("ShellFeedbackDiagnosticsButton")!;
            MinLineWrapPanel actionsPanel = window.FindControl<MinLineWrapPanel>("ShellFeedbackActions")!;
            MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;

            publish.Invoke(window, ["Error", "General error.", NotificationType.Error, null, "fixture.diag"]);
            Settle(window);
            Assert.True(banner.IsVisible);
            Assert.True(diagnosticsButton.IsVisible);
            Assert.True(actionsPanel.IsVisible);

            // Status -> Statistics is not Diagnostics, so Open Diagnostics remains visible.
            Assert.True(window.ShowStatus(StatusSegment.Statistics));
            Settle(window);
            Assert.True(diagnosticsButton.IsVisible);

            // Status -> Diagnostics hides Open Diagnostics.
            Assert.True(window.ShowStatus(StatusSegment.Diagnostics));
            Settle(window);
            Assert.True(window.DiagnosticsSegmentShown);
            Assert.False(diagnosticsButton.IsVisible);
            Assert.False(actionsPanel.IsVisible);

            // Leaving Diagnostics brings Open Diagnostics back.
            window.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.False(window.DiagnosticsSegmentShown);
            Assert.True(diagnosticsButton.IsVisible);
            Assert.True(actionsPanel.IsVisible);

            // On Diagnostics, a media trash failure hides Open Diagnostics but keeps Open trash visible.
            Assert.True(window.ShowStatus(StatusSegment.Diagnostics));
            publish.Invoke(window, ["Trash", "Could not move file.", NotificationType.Warning, "a.jpg", MainWindow.MediaTrashMoveFailureOperation]);
            Settle(window);
            Assert.False(diagnosticsButton.IsVisible);
            Assert.True(actionsPanel.IsVisible);
            Button trashButton = Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ShellFeedbackActionButton");
            Assert.True(trashButton.IsVisible);
            Assert.Equal(Texts.T("mediaTrash.open"), trashButton.Content);

            // On Diagnostics, startup plugin repair targets Sources/Plugins, so its action button stays visible.
            publish.Invoke(window, ["Session", "Plugin repair needed.", NotificationType.Warning, null, "plugins.startup.repair"]);
            Settle(window);
            Assert.True(diagnosticsButton.IsVisible);
            Assert.Equal(Texts.T("plugins.repair.action"), AutomationProperties.GetName(diagnosticsButton));
        }
        finally { Texts.SetLanguage(originalLanguage); }
    });

    [Fact]
    public void DismissingInDiagnosticsOrBannerSynchronizesBothSurfacesAndNeverResurfacesAcknowledgedNotice() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string originalLanguage = Texts.Language;
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en"
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        try
        {
            Texts.SetLanguage("en");
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            window.CloseAllNotifications();

            WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
            TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
            Button bannerDismiss = window.FindControl<Button>("ShellFeedbackDismissButton")!;
            SessionFeedbackStore store = (SessionFeedbackStore)typeof(MainWindow)
                .GetField("_feedback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo publishAction = typeof(MainWindow).GetMethod("ShowActionNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;

            int storeChanged = 0;
            store.Changed += () => storeChanged++;

            // Publish Warning A (with custom action) and then Warning B.
            FeedbackToastAction[] actionA = [new(() => "Act A", () => Task.CompletedTask)];
            publishAction.Invoke(window, ["Warning", "Warning A", NotificationType.Warning, actionA, "ctx-A", "fixture.a"]);
            publish.Invoke(window, ["Warning", "Warning B", NotificationType.Warning, "ctx-B", "fixture.b"]);
            Settle(window);
            Assert.True(banner.IsVisible);
            Assert.Equal(2, window.ActiveShellBannerCount);
            Assert.Equal("Warning B · +1 more message", bannerText.Text);
            int changesBeforeDismiss = storeChanged;

            // Open Diagnostics, select A, and acknowledge it with the real button.
            Assert.True(window.ShowStatus(StatusSegment.Diagnostics));
            Settle(window);
            DiagnosticsPage diagnostics = Assert.IsType<DiagnosticsPage>(window.DiagnosticsPageHost.Content);
            Expander feedbackSection = diagnostics.FindControl<Expander>("SessionFeedbackSection")!;
            DataGrid feedbackGrid = diagnostics.FindControl<DataGrid>("SessionFeedbackGrid")!;
            Button markReadButton = diagnostics.FindControl<Button>("DismissSessionFeedbackButton")!;
            feedbackSection.IsExpanded = true;
            SessionFeedback entryA = store.Entries.Single(entry => entry.Operation == "fixture.a");
            feedbackGrid.SelectedItem = entryA;
            Settle(window);
            Assert.True(markReadButton.IsEnabled);

            markReadButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.False(markReadButton.IsEnabled);
            Assert.Equal(changesBeforeDismiss, storeChanged);
            Assert.Equal(1, window.ActiveShellBannerCount);
            Assert.Equal("Warning B", bannerText.Text);
            Assert.Equal(2, store.Entries.Count);

            // Closing B via the real banner dismiss button must hide the banner instead of resurfacing A.
            ClickButton(window, bannerDismiss);
            Assert.False(banner.IsVisible);
            Assert.Equal(0, window.ActiveShellBannerCount);
            Assert.Empty(banner.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "ShellFeedbackActionButton"));
            Assert.Equal(2, store.Entries.Count);

            // Reverse direction: dismissing C in the banner updates the already-selected row's button in Diagnostics.
            publish.Invoke(window, ["Warning", "Warning C", NotificationType.Warning, "ctx-C", "fixture.c"]);
            Settle(window);
            SessionFeedback entryC = store.Entries.Single(entry => entry.Operation == "fixture.c");
            feedbackGrid.SelectedItem = entryC;
            Settle(window);
            Assert.True(banner.IsVisible);
            Assert.True(markReadButton.IsEnabled);

            ClickButton(window, bannerDismiss);
            Assert.False(banner.IsVisible);
            Assert.Equal(0, window.ActiveShellBannerCount);
            Assert.False(markReadButton.IsEnabled);
            Assert.Equal(3, store.Entries.Count);

            // Switching the attached store unsubscribes from the previous store's Dismissed event.
            SessionFeedbackStore replacement = new();
            diagnostics.AttachFeedback(replacement);
            SessionFeedback entryD = store.Record(FeedbackCategory.Warning, "fixture.d", "ctx-D", "Warning D")!;
            store.Dismiss(entryD);
            Settle(window);
            Assert.Equal(0, window.ActiveShellBannerCount);
        }
        finally { Texts.SetLanguage(originalLanguage); }

        static void ClickButton(Window root, Button button)
        {
            ContextGestures.CommitRender(root);
            Point center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), root)!.Value;
            root.MouseDown(center, MouseButton.Left);
            root.MouseUp(center, MouseButton.Left);
            Settle(root);
        }
    });

    [Fact]
    public void RepeatedBannerNoticeKeepsFocusedActionControlAndLocksInFlightExecution() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string originalLanguage = Texts.Language;
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en"
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        try
        {
            Texts.SetLanguage("en");
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            window.CloseAllNotifications();

            WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
            TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
            SessionFeedbackStore store = (SessionFeedbackStore)typeof(MainWindow)
                .GetField("_feedback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo publishAction = typeof(MainWindow).GetMethod("ShowActionNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;

            int runs = 0;
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            FeedbackToastAction[] MakeAction() =>
            [
                new(() => "Open trash", async () =>
                {
                    runs++;
                    started.TrySetResult();
                    await release.Task;
                }, "trash-2")
            ];

            // Older notice O followed by actionable warning A.
            publish.Invoke(window, ["Warning", "Older warning", NotificationType.Warning, "ctx-O", "fixture.older"]);
            publishAction.Invoke(window, ["Warning", "Trash move failed", NotificationType.Warning, MakeAction(), "ctx-A", "fixture.trash"]);
            Settle(window);
            Button actionButton = Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ShellFeedbackActionButton");
            Assert.True(actionButton.Focus(NavigationMethod.Tab));
            Assert.True(actionButton.IsFocused);

            // Repeating A must keep the exact focused Button control and update the count.
            publishAction.Invoke(window, ["Warning", "Trash move failed", NotificationType.Warning, MakeAction(), "ctx-A", "fixture.trash"]);
            Settle(window);
            Button afterRepeat = Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ShellFeedbackActionButton");
            Assert.Same(actionButton, afterRepeat);
            Assert.True(actionButton.IsFocused);
            Assert.Equal("Trash move failed ×2 · +1 more message", bannerText.Text);

            // Dismissing the older hidden notice O must also keep A's focused Button control intact.
            SessionFeedback olderEntry = store.Entries.Single(entry => entry.Operation == "fixture.older");
            window.DismissShellFeedback(olderEntry);
            Settle(window);
            Assert.Same(actionButton, Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ShellFeedbackActionButton"));
            Assert.True(actionButton.IsFocused);
            Assert.Equal("Trash move failed ×2", bannerText.Text);

            // Start the action and hold it; repeats and B -> dismiss B -> A must keep the action locked.
            actionButton.Command!.Execute(null);
            await started.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            Settle(window);
            Assert.Equal(1, runs);
            Assert.False(actionButton.IsEnabled);

            publishAction.Invoke(window, ["Warning", "Trash move failed", NotificationType.Warning, MakeAction(), "ctx-A", "fixture.trash"]);
            Settle(window);
            Assert.Same(actionButton, Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ShellFeedbackActionButton"));
            Assert.False(actionButton.IsEnabled);
            actionButton.Command!.Execute(null);
            Settle(window);
            Assert.Equal(1, runs);

            publish.Invoke(window, ["Warning", "Interrupting warning", NotificationType.Warning, "ctx-B", "fixture.interrupt"]);
            Settle(window);
            SessionFeedback interrupting = store.Entries.Single(entry => entry.Operation == "fixture.interrupt");
            window.DismissShellFeedback(interrupting);
            Settle(window);
            Button restoredButton = Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ShellFeedbackActionButton");
            Assert.False(restoredButton.IsEnabled);
            restoredButton.Command!.Execute(null);
            Settle(window);
            Assert.Equal(1, runs);

            release.TrySetResult();
            await BooruTestSupport.WaitAsync(() => restoredButton.IsEnabled, "the banner action button to re-enable after completion");

            // Real replacement while the removed custom button has focus moves focus to a remaining banner button.
            Assert.True(restoredButton.Focus(NavigationMethod.Tab));
            Assert.True(restoredButton.IsFocused);
            publish.Invoke(window, ["Warning", "Replacement warning", NotificationType.Warning, "ctx-C", "fixture.replace"]);
            Settle(window);
            Assert.True(banner.IsKeyboardFocusWithin);

            // Real replacement while focus is outside the banner must not steal focus.
            Button downloadsButton = window.FindControl<Button>("DownloadsNavigationButton")!;
            Assert.True(downloadsButton.Focus(NavigationMethod.Tab));
            Assert.True(downloadsButton.IsFocused);
            publish.Invoke(window, ["Warning", "Second replacement", NotificationType.Warning, "ctx-D", "fixture.replace2"]);
            Settle(window);
            Assert.True(downloadsButton.IsFocused);
            Assert.False(banner.IsKeyboardFocusWithin);
        }
        finally { Texts.SetLanguage(originalLanguage); }
    });

    [Fact]
    public void PressedBannerDiagnosticsActionDiscardsGestureWhenTargetChangesBeforeRelease() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string originalLanguage = Texts.Language;
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en"
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        try
        {
            Texts.SetLanguage("en");
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            window.CloseAllNotifications();

            Button actionButton = window.FindControl<Button>("ShellFeedbackDiagnosticsButton")!;
            SessionFeedbackStore store = (SessionFeedbackStore)typeof(MainWindow)
                .GetField("_feedback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;

            // Space key: press on ordinary warning A, then publish plugin repair B before Space release -> must discard.
            publish.Invoke(window, ["Warning", "Warning A", NotificationType.Warning, "ctx-A", "fixture.a"]);
            Settle(window);
            Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
            Assert.True(actionButton.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Settle(window);

            publish.Invoke(window, ["Session", "Plugin repair needed", NotificationType.Warning, null, "plugins.startup.repair"]);
            Settle(window);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Settle(window);
            Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
            Assert.False(window.DiagnosticsSegmentShown);

            // Pointer: press on ordinary warning A2, then publish ordinary warning B2 before release -> must discard.
            foreach (SessionFeedback existing in store.Entries.ToArray()) window.DismissShellFeedback(existing);
            Settle(window);
            publish.Invoke(window, ["Warning", "Warning A2", NotificationType.Warning, "ctx-A2", "fixture.a2"]);
            Settle(window);
            ContextGestures.CommitRender(window);
            Point actionCenter = actionButton.TranslatePoint(new Point(actionButton.Bounds.Width / 2, actionButton.Bounds.Height / 2), window)!.Value;
            window.MouseDown(actionCenter, MouseButton.Left);
            Settle(window);

            publish.Invoke(window, ["Warning", "Warning B2", NotificationType.Warning, "ctx-B2", "fixture.b2"]);
            Settle(window);
            window.MouseUp(actionCenter, MouseButton.Left);
            Settle(window);
            Assert.Equal(MainWindow.WorkspacePage.Downloads, window.SelectedPage);
            Assert.False(window.DiagnosticsSegmentShown);

            // An uninterrupted gesture on the current target B2 still opens Diagnostics focused on B2.
            Assert.True(actionButton.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Settle(window);
            Assert.True(window.DiagnosticsSegmentShown);
            DiagnosticsPage diagnostics = Assert.IsType<DiagnosticsPage>(window.DiagnosticsPageHost.Content);
            SessionFeedback selected = Assert.IsType<SessionFeedback>(diagnostics.FindControl<DataGrid>("SessionFeedbackGrid")!.SelectedItem);
            Assert.Equal("fixture.b2", selected.Operation);
        }
        finally { Texts.SetLanguage(originalLanguage); }
    });

    [Fact]
    public void WarningPublishedAfterErrorAnnouncesAsPoliteWarningAndTargetsTheWarning() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string originalLanguage = Texts.Language;
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en"
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        try
        {
            Texts.SetLanguage("en");
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            window.CloseAllNotifications();

            WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
            TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
            Button actionButton = window.FindControl<Button>("ShellFeedbackDiagnosticsButton")!;
            MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;

            // Error A arrives first -> assertive error announcement and error severity icon.
            publish.Invoke(window, ["Error", "Disk write failed.", NotificationType.Error, "disk-A", "fixture.errA"]);
            Settle(window);
            Assert.Equal(NotificationType.Error, banner.Type);
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(bannerText));
            Assert.Equal(WorkspaceBanner.AnnouncedText(NotificationType.Error, "Disk write failed."),
                AutomationProperties.GetName(bannerText));

            // Warning B arrives after Error A -> banner keeps Error icon, but announcement and live priority belong to Warning B.
            publish.Invoke(window, ["Warning", "Folder unavailable.", NotificationType.Warning, "folder-B", "fixture.warnB"]);
            Settle(window);
            Assert.Equal(NotificationType.Error, banner.Type);
            Assert.Equal("Folder unavailable. · +1 more message", bannerText.Text);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(bannerText));
            Assert.Equal(WorkspaceBanner.AnnouncedText(NotificationType.Warning, "Folder unavailable. · +1 more message"),
                AutomationProperties.GetName(bannerText));

            // Activating the banner action opens Diagnostics targeting Warning B.
            actionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.True(window.DiagnosticsSegmentShown);
            DiagnosticsPage diagnostics = Assert.IsType<DiagnosticsPage>(window.DiagnosticsPageHost.Content);
            SessionFeedback selected = Assert.IsType<SessionFeedback>(diagnostics.FindControl<DataGrid>("SessionFeedbackGrid")!.SelectedItem);
            Assert.Equal("fixture.warnB", selected.Operation);
        }
        finally { Texts.SetLanguage(originalLanguage); }
    });

    [Fact]
    public void StorageConfirmationBannerUpdatesOnPartialSuccessClearsOnFullSuccessAndStaysOnCancelWithoutDismissingFutureCases() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalLanguage = Texts.Language;
            using TempDirectory temp = new();
            string downloadPath = Path.Combine(temp.Path, "media");
            new Config
            {
                DownloadPath = downloadPath, FirstRunSetupVersion = 1,
                AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en"
            }.SaveConfig(temp.Path);
            Directory.CreateDirectory(downloadPath);
            await using DesktopSessionHost session = new(temp.Path, []);
            await using MainWindow window = new(session)
            {
                Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
            };
            try
            {
                Texts.SetLanguage("en");
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.CloseAllNotifications();

                WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
                TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
                SessionFeedbackStore store = (SessionFeedbackStore)typeof(MainWindow)
                    .GetField("_feedback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;

                Dictionary<string, long> waiting = new(StringComparer.Ordinal)
                {
                    ["https://storage.invalid/a/1"] = 1,
                    ["https://storage.invalid/a/2"] = 1
                };
                window.StorageCandidatesForTests = () => waiting;

                publish.Invoke(window, ["Warning", "Unrelated warning", NotificationType.Warning, "ctx-other", "fixture.other"]);
                window.ShowPendingStorageConfirmationNotice();
                Settle(window);

                string expectedTwo = SessionFeedbackStore.FormatBannerMessage(
                    store.Entries.Last(entry => entry.Operation == "downloads.confirmLocation"), 2);
                Assert.True(banner.IsVisible);
                Assert.Equal(2, window.ActiveShellBannerCount);
                Assert.Equal(expectedTwo, bannerText.Text);
                Button adoptButton = Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "ShellFeedbackActionButton");
                Assert.True(adoptButton.IsEnabled);

                // 1. Dialog cancel: keeps the exact banner and re-enables the action.
                TaskCompletionSource cancelSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
                window.ConfirmStorageScopeForTests = (_, _) =>
                {
                    cancelSeen.TrySetResult();
                    return Task.FromResult<IReadOnlyDictionary<string, long>?>(null);
                };
                adoptButton.Command!.Execute(null);
                await cancelSeen.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(() => adoptButton.IsEnabled, "action re-enabled after dialog cancel");
                Settle(window);
                Assert.Equal(2, window.ActiveShellBannerCount);
                Assert.Equal(expectedTwo, bannerText.Text);

                // 2. Partial success: updates the banner count from 2 to 1.
                TaskCompletionSource partialDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
                window.ConfirmStorageScopeForTests = (all, _) => Task.FromResult<IReadOnlyDictionary<string, long>?>(
                    new Dictionary<string, long>(StringComparer.Ordinal) { ["https://storage.invalid/a/1"] = all["https://storage.invalid/a/1"] });
                window.ConfirmStorageRunForTests = (_, scope, _, _) =>
                {
                    foreach (string url in scope.Keys) waiting.Remove(url);
                    StorageConfirmationResult partial = new();
                    partial.RecordAdopted();
                    partialDone.TrySetResult();
                    return Task.FromResult(partial);
                };
                adoptButton.Command!.Execute(null);
                await partialDone.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(() => bannerText.Text!.Contains(Texts.T("work.confirmLocationSummary", 1), StringComparison.Ordinal),
                    "updated storage confirmation count after partial success");
                Settle(window);
                Assert.Equal(2, window.ActiveShellBannerCount);
                Button remainingButton = Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "ShellFeedbackActionButton");
                await BooruTestSupport.WaitAsync(() => remainingButton.IsEnabled, "remaining confirmation action enabled");

                // 3. Full success: removes only the storage confirmation banner, keeps unrelated warning, sets no dismissal tombstone.
                TaskCompletionSource fullDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
                window.ConfirmStorageScopeForTests = (all, _) => Task.FromResult<IReadOnlyDictionary<string, long>?>(all);
                window.ConfirmStorageRunForTests = (_, scope, _, _) =>
                {
                    foreach (string url in scope.Keys) waiting.Remove(url);
                    StorageConfirmationResult completed = new();
                    completed.RecordAdopted();
                    fullDone.TrySetResult();
                    return Task.FromResult(completed);
                };
                remainingButton.Command!.Execute(null);
                await fullDone.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(() => window.ActiveShellBannerCount == 1,
                    "storage confirmation banner cleared after confirming all candidates");
                Settle(window);
                Assert.True(banner.IsVisible);
                Assert.Equal("Unrelated warning", bannerText.Text);
                Assert.Empty(banner.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "ShellFeedbackActionButton"));
                Assert.All(store.Entries.Where(entry => entry.Operation == "downloads.confirmLocation"),
                    entry => Assert.False(store.IsDismissed(entry)));

                // 4. Future candidates (even with the same URL/generation as before) can still display a fresh confirmation banner.
                waiting["https://storage.invalid/a/2"] = 1;
                window.ShowPendingStorageConfirmationNotice();
                Settle(window);
                Assert.Equal(2, window.ActiveShellBannerCount);
                Assert.Contains(Texts.T("work.confirmLocationSummary", 1), bannerText.Text, StringComparison.Ordinal);
                Button freshButton = Assert.Single(banner.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "ShellFeedbackActionButton");

                // 5. If candidates are replaced before the old button is clicked, the old button must not confirm the new list.
                int scopeCalls = 0;
                window.ConfirmStorageScopeForTests = (_, _) =>
                {
                    scopeCalls++;
                    return Task.FromResult<IReadOnlyDictionary<string, long>?>(null);
                };
                waiting.Clear();
                waiting["https://storage.invalid/b/99"] = 2;
                freshButton.Command!.Execute(null);
                Settle(window);
                Assert.Equal(0, scopeCalls);
            }
            finally { Texts.SetLanguage(originalLanguage); }
        });

    [Fact]
    public void GalleryRoundTripHidesAndRestoresValidPersistentDecisionsWhileTimedUndoStillExpires() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalLanguage = Texts.Language;
            using TempDirectory temp = new();
            string downloadPath = Path.Combine(temp.Path, "media");
            new Config
            {
                DownloadPath = downloadPath, FirstRunSetupVersion = 1,
                AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en",
                ShowInformationNotifications = true, ApplicationToastLevel = ToastLevel.All
            }.SaveConfig(temp.Path);
            Directory.CreateDirectory(downloadPath);
            // Exercise a valid update decision while keeping this session's transport offline.
            await using DesktopSessionHost session = new(temp.Path, [], updateSessionFactory: (profile, config) =>
                new UpdateSession(profile, config, new HttpClient(new UpdateServiceTests.FakeHandler { Offline = true }),
                    disableEnvironment: () => null));
            await using MainWindow window = new(session)
            {
                Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
            };
            try
            {
                Texts.SetLanguage("en");
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.CloseAllNotifications();

                const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
                ToastHost toasts = window.FindControl<ToastHost>("WorkspaceToasts")!;
                WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
                MethodInfo showUpdate = typeof(MainWindow).GetMethod("ShowUpdateAvailableToast", nonPublic)!;
                MethodInfo showEssential = typeof(MainWindow).GetMethod("ShowEssentialActionNotification", nonPublic)!;
                MethodInfo hideForGallery = typeof(MainWindow).GetMethod("HideFeedbackForGallery", nonPublic)!;
                MethodInfo setGalleryCovers = typeof(MainWindow).GetMethod("SetGalleryCoversWorkspace", nonPublic)!;

                List<Action> scheduledExpiries = new();
                toasts.ScheduleExpiry = (callback, _) =>
                {
                    scheduledExpiries.Add(callback);
                    return new ActionDisposable(() => { });
                };

                UpdateInfo update = new(SemanticVersion.Parse("99.0.0"),
                    new Uri("https://example.invalid/releases/99.0.0"),
                    new Uri("https://example.invalid/downloads/99.0.0"));

                // Persistence is independent from essential: disabling information popups still suppresses the update toast.
                session.Config.ShowInformationNotifications = false;
                showUpdate.Invoke(window, [update]);
                Settle(window);
                Assert.False(toasts.HasNotices);

                // With popups enabled, open a persistent update decision, a timed essential Undo, and an open banner decision.
                session.Config.ShowInformationNotifications = true;
                showUpdate.Invoke(window, [update]);
                Assert.Empty(scheduledExpiries); // Persistent update decision has no expiry timer.

                FeedbackToastAction[] undoActions = [new(() => "Undo", () => Task.CompletedTask)];
                showEssential.Invoke(window, ["Removed", "Watch removed.", NotificationType.Information, undoActions, null, "watch.remove"]);
                Action expireFirstUndo = Assert.Single(scheduledExpiries);

                Dictionary<string, long> waiting = new(StringComparer.Ordinal) { ["https://storage.invalid/g/1"] = 1 };
                window.StorageCandidatesForTests = () => waiting;
                window.ShowPendingStorageConfirmationNotice();
                Settle(window);

                Assert.Equal(2, toasts.GetVisualDescendants().OfType<FeedbackToastContent>().Count());
                Assert.True(banner.IsVisible);

                // Enter gallery: both toasts and shell banner are hidden; timed Undo continues expiring during the gallery.
                hideForGallery.Invoke(window, null);
                setGalleryCovers.Invoke(window, [true]);
                Settle(window);
                Assert.False(toasts.IsVisible);
                Assert.Empty(toasts.GetVisualDescendants().OfType<NotificationCard>());
                Assert.False(banner.IsVisible);

                expireFirstUndo();
                Settle(window);

                // Leave gallery: persistent update decision and still-open storage banner return; expired Undo stays gone.
                setGalleryCovers.Invoke(window, [false]);
                Settle(window);
                FeedbackToastContent restoredUpdate = Assert.Single(toasts.GetVisualDescendants().OfType<FeedbackToastContent>());
                Assert.Equal(Texts.T("updates.toastTitle", update.Version), restoredUpdate.Title);
                Assert.True(banner.IsVisible);
                Assert.Equal(1, window.ActiveShellBannerCount);

                // Second gallery round-trip: invalidating update and resolving storage hides both permanently on return.
                hideForGallery.Invoke(window, null);
                setGalleryCovers.Invoke(window, [true]);
                Settle(window);
                session.Config.ShowInformationNotifications = false;
                waiting.Clear();
                setGalleryCovers.Invoke(window, [false]);
                Settle(window);
                Assert.False(toasts.HasNotices);
                Assert.Empty(toasts.GetVisualDescendants().OfType<NotificationCard>());
                Assert.False(banner.IsVisible);
                Assert.Equal(0, window.ActiveShellBannerCount);

                // Third round-trip: a timed essential Undo that has NOT expired yet survives gallery return and expires afterward.
                scheduledExpiries.Clear();
                showEssential.Invoke(window, ["Removed", "Second watch removed.", NotificationType.Information, undoActions, null, "watch.remove"]);
                Settle(window);
                Action expireSecondUndo = Assert.Single(scheduledExpiries);
                Assert.Single(toasts.GetVisualDescendants().OfType<FeedbackToastContent>());

                hideForGallery.Invoke(window, null);
                setGalleryCovers.Invoke(window, [true]);
                Settle(window);
                Assert.False(toasts.IsVisible);

                setGalleryCovers.Invoke(window, [false]);
                Settle(window);
                FeedbackToastContent returnedUndo = Assert.Single(toasts.GetVisualDescendants().OfType<FeedbackToastContent>());
                Assert.Equal("Second watch removed.", returnedUndo.Message);

                expireSecondUndo();
                Settle(window);
                Assert.False(toasts.HasNotices);
            }
            finally { Texts.SetLanguage(originalLanguage); }
        });

    [Fact]
    public void ObsoleteNotificationControlsAreRemovedWhileRemainingSettingsWorkThroughTheRealShell() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalLanguage = Texts.Language;
            using TempDirectory temp = new();
            // Old profiles carrying the three retired fields must continue to load cleanly.
            File.WriteAllText(Path.Combine(temp.Path, "settings.json"),
                "{\"DownloadPath\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(temp.Path, "media"))
                + ",\"FirstRunSetupVersion\":1,\"AutomaticUpdateChecks\":false,\"WorkspaceMode\":\"Advanced\",\"Language\":\"en\","
                + "\"ShowWarningNotifications\":false,\"ShowErrorNotifications\":false,\"ToastWarningSeconds\":14}");
            Config legacy = Config.LoadConfig(temp.Path);
            Assert.False(legacy.ShowWarningNotifications);
            Assert.False(legacy.ShowErrorNotifications);
            Assert.Equal(14, legacy.ToastWarningSeconds);

            await using DesktopSessionHost session = new(temp.Path, []);
            await using MainWindow window = new(session)
            {
                Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
            };
            try
            {
                Texts.SetLanguage("en");
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.CloseAllNotifications();

                // Verify the three ineffective controls are absent from Settings UI and search, and the channel rule is localized everywhere.
                SettingsEditor editor = window.SettingsEditor;
                Assert.Null(editor.FindControl<Control>("WarningNotificationsInput"));
                Assert.Null(editor.FindControl<Control>("ErrorNotificationsInput"));
                Assert.Null(editor.FindControl<Control>("ToastWarningSecondsInput"));
                Assert.False(editor.HasSetting("WarningNotifications"));
                Assert.False(editor.HasSetting("ErrorNotifications"));
                Assert.False(editor.HasSetting(nameof(Config.ToastWarningSeconds)));
                Assert.True(editor.HasSetting("InformationNotifications"));
                Assert.True(editor.HasSetting(nameof(Config.ToastActionSeconds)));
                Assert.True(editor.HasSetting(nameof(Config.ToastMinimumSeconds)));
                Assert.True(editor.HasSetting(nameof(Config.ToastMaximumSeconds)));
                TextBlock channelRule = Assert.IsType<TextBlock>(editor.FindControl<TextBlock>("NotificationChannelRuleHintText"));
                Assert.Equal(Texts.T("feedback.channelRule"), channelRule.Text);
                foreach (LanguageInfo language in Texts.Languages)
                {
                    Texts.SetLanguage(language.Code);
                    string localized = Texts.T("feedback.channelRule");
                    Assert.False(string.IsNullOrWhiteSpace(localized));
                    Assert.NotEqual("feedback.channelRule", localized);
                }
                Assert.Empty(Texts.ValidateBuiltInCatalogs());
                Texts.SetLanguage("en");

                // Exercise the remaining notification settings through the real shell.
                const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
                ToastHost toasts = window.FindControl<ToastHost>("WorkspaceToasts")!;
                WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
                SessionFeedbackStore store = (SessionFeedbackStore)typeof(MainWindow)
                    .GetField("_feedback", nonPublic)!.GetValue(window)!;
                MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", nonPublic)!;
                MethodInfo publishEssential = typeof(MainWindow).GetMethod("ShowEssentialActionNotification", nonPublic)!;

                List<TimeSpan> durations = new();
                toasts.ScheduleExpiry = (_, duration) =>
                {
                    durations.Add(duration);
                    return new ActionDisposable(() => { });
                };

                // 1. ShowInformationNotifications = false suppresses info/success toasts, while warnings & errors still reach banner & diagnostics.
                session.Config.ShowInformationNotifications = false;
                session.Config.ApplicationToastLevel = ToastLevel.All;
                publish.Invoke(window, ["Info", "Suppressed info", NotificationType.Information, null, "fixture.info"]);
                publish.Invoke(window, ["Done", "Suppressed success", NotificationType.Success, null, "fixture.success"]);
                Settle(window);
                Assert.False(toasts.HasNotices);

                publish.Invoke(window, ["Warning", "Banner warning", NotificationType.Warning, "w1", "fixture.warn"]);
                publish.Invoke(window, ["Error", "Banner error", NotificationType.Error, "e1", "fixture.err"]);
                Settle(window);
                Assert.True(banner.IsVisible);
                Assert.Equal(2, window.ActiveShellBannerCount);
                Assert.Equal(2, store.Entries.Count);
                Assert.False(toasts.HasNotices);

                // 2. ApplicationToastLevel filters routine info vs success popups when ShowInformationNotifications is enabled.
                session.Config.ShowInformationNotifications = true;
                session.Config.ApplicationToastLevel = ToastLevel.Important;
                publish.Invoke(window, ["Info", "Routine info", NotificationType.Information, null, "fixture.info"]);
                publish.Invoke(window, ["Done", "Routine success", NotificationType.Success, null, "fixture.success"]);
                Settle(window);
                Assert.False(toasts.HasNotices);

                session.Config.ApplicationToastLevel = ToastLevel.IncludeSuccesses;
                publish.Invoke(window, ["Info", "Still filtered info", NotificationType.Information, null, "fixture.info"]);
                Settle(window);
                Assert.False(toasts.HasNotices);
                publish.Invoke(window, ["Done", "Allowed success", NotificationType.Success, null, "fixture.success"]);
                Settle(window);
                Assert.Single(toasts.GetVisualDescendants().OfType<NotificationCard>());
                window.CloseAllNotifications();
                Settle(window);

                // 3. Remaining duration limits (ToastMinimumSeconds, ToastMaximumSeconds, ToastActionSeconds) govern real shell toasts.
                session.Config.ApplicationToastLevel = ToastLevel.All;
                session.Config.ToastMinimumSeconds = 7;
                session.Config.ToastMaximumSeconds = 11;
                session.Config.ToastActionSeconds = 19;
                durations.Clear();

                publish.Invoke(window, ["Info", "Short", NotificationType.Information, null, "fixture.short"]);
                publish.Invoke(window, ["Info", new string('x', 400), NotificationType.Information, null, "fixture.long"]);
                publishEssential.Invoke(window, ["Removed", "Undo watch removal", NotificationType.Information,
                    new[] { new FeedbackToastAction(() => "Undo", () => Task.CompletedTask) }, null, "watch.remove"]);
                Settle(window);
                Assert.Equal([TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(19)], durations);
            }
            finally { Texts.SetLanguage(originalLanguage); }
        });

    [Fact]
    public void LanguageSwitchRefreshesOpenUpdateToastTextActionsAndAutomationNames() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalLanguage = Texts.Language;
            using TempDirectory temp = new();
            new Config
            {
                DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
                AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en",
                ShowInformationNotifications = true, ApplicationToastLevel = ToastLevel.All
            }.SaveConfig(temp.Path);
            await using DesktopSessionHost session = new(temp.Path, []);
            await using MainWindow window = new(session)
            {
                Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
            };
            try
            {
                Texts.SetLanguage("en");
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.CloseAllNotifications();

                ToastHost toasts = window.FindControl<ToastHost>("WorkspaceToasts")!;
                MethodInfo showUpdate = typeof(MainWindow).GetMethod("ShowUpdateAvailableToast", BindingFlags.Instance | BindingFlags.NonPublic)!;
                UpdateInfo update = new(SemanticVersion.Parse("99.1.0"),
                    new Uri("https://example.invalid/releases/99.1.0"),
                    new Uri("https://example.invalid/downloads/99.1.0"));

                showUpdate.Invoke(window, [update]);
                Settle(window);

                FeedbackToastContent toast = Assert.Single(toasts.GetVisualDescendants().OfType<FeedbackToastContent>());
                string enTitle = Texts.T("updates.toastTitle", update.Version);
                string enMessage = Texts.T("updates.toastMessage");
                Assert.Equal(enTitle, toast.Title);
                Assert.Equal(enMessage, toast.Message);
                Assert.Equal(FeedbackToastContent.AccessibleName(enTitle, enMessage), AutomationProperties.GetName(toast));
                Assert.Equal(Texts.T("updates.toastNotes"), toast.ActionButtons[0].Content);
                Assert.Equal(Texts.T("updates.toastLater"), toast.ActionButtons[1].Content);
                MenuFlyout moreMenu = Assert.IsType<MenuFlyout>(toast.MoreActionsButton!.Flyout);
                MenuItem skipItem = Assert.IsType<MenuItem>(Assert.Single(moreMenu.Items));
                Assert.Equal(Texts.T("updates.skip"), skipItem.Header);

                Texts.SetLanguage("de");
                Settle(window);

                Assert.Same(toast, Assert.Single(toasts.GetVisualDescendants().OfType<FeedbackToastContent>()));
                string deTitle = Texts.T("updates.toastTitle", update.Version);
                string deMessage = Texts.T("updates.toastMessage");
                Assert.NotEqual(enTitle, deTitle);
                Assert.NotEqual(enMessage, deMessage);
                Assert.Equal(deTitle, toast.Title);
                Assert.Equal(deMessage, toast.Message);
                Assert.Equal(FeedbackToastContent.AccessibleName(deTitle, deMessage), AutomationProperties.GetName(toast));
                Assert.Equal(Texts.T("updates.toastNotes"), toast.ActionButtons[0].Content);
                Assert.Equal(Texts.T("updates.toastNotes"), AutomationProperties.GetName(toast.ActionButtons[0]));
                Assert.Equal(Texts.T("updates.toastLater"), toast.ActionButtons[1].Content);
                Assert.Equal(Texts.T("updates.toastLater"), AutomationProperties.GetName(toast.ActionButtons[1]));
                Assert.Equal(Texts.T("updates.skip"), skipItem.Header);
                Assert.Equal(Texts.T("updates.skip"), AutomationProperties.GetName(skipItem));
                Assert.Equal(Texts.T("feedback.dismiss"), AutomationProperties.GetName(toast.DismissButton));
            }
            finally { Texts.SetLanguage(originalLanguage); }
        });

    [Fact]
    public void PublishingBeforeAndAfterWindowOpenDrainsStartupQueueAndShowsEachOccurrenceOnce() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalLanguage = Texts.Language;
            using TempDirectory temp = new();
            new Config
            {
                DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
                WhatsNewSeenVersion = Config.CurrentInstalledVersion(),
                AutomaticUpdateChecks = false, WorkspaceMode = "Advanced", Language = "en",
                ShowInformationNotifications = true, ApplicationToastLevel = ToastLevel.All
            }.SaveConfig(temp.Path);
            await using DesktopSessionHost session = new(temp.Path, []);
            await using MainWindow window = new(session)
            {
                Width = 1280, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
            };
            try
            {
                Texts.SetLanguage("en");
                const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
                ToastHost toasts = window.FindControl<ToastHost>("WorkspaceToasts")!;
                toasts.ScheduleExpiry = (_, _) => new ActionDisposable(() => { });
                WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
                TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
                MethodInfo publish = typeof(MainWindow).GetMethod("ShowNotification", nonPublic)!;
                object queue = typeof(MainWindow).GetField("_startupNotifications", nonPublic)!.GetValue(window)!;
                PropertyInfo queueCount = queue.GetType().GetProperty("Count")!;

                // Publish through the regular entry point BEFORE window.Show().
                publish.Invoke(window, ["Info", "Pre-open info", NotificationType.Information, null, "fixture.preInfo"]);
                publish.Invoke(window, ["Warning", "Pre-open warning", NotificationType.Warning, "ctx-w", "fixture.preWarn"]);
                publish.Invoke(window, ["Warning", "Pre-open warning", NotificationType.Warning, "ctx-w", "fixture.preWarn"]);
                Assert.Equal(1, (int)queueCount.GetValue(queue)!); // Only the info toast waits in the startup queue.
                Assert.False(toasts.HasNotices);
                Assert.Equal(1, window.ActiveShellBannerCount);

                // Open the window: the startup queue drains and renders the queued info once, while the repeated warning stays banner-only.
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Settle(window);

                Assert.Equal(0, (int)queueCount.GetValue(queue)!);
                FeedbackToastContent preOpenToast = Assert.Single(toasts.GetVisualDescendants().OfType<FeedbackToastContent>());
                Assert.Equal("Pre-open info", preOpenToast.Message);
                Assert.True(banner.IsVisible);
                Assert.Equal(1, window.ActiveShellBannerCount);
                Assert.Equal("Pre-open warning ×2", bannerText.Text);

                // After open: repeating the warning increments the single banner entry; a new info renders directly as a toast.
                publish.Invoke(window, ["Warning", "Pre-open warning", NotificationType.Warning, "ctx-w", "fixture.preWarn"]);
                publish.Invoke(window, ["Info", "Post-open info", NotificationType.Information, null, "fixture.postInfo"]);
                Settle(window);

                Assert.Equal(0, (int)queueCount.GetValue(queue)!);
                Assert.Equal(1, window.ActiveShellBannerCount);
                Assert.Equal("Pre-open warning ×3", bannerText.Text);
                string[] visibleToastMessages = toasts.GetVisualDescendants().OfType<FeedbackToastContent>()
                    .Select(content => content.Message).ToArray();
                Assert.Equal(2, visibleToastMessages.Length);
                Assert.Contains("Pre-open info", visibleToastMessages);
                Assert.Contains("Post-open info", visibleToastMessages);
                Assert.DoesNotContain("Pre-open warning", visibleToastMessages);
            }
            finally { Texts.SetLanguage(originalLanguage); }
        });

    private sealed class ActionDisposable(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
