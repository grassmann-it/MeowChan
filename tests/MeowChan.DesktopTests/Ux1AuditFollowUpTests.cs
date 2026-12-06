using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Views.Shortcuts;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Secrets;
using Semi.Avalonia.DataGrid;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>Regression tests for the ux-1 audit follow-up (focus order, Escape, IME, busy reasons).</summary>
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
        Window window = new() { Width = 900, Height = 760, Content = editor };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Select(editor, ActionId);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            ListBoxItem selectedRow = editor.ActionList.Items.OfType<ListBoxItem>().Single(item => item.Tag as string == ActionId);
            ClickKey(editor, "shortcuts.window.recordReplace");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(editor.IsRecording);

            Button cancel = ButtonByKey(editor, "settings.shortcutsEditor.cancelRecording");
            cancel.BringIntoView();
            window.UpdateLayout();
            Assert.True(cancel.IsEnabled);

            // Real mouse press: focus moves to Cancel (ending capture via LostFocus before GotFocus sets IsFocused),
            // and Cancel must stay enabled so MouseUp fires Click, runs CancelCapture(), and restores focus to the row.
            Point center = cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left);
            Assert.False(editor.IsRecording);
            Assert.True(cancel.IsEnabled);
            Assert.Same(cancel, window.FocusManager?.GetFocusedElement());

            window.MouseUp(center, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.False(editor.IsRecording);
            Assert.False(ShortcutService.IsCapturing);
            Assert.False(cancel.IsEnabled);
            Assert.Null(Field<KeyGestureInput>(editor, "_capture").Gesture);
            Assert.Same(selectedRow, window.FocusManager?.GetFocusedElement());

            // Focusing Cancel without clicking disables it again once focus moves away.
            ClickKey(editor, "shortcuts.window.recordReplace");
            Dispatcher.UIThread.RunJobs();
            Assert.True(editor.IsRecording);
            Assert.True(cancel.Focus(NavigationMethod.Pointer));
            Assert.False(editor.IsRecording);
            Assert.True(cancel.IsEnabled);
            Assert.True(editor.SearchInput.Focus());
            Assert.False(cancel.IsEnabled);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ApplyingAnUnchangedGestureClearsTheRecordedGestureAndCancelButton() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var editor = new ShortcutBindingsEditor(new ShortcutDraftSession(new ShortcutBindingsSection()));
        Window window = new() { Width = 900, Height = 760, Content = editor };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Select(editor, ActionId);
            window.UpdateLayout();

            KeyGestureInput capture = Field<KeyGestureInput>(editor, "_capture");
            TextBlock pendingLabel = Field<TextBlock>(editor, "_pendingLabel");
            CheckBox explicitModifier = Field<CheckBox>(editor, "_explicit");

            ClickKey(editor, "shortcuts.window.recordReplace");
            Dispatcher.UIThread.RunJobs();
            capture.Gesture = new KeyGesture(Key.F9, KeyModifiers.Shift);
            ClickKey(editor, "settings.shortcutsEditor.applyRecording");
            Assert.Null(capture.Gesture);

            // Re-query detail buttons after the first Apply rebuilt the detail panel via Session.Changed.
            Button apply = ButtonByKey(editor, "settings.shortcutsEditor.applyRecording");
            Button takeOver = ButtonByKey(editor, "settings.shortcutsEditor.takeOver");
            Button cancel = ButtonByKey(editor, "settings.shortcutsEditor.cancelRecording");

            // Same gesture again: the draft stays identical and raises no Changed event, so ApplyCapture must clear state itself.
            ClickKey(editor, "shortcuts.window.recordReplace");
            Dispatcher.UIThread.RunJobs();
            capture.Gesture = new KeyGesture(Key.F9, KeyModifiers.Shift);
            Assert.True(apply.IsEnabled);
            Assert.True(takeOver.IsEnabled);
            Assert.True(cancel.IsEnabled);
            ClickKey(editor, "settings.shortcutsEditor.applyRecording");

            Assert.Null(capture.Gesture);
            Assert.Equal(string.Empty, pendingLabel.Text);
            Assert.False(apply.IsEnabled);
            Assert.False(takeOver.IsEnabled);
            Assert.False(cancel.IsEnabled);
            Assert.False(editor.IsRecording);

            // Toggling the explicit-modifier checkbox must not revive the cleared gesture.
            explicitModifier.IsChecked = !(explicitModifier.IsChecked == true);
            Assert.Null(capture.Gesture);
            Assert.Equal(string.Empty, pendingLabel.Text);
            Assert.False(apply.IsEnabled);
            Assert.False(takeOver.IsEnabled);
            Assert.False(cancel.IsEnabled);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SecondEscapeOrEscapeAfterPathEditDuringCancelledDestinationCheckDoesNotCloseFirstRunSetup() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        using ManualResetEventSlim release1 = new();
        using ManualResetEventSlim release2 = new();
        TaskCompletionSource entered1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource entered2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        DownloadDestinationValidator validator = new(2, (path, _) =>
        {
            int call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                entered1.TrySetResult();
                release1.Wait(TimeSpan.FromSeconds(10));
            }
            else
            {
                entered2.TrySetResult();
                release2.Wait(TimeSpan.FromSeconds(10));
            }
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
            TextBox folderInput = window.FindControl<TextBox>("SetupFolderInput")!;

            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await entered1.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await BooruTestSupport.WaitAsync(() => window.IsWorking, "first destination check running");

            // Two Escapes without a dispatcher turn in between: the check has not unwound yet when the second arrives.
            KeyEventArgs firstEscape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            KeyEventArgs secondEscape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            window.RaiseEvent(firstEscape);
            window.RaiseEvent(secondEscape);

            Assert.True(firstEscape.Handled);
            Assert.True(secondEscape.Handled);
            Assert.True(window.IsVisible);
            Assert.False(showing.IsCompleted);

            release1.Set();
            await BooruTestSupport.WaitAsync(() => !window.IsWorking, "first check unwound");
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);

            // Editing the folder cancels _checkWait via SynchronizeDraft; an immediate Escape before unwind must also stay local.
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await entered2.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await BooruTestSupport.WaitAsync(() => window.IsWorking, "second destination check running");

            folderInput.Text = Path.Combine(directory.Path, "edited");
            KeyEventArgs escapeAfterEdit = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            window.RaiseEvent(escapeAfterEdit);

            Assert.True(escapeAfterEdit.Handled);
            Assert.True(window.IsVisible);
            Assert.False(showing.IsCompleted);

            release2.Set();
            await BooruTestSupport.WaitAsync(() => !window.IsWorking, "second check unwound");
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);

            // Once idle, Escape closes the dialog as Deferred.
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            FirstRunSetupRunResult result = await showing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(window.IsVisible);
            Assert.Equal(FirstRunSetupOutcome.Deferred, result.Outcome);
        }
        finally
        {
            release1.Set();
            release2.Set();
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
            Button skip = window.FindControl<Button>("SetupSourcesSkipButton")!;
            Assert.True(enableAll.IsEnabled);
            Assert.True(enableAll.Focus(NavigationMethod.Tab));

            enableAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(enableAll.IsEnabled);
            Assert.Same(skip, window.FocusManager?.GetFocusedElement());
        }
        finally { if (window.IsVisible) window.Close(); }
    });

    [Fact]
    public void DanbooruUserAgentEnterDuringImeCompositionDoesNotSubmit() => BooruComponentDispatcher.Run(async () =>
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
            TextPresenter presenter = Assert.Single(input.GetVisualDescendants().OfType<TextPresenter>());
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "ん");

            KeyEventArgs composingEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Source = input, Key = Key.Enter };
            input.RaiseEvent(composingEnter);
            Dispatcher.UIThread.RunJobs();

            Assert.False(composingEnter.Handled);
            Assert.False(feedback.IsVisible);

            // Once composition ends, Enter submits normally.
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
            KeyEventArgs commitEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Source = input, Key = Key.Enter };
            input.RaiseEvent(commitEnter);
            await BooruTestSupport.WaitAsync(
                () => feedback.IsVisible && feedback.Text == Texts.T("booru.accounts.uaInvalid"),
                "post-composition submit");
            Assert.True(commitEnter.Handled);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void BooruAccountsPanelEnterDuringImeCompositionDoesNotSubmit() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using StubHttpHandler handler = new();
        using HttpClient transport = new(handler, disposeHandler: false);

        var descriptor = new BooruAccountDescriptor(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
            [new("login", BooruAccountFieldKind.LoginName, "Username", true), new("key", BooruAccountFieldKind.ApiKey, "API key", true)],
            BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
            new Uri("https://danbooru.donmai.us/profile"));
        var source = new SourceDescription("danbooru", "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch, [], [new("danbooru.donmai.us", HttpHostPurpose.Metadata)], new("1", []))
            { Account = descriptor };
        BooruAccountScope scope = BooruAccountScope.Create("meowchan.official.danbooru", "revision",
            source.SourceId, "default", source.BaseUri);
        BooruAccountBinding accounts = new(lease, new InMemoryAccountStore());
        using BooruHostHttp http = new(transport, new RequestPolicyState(), [source]);
        var services = new BooruHostServices(new UnusedServices(), http, accounts, _ => scope);

        using BooruAccountsPanel panel = new();
        Window window = new() { Content = panel, Width = 760, Height = 560 };
        window.Show();
        try
        {
            panel.ShowSources([new(source, descriptor, scope, accounts, services)]);
            window.UpdateLayout();

            Button test = ById<Button>(panel, "BooruAccountTest");
            await BooruTestSupport.WaitAsync(
                () => Equals(ToolTip.GetTip(test), Texts.T("booru.accounts.requiredMissing")),
                "initial account status");

            TextBox login = ById<TextBox>(panel, "BooruAccountField-login");
            login.Text = "test-user";
            TextPresenter presenter = Assert.Single(login.GetVisualDescendants().OfType<TextPresenter>());
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "やまだ");

            KeyEventArgs composingEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Source = login, Key = Key.Enter };
            login.RaiseEvent(composingEnter);
            Dispatcher.UIThread.RunJobs();

            Assert.False(composingEnter.Handled);
            Assert.DoesNotContain(panel.Children.OfType<TextBlock>(),
                block => block.Classes.Contains("workspace-error") && block.IsVisible);

            // Clearing PreeditText restores Enter submission.
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
            KeyEventArgs commitEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Source = login, Key = Key.Enter };
            login.RaiseEvent(commitEnter);
            Assert.True(commitEnter.Handled);
            await BooruTestSupport.WaitAsync(
                () => panel.Children.OfType<TextBlock>()
                    .Any(block => block.IsVisible && block.Text == Texts.T("booru.accounts.invalidFields")),
                "post-composition account validation");
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DiagnosticsPageBusyRetryReportsBusyInsteadOfMissingTarget() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        if (!Application.Current!.Styles.OfType<DataGridSemiTheme>().Any()) Application.Current.Styles.Insert(1, new DataGridSemiTheme());
        DiagnosticEntry entry = new("storage:1", "Storage", "/fixture", "Low space", "details", null)
        {
            Kind = DiagnosticKind.Storage,
            DownloadTargetPath = "/fixture/storage"
        };
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using DiagnosticsPage page = new(_ => true, _ => Task.CompletedTask, _ => Task.FromResult(CheckRequestStatus.Stale), _ => true)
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

            release.TrySetResult();
            await BooruTestSupport.WaitAsync(() => retry.IsEnabled, "retry re-enabled after completion");
            Assert.DoesNotContain(Texts.T("menu.unavailable.busy"), Assert.IsType<string>(ToolTip.GetTip(retry)), StringComparison.Ordinal);
        }
        finally
        {
            release.TrySetResult();
            await Task.Yield();
            window.Close();
        }
    });

    [Fact]
    public void SourcesPageBusyActionsReportBusyInsteadOfMissingTarget() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ProviderDescriptor provider = new("4chan", "4chan", new Uri("https://boards.4chan.org/"),
            ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog,
            ["boards.4chan.org"], null, true);
        SourceMediaIntegrityPolicyView policy = new(new("profile", "owner.4chan", "4chan", false, 1),
            false, true, SourceMaturity.Unspecified);
        SourcesPage page = new(_ => false, _ => { }, _ => { }, () => { }, () => { })
        {
            GetSourceMediaIntegrityPolicies = () => [policy],
            SetSourceMediaIntegrityPermission = (_, _, _, _) => release.Task,
            CanOpenBooruWatchers = () => false
        };
        Window window = new() { Width = 1100, Height = 760, Content = page };
        window.Show();
        try
        {
            DesktopSessionView view = new([], [], [], DesktopSessionState.Ready, null);
            page.Refresh([provider], view, available: true);
            page.SelectSource("4chan");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Button openWatch = page.FindControl<Button>("SourceOpenWatchButton")!;
            Button booruWatchers = page.FindControl<Button>("SourceBooruWatchersButton")!;
            CheckBox permission = page.FindControl<CheckBox>("SourceAllowProviderMismatch")!;
            Assert.True(permission.IsEnabled);
            Assert.False(openWatch.IsEnabled);
            Assert.False(booruWatchers.IsEnabled);
            Assert.Contains(Texts.T("menu.unavailable.target"), Assert.IsType<string>(ToolTip.GetTip(openWatch)), StringComparison.Ordinal);
            Assert.Contains(Texts.T("menu.unavailable.target"), Assert.IsType<string>(ToolTip.GetTip(booruWatchers)), StringComparison.Ordinal);

            permission.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.True(page.IsBusy);
            Assert.False(openWatch.IsEnabled);
            Assert.False(booruWatchers.IsEnabled);
            string busyOpenTip = Assert.IsType<string>(ToolTip.GetTip(openWatch));
            string busyWatchersTip = Assert.IsType<string>(ToolTip.GetTip(booruWatchers));
            Assert.Contains(Texts.T("menu.unavailable.busy"), busyOpenTip, StringComparison.Ordinal);
            Assert.DoesNotContain(Texts.T("menu.unavailable.target"), busyOpenTip, StringComparison.Ordinal);
            Assert.Contains(Texts.T("menu.unavailable.busy"), busyWatchersTip, StringComparison.Ordinal);
            Assert.DoesNotContain(Texts.T("menu.unavailable.target"), busyWatchersTip, StringComparison.Ordinal);

            release.TrySetResult();
            await BooruTestSupport.WaitAsync(() => !page.IsBusy, "sources page busy completed");
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(Texts.T("menu.unavailable.target"), Assert.IsType<string>(ToolTip.GetTip(openWatch)), StringComparison.Ordinal);
            Assert.Contains(Texts.T("menu.unavailable.target"), Assert.IsType<string>(ToolTip.GetTip(booruWatchers)), StringComparison.Ordinal);
        }
        finally
        {
            release.TrySetResult();
            page.EndLifetime();
            window.Close();
        }
    });

    private static void Select(ShortcutBindingsEditor editor, string id)
    {
        ListBox list = editor.ActionList;
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(item => item.Tag as string == id);
    }

    private static Button ButtonByKey(ShortcutBindingsEditor editor, string key) =>
        editor.DescendantsOfType<Button>().Single(button => button.Content as string == Texts.T(key));

    private static void ClickKey(ShortcutBindingsEditor editor, string key) =>
        ButtonByKey(editor, key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T ById<T>(Control root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedServices : IPluginHostServices
    {
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class InMemoryAccountStore : IBooruSecretStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _secrets = new();

        public SecretStoreStatus Write(string target, byte[] secret, CancellationToken cancellationToken)
        {
            _secrets[target] = secret.ToArray();
            return SecretStoreStatus.Available;
        }

        public SecretStoreRead Read(string target, CancellationToken cancellationToken) =>
            _secrets.TryGetValue(target, out byte[]? secret)
                ? new(SecretStoreStatus.Available, secret.ToArray())
                : new(SecretStoreStatus.Missing);

        public SecretStoreStatus Delete(string target, CancellationToken cancellationToken) =>
            _secrets.TryRemove(target, out _) ? SecretStoreStatus.Available : SecretStoreStatus.Missing;
    }
}
