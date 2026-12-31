using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

internal static class ClipboardChecks
{
    private static FixtureClipboard? _clipboard;

    // Null without the isolated fixture (non-Linux); drop checks compare it before and after.
    internal static int? FixtureReadCount => _clipboard?.ReadCount;

    // Install in the X11 platform feature that TopLevel uses, before the app creates Windows.
    public static void Install()
    {
        if (!OperatingSystem.IsLinux())
            return;

        _clipboard = new FixtureClipboard();
        BindFixture(_clipboard);
    }

    internal static void BindFixture(IClipboard clipboard)
    {
        AvaloniaLocator.CurrentMutable.Bind<IClipboard>().ToConstant(clipboard);
        AvaloniaLocator.CurrentMutable.Bind<IPlatformClipboardManagerImpl>()
            .ToConstant(new FixtureClipboardManager(clipboard));
    }

    internal static async Task<bool> PasteFixtureTextAsync(TextBox input, string text)
    {
        if (_clipboard is not { } clipboard) return false;
        if (!ReferenceEquals(TopLevel.GetTopLevel(input)?.Clipboard, clipboard))
            throw new InvalidOperationException("Paste fixture is not isolated from the native desktop clipboard.");
        var previous = clipboard.Read;
        clipboard.Read = () => Task.FromResult<IAsyncDataTransfer?>(TextData(text));
        try
        {
            int reads = clipboard.ReadCount;
            input.RaiseEvent(new RoutedEventArgs(TextBox.PastingFromClipboardEvent));
            await WaitUntilAsync(() => clipboard.ReadCount > reads);
        }
        finally { clipboard.Read = previous; }
        return true;
    }

    internal static async Task<bool> ReadFixtureTextAsync(Window window, string text, Func<Task> triggerRead)
    {
        if (_clipboard is not { } clipboard) return false;
        if (!ReferenceEquals(window.Clipboard, clipboard))
            throw new InvalidOperationException("The read is not isolated from the native desktop clipboard.");
        var previous = clipboard.Read;
        int reads = clipboard.ReadCount;
        clipboard.Read = () => Task.FromResult<IAsyncDataTransfer?>(TextData(text));
        try
        {
            await triggerRead();
            await WaitUntilAsync(() => clipboard.ReadCount > reads);
            if (clipboard.ReadCount != reads + 1)
                throw new InvalidOperationException("The clipboard action must read the prepared fixture exactly once.");
        }
        finally { clipboard.Read = previous; }
        return true;
    }

    internal static async Task<bool> CheckIsolatedCopyAsync(Window window, Func<Task> copy,
        IReadOnlyList<string> requiredValues, IReadOnlyList<string> forbiddenValues, string? exactText = null)
    {
        if (_clipboard == null)
        {
            Console.WriteLine("SMOKE SKIP: isolated technical copy fixture unavailable; native clipboard was not accessed.");
            return false;
        }
        FixtureClipboard clipboard = _clipboard;
        if (!ReferenceEquals(window.Clipboard, clipboard))
            throw new InvalidOperationException("Technical copy is not isolated from the native desktop clipboard.");
        int writes = clipboard.WriteCount, reads = clipboard.ReadCount;
        await copy();
        await WaitUntilAsync(() => clipboard.WriteCount == writes + 1);
        string payload = clipboard.WrittenText ?? string.Empty;
        if (clipboard.ReadCount != reads || requiredValues.Any(value => !payload.Contains(value, StringComparison.Ordinal))
            || forbiddenValues.Any(value => payload.Contains(value, StringComparison.Ordinal))
            || (exactText != null && !string.Equals(payload, exactText, StringComparison.Ordinal)))
            throw new InvalidOperationException("Technical copy changed the requested text, omitted a full identity, exposed draft/settings text, or read the clipboard.");
        return true;
    }

