using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Boards.Base;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class AdaptiveWatchRecheckTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private const string ThreadUrl = "https://boards.4chan.org/g/thread/123";

    [Fact]
    public async Task ADesktopWatchUsesAdaptiveDefaultsAndCanSwitchToItsFixedProfileInterval()
    {
        using var profile = new TempDirectory();
        string media = Path.Combine(profile.Path, "media");
        var config = new Config { AutomaticUpdateChecks = false, DownloadsPaused = false, DownloadPath = media, RecheckTimer = 75 };
        config.SaveConfig(profile.Path);
        Directory.CreateDirectory(media);
        string settingsPath = Path.Combine(profile.Path, "settings.json");
        JsonObject legacySettings = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        legacySettings.Remove(nameof(Config.AdaptiveRecheckEnabled));
        legacySettings.Remove(nameof(Config.AdaptiveRecheckStartSeconds));
        legacySettings.Remove(nameof(Config.AdaptiveRecheckMinimumSeconds));
        legacySettings.Remove(nameof(Config.AdaptiveRecheckMaximumSeconds));
        File.WriteAllText(settingsPath, legacySettings.ToJsonString());
        var clock = new CheckClock();
        using var transport = new ThreadTransport(check => Posts(hasReply: check > 1));
        using var client = new HttpClient(transport, disposeHandler: false);
        await using var host = new DesktopSessionHost(profile.Path, [new ClockedBoard(client, clock)], downloadClock: clock);
        await host.StartAsync().WaitAsync(Deadline);
        Assert.True(host.Config.AdaptiveRecheckEnabled);
        Assert.Equal((60, 10, 900), (host.Config.AdaptiveRecheckStartSeconds,
            host.Config.AdaptiveRecheckMinimumSeconds, host.Config.AdaptiveRecheckMaximumSeconds));
        Assert.NotNull((await host.AddAsync(ThreadUrl).WaitAsync(Deadline)).WatchId);

        await clock.ExpectAsync(60);
        clock.Advance();
        await clock.ExpectAsync(10);

        Config fixedSettings = host.Config.Clone();
        fixedSettings.AdaptiveRecheckEnabled = false;
        await host.ApplySettingsAsync(fixedSettings).WaitAsync(Deadline);
        clock.Advance();
        await clock.ExpectAsync(75);
        clock.Advance();
        await clock.ExpectAsync(75);
        Assert.Equal(4, transport.ThreadChecks);
    }

    [Fact]
    public async Task SavedHttpDeadlinesSwitchARunningClientWithoutRestart()
    {
        using var profile = new TempDirectory();
        string media = Path.Combine(profile.Path, "media");
        new Config { AutomaticUpdateChecks = false, DownloadsPaused = false, DownloadPath = media }.SaveConfig(profile.Path);
        Directory.CreateDirectory(media);
        MeowChan.Http.HttpDeadlineSettings previous = MeowChan.Http.HttpDeadlineSettings.Current;
        try
        {
            using var transport = new ThreadTransport(_ => Posts(hasReply: false));
            using var client = new HttpClient(transport, disposeHandler: false);
            await using var host = new DesktopSessionHost(profile.Path, [new ClockedBoard(client, new CheckClock())]);
            await host.StartAsync().WaitAsync(Deadline);
            // Created before the setting is saved, like every long-lived session policy.
            var running = new MeowChan.Http.RequestPolicyState();
            Assert.Equal((10, 60), ((int)running.HeaderDeadline.TotalSeconds, (int)running.OverallDeadline.TotalSeconds));

            Config draft = host.Config.Clone();
            draft.HttpHeaderDeadlineSeconds = 30;
            draft.HttpOverallDeadlineSeconds = 90;
            draft.HttpBodyIdleDeadlineSeconds = 45;
            Assert.True(await host.ApplySettingsAsync(draft).WaitAsync(Deadline));

            Assert.Equal((30, 90), ((int)running.HeaderDeadline.TotalSeconds, (int)running.OverallDeadline.TotalSeconds));
            Assert.Equal(TimeSpan.FromSeconds(45), MeowChan.Http.HttpDeadlineSettings.Current.BodyIdle);
        }
        finally { MeowChan.Http.HttpDeadlineSettings.Current = previous; }
    }

    [Fact]
    public async Task ASettingsDraftThatAskedToResetTheWideSidebarChoicesResetsThemInTheSession()
    {
        using var profile = new TempDirectory();
        string media = Path.Combine(profile.Path, "media");
        new Config
        {
            AutomaticUpdateChecks = false, DownloadsPaused = false, DownloadPath = media,
            ReaderMediaSidebarClosedWide = true, TaggingPagePanelClosedWide = true,
            DownloadsInspectorClosedWide = true, BooruMediaSidebarClosedWide = true,
        }.SaveConfig(profile.Path);
        Directory.CreateDirectory(media);
        using var transport = new ThreadTransport(_ => Posts(hasReply: false));
        using var client = new HttpClient(transport, disposeHandler: false);
        await using var host = new DesktopSessionHost(profile.Path, [new ClockedBoard(client, new CheckClock())]);
        await host.StartAsync().WaitAsync(Deadline);
        Assert.True(host.Config.ReaderMediaSidebarClosedWide);

        Config draft = host.Config.Clone();
        draft.WideSidebarResetRequested = true;
        Assert.True(await host.ApplySettingsAsync(draft).WaitAsync(Deadline));

        Assert.False(host.Config.ReaderMediaSidebarClosedWide);
        Assert.False(host.Config.TaggingPagePanelClosedWide);
        Assert.False(host.Config.DownloadsInspectorClosedWide);
        Assert.False(host.Config.BooruMediaSidebarClosedWide);
        Assert.False(host.Config.WideSidebarResetRequested); // the request is draft state, never kept by the live configuration
    }

    [Fact]
    public async Task ThreadErrorsBackOffAfterAReplyAndRecoveryResetsTheFailureDelay()
    {
        using var directory = new TempDirectory();
        var clock = new CheckClock();
        using var transport = new ThreadTransport(check => check switch
        {
            1 => Posts(hasReply: false),
            2 => Posts(hasReply: true),
            >= 3 and <= 10 or 13 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            11 => throw new SourceCheckDeferredException(clock.GetUtcNow().AddMinutes(30), "retry_after",
                initialNoSend: false, new HttpRequestException("The source requested a longer cooldown.")),
            _ => new HttpResponseMessage(HttpStatusCode.NotModified)
        });
        using var client = new HttpClient(transport, disposeHandler: false);
        var board = new ClockedBoard(client, clock);
        var thread = new ClockedThread(board.GetBoard(new Uri("https://boards.4chan.org/g/")), new Uri(ThreadUrl), clock);
        await using var queue = new DownloadQueue(1, 1024 * 1024, timeProvider: clock) { AdaptiveRecheck = new(10, 60, 900) };
        int[] expectedSeconds = [60, 10, 20, 40, 80, 160, 320, 640, 900, 900, 1800, 20, 40];
        try
        {
            thread.StartMonitoring(queue, directory.Path, TimeSpan.FromSeconds(75));
            for (int index = 0; index < expectedSeconds.Length; index++)
            {
                await clock.ExpectAsync(expectedSeconds[index]);
                Assert.Equal(index is >= 2 and <= 10 or 12, thread.LastCheckFailure != null);
                if (index < expectedSeconds.Length - 1) clock.Advance();
            }
            Assert.Equal(expectedSeconds.Length, transport.ThreadChecks);
        }
        finally
        {
            await thread.StopMonitoringAsync().WaitAsync(Deadline);
            await queue.StopAllAsync().WaitAsync(Deadline);
        }
    }

    [Theory]
    [InlineData("""{"AdaptiveRecheckMinimumSeconds":9}""")]
    [InlineData("""{"AdaptiveRecheckMinimumSeconds":61}""")]
    [InlineData("""{"AdaptiveRecheckMaximumSeconds":59}""")]
    [InlineData("""{"AdaptiveRecheckMaximumSeconds":3601}""")]
    public void ProfileValidationRejectsUnorderedOrOutOfRangeIntervals(string json) =>
        Assert.Throws<ArgumentOutOfRangeException>(ReadConfig(json).Validate);

    [Fact]
    public void SettingsEditorValidatesPersistsAndResetsTheAdaptiveSchedule() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var profile = new TempDirectory();
        Config config = new() { DownloadPath = Path.Combine(profile.Path, "media") };
        Config? saved = null;
        var editor = new SettingsEditor(config, candidate =>
        {
            candidate.SaveConfig(profile.Path);
            saved = candidate;
            return Task.CompletedTask;
        }) { IsAvailable = true };
        try
        {
            editor.SelectCategory("settings.downloads");
            editor.FindControl<Expander>("SettingsDownloadsMoreGroup")!.IsExpanded = true;
            ToggleSwitch enabled = Find<ToggleSwitch>(editor, "AdaptiveRecheckEnabledInput");
            NumericUpDown start = Find<NumericUpDown>(editor, "AdaptiveRecheckStartSecondsInput");
            NumericUpDown min = Find<NumericUpDown>(editor, "AdaptiveRecheckMinimumSecondsInput");
            NumericUpDown max = Find<NumericUpDown>(editor, "AdaptiveRecheckMaximumSecondsInput");
            NumericUpDown interval = editor.FindControl<NumericUpDown>("RecheckTimerInput")!;
            Button save = Find<Button>(editor, "SaveSettingsButton");
            Assert.True(enabled.IsChecked);
            Assert.Equal((60m, 10m, 900m), (start.Value, min.Value, max.Value));
            min.Value = 70;
            string? intervalText = interval.Text;
            interval.Text = "invalid";
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.HasError);
            Assert.Null(saved);
            Assert.True(editor.FindControl<TextBlock>("AdaptiveRecheckMinimumSecondsInputError")!.IsVisible);

            interval.Text = intervalText;
            start.Value = 80;
            max.Value = 400;
            enabled.IsChecked = false;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "adaptive settings save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.NotNull(saved);
            Config stored = Config.LoadConfig(profile.Path);
            Assert.False(stored.AdaptiveRecheckEnabled);
            Assert.Equal((80, 70, 400), (stored.AdaptiveRecheckStartSeconds,
                stored.AdaptiveRecheckMinimumSeconds, stored.AdaptiveRecheckMaximumSeconds));
            Config portable = ReadConfig(SettingsTransfer.Export(stored, "1.2.0").ToJsonString());
            Assert.False(portable.AdaptiveRecheckEnabled);
            Assert.Equal((80, 70, 400), (portable.AdaptiveRecheckStartSeconds,
                portable.AdaptiveRecheckMinimumSeconds, portable.AdaptiveRecheckMaximumSeconds));

            editor.ResetDraft(SettingsEditor.SettingsResetScope.Downloads);
            Assert.True(enabled.IsChecked);
            Assert.Equal((60m, 10m, 900m), (start.Value, min.Value, max.Value));
        }
        finally { editor.EndLifetime(); }
    });

    private static Config ReadConfig(string json) => JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;

    [Fact]
    public void AdaptiveIntervalsStackBelowTheirLabelsAndFollowTheToggle() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var profile = new TempDirectory();
        using SettingsEditor editor = new(new Config { DownloadPath = profile.Path, WorkspaceMode = "Advanced" }) { IsAvailable = true };
        Window window = new() { Width = 600, Height = 700, Content = editor };
        try
        {
            window.Show();
            editor.SelectCategory("settings.downloads");
            editor.FindControl<Expander>("SettingsDownloadsMoreGroup")!.IsExpanded = true;
            BooruReviewTestPlatform.Resize(window, 600);
            ToggleSwitch enabled = Find<ToggleSwitch>(editor, "AdaptiveRecheckEnabledInput");
            Assert.True(enabled.IsEffectivelyVisible && enabled.IsEnabled);
            NumericUpDown[] inputs = new[] { "Start", "Minimum", "Maximum" }
                .Select(part => Find<NumericUpDown>(editor, "AdaptiveRecheck" + part + "SecondsInput"))
                .ToArray();

            CheckRows(narrow: true);
            // The fixed interval says that it is only the fallback while the adaptive schedule decides.
            TextBlock fallback = editor.FindControl<TextBlock>("RecheckFallbackNote")!;
            Assert.True(fallback.IsEffectivelyVisible);
            Assert.Equal(Texts.T("settings.recheckFallbackHint"), fallback.Text);
            enabled.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(editor.AdaptiveRecheckEnabled);
            Assert.All(inputs, input => Assert.False(input.IsEffectivelyVisible));
            Assert.False(fallback.IsEffectivelyVisible);
            enabled.IsChecked = true;
            BooruReviewTestPlatform.Resize(window, 600);
            Assert.True(editor.AdaptiveRecheckEnabled);
            Assert.True(fallback.IsEffectivelyVisible);
            CheckRows(narrow: true);
            BooruReviewTestPlatform.Resize(window, 1280);
            CheckRows(narrow: false);

            void CheckRows(bool narrow)
            {
                Assert.All(inputs, input =>
                {
                    DockPanel value = Assert.IsType<DockPanel>(input.Parent);
                    StackPanel field = Assert.IsType<StackPanel>(value.Parent);
                    Grid row = Assert.IsType<Grid>(field.Parent);
                    Control label = row.Children[0];
                    Assert.True(Assert.IsType<Border>(row.Parent).IsEffectivelyVisible);
                    Assert.True(input.IsEffectivelyVisible && input.IsEnabled);
                    Assert.True(input.Bounds.Width > 0 && input.Bounds.Height > 0, $"{input.Name} has bounds {input.Bounds}.");
                    Assert.Equal(2, row.RowDefinitions.Count);
                    Assert.Equal(0, Grid.GetRow(label));
                    Assert.Equal(narrow ? 1 : 0, Grid.GetRow(field));
                    Assert.Equal(narrow ? 0 : 1, Grid.GetColumn(field));
                    if (narrow)
                    {
                        Assert.True(field.Bounds.Top >= label.Bounds.Bottom,
                            $"{input.Name} field {field.Bounds} overlaps its label {label.Bounds}.");
                        Assert.InRange(Math.Abs(field.Bounds.Left - label.Bounds.Left), 0, 1);
                    }
                    else
                    {
                        Assert.True(field.Bounds.Left >= label.Bounds.Right,
                            $"{input.Name} field {field.Bounds} overlaps its label {label.Bounds}.");
                        Assert.Equal(SettingsRowFactory.ControlColumnWidth, field.Bounds.Width);
                    }
                });
            }
        }
        finally { window.Close(); }
    });

    private static T Find<T>(SettingsEditor editor, string id) where T : Control =>
        Assert.Single(editor.GetLogicalDescendants().OfType<T>(),
            control => ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId() == id);

    private static HttpResponseMessage Posts(bool hasReply) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(hasReply ? """{"posts":[{"no":123},{"no":124}]}""" : """{"posts":[{"no":123}]}""")
    };

    private sealed class ThreadTransport(Func<int, HttpResponseMessage> next) : HttpMessageHandler
    {
        internal int ThreadChecks { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/boards.json")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"boards":[{"board":"g","title":"Technology"}]}""")
                });
            Assert.Equal("/g/thread/123.json", request.RequestUri.AbsolutePath);
            return Task.FromResult(next(++ThreadChecks));
        }
    }

    private sealed class ClockedBoard(HttpClient client, CheckClock clock) : FourChanImageBoard(client)
    {
        public override IThread GetThread(Uri threadUri) => new ClockedThread(
            GetBoard(new Uri("https://boards.4chan.org/g/")), threadUri, clock);
    }

    private sealed class ClockedThread(IBoard board, Uri threadUri, CheckClock clock) : FourChanThread(board, threadUri)
    {
        protected override Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken) =>
            clock.WaitAsync(interval, cancellationToken);
    }

    private sealed class CheckClock : TimeProvider
    {
        private readonly Channel<(TimeSpan Delay, TaskCompletionSource Release)> _waits =
            Channel.CreateUnbounded<(TimeSpan, TaskCompletionSource)>();
        private (TimeSpan Delay, TaskCompletionSource Release) _current;
        private long _ticks;

        // The catalog-aware path subtracts monotonic elapsed time, while a deferred
        // reply sets a wall-clock deadline. Advance both only when the test releases a check.
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

        internal Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(_waits.Writer.TryWrite((delay, release)));
            return release.Task.WaitAsync(cancellationToken);
        }

        internal async Task ExpectAsync(int seconds)
        {
            _current = await _waits.Reader.ReadAsync().AsTask().WaitAsync(Deadline);
            Assert.Equal(TimeSpan.FromSeconds(seconds), _current.Delay);
        }

        internal void Advance()
        {
            Interlocked.Add(ref _ticks, _current.Delay.Ticks);
            _current.Release.SetResult();
        }
    }
}
