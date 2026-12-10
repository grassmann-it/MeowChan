using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FirstRunSetupUxPackage4Tests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public FirstRunSetupUxPackage4Tests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Fact]
    public void DestinationHintNamesTheSetupActionsInEveryBundledLanguage() => BooruComponentDispatcher.Run(() =>
    {
        const string key = "setup.destinationPolicy";
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        FirstRunSetupWindow window = new();
        try
        {
            window.Show();
            TextBlock hint = window.FindControl<TextBlock>("SetupProbePolicy")!;
            TextBox folder = window.FindControl<TextBox>("SetupFolderInput")!;
            Button accept = window.FindControl<Button>("SetupAcceptButton")!;
            Button later = window.FindControl<Button>("SetupLaterButton")!;
            foreach (string language in Texts.BundledPackCodes().Prepend("de").Prepend("en"))
            {
                if (language is not ("en" or "de"))
                {
                    using Stream pack = Texts.OpenBundledPack(language);
                    using JsonDocument document = JsonDocument.Parse(pack);
                    Assert.True(document.RootElement.GetProperty("strings").TryGetProperty(key, out _), $"{language} lacks {key}.");
                }

                Texts.SetLanguage(language);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(language, Texts.Language);
                Assert.Contains(Assert.IsType<string>(AutomationProperties.GetName(accept)), hint.Text!);
                Assert.Contains(Assert.IsType<string>(AutomationProperties.GetName(later)), hint.Text!);
                Assert.Equal(hint.Text, AutomationProperties.GetHelpText(folder));
            }
        }
        finally { if (window.IsVisible) window.Close(); }
    });

    [Fact]
    public void EscapeCancelsRunningCheckWithoutClosingAndClosesWhenIdle() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DownloadDestinationValidator validator = new(1, (path, _) =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            return new(DownloadDestinationStatus.Ready, path);
        });
        int commits = 0;
        Window owner = new();
        owner.Show();
        FirstRunSetupWindow window = new(
            new Config { DownloadPath = directory.Path },
            _ =>
            {
                commits++;
                return Task.FromResult(new FirstRunSetupCommitResult(true));
            },
            validator);
        Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
        try
        {
            window.PlatformImpl?.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Button check = window.FindControl<Button>("SetupCheckButton")!;
            Button cancelCheck = window.FindControl<Button>("SetupCancelCheckButton")!;
            TextBlock pathError = window.FindControl<TextBlock>("SetupPathError")!;

            Assert.True(check.Focus());
            Click(check);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await BooruTestSupport.WaitAsync(() => window.IsWorking && cancelCheck.IsVisible, "destination check running");

            // First Escape cancels only the running destination check (MD1); the dialog stays open.
            PressKey(window, Key.Escape, PhysicalKey.Escape);
            await BooruTestSupport.WaitAsync(() => !window.IsWorking, "destination check cancelled by Escape");
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.IsVisible);
            Assert.False(showing.IsCompleted);
            Assert.Equal(0, commits);
            Assert.False(cancelCheck.IsVisible);
            Assert.True(check.IsVisible);
            Assert.True(pathError.IsVisible);
            Assert.Equal(Texts.T("destination.Cancelled"), pathError.Text);

            // Second Escape while idle closes the dialog as Deferred.
            PressEscape(window);
            FirstRunSetupRunResult result = await showing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(window.IsVisible);
            Assert.Equal(FirstRunSetupOutcome.Deferred, result.Outcome);
            Assert.Equal(0, commits);
        }
        finally
        {
            release.Set();
            if (window.IsVisible) window.Close();
            owner.Close();
            await showing.WaitAsync(TimeSpan.FromSeconds(5));
        }
    });

    [Fact]
    public void EscapeCancelsCheckDuringAcceptWithoutCommitting() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DownloadDestinationValidator validator = new(1, (path, _) =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            return new(DownloadDestinationStatus.Ready, path);
        });
        int commits = 0;
        Window owner = new();
        owner.Show();
        FirstRunSetupWindow window = new(
            new Config { DownloadPath = directory.Path },
            _ =>
            {
                commits++;
                return Task.FromResult(new FirstRunSetupCommitResult(true));
            },
            validator);
        Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
        try
        {
            window.PlatformImpl?.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Button accept = window.FindControl<Button>("SetupAcceptButton")!;
            TextBlock pathError = window.FindControl<TextBlock>("SetupPathError")!;

            Click(accept);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await BooruTestSupport.WaitAsync(() => window.IsWorking && !window.IsCommitting, "accept destination check running");

            PressEscape(window);
            await BooruTestSupport.WaitAsync(() => !window.IsWorking, "accept destination check cancelled by Escape");
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.IsVisible);
            Assert.False(showing.IsCompleted);
            Assert.Equal(0, commits);
            Assert.True(pathError.IsVisible);
            Assert.Equal(Texts.T("destination.Cancelled"), pathError.Text);

            PressEscape(window);
            FirstRunSetupRunResult result = await showing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(window.IsVisible);
            Assert.Equal(FirstRunSetupOutcome.Deferred, result.Outcome);
            Assert.Equal(0, commits);
        }
        finally
        {
            release.Set();
            if (window.IsVisible) window.Close();
            owner.Close();
            await showing.WaitAsync(TimeSpan.FromSeconds(5));
        }
    });

    [Fact]
    public void ActivationWarningFocusesCloseButtonSoKeyboardConfirmsDialog() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        DownloadDestinationValidator validator = new(1, (path, _) => new(DownloadDestinationStatus.Ready, path));
        int commits = 0;
        Window owner = new();
        owner.Show();
        FirstRunSetupWindow window = new(
            new Config { DownloadPath = directory.Path },
            _ =>
            {
                commits++;
                return Task.FromResult(new FirstRunSetupCommitResult(true, "source activation warning"));
            },
            validator);
        Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
        try
        {
            window.PlatformImpl?.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Button accept = window.FindControl<Button>("SetupAcceptButton")!;
            Button later = window.FindControl<Button>("SetupLaterButton")!;
            StackPanel fields = window.FindControl<StackPanel>("SetupFields")!;
            TextBlock status = window.FindControl<TextBlock>("SetupStatus")!;

            Click(accept);
            await BooruTestSupport.WaitAsync(() => !window.IsWorking && !accept.IsVisible, "activation warning completion");
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.IsVisible);
            Assert.False(showing.IsCompleted);
            Assert.False(fields.IsVisible);
            Assert.True(later.IsVisible);
            Assert.True(later.IsEnabled);
            Assert.Equal(Texts.T("setup.close"), later.Content);
            Assert.Equal(Texts.T("setup.savedWithWarning", "source activation warning"), status.Text);
            Assert.True(later.IsFocused);

            PressKey(window, Key.Enter, PhysicalKey.Enter);
            FirstRunSetupRunResult result = await showing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(window.IsVisible);
            Assert.Equal(FirstRunSetupOutcome.Completed, result.Outcome);
            Assert.Equal("source activation warning", result.Message);
            Assert.Equal(1, commits);
        }
        finally
        {
            if (window.IsVisible) window.Close();
            owner.Close();
            await showing.WaitAsync(TimeSpan.FromSeconds(5));
        }
    });

    [Fact]
    public void SourcesAllButtonTracksCheckboxesAndSingleSourceGroupUsesOneColumn() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();

        BundledSourceInfo[] bothGroups =
        [
            new("meowchan.official.4chan", "4chan", "4chan", BundledSourceKind.Chan, true, false),
            new("meowchan.official.8kun", "8kun", "8kun", BundledSourceKind.Chan, true, false),
            new("meowchan.official.danbooru", "danbooru", "Danbooru", BundledSourceKind.Booru, true, false),
            new("meowchan.official.moebooru", "konachan", "Konachan", BundledSourceKind.Booru, true, true)
        ];
        FirstRunSetupWindow bothWindow = new(
            new Config { DownloadPath = directory.Path },
            _ => Task.FromResult(new FirstRunSetupCommitResult(true)),
            bundledSources: bothGroups);
        try
        {
            bothWindow.Show();
            bothWindow.UpdateLayout();

            UniformGrid groups = bothWindow.FindControl<UniformGrid>("SetupSourcesGroups")!;
            Button enableAll = bothWindow.FindControl<Button>("SetupSourcesAllButton")!;
            Button skip = bothWindow.FindControl<Button>("SetupSourcesSkipButton")!;
            CheckBox[] toggles = bothWindow.FindControl<Border>("SetupSourcesSection")!
                .GetVisualDescendants().OfType<CheckBox>().ToArray();

            Assert.True(bothWindow.FindControl<StackPanel>("SetupChanSourcesGroup")!.IsVisible);
            Assert.True(bothWindow.FindControl<StackPanel>("SetupBooruSourcesGroup")!.IsVisible);
            Assert.Equal(2, groups.Columns);
            Assert.Equal(4, toggles.Length);
            Assert.False(enableAll.IsEnabled);

            CheckBox konachan = Assert.Single(toggles, box => AutomationProperties.GetAutomationId(box) == "SetupSourceToggle:konachan");
            CheckBox fourChan = Assert.Single(toggles, box => AutomationProperties.GetAutomationId(box) == "SetupSourceToggle:4chan");

            konachan.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.True(enableAll.IsEnabled);

            konachan.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(enableAll.IsEnabled);

            konachan.IsChecked = false;
            fourChan.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.True(enableAll.IsEnabled);

            Click(enableAll);
            Assert.All(toggles, box => Assert.True(box.IsChecked == true));
            Assert.False(enableAll.IsEnabled);

            konachan.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.True(enableAll.IsEnabled);
            Click(skip);
            Click(skip);
            Assert.All(toggles, box => Assert.True(box.IsChecked == true));
            Assert.False(enableAll.IsEnabled);
        }
        finally { if (bothWindow.IsVisible) bothWindow.Close(); }

        BundledSourceInfo[] chanOnly =
        [
            new("meowchan.official.4chan", "4chan", "4chan", BundledSourceKind.Chan, true, false),
            new("meowchan.official.8kun", "8kun", "8kun", BundledSourceKind.Chan, false, false)
        ];
        FirstRunSetupWindow chanWindow = new(
            new Config { DownloadPath = directory.Path },
            _ => Task.FromResult(new FirstRunSetupCommitResult(true)),
            bundledSources: chanOnly,
            openContentSettings: _ => Task.CompletedTask);
        try
        {
            chanWindow.Show();
            chanWindow.UpdateLayout();

            Button enableAll = chanWindow.FindControl<Button>("SetupSourcesAllButton")!;
            Assert.True(chanWindow.FindControl<StackPanel>("SetupChanSourcesGroup")!.IsVisible);
            Assert.False(chanWindow.FindControl<StackPanel>("SetupBooruSourcesGroup")!.IsVisible);
            Assert.False(chanWindow.FindControl<TextBlock>("SetupSourcesContentWarning")!.IsEffectivelyVisible);
            Assert.False(chanWindow.FindControl<Button>("SetupSourcesSettingsLink")!.IsEffectivelyVisible);
            Assert.Equal(1, chanWindow.FindControl<UniformGrid>("SetupSourcesGroups")!.Columns);
            Assert.True(enableAll.IsEnabled);

            Click(enableAll);
            Assert.False(enableAll.IsEnabled);
        }
        finally { if (chanWindow.IsVisible) chanWindow.Close(); }

        BundledSourceInfo[] booruOnly =
        [
            new("meowchan.official.danbooru", "danbooru", "Danbooru", BundledSourceKind.Booru, true, false),
            new("meowchan.official.moebooru", "konachan", "Konachan", BundledSourceKind.Booru, true, true)
        ];
        FirstRunSetupWindow booruWindow = new(
            new Config { DownloadPath = directory.Path },
            _ => Task.FromResult(new FirstRunSetupCommitResult(true)),
            bundledSources: booruOnly);
        try
        {
            booruWindow.Show();
            booruWindow.UpdateLayout();

            Assert.False(booruWindow.FindControl<StackPanel>("SetupChanSourcesGroup")!.IsVisible);
            Assert.True(booruWindow.FindControl<StackPanel>("SetupBooruSourcesGroup")!.IsVisible);
            Assert.Equal(1, booruWindow.FindControl<UniformGrid>("SetupSourcesGroups")!.Columns);
            Assert.False(booruWindow.FindControl<Button>("SetupSourcesAllButton")!.IsEnabled);
        }
        finally { if (booruWindow.IsVisible) booruWindow.Close(); }
    });

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void PressEscape(Window window)
    {
        KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        window.RaiseEvent(escape);
        Dispatcher.UIThread.RunJobs();
        Assert.True(escape.Handled);
    }

    private static void PressKey(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        Dispatcher.UIThread.RunJobs();
        if (window.IsVisible) window.UpdateLayout();
    }
}
