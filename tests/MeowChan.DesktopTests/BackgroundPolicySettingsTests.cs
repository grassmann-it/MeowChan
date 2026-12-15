using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

/// <summary>P53-PERF-V3: operating limits, host recovery, tray cadence and the background profile.</summary>
[Collection("Localization")]
public sealed class BackgroundPolicySettingsTests
{
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    // P-083 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task StableTrayKeepsOneConnectionWithoutPeriodicHandshakes()
    {
        FakeTimeProvider clock = new();
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, clock, processId: 123);
        int lost = 0;

        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => Interlocked.Increment(ref lost));
        await Eventually(() => monitor.HasSubscription, "the owner-change subscription");

        // Confirm once after subscribing, then 60 s without any further handshake or property read.
        Assert.Equal(2, bus.Queries);
        for (int second = 0; second < 60; second++) clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, bus.Connects);
        Assert.Equal(2, bus.Queries);
        Assert.Equal(0, monitor.Counts.ControlProbes);

        // The rare control probe reuses the held connection.
        clock.Advance(FiveMinutes - TimeSpan.FromSeconds(60));
        await Eventually(() => bus.Queries == 3, "the control probe");
        Assert.Equal(1, bus.Connects);
        Assert.Equal(1, monitor.Counts.ControlProbes);
        Assert.Equal(0, lost);
        Assert.Equal(1, bus.Connections.Single().ActiveSubscriptions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SilentLossBeforeSubscriptionIsDetectedByImmediateConfirmation(bool loseHost)
    {
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, new FakeTimeProvider(), processId: 123);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(await monitor.IsAvailableAsync());
        Assert.False(monitor.HasSubscription);

        // Simulate the last host or our application icon disappearing before the match is installed, without a signal.
        bus.BeforeSubscription = () =>
        {
            if (loseHost) bus.Hosted = false; else bus.IconRegistered = false;
        };
        monitor.StartWatching(FiveMinutes, () => shown.TrySetResult());
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, bus.Queries);
        Assert.Equal(0, monitor.Counts.Signals);
        Assert.Equal(0, monitor.Counts.ControlProbes);
        Assert.False(monitor.IsWatching);
        Assert.Equal(0, bus.Connections.Single().ActiveSubscriptions);
    }

    [Fact]
    public async Task PanelLossSignalBringsTheWindowBackAtOnceAndOnlyOnce()
    {
        FakeTimeProvider clock = new();
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, clock, processId: 123);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int lost = 0;

        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => { Interlocked.Increment(ref lost); shown.TrySetResult(); });
        await Eventually(() => monitor.HasSubscription, "the owner-change subscription");

        bus.Hosted = false;
        bus.Connections.Single().Signal(); // NameOwnerChanged / StatusNotifierHostUnregistered
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bus.Connections.Single().Signal();
        clock.Advance(FiveMinutes);
        await Task.Delay(50);
        Assert.Equal(1, lost);
        Assert.Equal(0, monitor.Counts.ControlProbes);
        Assert.False(monitor.IsWatching);

        // The window's restore path stops the watch: no subscription and no timer remain.
        monitor.StopWatching();
        Assert.False(monitor.HasSubscription);
        Assert.Equal(0, bus.Connections.Single().ActiveSubscriptions);
    }

    [Fact]
    public async Task OwnIconUnregisteredSignalIsCheckedLikeAPanelLoss()
    {
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, new FakeTimeProvider(), processId: 123);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => shown.TrySetResult());
        await Eventually(() => monitor.HasSubscription, "the watcher subscription");

        bus.IconRegistered = false;
        bus.Connections.Single().Signal();
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, monitor.Counts.Signals);
    }

    [Fact]
    public async Task BusRestartReconnectsAndSubscribesAgainWithoutShowingTheWindow()
    {
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, new FakeTimeProvider(), processId: 123);
        int lost = 0;
        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => Interlocked.Increment(ref lost));
        await Eventually(() => monitor.HasSubscription, "the first subscription");
        FakeConnection first = bus.Connections.Single();

        first.Restart();
        await Eventually(() => bus.Connections.Count == 2 && bus.Connections[1].ActiveSubscriptions == 1, "a resubscription after the bus restart");
        Assert.True(first.Disposed);
        Assert.Equal(0, first.ActiveSubscriptions);
        Assert.Equal(0, lost);
        Assert.True(monitor.IsWatching);
    }

    [Fact]
    public async Task BusRestartWithoutReturningHostKeepsTheShellReachable()
    {
        FakeBus bus = new();
        using LinuxTrayHostMonitor monitor = new(bus, new FakeTimeProvider(), processId: 123);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => shown.TrySetResult());
        await Eventually(() => monitor.HasSubscription, "the subscription");

        bus.FailConnect = true;
        bus.Connections.Single().Restart();
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(monitor.HasConnection);
    }

    [Fact]
    public async Task UnresponsiveTrayServiceTimesOutAndDropsTheConnection()
    {
        FakeTimeProvider clock = new();
        FakeBus bus = new() { HangQueries = true };
        using LinuxTrayHostMonitor monitor = new(bus, clock, processId: 123);

        Task<bool> check = monitor.IsAvailableAsync();
        await Eventually(() => bus.Queries == 1, "the pending query");
        clock.Advance(LinuxTrayHost.QueryTimeout);
        Assert.False(await check.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(bus.Connections.Single().Disposed);
        Assert.False(monitor.HasConnection);

        bus.HangQueries = false;
        Assert.True(await monitor.IsAvailableAsync());
        Assert.Equal(2, bus.Connects);
    }

    [Fact]
    public async Task StopAndDisposeReleaseTimerSubscriptionsAndConnection()
    {
        FakeTimeProvider clock = new();
        FakeBus bus = new();
        LinuxTrayHostMonitor monitor = new(bus, clock, processId: 123);
        Assert.True(await monitor.IsAvailableAsync());
        monitor.StartWatching(FiveMinutes, () => { });
        await Eventually(() => monitor.HasSubscription, "the subscription");

        monitor.StopWatching();
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, monitor.Counts.ControlProbes);
        Assert.Equal(0, bus.Connections.Single().ActiveSubscriptions);
        Assert.False(bus.Connections.Single().Disposed); // kept for the next minimize

        monitor.StartWatching(FiveMinutes, () => { });
        await Eventually(() => monitor.HasSubscription, "the second subscription");
        monitor.Dispose();
        Assert.True(bus.Connections.Single().Disposed);
        Assert.Equal(0, bus.Connections.Single().ActiveSubscriptions);
        Assert.False(await monitor.IsAvailableAsync());
        Assert.Equal(1, bus.Connects);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(60, 60)]
    [InlineData(61, 60)]
    public void ProbeIntervalStaysWithinTheVisibleRange(int minutes, int expected) =>
        Assert.Equal(TimeSpan.FromMinutes(expected), LinuxTrayHostMonitor.ProbeInterval(minutes));

    // P-096 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void BackgroundProfileDefersOnlyWhileEnabledAndHiddenAndReleasesOnce()
    {
        BackgroundWorkPolicy policy = new();
        Assert.False(policy.DeferBackgroundWork);
        Assert.False(policy.SetWindowHidden(true)); // old profiles: profile off, nothing changes in the tray
        Assert.False(policy.DeferBackgroundWork);

        Assert.True(policy.SetEnabled(true));
        Assert.True(policy.DeferBackgroundWork);
        Assert.False(policy.SetWindowHidden(true));
        Assert.True(policy.SetWindowHidden(false)); // leaving the tray releases the work once
        Assert.False(policy.SetWindowHidden(false));
        Assert.Equal((1, 1), (policy.Deferrals, policy.Releases));

        Assert.True(policy.SetWindowHidden(true));
        Assert.True(policy.SetEnabled(false)); // switching the profile off also releases at once
        Assert.False(policy.DeferBackgroundWork);
        Assert.Equal((2, 2), (policy.Deferrals, policy.Releases));
    }

    [Fact]
    public void BackgroundProfileIsOffForOldProfilesAndSurvivesExportImportCopyAndClone()
    {
        Assert.False(JsonSerializer.Deserialize<Config>("{}")!.BackgroundProfileEnabled);
        Assert.False(new Config().BackgroundProfileEnabled);
        Config original = new() { BackgroundProfileEnabled = true };
        Config imported = SettingsTransfer.Export(original, "1.2.0").Deserialize<Config>()!;
        Config applied = new();
        applied.CopySettingsFieldsFrom(imported);
        Config copied = new();
        copied.CopyFrom(applied);
        foreach (Config config in new[] { imported, applied, copied, copied.Clone() })
            Assert.True(config.BackgroundProfileEnabled);
    }

    [Fact]
    public void FollowUpJitterReachesTheAdaptiveRecheckSettingsOnly()
    {
        Config config = new() { FollowUpJitterSeconds = 20 };
        Assert.Equal(TimeSpan.FromSeconds(20), config.GetAdaptiveRecheckSettings()!.FollowUpJitter);
        Assert.Equal(TimeSpan.Zero, new Config().GetAdaptiveRecheckSettings()!.FollowUpJitter);
        // The jitter is part of the adaptive schedule; a fixed interval has no room below its own maximum.
        config.AdaptiveRecheckEnabled = false;
        Assert.Null(config.GetAdaptiveRecheckSettings());
        // Changing only the jitter keeps the learned intervals of running watches.
        Assert.Equal(new Config().GetAdaptiveRecheckSettings(), new Config { FollowUpJitterSeconds = 60 }.GetAdaptiveRecheckSettings());
    }

    [Fact]
    public void EditorShowsSavesAndResetsTheBackgroundProfileSwitch() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        Config? saved = null;
        Config config = new() { DownloadPath = Path.Combine(directory.Path, "media"), BackgroundProfileEnabled = true };
        SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
        try
        {
            OpenStorageGroup(editor, "SettingsBackgroundPolicyGroup");
            Assert.Contains(new Config().PluginMaximumProductionWorkers.ToString(Texts.Culture), editor.ProductionWorkersHint);
            ToggleSwitch input = Assert.Single(editor.GetLogicalDescendants().OfType<ToggleSwitch>(),
                control => AutomationProperties.GetAutomationId(control) == "BackgroundProfileEnabledInput");
            Assert.True(input.IsChecked);
            Assert.Equal(Texts.T("settings.backgroundProfile"), AutomationProperties.GetName(input));
            Assert.Contains("BackgroundProfileEnabledInput", editor.ResettableInputNames);

            editor.ComposeRowMenu(input)!.ToModel().Entries.Single(entry => entry.CommandId == "settings.reset-default").Invoke!();
            Assert.False(input.IsChecked);
            input.IsChecked = true;
            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "the background profile to save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.True(Assert.IsType<Config>(saved).BackgroundProfileEnabled);

            editor.ResetDraft(SettingsEditor.SettingsResetScope.LimitsBackgroundPolicy);
            Assert.False(input.IsChecked);
            input.IsChecked = true;
            editor.ResetDraft(SettingsEditor.SettingsResetScope.WorkerBudgets);
            Assert.False(input.IsChecked);
        }
        finally { editor.EndLifetime(); }
    });

    // Shared --------------------------------------------------------------------------------------------------------------

    private sealed record IntSetting(Func<Config, int> Get, Action<Config, int> Set, int Default, int Minimum, int Maximum);

    private static readonly Dictionary<string, IntSetting> IntSettings = new()
    {
        [nameof(Config.PluginSourcesPerWorker)] = new(config => config.PluginSourcesPerWorker, (config, value) => config.PluginSourcesPerWorker = value,
            Config.PluginSourcesPerWorkerDefault, Config.PluginSourcesPerWorkerMinimum, Config.PluginSourcesPerWorkerMaximum),
        [nameof(Config.PluginSharedCrashIsolationThreshold)] = new(config => config.PluginSharedCrashIsolationThreshold,
            (config, value) => config.PluginSharedCrashIsolationThreshold = value, PluginWorkerOptions.SharedCrashIsolationThresholdDefault,
            PluginWorkerOptions.SharedCrashIsolationThresholdMinimum, PluginWorkerOptions.SharedCrashIsolationThresholdMaximum),
        [nameof(Config.PluginConsecutiveFailedStartLimit)] = new(config => config.PluginConsecutiveFailedStartLimit,
            (config, value) => config.PluginConsecutiveFailedStartLimit = value, PluginWorkerOptions.ConsecutiveFailedStartsDefault,
            PluginWorkerOptions.ConsecutiveFailedStartsMinimum, PluginWorkerOptions.ConsecutiveFailedStartsMaximum),
        [nameof(Config.PluginExitDrainGraceSeconds)] = new(config => config.PluginExitDrainGraceSeconds,
            (config, value) => config.PluginExitDrainGraceSeconds = value, PluginWorkerOptions.ExitDrainGraceSecondsDefault,
            PluginWorkerOptions.ExitDrainGraceSecondsMinimum, PluginWorkerOptions.ExitDrainGraceSecondsMaximum),
        [nameof(Config.DownloadTrimAfterJobs)] = new(config => config.DownloadTrimAfterJobs, (config, value) => config.DownloadTrimAfterJobs = value,
            Config.DownloadTrimAfterJobsDefault, Config.DownloadTrimAfterJobsMinimum, Config.DownloadTrimAfterJobsMaximum),
        [nameof(Config.TrayHostProbeMinutes)] = new(config => config.TrayHostProbeMinutes, (config, value) => config.TrayHostProbeMinutes = value,
            Config.TrayHostProbeMinutesDefault, Config.TrayHostProbeMinutesMinimum, Config.TrayHostProbeMinutesMaximum),
        [nameof(Config.CompletionScanVisibleMilliseconds)] = new(config => config.CompletionScanVisibleMilliseconds, (config, value) => config.CompletionScanVisibleMilliseconds = value,
            Registry.CompletionScanVisibleMillisecondsDefault, Registry.CompletionScanVisibleMillisecondsMinimum, Registry.CompletionScanVisibleMillisecondsMaximum),
        [nameof(Config.CompletionScanTrayMilliseconds)] = new(config => config.CompletionScanTrayMilliseconds, (config, value) => config.CompletionScanTrayMilliseconds = value,
            Registry.CompletionScanTrayMillisecondsDefault, Registry.CompletionScanTrayMillisecondsMinimum, Registry.CompletionScanTrayMillisecondsMaximum),
        [nameof(Config.DirtyResourceBudget)] = new(config => config.DirtyResourceBudget, (config, value) => config.DirtyResourceBudget = value,
            Config.DirtyResourceBudgetDefault, Config.DirtyResourceBudgetMinimum, Config.DirtyResourceBudgetMaximum),
        [nameof(Config.CompletedMediaVerificationBacklog)] = new(config => config.CompletedMediaVerificationBacklog,
            (config, value) => config.CompletedMediaVerificationBacklog = value, Config.CompletedMediaVerificationBacklogDefault,
            Config.CompletedMediaVerificationBacklogMinimum, Config.CompletedMediaVerificationBacklogMaximum),
        [nameof(Config.SessionVerifiedMediaHours)] = new(config => config.SessionVerifiedMediaHours,
            (config, value) => config.SessionVerifiedMediaHours = value, Config.SessionVerifiedMediaHoursDefault,
            Config.SessionVerifiedMediaHoursMinimum, Config.SessionVerifiedMediaHoursMaximum),
        [nameof(Config.PluginWorkerGen0BudgetMiB)] = new(config => config.PluginWorkerGen0BudgetMiB,
            (config, value) => config.PluginWorkerGen0BudgetMiB = value, Config.PluginWorkerGen0BudgetMiBDefault,
            Config.PluginWorkerGen0BudgetMiBMinimum, Config.PluginWorkerGen0BudgetMiBMaximum),
        [nameof(Config.RestoreStartWindowSeconds)] = new(config => config.RestoreStartWindowSeconds,
            (config, value) => config.RestoreStartWindowSeconds = value, Config.RestoreStartWindowSecondsDefault,
            Config.RestoreStartWindowSecondsMinimum, Config.RestoreStartWindowSecondsMaximum),
        [nameof(Config.CompletedMediaVerificationReadMiBPerMinute)] = new(config => config.CompletedMediaVerificationReadMiBPerMinute,
            (config, value) => config.CompletedMediaVerificationReadMiBPerMinute = value, Config.CompletedMediaVerificationReadMiBPerMinuteDefault,
            Config.CompletedMediaVerificationReadMiBPerMinuteMinimum, Config.CompletedMediaVerificationReadMiBPerMinuteMaximum),
        [nameof(Config.CompletedMediaVerificationStartDelaySeconds)] = new(config => config.CompletedMediaVerificationStartDelaySeconds, (config, value) => config.CompletedMediaVerificationStartDelaySeconds = value,
            Config.CompletedMediaVerificationStartDelaySecondsDefault, Config.CompletedMediaVerificationStartDelaySecondsMinimum, Config.CompletedMediaVerificationStartDelaySecondsMaximum),
        [nameof(Config.HostRecoverySeconds)] = new(config => config.HostRecoverySeconds, (config, value) => config.HostRecoverySeconds = value,
            Config.HostRecoverySecondsDefault, Config.HostRecoverySecondsMinimum, Config.HostRecoverySecondsMaximum),
        [nameof(Config.FollowUpJitterSeconds)] = new(config => config.FollowUpJitterSeconds, (config, value) => config.FollowUpJitterSeconds = value,
            Config.FollowUpJitterSecondsDefault, Config.FollowUpJitterSecondsMinimum, Config.FollowUpJitterSecondsMaximum),
    };

    public static TheoryData<string, int, int, int> PlannedRanges => new()
    {
        { nameof(Config.PluginSourcesPerWorker), 8, 1, 32 },
        { nameof(Config.PluginSharedCrashIsolationThreshold), 2, 2, 10 },
        { nameof(Config.PluginConsecutiveFailedStartLimit), 3, 1, 10 },
        { nameof(Config.PluginExitDrainGraceSeconds), 2, 1, 30 },
        { nameof(Config.DownloadTrimAfterJobs), 32, 0, 4_096 },
        { nameof(Config.TrayHostProbeMinutes), 5, 1, 60 },
        { nameof(Config.CompletionScanVisibleMilliseconds), 200, 50, 2_000 },
        { nameof(Config.CompletionScanTrayMilliseconds), 5_000, 100, 10_000 },
        { nameof(Config.DirtyResourceBudget), 256, 32, 4_096 },
        { nameof(Config.CompletedMediaVerificationBacklog), 4_096, 64, 1_000_000 },
        { nameof(Config.SessionVerifiedMediaHours), 0, 0, 720 },
        { nameof(Config.PluginWorkerGen0BudgetMiB), 4, 0, 64 },
        { nameof(Config.RestoreStartWindowSeconds), 120, 0, 900 },
        { nameof(Config.CompletedMediaVerificationReadMiBPerMinute), 64, 1, 256 },
        { nameof(Config.CompletedMediaVerificationStartDelaySeconds), 180, 0, 3_600 },
        { nameof(Config.HostRecoverySeconds), 60, 5, 900 },
        { nameof(Config.FollowUpJitterSeconds), 0, 0, 60 },
    };

    [Theory]
    [MemberData(nameof(PlannedRanges))]
    public void VisibleLimitsUseThePlannedDefaultsAndRanges(string name, int defaultValue, int minimum, int maximum)
    {
        IntSetting setting = IntSettings[name];
        Assert.Equal((defaultValue, minimum, maximum), (setting.Default, setting.Minimum, setting.Maximum));
        // An old profile without the field starts with the default.
        Assert.Equal(defaultValue, setting.Get(JsonSerializer.Deserialize<Config>("{}")!));
        Assert.Equal(defaultValue, setting.Get(new Config()));
    }

    [Theory]
    [MemberData(nameof(PlannedRanges))]
    public void VisibleLimitsSurviveExportImportCopyAndClone(string name, int defaultValue, int minimum, int maximum)
    {
        IntSetting setting = IntSettings[name];
        foreach (int value in new[] { minimum, maximum, defaultValue == maximum ? minimum + 1 : defaultValue + 1 })
        {
            Config original = new();
            setting.Set(original, value);
            original.Validate();
            Config imported = SettingsTransfer.Export(original, "1.2.0").Deserialize<Config>()!;
            Config applied = new();
            applied.CopySettingsFieldsFrom(imported);
            Config copied = new();
            copied.CopyFrom(applied);
            foreach (Config config in new[] { imported, applied, copied, copied.Clone() })
                Assert.Equal(value, setting.Get(config));
        }
    }

    [Theory]
    [MemberData(nameof(PlannedRanges))]
    public void InvalidLimitsAreRejectedInDraftsAndClampedWhenRead(string name, int defaultValue, int minimum, int maximum)
    {
        IntSetting setting = IntSettings[name];
        Assert.InRange(defaultValue, minimum, maximum);
        foreach ((int value, int clamped) in new[] { (minimum - 1, minimum), (maximum + 1, maximum), (int.MinValue, minimum) })
        {
            Config draft = new();
            setting.Set(draft, value);
            Assert.Equal(name, Assert.Throws<ArgumentOutOfRangeException>(draft.Validate).ParamName);
            Config read = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(draft))!;
            Assert.Equal(clamped, setting.Get(read));
            read.Validate();
        }
    }

    [Theory]
    [MemberData(nameof(PlannedRanges))]
    public void EditorShowsValidatesAndResetsTheVisibleLimit(string name, int defaultValue, int minimum, int maximum) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        IntSetting setting = IntSettings[name];
        Config? saved = null;
        Config config = new() { DownloadPath = Path.Combine(directory.Path, "media") };
        setting.Set(config, maximum);
        SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
        try
        {
            string group = name is nameof(Config.PluginSourcesPerWorker) or nameof(Config.PluginSharedCrashIsolationThreshold)
                or nameof(Config.PluginConsecutiveFailedStartLimit) or nameof(Config.PluginExitDrainGraceSeconds)
                ? "SettingsWorkerBudgetsHeading" : "SettingsBackgroundPolicyGroup";
            OpenStorageGroup(editor, group);
            NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                control => AutomationProperties.GetAutomationId(control) == name + "Input");
            Assert.Equal(((decimal)minimum, (decimal)maximum, (decimal?)maximum), (input.Minimum, input.Maximum, input.Value));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));

            input.Text = (maximum + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            ClickSave(editor);
            Assert.True(editor.HasError);
            Assert.Null(saved);

            editor.ComposeRowMenu(input)!.ToModel().Entries.Single(entry => entry.CommandId == "settings.reset-default").Invoke!();
            Assert.Equal(defaultValue, input.Value);
            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "the V3 limit to save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(defaultValue, setting.Get(Assert.IsType<Config>(saved)));
        }
        finally { editor.EndLifetime(); }
    });

    private static void ClickSave(SettingsEditor editor)
    {
        Button save = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button =>
            ControlAutomationPeer.CreatePeerForElement(button)?.GetAutomationId() == "SaveSettingsButton");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void OpenStorageGroup(SettingsEditor editor, string name)
    {
        editor.SelectCategory("settings.worker-budgets");
        editor.FindControl<Expander>(name)!.IsExpanded = true;
    }

    [Theory]
    [InlineData(nameof(Config.CompletedMediaVerificationReadMiBPerMinute))]
    [InlineData(nameof(Config.FolderSourceHashReadMiBPerMinute))]
    public void ReadBudgetRowsUseThePerMinuteUnitInTheirAccessibleHelp(string name) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        try
        {
            Texts.SetLanguage("en");
            SettingsEditor editor = new(new Config()) { IsAvailable = true };
            try
            {
                OpenStorageGroup(editor, name == nameof(Config.FolderSourceHashReadMiBPerMinute)
                    ? "SettingsLimitsGroup" : "SettingsBackgroundPolicyGroup");
                NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                    control => AutomationProperties.GetAutomationId(control) == name + "Input");
                foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
                {
                    Texts.SetLanguage(language);
                    string unit = Texts.T("settings.unitMiBPerMinute");
                    Assert.False(string.IsNullOrWhiteSpace(unit));
                    string help = AutomationProperties.GetHelpText(input) ?? string.Empty;
                    Assert.StartsWith(unit + ". ", help, StringComparison.Ordinal);
                    Assert.False(help.StartsWith(Texts.T("settings.unitMiB") + ". ", StringComparison.Ordinal),
                        $"[{language}] {name} still used settings.unitMiB instead of settings.unitMiBPerMinute: {help}");
                }
            }
            finally { editor.EndLifetime(); }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    [Theory]
    [InlineData("settings.unitMilliseconds")]
    [InlineData("settings.unitMiBPerMinute")]
    [InlineData("settings.downloads.performanceTitle")]
    [InlineData("settings.downloads.performanceIntro")]
    [InlineData("budgets.group.catalogs")]
    [InlineData("budgets.group.archiveIndex")]
    [InlineData("budgets.group.backgroundPolicy")]
    [InlineData("budgets.group.backgroundPolicyIntro")]
    [InlineData("budgets.workersHint")]
    [InlineData("budgets.idleHint")]
    [InlineData("budgets.sourceHeapHint")]
    [InlineData("budgets.filterHeapHint")]
    [InlineData("budgets.pluginSourcesPerWorker")]
    [InlineData("budgets.pluginSourcesPerWorkerHint")]
    [InlineData("budgets.pluginSharedCrashIsolation")]
    [InlineData("budgets.pluginSharedCrashIsolationHint")]
    [InlineData("budgets.pluginConsecutiveFailedStarts")]
    [InlineData("budgets.pluginConsecutiveFailedStartsHint")]
    [InlineData("budgets.pluginExitDrainGraceSeconds")]
    [InlineData("budgets.pluginExitDrainGraceSecondsHint")]
    [InlineData("budgets.downloadTrimAfterJobs")]
    [InlineData("budgets.downloadTrimAfterJobsHint")]
    [InlineData("budgets.trayHostProbeMinutes")]
    [InlineData("budgets.trayHostProbeMinutesHint")]
    [InlineData("budgets.completionScanVisibleMilliseconds")]
    [InlineData("budgets.completionScanVisibleMillisecondsHint")]
    [InlineData("budgets.completionScanTrayMilliseconds")]
    [InlineData("budgets.completionScanTrayMillisecondsHint")]
    [InlineData("budgets.dirtyResourceBudget")]
    [InlineData("budgets.dirtyResourceBudgetHint")]
    [InlineData("budgets.verificationBacklog")]
    [InlineData("budgets.verificationBacklogHint")]
    [InlineData("budgets.sessionVerifiedHours")]
    [InlineData("budgets.sessionVerifiedHoursHint")]
    [InlineData("budgets.pluginWorkerShortLivedMiB")]
    [InlineData("budgets.pluginWorkerShortLivedMiBHint")]
    [InlineData("budgets.restoreStartWindowSeconds")]
    [InlineData("budgets.restoreStartWindowSecondsHint")]
    [InlineData("budgets.verificationReadBudget")]
    [InlineData("budgets.verificationReadBudgetHint")]
    [InlineData("budgets.verificationStartDelay")]
    [InlineData("budgets.verificationStartDelayHint")]
    [InlineData("budgets.hostRecoverySeconds")]
    [InlineData("budgets.hostRecoverySecondsHint")]
    [InlineData("budgets.followUpJitterSeconds")]
    [InlineData("budgets.followUpJitterSecondsHint")]
    [InlineData("settings.backgroundProfile")]
    [InlineData("settings.backgroundProfileHint")]
    public void NewTextsExistInEnglishAndGerman(string key)
    {
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.English[key]));
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
        Assert.Contains(BackgroundPolicyCatalog.Entries, entry => entry.Key == key);
    }

    [Theory]
    [InlineData("plugins.worker.restartedNotice")]
    [InlineData("plugins.worker.pausedNotice")]
    [InlineData("plugins.worker.crashIsolated")]
    [InlineData("plugins.worker.retryFailed")]
    public void WorkerRecoveryTextsExistInEnglishAndGerman(string key)
    {
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.English[key]));
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
    }

    [Fact]
    public void GroupResetTextExistsInEnglishAndGerman()
    {
        const string key = "settings.reset.group";
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.English[key]));
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
        Assert.Contains(SettingsResetCatalog.Entries, entry => entry.Key == key);
    }

    [Theory]
    [InlineData("settings.parallelDownloadsPerSource")]
    [InlineData("settings.parallelDownloadsPerSourceHint")]
    public void PerSourceDownloadLimitTextsExistInEnglishAndGerman(string key)
    {
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.English[key]));
        Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]));
    }

    [Theory]
    // The failed-start series must not raise the rolling restart budget: that budget also
    // counts crash restarts after successful starts and keeps its default for every value.
    [InlineData(1, 3, 1)]
    [InlineData(3, 3, 3)]
    [InlineData(6, 3, 6)]
    [InlineData(10, 3, 10)]
    public async Task PluginSessionAppliesConsecutiveFailedStartLimitToWorkerOptions(int configured, int expectedAutomaticRestarts, int expectedConsecutiveLimit)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using DownloadQueue queue = new(1, 1024 * 1024);
        Config config = new() { DownloadPath = Path.Combine(profile.Path, "media"), PluginConsecutiveFailedStartLimit = configured };
        await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None);
        Assert.Equal(expectedConsecutiveLimit, session.Runtime.Options.MaximumConsecutiveFailedStarts);
        Assert.Equal(expectedAutomaticRestarts, session.Runtime.Options.MaximumAutomaticRestarts);
    }

    [Fact]
    public async Task PluginSessionAppliesExitDrainGraceSecondsToWorkerOptions()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using DownloadQueue queue = new(1, 1024 * 1024);
        Config config = new() { DownloadPath = Path.Combine(profile.Path, "media"), PluginExitDrainGraceSeconds = 9 };
        await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None);
        Assert.Equal(9, session.Runtime.Options.ExitDrainGraceSeconds);
    }

    private static async Task Eventually(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for " + what + ".");
            await Task.Delay(5);
        }
    }

    private sealed class FakeBus : ITrayBusConnector
    {
        private int _connects, _queries;
        internal volatile bool Hosted = true, IconRegistered = true, FailConnect, HangQueries;
        internal Action? BeforeSubscription { get; set; }
        internal List<FakeConnection> Connections { get; } = new();
        internal int Connects => Volatile.Read(ref _connects);
        internal int Queries => Volatile.Read(ref _queries);
        internal void CountQuery() => Interlocked.Increment(ref _queries);

        public Task<ITrayBusConnection> ConnectAsync()
        {
            Interlocked.Increment(ref _connects);
            if (FailConnect) return Task.FromException<ITrayBusConnection>(new InvalidOperationException("no bus"));
            FakeConnection connection = new(this);
            lock (Connections) Connections.Add(connection);
            return Task.FromResult<ITrayBusConnection>(connection);
        }
    }

    private sealed class FakeConnection(FakeBus bus) : ITrayBusConnection
    {
        private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<Action> _watchers = new();
        internal bool Disposed { get; private set; }
        internal int ActiveSubscriptions { get { lock (_watchers) return _watchers.Count; } }
        public Task Disconnected => _disconnected.Task;

        public Task<bool> QueryAsync(int processId)
        {
            Assert.Equal(123, processId);
            if (Disposed) return Task.FromException<bool>(new ObjectDisposedException(nameof(FakeConnection)));
            bus.CountQuery();
            return bus.HangQueries ? new TaskCompletionSource<bool>().Task : Task.FromResult(bus.Hosted && bus.IconRegistered);
        }

        public Task<IDisposable> WatchAsync(Action changed)
        {
            bus.BeforeSubscription?.Invoke();
            lock (_watchers) _watchers.Add(changed);
            return Task.FromResult<IDisposable>(new Subscription(this, changed));
        }

        internal void Signal()
        {
            Action[] watchers;
            lock (_watchers) watchers = _watchers.ToArray();
            foreach (Action watcher in watchers) watcher();
        }

        internal void Restart() => _disconnected.TrySetResult();

        public void Dispose()
        {
            Disposed = true;
            lock (_watchers) _watchers.Clear();
            _disconnected.TrySetResult();
        }

        private sealed class Subscription(FakeConnection owner, Action changed) : IDisposable
        {
            public void Dispose() { lock (owner._watchers) owner._watchers.Remove(changed); }
        }
    }
}
