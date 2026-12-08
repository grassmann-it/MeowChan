using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

/// <summary>Exercises the actual desktop command against a stale passive watch, without network work.</summary>
internal static class MediaRetryChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        await CheckAsync(window, MediaWorkStatus.Waiting, 503, long.MaxValue - 51);
        await CheckAsync(window, MediaWorkStatus.NeedsIntervention, 404, long.MaxValue - 50);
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
        bool wasOpen = inspector.IsVisible;
        try
        {
            // The fixture published through the real immutable source/search transaction.
            await Program.WaitUntilAsync(() => window.VisibleThreads.Contains(row)
                && grid.CollectionView.Cast<ThreadRow>().Contains(row));
            grid.SelectedItem = row;
            await Program.WaitUntilAsync(() => ReferenceEquals(grid.SelectedItem, row) && grid.SelectedItems.Contains(row));
            if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            foreach (string selectedLanguage in new[] { "en", "de" })
            {
                Texts.SetLanguage(selectedLanguage);
                // The fixture is intentionally not a provider watch: the host must return stale safely.
                await synthetic.WaitForAppliedAsync();
                TabItem problemsTab = window.FindControl<TabItem>("InspectorProblemsTab")!;
                await Program.WaitUntilAsync(() => problemsTab.IsEffectivelyVisible);
                window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = problemsTab;
                if (!problemsTab.Focus())
                    throw new InvalidOperationException($"The Problems tab could not take focus (focusable={problemsTab.Focusable}, enabled={problemsTab.IsEffectivelyEnabled}, visible={problemsTab.IsEffectivelyVisible}, activeWindow={window.IsActive}).");
                Button retry = window.FindControl<Button>("InspectorMediaRetryButton")!;
                await Program.WaitUntilAsync(() => retry.IsEffectivelyVisible && retry.IsEnabled);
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
                var enabledChanges = new List<bool>();
                void RecordChange(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs args)
                {
                    if (args.Property == Button.IsEnabledProperty) enabledChanges.Add(retry.IsEnabled);
                }
                retry.PropertyChanged += RecordChange;
                try
                {
                    for (int i = 1; i <= 3; i++)
                        await synthetic.UpdateAsync(entry with { Snapshot = entry.Snapshot with { Work = work, Downloads = new(i, 1) } });
                    if (!retry.IsEnabled || enabledChanges.Count != 0)
                        throw new InvalidOperationException("Progress-only projections toggled Retry missing media.");
                }
                finally { retry.PropertyChanged -= RecordChange; }
                SmokeActionClick.Execute(retry);
                NotificationCard? notice = null;
                await Program.WaitUntilAsync(() => retry.IsEnabled && (notice = window.GetVisualDescendants().OfType<NotificationCard>()
                    .FirstOrDefault(card => card.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == Texts.T("work.retryNoneUnavailable")))) is not null);
                notice!.Close();
                await Program.WaitUntilAsync(() => !window.GetVisualDescendants().Contains(notice));
                if (!row.Progress.Contains(cause, StringComparison.Ordinal) || row.Completion != 0)
                    throw new InvalidOperationException("Missing media was shown as successfully saved.");
            }
        }
        finally
        {
            Texts.SetLanguage(language);
            if (!wasOpen && inspector.IsVisible)
                SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
            await synthetic.DisposeAsync();
        }
    }
}
