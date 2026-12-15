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

    [Theory]
    [InlineData(false, "en", "Migrating to MeowChan 1.2.0…", "Migrating your profile to MeowChan 1.2.0. Downloaded media stays in place…")]
    [InlineData(false, "de", "Migration auf MeowChan 1.2.0…", "Profil wird auf MeowChan 1.2.0 migriert. Heruntergeladene Medien bleiben unverändert…")]
    [InlineData(true, "en", "Creating a profile backup…", "Creating the scheduled profile backup. Downloaded media stays in place…")]
    [InlineData(true, "de", "Profilsicherung wird erstellt…", "Die vorgemerkte Profilsicherung wird erstellt. Heruntergeladene Medien bleiben unverändert…")]
    public void StartupCopyShowsLocalizedTitleAndStatusForItsWork(bool alreadyMigrated, string language, string title, string status) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory root = new();
            string source = Path.Combine(root.Path, "legacy");
            string copySource = source;
            const string journalName = "unfinished.journal";
            Directory.CreateDirectory(source);
            new Config
            {
                DownloadPath = Path.Combine(source, "downloads"),
                Language = language,
                AutomaticUpdateChecks = false
            }.SaveConfig(source);
            File.WriteAllText(Path.Combine(source, journalName), "pending");
            if (alreadyMigrated)
            {
                using ProfileLease working = ProfileUpgrade.Open(source, root.Path);
                copySource = working.ProfileDirectory;
                ProfileUpgrade.Complete(working, []);
                using ProfileAdmissionToken admission = working.Admission.EnterStartupWriter();
                ProfileSnapshotRequest.Schedule(working, admission);
            }

            string journal = Path.Combine(copySource, journalName);
            string previousLanguage = Texts.Language;
            ProfileCopyWindow progress = new("MeowChan");
            progress.Show();
            try
            {
                (string? Title, string? Status, bool Visible)? dialog = null;
                await using DesktopSessionHost host = await App.OpenSessionAtStartupAsync(progress, () => source, (path, bytes) =>
                {
                    if (dialog.HasValue || bytes == 0 || !ProfileSnapshot.PathComparer.Equals(path, journal)) return;
                    dialog = Dispatcher.UIThread.InvokeAsync(() => (progress.Title,
                        SidePanelDesignTests.ById<TextBlock>(progress, "ProfileCopyStatus").Text, progress.IsVisible))
                        .GetTask().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                });

                Assert.Equal<(string?, string?, bool)?>((title, status, true), dialog);
                Assert.Equal(!alreadyMigrated, host.OfferProfileReturnAtStartup);
                string workingProfile = ProfileUpgrade.WorkingDirectoryFor(source);
                Assert.NotEqual(source, workingProfile);
                Assert.Equal(workingProfile, host.ProfileDirectory);
                ProfileSnapshotStatus backups = ProfileSnapshotRequest.ReadStatus(workingProfile);
                Assert.False(backups.Pending);
                Assert.Single(backups.Entries, entry => entry.BeforeUpgrade);
                if (alreadyMigrated)
                {
                    Assert.Equal(copySource, workingProfile);
                    ProfileSnapshotEntry backup = Assert.Single(backups.Entries, entry => !entry.BeforeUpgrade);
                    ProfileSnapshot.Read(backup.Path).VerifyData(backup.Path);
                }
                else Assert.Single(backups.Entries);
            }
            finally
            {
                progress.Close();
                Texts.SetLanguage(previousLanguage);
            }
        });

    [Fact]
    public void PendingBackupKeepsLeaseConflictAheadOfManifestFailure() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease held = ProfileLease.Acquire(profile.Path);
        ProfileUpgrade.Complete(held, []);
        using (ProfileAdmissionToken admission = held.Admission.EnterStartupWriter())
            ProfileSnapshotRequest.Schedule(held, admission);
        File.WriteAllText(Path.Combine(profile.Path, ProfileManifest.FileName), "{");

        string previousLanguage = Texts.Language;
        ProfileCopyWindow progress = new("MeowChan");
        progress.Show();
        try
        {
            IOException conflict = await Assert.ThrowsAsync<IOException>(async () =>
            {
                await using DesktopSessionHost host = await App.OpenSessionAtStartupAsync(progress, () => profile.Path);
            });
            Assert.True(ProfileLease.IsLockConflict(conflict));
            Assert.True(ProfileSnapshotRequest.HasPending(profile.Path));
        }
        finally
        {
            progress.Close();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void ShellRestoreWaitsForStartupDialogHandoff() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { FirstRunSetupPending = false, AutomaticUpdateChecks = false }.SaveConfig(profile.Path);
        DesktopStartup startup = new();
        ProfileCopyWindow progress = new("MeowChan");
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"), startup: startup);
        await using MainWindow window = new(session);
        progress.Show();
        try
        {
            progress.BeginShellHandoff();
            Assert.Equal(Texts.T("profile.startup.building"), SidePanelDesignTests.ById<TextBlock>(progress, "ProfileCopyStatus").Text);
            Assert.True(Assert.Single(progress.GetVisualDescendants().OfType<ProgressBar>()).IsIndeterminate);
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            Assert.True(window.IsVisible);
            Assert.False(window.StartupTimingRestoreTask.IsCompleted);
            Assert.False(session.CatalogReadable);
        }
        finally
        {
            progress.FinishStartup();
            startup.ReleaseHandoff(window.IsVisible);
        }
        await window.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(progress.IsVisible);
        Assert.True(session.CatalogReadable);
        Assert.Equal(DesktopSessionState.Ready, session.State);
    });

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
