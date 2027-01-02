using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

internal sealed class DownloadWindowFixture(MainWindow window, DesktopSessionHost host)
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    internal MainWindow Window { get; } = window;
    internal DataGrid Threads => Find<DataGrid>("ThreadsDataGrid");
    internal T Find<T>(string name) where T : Control => Window.FindControl<T>(name)!;

    internal MenuFlyout OpenInspectorMenu()
    {
        Button more = Find<Button>("InspectorMoreActions");
        Assert.True(more.IsEffectivelyVisible);
        MenuFlyout menu = Assert.IsType<MenuFlyout>(more.Flyout);
        menu.ShowAt(more);
        Layout();
        Assert.True(menu.IsOpen);
        PopupContentAssertions.Opened<MenuFlyoutPresenter>(Window, more);
        return menu;
    }

    internal void SelectInspectorTab(string name)
    {
        TabControl tabs = Find<TabControl>("InspectorPreviewTabs");
        tabs.SelectedItem = Find<TabItem>(name);
        Layout();
        Assert.True(tabs.IsEffectivelyVisible);
        Assert.Same(Find<TabItem>(name), tabs.SelectedItem);
    }

    internal static void AssertInspectorJumpFocus(MainWindow window, Button jump)
    {
        ContentPresenter presenter = Assert.Single(jump.GetVisualDescendants().OfType<ContentPresenter>(),
            part => part.Name == "PART_ContentPresenter");
        TextBlock label = Assert.IsType<TextBlock>(jump.Content);
        Thickness border = presenter.BorderThickness;
        Rect bounds = jump.Bounds;
        Rect labelBounds = label.Bounds;

        Assert.True(jump.Focus(NavigationMethod.Tab));
        ContextGestures.Settle(window);

        Assert.Contains(":focus-visible", jump.Classes);
        WorkspaceFocusRing ring = Assert.Single(window.GetVisualDescendants().OfType<WorkspaceFocusRing>(),
            candidate => candidate.IsEffectivelyVisible && AdornerLayer.GetAdornedElement(candidate) is Visual target
                && target.GetSelfAndVisualAncestors().Contains(jump));
        Assert.True(window.TryFindResource("Workspace.FocusRing.InsetThickness", window.ActualThemeVariant, out object? thickness));
        Assert.Equal(new Thickness(2), Assert.IsType<Thickness>(thickness));
        Assert.Equal(thickness, ring.BorderThickness);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.BorderBrush).Color);
        Assert.Equal(border, presenter.BorderThickness);
        Assert.Equal(bounds, jump.Bounds);
        Assert.Equal(labelBounds, label.Bounds);
    }

    internal static void Run(Func<DownloadWindowFixture, Task> exercise, Action? preparePlatform = null,
        string workspaceMode = "Advanced", string language = "en", bool compactDensity = false, Func<string, Task>? seed = null,
        bool? macOS = null, TimeProvider? titleBarStatusClock = null) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: macOS);
            preparePlatform?.Invoke();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1, WorkspaceMode = workspaceMode,
                CompactDensity = compactDensity, Language = language, WindowWidth = 1240, WindowHeight = 900, SaveUrlsOnExit = false
            }.SaveConfig(profile.Path);
            BooruComponentDispatcher.Wait(RunAsync());

            async Task RunAsync()
            {
                BooruComponentDispatcher.RecordPhase($"seeding Downloads fixture ({workspaceMode}, {language})");
                if (seed != null) await seed(profile.Path);
                await using DesktopSessionHost host = new(profile.Path, [],
                    updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
                try
                {
                    BooruComponentDispatcher.RecordPhase("creating Downloads shell");
                    await using MainWindow window = new(host)
                    {
                        Classes = { MotionPolicy.OffClass },
                        TitleBarStatusClock = titleBarStatusClock ?? TimeProvider.System
                    };
                    try
                    {
                        BooruComponentDispatcher.RecordPhase("showing Downloads shell and waiting for startup restore");
                        window.Show();
                        window.PlatformImpl!.Activated?.Invoke();
                        await window.StartupTimingRestoreTask.WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);
                        // Keep the real host ready while this fixture publishes controlled offline rows.
                        BooruComponentDispatcher.RecordPhase("closing live projection for controlled Downloads rows");
                        await StopLiveProjectionAsync(host);
                        DesktopSessionProjection original = host.Projection;
                        try
                        {
                            BooruComponentDispatcher.RecordPhase("exercising Downloads fixture");
                            await exercise(new DownloadWindowFixture(window, host));
                        }
                        finally
                        {
                            BooruComponentDispatcher.RecordPhase("restoring Downloads projection and capture admission");
                            Publish(host, original);
                            typeof(DesktopSessionHost).GetField("_captureAdmissionClosed", PrivateInstance)!.SetValue(host, false);
                        }
                    }
                    finally { BooruComponentDispatcher.RecordPhase("disposing Downloads shell"); }
                }
                finally
                {
                    BooruComponentDispatcher.RecordPhase("disposing Downloads session");
                }
            }
        });

    internal static Task StopLiveProjectionAsync(DesktopSessionHost session) =>
        ((Task)typeof(DesktopSessionHost).GetMethod("CloseProjectionAsync", PrivateInstance)!.Invoke(session, null)!)
            .WaitAsync(Deadline, BooruComponentDispatcher.Cancellation);

    internal void ShowThreads(DesktopThreadEntry[] entries, params long[] checkable) =>
        ShowRows(entries, host.Projection.View.Boards, checkable);

    internal void ShowRows(DesktopThreadEntry[] entries, IReadOnlyList<DesktopBoardEntry> boards, params long[] checkable)
    {
        DesktopSessionProjection current = host.Projection;
        DesktopWatchActivity activity = default;
        foreach (DesktopThreadEntry entry in entries) activity = activity.Add(entry.Snapshot);
        foreach (DesktopBoardEntry entry in boards) activity = activity.Add(entry.Snapshot);
        Publish(host, current with
        {
            Version = current.Version + 1,
            WatchActivity = activity,
            View = current.View with { Threads = entries, Boards = boards },
            CheckableTargets = checkable.Select(id => new DiagnosticTarget(DiagnosticTargetKind.Thread, id)).ToArray()
        });
        CallWindow("RefreshSession");
        Layout();
        Assert.Equal(entries.Select(entry => entry.WatchId).Order(), Window.UrlList.Select(row => row.WatchId).Order());
    }

    internal void ShowStartupPhase(StartupVerificationSnapshot phase)
    {
        // A scheduled status refresh reads the projection again during Layout.
        // Keep the simulated session and the visible phase in sync for that refresh.
        DesktopSessionProjection current = host.Projection;
        Publish(host, current with
        {
            Version = current.Version + 1,
            View = current.View with { State = phase.IsVisible ? DesktopSessionState.Starting : DesktopSessionState.Ready }
        });
        Window.SetStartupVerificationCapabilities(phase.Phase != StartupVerificationPhase.Catalog,
            phase.Phase is StartupVerificationPhase.Downloads or StartupVerificationPhase.Hidden);
        Layout();
        Assert.Equal(phase, Window.StartupVerificationControl!.Current);
    }

    internal void SetSessionPaused(bool paused)
    {
        DesktopSessionProjection current = host.Projection;
        Publish(host, current with { Version = current.Version + 1, IsPaused = paused });
        CallWindow("RefreshSession");
        Layout();
    }

    internal void Select(params long[] ids)
    {
        Threads.SelectedItems.Clear();
        foreach (long id in ids) Threads.SelectedItems.Add(Window.UrlList.Single(row => row.WatchId == id));
        Layout();
        Assert.Equal(ids.Order(), Window.SelectedThreadsForTests().Select(row => row.WatchId).Order());
    }

    internal void Layout()
    {
        BooruComponentDispatcher.RecordPhase("running Downloads layout jobs");
        BooruComponentDispatcher.DrainJobs();
        BooruComponentDispatcher.RecordPhase("arranging Downloads shell");
        Window.UpdateLayout();
        BooruComponentDispatcher.RecordPhase("Downloads shell arranged");
    }

    internal object? CallWindow(string name) => typeof(MainWindow).GetMethod(name, PrivateInstance)!.Invoke(Window, null);
    internal T WindowField<T>(string name) => (T)typeof(MainWindow).GetField(name, PrivateInstance)!.GetValue(Window)!;
    private static void Publish(DesktopSessionHost host, DesktopSessionProjection projection) =>
        typeof(DesktopSessionHost).GetField("_published", PrivateInstance)!.SetValue(host, projection);

    internal static DesktopThreadEntry Thread(long id, string? url = null, string directory = "",
        MediaWorkStatus? status = null, string? targetVolume = null)
    {
        url ??= "https://downloads.invalid/a/thread/" + id;
        ThreadWorkSnapshot? work = status is { } mediaStatus ? new(url, WorkIntent.Watching,
            ThreadSourceStateValue.Active, null, false, [new MediaWork
            {
                ResourceUrl = url, Generation = 1, MediaIdentifier = "media", DestinationPath = Path.Combine(directory, "media.png"),
                TargetVolume = targetVolume,
                DownloadUrl = "https://downloads.invalid/media.png", Status = mediaStatus
            }]) : null;
        return new DesktopThreadEntry(id, new ThreadSnapshot(new("offline", "a", id.ToString()), url, "Thread " + id,
            directory, ThreadActivity.Pending, ThreadSourceState.Active, null, 0, 0,
            new Dictionary<string, FailureInfo>(), null, new(0, 0)) { Work = work }, "Offline fixture", "/a/");
    }
}
