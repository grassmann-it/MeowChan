using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Views.Shortcuts;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>Regression tests for the Astra audit follow-up of the ux-1 package (focus order, Escape, IME, busy reasons).</summary>
[Collection("Localization")]
public sealed class Ux1AuditFollowUpTests : IDisposable
{
    private const string ActionId = "navigation.archive";
    private readonly string _language = Texts.Language;

    public Ux1AuditFollowUpTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void CancelRecordingStaysClickableWhenPointerPressMovesFocusBeforeClick() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var editor = new ShortcutBindingsEditor(new ShortcutDraftSession(new ShortcutBindingsSection()));
        Window window = new() { Width = 800, Height = 600, Content = editor };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Select(editor, ActionId);
            window.UpdateLayout();
            ClickKey(editor, "shortcuts.window.recordReplace");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(editor.IsRecording);

            Button cancel = ButtonByKey(editor, "settings.shortcutsEditor.cancelRecording");
            Assert.True(cancel.IsEnabled);

            // Pointer press: focus moves to the button (capture LostFocus ends the lease) before PointerReleased/Click.
            Assert.True(cancel.Focus(NavigationMethod.Pointer));
            Assert.False(editor.IsRecording);
            Assert.True(cancel.IsEnabled);

            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(editor.IsRecording);
            Assert.Null(Field<KeyGestureInput>(editor, "_capture").Gesture);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ApplyingAnUnchangedGestureClearsTheRecordedGestureAndCancelButton() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var editor = new ShortcutBindingsEditor(new ShortcutDraftSession(new ShortcutBindingsSection()));
        Window window = new() { Width = 800, Height = 600, Content = editor };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Select(editor, ActionId);
            window.UpdateLayout();
            KeyGestureInput capture = Field<KeyGestureInput>(editor, "_capture");
            Button apply = ButtonByKey(editor, "settings.shortcutsEditor.applyRecording");
            Button cancel = ButtonByKey(editor, "settings.shortcutsEditor.cancelRecording");

            ClickKey(editor, "shortcuts.window.recordReplace");
            Dispatcher.UIThread.RunJobs();
            capture.Gesture = new KeyGesture(Key.F9, KeyModifiers.Shift);
            ClickKey(editor, "settings.shortcutsEditor.applyRecording");
            Assert.Null(capture.Gesture);

            // Same gesture again: the draft stays identical and raises no change, so nothing else resets the recorder.
            ClickKey(editor, "shortcuts.window.recordReplace");
            Dispatcher.UIThread.RunJobs();
            capture.Gesture = new KeyGesture(Key.F9, KeyModifiers.Shift);
            Assert.True(apply.IsEnabled);
            ClickKey(editor, "settings.shortcutsEditor.applyRecording");

            Assert.Null(capture.Gesture);
            Assert.False(apply.IsEnabled);
            Assert.False(cancel.IsEnabled);
            Assert.False(editor.IsRecording);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SecondEscapeDuringCancelledDestinationCheckDoesNotCloseFirstRunSetup() => BooruComponentDispatcher.Run(async () =>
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
        Window owner = new();
        owner.Show();
        FirstRunSetupWindow window = new(
            new Config { DownloadPath = directory.Path },
            _ => Task.FromResult(new FirstRunSetupCommitResult(true)),
            validator);
        Task<FirstRunSetupRunResult> showing = window.ShowAsync(owner);
        try
        {
            window.PlatformImpl?.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Button check = window.FindControl<Button>("SetupCheckButton")!;
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await BooruTestSupport.WaitAsync(() => window.IsWorking, "destination check running");

            // Two Escapes without a dispatcher turn in between: the check has not unwound yet when the second arrives.
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });

