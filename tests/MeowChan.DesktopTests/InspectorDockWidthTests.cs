using Pointer = Avalonia.Input.Pointer;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InspectorDockWidthTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void DoubleClickCyclesTheDockWidthAndTheDraggedMaximumSurvivesARestart() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
            WorkspaceMode = "Advanced", WindowWidth = 1920, WindowHeight = 900, SaveUrlsOnExit = false
        }.SaveConfig(profile.Path);

        await WithDownloadsAsync(profile.Path, async (fixture, session) =>
        {
            MainWindow window = fixture.Window;
            GridSplitter splitter = fixture.Find<GridSplitter>("WorkspaceInspectorSplitter");
            ColumnDefinition column = fixture.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2];
            Assert.True(splitter.IsEffectivelyVisible);
            Assert.Equal(Config.DownloadsInspectorDockWidthMinimum, column.MinWidth);
            Assert.Equal(Config.DownloadsInspectorDockWidthMaximum, column.MaxWidth);
            Assert.Equal(Config.DownloadsInspectorDockWidthDefault, column.Width.Value);

            DoubleTap(splitter);
            fixture.Layout();
            Assert.Equal(Config.DownloadsInspectorDockWidthWide, column.Width.Value);
            Assert.Equal(Config.DownloadsInspectorDockWidthWide, fixture.Find<Border>("WorkspaceInspector").Bounds.Width);

            DoubleTap(splitter);
            fixture.Layout();
            Assert.Equal(Config.DownloadsInspectorDockWidthReading, column.Width.Value);
            DoubleTap(splitter);
            fixture.Layout();
            Assert.Equal(Config.DownloadsInspectorDockWidthDefault, column.Width.Value);

            // Drag far past the maximum: the column clamps at 1200 and the width reaches the profile.
            Point start = splitter.TranslatePoint(new Rect(splitter.Bounds.Size).Center, window)!.Value;
            Point end = new(start.X - 1150, start.Y);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            fixture.Layout();
            window.MouseUp(end, MouseButton.Left);
            fixture.Layout();
            Assert.Equal(Config.DownloadsInspectorDockWidthMaximum, column.Width.Value);

            await (Task)fixture.CallWindow("FlushWindowPreferencesAsync")!;
            await session.FlushPreferencesAsync();
            Assert.Equal(Config.DownloadsInspectorDockWidthMaximum, Config.LoadConfig(profile.Path).DownloadsInspectorDockWidth);
        });

        // Restart: the saved width returns, and a double-click from 1200 first steps to the wide reading width.
        await WithDownloadsAsync(profile.Path, (fixture, _) =>
        {
            ColumnDefinition column = fixture.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2];
            Assert.Equal(Config.DownloadsInspectorDockWidthMaximum, column.Width.Value);
            Grid grid = fixture.Find<Grid>("WorkspaceContentGrid");
            BooruReviewTestPlatform.Resize(fixture.Window, 1280);
            fixture.Layout();
            Assert.Equal(grid.Bounds.Width - 486, column.MaxWidth);
            Assert.True(grid.ColumnDefinitions[0].ActualWidth >= 480);
            Assert.Equal(1200, column.Width.Value);
            BooruReviewTestPlatform.Resize(fixture.Window, 1920);
            fixture.Layout();
            Assert.Equal(1200, column.ActualWidth);
            DoubleTap(fixture.Find<GridSplitter>("WorkspaceInspectorSplitter"));
            fixture.Layout();
            Assert.Equal(Config.DownloadsInspectorDockWidthWide, column.Width.Value);
            return Task.CompletedTask;
        });
    });

    [Fact]
    public void TheDockGripIsATintedHoverSurfaceAndWiresTheDoubleClickToggle()
    {
        XNamespace a = "https://github.com/avaloniaui";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement splitter = Assert.Single(XDocument.Load(Root("Desktop/Shell/MainWindow.axaml")).Descendants(a + "GridSplitter"),
            element => (string?)element.Attribute(x + "Name") == "WorkspaceInspectorSplitter");
        Assert.Contains("inspector-dock", (string?)splitter.Attribute("Classes") ?? string.Empty);
        Assert.Equal("OnInspectorSplitterDoubleTapped", (string?)splitter.Attribute("DoubleTapped"));

        XElement styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;
        XElement hover = Assert.Single(styles.Elements(a + "Style"),
            style => (string?)style.Attribute("Selector") == "GridSplitter.inspector-dock:pointerover");
        Assert.Equal("{DynamicResource Workspace.Hover}",
            (string?)hover.Elements(a + "Setter").Single(setter => (string?)setter.Attribute("Property") == "Background").Attribute("Value"));
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));

    private static void DoubleTap(Control splitter)
    {
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        splitter.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
            new PointerEventArgs(InputElement.PointerReleasedEvent, splitter, pointer, splitter, default, 0,
                PointerPointProperties.None, KeyModifiers.None)));
    }

    private static async Task WithDownloadsAsync(string profile, Func<DownloadWindowFixture, DesktopSessionHost, Task> exercise)
    {
        await using DesktopSessionHost session = new(profile, [],
            updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session) { Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        BooruReviewTestPlatform.Resize(window, 1920);
        // Keep the real host ready while the fixture publishes one controlled offline thread.
        await (Task)typeof(DesktopSessionHost).GetMethod("CloseProjectionAsync", PrivateInstance)!.Invoke(session, null)!;
        DesktopSessionProjection original = session.Projection;
        DownloadWindowFixture fixture = new(window, session);
        try
        {
            fixture.ShowThreads([DownloadWindowFixture.Thread(1)]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.Layout();
            await exercise(fixture, session);
        }
        finally
        {
            typeof(DesktopSessionHost).GetField("_published", PrivateInstance)!.SetValue(session, original);
            typeof(DesktopSessionHost).GetField("_captureAdmissionClosed", PrivateInstance)!.SetValue(session, false);
        }
    }
}
