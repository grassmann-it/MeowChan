using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Warmstart;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

internal sealed class DownloadsWarmstartSmokeApp : App, IDisposable
{
    internal StartupPreviewBarrier Restoration { get; } = new();
    internal StartupPreviewNoNetwork Transport { get; } = new();
    private readonly HttpClient _client;

    public DownloadsWarmstartSmokeApp() => _client = new HttpClient(Transport);
    public void Dispose() => _client.Dispose();

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Exit += (_, _) => Dispose();
        base.OnFrameworkInitializationCompleted();
    }

    protected override MainWindow CreateMainWindow() => MainWindow.CreateWithSessionFactory(() =>
        new DesktopSessionHost(Config.GetConfigDirectory(), [new FourChanImageBoard(_client)])
        {
            AfterCatalogReadableForTests = Restoration.HoldAsync
        });
}

internal static class DownloadsWarmstartChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private static int FixtureThreads => Environment.GetEnvironmentVariable("MEOWCHAN_DOWNLOADS_WARMSTART_LARGE") == "1" ? 800 : 320;
    private static string Url(int id) => FormattableString.Invariant($"https://boards.4chan.org/g/thread/{900000 + id}");

    internal static async Task RunAsync(MainWindow window)
    {
        var app = (DownloadsWarmstartSmokeApp)Application.Current!;
        StartupPreviewBarrier restoration = app.Restoration;
        await restoration.Entered.Task.WaitAsync(Deadline);
        DataGrid threads = Control<DataGrid>(window, "ThreadsDataGrid");
        DataGrid boards = Control<DataGrid>(window, "BoardsDataGrid");
        object threadSource = threads.ItemsSource!, boardSource = boards.ItemsSource!;
        await Program.WaitUntilAsync(() => window.VisibleThreads.Count == FixtureThreads && window.VisibleBoards.Count == 10);
        Require(ReferenceEquals(threadSource, window.VisibleThreads) && ReferenceEquals(boardSource, window.VisibleBoards),
            "The warmstart replaced a grid source.");
        Require(window.UrlList.Count == 0 && window.BoardsList.Count == 0, "Warmstart rows entered the live lists.");
        Require(!Control<Border>(window, "StartupPreviewPanel").IsVisible, "A previous-session banner covers the Downloads page.");
        TabControl tabs = Control<TabControl>(window, "DownloadsTabs");
        tabs.SelectedIndex = 1;
        Require(window.VisibleBoards.Count == 10, "Boards lost their independent budget.");
        tabs.SelectedIndex = 0;
        window.FocusDownloadSearch();
        TextBox search = Control<TextBox>(window, "DownloadSearchInput");
        search.Text = "900000";
        await Program.WaitUntilAsync(() => window.VisibleThreads.Count == 1);
        search.Text = string.Empty;
        await Program.WaitUntilAsync(() => window.VisibleThreads.Count == FixtureThreads);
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

        using CancellationTokenSource sampling = new();
        Task<double> gap = Task.Run(() => SamplePromotionGapAsync(sampling.Token));
        long released = Stopwatch.GetTimestamp();
        try
        {
            restoration.Release.TrySetResult();
            await window.StartupTimingRestoreTask.WaitAsync(Deadline);
            await Program.WaitUntilAsync(() => !window.SessionRowsApplying && window.VisibleThreads.Count == FixtureThreads - 1);
        }
        finally { await sampling.CancelAsync(); }
        double elapsed = Stopwatch.GetElapsedTime(released).TotalMilliseconds;
        Console.WriteLine(FormattableString.Invariant(
            $"SMOKE downloads-warmstart promotion of {FixtureThreads} cached rows in {elapsed:F1} ms, max input-priority queue gap {await gap:F1} ms"));
        Require(ReferenceEquals(threadSource, threads.ItemsSource) && ReferenceEquals(boardSource, boards.ItemsSource),
            "Live promotion replaced a grid source.");
        Require(window.VisibleThreads.Contains(same) && !same.IsHistorical && threads.SelectedItems.Contains(same),
            "An unchanged generation lost its row or selection.");
        Require(window.VisibleThreads.Count(row => row.Url == changed.Url) == 1 && !threads.SelectedItems.Contains(changed)
            && window.VisibleThreads.All(row => row.Url != suppressed.Url), "A stale identity was retained or duplicated.");
        Require(threads.SelectedItems.OfType<ThreadRow>().SequenceEqual([same]), "A removed selection landed on a different row.");
        Require(Control<Border>(window, "StartupPreviewPanel").IsVisible, "A removed selection lacked feedback.");
        Require(input.Text == Url(999) && search.IsKeyboardFocusWithin, "Live promotion changed the draft or focus.");
        Require(app.Transport.Requests == 0, "The confirmed early pause allowed HTTP.");
    }

    private static async Task<double> SamplePromotionGapAsync(CancellationToken token)
    {
        double largest = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                long posted = Stopwatch.GetTimestamp();
                double queueMs = await Dispatcher.UIThread.InvokeAsync(
                    () => Stopwatch.GetElapsedTime(posted).TotalMilliseconds, DispatcherPriority.Input, token);
                largest = Math.Max(largest, queueMs);
                await Task.Delay(TimeSpan.FromMilliseconds(5), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return largest; }
    }

    internal static async Task SeedAsync(string profile)
    {
        Directory.CreateDirectory(profile);
        Require(!File.Exists(Path.Combine(profile, "saved_urls.json")), "The fixture requires an unused session store.");
        string media = Path.Combine(profile, "Downloads");
        Config config = new()
        {
            DownloadPath = media, SaveUrlsOnExit = true, FirstRunSetupVersion = 1, FirstRunSetupPending = false,
            CloseToTray = false, MinimizeToTray = false, MonitorClipboardUrls = false, AutomaticUpdateChecks = false,
            WarmstartSectionLimitKiB = FixtureThreads == 800 ? 512 : Config.WarmstartSectionLimitKiBDefault
        };
        config.SaveConfig(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        WorkStateStore work = new(profile, lease);
        string[] urls = Enumerable.Range(0, FixtureThreads).Select(Url).ToArray();
        for (int id = 0; id < urls.Length; id++)
            work.CommitIntent(new WorkResource { Url = Url(id), OutputRoot = media, IsThread = true,
                Generation = id == 1 ? 4 : 3, Intent = id == 2 ? WorkIntent.Suppressed : WorkIntent.Watching });
        await new SessionStore(profile, lease).SaveAsync(new SessionSnapshot
        {
            ThreadUrls = urls,
            DownloadDirectories = urls.ToDictionary(url => url, _ => media, StringComparer.Ordinal)
        });
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, ProfileManifest.Inspect(lease), []);
        manifest.Write(profile);
        lease.Admission.CompleteStartup();
        WarmstartStore store = new(lease, manifest.ProfileId, manifest.Generation, config);
        store.Writer.Offer(DownloadsWarmstartSection.Name, DownloadsWarmstartSection.Schema, "fixture", () => CreatePayload(config.WarmstartSectionLimitKiB * 1024));
        await store.Writer.FlushAsync(CancellationToken.None);
        Require(store.TryRead(DownloadsWarmstartSection.Name, DownloadsWarmstartSection.Schema, CancellationToken.None).IsHit,
            "The fixture warmstart was not committed to disk.");
    }

    private static ReadOnlyMemory<byte> CreatePayload(int byteLimit)
    {
        DesktopThreadEntry[] threads = Enumerable.Range(0, FixtureThreads).Select(id =>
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
            byteLimit, DateTimeOffset.UtcNow);
        Require(payload.Length <= byteLimit && DownloadsWarmstartSection.Decode(payload, default) is { } decoded
            && decoded.Threads.Length == FixtureThreads && decoded.Boards.Length == 10, "The warmstart fixture does not fit its budget.");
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
