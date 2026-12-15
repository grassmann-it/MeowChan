using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadWaveMemoryTrimTests
{
    private const long MiB = 1024L * 1024;

    [Fact]
    public void VisibleWaveDebouncesTrimUntilQuietAndCancelsWhenNewDownloadsStart()
    {
        FakeTimeProvider clock = new();
        bool idle = false;
        long received = 0;
        (int Active, long Finished) progress = (4, 0);
        int idleReleases = 0, visibleTrims = 0, hiddenRearms = 0;

        using DownloadWaveMemoryCoordinator coordinator = new(
            clock,
            () => idle,
            () => received,
            () => progress,
            () => idleReleases++,
            () => visibleTrims++,
            () => hiddenRearms++);
        coordinator.Configure(thresholdMiB: 16, delaySeconds: 15, afterJobs: 32);

        // Mid-wave: never trims or arms a quiet timer.
        received = 20 * MiB;
        coordinator.Observe(activeDownloads: 4);
        Assert.False(coordinator.HasPendingQuietTrim);
        Assert.Equal((0, 0, 0), (idleReleases, visibleTrims, hiddenRearms));

        // Wave drains past threshold: transient caches drop right away; compaction waits for 15 s of quiet.
        idle = true;
        progress = (0, 12);
        coordinator.Observe(activeDownloads: 0);
        Assert.True(coordinator.HasPendingQuietTrim);
        Assert.Equal((1, 0, 0), (idleReleases, visibleTrims, hiddenRearms));

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(0, visibleTrims);

        // New downloads start during the quiet wait: timer is cancelled immediately.
        idle = false;
        progress = (2, 12);
        coordinator.Observe(activeDownloads: 2);
        Assert.False(coordinator.HasPendingQuietTrim);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(0, visibleTrims);

        // Second wave drains: wait the full 15 s quiet window, then trim once.
        idle = true;
        received = 30 * MiB;
        progress = (0, 20);
        coordinator.Observe(activeDownloads: 0);
        Assert.True(coordinator.HasPendingQuietTrim);
        Assert.Equal(2, idleReleases);

        clock.Advance(TimeSpan.FromSeconds(14));
        Assert.Equal(0, visibleTrims);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(coordinator.HasPendingQuietTrim);
        Assert.Equal((3, 1, 0), (idleReleases, visibleTrims, hiddenRearms));

        // Repeated idle observations without new work do not re-trigger.
        coordinator.Observe(activeDownloads: 0);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, visibleTrims);
    }

    [Fact]
    public void FailedOrRestoredJobWaveWithZeroReceivedBytesTriggersPostWaveTrim()
    {
        FakeTimeProvider clock = new();
        bool idle = true;
        long received = 0;
        (int Active, long Finished) progress = (0, 0);
        int idleReleases = 0, visibleTrims = 0;

        using DownloadWaveMemoryCoordinator coordinator = new(
            clock,
            () => idle,
            () => received,
            () => progress,
            () => idleReleases++,
            () => visibleTrims++,
            () => { });
        coordinator.Configure(thresholdMiB: 16, delaySeconds: 15, afterJobs: 32);

        // 32 failed/restored jobs finished between projection ticks with 0 wire bytes.
        progress = (0, 32);
        coordinator.Observe(activeDownloads: 0);
        Assert.True(coordinator.HasPendingQuietTrim);
        Assert.Equal(1, idleReleases);
        Assert.Equal(0, visibleTrims);

        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(1, visibleTrims);
    }

    [Fact]
    public void ZeroThresholdDisablesVisibleTrimAndZeroDelayRunsImmediately()
    {
        FakeTimeProvider clock = new();
        long received = 64 * MiB;
        (int Active, long Finished) progress = (0, 100);
        int idleReleases = 0, visibleTrims = 0;

        using DownloadWaveMemoryCoordinator coordinator = new(
            clock,
            () => true,
            () => received,
            () => progress,
            () => idleReleases++,
            () => visibleTrims++,
            () => { });

        coordinator.Configure(thresholdMiB: 0, delaySeconds: 15, afterJobs: 32);
        coordinator.Observe(activeDownloads: 0);
        Assert.False(coordinator.HasPendingQuietTrim);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal((0, 0), (idleReleases, visibleTrims));

        // Re-enabling with delay 0 returns memory immediately once a wave finishes.
        coordinator.Configure(thresholdMiB: 16, delaySeconds: 0, afterJobs: 32);
        coordinator.Observe(activeDownloads: 0);
        Assert.False(coordinator.HasPendingQuietTrim);
        Assert.Equal((1, 1), (idleReleases, visibleTrims));
    }

    [Fact]
    public void HidingWindowOrDisposingCancelsPendingVisibleTrimAndUsesHiddenPath()
    {
        FakeTimeProvider clock = new();
        long received = 20 * MiB;
        (int Active, long Finished) progress = (0, 10);
        int idleReleases = 0, visibleTrims = 0, hiddenRearms = 0;

        DownloadWaveMemoryCoordinator coordinator = new(
            clock,
            () => true,
            () => received,
            () => progress,
            () => idleReleases++,
            () => visibleTrims++,
            () => hiddenRearms++);
        coordinator.Configure(thresholdMiB: 16, delaySeconds: 15, afterJobs: 32);

        coordinator.Observe(activeDownloads: 0);
        Assert.True(coordinator.HasPendingQuietTrim);

        // Hiding cancels the pending visible trim and immediately trims idle state.
        coordinator.SetWindowVisible(false);
        Assert.False(coordinator.HasPendingQuietTrim);
        Assert.Equal(2, idleReleases);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, visibleTrims);

        // A wave completing while hidden re-arms the tray trim instead of running a visible trim.
        received = 40 * MiB;
        progress = (0, 20);
        coordinator.Observe(activeDownloads: 0);
        Assert.Equal((3, 0, 1), (idleReleases, visibleTrims, hiddenRearms));

        // Disposing while a visible quiet timer is armed cancels it cleanly.
        coordinator.SetWindowVisible(true);
        received = 60 * MiB;
        progress = (0, 30);
        coordinator.Observe(activeDownloads: 0);
        Assert.True(coordinator.HasPendingQuietTrim);
        coordinator.Dispose();
        Assert.False(coordinator.HasPendingQuietTrim);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, visibleTrims);
    }

    [Fact]
    public void AdditionalDownloadsDuringQuietWindowExtendTheQuietWait()
    {
        FakeTimeProvider clock = new();
        long received = 20 * MiB;
        (int Active, long Finished) progress = (0, 40);
        int visibleTrims = 0;

        using DownloadWaveMemoryCoordinator coordinator = new(
            clock,
            () => true,
            () => received,
            () => progress,
            () => { },
            () => visibleTrims++,
            () => { });
        coordinator.Configure(thresholdMiB: 16, delaySeconds: 15, afterJobs: 32);

        coordinator.Observe(activeDownloads: 0);
        Assert.True(coordinator.HasPendingQuietTrim);

        // Short extra downloads complete during the quiet wait without an intervening Observe.
        progress = (0, 42);
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(0, visibleTrims);
        Assert.True(coordinator.HasPendingQuietTrim);

        // One full quiet window later with no further changes triggers the trim.
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(1, visibleTrims);
        Assert.False(coordinator.HasPendingQuietTrim);
    }

    public static TheoryData<string, int, int, int> WaveSettings => new()
    {
        { nameof(Config.DownloadWaveTrimThresholdMiB), Config.DownloadWaveTrimThresholdMiBDefault, Config.DownloadWaveTrimThresholdMiBMinimum, Config.DownloadWaveTrimThresholdMiBMaximum },
        { nameof(Config.DownloadWaveTrimDelaySeconds), Config.DownloadWaveTrimDelaySecondsDefault, Config.DownloadWaveTrimDelaySecondsMinimum, Config.DownloadWaveTrimDelaySecondsMaximum },
    };

    private static int ReadSetting(Config config, string name) => name switch
    {
        nameof(Config.DownloadWaveTrimThresholdMiB) => config.DownloadWaveTrimThresholdMiB,
        nameof(Config.DownloadWaveTrimDelaySeconds) => config.DownloadWaveTrimDelaySeconds,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    private static void WriteSetting(Config config, string name, int value)
    {
        switch (name)
        {
            case nameof(Config.DownloadWaveTrimThresholdMiB): config.DownloadWaveTrimThresholdMiB = value; break;
            case nameof(Config.DownloadWaveTrimDelaySeconds): config.DownloadWaveTrimDelaySeconds = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    [Theory]
    [MemberData(nameof(WaveSettings))]
    public void WaveTrimSettingsValidateClampSurviveTransferAndWorkInEditor(string name, int defaultValue, int minimum, int maximum)
    {
        Assert.Equal(defaultValue, ReadSetting(JsonSerializer.Deserialize<Config>("{}")!, name));
        Assert.Equal(defaultValue, ReadSetting(new Config(), name));

        foreach (int value in new[] { minimum, maximum, defaultValue + 1 })
        {
            Config original = new();
            WriteSetting(original, name, value);
            original.Validate();
            Config imported = SettingsTransfer.Export(original, "1.2.0").Deserialize<Config>()!;
            Config applied = new();
            applied.CopySettingsFieldsFrom(imported);
            Config copied = new();
            copied.CopyFrom(applied);
            foreach (Config config in new[] { imported, applied, copied, copied.Clone() })
                Assert.Equal(value, ReadSetting(config, name));
        }

        foreach ((int invalid, int clamped) in new[] { (minimum - 1, minimum), (maximum + 1, maximum) })
        {
            Config draft = new();
            WriteSetting(draft, name, invalid);
            Assert.Equal(name, Assert.Throws<ArgumentOutOfRangeException>(draft.Validate).ParamName);
            Config read = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(draft))!;
            Assert.Equal(clamped, ReadSetting(read, name));
            read.Validate();
        }

        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            Config? saved = null;
            Config config = new() { DownloadPath = Path.Combine(directory.Path, "media") };
            WriteSetting(config, name, maximum);
            SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
            try
            {
                Assert.True(editor.RevealSetting(name));
                NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                    control => AutomationProperties.GetAutomationId(control) == name + "Input");
                Assert.Equal(((decimal)minimum, (decimal)maximum, (decimal?)maximum), (input.Minimum, input.Maximum, input.Value));
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));

                editor.ComposeRowMenu(input)!.ToModel().Entries.Single(entry => entry.CommandId == "settings.reset-default").Invoke!();
                Assert.Equal(defaultValue, input.Value);

                Button save = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button =>
                    ControlAutomationPeer.CreatePeerForElement(button)?.GetAutomationId() == "SaveSettingsButton");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "the wave trim limit to save"));
                Assert.False(editor.HasError, editor.ErrorMessage);
                Assert.Equal(defaultValue, ReadSetting(Assert.IsType<Config>(saved), name));
            }
            finally { editor.EndLifetime(); }
        });
    }

    [Theory]
    [InlineData("budgets.downloadWaveTrimThresholdMiB", false)]
    [InlineData("budgets.downloadWaveTrimThresholdMiBHint", true)]
    [InlineData("budgets.downloadWaveTrimDelaySeconds", false)]
    [InlineData("budgets.downloadWaveTrimDelaySecondsHint", true)]
    public void WaveTrimTextsExistInBuiltInAndAllBundledLanguagePacks(string key, bool hasRangePlaceholders)
    {
        string english = BuiltInCatalog.English[key];
        string german = BuiltInCatalog.German[key];
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.False(string.IsNullOrWhiteSpace(german));
        Assert.NotEqual(english, german);
        Assert.Contains(BackgroundPolicyCatalog.Entries, entry => entry.Key == key);

        string[] codes = Texts.BundledPackCodes().ToArray();
        Assert.Equal(10, codes.Length);
        foreach (string code in codes)
        {
            using Stream? packStream = Texts.OpenBundledPack(code);
            Assert.NotNull(packStream);
            using JsonDocument document = JsonDocument.Parse(packStream);
            JsonElement strings = document.RootElement.GetProperty("strings");
            Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code} is missing '{key}'.");
            string text = value.GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual(english, text);
            if (hasRangePlaceholders)
            {
                string formatted = string.Format(System.Globalization.CultureInfo.InvariantCulture, text, 16, 0, 1024);
                Assert.DoesNotContain("{0}", formatted);
                Assert.DoesNotContain("{1}", formatted);
                Assert.DoesNotContain("{2}", formatted);
            }
        }
    }
}
