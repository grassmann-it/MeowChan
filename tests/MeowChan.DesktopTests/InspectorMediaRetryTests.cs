using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Persistence;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InspectorMediaRetryTests
{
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