            Assert.True(window.IsVisible);
            Assert.False(showing.IsCompleted);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);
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
    public void EnableAllSourcesHandsKeyboardFocusOnInsteadOfDroppingIt() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        BundledSourceInfo[] sources =
        [
            new("meowchan.official.4chan", "4chan", "4chan", BundledSourceKind.Chan, false, false),
            new("meowchan.official.danbooru", "danbooru", "Danbooru", BundledSourceKind.Booru, true, false)
        ];
        FirstRunSetupWindow window = new(
            new Config { DownloadPath = directory.Path },
            _ => Task.FromResult(new FirstRunSetupCommitResult(true)),
            bundledSources: sources);
        try
        {
            window.Show();
            window.PlatformImpl?.Activated?.Invoke();
            window.UpdateLayout();
            Button enableAll = window.FindControl<Button>("SetupSourcesAllButton")!;
            Assert.True(enableAll.IsEnabled);
            Assert.True(enableAll.Focus(NavigationMethod.Tab));

            enableAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(enableAll.IsEnabled);
            object? focused = window.FocusManager?.GetFocusedElement();
            Assert.NotNull(focused);
            Assert.NotSame(enableAll, focused);
        }
        finally { if (window.IsVisible) window.Close(); }
    });

    [Fact]
    public void DanbooruUserAgentEnterDuringImeCompositionDoesNotSubmit() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        using DanbooruUserAgentPanel panel = new(new DanbooruUserAgentPreference(lease, new object()));
        Window window = new() { Content = panel, Width = 760, Height = 360 };
        window.Show();
        try
        {
            window.UpdateLayout();
            TextBox input = panel.GetVisualDescendants().OfType<TextBox>()
                .Single(box => AutomationProperties.GetAutomationId(box) == "DanbooruUserAgentId");
            TextBlock feedback = panel.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Classes.Contains("workspace-error"));
            input.Text = " 00 ";
            TextPresenter presenter = input.GetVisualDescendants().OfType<TextPresenter>().First();
            presenter.PreeditText = "ん";

            KeyEventArgs enter = new() { RoutedEvent = InputElement.KeyDownEvent, Source = input, Key = Key.Enter };
            input.RaiseEvent(enter);
            Dispatcher.UIThread.RunJobs();

            Assert.False(enter.Handled);
            Assert.False(feedback.IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void BooruAccountFieldEnterChecksImeComposition()
    {
        string source = Source("Desktop/Views/Settings/BooruAccountsPanel.cs");
        Assert.Contains("ItemActivation.IsComposing(input)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BusyActionsReportBusyInsteadOfMissingTarget() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        if (!Application.Current!.Styles.OfType<DataGridSemiTheme>().Any()) Application.Current.Styles.Insert(1, new DataGridSemiTheme());
        DiagnosticEntry entry = new("storage:1", "Storage", "/fixture", "Low space", "details", null)
        {
            Kind = DiagnosticKind.Storage,
            DownloadTargetPath = "/fixture/storage"
        };
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DiagnosticsPage page = new(_ => true, _ => Task.CompletedTask, _ => Task.FromResult(CheckRequestStatus.Stale), _ => true)
        {
            CheckTargetsAsync = () => release.Task
        };
        Window window = new() { Width = 1100, Height = 800, Content = page };
        try
        {
            DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
            page.Refresh(view, available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 1, [entry]));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            page.FindControl<DataGrid>("DiagnosticsGrid")!.SelectedItem = entry;
            page.Refresh(view, available: true, snapshot: new DiagnosticsSnapshot(0, 0, 0, 1, [entry]));
            Button retry = page.FindControl<Button>("RetryDiagnosticButton")!;
            Assert.True(retry.IsEnabled);

            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(retry.IsEnabled);
            string tip = Assert.IsType<string>(ToolTip.GetTip(retry));
            Assert.Contains(Texts.T("menu.unavailable.busy"), tip, StringComparison.Ordinal);
            Assert.DoesNotContain(Texts.T("menu.unavailable.target"), tip, StringComparison.Ordinal);
        }
        finally
        {
            release.TrySetResult();
            await Task.Yield();
            window.Close();
        }
    });

    [Fact]
    public void SourcesPageBusyReasonsPreferBusyOverMissingTarget()
    {
        string source = Source("Desktop/Views/Sources/SourcesPage.axaml.cs");
        Assert.Equal(2, CountOf(source, "Texts.T(IsBusy ? \"menu.unavailable.busy\" : \"menu.unavailable.target\")"));
    }

    private static int CountOf(string text, string needle)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0) { count++; at += needle.Length; }
        return count;
    }

    private static void Select(ShortcutBindingsEditor editor, string id)
    {
        ListBox list = editor.ActionList;
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => item.Tag as string == id);
    }

    private static Button ButtonByKey(ShortcutBindingsEditor editor, string key) =>
        editor.DescendantsOfType<Button>().Single(button => button.Content as string == Texts.T(key));

    private static void ClickKey(ShortcutBindingsEditor editor, string key) =>
        ButtonByKey(editor, key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static string Source(string relative, [CallerFilePath] string caller = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(caller)!, "../..", relative)));
}
