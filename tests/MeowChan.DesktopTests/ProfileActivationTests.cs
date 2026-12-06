using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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

    private static async Task AssertLaunchAsync(string profile)
    {
        string tests = typeof(ProfileActivationTests).Assembly.Location;
        string xdgState = Path.Combine(Path.GetDirectoryName(profile)!, "xdg-state");
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "exec", "--runtimeconfig", Path.ChangeExtension(tests, ".runtimeconfig.json"),
            "--depsfile", Path.ChangeExtension(tests, ".deps.json"), typeof(App).Assembly.Location, "--profile", profile })
            start.ArgumentList.Add(arg);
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
            string output = await stdout + await stderr;
            Assert.True(child.ExitCode == 0, $"Secondary launch exited with {child.ExitCode}: {output}");
            Assert.True(exited <= TimeSpan.FromSeconds(2), $"Secondary launch took {exited}.");
            Assert.Empty(output);
            Assert.False(Directory.Exists(xdgState));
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
