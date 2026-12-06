using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class StartupFolderWindowTests
{
    [Fact]
    public void UnavailableSourceCanBeRecheckedManuallyAndKeepsSelectedProfile() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "usb-media");
        string profileA = Directory.CreateDirectory(Path.Combine(root.Path, "profile-a")).FullName;
        string profileB = Directory.CreateDirectory(Path.Combine(root.Path, "profile-b")).FullName;
        int checks = 0;
        using StartupFolderSession session = new(source);
        StartupFolderWindow window = new(
            session,
            (_, _) => Task.CompletedTask,
            checkSource: protectedFolders =>
            {
                Interlocked.Increment(ref checks);
                return session.SourceProblem(protectedFolders);
            },
            readProfiles: () => (Array.Empty<string>(), new[] { profileA, profileB }))
        {
            Classes = { MotionPolicy.OffClass }
        };

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ComboBox profiles = Find<ComboBox>(window, "StartupFolderProfiles");
            Button recheck = Find<Button>(window, "StartupFolderRecheck");
            Button temporary = Find<Button>(window, "StartupFolderTemporary");
            Button adopt = Find<Button>(window, "StartupFolderAdopt");
            TextBlock error = Find<TextBlock>(window, "StartupFolderError");
            Border errorStrip = Find<Border>(window, DialogFrame.ErrorStripName);

            await BooruTestSupport.WaitAsync(
                () => Volatile.Read(ref checks) == 1 && recheck.IsVisible && recheck.IsEnabled && profiles.IsEnabled,
                "initial unavailable source check");

            Assert.Equal(1, Volatile.Read(ref checks));
            Assert.False(temporary.IsEnabled);
            Assert.True(recheck.IsVisible);
            Assert.True(recheck.IsEnabled);
            Assert.Equal(Texts.T("profile.folderSession.recheck"), recheck.Content);
            Assert.Equal(Texts.T("profile.folderSession.recheck"), AutomationProperties.GetName(recheck));
            Assert.Equal(Texts.T("profile.error.mediaUnavailable"), error.Text);
            Assert.True(errorStrip.IsVisible);

            profiles.SelectedItem = profileB;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(profileB, profiles.SelectedItem);
            Assert.True(adopt.IsEnabled);
            Assert.False(temporary.IsEnabled);

            Directory.CreateDirectory(source);
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Volatile.Read(ref checks));

            Click(recheck);
            await BooruTestSupport.WaitAsync(
                () => Volatile.Read(ref checks) == 2 && !recheck.IsVisible && temporary.IsEnabled && profiles.IsEnabled,
                "manual recheck to unlock temporary opening");

            Assert.Equal(2, Volatile.Read(ref checks));
            Assert.Equal(string.Empty, error.Text);
            Assert.False(errorStrip.IsVisible);
            Assert.False(recheck.IsVisible);
            Assert.False(recheck.IsEnabled);
            Assert.True(temporary.IsEnabled);
            Assert.Equal(profileB, profiles.SelectedItem);
            Assert.True(adopt.IsEnabled);
        }
        finally
        {
            if (window.IsVisible) window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Theory]
    [InlineData(false, "profile.error.mediaUnavailable")]
    [InlineData(true, "profile.error.mediaUnsafe")]
    public void ProtectedOrStillMissingSourceRemainsLockedAfterRecheck(bool protectedOverlap, string expectedErrorKey) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory root = new();
            string protectedFolder = Directory.CreateDirectory(Path.Combine(root.Path, "profiles")).FullName;
            string source = protectedOverlap
                ? Directory.CreateDirectory(Path.Combine(protectedFolder, "nested")).FullName
                : Path.Combine(root.Path, "still-missing");
            int checks = 0;
            using StartupFolderSession session = new(source);
            StartupFolderWindow window = new(
                session,
                (_, _) => Task.CompletedTask,
                checkSource: protectedFolders =>
                {
                    Interlocked.Increment(ref checks);
                    return session.SourceProblem(protectedFolders);
                },
                readProfiles: () => (new[] { protectedFolder }, new[] { protectedFolder }))
            {
                Classes = { MotionPolicy.OffClass }
            };

            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                ComboBox profiles = Find<ComboBox>(window, "StartupFolderProfiles");
                Button recheck = Find<Button>(window, "StartupFolderRecheck");
                Button temporary = Find<Button>(window, "StartupFolderTemporary");
                TextBlock error = Find<TextBlock>(window, "StartupFolderError");
                Border errorStrip = Find<Border>(window, DialogFrame.ErrorStripName);

                await BooruTestSupport.WaitAsync(
                    () => Volatile.Read(ref checks) == 1 && recheck.IsVisible && recheck.IsEnabled && profiles.IsEnabled,
                    "initial blocked source check");

                Assert.False(temporary.IsEnabled);
                Assert.Equal(Texts.T(expectedErrorKey), error.Text);
                Assert.True(errorStrip.IsVisible);

                profiles.SelectedItem = protectedFolder;
                Dispatcher.UIThread.RunJobs();

                Click(recheck);
                await BooruTestSupport.WaitAsync(
                    () => Volatile.Read(ref checks) == 2 && recheck.IsEnabled && profiles.IsEnabled,
                    "recheck of blocked source");

                Assert.Equal(2, Volatile.Read(ref checks));
                Assert.False(temporary.IsEnabled);
                Assert.True(recheck.IsVisible);
                Assert.True(recheck.IsEnabled);
                Assert.Equal(Texts.T(expectedErrorKey), error.Text);
                Assert.True(errorStrip.IsVisible);
                Assert.Equal(protectedFolder, profiles.SelectedItem);
            }
            finally
            {
                if (window.IsVisible) window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void RepeatedRecheckClicksWhileCheckingTriggerOnlyOneCheck() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "delayed-usb");
        int checks = 0;
        TaskCompletionSource recheckStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource recheckFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseRecheck = new();
        using StartupFolderSession session = new(source);
        StartupFolderWindow window = new(
            session,
            (_, _) => Task.CompletedTask,
            checkSource: protectedFolders =>
            {
                int count = Interlocked.Increment(ref checks);
                if (count == 2)
                {
                    try
                    {
                        recheckStarted.TrySetResult();
                        if (!releaseRecheck.Wait(TimeSpan.FromSeconds(10)))
                            throw new TimeoutException("Timed out waiting to release recheck.");
                        return session.SourceProblem(protectedFolders);
                    }
                    finally { recheckFinished.TrySetResult(); }
                }
                return session.SourceProblem(protectedFolders);
            },
            readProfiles: () => (Array.Empty<string>(), Array.Empty<string>()))
        {
            Classes = { MotionPolicy.OffClass }
        };

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ComboBox profiles = Find<ComboBox>(window, "StartupFolderProfiles");
            Button recheck = Find<Button>(window, "StartupFolderRecheck");
            Button temporary = Find<Button>(window, "StartupFolderTemporary");
            Button cancel = Find<Button>(window, "StartupFolderCancel");
            TextBlock error = Find<TextBlock>(window, "StartupFolderError");

            await BooruTestSupport.WaitAsync(
                () => Volatile.Read(ref checks) == 1 && recheck.IsVisible && recheck.IsEnabled && profiles.IsEnabled,
                "initial unavailable check");

            Directory.CreateDirectory(source);
            Click(recheck);
            await recheckStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(recheck.IsEnabled);
            Assert.False(temporary.IsEnabled);
            Assert.True(cancel.IsEnabled);

            Click(recheck);
            Click(recheck);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, Volatile.Read(ref checks));

            releaseRecheck.Set();
            await BooruTestSupport.WaitAsync(
                () => !recheck.IsVisible && temporary.IsEnabled && profiles.IsEnabled,
                "delayed recheck completion");

            Assert.Equal(2, Volatile.Read(ref checks));
            Assert.Equal(string.Empty, error.Text);
            Assert.True(temporary.IsEnabled);
            Assert.False(recheck.IsVisible);
            Assert.False(recheck.IsEnabled);
        }
        finally
        {
            releaseRecheck.Set();
            if (recheckStarted.Task.IsCompleted)
                await recheckFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (window.IsVisible) window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void TemporaryStartUpdatesStateWhenSourceBecomesUnavailableLater() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory root = new();
        string source = Directory.CreateDirectory(Path.Combine(root.Path, "removable-media")).FullName;
        int checks = 0;
        bool opened = false;
        using StartupFolderSession session = new(source);
        StartupFolderWindow window = new(
            session,
            (_, _) =>
            {
                opened = true;
                return Task.CompletedTask;
            },
            checkSource: protectedFolders =>
            {
                Interlocked.Increment(ref checks);
                return session.SourceProblem(protectedFolders);
            },
            readProfiles: () => (Array.Empty<string>(), Array.Empty<string>()))
        {
            Classes = { MotionPolicy.OffClass }
        };

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ComboBox profiles = Find<ComboBox>(window, "StartupFolderProfiles");
            Button recheck = Find<Button>(window, "StartupFolderRecheck");
            Button temporary = Find<Button>(window, "StartupFolderTemporary");
            TextBlock error = Find<TextBlock>(window, "StartupFolderError");

            await BooruTestSupport.WaitAsync(
                () => Volatile.Read(ref checks) == 1 && temporary.IsEnabled && !recheck.IsVisible && profiles.IsEnabled,
                "initial available check");

            Directory.Delete(source);
            Click(temporary);
            await BooruTestSupport.WaitAsync(
                () => Volatile.Read(ref checks) == 2 && recheck.IsVisible && recheck.IsEnabled && profiles.IsEnabled,
                "temporary start failing after source removal");

            Assert.False(opened);
            Assert.True(window.IsVisible);
            Assert.False(temporary.IsEnabled);
            Assert.True(recheck.IsVisible);
            Assert.True(recheck.IsEnabled);
            Assert.Equal(Texts.T("profile.error.mediaUnavailable"), error.Text);

            Directory.CreateDirectory(source);
            Click(recheck);
            await BooruTestSupport.WaitAsync(
                () => Volatile.Read(ref checks) == 3 && !recheck.IsVisible && temporary.IsEnabled && profiles.IsEnabled,
                "recovery after manual recheck");

            Assert.Equal(string.Empty, error.Text);
            Assert.True(temporary.IsEnabled);
            Assert.False(recheck.IsVisible);
        }
        finally
        {
            if (window.IsVisible) window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void AdoptStartClearsStaleSourceProblemWhenSourceRecovered() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory root = new();
        string source = Path.Combine(root.Path, "reconnected-media");
        string notAProfile = Directory.CreateDirectory(Path.Combine(root.Path, "empty-folder")).FullName;
        int checks = 0;
        bool opened = false;
        using StartupFolderSession session = new(source);
        StartupFolderWindow window = new(
            session,
            (_, _) =>
            {
                opened = true;
                return Task.CompletedTask;
            },
            checkSource: protectedFolders =>
            {
                Interlocked.Increment(ref checks);
                return session.SourceProblem(protectedFolders);
            },
            readProfiles: () => (Array.Empty<string>(), new[] { notAProfile }))
        {
            Classes = { MotionPolicy.OffClass }
        };

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ComboBox profiles = Find<ComboBox>(window, "StartupFolderProfiles");
            Button recheck = Find<Button>(window, "StartupFolderRecheck");
            Button temporary = Find<Button>(window, "StartupFolderTemporary");
            Button adopt = Find<Button>(window, "StartupFolderAdopt");
            TextBlock error = Find<TextBlock>(window, "StartupFolderError");

            await BooruTestSupport.WaitAsync(
                () => Volatile.Read(ref checks) == 1 && recheck.IsVisible && recheck.IsEnabled && profiles.IsEnabled,
                "initial unavailable check");

            profiles.SelectedItem = notAProfile;
            Dispatcher.UIThread.RunJobs();
            Directory.CreateDirectory(source);

            Click(adopt);
            await BooruTestSupport.WaitAsync(
                () => Volatile.Read(ref checks) == 2 && !recheck.IsVisible && temporary.IsEnabled && profiles.IsEnabled,
                "adopt start updating source state");

            Assert.False(opened);
            Assert.Equal(Texts.T("profile.status.notProfile"), error.Text);
            Assert.False(recheck.IsVisible);
            Assert.True(temporary.IsEnabled);
            Assert.Equal(notAProfile, profiles.SelectedItem);
        }
        finally
        {
            if (window.IsVisible) window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void RecheckLabelIsTranslatedInEnglishGermanAndAllBundledLanguagePacks()
    {
        const string key = "profile.folderSession.recheck";
        string previousLanguage = Texts.Language;
        try
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            string english = Texts.T(key);
            Assert.Equal("Check again", english);

            Texts.SetLanguage("de");
            Assert.Equal("Erneut prüfen", Texts.T(key));

            IReadOnlyList<string> bundled = Texts.BundledPackCodes();
            Assert.Equal(10, bundled.Count);
            foreach (string code in bundled)
            {
                Texts.SetLanguage(code);
                string translated = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(translated), code);
                Assert.NotEqual(key, translated);
                Assert.NotEqual(english, translated);
                Assert.Equal(translated.Trim(), translated);
            }
            Assert.Empty(Texts.Warnings);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        Assert.Single(window.GetLogicalDescendants().OfType<T>(), control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
