using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Labs.Notifications;
using Avalonia.Media.Imaging;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Legal;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SystemNotificationsTests : IDisposable
{
    public SystemNotificationsTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    /// <summary>All three event kinds switched on; the shipped defaults are off, so tests opt in explicitly.</summary>
    private static readonly SystemNotificationSettings AllOn = SystemNotificationSettings.Default with
    {
        NotifyDownloads = true,
        NotifyImports = true,
        NotifyExports = true
    };

    // ---- Schedule / Quiet Hours ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("00:00", 0, 0, "00:00")]
    [InlineData("7:05", 7, 5, "07:05")]
    [InlineData("07:00", 7, 0, "07:00")]
    [InlineData("22:30", 22, 30, "22:30")]
    [InlineData(" 23:59 ", 23, 59, "23:59")]
    public void QuietHoursTimeParserAcceptsAndNormalizesValid24HourTimes(string input, int hour, int minute, string formatted)
    {
        Assert.True(SystemNotificationSchedule.TryParseTime(input, out TimeOnly parsed));
        Assert.Equal(new TimeOnly(hour, minute), parsed);
        Assert.Equal(formatted, SystemNotificationSchedule.FormatTime(parsed));
        Assert.Equal(formatted, SystemNotificationSchedule.NormalizeTime(input, "22:00"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("24:00")]
    [InlineData("25:10")]
    [InlineData("12:60")]
    [InlineData("12:5")]
    [InlineData("-01:00")]
    [InlineData("+07:00")]
    [InlineData("22:00:00")]
    [InlineData("10pm")]
    [InlineData("meowchan-reset-probe")]
    public void QuietHoursTimeParserRejectsMalformedValues(string? input)
    {
        Assert.False(SystemNotificationSchedule.TryParseTime(input, out _));
        Assert.Equal("22:00", SystemNotificationSchedule.NormalizeTime(input, "22:00"));
    }

    [Theory]
    // Overnight window: 22:00–07:00
    [InlineData("21:59", "22:00", "07:00", false)]
    [InlineData("22:00", "22:00", "07:00", true)]
    [InlineData("23:30", "22:00", "07:00", true)]
    [InlineData("00:00", "22:00", "07:00", true)]
    [InlineData("06:59", "22:00", "07:00", true)]
    [InlineData("07:00", "22:00", "07:00", false)]
    [InlineData("12:00", "22:00", "07:00", false)]
    // Daytime window: 13:00–15:30
    [InlineData("12:59", "13:00", "15:30", false)]
    [InlineData("13:00", "13:00", "15:30", true)]
    [InlineData("14:15", "13:00", "15:30", true)]
    [InlineData("15:29", "13:00", "15:30", true)]
    [InlineData("15:30", "13:00", "15:30", false)]
    // Equal start and end disable quiet suppression
    [InlineData("22:00", "22:00", "22:00", false)]
    [InlineData("00:00", "00:00", "00:00", false)]
    public void QuietHoursEvaluatesDaytimeOvernightAndBoundaryIntervals(string current, string start, string end, bool expected)
    {
        Assert.True(SystemNotificationSchedule.TryParseTime(current, out TimeOnly now));
        Assert.True(SystemNotificationSchedule.TryParseTime(start, out TimeOnly begin));
        Assert.True(SystemNotificationSchedule.TryParseTime(end, out TimeOnly finish));
        Assert.Equal(expected, SystemNotificationSchedule.IsQuietTime(now, begin, finish));
    }

    // ---- Coordinator policy: foreground, toggles, quiet hours, rate limit, fallback, activation ------------------

    [Fact]
    public void ForegroundWindowSuppressesDeliveryWithoutQueueingAndTheSwitchLiftsTheRule()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 12, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        List<SystemNotificationRequest> fallbacks = [];
        bool foreground = true;
        SystemNotificationSettings settings = AllOn;

        using SystemNotificationCoordinator coordinator = new(
            backend, () => settings, () => foreground,
            request => { fallbacks.Add(request); return true; }, clock);

        SystemNotificationRequest sample = new(SystemNotificationKind.Export, "Export complete", "Posts: 3");
        Assert.Equal(SystemNotificationDelivery.SuppressedForeground, coordinator.Notify(sample));
        Assert.Empty(backend.Shown);
        Assert.Empty(fallbacks);
        Assert.Equal(0, coordinator.PendingEvents);

        // Moving to the background delivers at once: the suppressed call neither queued nor started the interval.
        foreground = false;
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(sample));
        Assert.Single(backend.Shown);
        Assert.Empty(fallbacks);

        // With the background-only rule off, a window in the foreground no longer silences (the interval still applies).
        clock.Advance(TimeSpan.FromMinutes(10));
        foreground = true;
        settings = AllOn with { OnlyWhenInBackground = false };
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(sample));
        Assert.Equal(2, backend.Shown.Count);
    }

    [Fact]
    public void ShippedDefaultsKeepEveryEventKindOffAndTheBackgroundRuleOn()
    {
        SystemNotificationSettings defaults = SystemNotificationSettings.Default;
        foreach (SystemNotificationKind kind in Enum.GetValues<SystemNotificationKind>())
            Assert.False(defaults.IsEnabled(kind), kind.ToString());
        Assert.True(defaults.OnlyWhenInBackground);
        Assert.Equal(10, defaults.MinIntervalMinutes);
        Assert.Equal(TimeSpan.FromMinutes(10), defaults.MinInterval);

        using FakeBackend backend = new() { IsAvailable = true };
        using SystemNotificationCoordinator coordinator = new(backend, () => defaults, () => false, _ => true);
        foreach (SystemNotificationKind kind in Enum.GetValues<SystemNotificationKind>())
            Assert.Equal(SystemNotificationDelivery.SuppressedDisabled, coordinator.Notify(new(kind, "Title", "Body")));
        Assert.Empty(backend.Shown);
    }

    [Theory]
    [InlineData(nameof(SystemNotificationKind.Download), false, true, true)]
    [InlineData(nameof(SystemNotificationKind.Import), true, false, true)]
    [InlineData(nameof(SystemNotificationKind.Export), true, true, false)]
    public void PerEventSwitchesIndependentlyDisableMatchingEventKind(
        string disabledKindName, bool downloads, bool imports, bool exports)
    {
        SystemNotificationKind disabledKind = Enum.Parse<SystemNotificationKind>(disabledKindName);
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 12, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        SystemNotificationSettings settings = SystemNotificationSettings.Default with
        {
            NotifyDownloads = downloads,
            NotifyImports = imports,
            NotifyExports = exports
        };

        foreach (SystemNotificationKind kind in Enum.GetValues<SystemNotificationKind>())
        {
            // A fresh coordinator per kind keeps the minimum interval out of this check.
            using SystemNotificationCoordinator coordinator = new(
                backend, () => settings, () => false, _ => true, clock);
            SystemNotificationDelivery result = coordinator.Notify(new(kind, "Title", "Body"));
            Assert.Equal(
                kind == disabledKind ? SystemNotificationDelivery.SuppressedDisabled : SystemNotificationDelivery.DeliveredNative,
                result);
        }
        Assert.Equal(2, backend.Shown.Count);
        Assert.DoesNotContain(backend.Shown, request => request.Kind == disabledKind);
    }

    [Fact]
    public void QuietHoursSuppressesDuringConfiguredWindowAndResumesAfterEnd()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 22, 30, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        SystemNotificationSettings settings = AllOn with
        {
            QuietHoursEnabled = true,
            QuietHoursStart = "22:00",
            QuietHoursEnd = "07:00"
        };

        using SystemNotificationCoordinator coordinator = new(
            backend, () => settings, () => false, _ => true, clock);

        SystemNotificationRequest req = new(SystemNotificationKind.Export, "Export complete", "Files: 4");
        Assert.Equal(SystemNotificationDelivery.SuppressedQuietHours, coordinator.Notify(req));
        Assert.Empty(backend.Shown);

        // Advance to 06:59 (still quiet).
        clock.Advance(TimeSpan.FromHours(8) + TimeSpan.FromMinutes(29));
        Assert.Equal(SystemNotificationDelivery.SuppressedQuietHours, coordinator.Notify(req));
        Assert.Empty(backend.Shown);

        // Advance 1 minute to 07:00 (quiet hours end).
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(req));
        Assert.Single(backend.Shown);
    }

    [Fact]
    public void UnavailableOrFailingNativeBackendFallsBackToWindowNotificationManager()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 15, 0, 0);
        List<SystemNotificationRequest> fallbacks = [];
        SystemNotificationSettings settings = AllOn;

        // Case 1: Backend reports unavailable.
        using (FakeBackend unavailable = new() { IsAvailable = false })
        using (SystemNotificationCoordinator coordinator = new(
            unavailable, () => settings, () => false,
            request => { fallbacks.Add(request); return true; }, clock))
        {
            Assert.False(coordinator.IsNativeAvailable);
            Assert.Equal(SystemNotificationDelivery.DeliveredFallback,
                coordinator.Notify(new(SystemNotificationKind.Import, "Import complete", "Files: 2")));
        }

        // Case 2: Backend throws on TryShow.
        using (FakeBackend throwing = new() { IsAvailable = true, ThrowOnShow = true })
        using (SystemNotificationCoordinator coordinator = new(
            throwing, () => settings, () => false,
            request => { fallbacks.Add(request); return true; }, clock))
        {
            Assert.Equal(SystemNotificationDelivery.DeliveredFallback,
                coordinator.Notify(new(SystemNotificationKind.Export, "Export complete", "Files: 5")));
        }

        // Case 3: Backend is null, and fallback declines -> SkippedUnavailable without starting the minimum interval.
        using (SystemNotificationCoordinator coordinator = new(
            null, () => settings, () => false,
            _ => false, clock))
        {
            Assert.Equal(SystemNotificationDelivery.SkippedUnavailable,
                coordinator.Notify(new(SystemNotificationKind.Export, "Export complete", "Files: 1")));
        }

        Assert.Equal(2, fallbacks.Count);
        Assert.Equal(SystemNotificationKind.Import, fallbacks[0].Kind);
        Assert.Equal(SystemNotificationKind.Export, fallbacks[1].Kind);
    }

    [Fact]
    public void MinimumIntervalAlsoAppliesToWindowNotificationManagerFallback()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 16, 0, 0);
        int fallbackCount = 0;
        SystemNotificationSettings settings = AllOn with { MinIntervalMinutes = 5 };

        using SystemNotificationCoordinator coordinator = new(
            backend: null, () => settings, () => false,
            _ => { fallbackCount++; return true; }, clock);

        SystemNotificationRequest req = new(SystemNotificationKind.Export, "Export complete", "Thread");
        Assert.Equal(SystemNotificationDelivery.DeliveredFallback, coordinator.Notify(req));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(req));
        Assert.Equal(1, fallbackCount);

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(2, fallbackCount);
        Assert.Equal(0, coordinator.PendingEvents);
    }

    [Fact]
    public void FailedDeliveryDoesNotStartTheMinimumInterval()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 16, 30, 0);
        bool fallbackWorks = false;
        using SystemNotificationCoordinator coordinator = new(
            backend: null, () => AllOn, () => false, _ => fallbackWorks, clock);

        SystemNotificationRequest req = new(SystemNotificationKind.Export, "Export complete", "Files: 2");
        Assert.Equal(SystemNotificationDelivery.SkippedUnavailable, coordinator.Notify(req));
        fallbackWorks = true;
        Assert.Equal(SystemNotificationDelivery.DeliveredFallback, coordinator.Notify(req));
    }

    [Fact]
    public void CoordinatorForwardsActivationAndDetachesOnDispose()
    {
        using FakeBackend backend = new() { IsAvailable = true };
        List<SystemNotificationActivation> activations = [];
        using SystemNotificationCoordinator coordinator = new(
            backend, () => SystemNotificationSettings.Default, () => false, _ => true);
        coordinator.Activated += activations.Add;

        backend.RaiseActivated(new SystemNotificationActivation("download:thread:7", null));
        Assert.Single(activations);
        Assert.Equal("download:thread:7", activations[0].Tag);

        coordinator.Dispose();
        Assert.True(backend.Disposed);
        backend.RaiseActivated(new SystemNotificationActivation("download:thread:8", null));
        Assert.Single(activations);
    }

    // ---- Avalonia.Labs.Notifications adapter ---------------------------------------------------------------------

    [Fact]
    public void LabsBackendMapsChannelsPropertiesActivationsAndHandlesUnavailableManager()
    {
        FakeNativeNotificationManager? manager = null;
        using AvaloniaLabsNotificationBackend backend = new(() => manager);
        List<SystemNotificationActivation> activations = [];
        backend.Activated += activations.Add;

        Assert.False(backend.IsAvailable);
        Assert.False(backend.TryShow(new(SystemNotificationKind.Download, "Title", "Body")));

        manager = new FakeNativeNotificationManager();
        Assert.True(backend.IsAvailable);

        Assert.True(backend.TryShow(new(SystemNotificationKind.Download, "DL", "Saved 3", Tag: "dl:1")));
        Assert.True(backend.TryShow(new(SystemNotificationKind.Import, "IMP", "Imported 4", Tag: "imp:1")));
        Assert.True(backend.TryShow(new(SystemNotificationKind.Export, "EXP", "Exported 5", Tag: "exp:1")));

        Assert.Equal(3, manager.Created.Count);
        Assert.Equal((SystemNotificationBootstrap.DownloadsChannelId, "DL", "Saved 3", "dl:1", 1),
            (manager.Created[0].Category, manager.Created[0].Title, manager.Created[0].Message, manager.Created[0].Tag, manager.Created[0].ShowCalls));
        Assert.Equal(SystemNotificationBootstrap.ImportsChannelId, manager.Created[1].Category);
        Assert.Equal(SystemNotificationBootstrap.ExportsChannelId, manager.Created[2].Category);

        // Activation event forwards activated clicks and ignores cancellations.
        manager.RaiseCompleted(new NativeNotificationCompletedEventArgs { NotificationTag = "dl:1", IsActivated = true });
        manager.RaiseCompleted(new NativeNotificationCompletedEventArgs { NotificationTag = "dl:1", IsCancelled = true });
        Assert.Single(activations);
        Assert.Equal("dl:1", activations[0].Tag);

        // Null notification from CreateNotification (e.g. Linux portal unavailable) returns false for fallback.
        manager.ReturnNullOnCreate = true;
        Assert.False(backend.TryShow(new(SystemNotificationKind.Download, "DL", "Fallback")));

        backend.Dispose();
        manager.RaiseCompleted(new NativeNotificationCompletedEventArgs { NotificationTag = "after-dispose", IsActivated = true });
        Assert.Single(activations);
    }

    [Fact]
    public void BootstrapOptionsDefineAllThreeChannelsAndClearOnClose()
    {
        AppNotificationOptions options = SystemNotificationBootstrap.CreateOptions();
        Assert.True(options.ClearOnAppClose);
        Assert.NotNull(options.Channels);
        Assert.Equal(
            [SystemNotificationBootstrap.DownloadsChannelId, SystemNotificationBootstrap.ImportsChannelId, SystemNotificationBootstrap.ExportsChannelId],
            options.Channels!.Select(channel => channel.Id).ToArray());
    }

    // ---- Download completion transition tracker ------------------------------------------------------------------

    [Fact]
    public void SessionUiRefreshDoesNotScanThreadsForDownloadCompletions()
    {
        string shell = File.ReadAllText(Path.Combine(FindRepository(), "Desktop", "Shell", "MainWindow.DownloadsRows.cs"));
        int start = shell.IndexOf("private void RefreshSession()", StringComparison.Ordinal);
        int end = shell.IndexOf("private const int MaxAbandonedRowFrameRetries", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        Assert.DoesNotContain("ObserveDownloadCompletions", shell[start..end], StringComparison.Ordinal);
    }

    [Fact]
    public void DownloadCompletionTrackerSeedsWithoutFloodAndNotifiesOnlyRealTransitions()
    {
        DesktopThreadEntry alreadyDone = MakeThread(1, "Already Finished", ThreadActivity.Finished, completedMedia: 10);
        DesktopThreadEntry downloading = MakeThread(2, "Active Thread", ThreadActivity.Downloading, completedMedia: 3, active: 1);

        DownloadCompletionTracker tracker = new([alreadyDone, downloading]);

        // Seed on startup restore: zero notifications even for already-finished threads.
        Assert.Empty(CaptureDownloads(tracker, [alreadyDone, downloading]));
        Assert.Empty(CaptureDownloads(tracker, [alreadyDone, downloading]));

        // Thread 2 finishes saving 5 media items -> notifies once.
        DesktopThreadEntry finishedNow = MakeThread(2, "Active Thread", ThreadActivity.Finished, completedMedia: 5);
        IReadOnlyList<CompletedThreadDownload> first = CaptureDownloads(tracker, [alreadyDone, finishedNow]);
        CompletedThreadDownload hit = Assert.Single(first);
        Assert.Equal((2L, "Active Thread", 5), (hit.WatchId, hit.Label, hit.CompletedMedia));

        // Idle recheck (Checking -> Finished with same 5 items) -> zero notifications.
        Assert.Empty(CaptureDownloads(tracker, [alreadyDone, MakeThread(2, "Active Thread", ThreadActivity.Checking, completedMedia: 5)]));
        Assert.Empty(CaptureDownloads(tracker, [alreadyDone, finishedNow]));

        // New posts bring 2 more media items -> Downloading -> Finished at 7 -> notifies again.
        Assert.Empty(CaptureDownloads(tracker, [alreadyDone, MakeThread(2, "Active Thread", ThreadActivity.Downloading, completedMedia: 6, active: 1)]));
        IReadOnlyList<CompletedThreadDownload> second = CaptureDownloads(tracker, [alreadyDone, MakeThread(2, "Active Thread", ThreadActivity.Finished, completedMedia: 7)]);
        Assert.Equal(7, Assert.Single(second).CompletedMedia);

        // Brand-new thread added after restore that finishes immediately before intermediate snapshot -> notifies once.
        DesktopThreadEntry fastNew = MakeThread(3, "", ThreadActivity.Finished, completedMedia: 2, board: "wg", threadId: "999");
        IReadOnlyList<CompletedThreadDownload> third = CaptureDownloads(tracker, [alreadyDone, MakeThread(2, "Active Thread", ThreadActivity.Finished, completedMedia: 7), fastNew]);
        CompletedThreadDownload fastHit = Assert.Single(third);
        Assert.Equal((3L, Texts.T("reader.postNumber", "999"), 2), (fastHit.WatchId, fastHit.Label, fastHit.CompletedMedia));

        // Transition to WorkIntent.Completed with ArchiveOnce notifies once.
        DesktopThreadEntry archiveOnce = MakeThread(4, "Archive Once", ThreadActivity.Checking, completedMedia: 0, archiveOnce: true);
        Assert.Empty(CaptureDownloads(tracker, [archiveOnce]));
        DesktopThreadEntry archiveOnceDone = MakeThread(4, "Archive Once", ThreadActivity.NoMedia, completedMedia: 0, intent: WorkIntent.Completed, archiveOnce: true);
        Assert.Single(CaptureDownloads(tracker, [archiveOnceDone]));
        Assert.Empty(CaptureDownloads(tracker, [archiveOnceDone]));
    }

    [Fact]
    public void ReenabledDownloadTrackingSeedsFromCurrentSnapshotInsteadOfReplayingCompletions()
    {
        DesktopThreadEntry oldCompletion = MakeThread(1, "Watched", ThreadActivity.Finished, completedMedia: 3);
        DesktopThreadEntry oldDownloadRechecking = MakeThread(2, "Rechecking", ThreadActivity.Checking, completedMedia: 5);
        DownloadCompletionTracker tracker = new([oldCompletion, oldDownloadRechecking]);
        Assert.Empty(CaptureDownloads(tracker, [oldCompletion, oldDownloadRechecking]));
        DesktopThreadEntry oldRecheckFinished = MakeThread(2, "Rechecking", ThreadActivity.Finished, completedMedia: 5);
        Assert.Empty(CaptureDownloads(tracker, [oldCompletion, oldRecheckFinished]));

        DesktopThreadEntry newCompletion = MakeThread(1, "Watched", ThreadActivity.Finished, completedMedia: 4);
        CompletedThreadDownload completed = Assert.Single(CaptureDownloads(tracker, [newCompletion, oldRecheckFinished]));
        Assert.Equal((1L, 4), (completed.WatchId, completed.CompletedMedia));
        Assert.Empty(CaptureDownloads(tracker, [newCompletion, oldRecheckFinished]));
    }

    [Fact]
    public void LargeDownloadProjectionStagesOnlyRelevantChangesAcrossIrrelevantUpdates()
    {
        const int threadCount = 8192;
        DesktopThreadEntry[] finished = Enumerable.Range(1, threadCount)
            .Select(id => MakeThread(id, "Existing thread", ThreadActivity.Finished, completedMedia: 5)).ToArray();
        DesktopThreadEntry[] checking = finished.Select(entry => entry with
        {
            Snapshot = entry.Snapshot with { Activity = ThreadActivity.Checking }
        }).ToArray();
        DesktopThreadEntry downloading = MakeThread(threadCount + 1, "Downloading", ThreadActivity.Downloading, completedMedia: 2, active: 1);
        var watches = finished.Append(downloading).ToDictionary(entry => entry.WatchId);
        DownloadCompletionTracker tracker = new(finished.Append(downloading).ToArray());
        Assert.Empty(CaptureDownloads(tracker, finished.Append(downloading).ToArray()));
        Assert.Empty(CaptureDownloads(tracker, checking.Append(downloading).ToArray()));

        int completions = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < 128; frame++)
        {
            tracker.BeginCapture(watches);
            foreach (DesktopThreadEntry entry in frame % 2 == 0 ? finished : checking)
                tracker.Observe(entry.WatchId, entry.Snapshot);
            tracker.Observe(downloading.WatchId, downloading.Snapshot);
            completions += tracker.CommitCapture()?.Count ?? 0;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, completions);
        Assert.InRange(allocated, 0L, 4096L);

        DesktopThreadEntry saved = MakeThread(downloading.WatchId, "Downloading", ThreadActivity.Finished, completedMedia: 6);
        CompletedThreadDownload completed = Assert.Single(CaptureDownloads(tracker, finished.Append(saved).ToArray()));
        Assert.Equal((downloading.WatchId, "Downloading", 6), (completed.WatchId, completed.Label, completed.CompletedMedia));
        Assert.Empty(CaptureDownloads(tracker, finished.Append(saved).ToArray()));
    }

    [Fact]
    public void FailedDownloadCaptureDoesNotConsumeATransitionBeforePublication()
    {
        DesktopThreadEntry pending = MakeThread(1, "Thread", ThreadActivity.Downloading, completedMedia: 1, active: 1);
        DesktopThreadEntry saved = MakeThread(1, "Thread", ThreadActivity.Finished, completedMedia: 2);
        DownloadCompletionTracker tracker = new([pending]);
        tracker.BeginCapture(new Dictionary<long, DesktopThreadEntry> { [pending.WatchId] = pending });
        tracker.Observe(saved.WatchId, saved.Snapshot);

        Assert.Equal(2, Assert.Single(CaptureDownloads(tracker, [saved])).CompletedMedia);
        Assert.Empty(CaptureDownloads(tracker, [saved]));
    }

    private static IReadOnlyList<CompletedThreadDownload> CaptureDownloads(DownloadCompletionTracker tracker,
        IReadOnlyList<DesktopThreadEntry> threads)
    {
        tracker.BeginCapture(threads.ToDictionary(thread => thread.WatchId));
        foreach (DesktopThreadEntry thread in threads)
            tracker.Observe(thread.WatchId, thread.Snapshot);
        return tracker.CommitCapture() ?? [];
    }

    // ---- Config persistence, validation, normalization, portable export ------------------------------------------

    [Fact]
    public void ConfigDefaultsPersistenceCloneCopyAndTransferRoundTripAllSystemNotificationFields()
    {
        Config defaults = new();
        Assert.False(defaults.SystemNotifyDownloads);
        Assert.False(defaults.SystemNotifyImports);
        Assert.False(defaults.SystemNotifyExports);
        Assert.True(defaults.SystemNotificationsOnlyWhenInBackground);
        Assert.Equal(Config.SystemNotificationDefaultsVersionCurrent, defaults.SystemNotificationDefaultsVersion);
        Assert.Equal(10, Config.SystemNotificationsMinIntervalMinutesDefault);
        Assert.Equal((1, 120), (Config.SystemNotificationsMinIntervalMinutesMinimum, Config.SystemNotificationsMinIntervalMinutesMaximum));
        Assert.False(defaults.SystemNotificationQuietHoursEnabled);
        Assert.Equal(Config.SystemNotificationQuietHoursStartDefault, defaults.SystemNotificationQuietHoursStart);
        Assert.Equal(Config.SystemNotificationQuietHoursEndDefault, defaults.SystemNotificationQuietHoursEnd);
        Assert.Equal(Config.SystemNotificationsMinIntervalMinutesDefault, defaults.SystemNotificationsMinIntervalMinutes);

        using TempDirectory directory = new();
        Config source = new()
        {
            DownloadPath = Path.Combine(directory.Path, "media"),
            SystemNotifyDownloads = false,
            SystemNotifyImports = true,
            SystemNotifyExports = false,
            SystemNotificationsOnlyWhenInBackground = false,
            SystemNotificationQuietHoursEnabled = true,
            SystemNotificationQuietHoursStart = "23:15",
            SystemNotificationQuietHoursEnd = "06:45",
            SystemNotificationsMinIntervalMinutes = 12
        };

        Config cloned = source.Clone();
        Config copied = new();
        copied.CopyFrom(cloned);
        Config settingsCopied = new();
        settingsCopied.CopySettingsFieldsFrom(cloned);
        copied.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Config transferred = JsonSerializer.Deserialize(
            SettingsTransfer.Export(copied, "1.2.0").ToJsonString(),
            ConfigJsonContext.Default.Config)!;

        foreach (Config candidate in new[] { cloned, copied, settingsCopied, loaded, transferred })
        {
            candidate.Validate();
            Assert.False(candidate.SystemNotifyDownloads);
            Assert.True(candidate.SystemNotifyImports);
            Assert.False(candidate.SystemNotifyExports);
            Assert.False(candidate.SystemNotificationsOnlyWhenInBackground);
            Assert.Equal(Config.SystemNotificationDefaultsVersionCurrent, candidate.SystemNotificationDefaultsVersion);
            Assert.True(candidate.SystemNotificationQuietHoursEnabled);
            Assert.Equal("23:15", candidate.SystemNotificationQuietHoursStart);
            Assert.Equal("06:45", candidate.SystemNotificationQuietHoursEnd);
            Assert.Equal(12, candidate.SystemNotificationsMinIntervalMinutes);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(121)]
    public void ConfigValidateRejectsOutOfRangeMinimumInterval(int minutes)
    {
        Config candidate = new() { SystemNotificationsMinIntervalMinutes = minutes };
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate);
        Assert.Equal(nameof(Config.SystemNotificationsMinIntervalMinutes), error.ParamName);
    }

    [Theory]
    [InlineData("25:00", "07:00", nameof(Config.SystemNotificationQuietHoursStart))]
    [InlineData("22:00", "bad", nameof(Config.SystemNotificationQuietHoursEnd))]
    public void ConfigValidateRejectsInvalidQuietHoursTimes(string start, string end, string expectedParam)
    {
        Config candidate = new()
        {
            SystemNotificationQuietHoursStart = start,
            SystemNotificationQuietHoursEnd = end
        };
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate);
        Assert.Equal(expectedParam, error.ParamName);
    }

    [Fact]
    public void ConfigLoadClampsStoredMinimumIntervalAndNormalizesOrFallsBackQuietHours()
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"),
            "{\"SystemNotificationsMinIntervalMinutes\":999,\"SystemNotificationQuietHoursStart\":\"7:05\",\"SystemNotificationQuietHoursEnd\":\"invalid\"}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(Config.SystemNotificationsMinIntervalMinutesMaximum, loaded.SystemNotificationsMinIntervalMinutes);
        Assert.Equal("07:05", loaded.SystemNotificationQuietHoursStart);
        Assert.Equal(Config.SystemNotificationQuietHoursEndDefault, loaded.SystemNotificationQuietHoursEnd);
        loaded.Validate();

        File.WriteAllText(Path.Combine(directory.Path, "settings.json"),
            "{\"SystemNotificationsMinIntervalMinutes\":0}");
        Config loadedLow = Config.LoadConfig(directory.Path);
        Assert.Equal(Config.SystemNotificationsMinIntervalMinutesMinimum, loadedLow.SystemNotificationsMinIntervalMinutes);
        loadedLow.Validate();
    }

    [Fact]
    public void ProfileThatNeverRecordedTheDefaultsVersionLosesTheOldOnDefaultButAnExplicitChoiceStays()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "settings.json");

        // A profile saved while the switches defaulted to on: nothing says the user chose it, so it is reset once.
        File.WriteAllText(path, "{\"SystemNotifyDownloads\":true,\"SystemNotifyImports\":true,\"SystemNotifyExports\":true}");
        Config legacy = Config.LoadConfig(directory.Path);
        Assert.False(legacy.SystemNotifyDownloads);
        Assert.False(legacy.SystemNotifyImports);
        Assert.False(legacy.SystemNotifyExports);
        Assert.Equal(Config.SystemNotificationDefaultsVersionCurrent, legacy.SystemNotificationDefaultsVersion);
        Assert.True(legacy.SystemNotificationsOnlyWhenInBackground);
        legacy.Validate();

        // A profile that never stored the switches at all gets the new default.
        File.WriteAllText(path, "{}");
        Config empty = Config.LoadConfig(directory.Path);
        Assert.False(empty.SystemNotifyDownloads || empty.SystemNotifyImports || empty.SystemNotifyExports);

        // Once the version is recorded, a stored true is the user's own choice.
        File.WriteAllText(path, "{\"SystemNotificationDefaultsVersion\":1,\"SystemNotifyImports\":true}");
        Config explicitChoice = Config.LoadConfig(directory.Path);
        Assert.False(explicitChoice.SystemNotifyDownloads);
        Assert.True(explicitChoice.SystemNotifyImports);
        Assert.False(explicitChoice.SystemNotifyExports);

        // The migration is persisted: the user switches downloads on, saves and the choice survives the next load.
        legacy.SystemNotifyDownloads = true;
        legacy.DownloadPath = Path.Combine(directory.Path, "media");
        legacy.SaveConfig(directory.Path);
        Config reloaded = Config.LoadConfig(directory.Path);
        Assert.True(reloaded.SystemNotifyDownloads);
        Assert.False(reloaded.SystemNotifyImports);
    }

    // ---- Mascot icon ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, "/app/Assets/meowchan.png")]
    [InlineData(true, "/app/Assets/meowchan-dark.png")]
    public void IconResolvesSimbaForLightAndMilaForDarkThemes(bool dark, string expected)
    {
        string? icon = SystemNotificationIcon.Resolve(dark, null, "/app/Assets", _ => true);
        Assert.Equal(Path.GetFileName(expected), Path.GetFileName(icon));
    }

    [Fact]
    public void IconPrefersAnExistingCustomMascotThenFallsBackToTheOtherCatThenToNothing()
    {
        string assets = Path.Combine("app", "Assets");
        string custom = Path.Combine("home", "mascot.png");
        string simba = Path.Combine(assets, SystemNotificationIcon.SimbaFileName);

        Assert.Equal(custom, SystemNotificationIcon.Resolve(true, custom, assets, _ => true));
        // A custom mascot that vanished does not block the shipped cats.
        Assert.Equal(simba, SystemNotificationIcon.Resolve(false, custom, assets, path => path == simba));
        // Mila is missing in a light-only payload: Simba still beats no picture.
        Assert.Equal(simba, SystemNotificationIcon.Resolve(true, null, assets, path => path == simba));
        // Nothing found, an unset directory or a throwing probe: no picture, so the platform shows the app icon.
        Assert.Null(SystemNotificationIcon.Resolve(false, null, assets, _ => false));
        Assert.Null(SystemNotificationIcon.Resolve(false, null, null, _ => true));
        Assert.Null(SystemNotificationIcon.Resolve(false, null, assets, _ => throw new IOException("denied")));
    }

    [Fact]
    public void CoordinatorHandsTheResolvedMascotToTheBackendAndSurvivesAFailingResolver()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 10, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        string? icon = "/app/Assets/meowchan-dark.png";
        using SystemNotificationCoordinator coordinator = new(
            backend, () => AllOn with { MinIntervalMinutes = 1 }, () => false, _ => true, clock, resolveIconPath: () => icon);

        SystemNotificationRequest req = new(SystemNotificationKind.Export, "Export complete", "Files: 2");
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(req));
        Assert.Equal(icon, backend.Shown[0].IconPath);

        clock.Advance(TimeSpan.FromMinutes(1));
        using SystemNotificationCoordinator throwing = new(
            backend, () => AllOn, () => false, _ => true, clock, resolveIconPath: () => throw new InvalidOperationException("no theme"));
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, throwing.Notify(req));
        Assert.Null(backend.Shown[1].IconPath);
    }

    [Fact]
    public void LabsBackendLoadsTheMascotOncePerPathAndNeverLetsAnIconFailureCostTheNotification()
    {
        FakeNativeNotificationManager manager = new();
        List<string> loads = [];
        using AvaloniaLabsNotificationBackend backend = new(() => manager, path =>
        {
            loads.Add(path);
            if (path.Contains("broken", StringComparison.Ordinal)) throw new InvalidDataException("not an image");
            return null;
        });

        Assert.True(backend.TryShow(new(SystemNotificationKind.Download, "T", "M", IconPath: "/a/meowchan.png")));
        Assert.True(backend.TryShow(new(SystemNotificationKind.Download, "T", "M", IconPath: "/a/meowchan.png")));
        Assert.True(backend.TryShow(new(SystemNotificationKind.Download, "T", "M", IconPath: "/a/broken.png")));
        Assert.True(backend.TryShow(new(SystemNotificationKind.Download, "T", "M")));
        Assert.Equal(["/a/meowchan.png", "/a/broken.png"], loads);
        Assert.Equal(4, manager.Created.Count);
        Assert.All(manager.Created, notification => Assert.Equal(1, notification.ShowCalls));
    }

    // ---- Bundling and throttling ---------------------------------------------------------------------------------

    private static SystemNotificationRequest Download(int media) =>
        new(SystemNotificationKind.Download, Texts.T("systemNotify.download.title"), string.Empty, Tag: "download:threads", Units: media);

    [Fact]
    public void CompletionsAreBundledIntoOneMessageAndHeldUntilTheMinimumIntervalHasPassed()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 14, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        using SystemNotificationCoordinator coordinator = new(backend, () => AllOn, () => false, _ => true, clock);

        // The first event after a quiet period is announced at once; it carries totals only, never a thread name.
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(Download(40)));
        Assert.Equal("Download complete", backend.Shown[0].Title);
        Assert.Equal("Downloads finished: 1 · Media saved: 40", backend.Shown[0].Message);

        // Everything arriving inside the 10-minute default is collected, not shown per thread or file.
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(Download(100)));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(Download(172)));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(new(
            SystemNotificationKind.Import, "Import complete", "Batch · Imported files: 3", Tag: "import:manual", Units: 3)));
        Assert.Equal(3, coordinator.PendingEvents);
        Assert.Single(backend.Shown);

        // One second short of the interval nothing happens; then exactly one bundled message follows.
        clock.Advance(TimeSpan.FromMinutes(7) - TimeSpan.FromSeconds(1));
        Assert.Single(backend.Shown);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, backend.Shown.Count);
        Assert.Equal("MeowChan finished background work", backend.Shown[1].Title);
        Assert.Equal("Downloads finished: 2 · Media saved: 272 · Imports finished: 1 · Files imported: 3", backend.Shown[1].Message);
        Assert.Equal(0, coordinator.PendingEvents);

        // The interval restarts from that delivery.
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(Download(5)));
        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(3, backend.Shown.Count);
        Assert.Equal("Downloads finished: 1 · Media saved: 5", backend.Shown[2].Message);
    }

    [Fact]
    public void ConfiguredMinimumIntervalIsHonoredAndFiveFinishedThreadsBecomeOneMessage()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 9, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        using SystemNotificationCoordinator coordinator = new(
            backend, () => AllOn with { MinIntervalMinutes = 30 }, () => false, _ => true, clock);

        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(Download(1)));
        foreach (int media in new[] { 100, 60, 50, 80, 22 })
            Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(Download(media)));
        clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Single(backend.Shown);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, backend.Shown.Count);
        Assert.Equal("Downloads finished: 5 · Media saved: 312", backend.Shown[1].Message);
        Assert.Equal("Download complete", backend.Shown[1].Title);
    }

    [Fact]
    public void ASingleImportOrExportKeepsItsSpecificTextWhileASingleDownloadStaysCountOnly()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 9, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        foreach (SystemNotificationKind kind in new[] { SystemNotificationKind.Import, SystemNotificationKind.Export })
        {
            using SystemNotificationCoordinator coordinator = new(backend, () => AllOn, () => false, _ => true, clock);
            Assert.Equal(SystemNotificationDelivery.DeliveredNative,
                coordinator.Notify(new(kind, "Specific title", "Specific body", Tag: "specific")));
        }
        Assert.All(backend.Shown, request => Assert.Equal(("Specific title", "Specific body"), (request.Title, request.Message)));
    }

    [Fact]
    public void ProblemsUseTheirOwnThrottledLaneAndAreBundledToo()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 11, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        using SystemNotificationCoordinator coordinator = new(backend, () => AllOn, () => false, _ => true, clock);

        SystemNotificationRequest problem(string body) => new(
            SystemNotificationKind.Download, "Download failed", body, Tag: "problem", FallbackType: Avalonia.Controls.Notifications.NotificationType.Error, IsProblem: true);

        // A completion digest in progress never holds a problem back, and a problem is shown with its own text.
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(Download(3)));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(Download(4)));
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(problem("Disk full")));
        Assert.Equal(("Download failed", "Disk full"), (backend.Shown[1].Title, backend.Shown[1].Message));
        Assert.True(backend.Shown[1].IsProblem);

        // Further problems are throttled by the same minimum interval and then reported as one count.
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(problem("Disk full")));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(problem("Network down")));
        Assert.Equal(2, backend.Shown.Count);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(4, backend.Shown.Count);
        SystemNotificationRequest[] last = backend.Shown.Skip(2).ToArray();
        Assert.Contains(last, request => request.Message == "Downloads finished: 1 · Media saved: 4");
        SystemNotificationRequest bundledProblems = Assert.Single(last, request => request.IsProblem);
        Assert.Equal(("MeowChan needs your attention", "Problems in background work: 2"), (bundledProblems.Title, bundledProblems.Message));
        Assert.Equal(Avalonia.Controls.Notifications.NotificationType.Error, bundledProblems.FallbackType);
    }

    [Fact]
    public void QueuedEventsAreDroppedWhenTheUserIsBackInTheWindowOrHasSilencedTheKind()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 12, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        bool foreground = false;
        SystemNotificationSettings settings = AllOn;
        using SystemNotificationCoordinator coordinator = new(backend, () => settings, () => foreground, _ => true, clock);

        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(Download(1)));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(Download(2)));
        foreground = true;
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Single(backend.Shown);
        Assert.Equal(0, coordinator.PendingEvents);

        // Silencing the kind while events wait drops them as well.
        // (The dropped events were never announced, so the next one is delivered at once and starts a new interval.)
        foreground = false;
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(Download(3)));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(Download(4)));
        settings = AllOn with { NotifyDownloads = false };
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(2, backend.Shown.Count);
        Assert.Equal(0, coordinator.PendingEvents);
    }

    [Fact]
    public void DisposingTheCoordinatorCancelsPendingBundles()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 12, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        SystemNotificationCoordinator coordinator = new(backend, () => AllOn, () => false, _ => true, clock);
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(Download(1)));
        Assert.Equal(SystemNotificationDelivery.Queued, coordinator.Notify(Download(2)));
        coordinator.Dispose();
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Single(backend.Shown);
        Assert.Equal(SystemNotificationDelivery.SkippedUnavailable, coordinator.Notify(Download(3)));
    }

    // ---- Legal inventory -----------------------------------------------------------------------------------------

    [Fact]
    public void OfflineLegalCatalogIncludesAvaloniaLabsNotificationsWithFullMitLicense()
    {
        string root = FindRepository();
        OfflineLegalCatalog catalog = OfflineLegalCatalog.Load(root);
        Assert.Null(catalog.Error);
        OfflineLegalCatalog.Entry entry = Assert.Single(catalog.Entries, item => item.Name == "Avalonia.Labs.Notifications");
        Assert.Equal("12.2.0", entry.Version);
        Assert.Equal("MIT", entry.License);
        Assert.Contains("THE SOFTWARE IS PROVIDED", entry.FullText);
        Assert.DoesNotContain("Section missing", entry.FullText);
    }

    // ---- Helpers -------------------------------------------------------------------------------------------------

    private static FakeTimeProvider CreateUtcClock(int year, int month, int day, int hour, int minute, int second)
    {
        FakeTimeProvider clock = new(new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        return clock;
    }

    private static DesktopThreadEntry MakeThread(long watchId, string title, ThreadActivity activity, int completedMedia,
        int active = 0, int queued = 0, WorkIntent intent = WorkIntent.Watching, bool archiveOnce = false,
        string board = "g", string threadId = "12345")
    {
        string url = $"https://boards.4chan.org/{board}/thread/{threadId}";
        ThreadWorkSnapshot work = new(url, intent, ThreadSourceStateValue.Active, null, false, Array.Empty<MediaWork>())
        {
            ArchiveOnce = archiveOnce
        };
        ThreadSnapshot snapshot = new(
            new ResourceId("4chan", board, threadId), url, title, "/tmp/dl",
            activity, ThreadSourceState.Active, null,
            KnownMedia: completedMedia + active + queued,
            CompletedMedia: completedMedia,
            MediaFailures: new Dictionary<string, FailureInfo>(),
            LastCheckFailure: null,
            Downloads: new DownloadCounts(queued, active))
        {
            Work = work
        };
        return new DesktopThreadEntry(watchId, snapshot, "4chan", board);
    }

    private static string FindRepository([System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "")
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", ".."));
        if (!File.Exists(Path.Combine(root, "THIRD-PARTY-NOTICES.md")))
            throw new DirectoryNotFoundException("Repository root not found at " + root);
        return root;
    }

    private sealed class FakeBackend : ISystemNotificationBackend
    {
        public bool IsAvailable { get; set; } = true;
        public bool ThrowOnShow { get; set; }
        public bool Disposed { get; private set; }
        public List<SystemNotificationRequest> Shown { get; } = [];
        public event Action<SystemNotificationActivation>? Activated;

        public bool TryShow(SystemNotificationRequest request)
        {
            if (ThrowOnShow) throw new InvalidOperationException("synthetic native failure");
            Shown.Add(request);
            return true;
        }

        public void RaiseActivated(SystemNotificationActivation activation) => Activated?.Invoke(activation);
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeNativeNotificationManager : INativeNotificationManager
    {
        private readonly Dictionary<uint, INativeNotification> _active = new();
        public List<FakeNativeNotification> Created { get; } = [];
        public bool ReturnNullOnCreate { get; set; }
        public IReadOnlyDictionary<uint, INativeNotification> ActiveNotifications => _active;
        public event EventHandler<NativeNotificationCompletedEventArgs>? NotificationCompleted;

        public INativeNotification? CreateNotification(string? category)
        {
            if (ReturnNullOnCreate) return null;
            FakeNativeNotification notification = new((uint)(Created.Count + 1), category ?? "default", _active);
            Created.Add(notification);
            return notification;
        }

        public void CloseAll() => _active.Clear();
        public void RaiseCompleted(NativeNotificationCompletedEventArgs args) => NotificationCompleted?.Invoke(this, args);
    }

    private sealed class FakeNativeNotification(uint id, string category, Dictionary<uint, INativeNotification> active) : INativeNotification
    {
        public uint Id { get; } = id;
        public string Category { get; } = category;
        public string? Title { get; set; }
        public string? Tag { get; set; }
        public string? Message { get; set; }
        public TimeSpan? Expiration { get; set; }
        public Bitmap? Icon { get; set; }
        public string? ReplyActionTag { get; set; }
        public IReadOnlyList<NativeNotificationAction> Actions { get; private set; } = Array.Empty<NativeNotificationAction>();
        public int ShowCalls { get; private set; }
        public void SetActions(IReadOnlyList<NativeNotificationAction> actions) => Actions = actions;
        public void Show() { ShowCalls++; active[Id] = this; }
        public void Close() => active.Remove(Id);
    }
}

[Collection("Localization")]
public sealed class SystemNotificationsLocalizationTests : IDisposable
{
    private static readonly Regex PlaceholderPattern = new(@"\{(\d+)(?::[^}]*)?\}", RegexOptions.Compiled);

    public SystemNotificationsLocalizationTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Theory]
    [InlineData("en", "Downloads", "Imports", "Exports")]
    [InlineData("de", "Heruntergeladene Dateien", "Importe", "Exporte")]
    [InlineData("fr", "Téléchargements", "Importations", "Exportations")]
    public void BootstrapOptionsLocalizeChannelLabelsAndPreserveIds(string language, string downloads, string imports, string exports)
    {
        Texts.SetLanguage(language);
        AppNotificationOptions options = SystemNotificationBootstrap.CreateOptions();
        Assert.NotNull(options.Channels);
        Assert.Equal(
            [("downloads", downloads), ("imports", imports), ("exports", exports)],
            options.Channels.Select(channel => (channel.Id, channel.Label)).ToArray());
    }

    [Fact]
    public void SystemNotificationTextsExistInEnglishGermanAndAllTenBundledPacksWithoutExactEnglishCopies()
    {
        Assert.NotEmpty(SystemNotificationCatalog.Entries);
        foreach ((string key, string english, string german) in SystemNotificationCatalog.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(english), key);
            Assert.False(string.IsNullOrWhiteSpace(german), key);
            Assert.Equal(english, BuiltInCatalog.English[key]);
            Assert.Equal(german, BuiltInCatalog.German[key]);
            Assert.Equal(Placeholders(english), Placeholders(german));
        }

        string[] codes = ["cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans"];
        foreach (string code in codes)
        {
            using Stream? stream = Texts.OpenBundledPack(code);
            Assert.NotNull(stream);
            using JsonDocument doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement strings = doc.RootElement.GetProperty("strings");
            foreach ((string key, string english, _) in SystemNotificationCatalog.Entries)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"Missing {key} in {code}");
                string translated = value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(translated), $"Empty {key} in {code}");
                Assert.NotEqual(english, translated);
                Assert.Equal(Placeholders(english), Placeholders(translated));
            }
        }
    }

    private static string[] Placeholders(string text) =>
        PlaceholderPattern.Matches(text).Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal).ToArray();
}

