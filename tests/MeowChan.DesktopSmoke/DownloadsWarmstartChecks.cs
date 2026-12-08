using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

// Standalone opt-in entry. Select DOWNLOADS_WARMSTART_CHECKS and this StartupObject in the smoke project.
internal static class DownloadsWarmstartChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private static string Url(int id) => FormattableString.Invariant($"https://boards.4chan.org/g/thread/{900000 + id}");

#if DOWNLOADS_WARMSTART_CHECKS
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 0 || !OperatingSystem.IsLinux()
            || Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1"
            || Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE") is not { Length: > 0 } profile)
            throw new InvalidOperationException("Downloads warmstart requires the disposable private-Xvfb smoke runner.");
        Environment.SetEnvironmentVariable("MEOWCHAN_DISABLE_UPDATE_CHECK", "1");
        Seed(profile);
        int result = 1;
        Console.WriteLine("SMOKE SCENARIO: normal");
        int exit = AppBuilder.Configure<WarmstartApp>().UsePlatformDetect().WithInterFont()
            .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] })
            .AfterSetup(_ => Dispatcher.UIThread.Post(async () =>
            {
                var app = (WarmstartApp)Application.Current!;
                var desktop = (IClassicDesktopStyleApplicationLifetime)app.ApplicationLifetime!;
                var window = (MainWindow)desktop.MainWindow!;
                try
                {
                    await RunAsync(window, app.Restoration, app.Transport);
                    result = 0;
                    Console.WriteLine("SMOKE PASS: Downloads warmstart, offline.");
                }
                catch (Exception error) { Console.Error.WriteLine("SMOKE FAIL: " + error); }
                finally
                {
                    app.Restoration.Release.TrySetResult();
                    window.Close();
                    await Program.WaitUntilAsync(() => window.SessionHost.IsProfileReleased);
                    desktop.Shutdown(result);
                }
            }, DispatcherPriority.Background))
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        return result == 0 ? exit : result;
    }

    private sealed class WarmstartApp : App
    {
        internal StartupPreviewBarrier Restoration { get; } = new();
        internal StartupPreviewNoNetwork Transport { get; } = new();

        protected override MainWindow CreateMainWindow()
        {
            HttpClient http = new(Transport);
            ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Exit += (_, _) => http.Dispose();
            DesktopSessionHost host = new(Config.GetConfigDirectory(), [new FourChanImageBoard(http)]);
            host.SeedDownloadsWarmstartForTests(CreatePayload());
            host.AfterCatalogReadableForTests = Restoration.HoldAsync;
            return new MainWindow(host);
        }
    }
