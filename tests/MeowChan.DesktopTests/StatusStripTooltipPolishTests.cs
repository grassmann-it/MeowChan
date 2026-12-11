using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class StatusStripTooltipPolishTests : IDisposable
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public StatusStripTooltipPolishTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void TitleBarTooltipsAndAccessibleNamesStaySetAcrossSessionTicksAndStartupErrors(string language) =>
        DownloadWindowFixture.Run(fixture =>
        {
            MainWindow window = fixture.Window;
            DesktopSessionHost session = window.SessionHost;
            Button downloads = fixture.Find<Button>("TitleBarActiveDownloads");
            Button problems = fixture.Find<Button>("TitleBarProblems");
            BooruReviewTestPlatform.Resize(window, 1400);

            Texts.SetLanguage(language);
            DesktopSessionProjection original = session.Projection;
            Publish(session, original with
            {
                Version = original.Version + 1,
                IsPaused = true,
                View = original.View with { State = DesktopSessionState.Ready }
            });
            try
            {
                fixture.CallWindow("RefreshSession");
                fixture.Layout();

                string paused = Texts.T("shell.paused");
                string active = Texts.Count("footer.statistics.active.count", 0);
                string problemsBefore = Texts.Count("footer.statistics.problems.count", 0);
                string problem = Texts.Count("footer.statistics.problems.count", 1);
                AssertBadge(downloads, paused + Environment.NewLine + active);
                AssertBadge(problems, problemsBefore);

                fixture.CallWindow("RefreshWorkspaceStatusText");
                window.InvalidateArrange();
                fixture.Layout();
                AssertBadge(downloads, paused + Environment.NewLine + active);
                AssertBadge(problems, problemsBefore);

                SetStartupError(session, "Storage relocation warning");
                fixture.CallWindow("RefreshWorkspaceStatusText");
                AssertBadge(problems, problem + Environment.NewLine + "Storage relocation warning");

                SetStartupError(session, paused);
                fixture.CallWindow("RefreshWorkspaceStatusText");
                AssertBadge(downloads, paused + Environment.NewLine + active);
                AssertBadge(problems, problem + Environment.NewLine + paused);

                SetStartupError(session, null);
                fixture.CallWindow("RefreshWorkspaceStatusText");
                AssertBadge(problems, problemsBefore);

                static void AssertBadge(Button button, string tip)
                {
                    Assert.True(button.IsEffectivelyVisible);
                    Assert.Equal(tip, ToolTip.GetTip(button));
                    Assert.Equal(tip, AutomationProperties.GetName(button));
                }
            }
            finally
            {
                SetStartupError(session, null);
            }
            return Task.CompletedTask;
        }, language: language);

    [Fact]
    public void NarrowOverlayInspectorUsesE4ElevationAndClearsItWhenDockedOrHidden() =>
        DownloadWindowFixture.Run(fixture =>
        {
            MainWindow window = fixture.Window;
            window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Right;
            Border inspector = fixture.Find<Border>("WorkspaceInspector");
            Border surface = fixture.Find<Border>("DownloadsInspectorSurface");
            GridSplitter splitter = fixture.Find<GridSplitter>("WorkspaceInspectorSplitter");

            BooruReviewTestPlatform.Resize(window, 1400);
            fixture.ShowThreads([DownloadWindowFixture.Thread(1)]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.Layout();

            Assert.True(inspector.IsVisible);
            Assert.True(splitter.IsVisible);
            AssertDockedStyle(surface);

            // Narrow (< 1120 px) opens details as an E4 overlay over the right side of the table.
            BooruReviewTestPlatform.Resize(window, 900);
            if (!inspector.IsVisible) fixture.CallWindow("OpenWorkspaceDetails");
            fixture.Layout();

            Assert.True(inspector.IsVisible);
            Assert.False(splitter.IsVisible);
            Assert.True(surface.IsEffectivelyVisible);
            AssertOverlayStyle(surface);

            // Theme switches update the DynamicResource bindings in overlay mode.
            window.RequestedThemeVariant = ThemeVariant.Light;
            fixture.Layout();
            AssertOverlayStyle(surface);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            fixture.Layout();
            AssertOverlayStyle(surface);

            // Returning to a docked width restores the flat workspace-section-flush surface without shadow.
            BooruReviewTestPlatform.Resize(window, 1400);
            Assert.True(inspector.IsVisible);
            Assert.True(splitter.IsVisible);
            AssertDockedStyle(surface);

            // Returning to narrow overlay and then hiding clears the overlay properties as well.
            BooruReviewTestPlatform.Resize(window, 900);
            Assert.True(inspector.IsVisible);
            AssertOverlayStyle(surface);

            fixture.CallWindow("ToggleWorkspaceDetails");
            fixture.Layout();
            Assert.False(inspector.IsVisible);
            AssertDockedStyle(surface);
            return Task.CompletedTask;
        });

    private static void AssertOverlayStyle(Border inspector)
    {
        Assert.Equal(ResourceColor(inspector, "Workspace.Overlay"),
            Assert.IsAssignableFrom<ISolidColorBrush>(inspector.Background).Color);
        Assert.Equal(ResourceColor(inspector, "Workspace.CardEdge"),
            Assert.IsAssignableFrom<ISolidColorBrush>(inspector.BorderBrush).Color);
        BoxShadows expectedShadow = ResourceShadows(inspector, "Workspace.Shadow.Overlay");
        Assert.True(expectedShadow.Count > 0);
        Assert.Equal(expectedShadow, inspector.BoxShadow);
        Assert.Equal(new Thickness(1), inspector.BorderThickness);
    }

    private static void AssertDockedStyle(Border inspector)
    {
        Assert.Equal(ResourceColor(inspector, "Workspace.Panel"),
            Assert.IsAssignableFrom<ISolidColorBrush>(inspector.Background).Color);
        Assert.Equal(ResourceColor(inspector, "Workspace.Border"),
            Assert.IsAssignableFrom<ISolidColorBrush>(inspector.BorderBrush).Color);
        Assert.Equal(default, inspector.BoxShadow);
        Assert.Equal(new Thickness(0), inspector.BorderThickness);
    }

    private static Color ResourceColor(Control control, string key) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(control.FindResource(control.ActualThemeVariant, key)).Color;

    private static BoxShadows ResourceShadows(Control control, string key) =>
        Assert.IsType<BoxShadows>(control.FindResource(control.ActualThemeVariant, key));

    private static void Publish(DesktopSessionHost host, DesktopSessionProjection projection) =>
        typeof(DesktopSessionHost).GetField("_published", PrivateInstance)!.SetValue(host, projection);

    private static void SetStartupError(DesktopSessionHost host, string? error) =>
        typeof(DesktopSessionHost).GetField("_startupError", PrivateInstance)!.SetValue(host, error);
}
