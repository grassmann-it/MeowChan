using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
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
        var publish = typeof(MainWindow).GetMethod("ShowNotification", BindingFlags.Instance | BindingFlags.NonPublic)!;
        publish.Invoke(window, ["Appearance", "Review this warning before continuing.", NotificationType.Warning, null, "fixture.toast"]);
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

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
