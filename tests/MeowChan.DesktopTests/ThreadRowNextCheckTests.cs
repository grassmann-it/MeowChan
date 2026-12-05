using System.Collections.ObjectModel;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

/// <summary>P53-PERF-3 #9: the row counts down to the next automatic check without new snapshots.</summary>
[Collection("Avalonia global state")]
public sealed class ThreadRowNextCheckTests
{
    // A day ahead of the wall clock the row uses for its own first text, so the first refresh always changes it.
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow.AddDays(1);

    [Fact]
    public void AWaitingWatchShowsSecondsThenMinutesAndOnlyRaisesWhenTheTextChanges()
    {
        string language = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using ThreadRow row = new(new DesktopThreadEntry(1, Snapshot(ThreadActivity.Finished, Now.AddSeconds(42)), "Offline fixture", "/g/"));
            List<string?> changes = new();
            row.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

            Assert.True(row.RefreshNextCheck(Now));
            Assert.Equal(Texts.T("thread.nextCheckSeconds", 42), row.NextCheckText);
            Assert.EndsWith(row.NextCheckText, row.StatusTip);
            Assert.Equal(new[] { nameof(ThreadRow.NextCheckText), nameof(ThreadRow.StatusTip) }, changes);
            changes.Clear();
            Assert.False(row.RefreshNextCheck(Now));
            Assert.Empty(changes);

            row.UpdateSnapshot(new DesktopThreadEntry(1, Snapshot(ThreadActivity.Finished, Now.AddMinutes(6)), "Offline fixture", "/g/"));
            row.RefreshNextCheck(Now);
            Assert.Equal(Texts.T("thread.nextCheckMinutes", 6), row.NextCheckText);
        }
        finally { Texts.SetLanguage(language); }
    }

    [Theory]
    [InlineData(ThreadActivity.Checking, false)]
    [InlineData(ThreadActivity.Finished, true)]
    public void CheckingPausedOrUnscheduledWatchesShowNoCountdown(ThreadActivity activity, bool paused)
    {
        Assert.Empty(ThreadRow.FormatNextCheck(Snapshot(activity, Now.AddSeconds(30)), paused, Now));
        Assert.Empty(ThreadRow.FormatNextCheck(Snapshot(ThreadActivity.Finished, null), paused: false, Now));
        Assert.NotEmpty(ThreadRow.FormatNextCheck(Snapshot(ThreadActivity.Finished, Now.AddSeconds(-3)), paused: false, Now));
    }

    private static ThreadSnapshot Snapshot(ThreadActivity activity, DateTimeOffset? next) => new(new("fixture", "g", "1"),
        "https://fixture.invalid/g/thread/1", "Thread", "/fixture", activity, ThreadSourceState.Active, null, 1, 1,
        new ReadOnlyDictionary<string, FailureInfo>(new Dictionary<string, FailureInfo>()), null, new DownloadCounts(0, 0))
    { NextCheckAtUtc = next };
}