#endif

    internal static async Task RunAsync(MainWindow window, StartupPreviewBarrier restoration, StartupPreviewNoNetwork transport)
    {
        await restoration.Entered.Task.WaitAsync(Deadline);
        DataGrid threads = Control<DataGrid>(window, "ThreadsDataGrid");
        DataGrid boards = Control<DataGrid>(window, "BoardsDataGrid");
        object threadSource = threads.ItemsSource!, boardSource = boards.ItemsSource!;
        await Program.WaitUntilAsync(() => window.VisibleThreads.Count > 300 && window.VisibleBoards.Count == 10);
        Require(ReferenceEquals(threadSource, window.VisibleThreads) && ReferenceEquals(boardSource, window.VisibleBoards),
            "The warmstart replaced a grid source.");
        Require(window.UrlList.Count == 0 && window.BoardsList.Count == 0, "Warmstart rows entered the live lists.");
        TabControl tabs = Control<TabControl>(window, "DownloadsTabs");
        tabs.SelectedIndex = 1;
        Require(window.VisibleBoards.Count == 10, "Boards lost their independent budget.");
        tabs.SelectedIndex = 0;
        window.FocusDownloadSearch();
        TextBox search = Control<TextBox>(window, "DownloadSearchInput");
        search.Text = "900000";
        await Program.WaitUntilAsync(() => window.VisibleThreads.Count == 1);
        search.Text = string.Empty;
        await Program.WaitUntilAsync(() => window.VisibleThreads.Count > 300);
        ThreadRow same = window.VisibleThreads.Single(row => row.Url == Url(0));
        ThreadRow changed = window.VisibleThreads.Single(row => row.Url == Url(1));
        ThreadRow suppressed = window.VisibleThreads.Single(row => row.Url == Url(2));
        threads.SelectedItems.Add(same);
        threads.SelectedItems.Add(changed);
        threads.SelectedItems.Add(suppressed);
        Require(window.SelectedThreadsForTests().Length == 0, "Display-only selection became a command target.");

        TextBox input = Control<TextBox>(window, "UrlInput");
        input.Text = Url(999);
        Require(input.IsEnabled && !Control<Button>(window, "AddUrlButton").IsEnabled, "Draft and Add do not have separate admission.");
        Button pause = Control<Button>(window, "PauseButton");
        Require(pause.IsEnabled, "Startup pause is unavailable.");
        pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => window.SessionHost.EarlyPause == EarlyDownloadPause.Confirmed);

        restoration.Release.TrySetResult();
        await window.StartupTimingRestoreTask.WaitAsync(Deadline);
        await Program.WaitUntilAsync(() => !window.SessionRowsApplying && window.VisibleThreads.Count == 2);
        Require(ReferenceEquals(threadSource, threads.ItemsSource) && ReferenceEquals(boardSource, boards.ItemsSource),
            "Live promotion replaced a grid source.");
        Require(window.VisibleThreads.Contains(same) && !same.IsHistorical && threads.SelectedItems.Contains(same),
            "An unchanged generation lost its row or selection.");
        Require(window.VisibleThreads.Count(row => row.Url == changed.Url) == 1 && !threads.SelectedItems.Contains(changed)
            && window.VisibleThreads.All(row => row.Url != suppressed.Url), "A stale identity was retained or duplicated.");
        Require(threads.SelectedItems.OfType<ThreadRow>().SequenceEqual([same]), "A removed selection landed on a different row.");
        Require(Control<Border>(window, "StartupPreviewPanel").IsVisible, "A removed selection lacked feedback.");
        Require(input.Text == Url(999) && search.IsKeyboardFocusWithin, "Live promotion changed the draft or focus.");
        Require(transport.Requests == 0, "The confirmed early pause allowed HTTP.");
    }

    private static void Seed(string profile)
    {
        Directory.CreateDirectory(profile);
        Require(!File.Exists(Path.Combine(profile, "settings.json")), "The fixture requires an unused profile.");
        string media = Path.Combine(profile, "Downloads");
        new Config
        {
            DownloadPath = media, SaveUrlsOnExit = true, FirstRunSetupVersion = 1, FirstRunSetupPending = false,
            CloseToTray = false, MinimizeToTray = false, MonitorClipboardUrls = false, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        WorkStateStore work = new(profile, lease);
        for (int id = 0; id < 3; id++)
            work.CommitIntent(new WorkResource { Url = Url(id), OutputRoot = media, IsThread = true,
                Generation = id == 1 ? 4 : 3, Intent = id == 2 ? WorkIntent.Suppressed : WorkIntent.Watching });
        new SessionStore(profile, lease).SaveAsync(new SessionSnapshot
        {
            ThreadUrls = [Url(0), Url(1), Url(2)],
            DownloadDirectories = new() { [Url(0)] = media, [Url(1)] = media, [Url(2)] = media }
        }).GetAwaiter().GetResult();
    }

    private static ReadOnlyMemory<byte> CreatePayload()
    {
        DesktopThreadEntry[] threads = Enumerable.Range(0, 320).Select(id =>
        {
            string thread = FormattableString.Invariant($"{900000 + id}");
            ThreadSnapshot snapshot = new(new ResourceId("4chan", "g", thread), Url(id), "Cached " + thread, "",
                ThreadActivity.Pending, ThreadSourceState.Active, null, 12, 4, new Dictionary<string, FailureInfo>(), null, default);
            return new DesktopThreadEntry(id + 1, snapshot, "4chan", "Technology") { WorkGeneration = 3 };
        }).ToArray();
        DesktopBoardEntry[] boards = Enumerable.Range(0, 10).Select(id =>
        {
            string board = "b" + id;
            BoardSnapshot snapshot = new(new ResourceId("4chan", board), "https://boards.4chan.org/" + board + "/",
                "Cached " + board, "", null, null);
            return new DesktopBoardEntry(1000 + id, snapshot, "4chan", board) { WorkGeneration = 3 };
        }).ToArray();
        DesktopSessionProjection projection = new(1, 1, new(threads, boards, [], DesktopSessionState.Ready, null),
            false, false, 0, null);
        ReadOnlyMemory<byte> payload = DownloadsWarmstartSection.Capture(projection, DownloadsWarmstartView.Default,
            256 * 1024, DateTimeOffset.UtcNow);
        Require(payload.Length <= 256 * 1024 && DownloadsWarmstartSection.Decode(payload, default) is { } decoded
            && decoded.Threads.Length > 300 && decoded.Boards.Length == 10, "The warmstart fixture does not fit its budget.");
        Require(DownloadsWarmstartSection.Decode("{"u8.ToArray(), default) == null, "A malformed payload was accepted.");
        return payload;
    }

    private static T Control<T>(MainWindow window, string name) where T : Control => window.FindControl<T>(name)
        ?? throw new InvalidOperationException("Missing control: " + name);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
