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

public sealed class SystemNotificationsTests
{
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
    public void ForegroundWindowSuppressesAllDeliveriesWithoutConsumingRateLimit()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 12, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        List<SystemNotificationRequest> fallbacks = [];
        bool foreground = true;
        SystemNotificationSettings settings = SystemNotificationSettings.Default with { MaxPerMinute = 1 };

        using SystemNotificationCoordinator coordinator = new(
            backend, () => settings, () => foreground,
            request => { fallbacks.Add(request); return true; }, clock);

        SystemNotificationRequest sample = new(SystemNotificationKind.Download, "Download complete", "Thread · Saved media: 3");
        Assert.Equal(SystemNotificationDelivery.SuppressedForeground, coordinator.Notify(sample));
        Assert.Empty(backend.Shown);
        Assert.Empty(fallbacks);

        // Moving to background immediately allows delivery (the suppressed call did not consume the 1/min slot).
        foreground = false;
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(sample));
        Assert.Single(backend.Shown);
        Assert.Empty(fallbacks);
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

        using SystemNotificationCoordinator coordinator = new(
            backend, () => settings, () => false, _ => true, clock);

        foreach (SystemNotificationKind kind in Enum.GetValues<SystemNotificationKind>())
        {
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
        SystemNotificationSettings settings = SystemNotificationSettings.Default with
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
    public void RateLimitCapsDeliveriesPerRollingMinuteAndRecoversAfterSixtySeconds()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 14, 0, 0);
        using FakeBackend backend = new() { IsAvailable = true };
        SystemNotificationSettings settings = SystemNotificationSettings.Default with { MaxPerMinute = 2 };

        using SystemNotificationCoordinator coordinator = new(
            backend, () => settings, () => false, _ => true, clock);

        SystemNotificationRequest req = new(SystemNotificationKind.Download, "Download complete", "Batch");
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(req));
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(req));
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(SystemNotificationDelivery.SuppressedRateLimit, coordinator.Notify(req));
        Assert.Equal(2, backend.Shown.Count);

        // At t+60s the first delivery expires from the rolling window -> one slot frees up.
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(SystemNotificationDelivery.DeliveredNative, coordinator.Notify(req));
        Assert.Equal(SystemNotificationDelivery.SuppressedRateLimit, coordinator.Notify(req));
        Assert.Equal(3, backend.Shown.Count);
    }

    [Fact]
    public void UnavailableOrFailingNativeBackendFallsBackToWindowNotificationManager()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 15, 0, 0);
        List<SystemNotificationRequest> fallbacks = [];
        SystemNotificationSettings settings = SystemNotificationSettings.Default with { MaxPerMinute = 5 };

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

        // Case 3: Backend is null, and fallback declines -> SkippedUnavailable without consuming rate limit.
        using (SystemNotificationCoordinator coordinator = new(
            null, () => settings with { MaxPerMinute = 1 }, () => false,
            _ => false, clock))
        {
            Assert.Equal(SystemNotificationDelivery.SkippedUnavailable,
                coordinator.Notify(new(SystemNotificationKind.Download, "Download complete", "Files: 1")));
        }

        Assert.Equal(2, fallbacks.Count);
        Assert.Equal(SystemNotificationKind.Import, fallbacks[0].Kind);
        Assert.Equal(SystemNotificationKind.Export, fallbacks[1].Kind);
    }

    [Fact]
    public void RateLimitAlsoAppliesToWindowNotificationManagerFallback()
    {
        FakeTimeProvider clock = CreateUtcClock(2026, 12, 6, 16, 0, 0);
        int fallbackCount = 0;
        SystemNotificationSettings settings = SystemNotificationSettings.Default with { MaxPerMinute = 1 };

        using SystemNotificationCoordinator coordinator = new(
            backend: null, () => settings, () => false,
            _ => { fallbackCount++; return true; }, clock);

        SystemNotificationRequest req = new(SystemNotificationKind.Download, "Download complete", "Thread");
        Assert.Equal(SystemNotificationDelivery.DeliveredFallback, coordinator.Notify(req));
        Assert.Equal(SystemNotificationDelivery.SuppressedRateLimit, coordinator.Notify(req));
        Assert.Equal(1, fallbackCount);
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
        string shell = File.ReadAllText(Path.Combine(FindRepository(), "Desktop", "Shell", "MainWindow.axaml.cs"));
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
        Assert.Equal((3L, "/wg/999", 2), (fastHit.WatchId, fastHit.Label, fastHit.CompletedMedia));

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
        Assert.True(defaults.SystemNotifyDownloads);
        Assert.True(defaults.SystemNotifyImports);
        Assert.True(defaults.SystemNotifyExports);
        Assert.False(defaults.SystemNotificationQuietHoursEnabled);
        Assert.Equal(Config.SystemNotificationQuietHoursStartDefault, defaults.SystemNotificationQuietHoursStart);
        Assert.Equal(Config.SystemNotificationQuietHoursEndDefault, defaults.SystemNotificationQuietHoursEnd);
        Assert.Equal(Config.SystemNotificationsMaxPerMinuteDefault, defaults.SystemNotificationsMaxPerMinute);

        using TempDirectory directory = new();
        Config source = new()
        {
            DownloadPath = Path.Combine(directory.Path, "media"),
            SystemNotifyDownloads = false,
            SystemNotifyImports = true,
            SystemNotifyExports = false,
            SystemNotificationQuietHoursEnabled = true,
            SystemNotificationQuietHoursStart = "23:15",
            SystemNotificationQuietHoursEnd = "06:45",
            SystemNotificationsMaxPerMinute = 12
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
            Assert.True(candidate.SystemNotificationQuietHoursEnabled);
            Assert.Equal("23:15", candidate.SystemNotificationQuietHoursStart);
            Assert.Equal("06:45", candidate.SystemNotificationQuietHoursEnd);
            Assert.Equal(12, candidate.SystemNotificationsMaxPerMinute);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(61)]
    public void ConfigValidateRejectsOutOfRangeRateLimit(int maxPerMinute)
    {
        Config candidate = new() { SystemNotificationsMaxPerMinute = maxPerMinute };
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate);
        Assert.Equal(nameof(Config.SystemNotificationsMaxPerMinute), error.ParamName);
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
    public void ConfigLoadClampsStoredRateLimitAndNormalizesOrFallsBackQuietHours()
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"),
            "{\"SystemNotificationsMaxPerMinute\":999,\"SystemNotificationQuietHoursStart\":\"7:05\",\"SystemNotificationQuietHoursEnd\":\"invalid\"}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(Config.SystemNotificationsMaxPerMinuteMaximum, loaded.SystemNotificationsMaxPerMinute);
        Assert.Equal("07:05", loaded.SystemNotificationQuietHoursStart);
        Assert.Equal(Config.SystemNotificationQuietHoursEndDefault, loaded.SystemNotificationQuietHoursEnd);
        loaded.Validate();

        File.WriteAllText(Path.Combine(directory.Path, "settings.json"),
            "{\"SystemNotificationsMaxPerMinute\":0}");
        Config loadedLow = Config.LoadConfig(directory.Path);
        Assert.Equal(Config.SystemNotificationsMaxPerMinuteMinimum, loadedLow.SystemNotificationsMaxPerMinute);
        loadedLow.Validate();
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
        Bitmap? INativeNotification.Icon { get => null; set { } }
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
            NumericUpDown maxPerMinute = editor.FindControl<NumericUpDown>("SystemNotificationsMaxPerMinuteInput")!;
            ToggleSwitch quietEnabled = editor.FindControl<ToggleSwitch>("SystemNotificationQuietHoursEnabledInput")!;
            TextBox quietStart = editor.FindControl<TextBox>("SystemNotificationQuietHoursStartInput")!;
            TextBox quietEnd = editor.FindControl<TextBox>("SystemNotificationQuietHoursEndInput")!;
            Button save = editor.FindControl<Button>("SaveSettingsButton")!;

            Assert.Contains(editor.GroupStates(), group => group.Id == "settings.group.system-notifications");
            Assert.Equal((1m, (decimal?)5m, 60m), (maxPerMinute.Minimum, maxPerMinute.Value, maxPerMinute.Maximum));
            Assert.True(downloads.IsChecked);
            Assert.True(imports.IsChecked);
            Assert.True(exports.IsChecked);
            Assert.False(quietEnabled.IsChecked);
            Assert.Equal("22:00", quietStart.Text);
            Assert.Equal("07:00", quietEnd.Text);

            // Out-of-range max/min text blocks Save, and row-reset restores the default.
            maxPerMinute.Text = "61";
            Save(editor, save);
            Assert.True(editor.HasError);
            editor.ComposeRowMenu(maxPerMinute)!.ToModel().Entries
                .Single(entry => entry.CommandId == SettingsRowMenu.Reset).Invoke!();
            Assert.Equal(5m, maxPerMinute.Value);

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
            downloads.IsChecked = false;
            exports.IsChecked = false;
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
                "SystemNotificationsMaxPerMinuteInput", "SystemNotificationQuietHoursEnabledInput",
                "SystemNotificationQuietHoursStartInput", "SystemNotificationQuietHoursEndInput"
            })
            {
                Assert.Contains(inputName, editor.ResettableInputNames);
            }

            Config stored = Config.LoadConfig(profile.Path);
            Assert.False(stored.SystemNotifyDownloads);
            Assert.True(stored.SystemNotifyImports);
            Assert.False(stored.SystemNotifyExports);
            Assert.True(stored.SystemNotificationQuietHoursEnabled);
            Assert.Equal("23:00", stored.SystemNotificationQuietHoursStart);
            Assert.Equal("07:30", stored.SystemNotificationQuietHoursEnd);
            Assert.Equal(15, stored.SystemNotificationsMaxPerMinute);

            // Language change fires PropertyChanged and updates bound labels live.
            List<string?> changed = [];
            editor.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
            Texts.SetLanguage("de");
            Assert.Contains(nameof(SettingsEditor.SystemNotificationsHeading), changed);
            Assert.Contains(nameof(SettingsEditor.SystemNotificationsMaxPerMinuteLabel), changed);
            Assert.Equal(BuiltInCatalog.German["settings.systemNotifications.heading"], editor.SystemNotificationsHeading);
            Assert.Equal(BuiltInCatalog.German["settings.systemNotifications.maxPerMinute"], editor.SystemNotificationsMaxPerMinuteLabel);

            // Section reset restores all defaults in the draft without mutating saved config until Save.
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Notifications);
            Assert.True(downloads.IsChecked);
            Assert.True(imports.IsChecked);
            Assert.True(exports.IsChecked);
            Assert.False(quietEnabled.IsChecked);
            Assert.Equal("22:00", quietStart.Text);
            Assert.Equal("07:00", quietEnd.Text);
            Assert.Equal(5m, maxPerMinute.Value);
            Assert.False(Config.LoadConfig(profile.Path).SystemNotifyDownloads);

            // Discard restores saved config values.
            editor.CancelChanges();
            Assert.False(downloads.IsChecked);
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