[Collection("Localization")]
public sealed class SystemNotificationsSettingsUiTests : IDisposable
{
    public SystemNotificationsSettingsUiTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Fact]
    public void SettingsEditorValidatesSavesDiscardsResetsAndLocalizesSystemNotificationControls()
    {
        using TempDirectory profile = new();
        new Config { DownloadPath = profile.Path, WorkspaceMode = WorkView.Advanced.ToSetting() }.SaveConfig(profile.Path);
        Config config = Config.LoadConfig(profile.Path);

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using SettingsEditor editor = new(config);
            editor.IsAvailable = true;

            ToggleSwitch downloads = editor.FindControl<ToggleSwitch>("SystemNotifyDownloadsInput")!;
            ToggleSwitch imports = editor.FindControl<ToggleSwitch>("SystemNotifyImportsInput")!;
            ToggleSwitch exports = editor.FindControl<ToggleSwitch>("SystemNotifyExportsInput")!;
            ToggleSwitch onlyBackground = editor.FindControl<ToggleSwitch>("SystemNotificationsOnlyWhenInBackgroundInput")!;
            NumericUpDown maxPerMinute = editor.FindControl<NumericUpDown>("SystemNotificationsMinIntervalMinutesInput")!;
            ToggleSwitch quietEnabled = editor.FindControl<ToggleSwitch>("SystemNotificationQuietHoursEnabledInput")!;
            TextBox quietStart = editor.FindControl<TextBox>("SystemNotificationQuietHoursStartInput")!;
            TextBox quietEnd = editor.FindControl<TextBox>("SystemNotificationQuietHoursEndInput")!;
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;

            Assert.Contains(editor.GroupStates(), group => group.Id == "settings.group.system-notifications");
            Assert.Equal((1m, (decimal?)10m, 120m), (maxPerMinute.Minimum, maxPerMinute.Value, maxPerMinute.Maximum));
            // Everything is off by default; only the background-only rule starts on.
            Assert.False(downloads.IsChecked);
            Assert.False(imports.IsChecked);
            Assert.False(exports.IsChecked);
            Assert.True(onlyBackground.IsChecked);
            Assert.False(quietEnabled.IsChecked);
            Assert.Equal("22:00", quietStart.Text);
            Assert.Equal("07:00", quietEnd.Text);

            // Out-of-range max/min text blocks Save, and row-reset restores the default.
            maxPerMinute.Text = "121";
            Save(editor, save);
            Assert.True(editor.HasError);
            editor.ComposeRowMenu(maxPerMinute)!.ToModel().Entries
                .Single(entry => entry.CommandId == SettingsRowMenu.Reset).Invoke!();
            Assert.Equal(10m, maxPerMinute.Value);

            // Invalid quiet-hours time blocks Save when quiet hours are enabled.
            quietEnabled.IsChecked = true;
            quietStart.Text = "99:99";
            Assert.True(editor.HasSystemNotificationQuietHoursStartError);
            Save(editor, save);
            Assert.True(editor.HasError);
            Assert.False(Config.LoadConfig(profile.Path).SystemNotificationQuietHoursEnabled);

            // Disabling quiet hours clears the error and allows saving without losing the previously saved valid time.
            quietEnabled.IsChecked = false;
            Assert.False(editor.HasSystemNotificationQuietHoursStartError);
            Save(editor, save);
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(Config.SystemNotificationQuietHoursStartDefault, Config.LoadConfig(profile.Path).SystemNotificationQuietHoursStart);

            // Fixing quiet-hours time and editing toggles/limit saves and normalizes "7:30" -> "07:30".
            quietEnabled.IsChecked = true;
            imports.IsChecked = true;
            onlyBackground.IsChecked = false;
            maxPerMinute.Value = 15;
            quietStart.Text = "23:00";
            quietEnd.Text = "7:30";
            Assert.False(editor.HasSystemNotificationQuietHoursStartError);
            Assert.False(editor.HasSystemNotificationQuietHoursEndError);
            Save(editor, save);
            Assert.False(editor.HasError, editor.ErrorMessage);

            // Every new row is registered in the row-reset context menu surface.
            foreach (string inputName in new[]
            {
                "SystemNotifyDownloadsInput", "SystemNotifyImportsInput", "SystemNotifyExportsInput",
                "SystemNotificationsOnlyWhenInBackgroundInput", "SystemNotificationsMinIntervalMinutesInput", "SystemNotificationQuietHoursEnabledInput",
                "SystemNotificationQuietHoursStartInput", "SystemNotificationQuietHoursEndInput"
            })
            {
                Assert.Contains(inputName, editor.ResettableInputNames);
            }

            Config stored = Config.LoadConfig(profile.Path);
            Assert.False(stored.SystemNotifyDownloads);
            Assert.True(stored.SystemNotifyImports);
            Assert.False(stored.SystemNotifyExports);
            Assert.False(stored.SystemNotificationsOnlyWhenInBackground);
            Assert.True(stored.SystemNotificationQuietHoursEnabled);
            Assert.Equal("23:00", stored.SystemNotificationQuietHoursStart);
            Assert.Equal("07:30", stored.SystemNotificationQuietHoursEnd);
            Assert.Equal(15, stored.SystemNotificationsMinIntervalMinutes);

            // Language change fires PropertyChanged and updates bound labels live.
            List<string?> changed = [];
            editor.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
            Texts.SetLanguage("de");
            Assert.Contains(nameof(SettingsEditor.SystemNotificationsHeading), changed);
            Assert.Contains(nameof(SettingsEditor.SystemNotificationsMinIntervalMinutesLabel), changed);
            Assert.Equal(BuiltInCatalog.German["settings.systemNotifications.heading"], editor.SystemNotificationsHeading);
            Assert.Equal(BuiltInCatalog.German["settings.systemNotifications.minInterval"], editor.SystemNotificationsMinIntervalMinutesLabel);

            // Section reset restores all defaults in the draft without mutating saved config until Save.
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Notifications);
            Assert.False(downloads.IsChecked);
            Assert.False(imports.IsChecked);
            Assert.False(exports.IsChecked);
            Assert.True(onlyBackground.IsChecked);
            Assert.False(quietEnabled.IsChecked);
            Assert.Equal("22:00", quietStart.Text);
            Assert.Equal("07:00", quietEnd.Text);
            Assert.Equal(10m, maxPerMinute.Value);
            Assert.False(Config.LoadConfig(profile.Path).SystemNotifyDownloads);

            // Discard restores saved config values.
            editor.CancelChanges();
            Assert.False(downloads.IsChecked);
            Assert.True(imports.IsChecked);
            Assert.False(onlyBackground.IsChecked);
            Assert.True(quietEnabled.IsChecked);
            Assert.Equal("07:30", quietEnd.Text);
            Assert.Equal(15m, maxPerMinute.Value);
        });
    }

    private static void Save(SettingsEditor editor, Button save)
    {
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.Wait(WaitForSaveAsync(editor));
    }

    private static async Task<bool> WaitForSaveAsync(SettingsEditor editor)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (editor.IsBusy) await Task.Delay(1, timeout.Token);
        return true;
    }
}
