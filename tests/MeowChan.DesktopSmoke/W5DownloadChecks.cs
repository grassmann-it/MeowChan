using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopSmoke;

internal static class W5DownloadChecks
{
    private const string BoardUrl = "https://boards.4chan.org/g/";
    private const string OnceUrl = BoardUrl + "thread/123";
    private const string WatchUrl = BoardUrl + "thread/124";
    private const string WatchAlias = "https://boards.4channel.org/g/thread/124#p125";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    internal static async Task RunAsync(MainWindow initial, IClassicDesktopStyleApplicationLifetime desktop)
    {
        DownloadSessionSmokeApp app = DownloadSessionSmokeApp.Fixture
            ?? throw new InvalidOperationException("The downloads fixture is missing.");
        MainWindow current = initial;
        try
        {
            Config config = initial.SessionHost.Config.Clone();
            config.ShowBoardAdmissionWizard = false;
            config.SubmitUrlsOnPaste = false;
            config.MonitorClipboardUrls = false;
            config.RecheckTimer = 240;
            config.AdaptiveRecheckEnabled = true;
            config.AdaptiveRecheckStartSeconds = 240;
            config.AdaptiveRecheckMinimumSeconds = 120;
            config.AdaptiveRecheckMaximumSeconds = 480;
            config.SaveUrlsOnExit = true;
            await initial.SessionHost.ApplySettingsAsync(config);
            await PresentationChecks.SwitchModeAsync(initial, "Simple");
            await Program.WaitUntilAsync(() => Button(initial, "AddUrlButton").IsEnabled);
            using (var pointer = new MediaNativeInput(initial))
            {
                await CollectLinksAsync(initial, pointer, app.Transport);
                await Program.WaitUntilAsync(() => initial.UrlList.Any(row => row.Url == WatchUrl && row.Title == "W5 regular watcher"));

                UrlInput(initial).Text = OnceUrl;
                await IntakeActionAsync(initial, pointer, "DownloadsArchiveThreadOnce");
                await app.Transport.MediaRequested.WaitAsync(Deadline);
                await Program.WaitUntilAsync(() => initial.UrlList.Any(row => row.Url == OnceUrl && row.Active == 1)
                    && Button(initial, "AddUrlButton").IsEnabled);

                await ClickShellButtonAsync(initial, pointer, Button(initial, "AddUrlButton"));
                Button feedback = Button(initial, "AdmissionStatusButton");
                await Program.WaitUntilAsync(() => feedback.IsEffectivelyVisible && feedback.IsEnabled
                    && AutomationProperties.GetLiveSetting(feedback) == AutomationLiveSetting.Assertive);
                await ClickShellButtonAsync(initial, pointer, feedback);
                await Program.WaitUntilAsync(() => initial.AdmissionFlyoutForTests.IsOpen);
                TextBox report = ById<TextBox>((Control)initial.AdmissionFlyoutForTests.Content!, "admission.results");
                Require(report.Text?.Contains(Texts.T("admission.archiveOncePending"), StringComparison.Ordinal) == true
                    && UrlInput(initial).Text == OnceUrl, "A regular Add misreported the open one-time request.");
                await pointer.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !initial.AdmissionFlyoutForTests.IsOpen);
                Program.CaptureWindow(initial, "w5-ag-open-and-conflict.png");

                UrlInput(initial).Text = BoardUrl;
                await ClickShellButtonAsync(initial, pointer, Button(initial, "AddUrlButton"));
                await Program.WaitUntilAsync(() => initial.UrlList.Any(row => row.Url == WatchUrl && row.Snapshot.Endgame?.LastPage == 2));
                ThreadRow archive = initial.UrlList.Single(row => row.Url == OnceUrl);
                Require(archive.Snapshot.Endgame == null && archive.Snapshot.Work?.ArchiveOnce == true,
                    "The catalog flagged the one-time archive as a regular endgame watch.");
                Require(app.Transport.CatalogRequests == 1 && app.Transport.ArchiveThreadRequests == 1,
                    "The board evidence triggered a repeat observation of the one-time request.");
                Program.CaptureWindow(initial, "w5-s-endgame-and-ag.png");

                const string eightKun = "https://8kun.top/g/res/126.html";
                UrlInput(initial).Text = eightKun;
                await ClickShellButtonAsync(initial, pointer, Button(initial, "AddUrlButton"));
                await Program.WaitUntilAsync(() => Button(initial, "AddUrlButton").IsEnabled
                    && initial.UrlList.Any(row => row.Url == eightKun && row.Title == "W5 8kun watcher"));
                UrlInput(initial).Text = "https://8kun.top/g/";
                await ClickShellButtonAsync(initial, pointer, Button(initial, "AddUrlButton"));
                await Program.WaitUntilAsync(() => initial.UrlList.Any(row => row.Url == eightKun && row.Snapshot.Endgame?.LastPage == 1));
                Require(app.Transport.EightKunThreadRequests == 1 && app.Transport.EightKunCatalogRequests == 1,
                    "The 8kun single-page catalog initiated another request.");
                Program.CaptureWindow(initial, "w5-s-8kun-one-page.png");

                TabControl downloadsTabs = initial.FindControl<TabControl>("DownloadsTabs")!;
                downloadsTabs.SelectedIndex = 1;
                await RequireLocalFileCheckHiddenAsync(initial, pointer, "BoardsDataGrid", item => item is BoardRow row && row.Url == BoardUrl);
                downloadsTabs.SelectedIndex = 0;
            }

            await DownloadSessionChecks.CloseNormallyAsync(initial);
            await app.Transport.MediaCancelled.WaitAsync(Deadline);
            using (ProfileLease.Acquire(Config.GetConfigDirectory())) { }

            current = app.CreateRestoredWindow();
            desktop.MainWindow = current;
            current.Show();
            app.Transport.AllowMedia();
            await Program.WaitUntilAsync(() => current.IsVisible && Button(current, "AddUrlButton").IsEnabled
                && current.SessionHost.GetThreadWorkSnapshots().Any(work => work.Url == OnceUrl && work.Intent == WorkIntent.Completed)
                && current.UrlList.All(row => row.Url != OnceUrl));
            Require(app.Transport.ArchiveThreadRequests == 1 && app.Transport.MediaRequests == 2,
                "Reopening retried metadata or failed to continue exactly the interrupted media request.");
            ResourceId id = new("4chan", "g", "123");
            await using (ArchiveReader reader = await current.SessionHost.OpenArchiveReaderAsync())
            {
                var result = await reader.ReadThreadAsync(id);
                Require(result != null && ArchiveText.PlainText(result.GetPosts().Single().Html)
                    .Contains("Offline & readable", StringComparison.Ordinal),
                    "The resumed one-time archive did not publish the saved posts.");
            }
            Program.CaptureWindow(current, "w5-ag-after-restart.png");

            using (var pointer = new MediaNativeInput(current))
            {
                UrlInput(current).Text = OnceUrl;
                await ClickShellButtonAsync(current, pointer, Button(current, "AddUrlButton"));
                await Program.WaitUntilAsync(() => current.UrlList.Any(row => row.Url == OnceUrl
                    && row.Snapshot.Work is { ArchiveOnce: false } && row.CompletedMedia == 1 && row.Active == 0)
                    && Button(current, "AddUrlButton").IsEnabled);
                await RequireLocalFileCheckHiddenAsync(current, pointer, "ThreadsDataGrid", item => item is ThreadRow row && row.Url == OnceUrl);
                string original = StorageLayout.GetMediaPath(config.DownloadPath, "4chan", "g", "123", "777", ".png");
                byte[] originalBytes = await File.ReadAllBytesAsync(original);
                var requests = CountRequests(app.Transport);
                using CancellationTokenSource checkDeadline = new(Deadline);
                ArchiveLocalFileCheckResult intact = await current.SessionHost.CheckArchiveLocalFilesAsync(id, null, checkDeadline.Token);
                Require(intact is { Verified: 1, Missing: 0, Damaged: 0, Unverifiable: 0, InTrash: 0, UnavailableLocations: 0 },
                    "The local check did not verify the intact original.");
                Require((await File.ReadAllBytesAsync(original)).SequenceEqual(originalBytes),
                    "The local check changed the verified original.");
                byte[] changed = originalBytes.ToArray();
                changed[^1] ^= 0x01;
                await File.WriteAllBytesAsync(original, changed);
                ArchiveLocalFileCheckResult damaged = await current.SessionHost.CheckArchiveLocalFilesAsync(id, null, checkDeadline.Token);
                Require(damaged is { Verified: 0, Missing: 0, Damaged: 1, Unverifiable: 0, InTrash: 0, UnavailableLocations: 0 },
                    "The local check did not identify the damaged original.");
                Require((await File.ReadAllBytesAsync(original)).SequenceEqual(changed),
                    "The local check altered the deliberately damaged fixture file.");
                Require(CountRequests(app.Transport) == requests,
                    "The read-only integrity check contacted the provider.");
            }
            Console.WriteLine($"SMOKE W5: native AH review and submit, AG conflict and close/reopen, S last-page separation, hidden T menu entries and read-only outcomes passed. Cumulative requests: one-time thread {app.Transport.ArchiveThreadRequests}, other thread {app.Transport.OtherThreadRequests}, catalog {app.Transport.CatalogRequests}, media {app.Transport.MediaRequests}.");
        }
        finally
        {
            app.Transport.AllowMedia();
            if (current.IsVisible) await DownloadSessionChecks.CloseNormallyAsync(current);
        }
    }

    private static async Task CollectLinksAsync(MainWindow window, MediaNativeInput pointer, DownloadSessionTransport transport)
    {
        string draft = string.Join(Environment.NewLine, WatchUrl, "not a URL", WatchAlias, "https://unsupported.invalid/");
        UrlInput(window).Text = draft;
        var canceled = await OpenReviewAsync();
        int escapeEvents = 0;
        void ObserveEscape(object? sender, KeyEventArgs args)
        {
            if (args.Key == Key.Escape && args.Source is Visual source
                && ReferenceEquals(TopLevel.GetTopLevel(source), canceled))
                escapeEvents++;
        }
        canceled.AddHandler(InputElement.KeyDownEvent, ObserveEscape, RoutingStrategies.Tunnel, handledEventsToo: true);
        try
        {
            await pointer.KeyAsync(MediaNativeInput.Escape);
            Require(escapeEvents == 1, $"The link review received {escapeEvents} native Escape presses.");
            await Program.WaitUntilAsync(() => !canceled.IsVisible && pointer.OwnerHasInputFocus()
                && Button(window, "AddUrlButton").IsEnabled);
        }
        finally { canceled.RemoveHandler(InputElement.KeyDownEvent, ObserveEscape); }
        Require(UrlInput(window).Text == draft && transport.OtherThreadRequests == 0,
            "Canceling the review changed the draft or requested a thread.");

        var review = await OpenReviewAsync();
        var list = ById<ListBox>(review, "DownloadsLinkCollectionRows");
        Button submit = ById<Button>(review, "DownloadsLinkCollectionSubmit");
        Button collectClipboard = ById<Button>(review, "DownloadsLinkCollectionClipboard");
        string clipboardText = WatchAlias + Environment.NewLine + "not from a source";
        bool fixtureRead = await ClipboardChecks.ReadFixtureTextAsync(window, clipboardText,
            () => pointer.ClickButtonAsync(collectClipboard));
        if (!fixtureRead)
        {
            IClipboard clipboard = window.Clipboard ?? throw new InvalidOperationException("The private clipboard is unavailable.");
            await clipboard.SetTextAsync(clipboardText);
            await pointer.ClickButtonAsync(collectClipboard);
        }
        await Program.WaitUntilAsync(() => list.Items.Count == 6,
            () => $"Expected six review rows after reading the clipboard, found {list.Items.Count} (fixture: {fixtureRead}).");
        Console.WriteLine($"SMOKE W5: one native clipboard-button click added both review rows (fixture: {fixtureRead}).");

        using DataTransfer drop = new();
        drop.Add(DataTransferItem.CreateText(WatchUrl + Environment.NewLine + "nor a dropped URL"));
        UrlDropChecks.Raise(review, RawDragEventType.DragEnter, list, drop);
        Require(UrlDropChecks.Raise(review, RawDragEventType.DragOver, list, drop) == DragDropEffects.Copy
            && UrlDropChecks.Raise(review, RawDragEventType.Drop, null, drop) == DragDropEffects.Copy,
            "The review list did not accept the offline backend drag as a copy.");
        await Program.WaitUntilAsync(() => submit.IsEnabled && list.Items.Count == 8);
        DownloadLinkReviewRow[] rows = list.Items.Cast<DownloadLinkReviewRow>().ToArray();
        Require(rows.Select(row => row.State).SequenceEqual(new[] { DownloadLinkState.Ready, DownloadLinkState.Invalid,
                DownloadLinkState.Duplicate, DownloadLinkState.Unsupported, DownloadLinkState.Duplicate,
                DownloadLinkState.Invalid, DownloadLinkState.Duplicate, DownloadLinkState.Invalid })
            && rows.Count(row => row.Selected) == 1 && rows[2].FirstOccurrence == 1 && rows[4].FirstOccurrence == 1
            && rows[6].FirstOccurrence == 1 && rows[4].Origin == DownloadLinkOrigin.Clipboard && rows[6].Origin == DownloadLinkOrigin.Drop
            && transport.OtherThreadRequests == 0 && transport.ArchiveThreadRequests == 0 && transport.CatalogRequests == 0,
            "The review changed the source batch, selected a duplicate or contacted the provider before consent.");
        Program.CaptureWindow(review, "w5-ah-review.png");
        await pointer.ClickButtonAsync(submit);
        await Program.WaitUntilAsync(() => !review.IsVisible && pointer.OwnerHasInputFocus()
            && Button(window, "AddUrlButton").IsEnabled && transport.OtherThreadRequests == 1);
        Require(UrlInput(window).Text == draft && window.UrlList.Count <= 1,
            "The review changed the original draft or admitted more than its selected row.");

        async Task<DownloadLinkCollectionWindow> OpenReviewAsync()
        {
            await IntakeActionAsync(window, pointer, "DownloadsCollectLinks");
            await Program.WaitUntilAsync(() => window.OwnedWindows.OfType<DownloadLinkCollectionWindow>().Any(dialog => dialog.IsVisible));
            var dialog = window.OwnedWindows.OfType<DownloadLinkCollectionWindow>().Single(item => item.IsVisible);
            TextBox editor = ById<TextBox>(dialog, "DownloadsLinkCollectionDraft");
            await Program.WaitUntilAsync(() => pointer.HasInputFocus(dialog) && editor.IsFocused,
                () => $"The link review did not take native editor focus (active: {dialog.IsActive}, editor: {editor.IsFocused}).");
            await Program.WaitUntilAsync(() => ById<Button>(dialog, "DownloadsLinkCollectionSubmit").IsEnabled
                && ById<ListBox>(dialog, "DownloadsLinkCollectionRows").Items.Count == 4);
            return dialog;
        }
    }

    private static async Task RequireLocalFileCheckHiddenAsync(MainWindow window, MediaNativeInput pointer, string gridName,
        Func<object?, bool> matchesRow)
    {
        DataGrid grid = window.FindControl<DataGrid>(gridName)!;
        bool IsTarget(DataGridRow row) => row.IsEffectivelyVisible && matchesRow(row.DataContext);
        await Program.WaitUntilAsync(() => !window.SessionRowsApplying
            && grid.GetVisualDescendants().OfType<DataGridRow>().Any(IsTarget));
        DataGridRow target = grid.GetVisualDescendants().OfType<DataGridRow>().First(IsTarget);
        await pointer.RightClickAsync(target, new Point(24, target.Bounds.Height / 2));
        await Program.WaitUntilAsync(() => grid.ContextMenu?.IsOpen == true);
        ContextMenu menu = grid.ContextMenu!;
        MenuItem[] actions = menu.Items.OfType<MenuItem>().ToArray();
        Require(ReferenceEquals(grid.SelectedItem, target.DataContext) && actions.Any(item => Equals(item.Tag, "thread.details")),
            $"The {gridName} context menu did not open for the fixture row.");
        Require(!actions.Any(item => Equals(item.Tag, "archive.check-local-files")),
            $"The {gridName} context menu still offers the local file check.");
        menu.Close();
        await Program.WaitUntilAsync(() => !menu.IsOpen && pointer.OwnerHasInputFocus());
    }

    private static async Task IntakeActionAsync(MainWindow window, MediaNativeInput pointer, string automationId)
    {
        Button anchor = Button(window, "DownloadsIntakeMenuButton");
        var flyout = (MenuFlyout)anchor.Flyout!;
        await Program.WaitUntilAsync(() => !flyout.IsOpen && !flyout.Popup.IsOpen);
        await ClickShellButtonAsync(window, pointer, anchor);
        await Program.WaitUntilAsync(() => flyout.IsOpen);
        MenuItem item = flyout.Items.OfType<MenuItem>().Single(entry => AutomationProperties.GetAutomationId(entry) == automationId);
        TopLevel? popup = TopLevel.GetTopLevel(item);
        await pointer.ClickAsync(item);
        await Program.WaitUntilAsync(() => !flyout.IsOpen && !flyout.Popup.IsOpen
            && (popup == window || popup?.IsVisible != true),
            () => $"Downloads menu popup did not retire after {automationId}.");
    }

    private static async Task ClickShellButtonAsync(MainWindow window, MediaNativeInput pointer, Button target)
    {
        // The native input root includes X11's TopLevelHost and the notification adorner.
        // Wait for a toast over this point to expire, including its closing transition.
        InputElement root = window.GetSelfAndVisualAncestors().OfType<InputElement>().Last();
        Visual? hit = null;
        string? coveringToast = null;
        var waited = Stopwatch.StartNew();
        await Program.WaitUntilAsync(() =>
        {
            if (!pointer.OwnerHasInputFocus() || !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled
                || !target.IsArrangeValid || target.Bounds.Width <= 0 || target.Bounds.Height <= 0)
                return false;
            Point center = new(target.Bounds.Width / 2, target.Bounds.Height / 2);
            hit = target.TranslatePoint(center, root) is { } position ? root.InputHitTest(position) as Visual : null;
            NotificationCard? card = root.GetVisualDescendants().OfType<NotificationCard>().FirstOrDefault(candidate =>
                candidate.IsEffectivelyVisible && target.TranslatePoint(center, candidate) is { } local
                && new Rect(candidate.Bounds.Size).Contains(local));
            if (card != null)
            {
                coveringToast = (card.Content as FeedbackToastContent)?.Title ?? nameof(NotificationCard);
                return false;
            }
            return hit?.GetSelfAndVisualAncestors().Contains(target) == true;
        }, () => $"Native input for {target.Name}: focus={pointer.OwnerHasInputFocus()}, last toast={coveringToast}, hit="
            + string.Join(" > ", hit?.GetSelfAndVisualAncestors().Select(DescribeHit) ?? []));
        if (coveringToast != null)
            Console.WriteLine($"SMOKE W5: {target.Name} hit is clear after {waited.Elapsed.TotalSeconds:F2}s (toast: {coveringToast}).");
        await pointer.ClickButtonAsync(target);
    }

    private static string DescribeHit(Visual visual) => visual is Control { Name: { } name }
        ? $"{visual.GetType().Name}({name})" : visual.GetType().Name;

    private static (int Archive, int Other, int Catalog, int Media, int EightKunThread, int EightKunCatalog)
        CountRequests(DownloadSessionTransport transport) => (transport.ArchiveThreadRequests, transport.OtherThreadRequests,
            transport.CatalogRequests, transport.MediaRequests, transport.EightKunThreadRequests, transport.EightKunCatalogRequests);

    private static TextBox UrlInput(MainWindow window) => window.FindControl<TextBox>("UrlInput")!;
    private static Button Button(MainWindow window, string name) => window.FindControl<Button>(name)!;
    private static T ById<T>(Control scope, string id) where T : Control => scope.GetVisualDescendants().OfType<T>()
        .Single(control => AutomationProperties.GetAutomationId(control) == id);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
