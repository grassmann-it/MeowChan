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
    public void StatusTooltipAndAccessibleNameStaySetAcrossSessionTicksAndStartupErrors(string language) =>
        DownloadWindowFixture.Run(fixture =>
        {
            MainWindow window = fixture.Window;
            window.SessionHost.Config.ShowTitleBarStatus = false;
            window.ApplyFooterDisplayPreferences();
            DesktopSessionHost session = fixture.WindowField<DesktopSessionHost>("_session");
            TextBlock status = fixture.Find<TextBlock>("WorkspaceStatus");
            Button statistics = fixture.Find<Button>("WorkspaceStatisticsButton");
            ShrinkRowPanel row = fixture.Find<ShrinkRowPanel>("WorkspaceStatusRow");
            BooruReviewTestPlatform.Resize(window, 800);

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

                string expectedStatus = Texts.T("shell.paused");
                string totals = Texts.T("downloads.statusSummary", 0, 0, 0, 0);
                string open = Texts.T("footer.statistics.open", Texts.T("nav.status"));
                Assert.Equal(expectedStatus, status.Text);
                AssertDetails(expectedStatus, totals);

                // Subsequent ticks and ShrinkRowPanel arranges must keep the full-text tooltip intact.
                fixture.CallWindow("RefreshWorkspaceStatusText");
                row.InvalidateArrange();
                fixture.Layout();
                AssertDetails(expectedStatus, totals);

                // With a startup error set, the tooltip carries both the status text and the error (without duplicating identical text).
                SetStartupError(session, "Storage relocation warning");
                fixture.CallWindow("RefreshWorkspaceStatusText");
                fixture.Layout();
                AssertDetails(expectedStatus, "Storage relocation warning", totals);

                SetStartupError(session, expectedStatus);
                fixture.CallWindow("RefreshWorkspaceStatusText");
                fixture.Layout();
                AssertDetails(expectedStatus, totals);

                // Clearing the startup error keeps the full status text as tooltip instead of null.
                SetStartupError(session, null);
                fixture.CallWindow("RefreshWorkspaceStatusText");
                fixture.Layout();
                AssertDetails(expectedStatus, totals);

                void AssertDetails(params string[] lines)
                {
                    Assert.Equal(string.Join(Environment.NewLine, lines), ToolTip.GetTip(statistics));
                    Assert.Equal(string.Join(Environment.NewLine, lines.Prepend(open)), AutomationProperties.GetName(statistics));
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
            GridSplitter splitter = fixture.Find<GridSplitter>("WorkspaceInspectorSplitter");

            BooruReviewTestPlatform.Resize(window, 1400);
            fixture.ShowThreads([DownloadWindowFixture.Thread(1)]);
            fixture.Select(1);
            fixture.CallWindow("OpenWorkspaceDetails");
            fixture.Layout();

            Assert.True(inspector.IsVisible);
            Assert.True(splitter.IsVisible);
            AssertDockedStyle(inspector);

            // Narrow (< 1120 px) opens details as an E4 overlay over the right side of the table.
            BooruReviewTestPlatform.Resize(window, 900);
            if (!inspector.IsVisible) fixture.CallWindow("OpenWorkspaceDetails");
            fixture.Layout();

            Assert.True(inspector.IsVisible);
            Assert.False(splitter.IsVisible);
            AssertOverlayStyle(inspector);

            // Theme switches update the DynamicResource bindings in overlay mode.
            window.RequestedThemeVariant = ThemeVariant.Light;
            fixture.Layout();
            AssertOverlayStyle(inspector);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            fixture.Layout();
            AssertOverlayStyle(inspector);

            // Returning to a docked width restores the flat workspace-section-flush surface without shadow.
            BooruReviewTestPlatform.Resize(window, 1400);
            Assert.True(inspector.IsVisible);
            Assert.True(splitter.IsVisible);
            AssertDockedStyle(inspector);

            // Returning to narrow overlay and then hiding clears the overlay properties as well.
            BooruReviewTestPlatform.Resize(window, 900);
            Assert.True(inspector.IsVisible);
            AssertOverlayStyle(inspector);

            fixture.CallWindow("ToggleWorkspaceDetails");
            fixture.Layout();
            Assert.False(inspector.IsVisible);
            AssertDockedStyle(inspector);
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
