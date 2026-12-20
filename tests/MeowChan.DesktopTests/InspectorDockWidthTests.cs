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
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using Semi.Avalonia.DataGrid;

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
            Assert.Equal(1000, column.Width.Value);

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
            Assert.Equal(grid.Bounds.Width - 480 - PanelResizeGrip.DockGap, column.MaxWidth);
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

    [Theory]
    [InlineData(1380, 850, 480)]
    [InlineData(1920, 1080, 1000)]
    [InlineData(900, 920, 0)]
    public void DefaultDockWidthAndIntakeShareTheListColumn(int width, int height, int rightWidth) =>
        DownloadWindowFixture.Run(fixture =>
        {
            fixture.ShowThreads([DownloadWindowFixture.Thread(1)]);
            fixture.Select(1);
            fixture.Window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.Layout();

            Border inspector = fixture.Find<Border>("WorkspaceInspector");
            Grid work = fixture.Find<Grid>("WorkspaceContentGrid");
            Border intake = fixture.Find<Border>("DownloadsIntakeSection");
            Border list = fixture.Find<Border>("DownloadsPanel");
            Assert.True(inspector.IsEffectivelyVisible);
            Assert.Equal(rightWidth == 0 ? 2 : 0, Grid.GetRow(inspector));
            Assert.Equal(rightWidth, work.ColumnDefinitions[2].ActualWidth, 0);
            Assert.Equal(list.Bounds.Width, intake.Bounds.Width, 0);
            if (rightWidth > 0) Assert.Equal(0, intake.TranslatePoint(default, work)!.Value.Y, 0);
            else Assert.Equal(work.Bounds.Width, intake.Bounds.Width, 0);
            return Task.CompletedTask;
        });

    [Fact]
    public void BothSideDocksLeaveMoreRoomForTheTitleAndRespectStoredWidth() =>
        DownloadWindowFixture.Run(fixture =>
        {
            fixture.ShowThreads([DownloadWindowFixture.Thread(1)]);
            fixture.Select(1);
            fixture.Window.PlatformImpl!.Resize(new Size(1560, 860), WindowResizeReason.User);
            fixture.CallWindow("OpenWorkspaceDetails");
            Grid work = fixture.Find<Grid>("WorkspaceContentGrid");
            Border inspector = fixture.Find<Border>("WorkspaceInspector");
            Border list = fixture.Find<Border>("DownloadsPanel");
            var title = Assert.Single(fixture.Threads.Columns, column => column.SortMemberPath == nameof(ThreadRow.Title));
            var status = Assert.Single(fixture.Threads.Columns, column => column.SortMemberPath == nameof(ThreadRow.Status));
            status.Width = new DataGridLength(status.MinWidth);
            FieldInfo stored = typeof(MainWindow).GetField("_workspaceInspectorWidth", PrivateInstance)!;
            MethodInfo setPlacement = typeof(MainWindow).GetMethod("SetDownloadsDockPlacement", PrivateInstance)!;
            foreach (var placement in new[] { ThreadPreviewPlacement.Left, ThreadPreviewPlacement.Right })
            {
                stored.SetValue(fixture.Window, null);
                setPlacement.Invoke(fixture.Window, [placement]);
                fixture.Layout();
                // At 1560 DIP the default has moved a third of the way from 480 to 1000 DIP.
                const double defaultWidth = 653;
                Assert.Equal(defaultWidth, work.ColumnDefinitions[Grid.GetColumn(inspector)].ActualWidth, 0);
                double availableListWidth = work.Bounds.Width - defaultWidth - PanelResizeGrip.DockGap;
                Assert.InRange(list.Bounds.Width, availableListWidth - 1, availableListWidth + 1);
                // At the wide breakpoint both the default and the stored narrow
                // dock have room for the table without losing required columns.
                BooruReviewTestPlatform.Resize(fixture.Window, 1920);
                ContextGestures.Settle(fixture.Window);
                Assert.Equal(1000, inspector.Bounds.Width, 0);
                double titleWidth = title.ActualWidth;

                stored.SetValue(fixture.Window, 480d);
                fixture.CallWindow("UpdateWorkspaceLayout");
                fixture.Layout();
                ContextGestures.Settle(fixture.Window);
                Assert.Equal(480, work.ColumnDefinitions[Grid.GetColumn(inspector)].ActualWidth, 0);
                Assert.Equal(work.Bounds.Width - 480 - PanelResizeGrip.DockGap, list.Bounds.Width, 0);
                Assert.True(titleWidth < title.ActualWidth, $"Title width {titleWidth} to {title.ActualWidth}, minimum {title.MinWidth}");
                BooruReviewTestPlatform.Resize(fixture.Window, 1560);
            }
            return Task.CompletedTask;
        }, preparePlatform: () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

    [Fact]
    public void TheDockGripTintsItsHandleOnHoverAndWiresTheDoubleClickToggle()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement splitter = Assert.Single(XDocument.Load(Root("Desktop/Shell/MainWindow.axaml")).Descendants(),
            element => (string?)element.Attribute(x + "Name") == "WorkspaceInspectorSplitter");
        Assert.Equal(XName.Get("PanelResizeGrip", "using:MeowChan.Desktop.Controls.Docking"), splitter.Name);
        Assert.Equal("True", (string?)splitter.Attribute("DrawHandleOnly"));
        Assert.Equal("Vertical", (string?)splitter.Attribute("Orientation"));
        Assert.Equal("OnInspectorSplitterDoubleTapped", (string?)splitter.Attribute("DoubleTapped"));

        string grip = File.ReadAllText(Root("Desktop/Controls/Docking/PanelResizeGrip.cs"));
        Assert.Contains("IsPointerOver || _dragging ? \"Workspace.Accent\" : \"Workspace.Line.Strong\"", grip);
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
