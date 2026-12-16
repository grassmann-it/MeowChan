using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

/// <summary>Exercises the actual desktop command against a stale passive watch, without network work.</summary>
internal static class MediaRetryChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        try
        {
            await CheckAsync(window, MediaWorkStatus.Waiting, 503, long.MaxValue - 51);
            await CheckAsync(window, MediaWorkStatus.NeedsIntervention, 404, long.MaxValue - 50);
        }
        finally
        {
            WorkspaceBanner? banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner");
            Button? dismiss = window.FindControl<Button>("ShellFeedbackDismissButton");
            while (banner is { IsVisible: true } && dismiss != null)
                SmokeActionClick.Execute(dismiss);
        }
        Console.WriteLine("SMOKE media retry: EN/DE errors, direct retry for Waiting and NeedsIntervention, and stale-watch protection passed.");
    }

    private static async Task CheckAsync(MainWindow window, MediaWorkStatus status, int httpStatus, long watchId)
    {
        DesktopThreadEntry entry = SnapshotFixtures.Thread(watchId, "123", "Media pause fixture");
        string volume = DownloadVolumeIdentity.Read(entry.Snapshot.DownloadDirectory)
            ?? throw new InvalidOperationException("The private retry fixture has no identifiable download volume.");
        DateTimeOffset due = DateTimeOffset.UtcNow.AddMinutes(15);
        ThreadWorkSnapshot work = new(entry.Snapshot.Url, WorkIntent.Watching, ThreadSourceStateValue.Active, null, false,
            new[] { new MediaWork { ResourceUrl = entry.Snapshot.Url, Generation = 1, MediaIdentifier = "fixture",
                DestinationPath = Path.Combine(entry.Snapshot.DownloadDirectory, "fixture.jpg"), TargetVolume = volume,
                DownloadUrl = "https://fixture.invalid/media.jpg", OriginalFileName = "fixture.jpg",
                Status = status, HttpStatus = httpStatus, Attempts = 1, DueAt = due } });
        await using SyntheticShellRows synthetic = await SyntheticShellRows.CreateAsync(window,
            [entry with { Snapshot = entry.Snapshot with { Work = work } }]);
        ThreadRow row = synthetic.Threads[0];
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        string language = Texts.Language;
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        Border previewHeader = window.FindControl<Border>("InspectorPreviewHeader")!;
        TabControl tabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
        TabItem problemsTab = window.FindControl<TabItem>("InspectorProblemsTab")!;
        Button retry = window.FindControl<Button>("InspectorMediaRetryButton")!;
        Button collapse = window.FindControl<Button>("DownloadsDetailsCollapse")!;
        Button fullscreen = window.FindControl<Button>("DownloadsDetailsFull")!;
        bool wasOpen = inspector.IsVisible;
        bool openedFull = false;
        using MediaNativeInput native = new(window);
        try
        {
            // The fixture published through the real immutable source/search transaction.
            await Program.WaitUntilAsync(() => window.VisibleThreads.Contains(row)
                && grid.CollectionView.Cast<ThreadRow>().Contains(row));
            grid.SelectedItem = row;
            await Program.WaitUntilAsync(() => ReferenceEquals(grid.SelectedItem, row) && grid.SelectedItems.Contains(row));
            if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            await Program.WaitUntilAsync(() => IsPresented(previewHeader) || IsCollapsed(), Details);
            if (IsCollapsed())
            {
                // Open the configured bar temporarily through its full-height action.
                await native.ClickButtonAsync(fullscreen);
                openedFull = true;
            }
            await Program.WaitUntilAsync(() => IsPresented(problemsTab) && tabs.IsVisualAncestorOf(problemsTab), Details);
            Console.WriteLine($"SMOKE Problems header before activation ({status}): {Details()}");
            await native.ClickAsync(problemsTab);
            if (!ReferenceEquals(tabs.SelectedItem, problemsTab))
                throw new InvalidOperationException($"Native click did not select the Problems header. {Details()}");
            if (!problemsTab.IsFocused || !ReferenceEquals(window.FocusManager?.GetFocusedElement(), problemsTab))
                throw new InvalidOperationException($"The selected Problems header did not take native focus. {Details()}");

            foreach (string selectedLanguage in new[] { "en", "de" })
            {
                Texts.SetLanguage(selectedLanguage);
                // The fixture is intentionally not a provider watch: the host must return stale safely.
                await synthetic.WaitForAppliedAsync();
                string retryLabel = Texts.T("detail.problemsRetry");
                if (CommandCatalog.ShortcutDisplay("watch.retry-media") is { Length: > 0 } gesture)
                    retryLabel += " (" + gesture + ")";
                await Program.WaitUntilAsync(() => IsPresented(retry) && retry.IsEffectivelyEnabled
                    && AutomationProperties.GetName(problemsTab) == Texts.T("detail.problemsTab", 1)
                    && AutomationProperties.GetName(retry) == retryLabel, Details);
                CheckSelection();
                ListBox problems = window.FindControl<ListBox>("InspectorProblemList")!;
                string cause = httpStatus.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await Program.WaitUntilAsync(() =>
                {
                    var visibleText = problems.GetVisualDescendants().OfType<TextBlock>()
                        .Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
                    return visibleText.Contains(cause) && visibleText.Contains("fixture.jpg");
                }, () => $"Problems list {problems.Bounds} has {problems.ItemCount} entries; expected HTTP {cause} and fixture.jpg");
                if (window.FindControl<Button>("InspectorCheckButton")!.IsEnabled)
                    throw new InvalidOperationException("A passive fixture unexpectedly enabled source checking.");
                if (!problemsTab.Focus(NavigationMethod.Tab) || !problemsTab.IsFocused)
                    throw new InvalidOperationException($"The localized Problems header could not take keyboard focus. {Details()}");
                List<string> focusPath = [FocusName()];
                HashSet<IInputElement> visited = new(ReferenceEqualityComparer.Instance);
                for (int step = 0; step < 32 && !retry.IsFocused; step++)
                {
                    if (window.FocusManager?.GetFocusedElement() is not { } focus || !visited.Add(focus)) break;
                    await native.KeyAsync(MediaNativeInput.Tab);
                    focusPath.Add(FocusName());
                }
                if (!retry.IsFocused)
                    throw new InvalidOperationException($"Native Tab did not reach Retry ({string.Join(" → ", focusPath)}). {Details()}");
                CheckSelection();

                var enabledChanges = new List<bool>();
                void RecordChange(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs args)
                {
                    if (args.Property == Button.IsEnabledProperty) enabledChanges.Add(retry.IsEnabled);
                }
                retry.PropertyChanged += RecordChange;
                try
                {
                    for (int i = 1; i <= 3; i++)
                    {
                        await synthetic.UpdateAsync(entry with { Snapshot = entry.Snapshot with { Work = work, Downloads = new(i, 1) } });
                        CheckSelection();
                        if (!retry.IsFocused || !retry.IsEffectivelyEnabled || enabledChanges.Count != 0)
                            throw new InvalidOperationException($"Progress update {i} disturbed the focused Retry action. {Details()}");
                    }
                }
                finally { retry.PropertyChanged -= RecordChange; }

                Console.WriteLine($"SMOKE Problems and Retry ({selectedLanguage}, {status}): {Details()}");
                await native.KeyAsync(MediaNativeInput.Space);
                string expectedNotice = Texts.T("work.retryNoneUnavailable");
                WorkspaceBanner banner = window.FindControl<WorkspaceBanner>("ShellActionErrorBanner")!;
                TextBlock bannerText = window.FindControl<TextBlock>("ShellActionError")!;
                await Program.WaitUntilAsync(() => retry.IsEnabled && banner.IsEffectivelyVisible
                    && bannerText.Text?.StartsWith(expectedNotice, StringComparison.Ordinal) == true,
                    () => $"Space on Retry did not report the stale watch and restore Retry. {Details()}");
                if (window.GetVisualDescendants().OfType<NotificationCard>().Any(card => !card.IsClosing && !card.IsClosed
                    && card.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == expectedNotice)))
                    throw new InvalidOperationException("The stale-watch warning was duplicated as a toast in addition to the shell banner.");
                if (!row.Progress.Contains(cause, StringComparison.Ordinal) || row.Completion != 0)
                    throw new InvalidOperationException("Missing media was shown as successfully saved.");
            }
        }
        finally
        {
            if (openedFull) SmokeActionClick.Execute(fullscreen);
            Texts.SetLanguage(language);
            if (!wasOpen && inspector.IsVisible)
                SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            await synthetic.DisposeAsync();
        }

        bool IsPresented(Control control) => ReferenceEquals(TopLevel.GetTopLevel(control), window)
            && control.IsEffectivelyVisible && control.IsArrangeValid && control.Bounds is { Width: > 0, Height: > 0 };

        bool IsCollapsed() => IsPresented(collapse) && AutomationProperties.GetName(collapse) == Texts.T("detail.dock.expand");

        string FocusName() => window.FocusManager?.GetFocusedElement() is Control control
            ? control.Name ?? control.GetType().Name : "<no focus>";

        string Details() => $"Dock={inspector.GetVisualParent()?.Name}, header={previewHeader.Bounds}, "
            + $"tab={problemsTab.Bounds} visible={problemsTab.IsEffectivelyVisible} focusable={problemsTab.Focusable} "
            + $"enabled={problemsTab.IsEffectivelyEnabled} name='{AutomationProperties.GetName(problemsTab)}', "
            + $"selected={(tabs.SelectedItem as TabItem)?.Name}, focus={FocusName()}, windowActive={window.IsActive}, "
            + $"Retry host={retry.GetVisualParent()?.Name} bounds={retry.Bounds} enabled={retry.IsEffectivelyEnabled} "
            + $"name='{AutomationProperties.GetName(retry)}'.";

        void CheckSelection()
        {
            if (!ReferenceEquals(grid.SelectedItem, row) || grid.SelectedItems.Count != 1 || !ReferenceEquals(tabs.SelectedItem, problemsTab))
                throw new InvalidOperationException($"The active thread or Problems tab changed. {Details()}");
        }
    }
}
