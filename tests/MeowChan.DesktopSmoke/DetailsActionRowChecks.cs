using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// INT-R10 native acceptance for the Downloads inspector action row (<see cref="ActionLabelRow"/>):
/// Primary labels while room allows, optional actions placed by the measured room, and menu availability for single and multiple selections.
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
        Button checkButton = window.FindControl<Button>("InspectorCheckButton")!;
        Button retryOption = window.FindControl<Button>("InspectorRetryAction")!;
        Button moreButton = window.FindControl<Button>("InspectorMoreActions")!;
        Button errorSectionRetry = window.FindControl<Button>("InspectorMediaRetryButton")!;
        MenuFlyout moreFlyout = moreButton.Flyout as MenuFlyout
            ?? throw new InvalidOperationException("InspectorMoreActions does not carry a MenuFlyout.");

        try
        {
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
            await PresentationChecks.SwitchModeAsync(window, "Advanced");
            await WorkViewCaptures.ResizeAsync(window, 1440, 920);
            Require(ActionLabelRow.ItemGap == 8, "Details action row gap drifted from Workspace.Space.BarGap (8 dip).");

            tabs.SelectedIndex = 0;
            threads.SelectedItem = synthetic.Threads[1];
            if (!inspector.IsVisible)
                SmokeActionClick.Execute(window.FindControl<ToggleButton>("DetailsToggleButton")!);
            await Program.WaitUntilAsync(() => inspector.IsVisible && inspector.IsEffectivelyVisible);

            foreach (string language in new[] { "en", "de" })
            {
                Texts.SetLanguage(language);
                await SmokeDispatcher.SettleAsync(2);

                // 1. A captured thread offers Read as its primary action and Export once in More.
                await SetInspectorWidthAsync(window, workspace, inspector, 520);
                threads.SelectedItems.Clear();
                threads.SelectedItem = synthetic.Threads[1];
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();

                Require(readButton.IsEffectivelyVisible && AutomationProperties.GetName(readButton) == CommandCatalog.Label("thread.read"),
                    $"The wide inspector lost its primary Read action in {language}.");
                Require(!checkButton.IsEffectivelyVisible && !retryOption.IsEffectivelyVisible,
                    "The clean captured thread offered extra primary actions.");
                IReadOnlyList<bool> wideLabels = row.ShownLabels;
                Require(HasLabel(readButton), $"The primary Read label did not fit at 520 dip ({language}).");
                await CheckMenuAsync(exportExpected: true, retryExpected: false, context: $"wide single ({language})");
                if (language == "en")
                    Program.CaptureWindow(window, "smoke-details-action-row-wide-en.png");

                // 2. Narrowing the inspector preserves the primary action and its accessible label.
                await SetInspectorWidthAsync(window, workspace, inspector, 288);
                await SmokeDispatcher.SettleAsync(2);

                IReadOnlyList<bool> narrowLabels = row.ShownLabels;
                Require(narrowLabels.Count <= wideLabels.Count, "The narrow inspector admitted more actions than the wide inspector.");
                Require(narrowLabels.Count(shown => shown) <= wideLabels.Count(shown => shown),
                    $"Narrow inspector ({language}) showed more labels than wide inspector.");
                Require(readButton.IsEffectivelyVisible && moreButton.IsEffectivelyVisible,
                    $"Read or More vanished at 288 dip ({language}).");
                Require(AutomationProperties.GetName(readButton) == CommandCatalog.Label("thread.read")
                    && !string.IsNullOrWhiteSpace(ToolTip.GetTip(readButton)?.ToString()),
                    $"Read lost its accessible name or tooltip at 288 dip ({language}).");
                if (language == "en")
                    Program.CaptureWindow(window, "smoke-details-action-row-narrow-en.png");

                // 3. Single retryable thread: error section already owns the retry button, so the row does not duplicate it.
                await SetInspectorWidthAsync(window, workspace, inspector, 520);
                threads.SelectedItems.Clear();
                threads.SelectedItem = synthetic.Threads[0];
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                Require(synthetic.Threads[0].CanRetryMedia, "Retryable fixture row did not project CanRetryMedia.");
                Require(errorSectionRetry.IsEffectivelyVisible && !retryOption.IsEffectivelyVisible,
                    "The single retryable thread did not offer just the error-section Retry action.");
                await CheckMenuAsync(exportExpected: true, retryExpected: false, context: $"wide retryable ({language})");

                // 4. A thread batch offers Check on the row and Retry in More.
                threads.SelectedItems.Clear();
                threads.SelectedItems.Add(synthetic.Threads[0]);
                threads.SelectedItems.Add(synthetic.Threads[1]);
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                Require(checkButton.IsEffectivelyVisible && !retryOption.IsEffectivelyVisible && !errorSectionRetry.IsEffectivelyVisible,
                    "The thread batch did not give Check the primary slot and Retry to More.");
                Require(row.ShownLabels.SequenceEqual([true]), $"The primary Check label did not fit at 520 dip ({language}).");
                await CheckMenuAsync(exportExpected: false, retryExpected: true, context: $"wide multi ({language})");
                if (language == "de")
                    Program.CaptureWindow(window, "smoke-details-action-row-multi-de.png");

                // 5. The board keeps its primary Check label and single-target navigation in More.
                tabs.SelectedIndex = 1;
                boards.SelectedItem = synthetic.Boards[0];
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                Require(checkButton.IsEffectivelyVisible && HasLabel(checkButton),
                    $"The board Check label did not fit at 520 dip ({language}).");
                await CheckMenuAsync(exportExpected: false, retryExpected: false, context: $"wide board ({language})", boardSelection: true);
                tabs.SelectedIndex = 0;
            }

            Console.WriteLine("SMOKE details action row: primary labels at 520/288 dip, single-thread Export, batch Retry in More and labeled board row passed.");
        }
        finally
        {
            moreFlyout.Hide();
            tabs.SelectedIndex = 0;
            threads.SelectedItems.Clear();
            workspace.ColumnDefinitions[2].Width = originalInspectorWidth;
            if (inspector.IsVisible != inspectorWasOpen)
                SmokeActionClick.Execute(window.FindControl<ToggleButton>("DetailsToggleButton")!);
            Texts.SetLanguage(originalLanguage);
            await PresentationChecks.SwitchModeAsync(window, originalMode);
            await WorkViewCaptures.ResizeAsync(window, originalWidth, originalHeight);
        }

        async Task CheckMenuAsync(bool exportExpected, bool retryExpected, string context, bool boardSelection = false)
        {
            moreFlyout.ShowAt(moreButton);
            try
            {
                await Program.WaitUntilAsync(() => moreFlyout.IsOpen, () => "More flyout did not open for " + context);
                await SmokeDispatcher.SettleAsync();
                MenuItem Item(string name) => moreFlyout.Items.OfType<MenuItem>().Single(item => item.Name == name);
                void CheckAction(string name, string command, bool visible)
                {
                    MenuItem item = Item(name);
                    Require(item.IsEffectivelyVisible == visible, name + " visibility drifted for " + context);
                    if (visible)
                        Require(Equals(item.Header, CommandCatalog.Label(command))
                            && AutomationProperties.GetName(item) == CommandCatalog.Label(command),
                            name + " lost its command label or accessible name for " + context);
                }
                void CheckAdaptive(string inlineName, string menuName, string command, bool offered)
                {
                    var inline = window.FindControl<Button>(inlineName)!;
                    MenuItem item = Item(menuName);
                    bool inlineExpected = offered && item.IsEnabled;
                    Require(inline.IsEffectivelyVisible == inlineExpected, $"{inlineName} did not use the available width for {context}.");
                    CheckAction(menuName, command, offered && !inlineExpected);
                    if (inlineExpected)
                        Require(AutomationProperties.GetName(inline) == CommandCatalog.Label(command),
                            $"{inlineName} lost its accessible name for {context}.");
                }
                CheckAction("InspectorHtmlExport", "export.open-html-dialog", exportExpected);
                CheckAdaptive("InspectorGalleryInline", "InspectorGallery", "gallery.open", exportExpected);
                CheckAdaptive("InspectorFolderInline", "InspectorOpenFolderButton", "location.open-folder", exportExpected || boardSelection);
                CheckAdaptive("InspectorBrowserInline", "InspectorOpenBrowserButton", "location.open-source", exportExpected || boardSelection);
                MenuItem retry = Item("InspectorRetryMenu");
                Require((retry.IsEffectivelyVisible && retry.IsEnabled) == retryExpected,
                    "More offered the wrong Retry availability for " + context);
                if (retryExpected)
                    Require(retry.Header is string label && label == AutomationProperties.GetName(retry),
                        "Retry lost its accessible selection label for " + context);
            }
            finally { moreFlyout.Hide(); }
            await Program.WaitUntilAsync(() => !moreFlyout.IsOpen);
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

    private static bool HasLabel(Button button) => button.Content is GalleryToolbarActionContent { ShowLabel: true };

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
