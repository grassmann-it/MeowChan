using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

/// <summary>
/// INT-R10 native acceptance for the Downloads inspector action row (<see cref="ActionLabelRow"/>):
/// primary action labels spend the remaining width from left to right, skipping labels that do not fit,
/// and the actions available in More for single and multiple selections.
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
        Button folderButton = window.FindControl<Button>("InspectorFolderAction")!;
        Button browserButton = window.FindControl<Button>("InspectorBrowserAction")!;
        Button retryOption = window.FindControl<Button>("InspectorRetryAction")!;
        Button moreButton = window.FindControl<Button>("InspectorMoreActions")!;
        Button problemsRetry = window.FindControl<Button>("InspectorMediaRetryButton")!;
        MenuFlyout moreFlyout = moreButton.Flyout as MenuFlyout
            ?? throw new InvalidOperationException("InspectorMoreActions does not carry a MenuFlyout.");

        TabControl inspectorTabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
        TabItem originalInspectorTab = (TabItem)inspectorTabs.SelectedItem!;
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

            inspectorTabs.SelectedItem = window.FindControl<TabItem>("InspectorPostTab");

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
                Require(checkButton.IsEffectivelyVisible
                    && folderButton.IsEffectivelyVisible && browserButton.IsEffectivelyVisible && !retryOption.IsEffectivelyVisible,
                    "The captured thread did not keep its four primary actions visible.");
                IReadOnlyList<bool> wideLabels = row.ShownLabels;
                Require(wideLabels.Count == 4 && wideLabels[0],
                    $"The four wide actions did not retain the Read label ({language}, {row.Bounds.Width:0.#} DIP, "
                    + $"labels: {string.Join(", ", wideLabels)}).");
                RequireLabelFit(row, $"wide single thread ({language})");
                await CheckMenuAsync(exportExpected: true, retryExpected: false, context: $"wide single ({language})");
                if (language == "en")
                    Program.CaptureWindow(window, "smoke-details-action-row-wide-en.png");

                // 2. Narrowing the inspector preserves the primary action and its accessible label.
                await SetInspectorWidthAsync(window, workspace, inspector, 288);
                await SmokeDispatcher.SettleAsync(2);

                IReadOnlyList<bool> narrowLabels = row.ShownLabels;
                Require(narrowLabels.Count == wideLabels.Count, "Narrowing the inspector changed which primary action is offered.");
                RequireLabelFit(row, $"narrow single thread ({language})");
                Require(narrowLabels.Count(shown => shown) <= wideLabels.Count(shown => shown),
                    $"Narrow inspector ({language}) showed more labels than wide inspector.");
                Require(readButton.IsEffectivelyVisible && moreButton.IsEffectivelyVisible,
                    $"Read or More vanished at 288 dip ({language}).");
                Require(AutomationProperties.GetName(readButton) == CommandCatalog.Label("thread.read")
                    && !string.IsNullOrWhiteSpace(ToolTip.GetTip(readButton)?.ToString()),
                    $"Read lost its accessible name or tooltip at 288 dip ({language}).");
                if (language == "en")
                    Program.CaptureWindow(window, "smoke-details-action-row-narrow-en.png");

                // 3. The Problems tab owns the retry button for a thread with media failures.
                await SetInspectorWidthAsync(window, workspace, inspector, 520);
                threads.SelectedItems.Clear();
                threads.SelectedItem = synthetic.Threads[0];
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                Require(synthetic.Threads[0].CanRetryMedia, "Retryable fixture row did not project CanRetryMedia.");
                TabItem problemsTab = window.FindControl<TabItem>("InspectorProblemsTab")!;
                TabControl previewTabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
                Require(problemsTab.IsEffectivelyVisible && !problemsRetry.IsEffectivelyVisible,
                    "The retryable thread did not show the Problems tab.");
                previewTabs.SelectedItem = problemsTab;
                Require(problemsTab.Focus(), "The Problems tab could not take focus.");
                await SmokeDispatcher.SettleAsync(2);
                Require(problemsRetry.IsEffectivelyVisible && !retryOption.IsEffectivelyVisible,
                    "The single retryable thread did not offer the Retry action on the Problems tab.");
                await CheckMenuAsync(exportExpected: true, retryExpected: false, context: $"wide retryable ({language})");

                // 4. A thread batch offers Check on the row and Retry in More.
                threads.SelectedItems.Clear();
                threads.SelectedItems.Add(synthetic.Threads[0]);
                threads.SelectedItems.Add(synthetic.Threads[1]);
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                Require(checkButton.IsEffectivelyVisible && !retryOption.IsEffectivelyVisible && !problemsRetry.IsEffectivelyVisible,
                    "The thread batch did not give Check the primary slot and Retry to More.");
                Require(row.ShownLabels.SequenceEqual([true]), $"The Check label did not fit at 520 dip ({language}).");
                await CheckMenuAsync(exportExpected: false, retryExpected: true, context: $"wide multi ({language})");
                if (language == "de")
                    Program.CaptureWindow(window, "smoke-details-action-row-multi-de.png");

                // 5. The board keeps its Check label and single-target navigation in the row.
                tabs.SelectedIndex = 1;
                boards.SelectedItem = synthetic.Boards[0];
                await SmokeDispatcher.SettleAsync(2);
                window.UpdateLayout();
                IReadOnlyList<bool> boardLabels = row.ShownLabels;
                Require(checkButton.IsEffectivelyVisible && folderButton.IsEffectivelyVisible && browserButton.IsEffectivelyVisible
                    && boardLabels.SequenceEqual([true, true, true]), $"The three board actions did not fit at 520 dip ({language}).");
                await CheckMenuAsync(exportExpected: false, retryExpected: false, context: $"wide board ({language})");
                tabs.SelectedIndex = 0;
            }

            Console.WriteLine("SMOKE details action row: primary labels at 520/288 dip, single-thread Export, batch Retry in More and labeled board row passed.");
        }
        finally
        {
            moreFlyout.Hide();
            inspectorTabs.SelectedItem = originalInspectorTab;
            tabs.SelectedIndex = 0;
            threads.SelectedItems.Clear();
            workspace.ColumnDefinitions[2].Width = originalInspectorWidth;
            if (inspector.IsVisible != inspectorWasOpen)
                SmokeActionClick.Execute(window.FindControl<ToggleButton>("DetailsToggleButton")!);
            Texts.SetLanguage(originalLanguage);
            await PresentationChecks.SwitchModeAsync(window, originalMode);
            await WorkViewCaptures.ResizeAsync(window, originalWidth, originalHeight);
        }

        async Task CheckMenuAsync(bool exportExpected, bool retryExpected, string context)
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
                Require(!moreFlyout.Items.OfType<MenuItem>().Any(item => CommandBindings.ActionId(item) == "session.pause"),
                    "More offered the global pause for " + context);
                CheckAction("InspectorHtmlExport", "export.open-html-dialog", exportExpected);
                CheckAction("InspectorGallery", "gallery.open", exportExpected);
                CheckAction("InspectorOpenFolderButton", "location.open-folder", false);
                CheckAction("InspectorOpenBrowserButton", "location.open-source", false);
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

    private static void RequireLabelFit(ActionLabelRow row, string context)
    {
        Control[] actions = row.Children.Where(child => child.IsVisible).ToArray();
        GalleryToolbarActionContent[] labels = actions.SelectMany(action => action.GetVisualDescendants())
            .OfType<GalleryToolbarActionContent>().ToArray();
        Require(labels.Select(label => label.ShowLabel).SequenceEqual(row.ShownLabels),
            $"The measured labels do not match the hosted action row ({context}).");
        double used = actions.Sum(action => action.DesiredSize.Width) + ActionLabelRow.ItemGap * (actions.Length - 1);
        Require(used <= row.Bounds.Width + 1, $"The actions exceed their row ({context}): {used} > {row.Bounds.Width}.");
        double remaining = row.Bounds.Width - used + labels.Where(label => label.ShowLabel).Sum(label => label.LabelWidth);
        foreach (GalleryToolbarActionContent label in labels)
        {
            double cost = label.LabelWidth;
            Require(label.ShowLabel ? cost <= remaining + 1 : cost >= remaining - 1,
                $"Wrong label fit for '{label.Text}' ({context}): shown={label.ShowLabel}, cost={cost}, remaining={remaining}.");
            if (label.ShowLabel) remaining -= cost;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
