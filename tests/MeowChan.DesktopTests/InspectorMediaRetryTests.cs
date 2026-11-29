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
    [Fact]
    public void RetryKeepsTheDisplayedWatchWhileRowsAreUpdatingAndRechecksTheSelection() => Run(fixture =>
    {
        fixture.ShowThreads([Thread(1, status: MediaWorkStatus.NeedsIntervention), Thread(2, status: MediaWorkStatus.NeedsIntervention)], 1, 2);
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
        DesktopThreadEntry blocked = Thread(1, status: MediaWorkStatus.NeedsIntervention);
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

        fixture.ShowThreads([Thread(1, status: MediaWorkStatus.Succeeded)], 1);
        Assert.Equal(new[] { false }, changes);
        Assert.False(retry.IsEnabled);
        Assert.True(check.IsEnabled);
        return Task.CompletedTask;
    });
}
