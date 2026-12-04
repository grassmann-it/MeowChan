using System.Globalization;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Updates;
using MeowChan.FolderSources;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tags;
using MeowChan.Testing;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static class OfflineDemo
{
    private const int MediaCount = 8;
    private static string _language = "en";
    private static bool _failed;

    internal static int Run(string[] args)
    {
        _language = args.Length == 2 ? args[1] : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";
        if (args.Length > 2 || _language is not ("de" or "en"))
        {
            Console.Error.WriteLine("MeowChan.DesktopSmoke --offline-demo [de|en]");
            return 2;
        }

        string? workspace = null;
        ProfileDirectoryIdentity? identity = null;
        try
        {
            string currentProfile = Config.GetConfigDirectory();
            if (Directory.Exists(currentProfile))
                currentProfile = TemporaryWorkspacePaths.PhysicalDirectory(currentProfile);
            if (FolderSourceValidation.SameOrBelow(TemporaryWorkspacePaths.TempRoot, currentProfile))
                throw new IOException(_language == "de" ? "Das temporäre Verzeichnis liegt im aktiven Profil." :
                    "The temporary directory is inside the active profile.");

            workspace = TemporaryWorkspacePaths.CreateDirectory("MeowChan-offline-demo-");
            identity = ProfileDirectoryIdentity.Capture(workspace);
            string profile = Path.Combine(workspace, "profile");
            Environment.SetEnvironmentVariable("OCHAN_PROFILE", null);
            Environment.SetEnvironmentVariable("MEOWCHAN_PROFILE", profile);
            Environment.SetEnvironmentVariable("MEOWCHAN_DISABLE_UPDATE_CHECK", "1");
            Environment.SetEnvironmentVariable("MEOWCHAN_UPDATE_SIMULATE", null);
            ReviewFixtureData.GenerateAsync(profile, MediaCount, seed: 20261117, demoLanguage: _language)
                .GetAwaiter().GetResult();

            App.SmokeMainWindowFactory = CreateMainWindow;
            App.StartupWindowReady = (_, window, _) => _failed |= window is not MainWindow;
            int result = MeowChan.Program.BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnMainWindowClose);
            return _failed ? 2 : result;
        }
        catch (Exception error)
        {
            ReportFailure(error);
            return 2;
        }
        finally
        {
            App.SmokeMainWindowFactory = null;
            App.StartupWindowReady = null;
            if (workspace != null && identity != null)
            {
                try
                {
                    identity.EnsureMatches(workspace);
                    Directory.Delete(workspace, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Console.Error.WriteLine((_language == "de" ? "Demo-Ordner konnte nicht entfernt werden: " :
                        "Could not remove the demo folder: ") + workspace);
                }
            }
        }
    }

    private static MainWindow CreateMainWindow()
    {
        MainWindow window = MainWindow.CreateWithSessionFactory(() => CreateSession(Config.GetConfigDirectory(), _language));
        window.ProfileSwitchingDisabled = true;
        window.Title = _language == "de" ? "MeowChan · Offline-Demo (Testdaten)" : "MeowChan · Offline demo (sample data)";
        window.Opened += InitializeAsync;
        return window;
    }

    internal static DesktopSessionHost CreateSession(string profile, string language)
    {
        var clock = new BooruManualClock();
        var watchers = new FakeBooruWatcherPort(clock);
        watchers.Seed(
            BooruUiFixtures.Watcher("demo-active", "synthetic landscape", clock: clock, baseline: false),
            BooruUiFixtures.Watcher("demo-paused", "synthetic circle", BooruWatcherStatus.Paused, clock));
        var search = new FakeBooruSearchPort
        {
            ProviderId = "offline-demo",
            ProviderName = language == "de" ? "Offline-Demo (Testdaten)" : "Offline demo (sample data)",
            OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Of(BooruCallStatus.Offline))
        };
        var queue = new FakeBooruQueuePort
        {
            OnLoad = (_, _) => Task.FromResult(new BooruLoadResult(BooruLoadStatus.Offline))
        };
        var services = new BooruWorkbenchServices(search, queue, watchers, new FakeBooruPreviewPort(),
            clock, new FakeBooruLinks().Actions);
        var host = new DesktopSessionHost(profile, providers: Array.Empty<IImageBoard>(),
            updateSessionFactory: CreateOfflineUpdateSession);
        try
        {
            host.BooruServices = services;
            return host;
        }
        catch
        {
            // No window has taken ownership of the unstarted host yet.
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    private static UpdateSession CreateOfflineUpdateSession(string profile, Config config)
    {
        HttpClient? client = CreateOfflineClient();
        try
        {
            var session = new UpdateSession(profile, config, client, disableEnvironment: () => "1");
            client = null; // The update session now owns the client.
            return session;
        }
        finally { client?.Dispose(); }
    }

    private static HttpClient CreateOfflineClient()
    {
        OfflineTransport? handler = new();
        try
        {
            var client = new HttpClient(handler, disposeHandler: true);
            handler = null; // Disposing the client now disposes the handler.
            return client;
        }
        finally { handler?.Dispose(); }
    }

    private static async void InitializeAsync(object? sender, EventArgs args)
    {
        var window = (MainWindow)sender!;
        window.Opened -= InitializeAsync;
        try
        {
            await window.StartupTimingRestoreTask;
            if (window.SessionHost.State != DesktopSessionState.Ready)
                throw new InvalidOperationException(window.SessionHost.StartupError);

            await PrepareQueueAsync(window);
            await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Archive);
        }
        catch (Exception error)
        {
            ReportFailure(error);
            window.Close();
        }
    }

    internal static async Task PrepareQueueAsync(MainWindow window)
    {
        await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Media);
        await window.MediaPageForTests!.BuildTask;
        TagQueueItem[] items = window.MediaPageForTests.ShownEntries
            .Select(entry => TagQueueItem.From(entry, ReviewFixtureData.Epoch)).OfType<TagQueueItem>().ToArray();
        if (items.Length != MediaCount)
            throw new InvalidDataException($"Expected {MediaCount} synthetic media entries, found {items.Length}.");
        TagQueueAddResult added = await window.SessionHost.EnqueueTagQueueAsync(items);
        if (added.Added != MediaCount)
            throw new InvalidDataException($"Expected {MediaCount} tagging entries, added {added.Added}.");
    }

    private static void ReportFailure(Exception error)
    {
        _failed = true;
        Console.Error.WriteLine((_language == "de" ? "Offline-Demo konnte nicht gestartet werden: " :
            "Could not start the offline demo: ") + error.Message);
    }

    private sealed class OfflineTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("The offline demo has no update transport.");
    }
}