    internal static async Task CheckCopyAsync(MainWindow window, ThreadRow thread, BoardRow board)
    {
        if (_clipboard == null)
            return;
        FixtureClipboard clipboard = _clipboard;
        if (!ReferenceEquals(window.Clipboard, clipboard))
            throw new InvalidOperationException("Copy fixture is not isolated from the native desktop clipboard.");

        DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        DataGrid boards = window.FindControl<DataGrid>("BoardsDataGrid")!;
        TabControl tabs = window.FindControl<TabControl>("DownloadsTabs")!;
        threads.ContextMenu!.Close();
        boards.ContextMenu!.Close();
        await WaitUntilAsync(() => !threads.ContextMenu.IsOpen && !boards.ContextMenu.IsOpen);
        tabs.SelectedIndex = 0;
        await GridChecks.OpenContextForAsync(window, threads, thread);
        int writes = clipboard.WriteCount;
        MenuItem threadCopy = threads.ContextMenu.Items.OfType<MenuItem>()
            .Single(item => item.Tag as string == "selection.copy-links");
        await WaitUntilAsync(() => threadCopy.IsEffectivelyVisible && threadCopy.IsEffectivelyEnabled);
        threadCopy.Command!.Execute(null);
        await WaitUntilAsync(() => clipboard.WriteCount == writes + 1);
        if (clipboard.WrittenText != thread.Url)
            throw new InvalidOperationException("Thread copy did not use the selected watch's canonical URL.");
        threads.ContextMenu!.Close();

        tabs.SelectedIndex = 1;
        await GridChecks.OpenContextForAsync(window, boards, board);
        MenuItem boardCopy = boards.ContextMenu.Items.OfType<MenuItem>()
            .Single(item => item.Tag as string == "selection.copy-links");
        await WaitUntilAsync(() => boardCopy.IsEffectivelyVisible && boardCopy.IsEffectivelyEnabled);
        boardCopy.Command!.Execute(null);
        await WaitUntilAsync(() => clipboard.WriteCount == writes + 2);
        if (clipboard.WrittenText != board.Url)
            throw new InvalidOperationException("Board copy did not use the selected watch's canonical URL.");
        boards.ContextMenu!.Close();

        Button copy = window.FindControl<Button>("CopyListUrlsButton")!;
        int expectedWrites = writes + 2;
        foreach (int tab in new[] { 0, 1 })
        {
            tabs.SelectedIndex = tab;
            var urls = tab == 1 ? window.VisibleBoards.Select(row => row.Url) : window.VisibleThreads.Select(row => row.Url);
            string expected = string.Join(Environment.NewLine, urls.Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.Ordinal));
            SmokeActionClick.Execute(copy);
            expectedWrites++;
            await WaitUntilAsync(() => clipboard.WriteCount == expectedWrites);
            if (clipboard.WrittenText != expected)
                throw new InvalidOperationException("Copy list URLs did not copy exactly the active tab's URLs.");
        }
        Console.WriteLine("SMOKE isolated clipboard: selected thread/board and both active lists copied without reading the desktop clipboard.");
    }

    public static async Task RunAsync(MainWindow window, bool captureIntakeMenu = false)
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.WriteLine("SMOKE SKIP: clipboard isolation uses X11; native clipboard untested.");
            return;
        }

        FixtureClipboard clipboard = _clipboard
            ?? throw new InvalidOperationException("The isolated clipboard was not installed.");
        if (!ReferenceEquals(window.Clipboard, clipboard))
            throw new InvalidOperationException("Window clipboard isolation failed; refusing to access the desktop clipboard.");

        Button add = window.FindControl<Button>("AddUrlButton")
            ?? throw new InvalidOperationException("The Add button is missing.");
        TextBox input = window.FindControl<TextBox>("UrlInput")
            ?? throw new InvalidOperationException("The URL input is missing.");
        if (!Equals(ToolTip.GetTip(add), Texts.T("downloads.addHint")))
            throw new InvalidOperationException("Add did not explain its empty-input clipboard behavior.");

        // Unsupported hosts are rejected during Registry admission, before any provider request.
        const string explicitUrl = "  https://unsupported.invalid/explicit  ";
        clipboard.Read = () => throw new InvalidOperationException("Explicit Add unexpectedly read the clipboard.");
        input.Text = explicitUrl;
        Click(add);
        await RequireReportAsync(window, ("https://unsupported.invalid/explicit", "admission.unsupported"));
        if (clipboard.ReadCount != 0 || input.Text != explicitUrl)
            throw new InvalidOperationException("Explicit Add read the clipboard or discarded a rejected URL.");

        const string directBatch = "https://unsupported.invalid/one,not a URL\r\nhttps://unsupported.invalid/two";
        input.Text = directBatch;
        Click(add);
        await RequireReportAsync(window, ("https://unsupported.invalid/one", "admission.unsupported"),
            ("not a URL", "admission.invalid"), ("https://unsupported.invalid/two", "admission.unsupported"));
        if (clipboard.ReadCount != 0 || input.Text != directBatch)
            throw new InvalidOperationException("Direct batch intake read the clipboard or discarded rejected entries.");

        input.Text = "https://unsupported.invalid/entered";
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await RequireReportAsync(window, ("https://unsupported.invalid/entered", "admission.unsupported"));
        if (clipboard.ReadCount != 0 || input.Text != "https://unsupported.invalid/entered")
            throw new InvalidOperationException("Enter submission did not retain the rejected URL or read the clipboard.");

        TaskCompletionSource<string> clipboardRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboard.Read = async () => TextData(await clipboardRead.Task);
        input.Text = " ";
        await GalleryPointerFocusChecks.ClickAsync(window, add);
        if (add.IsEnabled || clipboard.ReadCount != 1)
            throw new InvalidOperationException("Empty Add did not wait for exactly one clipboard read.");
        Click(add);
        if (clipboard.ReadCount != 1)
            throw new InvalidOperationException("An Add action overlapped the pending clipboard import.");
        clipboardRead.SetResult("https://unsupported.invalid/first\r\nnot a URL\n https://unsupported.invalid/second ");
        await RequireReportAsync(window, ("https://unsupported.invalid/first", "admission.unsupported"),
            ("not a URL", "admission.invalid"), ("https://unsupported.invalid/second", "admission.unsupported"));
        if (clipboard.ReadCount != 1)
            throw new InvalidOperationException("Multiline import read the clipboard more than once.");

        clipboard.Read = () => Task.FromResult<IAsyncDataTransfer?>(TextData("  \r\n "));
        input.Text = string.Empty;
        Click(add);
        await WaitUntilAsync(() => add.IsEnabled && HasEmptyClipboardError(window, expectedCount: 1));
        if (clipboard.ReadCount != 2)
            throw new InvalidOperationException("Empty clipboard import did not read once.");
        CloseNotifications(window);

        clipboard.Read = () => Task.FromResult<IAsyncDataTransfer?>(TextData("not a URL"));
        Click(add);
        await RequireReportAsync(window, ("not a URL", "admission.invalid"));
        await WaitUntilAsync(() => HasEmptyClipboardError(window, expectedCount: 2));
        if (clipboard.ReadCount != 3)
            throw new InvalidOperationException("Invalid clipboard import did not read once.");
        CloseNotifications(window);

        clipboard.Read = () => Task.FromException<IAsyncDataTransfer?>(
            new InvalidOperationException("Smoke clipboard read failure."));
        Click(add);
        await WaitUntilAsync(() => add.IsEnabled && ShellBannerShows(window, Texts.T("clipboard.readFailed")));
        if (clipboard.ReadCount != 4 || !input.IsEnabled || window.UrlList.Count != 0 || window.BoardsList.Count != 0)
            throw new InvalidOperationException("Clipboard failure did not leave the empty session usable.");
        CloseNotifications(window);
        while (window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!.IsVisible)
            Click(window.FindControl<Button>("ShellFeedbackDismissButton")!);
        clipboard.Read = () => Task.FromResult<IAsyncDataTransfer?>(null);
        await CheckSubmitOnPasteAsync(window, input, clipboard, captureIntakeMenu);

        Console.WriteLine("SMOKE isolated clipboard: explicit/batch Add bypassed clipboard; every valid-shaped and invalid token got an ordered result; empty Add imported once; overlapping Add ignored; empty/error feedback restored controls.");
    }

    private static async Task CheckSubmitOnPasteAsync(MainWindow window, TextBox input, FixtureClipboard clipboard,
        bool captureIntakeMenu)
    {
        Config config = window.SessionHost.Config;
        Button status = DownloadsFeedbackChecks.Status(window);
        SettingsEditor settings = window.SettingsEditor;
        ToggleSwitch settingsToggle = settings.FindControl<ToggleSwitch>("SubmitUrlsOnPasteInput")!;
        Button anchor = window.FindControl<Button>("DownloadsIntakeMenuButton")!;
        var menu = (MenuFlyout)anchor.Flyout!;
        MenuItem option = menu.Items.OfType<MenuItem>().First();
        const string single = "https://unsupported.invalid/paste";
        bool original = config.SubmitUrlsOnPaste;
        try
        {
            async Task PasteAsync(string text, string expected, bool usingKey = false)
            {
                int reads = clipboard.ReadCount;
                clipboard.Read = () => Task.FromResult<IAsyncDataTransfer?>(TextData(text));
                input.Focus();
                if (usingKey) RawKeyboardInput.Press(window, Key.V, RawInputModifiers.Control);
                else input.Paste(); // The platform TextBox context command calls the same method.
                await WaitUntilAsync(() => input.Text == expected);
                if (clipboard.ReadCount != reads + 1)
                    throw new InvalidOperationException("Paste did not read the fixture clipboard exactly once.");
            }

            if (original || option.IsChecked || option.Icon is not null || settingsToggle.IsChecked != false
                || window.FindControl<CheckBox>("SubmitUrlsOnPasteCheckBox") is not null
                || option.ToggleType != MenuItemToggleType.CheckBox || !option.Focusable
                || AutomationProperties.GetName(option) != Texts.T("downloads.pasteSubmits"))
                throw new InvalidOperationException("Submit-on-paste did not start unchecked in the Downloads menu and Settings.");
            input.Text = "";
            await PasteAsync(single, single, usingKey: true);
            if (status.IsEffectivelyVisible) throw new InvalidOperationException("Paste submitted with the setting off.");

            async Task SetFromMenuAsync(bool enabled)
            {
                menu.ShowAt(anchor);
                await WaitUntilAsync(() => option.IsEffectivelyVisible && option.IsEnabled);
                if (option.IsChecked == enabled) throw new InvalidOperationException("The Downloads menu already showed the requested state.");
                option.IsChecked = enabled;
                SmokeActionClick.Execute(option);
                menu.Hide();
                await WaitUntilAsync(() => config.SubmitUrlsOnPaste == enabled && option.IsChecked == enabled
                    && option.IsEnabled && settingsToggle.IsChecked == enabled);
                menu.ShowAt(anchor);
                try
                {
                    await WaitUntilAsync(() => menu.IsOpen && option.IsEffectivelyVisible && option.Bounds.Width > 0);
                    Border mark = option.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_CheckBar");
                    if (mark.IsEffectivelyVisible != enabled || enabled && mark.Bounds.Width <= 0)
                        throw new InvalidOperationException("The Downloads menu did not render its check indicator for the confirmed paste setting.");
                }
                finally { menu.Hide(); }
            }

            await SetFromMenuAsync(true);
            if (input.PlaceholderText != Texts.T("downloads.pasteSubmits.placeholder")
                || !Config.LoadConfig(Config.GetConfigDirectory()).SubmitUrlsOnPaste)
                throw new InvalidOperationException("The Downloads menu did not persist the setting.");
            if (captureIntakeMenu)
                await CaptureIntakeMenuThemesAsync(window, anchor, menu, option);

            input.Text = "";
            await PasteAsync(single + "\n" + single + "/second", single + "\n" + single + "/second");
            await RequireReportAsync(window, (single, "admission.unsupported"), (single + "/second", "admission.unsupported"));
            input.Text = "";
            await PasteAsync(single + "\nnot a URL", single + "\nnot a URL");
            if (status.IsEffectivelyVisible) throw new InvalidOperationException("Mixed multiline paste submitted.");
            input.Text = "";
            await PasteAsync("not a URL", "not a URL");
            if (status.IsEffectivelyVisible) throw new InvalidOperationException("Invalid paste submitted.");
            input.Text = "draft ";
            input.CaretIndex = input.Text.Length;
            await PasteAsync(single, "draft " + single);
            if (status.IsEffectivelyVisible) throw new InvalidOperationException("Paste submitted into a populated field.");

            input.Text = "";
            await PasteAsync(single, single);
            await RequireReportAsync(window, (single, "admission.unsupported"));

            Click(window.FindControl<Button>("SettingsNavigationButton")!);
            await WaitUntilAsync(() => window.SettingsPageVisible && !settings.IsBusy);
            // Only the active settings page is attached. Edit the same option the
            // Downloads menu changed through the live Behavior page.
            await SettingsSectionChecks.OpenAsync(settings, "settings.behavior");
            settingsToggle.BringIntoView();
            if (!settingsToggle.IsEffectivelyVisible || !settingsToggle.IsEffectivelyEnabled
                || settingsToggle.IsChecked != true || !settings.SubmitUrlsOnPaste || !settingsToggle.Focus(NavigationMethod.Tab))
                throw new InvalidOperationException("The saved paste option is not reachable and checked on the Behavior page.");
            RawKeyboardInput.Press(window, Key.Space);
            Button save = settings.FindControl<Button>("SaveSettingsButton")!;
            await WaitUntilAsync(() => settingsToggle.IsChecked == false && !settings.SubmitUrlsOnPaste && save.IsEffectivelyEnabled);
            Click(save);
            await WaitUntilAsync(() => !settings.IsBusy && !config.SubmitUrlsOnPaste && !option.IsChecked);
            if (settings.HasError || Config.LoadConfig(window.SessionHost.ProfileDirectory).SubmitUrlsOnPaste)
                throw new InvalidOperationException("Settings did not persist the unchecked paste option.");
            Click(window.FindControl<Button>("DownloadsNavigationButton")!);
            await WaitUntilAsync(() => anchor.IsEffectivelyVisible && option.IsEnabled);
            if (!Equals(ToolTip.GetTip(window.FindControl<Button>("AddUrlButton")!), Texts.T("downloads.addHint")))
                throw new InvalidOperationException("Applying settings replaced the Add clipboard hint.");

            await SetFromMenuAsync(true);
            input.Text = "";
            await PasteAsync(single + "/shortcut", single + "/shortcut", usingKey: true);
            await RequireReportAsync(window, (single + "/shortcut", "admission.unsupported"));
            await SetFromMenuAsync(false);
        }
        finally
        {
            menu.Hide();
            clipboard.Read = () => Task.FromResult<IAsyncDataTransfer?>(null);
            if (config.SubmitUrlsOnPaste != original)
                await window.SessionHost.SaveViewPreferencesAsync(current => current.SubmitUrlsOnPaste = original);
            input.Text = "";
        }
    }

    private static async Task CaptureIntakeMenuThemesAsync(MainWindow window, Button anchor, MenuFlyout menu, MenuItem option)
    {
        string originalTheme = window.SessionHost.Config.Theme;
        try
        {
            foreach (string theme in new[] { "Light", "Dark" })
            {
                await WorkViewCaptures.SetThemeAsync(window, theme);
                ThemeVariant variant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
                await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant);
                await WorkViewCaptures.SettleAsync(window, "downloads");
                menu.ShowAt(anchor);
                await Program.WaitUntilAsync(() => menu.IsOpen && option.IsEffectivelyVisible && option.Bounds.Width > 0);
                await WorkViewCaptures.SettleAsync(window, "downloads");
                if (!ReferenceEquals(TopLevel.GetTopLevel(option), window))
                    throw new InvalidOperationException("The Downloads menu must be in the window capture.");
                Program.CaptureWindow(window, $"smoke-downloads-intake-menu-{theme.ToLowerInvariant()}.png");
                menu.Hide();
            }
        }
        finally
        {
            menu.Hide();
            await WorkViewCaptures.SetThemeAsync(window, originalTheme);
        }
    }

    private static async Task RequireReportAsync(MainWindow window, params (string Url, string StatusKey)[] expected)
    {
        var add = window.FindControl<Button>("AddUrlButton")!;
        await WaitUntilAsync(() => add.IsEnabled && DownloadsFeedbackChecks.Status(window).IsEffectivelyVisible);
        ScrollViewer scroll = await DownloadsFeedbackChecks.OpenReportAsync(window);
        string[] actual = DownloadsFeedbackChecks.Report(scroll).Text!.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        window.AdmissionFlyoutForTests.Hide();
        string[] expectedLines = expected.Select(item => Texts.T(item.StatusKey) + " · " + item.Url).ToArray();
        if (!actual.SequenceEqual(expectedLines, StringComparer.Ordinal))
            throw new InvalidOperationException("Intake did not retain one ordered outcome for every entry: " + string.Join(" | ", actual));
    }

    private static DataTransfer TextData(string text)
    {
        DataTransfer data = new DataTransfer();
        data.Add(DataTransferItem.Create(DataFormat.Text, text));
        return data;
    }

    private static void Click(Button button) => SmokeActionClick.Execute(button);

    private static bool HasEmptyClipboardError(Window window, int expectedCount = 1)
    {
        string expected = Texts.T("clipboard.empty") + (expectedCount > 1 ? " ×" + expectedCount : string.Empty);
        return ShellBannerShows(window, expected);
    }

    private static bool ShellBannerShows(Window window, string prefix)
    {
        WorkspaceBanner? banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner");
        TextBlock? text = window.FindControl<TextBlock>("ShellActionError");
        bool duplicateToast = window.GetVisualDescendants().OfType<NotificationCard>()
            .Any(card => !card.IsClosing && !card.IsClosed && card.Content is FeedbackToastContent toast
                && toast.Message.StartsWith(prefix, StringComparison.Ordinal));
        return banner is { IsEffectivelyVisible: true, Type: NotificationType.Error }
            && text?.Text?.StartsWith(prefix, StringComparison.Ordinal) == true && !duplicateToast;
    }

    private static INotification[] Notifications(Window window, string title) => window.GetVisualDescendants()
        .OfType<NotificationCard>()
        .Where(card => !card.IsClosing && !card.IsClosed)
        .Select(card => card.Content is FeedbackToastContent toast
            ? new Notification(toast.Title, toast.Message) : card.Content)
        .OfType<INotification>()
        .Where(notification => notification.Title == title)
        .ToArray();

    private static void CloseNotifications(Window window)
    {
        foreach (NotificationCard card in window.GetVisualDescendants().OfType<NotificationCard>().ToArray())
            card.Close();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Clipboard UI state did not become ready within five seconds.");
            await Task.Delay(25);
        }
    }

    // This fixture never delegates to a native clipboard, including for write operations.
    private sealed class FixtureClipboardManager(IClipboard clipboard) : IPlatformClipboardManagerImpl
    {
        private readonly FixtureClipboard _primarySelection = new();

        public IClipboard? TryGetClipboard(ClipboardType type) => type switch
        {
            ClipboardType.Default => clipboard,
            ClipboardType.PrimarySelection => _primarySelection,
            _ => null
        };
    }

    private sealed class FixtureClipboard : IClipboard
    {
        public int ReadCount { get; private set; }
        public int WriteCount { get; private set; }
        public string? WrittenText { get; private set; }
        public Func<Task<IAsyncDataTransfer?>> Read { get; set; } = () =>
            Task.FromException<IAsyncDataTransfer?>(new InvalidOperationException("No fixture clipboard content configured."));

        public Task<IAsyncDataTransfer?> TryGetDataAsync()
        {
            ReadCount++;
            return Read();
        }

        public async Task SetDataAsync(IAsyncDataTransfer? dataTransfer)
        {
            if (dataTransfer == null) throw UnexpectedApi();
            try
            {
                WrittenText = await dataTransfer.TryGetValueAsync(DataFormat.Text);
                WriteCount++;
            }
            finally { dataTransfer.Dispose(); }
        }
        public Task ClearAsync() => throw UnexpectedApi();
        public Task FlushAsync() => throw UnexpectedApi();
        public Task<IAsyncDataTransfer?> TryGetInProcessDataAsync() => throw UnexpectedApi();

        private static InvalidOperationException UnexpectedApi() =>
            new InvalidOperationException("The smoke fixture received an unexpected clipboard API call.");
    }
}
