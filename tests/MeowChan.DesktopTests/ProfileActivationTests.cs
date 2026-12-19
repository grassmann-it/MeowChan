using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ProfileActivationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicateLaunchRestoresTheSameWindowBeforeAcknowledging(bool separateProcess)
    {
        // The real launcher regression isolates the secondary's log directory with XDG_STATE_HOME.
        // The same pipe and dispatcher path is also exercised in-process on other desktop platforms.
        if (separateProcess && !OperatingSystem.IsLinux()) return;
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, main) =>
        {
            ClassicDesktopStyleApplicationLifetime lifetime = new()
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
                MainWindow = main
            };
            App.EnableProfileActivation(lifetime, main);
            try
            {
                main.WindowState = WindowState.Maximized;
                main.WindowState = WindowState.Minimized;
                main.Hide();
                main.ShowInTaskbar = false;
                Assert.True(main.ShellHidden);
                Assert.True(ProfileActivation.HasContendingLease(host.ProfileDirectory));

                if (separateProcess) await AssertLaunchAsync(host.ProfileDirectory);
                else Assert.True(await ProfileActivation.TryActivateAsync(host.ProfileDirectory));

                Assert.Same(main, lifetime.MainWindow);
                Assert.True(main.IsVisible);
                Assert.True(main.ShowInTaskbar);
                Assert.Equal(WindowState.Maximized, main.WindowState);
                Assert.False(main.ShellHidden);
                // An already visible window must acknowledge a second activation, too.
                Assert.True(await ProfileActivation.TryActivateAsync(host.ProfileDirectory));
            }
            finally { lifetime.MainWindow = null; }
        });
    }

    [Fact]
    public async Task ALeaseWithoutAnAcknowledgingWindowDoesNotReportSuccess()
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "owned"), other = Path.Combine(root, "other");
        using ProfileLease lease = ProfileLease.Acquire(profile);
        Directory.CreateDirectory(other);
        const string settings = """{"ProfileActivationTimeoutMilliseconds":100}""";
        File.WriteAllText(Path.Combine(profile, "settings.json"), settings);
        File.WriteAllText(Path.Combine(other, "settings.json"), settings);

        Assert.True(ProfileActivation.HasContendingLease(profile));
        Assert.False(await ProfileActivation.TryActivateAsync(profile));

        int requests = 0;
        using ProfileActivation? listener = ProfileActivation.TryListen(profile, _ =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(false);
        });
        Assert.NotNull(listener);
        Assert.False(await ProfileActivation.TryActivateAsync(other));
        Assert.Equal(0, Volatile.Read(ref requests));
        Assert.False(await ProfileActivation.TryActivateAsync(profile));
        Assert.Equal(1, Volatile.Read(ref requests));
    }

    [Fact]
    public async Task AFailingWindowCallbackDoesNotStopTheListenerFromServingTheNextLaunch()
    {
        using TempDirectory temp = new();
        string profile = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        int requests = 0;
        using ProfileActivation? listener = ProfileActivation.TryListen(profile, _ =>
            Interlocked.Increment(ref requests) == 1 ? throw new NullReferenceException("window callback") : Task.FromResult(true));
        Assert.NotNull(listener);

        Assert.False(await ProfileActivation.TryActivateAsync(profile));
        Assert.True(await ProfileActivation.TryActivateAsync(profile));
        Assert.Equal(2, Volatile.Read(ref requests));
    }

    [Fact]
    public async Task TimeSpentBeforeTheHandoffCountsAgainstTheActivationBudget()
    {
        using TempDirectory temp = new();
        string profile = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        int requests = 0;
        using ProfileActivation? listener = ProfileActivation.TryListen(profile, _ =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(true);
        });
        Assert.NotNull(listener);

        long startedLongAgo = Stopwatch.GetTimestamp() - 10 * Stopwatch.Frequency;
        Assert.False(await ProfileActivation.TryActivateAsync(profile, startedLongAgo));
        Assert.Equal(0, Volatile.Read(ref requests));
        Assert.True(await ProfileActivation.TryActivateAsync(profile));
    }

    [Theory]
    [InlineData(null, 1500)]
    [InlineData(-5, 100)]
    [InlineData(350, 350)]
    [InlineData(50_000, 1500)]
    public void ActivationBudgetUsesTheSameBoundsInTheLauncherAndTheProfile(int? saved, int expected)
    {
        using TempDirectory temp = new();
        string profile = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string json = saved is int value ? $$"""{"ProfileActivationTimeoutMilliseconds":{{value}}}""" : "{}";
        File.WriteAllText(Path.Combine(profile, "settings.json"), json);

        Assert.Equal(TimeSpan.FromMilliseconds(expected), Config.ReadProfileActivationTimeout(profile));
        Config config = Config.LoadConfig(profile);
        Assert.Equal(expected, config.ProfileActivationTimeoutMilliseconds);
        Assert.Equal(expected, config.Clone().ProfileActivationTimeoutMilliseconds);
        Config copied = new();
        copied.CopyFrom(config);
        Assert.Equal(expected, copied.ProfileActivationTimeoutMilliseconds);
        Assert.Equal(expected, SettingsTransfer.Export(config).Deserialize(ConfigJsonContext.Default.Config)!
            .ProfileActivationTimeoutMilliseconds);
    }

    [Fact]
    public void UriAndCliReachTheDownloadsAdmissionAndReadOnlyPreview()
    {
        if (!OperatingSystem.IsLinux()) return;
        const string url = "https://boards.4chan.org/g/thread/123";
        using var handler = new OfflineHandler();
        using var http = new HttpClient(handler, disposeHandler: false);
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, main) =>
        {
            ClassicDesktopStyleApplicationLifetime lifetime = new()
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
                MainWindow = main
            };
            App.EnableProfileActivation(lifetime, main);
            try
            {
                Assert.Equal(MainWindow.WorkspacePage.Status, main.SelectedPage);
                var (openExit, openJson, _, _) = await LaunchAsync(host.ProfileDirectory, "open", url, "--json");
                Assert.Equal(0, openExit);
                using (JsonDocument result = JsonDocument.Parse(openJson))
                    Assert.Equal("preview", result.RootElement.GetProperty("results")[0].GetProperty("code").GetString());
                Assert.Empty(host.Projection.View.Threads);

                string link = $"meowchan://add?url={Uri.EscapeDataString(url)}&url=https%3A%2F%2Fexample.invalid%2F";
                var (addExit, addJson, _, _) = await LaunchAsync(host.ProfileDirectory, link, "--json");
                Assert.Equal(1, addExit);
                using (JsonDocument result = JsonDocument.Parse(addJson))
                {
                    Assert.Equal(1, result.RootElement.GetProperty("schemaVersion").GetInt32());
                    JsonElement entries = result.RootElement.GetProperty("results");
                    Assert.True(entries[0].GetProperty("accepted").GetBoolean());
                    Assert.Equal("added", entries[0].GetProperty("code").GetString());
                    Assert.False(entries[1].GetProperty("accepted").GetBoolean());
                    Assert.Equal("unsupported", entries[1].GetProperty("code").GetString());
                }
                Assert.Single(host.Projection.View.Threads);
                Assert.True(main.FindControl<Button>("AdmissionStatusButton")!.IsEffectivelyVisible);
                Assert.Equal(MainWindow.WorkspacePage.Downloads, main.SelectedPage);
                await host.FlushPreferencesAsync();
                Assert.Equal(Config.LastWorkspacePageStatus, Config.LoadConfig(host.ProfileDirectory).LastWorkspacePage);

                var (statusExit, statusJson, _, _) = await LaunchAsync(host.ProfileDirectory, "status", "--json");
                Assert.Equal(0, statusExit);
                using JsonDocument status = JsonDocument.Parse(statusJson);
                Assert.Equal("ready", status.RootElement.GetProperty("status").GetString());
            }
            finally { lifetime.MainWindow = null; }
        }, configure: config => config.LastWorkspacePage = Config.LastWorkspacePageStatus,
            providers: [new FourChanImageBoard(http)]);
    }

    [Fact]
    public void TheRunningProfileDeclinesBrowserLinksButAcceptsCliCommands()
    {
        if (!OperatingSystem.IsLinux()) return;
        const string url = "https://example.invalid/";
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, main) =>
        {
            ClassicDesktopStyleApplicationLifetime lifetime = new() { MainWindow = main };
            App.EnableProfileActivation(lifetime, main);
            try
            {
                host.Config.AcceptBrowserLinks = false;
                string link = $"meowchan://open?url={Uri.EscapeDataString(url)}";
                var (schemeExit, schemeJson, _, _) = await LaunchAsync(host.ProfileDirectory, link, "--json");
                Assert.Equal(1, schemeExit);
                using (JsonDocument rejected = JsonDocument.Parse(schemeJson))
                {
                    JsonElement result = rejected.RootElement.GetProperty("results")[0];
                    Assert.False(result.GetProperty("accepted").GetBoolean());
                    Assert.Equal("browserLinksDisabled", result.GetProperty("code").GetString());
                }
                Assert.Empty(main.OwnedWindows.Where(window => window.IsVisible));

                var (cliExit, cliJson, _, _) = await LaunchAsync(host.ProfileDirectory, "open", url, "--json");
                Assert.Equal(0, cliExit);
                using JsonDocument preview = JsonDocument.Parse(cliJson);
                Assert.Equal("preview", preview.RootElement.GetProperty("results")[0].GetProperty("code").GetString());
                Assert.Empty(host.Projection.View.Threads);
            }
            finally { lifetime.MainWindow = null; }
        });
    }

    [Fact]
    public void UrlShortLinksReachTheRunningProfileAndRespectItsBrowserSwitch()
    {
        if (!OperatingSystem.IsLinux()) return;
        const string address = "boards.4chan.org/gif/thread/31580773/handjob-thread";
        using var handler = new OfflineHandler();
        using var http = new HttpClient(handler, disposeHandler: false);
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, main) =>
        {
            ClassicDesktopStyleApplicationLifetime lifetime = new() { MainWindow = main };
            App.EnableProfileActivation(lifetime, main);
            try
            {
                host.Config.AcceptBrowserLinks = false;
                await CheckAsync("meow-add://" + address, "add", "browserLinksDisabled", 1);
                await CheckAsync("meow-open://" + address, "open", "browserLinksDisabled", 1);
                await CheckAsync("meowchan://" + address, "open", "browserLinksDisabled", 1);
                Assert.Empty(host.Projection.View.Threads);
                Assert.Empty(main.OwnedWindows.Where(window => window.IsVisible));

                host.Config.AcceptBrowserLinks = true;
                host.Config.EnableMeowOpen = false;
                await CheckAsync("meow-open://" + address, "open", "browserLinksDisabled", 1);
                await CheckAsync("unknown://" + address, "open", "browserLinksDisabled", 1);
                host.Config.EnableMeowOpen = true;
                await CheckAsync("meow-open://" + address, "open", "preview", 0);
                Assert.Empty(host.Projection.View.Threads);
                await CheckAsync("meow-add://" + address, "add", "added", 0);
                Assert.Single(host.Projection.View.Threads);
                // Only the running owner knows this name, and its action changes without a disk write.
                host.Config.CustomBrowserSchemes = [new("chan", "add")];
                await CheckAsync("CHAN://" + address, "add", "alreadyPresent", 0);
                host.Config.CustomBrowserSchemes = [new("chan", "open")];
                await CheckAsync("chan:https://" + address, "open", "preview", 0);
                Assert.Single(host.Projection.View.Threads);
            }
            finally { lifetime.MainWindow = null; }

            async Task CheckAsync(string link, string action, string code, int expectedExit)
            {
                var (exit, json, _, _) = await LaunchAsync(host.ProfileDirectory, link, "--json");
                Assert.Equal(expectedExit, exit);
                using JsonDocument result = JsonDocument.Parse(json);
                JsonElement entry = Assert.Single(result.RootElement.GetProperty("results").EnumerateArray());
                Assert.Equal(action, entry.GetProperty("action").GetString());
                Assert.Equal(code, entry.GetProperty("code").GetString());
            }
        }, providers: [new FourChanImageBoard(http)]);
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The paused test profile must not make network requests.");
    }

    private static async Task AssertLaunchAsync(string profile)
    {
        var (exit, stdout, stderr, elapsed) = await LaunchAsync(profile);
        string output = stdout + stderr;
        Assert.True(exit == 0, $"Secondary launch exited with {exit}: {output}");
        Assert.True(elapsed <= TimeSpan.FromSeconds(2), $"Secondary launch took {elapsed}.");
        Assert.Empty(output);
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(profile)!, "xdg-state")));
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr, TimeSpan Elapsed)> LaunchAsync(string profile,
        params string[] operands)
    {
        string tests = typeof(ProfileActivationTests).Assembly.Location;
        string xdgState = Path.Combine(Path.GetDirectoryName(profile)!, "xdg-state");
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(profile)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "exec", "--runtimeconfig", Path.ChangeExtension(tests, ".runtimeconfig.json"),
            "--depsfile", Path.ChangeExtension(tests, ".deps.json"), typeof(App).Assembly.Location, "--profile", profile })
            start.ArgumentList.Add(arg);
        foreach (string operand in operands) start.ArgumentList.Add(operand);
        start.Environment.Remove("MEOWCHAN_PROFILE");
        start.Environment.Remove("OCHAN_PROFILE");
        start.Environment.Remove("DISPLAY");
        start.Environment.Remove("WAYLAND_DISPLAY");
        start.Environment["XDG_STATE_HOME"] = xdgState;

        Stopwatch elapsed = Stopwatch.StartNew();
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the secondary launcher.");
        Task<string> stdout = child.StandardOutput.ReadToEndAsync();
        Task<string> stderr = child.StandardError.ReadToEndAsync();
        try
        {
            // Measure real process exit, not the eventual resumption of the UI continuation.
            TimeSpan exited = await ObserveExitAsync();
            return (child.ExitCode, await stdout, await stderr, exited);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        async Task<TimeSpan> ObserveExitAsync()
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return elapsed.Elapsed;
        }
    }
}
