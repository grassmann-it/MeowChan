using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Diagnostics;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static class SettingsNavigationBenchmark
{
    private const string SourceVariable = "MEOWCHAN_PERF_SOURCE_HASH";
    private const string SettingsPhasePrefix = "shell.settings.";
    private static readonly TimeSpan FrameDeadline = TimeSpan.FromSeconds(15);
    private static MediaScaleFixtureSummary? _fixture;

    internal static string? Precondition()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1")
            return "Settings navigation measurement requires the private Linux Xvfb runner.";
        if (typeof(App).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration != "Release")
            return "Settings navigation measurement requires a Release build.";
        string? commit = Environment.GetEnvironmentVariable(SourceVariable);
        return commit is { Length: 40 } && commit.All(char.IsAsciiHexDigit) ? null
            : $"{SourceVariable} must identify the product commit by its full Git SHA.";
    }

    internal static void Configure(Config config)
    {
        MediaScaleBenchmark.Configure(config);
        config.AutomaticUpdateChecks = false;
        config.FirstRunSetupVersion = 1;
        config.Language = "en";
        config.Theme = "Dark";
    }

    internal static async Task SeedAsync(string profile) =>
        _fixture = await MediaScaleFixture.WriteAsync(profile, MediaScaleTier.R25, line => Console.WriteLine("SMOKE " + line));

    internal static async Task RunAsync(MainWindow window)
    {
        ContentControl settingsHost = Find<ContentControl>("SettingsPageHost");
        Button settings = Find<Button>("SettingsNavigationButton");
        Button tools = Find<Button>("ToolsNavigationButton");
        window.Activate();
        await Program.WaitUntilAsync(() => window.IsActive && settings.IsEffectivelyEnabled && settings.IsEffectivelyVisible);
        if (window.SelectedPage != MainWindow.WorkspacePage.Downloads || settingsHost.Content != null)
            throw new InvalidOperationException("The Settings measurement requires a fresh editor and Downloads selected.");
        Compositor compositor = ElementComposition.GetElementVisual(window)?.Compositor
            ?? throw new InvalidOperationException("The measurement window has no compositor.");
        MediaScaleFixtureSummary fixture = _fixture ?? throw new InvalidOperationException("The R25 fixture was not seeded.");
        string commit = Environment.GetEnvironmentVariable(SourceVariable)!;
        string runId = Guid.NewGuid().ToString("N");
        using var run = PerformanceDiagnostics.BeginRun(runId, commit, "media-scale-R25");

        await ObserveFrameAsync(() => IsShown(Find<Control>("WorkspaceBody")), Stopwatch.GetTimestamp(), "settled Downloads");
        string loadAtClick = SmokeLoad.Describe();
        long clickedAt = Stopwatch.GetTimestamp();
        settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (window.SelectedPage != MainWindow.WorkspacePage.Settings || !settingsHost.IsEffectivelyVisible
            || settingsHost.Content is not (SettingsEditor or StartupPagePlaceholder))
            throw new InvalidOperationException("The Settings click did not select and populate its host.");

        // The baseline builds the editor in the click handler. Its placeholder observation is absent.
        Task<double>? placeholder = settingsHost.Content is StartupPagePlaceholder loading
            ? ObserveFrameAsync(() => ReferenceEquals(settingsHost.Content, loading)
                && loading.FindControl<TextBlock>("StartupPlaceholderPhase") is { Text.Length: > 0 } line
                && IsShown(line), clickedAt, "Settings loading line")
            : null;
        Task<double> editor = ObserveFrameAsync(() =>
            settingsHost.Content is SettingsEditor { CanCommit: true } ready
            && ready.FindControl<ComboBox>("WorkspaceModeInput") is { IsEffectivelyEnabled: true } input && IsShown(input),
            clickedAt, "editable Settings");
        double? placeholderFrameMs = placeholder != null ? await placeholder : null;
        double editorReadyMs = await editor;
        if (placeholderFrameMs >= editorReadyMs)
            throw new InvalidOperationException("The measured loading line did not precede the editor.");

        var editorPhases = run.Snapshot().Events
            .Where(item => item.Outcome == "end" && item.Phase.StartsWith(SettingsPhasePrefix, StringComparison.Ordinal))
            .GroupBy(item => item.Phase, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new
            {
                count = group.Count(),
                ms = Stopwatch.GetElapsedTime(0, group.Sum(item => item.Value)).TotalMilliseconds
            });
        var geometry = new { width = window.ClientSize.Width, height = window.ClientSize.Height, scale = window.RenderScaling };
        var switches = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (string command in MainPageOrder.CommandIds)
        {
            MainWindow.WorkspacePage target = MainWindow.PageFor(command);
            string stem = MainPageOrder.ControlStem(command);
            Control host = Find<Control>(target == MainWindow.WorkspacePage.Downloads ? "WorkspaceBody" : stem + "PageHost");
            Button button = Find<Button>(stem + "NavigationButton");
            var input = NavigationInput(button, command);
            clickedAt = Stopwatch.GetTimestamp();
            input.Click();
            if (window.SelectedPage != target)
                throw new InvalidOperationException("The page switch did not select " + target + ".");
            double frameMs = await ObserveFrameAsync(() => IsShown(host)
                && (host is not ContentControl contentHost || contentHost.Content is Control content && IsShown(content)),
                clickedAt, target.ToString());
            switches.Add(target.ToString(), new { frameMs, route = input.Route });
        }

        Console.WriteLine("SETTINGS_NAVIGATION_BENCHMARK " + JsonSerializer.Serialize(new
        {
            commit, runId, configuration = "Release", geometry, loadAtClick,
            fixture = new { fixture.Tier, fixture.Threads, fixture.MediaFiles, fixture.Tags, fixture.ThreadTagAssignments,
                fixture.MediaTagAssignments, fixture.BooruPosts },
            placeholderFrameMs, editorReadyMs, editorPhases, switches
        }));

        T Find<T>(string name) where T : Control => window.FindControl<T>(name)
            ?? throw new InvalidOperationException("Missing navigation control: " + name);

        (string Route, Action Click) NavigationInput(Button button, string command)
        {
            if (button.IsEffectivelyEnabled && button.IsEffectivelyVisible)
                return ("footer", () => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            if (tools.IsEffectivelyEnabled && tools.IsEffectivelyVisible && tools.Flyout is MenuFlyout more
                && more.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Tag, MainPageOrder.Tag(command)))
                    is { IsVisible: true, IsEnabled: true } entry)
            {
                more.ShowAt(tools);
                return ("more", () =>
                {
                    try { entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
                    finally { more.Hide(); }
                });
            }
            throw new InvalidOperationException("No enabled navigation entry for " + command + ".");
        }

        async Task<double> ObserveFrameAsync(Func<bool> visible, long start, string label)
        {
            TaskCompletionSource<Task<double>> queued = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.LayoutUpdated += OnLayout;
            try
            {
                OnLayout(window, EventArgs.Empty);
                Task<double> measured = await queued.Task.WaitAsync(FrameDeadline);
                return await measured.WaitAsync(FrameDeadline);
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException("Settings navigation did not render " + label + ".", error);
            }
            finally { window.LayoutUpdated -= OnLayout; }

            void OnLayout(object? sender, EventArgs args)
            {
                if (!visible()) return;
                window.LayoutUpdated -= OnLayout;
                queued.TrySetResult(AfterRenderAsync(compositor.RequestCompositionBatchCommitAsync().Rendered, start));
            }
        }

        static async Task<double> AfterRenderAsync(Task rendered, long start)
        {
            await rendered.ConfigureAwait(false);
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        bool IsShown(Control control) =>
            control.IsEffectivelyVisible && control.IsArrangeValid && control.TranslatePoint(default, window) is { } origin
            && new Rect(origin, control.Bounds.Size).Intersect(new Rect(window.ClientSize)) is { Width: > 0, Height: > 0 };
    }
}
