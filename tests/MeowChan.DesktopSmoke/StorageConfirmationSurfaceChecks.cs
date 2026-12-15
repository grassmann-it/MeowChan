using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Testing;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// INT-R10 native acceptance for:
/// 1) Downloads "⋯" intake menu storage confirmation entry and removal of the old URL-bar strip;
/// 2) Downloads thread-list context menu storage confirmation (selection/subset/absent);
/// 3) Status › Diagnostics storage confirmation button, cancel/status controls, grouped overview and stable 800/1414/1920 layout;
/// 4) Linux provisional receipt bootstrap (provisionalUntil, zero startup hashes) and read-budget config bounds;
/// 5) Passive 2ch/Wizchan archive thread URL route recognition in the real Downloads URL field (no network).
/// </summary>
internal static class StorageConfirmationSurfaceChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        Config initial = Config.LoadConfig();
        string originalMode = initial.WorkspaceMode;
        string originalLanguage = Texts.Language;
        double originalWidth = window.Width;
        double originalHeight = window.Height;
        Func<IReadOnlyDictionary<string, long>>? originalCandidates = window.StorageCandidatesForTests;
        TextBox urlInput = window.FindControl<TextBox>("UrlInput")!;
        string? originalUrlInput = urlInput.Text;

        try
        {
            await PresentationChecks.SwitchModeAsync(window, "Advanced");
            await WorkViewCaptures.ResizeAsync(window, 1414, 860);

            await CheckDownloadsIntakeAndThreadMenusAsync(window);
            await CheckDiagnosticsStorageAndGroupedLayoutAsync(window);
            await CheckArchiveThreadUrlRecognitionAsync(window, urlInput);
            await CheckProvisionalReceiptsAndReadBudgetAsync();

            Console.WriteLine("SMOKE storage confirmation surfaces: Downloads intake/context menus, Diagnostics confirm button and 800/1414/1920 grouped layout, passive archive URL routes, and receipt defaults passed.");
        }
        finally
        {
            window.StorageCandidatesForTests = originalCandidates;
            urlInput.Text = originalUrlInput;
            Texts.SetLanguage(originalLanguage);
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
            await PresentationChecks.SwitchModeAsync(window, originalMode);
            await WorkViewCaptures.ResizeAsync(window, originalWidth, originalHeight);
        }
    }

    private static async Task CheckDownloadsIntakeAndThreadMenusAsync(MainWindow window)
    {
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
        Require(window.FindControl<Control>("StorageConfirmationBar") == null,
            "Downloads still contains the retired StorageConfirmationBar under the URL field.");
        Require(window.FindControl<Control>("ConfirmStorageButton") == null,
            "Downloads still contains a loose ConfirmStorageButton outside the intake/context menus.");

        Button intakeButton = window.FindControl<Button>("DownloadsIntakeMenuButton")!;
        MenuFlyout intakeFlyout = intakeButton.Flyout as MenuFlyout
            ?? throw new InvalidOperationException("DownloadsIntakeMenuButton does not carry a MenuFlyout.");
        MenuItem entry = intakeFlyout.Items.OfType<MenuItem>()
            .Single(item => AutomationProperties.GetAutomationId(item) == "DownloadsConfirmStorage");
        Require(ReferenceEquals(window.ConfirmStorageMenuItem, entry),
            "DownloadsConfirmStorage is not MainWindow.ConfirmStorageMenuItem.");
        Require(ReferenceEquals(entry, intakeFlyout.Items.OfType<MenuItem>().Last()),
            "DownloadsConfirmStorage is no longer the last entry of the Downloads intake menu.");

        DesktopThreadEntry t1 = SnapshotFixtures.Thread(97201, "97201", "Storage confirm fixture 1", board: "g");
        DesktopThreadEntry t2 = SnapshotFixtures.Thread(97202, "97202", "Storage confirm fixture 2", board: "g");
        DesktopThreadEntry t3 = SnapshotFixtures.Thread(97203, "97203", "Storage confirm fixture 3", board: "g");
        string url1 = t1.Snapshot.Url;
        string url3 = t3.Snapshot.Url;
        string outsideUrl = "https://boards.4chan.org/g/thread/97299";

        await using SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window, [t1, t2, t3]);
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        ContextMenu gridMenu = grid.ContextMenu ?? throw new InvalidOperationException("ThreadsDataGrid context menu is missing.");

        foreach (string language in new[] { "en", "de" })
        {
            Texts.SetLanguage(language);
            await SmokeDispatcher.SettleAsync();

            // 1. No waiting candidates -> disabled intake menu entry with folder-check icon and explanation.
            window.StorageCandidatesForTests = () => new Dictionary<string, long>(StringComparer.Ordinal);
            intakeFlyout.ShowAt(intakeButton);
            await Program.WaitUntilAsync(() => intakeFlyout.IsOpen);
            Require(Equals(entry.Header, Texts.T("work.confirmLocation")),
                $"Empty intake entry header mismatch ({language}): '{entry.Header}'.");
            Require(!entry.IsEnabled, $"Empty intake entry stayed enabled ({language}).");
            Require(AutomationProperties.GetHelpText(entry) == Texts.T("work.storageNothing"),
                $"Empty intake entry help text mismatch ({language}): '{AutomationProperties.GetHelpText(entry)}'.");
            Require(ToolTip.GetShowOnDisabled(entry), "Disabled intake entry does not show its tooltip.");
            Require(MenuIcons.KeyOf(entry) == "folder-check", $"Intake entry icon drifted: '{MenuIcons.KeyOf(entry)}'.");
            intakeFlyout.Hide();
            await Program.WaitUntilAsync(() => !intakeFlyout.IsOpen);

            // 2. Waiting candidates -> enabled intake menu entry with count "(3)".
            window.StorageCandidatesForTests = () => new Dictionary<string, long>(StringComparer.Ordinal)
            {
                [url1] = 1,
                [url3] = 1,
                [outsideUrl] = 1
            };
            intakeFlyout.ShowAt(intakeButton);
            await Program.WaitUntilAsync(() => intakeFlyout.IsOpen);
            string expectedLabel = Texts.T("work.confirmLocation") + " (3)";
            Require(Equals(entry.Header, expectedLabel) && AutomationProperties.GetName(entry) == expectedLabel,
                $"Active intake entry label mismatch ({language}): '{entry.Header}'.");
            Require(entry.IsEnabled, $"Active intake entry stayed disabled ({language}).");
            Require(AutomationProperties.GetHelpText(entry) == Texts.T("work.adoptStorage"),
                $"Active intake entry help text mismatch ({language}).");
            Require(MenuIcons.KeyOf(entry) == "folder-check", "Active intake entry lost folder-check icon.");
            if (language == "de")
                Program.CaptureWindow(window, "smoke-storage-intake-menu-de.png");
            intakeFlyout.Hide();
            await Program.WaitUntilAsync(() => !intakeFlyout.IsOpen);

            // 3. Thread context menu: 3 selected (2 waiting) -> subset entry directly after watch.retry-media.
            grid.SelectedItems.Clear();
            foreach (ThreadRow row in synthetic.Threads)
                grid.SelectedItems.Add(row);
            await OpenGridContextMenuAsync(grid, gridMenu);
            MenuItem subsetItem = gridMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Tag, MainWindow.StorageConfirmationMenuId));
            string expectedSubset = Texts.T("selection.actionSubset", Texts.T("work.confirmLocation"), 2, 3);
            Require(Equals(subsetItem.Header, expectedSubset) && AutomationProperties.GetName(subsetItem) == expectedSubset,
                $"Subset context menu header mismatch ({language}): '{subsetItem.Header}' vs '{expectedSubset}'.");
            Require(MenuIcons.KeyOf(subsetItem) == "folder-check", "Thread context confirmation lost folder-check icon.");
            Require(subsetItem.Command?.CanExecute(null) == true, "Thread context confirmation command cannot execute.");
            string?[] tags = gridMenu.Items.OfType<MenuItem>().Select(item => item.Tag as string).ToArray();
            Require(Array.IndexOf(tags, "watch.retry-media") >= 0
                && Array.IndexOf(tags, MainWindow.StorageConfirmationMenuId) == Array.IndexOf(tags, "watch.retry-media") + 1,
                "Thread context confirmation is not placed directly after watch.retry-media.");
            gridMenu.Close();
            await Program.WaitUntilAsync(() => !gridMenu.IsOpen);

            // 4. Single waiting thread -> plain label without subset count.
            grid.SelectedItems.Clear();
            grid.SelectedItem = synthetic.Threads[2];
            await OpenGridContextMenuAsync(grid, gridMenu);
            MenuItem singleItem = gridMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Tag, MainWindow.StorageConfirmationMenuId));
            Require(Equals(singleItem.Header, Texts.T("work.confirmLocation")),
                $"Single waiting thread menu header mismatch ({language}): '{singleItem.Header}'.");
            gridMenu.Close();
            await Program.WaitUntilAsync(() => !gridMenu.IsOpen);

            // 5. Non-waiting thread -> entry omitted from context menu.
            grid.SelectedItems.Clear();
            grid.SelectedItem = synthetic.Threads[1];
            await OpenGridContextMenuAsync(grid, gridMenu);
            Require(!gridMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Tag, MainWindow.StorageConfirmationMenuId)),
                $"Non-waiting thread unexpectedly showed storage confirmation ({language}).");
            gridMenu.Close();
            await Program.WaitUntilAsync(() => !gridMenu.IsOpen);
        }

        window.StorageCandidatesForTests = null;
        grid.SelectedItems.Clear();
    }

    private static async Task CheckDiagnosticsStorageAndGroupedLayoutAsync(MainWindow window)
    {
        Texts.SetLanguage("en");
        window.ShowStatus(StatusSegment.Diagnostics);
        ContentControl host = window.DiagnosticsPageHost;
        object? previous = host.Content;

        using DiagnosticsPage page = new(_ => true, _ => Task.CompletedTask, _ => Task.FromResult(CheckRequestStatus.Scheduled), _ => true);
        host.Content = page;
        try
        {
            // Verify Diagnostics storage confirmation button, cancel button, and status line remain intact.
            Button confirmButton = page.FindControl<Button>("ConfirmStorageButton")!;
            Button cancelButton = page.FindControl<Button>("CancelStorageButton")!;
            TextBlock statusLine = page.FindControl<TextBlock>("StorageConfirmationStatus")!;
            DesktopSessionView emptyView = new([], [], [], DesktopSessionState.Ready, null);

            DiagnosticEntry MakeConfirmation(int watch, int selected) =>
                new($"work:{watch}:{selected}", "Media error", $"Watch {watch}", $"Confirm storage location · 0/{selected} saved / selected", "",
                    new DiagnosticTarget(DiagnosticTargetKind.Thread, watch))
                {
                    Kind = DiagnosticKind.Media,
                    NeedsStorageConfirmation = true,
                    ResourceId = new ResourceId(watch == 1 ? "one" : "many", "b", watch.ToString())
                };
            string long404 = "Response status code does not indicate success: 404 (Not Found). " + new string('x', 420);
            DiagnosticEntry[] confirmations = Enumerable.Range(1, 87).Select(watch => MakeConfirmation(watch, watch + 111)).ToArray();
            DiagnosticEntry[] blank = Enumerable.Range(1, 354).Select(index =>
                new DiagnosticEntry($"media:{index}", "Media error", "Watch 1", index % 2 == 0 ? " " : "", "", null)
                { Kind = DiagnosticKind.Media }).ToArray();
            DiagnosticEntry[] longErrors = Enumerable.Range(1, 19).Select(index =>
                new DiagnosticEntry($"http404:{index}", "Media error", $"Watch {index}", long404, long404, null)
                { Kind = DiagnosticKind.Media }).ToArray();

            DiagnosticsSnapshot snapshot = new(0, 0, 87, 0, [.. confirmations, MakeConfirmation(1, 201), .. blank, .. longErrors]);
            page.Refresh(emptyView, available: true, snapshot: snapshot);

            page.ShowStorageConfirmation(visible: true, enabled: true, message: "Checking storage… 12/87", cancelable: true);
            await SmokeDispatcher.SettleAsync();
            Require(confirmButton.IsVisible && confirmButton.IsEnabled,
                "Status › Diagnostics lost its enabled ConfirmStorageButton.");
            Require(cancelButton.IsVisible && statusLine.IsVisible && statusLine.Text == "Checking storage… 12/87",
                "Status › Diagnostics did not render the active storage check progress and cancel button.");

            ItemsControl overview = page.FindControl<ItemsControl>("DiagnosticOverview")!;
            DiagnosticOverviewRow[] rows = overview.ItemsSource!.Cast<DiagnosticOverviewRow>().ToArray();
            Require(rows.Select(r => r.FullText).SequenceEqual([
                "Media error · No message provided × 354",
                "Confirm storage location × 87 threads",
                $"Media error · {long404} × 19"
            ]), "Diagnostics overview did not group storage confirmations and blank/long messages cleanly: "
                + string.Join(" | ", rows.Select(r => r.FullText)));

            // Without a selection the table uses the full width while the overview keeps 2-line ellipsis and full tooltips.
            Grid split = page.FindControl<Grid>("DiagnosticSplit")!;
            Border listPane = page.FindControl<Border>("DiagnosticListPane")!;
            Border detailPane = page.FindControl<Border>("DiagnosticDetailPane")!;
            DataGrid diagnosticsGrid = page.FindControl<DataGrid>("DiagnosticsGrid")!;
            await WorkViewCaptures.ResizeAsync(window, 1414, 860);
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                return split.Bounds.Width > 0 && listPane.Bounds.Width > 0 && !detailPane.IsVisible;
            }, () => "Diagnostics unselected layout did not settle at 1414x860.");
            Require(Math.Abs(listPane.Bounds.Top) <= 1 && Math.Abs(listPane.Bounds.Width - split.Bounds.Width) <= 3,
                $"Unselected diagnostics table did not use the full split width: list={listPane.Bounds}, split={split.Bounds}.");
            await SmokeDispatcher.SettleAsync(2);
            window.UpdateLayout();
            string fullLong = $"Media error · {long404} × 19";
            Grid longRow = overview.GetVisualDescendants().OfType<Grid>()
                .Single(candidate => Equals(ToolTip.GetTip(candidate), fullLong));
            TextBlock longLabel = (TextBlock)longRow.Children[0];
            Require(longLabel.MaxLines == 2 && longLabel.TextTrimming == TextTrimming.CharacterEllipsis,
                "Diagnostics long overview label lost 2-line ellipsis clamping.");
            Program.CaptureWindow(window, "smoke-diagnostics-grouped-1414.png");

            // Selecting an entry opens the detail pane at 1414 (side-by-side), 1920 (side-by-side when display fits) and 800 (stacked).
            diagnosticsGrid.SelectedItem = diagnosticsGrid.ItemsSource!.Cast<DiagnosticEntry>().First();
            foreach ((double width, double height, bool sideBySide) in new[] { (1414d, 860d, true), (1920d, 960d, true), (800d, 700d, false) })
            {
                if (width > 1440 && !FitsWorkingArea(window, width, height)) continue;
                await WorkViewCaptures.ResizeAsync(window, width, height);
                await Program.WaitUntilAsync(() =>
                {
                    window.UpdateLayout();
                    return split.Bounds.Width > 0 && listPane.Bounds.Width > 0 && detailPane.IsVisible && detailPane.Bounds.Width > 0;
                }, () => $"Diagnostics layout did not settle at {width}x{height}.");
                Require(Math.Abs(listPane.Bounds.Top) <= 1,
                    $"Diagnostics table shifted vertically away from top at {width} dip: top={listPane.Bounds.Top}.");
                if (sideBySide)
                {
                    Require(Math.Abs(detailPane.Bounds.Width - 360) <= 3,
                        $"Diagnostics detail column broke its 360 dip bound at {width} dip: width={detailPane.Bounds.Width}.");
                    Require(Math.Abs(detailPane.Bounds.Top - listPane.Bounds.Top) <= 1,
                        $"Diagnostics detail pane did not align with table top at {width} dip.");
                    Require(listPane.Bounds.Width >= split.Bounds.Width - 360 - split.ColumnSpacing - 4,
                        $"Diagnostics table was squeezed at {width} dip: list={listPane.Bounds.Width}, split={split.Bounds.Width}.");
                }
                else
                {
                    Require(detailPane.Bounds.Top >= listPane.Bounds.Bottom - 1,
                        $"At {width} dip, diagnostics detail pane did not stack cleanly beneath the table.");
                }
            }
            diagnosticsGrid.SelectedItem = null;

            page.ShowStorageConfirmation(visible: false, enabled: false, message: null, cancelable: false);
            Require(!confirmButton.IsVisible && !cancelButton.IsVisible && !statusLine.IsVisible,
                "Clearing Diagnostics storage confirmation left controls visible.");
        }
        finally
        {
            host.Content = previous;
        }
    }

    private static async Task CheckArchiveThreadUrlRecognitionAsync(MainWindow window, TextBox urlInput)
    {
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
        await SmokeDispatcher.SettleAsync();

        // Real bundled plugins (Dvach, VichanFamily/Wizchan) start disabled as experimental opt-in sources on a fresh profile.
        // Passive lookup verifies archive URL recognition and canonical thread mapping without touching the network.
        foreach ((string url, string expectedSource, string expectedBoard, string expectedCanonical) in new[]
        {
            ("https://2ch.life/media/arch/2022-09-23/res/471209.html", "2ch", "media", "https://2ch.su/media/res/471209.html"),
            ("https://2ch.org/media/arch/res/471209.html", "2ch", "media", "https://2ch.su/media/res/471209.html"),
            ("https://wizchan.org/hob/archive/res/12345.html", "wizchan", "hob", "https://wizchan.org/hob/res/12345.html")
        })
        {
            DisabledSourceMatch? match = window.SessionHost.FindDisabledSourceForUrl(url);
            Require(match != null && match.SourceId == expectedSource && match.Board == expectedBoard
                && string.Equals(match.CanonicalUrl, expectedCanonical, StringComparison.Ordinal),
                $"Bundled archive URL '{url}' did not passively resolve to ({expectedSource}, /{expectedBoard}/, {expectedCanonical}); actual={match}.");
        }

        Border disabledBar = window.FindControl<Border>("DownloadsDisabledSourceBar")!;
        Button activateButton = window.FindControl<Button>("DownloadsDisabledSourceActivate")!;
        urlInput.Text = "https://2ch.life/media/arch/2022-09-23/res/471209.html";
        await Program.WaitUntilAsync(() => disabledBar.IsEffectivelyVisible && activateButton.IsEffectivelyEnabled,
            () => "Pasting a 2ch archive URL did not reveal the disabled-source onboarding bar.");
        Require(!urlInput.Classes.Contains("workspace-invalid"),
            "A valid 2ch archive thread URL marked the Downloads URL field invalid.");
        urlInput.Text = string.Empty;
        await Program.WaitUntilAsync(() => !disabledBar.IsVisible);
    }

    private static async Task CheckProvisionalReceiptsAndReadBudgetAsync()
    {
        Config defaults = new();
        Require(defaults.CompletedMediaVerificationHours == 72,
            $"CompletedMediaVerificationHours default drifted from 72: {defaults.CompletedMediaVerificationHours}.");
        Require(defaults.CompletedMediaVerificationReadMiBPerMinute == 64
            && Config.CompletedMediaVerificationReadMiBPerMinuteMinimum == 1
            && Config.CompletedMediaVerificationReadMiBPerMinuteMaximum == 256,
            $"Verification read budget defaults/bounds drifted: default={defaults.CompletedMediaVerificationReadMiBPerMinute}.");

        if (!OperatingSystem.IsLinux())
            return;

        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-smoke-receipt-");
        try
        {
            string probe = Path.Combine(root, "probe.bin");
            await File.WriteAllBytesAsync(probe, [1]);
            if (MediaReceiptFile.Read(probe) == null)
            {
                Console.WriteLine("SMOKE provisional Linux receipt skipped: temporary filesystem does not expose statx receipt versions.");
                return;
            }

            string profileDir = Path.Combine(root, "profile");
            string downloadsDir = Path.Combine(root, "downloads");
            Directory.CreateDirectory(profileDir);
            Directory.CreateDirectory(downloadsDir);

            DownloadRootBinding binding = DownloadRootBinding.Capture(downloadsDir)
                ?? throw new InvalidOperationException("Failed to capture download root binding for receipt check.");
            const string threadUrl = "https://stub.test/g/thread/7001";
            byte[] payload = [10, 20, 30, 40];
            string mediaPath = Path.Combine(downloadsDir, "item.bin");
            await File.WriteAllBytesAsync(mediaPath, payload);
            string sha = Convert.ToHexStringLower(SHA256.HashData(payload));
            string assetId = Convert.ToHexStringLower(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new[] { "item.bin", "item", "item.bin", sha })));
            await File.WriteAllTextAsync(Path.Combine(downloadsDir, MediaStore.ManifestFileName), JsonSerializer.Serialize(new
            {
                Version = 1,
                Entries = new Dictionary<string, object>
                {
                    ["item.bin"] = new
                    {
                        MediaIdentifier = "item",
                        Variant = "original",
                        SourceUrl = "https://stub.test/item.bin",
                        FileName = "item.bin",
                        Length = payload.Length,
                        Sha256 = sha
                    }
                }
            }));

            using (ProfileLease seedLease = ProfileLease.Acquire(profileDir))
            {
                WorkStateStore seedStore = new(profileDir, seedLease);
                seedStore.CommitIntent(new WorkResource
                {
                    Url = threadUrl,
                    OutputRoot = binding.Path,
                    Generation = 1,
                    IsThread = true,
                    Intent = WorkIntent.Completed
                });
                Require(seedStore.CommitMedia(new MediaWork
                {
                    ResourceUrl = threadUrl,
                    Generation = 1,
                    MediaIdentifier = "item",
                    DestinationPath = mediaPath,
                    DownloadUrl = "https://stub.test/item.bin",
                    Status = MediaWorkStatus.Succeeded,
                    CommittedAssetId = assetId
                }), "Failed to seed completed media work row.");
            }

            int hashes = 0;
            DateTimeOffset before = DateTimeOffset.UtcNow;
            using ProfileLease lease = ProfileLease.Acquire(profileDir);
            WorkStateStore store = new(profileDir, lease);
            MediaStore media = new(File.Move, onFileHashStarting: _ => Interlocked.Increment(ref hashes));
            await using DownloadQueue queue = new(1, 1L << 30, media) { DeferLegacyTargetChecks = true };
            await using Registry registry = new([], queue, binding.Path, TimeSpan.FromHours(1), 60,
                persistSession: false, workStore: store) { ConfirmedDownloadRoot = binding };
            await registry.StartAsync(lease);

            Require(queue.DeferredLegacyTargetCount == 1 && store.LoadMedia(threadUrl, 1).Single().VerificationReceipt == null,
                "Restore must defer manifest inspection until the desktop is ready.");
            queue.DeferLegacyTargetChecks = false;
            await Program.WaitUntilAsync(() => store.LoadMedia(threadUrl, 1).Single().VerificationReceipt?.ProvisionalUntil != null);
            MediaWork restored = store.LoadMedia(threadUrl, 1).Single();
            Require(hashes == 0, $"Linux provisional receipt restore hashed {hashes} file(s) instead of 0.");
            Require(restored.TargetVolume == binding.Volume && restored.VerificationReceipt is { } receipt
                && receipt.Stamp.Matches() && receipt.ProvisionalUntil is { } due
                && due > before && due <= before.AddHours(72).AddMinutes(1),
                "Linux restore did not issue a valid provisional receipt within the 72h stagger window.");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static async Task OpenGridContextMenuAsync(DataGrid grid, ContextMenu menu)
    {
        grid.Focus();
        grid.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        await Program.WaitUntilAsync(() => menu.IsOpen);
        await SmokeDispatcher.SettleAsync();
    }

    private static bool FitsWorkingArea(MainWindow window, double width, double height)
    {
        if (window.Screens.ScreenFromWindow(window) is not { } screen) return false;
        double scale = Math.Max(1.0, window.RenderScaling);
        return screen.WorkingArea.Width / scale >= width + 16 && screen.WorkingArea.Height / scale >= height + 40;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
