using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Persistence;
using MeowChan.Interfaces;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InspectorMediaRetryTests
{
    [Theory]
    [InlineData(MediaWorkStatus.Waiting, 503)]
    [InlineData(MediaWorkStatus.Expired, 404)]
    public void RetryIsAvailableBesideTheFailureOutsideIntervention(MediaWorkStatus status, int httpStatus) => Run(fixture =>
    {
        DesktopThreadEntry entry = Thread(1, status: status, targetVolume: "fixture-volume");
        ThreadWorkSnapshot work = entry.Snapshot.Work!;
        entry = entry with { Snapshot = entry.Snapshot with
        {
            Work = work with { Media = [work.Media[0] with { HttpStatus = httpStatus }] }
        } };
        fixture.ShowThreads([entry], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        TabItem problems = fixture.Find<TabItem>("InspectorProblemsTab");
        Assert.True(problems.IsEffectivelyVisible);
        Assert.Same(fixture.Find<TabItem>("InspectorPostTab"), fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
        Button retry = fixture.Find<Button>("InspectorMediaRetryButton");
        Assert.False(retry.IsEffectivelyVisible);
        fixture.SelectInspectorTab("InspectorProblemsTab");
        Assert.Contains(fixture.Find<ListBox>("InspectorProblemList").GetVisualDescendants().OfType<TextBlock>(),
            block => block.IsEffectivelyVisible && block.Text == httpStatus.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(retry.IsEffectivelyVisible && retry.IsEnabled);

        fixture.ShowThreads([Thread(1, status: MediaWorkStatus.Ready, targetVolume: "fixture-volume")], 1);
        fixture.Layout();
        Assert.False(problems.IsEffectivelyVisible);
        Assert.False(retry.IsEffectivelyVisible);
        Assert.Same(fixture.Find<TabItem>("InspectorPostTab"), fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
        return Task.CompletedTask;
    });

    [Fact]
    public void OpeningDetailsForAFailedFirstCheckShowsTheRetryAndUpdatesTheTimeWithinOneMinute() => Run(fixture =>
    {
        DateTimeOffset failedAt = new(2026, 12, 11, 12, 0, 5, TimeSpan.Zero);
        DesktopThreadEntry entry = Thread(1);
        entry = entry with { Snapshot = entry.Snapshot with
        {
            Activity = ThreadActivity.Error,
            Content = new ThreadContentStatus(true, null, null, null, 0),
            LastCheckFailure = new FailureInfo(FailureKind.Network, "Fixture offline"),
            LastCheckAtUtc = failedAt
        } };
        fixture.ShowThreads([entry], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        Assert.Same(fixture.Find<TabItem>("InspectorProblemsTab"), fixture.Find<TabControl>("InspectorPreviewTabs").SelectedItem);
        Assert.False(fixture.Find<TextBlock>("InspectorNextStep").IsEffectivelyVisible);
        ListBox list = fixture.Find<ListBox>("InspectorProblemList");
        string action = Texts.T("command.watch.check");
        Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == action);
        Button check = Assert.Single(list.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, action));
        Assert.True(check.IsEffectivelyEnabled);
        Border card = Assert.Single(list.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("workspace-card"));
        Assert.Contains(check, card.GetVisualDescendants().OfType<Button>());
        var description = card.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => !block.GetVisualAncestors().OfType<Button>().Any()).ToArray();
        Assert.DoesNotContain(description, block => block.Text == action);
        Assert.Contains(description, block => block.Text == Texts.T("detail.infoLastCheck"));
        Assert.Equal(action + " · " + Texts.T("detail.infoLastCheck"), AutomationProperties.GetName(check));
        string previous = Attempt();
        Assert.Contains(failedAt.ToLocalTime().ToString("T", Texts.Culture), previous);

        DateTimeOffset checkedAgain = failedAt.AddSeconds(4);
        fixture.ShowThreads([entry with { Snapshot = entry.Snapshot with { LastCheckAtUtc = checkedAgain } }], 1);
        fixture.Layout();
        Assert.NotEqual(previous, Attempt());
        Assert.Contains(checkedAgain.ToLocalTime().ToString("T", Texts.Culture), Attempt());

        string Attempt() => Assert.Single(list.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Classes.Contains("workspace-meta")).Text!;
        return Task.CompletedTask;
    });

    [Fact]
    public void ProblemRowsRecycleWhenSwitchingInspectorTabs() => Run(fixture =>
    {
        DesktopThreadEntry thread = Thread(1, status: MediaWorkStatus.Expired, targetVolume: "fixture-volume");
        ThreadWorkSnapshot work = thread.Snapshot.Work!;
        thread = thread with { Snapshot = thread.Snapshot with
        {
            Work = work with { Media = [work.Media[0] with { HttpStatus = 404 }] }
        } };
        fixture.ShowThreads([thread], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorProblemsTab");

        ListBox list = fixture.Find<ListBox>("InspectorProblemList");
        var source = list.ItemsSource;
        Assert.Equal(2, list.ItemCount);
        Assert.Single(list.GetVisualDescendants().OfType<VirtualizingStackPanel>());
        Assert.NotNull(list.ContainerFromIndex(0));

        fixture.CallWindow("RefreshWorkspaceInspector");
        Assert.Same(source, list.ItemsSource);

        int cleared = 0;
        list.ContainerClearing += (_, _) => cleared++;
        fixture.SelectInspectorTab("InspectorInfoTab");
        Assert.Null(list.ItemsSource);
        Assert.True(cleared > 0);

        fixture.SelectInspectorTab("InspectorProblemsTab");
        Assert.NotSame(source, list.ItemsSource);
        Assert.Equal(2, list.ItemCount);
        Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), block =>
            block.Classes.Contains("card-title") && block.Text == "404");
        Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "media.png");
        Assert.IsType<Control>(list.ItemTemplate!.Build(null));
        return Task.CompletedTask;
    });

    [Fact]
    public void RetryKeepsTheDisplayedWatchWhileRowsAreUpdatingAndRechecksTheSelection() => Run(fixture =>
    {
        fixture.ShowThreads([Thread(1, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture-volume"),
            Thread(2, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture-volume")], 1, 2);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorProblemsTab");
        Button retry = fixture.Find<Button>("InspectorMediaRetryButton");
        Assert.True(retry.IsEffectivelyVisible && retry.IsEnabled);
        Assert.Equal(Texts.T("detail.problemsRetry") + " (" + CommandCatalog.ShortcutDisplay("watch.retry-media") + ")",
            AutomationProperties.GetName(retry));

        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo applying = typeof(MainWindow).GetField("_sessionRowsApplying", privateInstance)!;
        FieldInfo applied = typeof(MainWindow).GetField("_sessionRowsApplied", privateInstance)!;
        TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        applying.SetValue(fixture.Window, true);
        applied.SetValue(fixture.Window, pending);
        try
        {
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, Assert.Single(fixture.WindowField<HashSet<long>>("_mediaRetryCommands")));
        }
        finally
        {
            applying.SetValue(fixture.Window, false);
            applied.SetValue(fixture.Window, null);
            fixture.Select(2);
            pending.SetResult();
        }

        BooruComponentDispatcher.WaitUntil(() => fixture.WindowField<HashSet<long>>("_mediaRetryCommands").Count == 0,
            "retry released after the projection completed");
        Assert.True(retry.IsEnabled);
        return Task.CompletedTask;
    });

    [Fact]
    public void RetryStaysEnabledThroughSeveralProjectionsAndChangesOnlyWhenEligibilityChanges() => Run(fixture =>
    {
        DesktopThreadEntry blocked = Thread(1, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture-volume");
        fixture.ShowThreads([blocked], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorProblemsTab");
        Button retry = fixture.Find<Button>("InspectorMediaRetryButton");
        Button check = fixture.Find<Button>("InspectorCheckButton");
        Assert.True(retry.IsEffectivelyVisible && retry.IsEnabled && check.IsEnabled);

        var changes = new List<bool>();
        retry.PropertyChanged += (_, e) =>
        {
            if (e.Property == Button.IsEnabledProperty) changes.Add(retry.IsEnabled);
        };
        for (int i = 1; i <= 4; i++)
        {
            fixture.ShowThreads([blocked with { Snapshot = blocked.Snapshot with { Downloads = new(i, 1) } }], 1);
            Assert.True(retry.IsEnabled && check.IsEnabled);
            Assert.Empty(changes);
        }

        fixture.ShowThreads([Thread(1, status: MediaWorkStatus.Succeeded, targetVolume: "fixture-volume")], 1);
        Assert.Equal(new[] { false }, changes);
        Assert.False(retry.IsEnabled);
        Assert.True(check.IsEnabled);
        return Task.CompletedTask;
    });

    [Fact]
    public void NewProblemsKeepPostsSelectedAndTheProblemsTabOpensGroupedFileDetails() => Run(fixture =>
    {
        DesktopThreadEntry healthy = Thread(1, status: MediaWorkStatus.Succeeded, targetVolume: "fixture-volume");
        fixture.ShowThreads([healthy], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorPostTab");

        TabControl tabs = fixture.Find<TabControl>("InspectorPreviewTabs");
        TabItem problems = fixture.Find<TabItem>("InspectorProblemsTab");
        Assert.False(problems.IsEffectivelyVisible);

        ThreadWorkSnapshot work = healthy.Snapshot.Work!;
        DateTimeOffset failedAt = DateTimeOffset.UnixEpoch.AddDays(1);
        MediaWork Failed(string name) => work.Media[0] with
        {
            MediaIdentifier = name, OriginalFileName = name + ".png", Status = MediaWorkStatus.NeedsIntervention,
            FailureReason = MediaWorkFailureReason.ResponseEnded, Attempts = 4, LastAttemptAt = failedAt
        };
        MediaWork[] issues = [Failed("first"), Failed("second"), Failed("third") with { FailureReason = null, HttpStatus = 404 }];
        fixture.ShowThreads([healthy with { Snapshot = healthy.Snapshot with { Work = work with { Media = issues } } }], 1);

        Assert.Same(fixture.Find<TabItem>("InspectorPostTab"), tabs.SelectedItem);
        Assert.True(problems.IsEffectivelyVisible);
        Assert.Equal(Texts.T("detail.problemsTab", 3), AutomationProperties.GetName(problems));
        Assert.Equal("3", fixture.Find<TextBlock>("InspectorProblemsTabCount").Text);
        Assert.Equal(new[] { "InspectorInfoTab", "InspectorProblemsTab", "InspectorPostTab", "InspectorMediaTab" },
            tabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).Select(tab => tab.Name));

        ContextGestures.KeyStroke(fixture.Find<TabItem>("InspectorPostTab"), Key.Left, PhysicalKey.ArrowLeft);
        fixture.Layout();
        Assert.Same(problems, tabs.SelectedItem);
        Assert.True(problems.IsFocused);
        Assert.False(fixture.Find<ScrollViewer>("InspectorInfoBody").IsEffectivelyVisible);
        ListBox list = fixture.Find<ListBox>("InspectorProblemList");
        Assert.Equal(5, list.ItemCount);
        Assert.Single(list.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == Texts.T("work.responseEnded"));
        Assert.Single(list.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "404");
        foreach (string file in new[] { "first.png", "second.png", "third.png" })
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == file);
        Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), block => block.Text ==
            Texts.T("detail.problemAttempts", "4") + " · " + Texts.T("detail.problemTime", TimestampText.Detail(failedAt)));
        Assert.Contains(list.GetVisualDescendants().OfType<Button>(), button =>
            Equals(button.Content, Texts.T("detail.infoRetry")));
        Assert.Equal(Texts.Count("reader.status.failed", 3), fixture.Find<ThreadStatus>("InspectorThreadStatus").Label);

        fixture.ShowThreads([healthy], 1);
        Assert.False(problems.IsEffectivelyVisible);
        Assert.Same(fixture.Find<TabItem>("InspectorPostTab"), tabs.SelectedItem);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task LegacyTargetConfirmationBoundsNativeVolumeProbes()
    {
        using TempDirectory folder = new();
        MediaWork[] journal = Enumerable.Range(0, 12).Select(index => new MediaWork
        {
            ResourceUrl = "https://downloads.invalid/thread/1", Generation = index + 1,
            MediaIdentifier = "media-" + index, DestinationPath = Path.Combine(folder.Path, "root-" + index, "media.bin"),
            DownloadUrl = "https://downloads.invalid/media-" + index, Status = MediaWorkStatus.NeedsIntervention
        }).ToArray();
        int probes = 0;
        int prompts = 0;

        Dictionary<MediaWork, string>? confirmed = await MainWindow.ConfirmRetryTargetsAsync(journal,
            _ => { probes++; return Task.FromResult<string?>("volume"); },
            _ => { prompts++; return Task.FromResult(true); }, () => false, () => journal, journal);

        Assert.Equal(8, probes);
        Assert.Equal(8, prompts);
        Assert.Equal(8, confirmed!.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyTargetConfirmationReachesLaterFoldersWhenTheFirstPageIsUnavailableOrDeclined(bool firstPageAvailable)
    {
        using TempDirectory folder = new();
        MediaWork[] journal = Enumerable.Range(0, 12).Select(index => new MediaWork
        {
            ResourceUrl = "https://downloads.invalid/thread/1", Generation = 1,
            MediaIdentifier = "media-" + index, DestinationPath = Path.Combine(folder.Path, $"root-{index:D2}", "media.bin"),
            DownloadUrl = "https://downloads.invalid/media-" + index, Status = MediaWorkStatus.NeedsIntervention
        }).ToArray();
        string[] directories = journal.Select(media => Path.GetDirectoryName(media.DestinationPath)!).ToArray();
        var cursor = new MainWindow.RetryTargetProbeCursor();
        List<string> probed = new();
        List<string> prompted = new();

        Task<Dictionary<MediaWork, string>?> ConfirmPageAsync() => MainWindow.ConfirmRetryTargetsAsync(journal,
            path => { probed.Add(path); return Task.FromResult<string?>(firstPageAvailable || path == directories[8] ? "volume" : null); },
            path => { prompted.Add(path); return Task.FromResult(path == directories[8]); },
            () => false, () => journal, journal, cursor);

        Assert.Empty((await ConfirmPageAsync())!);
        Assert.Equal(directories[..8], probed);
        Assert.Equal(firstPageAvailable ? directories[..8] : Array.Empty<string>(), prompted);
        probed.Clear();
        prompted.Clear();

        var confirmed = Assert.Single((await ConfirmPageAsync())!);
        Assert.Equal(journal[8], confirmed.Key);
        Assert.Equal("volume", confirmed.Value);
        Assert.Equal(directories[8..], probed);
        probed.Clear();

        Assert.Empty((await ConfirmPageAsync())!);
        Assert.Equal(directories[..8], probed);
    }

    [Fact]
    public async Task LegacyTargetConfirmationRejectsAChangedJournalRevision()
    {
        using TempDirectory folder = new();
        MediaWork original = new()
        {
            ResourceUrl = "https://downloads.invalid/thread/1", Generation = 1, MediaIdentifier = "media",
            DestinationPath = Path.Combine(folder.Path, "media.bin"), DownloadUrl = "https://downloads.invalid/media",
            Status = MediaWorkStatus.NeedsIntervention
        };
        MediaWork[] current = [original];

        Dictionary<MediaWork, string>? confirmed = await MainWindow.ConfirmRetryTargetsAsync([original],
            _ => Task.FromResult<string?>("volume"),
            _ => { current = [original with { Generation = 2 }]; return Task.FromResult(true); },
            () => false, () => current, [original]);

        Assert.Null(confirmed);
    }
}
