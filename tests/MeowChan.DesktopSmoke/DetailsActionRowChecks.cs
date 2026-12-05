using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// INT-R10 native acceptance for the Downloads inspector action row (<see cref="ActionLabelRow"/>):
/// labels beside icons while room allows, strict left-to-right label prefix, optional actions
/// (Retry missing media / Export) moving between the row and "More" without duplication,
/// preserved accessible names and tooltips at narrow widths, multi-selection and board rows.
/// Passive synthetic snapshots only; no network or provider activity.
/// </summary>
internal static class DetailsActionRowChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        Config initial = Config.LoadConfig();
        string originalMode = initial.WorkspaceMode;
        string originalLanguage = Texts.Language;
        double originalWidth = window.Width;
        double originalHeight = window.Height;
        Grid workspace = window.FindControl<Grid>("WorkspaceContentGrid")!;
        GridLength originalInspectorWidth = workspace.ColumnDefinitions[2].Width;
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        bool inspectorWasOpen = inspector.IsVisible;

        DesktopThreadEntry retryable = SnapshotFixtures.Thread(97101, "97101", "Details action row retry fixture", completed: 1, known: 2, board: "g");
        MediaWork MakeMedia(string id, MediaWorkStatus status) => new()
        {
            ResourceUrl = retryable.Snapshot.Url,
            Generation = 1,
            MediaIdentifier = id,
            DestinationPath = Path.Combine(retryable.Snapshot.DownloadDirectory, id + ".png"),
            DownloadUrl = "https://fixture.invalid/" + id + ".png",
            OriginalFileName = id + ".png",
            Status = status,
            TargetVolume = "fixture:known",
            HttpStatus = status == MediaWorkStatus.NeedsIntervention ? 429 : 200,
            Attempts = status == MediaWorkStatus.NeedsIntervention ? 2 : 1
        };
        retryable = retryable with
        {
            Snapshot = retryable.Snapshot with
            {
                Work = new ThreadWorkSnapshot(retryable.Snapshot.Url, WorkIntent.Watching, ThreadSourceStateValue.Active,
                    null, false, [MakeMedia("saved", MediaWorkStatus.Succeeded), MakeMedia("missing", MediaWorkStatus.NeedsIntervention)])
            }
        };
        DesktopThreadEntry clean = SnapshotFixtures.Thread(97102, "97102", "Details action row clean fixture", completed: 2, known: 2, board: "wg");
        DesktopBoardEntry board = SnapshotFixtures.Board(97103, "g");

        await using SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window, [retryable, clean], [board]);
        DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        DataGrid boards = window.FindControl<DataGrid>("BoardsDataGrid")!;
        TabControl tabs = window.FindControl<TabControl>("DownloadsTabs")!;
        ActionLabelRow row = window.FindControl<ActionLabelRow>("InspectorActionRow")!;
        Button readButton = window.FindControl<Button>("InspectorReadPosts")!;
        Button folderButton = window.FindControl<Button>("InspectorOpenFolderButton")!;
        Button browserButton = window.FindControl<Button>("InspectorOpenBrowserButton")!;
        Button retryOption = window.FindControl<Button>("InspectorRetryAction")!;
        Button exportOption = window.FindControl<Button>("InspectorExportAction")!;
        Button moreButton = window.FindControl<Button>("InspectorMoreActions")!;
        Button errorSectionRetry = window.FindControl<Button>("InspectorMediaRetryButton")!;
        MenuFlyout moreFlyout = moreButton.Flyout as MenuFlyout
            ?? throw new InvalidOperationException("InspectorMoreActions does not carry a MenuFlyout.");
        MenuItem exportMenu = window.FindControl<MenuItem>("InspectorHtmlExport")!;
        MenuItem retryMenu = window.FindControl<MenuItem>("InspectorRetryMenu")!;

        try
        {
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
            await PresentationChecks.SwitchModeAsync(window, "Advanced");
            await WorkViewCaptures.ResizeAsync(window, 1440, 920);
            Require(ActionLabelRow.ItemGap == 8, "Details action row gap drifted from Workspace.Space.BarGap (8 dip).");

            tabs.SelectedIndex = 0;
            threads.SelectedItem = synthetic.Threads[1];
            if (!inspector.IsVisible)
                SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            await Program.WaitUntilAsync(() => inspector.IsVisible && inspector.IsEffectivelyVisible);

            foreach (string language in new[] { "en", "de" })
            {
                Texts.SetLanguage(language);
                await SmokeDispatcher.SettleAsync(2);

                // 1. Wide inspector (520 dip): single clean thread shows standing labels in monotonic prefix order.
                await SetInspectorWidthAsync(window, workspace, inspector, 520);
                threads.SelectedItems.Clear();
                threads.SelectedItem = synthetic.Threads[1];
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();

                Require(AutomationProperties.GetName(readButton) == CommandCatalog.Label("thread.read"),
                    $"Read button accessible name lost full command label in {language}: '{AutomationProperties.GetName(readButton)}'.");
                Require(LabelText(folderButton) == Texts.T("detail.folder"),
                    $"Folder action lost short label detail.folder in {language}: '{LabelText(folderButton)}'.");
                Require(LabelText(browserButton) == Texts.T("detail.browser"),
                    $"Browser action lost short label detail.browser in {language}: '{LabelText(browserButton)}'.");
                Require(ActionLabelRow.GetOffered(exportOption), "Single thread did not offer optional Export action.");
                Require(!ActionLabelRow.GetOffered(retryOption), "Clean thread unexpectedly offered optional Retry action.");

                IReadOnlyList<bool> wideLabels = row.ShownLabels;
                Require(wideLabels.Count >= 5, $"Expected at least 5 standing action labels, saw {wideLabels.Count}.");
                RequireMonotonicPrefix(wideLabels, $"wide single thread ({language})");
                Require(wideLabels.Count(shown => shown) >= 3,
                    $"At 520 dip ({language}), fewer than 3 standing labels fit: [{string.Join(", ", wideLabels)}].");

                await CheckMoreMenuNoDuplicationAsync(window, moreButton, moreFlyout, exportOption, exportMenu, retryOption, retryMenu,
                    retryExpectedElsewhere: false, context: $"wide single ({language})");
                if (language == "en")
                    Program.CaptureWindow(window, "smoke-details-action-row-wide-en.png");

                // 2. Narrow inspector (288 dip): optional actions park back into More; standing icons, names and tooltips stay intact.
                await SetInspectorWidthAsync(window, workspace, inspector, 288);
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();

                Require(!ActionLabelRow.OnRow(exportOption) && !ActionLabelRow.OnRow(retryOption),
                    $"At 288 dip ({language}), optional actions did not park into More.");
                IReadOnlyList<bool> narrowLabels = row.ShownLabels;
                RequireMonotonicPrefix(narrowLabels, $"narrow single thread ({language})");
                Require(narrowLabels.Count(shown => shown) <= wideLabels.Count(shown => shown),
                    $"Narrow inspector ({language}) showed more labels than wide inspector.");
                foreach (Button standing in new[] { readButton, window.FindControl<Button>("InspectorGallery")!, window.FindControl<Button>("InspectorCheckButton")!, folderButton, browserButton })
                {
                    Require(standing.IsEffectivelyVisible, $"Standing button {standing.Name} vanished at 288 dip.");
                    Require(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(standing)),
                        $"Standing button {standing.Name} lost its accessible name at 288 dip.");
                    Require(!string.IsNullOrWhiteSpace(ToolTip.GetTip(standing)?.ToString()),
                        $"Standing button {standing.Name} lost its tooltip at 288 dip.");
                }
                await CheckMoreMenuNoDuplicationAsync(window, moreButton, moreFlyout, exportOption, exportMenu, retryOption, retryMenu,
                    retryExpectedElsewhere: false, context: $"narrow single ({language})");
                if (language == "en")
                    Program.CaptureWindow(window, "smoke-details-action-row-narrow-en.png");

                // 3. Single retryable thread: error section already owns the retry button, so the row does not duplicate it.
                await SetInspectorWidthAsync(window, workspace, inspector, 520);
                threads.SelectedItems.Clear();
                threads.SelectedItem = synthetic.Threads[0];
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                Require(synthetic.Threads[0].CanRetryMedia, "Retryable fixture row did not project CanRetryMedia.");
                if (errorSectionRetry.IsEffectivelyVisible)
                    Require(!ActionLabelRow.GetOffered(retryOption),
                        "Single retryable thread offered a duplicate Retry button alongside the visible error-section retry.");

                // 4. Multi-selection (retryable + clean): Export is not offered; Retry is promoted to the row when room allows.
                threads.SelectedItems.Clear();
                threads.SelectedItems.Add(synthetic.Threads[0]);
                threads.SelectedItems.Add(synthetic.Threads[1]);
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                Require(!ActionLabelRow.GetOffered(exportOption), "Multi-selection unexpectedly offered single-thread Export.");
                Require(ActionLabelRow.GetOffered(retryOption), "Multi-selection with a retryable thread did not offer optional Retry.");
                Require(ActionLabelRow.OnRow(retryOption),
                    $"At 520 dip ({language}), multi-selection did not promote Retry missing media onto the action row.");
                await CheckMoreMenuNoDuplicationAsync(window, moreButton, moreFlyout, exportOption, exportMenu, retryOption, retryMenu,
                    retryExpectedElsewhere: false, context: $"wide multi ({language})");
                if (language == "de")
                    Program.CaptureWindow(window, "smoke-details-action-row-multi-de.png");

                // 5. Board selection at 520 dip: Check, Folder, Browser all show their labels.
                tabs.SelectedIndex = 1;
                boards.SelectedItem = synthetic.Boards[0];
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                IReadOnlyList<bool> boardLabels = row.ShownLabels;
                Require(boardLabels.Count == 3 && boardLabels.All(shown => shown),
                    $"At 520 dip ({language}), board actions did not all show labels: [{string.Join(", ", boardLabels)}].");
                tabs.SelectedIndex = 0;
            }

            Console.WriteLine("SMOKE details action row: monotonic labels at 520/288 dip, no More duplication, multi-selection Retry promotion and labeled board row passed.");
        }
        finally
        {
            moreFlyout.Hide();
            tabs.SelectedIndex = 0;
            threads.SelectedItems.Clear();
            workspace.ColumnDefinitions[2].Width = originalInspectorWidth;
            if (inspector.IsVisible != inspectorWasOpen)
                SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            Texts.SetLanguage(originalLanguage);
            await PresentationChecks.SwitchModeAsync(window, originalMode);
            await WorkViewCaptures.ResizeAsync(window, originalWidth, originalHeight);
        }
    }

    private static async Task SetInspectorWidthAsync(MainWindow window, Grid workspace, Border inspector, double width)
    {
        workspace.ColumnDefinitions[2].Width = new GridLength(width, GridUnitType.Pixel);
        await Program.WaitUntilAsync(() =>
        {
            window.UpdateLayout();
            return Math.Abs(inspector.Bounds.Width - width) <= 2;
        }, () => $"requestedInspectorWidth={width}, actual={inspector.Bounds.Width}, window={window.Bounds}");
    }

    private static async Task CheckMoreMenuNoDuplicationAsync(MainWindow window, Button moreButton, MenuFlyout flyout,
        Button exportOption, MenuItem exportMenu, Button retryOption, MenuItem retryMenu, bool retryExpectedElsewhere, string context)
    {
        flyout.ShowAt(moreButton);
        await Program.WaitUntilAsync(() => flyout.IsOpen, () => "More flyout did not open for " + context);
        await SmokeDispatcher.SettleAsync();
        window.UpdateLayout();

        bool exportOffered = ActionLabelRow.GetOffered(exportOption);
        bool exportOnRow = ActionLabelRow.OnRow(exportOption);
        if (exportOffered)
            Require(exportMenu.IsVisible == !exportOnRow,
                $"Export appeared {(exportOnRow ? "on both row and More" : "on neither row nor More")} ({context}).");
        else
            Require(!exportMenu.IsVisible, $"Unoffered Export appeared in More menu ({context}).");

        bool retryOffered = ActionLabelRow.GetOffered(retryOption);
        bool retryOnRow = ActionLabelRow.OnRow(retryOption);
        if (retryOffered && !retryExpectedElsewhere)
            Require(retryMenu.IsVisible == !retryOnRow,
                $"Retry appeared {(retryOnRow ? "on both row and More" : "on neither row nor More")} ({context}).");

        flyout.Hide();
        await Program.WaitUntilAsync(() => !flyout.IsOpen);
    }

    private static string? LabelText(Button button) =>
        (button.Content as GalleryToolbarActionContent)?.Text;

    private static void RequireMonotonicPrefix(IReadOnlyList<bool> shown, string context)
    {
        bool seenHidden = false;
        foreach (bool visible in shown)
        {
            if (!visible) seenHidden = true;
            else if (seenHidden)
                throw new InvalidOperationException($"ActionLabelRow broke strict left-to-right label order ({context}): [{string.Join(", ", shown)}].");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
