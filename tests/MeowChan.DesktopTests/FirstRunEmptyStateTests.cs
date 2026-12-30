using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// A-FR acceptance coverage for the first-run dialog: the welcome band is the empty state of
// the path draft and never a second fill entry, empty/invalid drafts keep their field errors
// without committing, a cancelled picker or check keeps the draft and restores its focus,
// skipping the sources commits no source changes and keeps a recognizable way back,
// postponing closes without committing, an admitted write excludes a second commit, and
// completion is exactly one explicit accept.
[Collection("Localization")]
public sealed class FirstRunEmptyStateTests : IDisposable
{
    public FirstRunEmptyStateTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    [Fact]
    public void TheWelcomeBandShowsTheMascotAndNeverAddsASecondFillEntry() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" },
                _ => Task.FromResult(new FirstRunSetupCommitResult(false))) { Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();
                WorkspaceEmptyState state = window.FindControl<WorkspaceEmptyState>("SetupEmptyState")!;
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;

                await BooruTestSupport.WaitAsync(() => path.IsKeyboardFocusWithin, "the path input focused on open");
                Assert.True(state.IsVisible);
                Assert.True(state.IsCompact);
                Assert.NotNull(state.Mascot);
                Assert.Equal(Texts.T("emptyState.welcome.title"), state.Title);
                Assert.Equal(Texts.T("emptyState.welcome.description"), state.Sentence!.Text);
                // A-FR: the focused input is the one focusable entry to fill the empty path.
                Assert.Null(state.Action);
                Assert.Single(window.GetVisualDescendants().OfType<WorkspaceEmptyState>(), candidate => ReferenceEquals(candidate, state));

                path.Text = folder.Path;
                await BooruTestSupport.WaitAsync(() => !state.IsVisible, "the welcome band yields to a populated path");
                path.Text = string.Empty;
                await BooruTestSupport.WaitAsync(() => state.IsVisible, "the welcome band returns for an empty path");
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AcceptWithEmptyPathReportsTheFieldErrorAndNeverCommits() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int attempts = 0;
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" }, _ =>
            {
                attempts++;
                return Task.FromResult(new FirstRunSetupCommitResult(false));
            }) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.UpdateLayout();
            try
            {
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;
                Button accept = window.FindControl<Button>("SetupAcceptButton")!;
                TextBlock error = window.FindControl<TextBlock>("SetupPathError")!;
                TextBlock status = window.FindControl<TextBlock>("SetupStatus")!;

                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => error.IsVisible, "the empty path field error");
                Assert.Equal(Texts.T("settings.pathInvalid"), error.Text);
                Assert.Equal(0, attempts);
                Assert.True(window.IsVisible);
                Assert.True(string.IsNullOrEmpty(status.Text));
                await BooruTestSupport.WaitAsync(() => path.IsKeyboardFocusWithin, "focus back on the empty path field");
                Assert.True(window.FindControl<WorkspaceEmptyState>("SetupEmptyState")!.IsVisible);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AcceptWithAnUnusableDestinationReportsTheCheckAndKeepsTheDraft() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            int attempts = 0;
            string missing = Path.Combine(folder.Path, "does not exist");
            var probe = new DownloadDestinationValidator(1, (path, _) => new(DownloadDestinationStatus.Missing, path));
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" }, _ =>
            {
                attempts++;
                return Task.FromResult(new FirstRunSetupCommitResult(false));
            }, probe) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.UpdateLayout();
            try
            {
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;
                TextBox rate = window.FindControl<TextBox>("SetupBandwidthInput")!;
                TextBox count = window.FindControl<TextBox>("SetupParallelInput")!;
                Button accept = window.FindControl<Button>("SetupAcceptButton")!;
                TextBlock error = window.FindControl<TextBlock>("SetupPathError")!;
                path.Text = missing;
                rate.Text = "2";
                count.Text = "3";

                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => error.IsVisible && !window.IsWorking, "the failing destination check");
                Assert.Equal(Texts.T("destination.Missing"), error.Text);
                Assert.Equal(0, attempts);
                Assert.True(window.IsVisible);
                Assert.Equal(missing, path.Text);
                Assert.Equal("2", rate.Text);
                Assert.Equal("3", count.Text);
                await BooruTestSupport.WaitAsync(() => path.IsKeyboardFocusWithin, "focus back on the corrected field");
            }
            finally { window.Close(); }
        });

    [Fact]
    public void CancellingTheRunningCheckRestoresTheFocusToTheCheckAction() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            BlockingProbe probe = new();
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" },
                _ => Task.FromResult(new FirstRunSetupCommitResult(false)), probe.Validator)
            { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.UpdateLayout();
            try
            {
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;
                Button check = window.FindControl<Button>("SetupCheckButton")!;
                Button cancel = window.FindControl<Button>("SetupCancelCheckButton")!;
                TextBlock error = window.FindControl<TextBlock>("SetupPathError")!;
                path.Text = folder.Path;
                check.Focus(NavigationMethod.Tab);
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => probe.Entered, "the check started");
                Assert.True(cancel.IsVisible);
                Assert.True(cancel.IsFocused); // the wait handed the keyboard focus to its cancel action

                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !window.IsWorking && error.IsVisible, "the cancelled check settled");
                Assert.Equal(Texts.T("destination.Cancelled"), error.Text);
                Assert.True(check.IsVisible && !cancel.IsVisible);
                Assert.True(check.IsFocused); // the focus returned to the trigger
                Assert.True(window.IsVisible);
            }
            finally
            {
                window.Close();
                probe.Release();
                await BooruTestSupport.WaitAsync(() => probe.Unwound, "the probe worker unwound");
            }
        });

    [Fact]
    public void EscapeCancelsTheCheckFirstAndPostponesOnlyWhenIdle() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            BlockingProbe probe = new();
            int attempts = 0;
            Window owner = new() { Width = 900, Height = 650 };
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" }, _ =>
            {
                attempts++;
                return Task.FromResult(new FirstRunSetupCommitResult(false));
            }, probe.Validator) { Classes = { MotionPolicy.OffClass } };
            owner.Show();
            Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
            try
            {
                await BooruTestSupport.WaitAsync(() => window.IsVisible, "the setup dialog shown");
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;
                Button check = window.FindControl<Button>("SetupCheckButton")!;
                Button cancel = window.FindControl<Button>("SetupCancelCheckButton")!;
                TextBlock error = window.FindControl<TextBlock>("SetupPathError")!;
                path.Text = folder.Path;
                ContextGestures.Settle(window); // the dialog's own activation comes before the user's focus
                Assert.True(check.Focus(NavigationMethod.Tab) && check.IsFocused);
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => probe.Entered, "the check started");
                Assert.True(cancel.IsFocused);

                cancel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                await BooruTestSupport.WaitAsync(() => !window.IsWorking && error.IsVisible, "Escape cancelled the check");
                Assert.Equal(Texts.T("destination.Cancelled"), error.Text);
                Assert.True(check.IsFocused);
                Assert.True(window.IsVisible); // the running check consumed this Escape, not the dialog

                probe.Release();
                await BooruTestSupport.WaitAsync(() => probe.Unwound, "the probe worker unwound");
                cancel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                FirstRunSetupRunResult result = await showing.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(FirstRunSetupOutcome.Deferred, result.Outcome); // idle Escape postpones
                Assert.Equal(0, attempts);
            }
            finally
            {
                if (window.IsVisible) window.Close();
                probe.Release();
                await SafeDrainAsync(showing);
                owner.Close();
            }
        });

    [Fact]
    public void SkippingSourcesResetsTheTogglesAndCommittingThenCarriesNoSourceChanges() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            BundledSourceInfo[] sources =
            [
                new("bundle.chan", "chan-a", "Chan A", BundledSourceKind.Chan, true, true),
                new("bundle.booru", "booru-b", "Booru B", BundledSourceKind.Booru, false, true)
            ];
            List<FirstRunSetupValues> accepted = [];
            var answers = new Queue<FirstRunSetupCommitResult>([new(false), new(true)]);
            Window owner = new() { Width = 900, Height = 650 };
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" }, values =>
            {
                accepted.Add(values);
                return Task.FromResult(answers.Dequeue());
            }, ReadyProbe(), sources) { Classes = { MotionPolicy.OffClass } };
            owner.Show();
            Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
            try
            {
                await BooruTestSupport.WaitAsync(() => window.IsVisible, "the setup dialog shown");
                TextBlock heading = window.FindControl<TextBlock>("SetupSourcesHeading")!;
                Button all = window.FindControl<Button>("SetupSourcesAllButton")!;
                Button skip = window.FindControl<Button>("SetupSourcesSkipButton")!;
                Control groups = window.FindControl<Control>("SetupSourcesGroups")!;
                Assert.Equal(Texts.T("setup.sources.heading"), heading.Text);
                Assert.Equal(Texts.T("setup.sources.skip"), skip.Content);
                CheckBox chan = SourceToggle(window, "chan-a");
                CheckBox booru = SourceToggle(window, "booru-b");
                Assert.True(chan.IsChecked == true && booru.IsChecked == false);

                chan.IsChecked = false; // an explicit choice the skip must undo
                skip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Texts.T("setup.sources.customize"), skip.Content); // the recognizable way back
                Assert.True(chan.IsChecked == true); // reset to the state the bundle ships with
                Assert.False(groups.IsEffectivelyVisible);
                Assert.False(all.IsVisible);

                window.FindControl<TextBox>("SetupFolderInput")!.Text = folder.Path;
                window.FindControl<Button>("SetupAcceptButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(
                    () => window.FindControl<TextBlock>("SetupError")!.IsVisible && !window.IsWorking,
                    "the unconfirmed skip commit");
                Assert.Single(accepted);
                Assert.Null(accepted[0].SourceChoices); // skipping sources commits no source changes

                skip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // back to the checkboxes
                Assert.Equal(Texts.T("setup.sources.skip"), skip.Content);
                Assert.True(groups.IsEffectivelyVisible);
                Assert.True(all.IsVisible);
                chan.IsChecked = false; // one deliberate change beyond the shipped state

                window.FindControl<Button>("SetupAcceptButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => showing.IsCompleted, "the completed setup");
                Assert.Equal(FirstRunSetupOutcome.Completed, (await showing).Outcome);
                Assert.Equal(2, accepted.Count);
                Assert.Equal(folder.Path, accepted[1].DownloadPath);
                FirstRunSourceChoice choice = Assert.Single(accepted[1].SourceChoices!);
                Assert.Equal("bundle.chan", choice.PluginId);
                Assert.Equal("chan-a", choice.SourceId);
                Assert.False(choice.Enabled);
            }
            finally
            {
                if (window.IsVisible) window.Close();
                await SafeDrainAsync(showing);
                owner.Close();
            }
        });

    [Fact]
    public void ACancelledFolderPickerKeepsTheDraftQuietAndReenablesTheActions() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            CancelledFolderPicker picker = new();
            AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>().ToConstant(
                new FixedStorageProviderFactory(picker));
            int attempts = 0;
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" }, _ =>
            {
                attempts++;
                return Task.FromResult(new FirstRunSetupCommitResult(false));
            }) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.UpdateLayout();
            try
            {
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;
                Button browse = window.FindControl<Button>("SetupBrowseButton")!;
                Button check = window.FindControl<Button>("SetupCheckButton")!;
                Button accept = window.FindControl<Button>("SetupAcceptButton")!;
                TextBlock error = window.FindControl<TextBlock>("SetupError")!;
                TextBlock pathError = window.FindControl<TextBlock>("SetupPathError")!;
                const string draft = "draft folder ü";
                path.Text = draft;

                browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !window.IsWorking, "the cancelled picker settled");
                Assert.Equal(1, picker.PickerCalls);
                // A cancelled native picker is not an error: nothing is reported and nothing changes.
                Assert.False(error.IsVisible);
                Assert.False(pathError.IsVisible);
                Assert.Equal(draft, path.Text);
                Assert.Equal(0, attempts);
                Assert.True(window.IsVisible);
                Assert.True(check.IsVisible); // the busy swap is undone
                Assert.True(browse.IsEnabled && check.IsEnabled && accept.IsEnabled);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AnActivationWarningKeepsExactlyOneCompletionAndClosesWithoutRetrying() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            int attempts = 0;
            Window owner = new() { Width = 900, Height = 650 };
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" }, _ =>
            {
                attempts++;
                return Task.FromResult(new FirstRunSetupCommitResult(true, "fixture activation warning"));
            }, ReadyProbe()) { Classes = { MotionPolicy.OffClass } };
            owner.Show();
            Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
            try
            {
                await BooruTestSupport.WaitAsync(() => window.IsVisible, "the setup dialog shown");
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;
                Button accept = window.FindControl<Button>("SetupAcceptButton")!;
                Button later = window.FindControl<Button>("SetupLaterButton")!;
                TextBlock status = window.FindControl<TextBlock>("SetupStatus")!;
                path.Text = folder.Path;

                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !window.IsWorking && !accept.IsVisible, "the warned completion");
                Assert.False(window.FindControl<StackPanel>("SetupFields")!.IsVisible);
                Assert.Equal(Texts.T("setup.close"), later.Content);
                await BooruTestSupport.WaitAsync(() => later.IsFocused, "focus on the only remaining action");
                Assert.Contains("fixture activation warning", status.Text);

                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // a hidden action cannot complete twice
                Assert.Equal(1, attempts);
                later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                FirstRunSetupRunResult result = await showing.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(FirstRunSetupOutcome.Completed, result.Outcome);
                Assert.Equal("fixture activation warning", result.Message);
            }
            finally
            {
                if (window.IsVisible) window.Close();
                await SafeDrainAsync(showing);
                owner.Close();
            }
        });

    [Fact]
    public void AnUnconfirmedWriteKeepsTheDraftAndAllowsExactlyOneExplicitRetry() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            int attempts = 0;
            var pendingWrite = new TaskCompletionSource<FirstRunSetupCommitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            Window owner = new() { Width = 900, Height = 650 };
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" }, _ =>
            {
                attempts++;
                return attempts == 1
                    ? pendingWrite.Task // the admitted write does not confirm itself
                    : Task.FromResult(new FirstRunSetupCommitResult(true));
            }, ReadyProbe()) { Classes = { MotionPolicy.OffClass } };
            owner.Show();
            Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
            try
            {
                await BooruTestSupport.WaitAsync(() => window.IsVisible, "the setup dialog shown");
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;
                TextBox rate = window.FindControl<TextBox>("SetupBandwidthInput")!;
                TextBox count = window.FindControl<TextBox>("SetupParallelInput")!;
                Button accept = window.FindControl<Button>("SetupAcceptButton")!;
                TextBlock error = window.FindControl<TextBlock>("SetupError")!;
                path.Text = folder.Path;
                rate.Text = "2";
                count.Text = "3";

                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => window.IsCommitting, "the admitted write running");
                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, attempts); // no second commit while the write is running

                pendingWrite.TrySetResult(new(false));
                await BooruTestSupport.WaitAsync(() => error.IsVisible && !window.IsWorking, "the unconfirmed write");
                Assert.Equal(Texts.T("setup.saveUnconfirmed"), error.Text);
                Assert.True(window.IsVisible);
                Assert.Equal(folder.Path, path.Text);
                Assert.Equal("2", rate.Text);
                Assert.Equal("3", count.Text);
                Assert.True(accept.IsEnabled); // the explicit retry stays available

                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => showing.IsCompleted, "the completed retry");
                Assert.Equal(FirstRunSetupOutcome.Completed, (await showing).Outcome);
                Assert.Equal(2, attempts);
            }
            finally
            {
                pendingWrite.TrySetResult(new(false));
                await SafeDrainAsync(showing);
                if (window.IsVisible) window.Close();
                owner.Close();
            }
        });

    [Fact]
    public void TheActionOrderRunsFromThePathThroughTheFieldsToTheFooterWithoutABandAction() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" },
                _ => Task.FromResult(new FirstRunSetupCommitResult(false))) { Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.UpdateLayout();
            try
            {
                // The logical order is the tab order of this dialog (equal TabIndex, no hotkeys):
                // the path, its two actions, the two limits, then the footer actions. Hidden
                // swap-ins (the check cancel) and the caption bar stay out of the cycle.
                WindowChromeBar chrome = window.FindControl<WindowChromeBar>("AppCaption")!;
                HashSet<Control> captionParts = chrome.GetVisualDescendants().OfType<Control>().ToHashSet();
                string[] actions = window.GetLogicalDescendants()
                    .OfType<Control>()
                    .Where(control => control.IsEffectivelyVisible && control.Focusable && control.IsTabStop
                        && control is TextBox or Button && !captionParts.Contains(control))
                    .Select(control => control.Name!)
                    .ToArray();
                Assert.Equal(
                [
                    "SetupFolderInput", "SetupBrowseButton", "SetupCheckButton",
                    "SetupBandwidthInput", "SetupParallelInput", "SetupLaterButton", "SetupAcceptButton"
                ], actions);
                // A-FR: the welcome band contributes no action of its own.
                Assert.Empty(window.GetLogicalDescendants()
                    .OfType<Control>()
                    .Where(control => control.Name == "SetupEmptyAction"));
                Assert.Null(window.GetVisualDescendants().OfType<WorkspaceEmptyState>().Single().Action);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void PostponingClosesWithoutCommittingOrTouchingTheDraft() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int attempts = 0;
            Window owner = new() { Width = 900, Height = 650 };
            FirstRunSetupWindow window = new(new Config { DownloadPath = "" }, _ =>
            {
                attempts++;
                return Task.FromResult(new FirstRunSetupCommitResult(false));
            }) { Classes = { MotionPolicy.OffClass } };
            owner.Show();
            Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
            try
            {
                await BooruTestSupport.WaitAsync(() => window.IsVisible, "the setup dialog shown");
                Button later = window.FindControl<Button>("SetupLaterButton")!;
                Assert.Equal(Texts.T("setup.later"), later.Content);
                later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                FirstRunSetupRunResult result = await showing.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(FirstRunSetupOutcome.Deferred, result.Outcome);
                Assert.Equal(0, attempts); // postponing is not a completion
            }
            finally
            {
                if (window.IsVisible) window.Close();
                await SafeDrainAsync(showing);
                owner.Close();
            }
        });

    private static async Task SafeDrainAsync(Task task)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch { /* a fixture that already asserted its result keeps the drain best effort */ }
    }

    private static CheckBox SourceToggle(FirstRunSetupWindow window, string sourceId) =>
        window.GetVisualDescendants().OfType<CheckBox>().Single(box =>
            AutomationProperties.GetAutomationId(box) == "SetupSourceToggle:" + sourceId);

    private static DownloadDestinationValidator ReadyProbe() =>
        new(1, (path, _) => new(DownloadDestinationStatus.Ready, path));

    /// <summary>A probe that holds its pool worker until the test releases it, so the wait can be cancelled.</summary>
    private sealed class BlockingProbe
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _unwound = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal DownloadDestinationValidator Validator { get; }

        internal Action Release { get; }

        internal BlockingProbe()
        {
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Release = () => release.TrySetResult();
            Validator = new DownloadDestinationValidator(1, (path, _) =>
            {
                _entered.TrySetResult();
                release.Task.GetAwaiter().GetResult();
                _unwound.TrySetResult();
                return new(DownloadDestinationStatus.Ready, path);
            });
        }

        internal bool Entered => _entered.Task.IsCompleted;
        internal bool Unwound => _unwound.Task.IsCompleted;
    }

    private sealed class FixedStorageProviderFactory(IStorageProvider provider) : IStorageProviderFactory
    {
        public IStorageProvider CreateProvider(TopLevel topLevel) => provider;
    }

    /// <summary>A native folder picker that the user cancels: CanPickFolder holds, the answer is empty.</summary>
    private sealed class CancelledFolderPicker : IStorageProvider
    {
        public bool CanOpen => false;
        public bool CanSave => false;
        public bool CanPickFolder => true;
        public int PickerCalls { get; private set; }

        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options)
        {
            PickerCalls++;
            return Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());
        }

        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => Task.FromResult<IStorageFile?>(null);
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => Task.FromResult<IStorageFile?>(null);
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => Task.FromResult<IStorageFolder?>(null);
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => Task.FromResult<IStorageFolder?>(null);
    }
}
