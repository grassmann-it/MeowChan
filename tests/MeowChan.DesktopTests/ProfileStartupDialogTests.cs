using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ProfileStartupDialogTests
{
    [Fact]
    public void StartupReportsAConflictingLeaseWithTheProfileInUseMessage()
    {
        using TempDirectory profile = new();
        using ProfileLease held = ProfileLease.Acquire(profile.Path);
        IOException conflict = Assert.Throws<IOException>(() =>
        {
            using ProfileLease second = ProfileLease.Acquire(profile.Path);
        });
        Assert.Equal(Texts.T("profile.status.inUse"), App.StartupFailureMessage(conflict));
        Assert.Equal(Texts.T("profile.status.unexpected"), App.StartupFailureMessage(conflict.InnerException!));
    }

    [Fact]
    public void QuittingFromAHiddenTemporarySessionRestoresTheOwnerBeforeAsking() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { FirstRunSetupPending = false, AutomaticUpdateChecks = false }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = NewSession(profile.Path);
        await using MainWindow window = new(session) { TemporaryFolderSession = true, Classes = { MotionPolicy.OffClass } };
        window.Show();
        await window.StartupTimingRestoreTask;
        window.Hide();
        Assert.False(window.IsVisible);

        try
        {
            window.FindControl<MenuItem>("ExitMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(candidate =>
                AutomationProperties.GetAutomationId(candidate) == "TemporaryFolderDiscard"), "the temporary folder discard prompt");
            Window prompt = Assert.Single(window.OwnedWindows, candidate =>
                AutomationProperties.GetAutomationId(candidate) == "TemporaryFolderDiscard");
            Assert.True(window.IsVisible);
            Assert.True(prompt.IsVisible);
            Assert.Equal(Texts.T("profile.folderSession.discardTitle"), prompt.Title);
            Button cancel = Assert.Single(prompt.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, Texts.T("profile.new.cancel")));
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => !prompt.IsVisible && window.IsEnabled, "temporary folder quit to be dismissed");
            Assert.True(window.IsVisible);
        }
        finally { window.TemporaryFolderSession = false; }
    });

    [Fact]
    public void FirstRunSetupFollowsTheStartupProfileDecision() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"),
            FirstRunSetupPending = true,
            AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = NewSession(profile.Path);
        await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
        Window decision = DialogPrompt.BuildNotice("Profile", "Startup profile decision", "Continue");
        window.Opened += (_, _) => window.StartupProfileDecision = decision.ShowDialog(window);
        window.Show();
        try
        {
            await window.StartupTimingRestoreTask;
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            Assert.Same(decision, Assert.Single(window.OwnedWindows.Where(candidate => candidate.IsVisible)));
            decision.Close();
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.OfType<FirstRunSetupWindow>().Any(candidate => candidate.IsVisible),
                "first-run setup after the profile decision");
            Assert.Single(window.OwnedWindows.Where(candidate => candidate.IsVisible)).Close();
        }
        finally { if (decision.IsVisible) decision.Close(); }
    });

    private static DesktopSessionHost NewSession(string profile) => new(profile, [],
        updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
}
