using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Persistence;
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

        SelectableTextBlock error = fixture.Find<SelectableTextBlock>("InspectorError");
        Button retry = fixture.Find<Button>("InspectorMediaRetryButton");
        Assert.True(error.IsEffectivelyVisible);
        Assert.Contains(httpStatus.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Text);
        Assert.True(retry.IsEffectivelyVisible && retry.IsEnabled);

        fixture.ShowThreads([Thread(1, status: MediaWorkStatus.Ready, targetVolume: "fixture-volume")], 1);
        fixture.Layout();
        Assert.False(error.IsEffectivelyVisible);
        Assert.False(retry.IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public void RetryKeepsTheDisplayedWatchWhileRowsAreUpdatingAndRechecksTheSelection() => Run(fixture =>
    {
        fixture.ShowThreads([Thread(1, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture-volume"),
            Thread(2, status: MediaWorkStatus.NeedsIntervention, targetVolume: "fixture-volume")], 1, 2);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();
        Button retry = fixture.Find<Button>("InspectorMediaRetryButton");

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
        fixture.Layout();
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
