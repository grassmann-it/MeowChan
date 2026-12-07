using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderMediaSidebarEmptyStateTests : IDisposable
{
    public ReaderMediaSidebarEmptyStateTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    [Theory]
    [InlineData("Right", false)]
    [InlineData("Left", true)]
    public void ArchiveAndSidebarShareTypographyAndAMidlineAtBothPanelWidths(string side, bool hideMascots) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalMode = MascotStore.Mode;
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            Window window = new() { Width = 1600, Height = 820, Content = page, Classes = { MotionPolicy.OffClass } };
            try
            {
                MascotStore.SetMode(hideMascots ? Config.MascotModeHidden : Config.MascotModeBuiltin);
                ReaderMediaPreferences preferences = ReaderMediaPreferences.From(new Config
                {
                    ReaderMediaSidebar = true,
                    ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                    ReaderMediaSidebarSide = side,
                    ReaderMediaSidebarMinimumWidth = Config.ReaderMediaSidebarMinimumWidthMinimum
                });
                page.ApplyReaderMediaPreferences(preferences);
                window.Show();

                WorkspaceEmptyState centre = page.FindControl<WorkspaceEmptyState>("ArchiveSelectHintState")!;
                Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
                foreach (int width in new[] { 480, 279, 280 })
                {
                    page.ApplyReaderMediaPreferences(preferences with { SidebarWidth = width });
                    window.UpdateLayout();

                    Assert.True(page.IsMediaSidebarShown);
                    ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                    Assert.Equal(width, sidebar.Bounds.Width);
                    WorkspaceEmptyState preview = Assert.Single(sidebar.GetVisualDescendants().OfType<WorkspaceEmptyState>());
                    Assert.True(centre.IsEffectivelyVisible);
                    Assert.True(preview.IsEffectivelyVisible);
                    Assert.Equal(Texts.T("emptyState.archive.title"), centre.Title);
                    Assert.Equal(Texts.T("emptyState.readerSidebar.title"), preview.Title);
                    Assert.True(Assert.IsType<Button>(centre.Action).IsEffectivelyVisible);
                    Assert.Null(preview.Action);

                    Assert.Equal(24, centre.TitleText!.FontSize);
                    Assert.Equal(centre.TitleText.FontSize, preview.TitleText!.FontSize);
                    Assert.Equal(centre.TitleText.LineHeight, preview.TitleText.LineHeight);
                    Assert.Equal(centre.TitleText.FontWeight, preview.TitleText.FontWeight);
                    Assert.Equal(13, centre.Sentence!.FontSize);
                    Assert.Equal(centre.Sentence.FontSize, preview.Sentence!.FontSize);

                    bool narrow = width < 280;
                    Assert.Equal(narrow, preview.Classes.Contains(WorkspaceEmptyState.NarrowClass));
                    Assert.Equal(narrow ? 4 : centre.Spacing, preview.Spacing);
                    Assert.Equal(narrow ? new Thickness(12) : centre.Margin, preview.Margin);
                    Assert.Equal(64, centre.Mascot!.Width);
                    Assert.Equal(narrow ? 32 : centre.Mascot.Width, preview.Mascot!.Width);
                    Assert.Equal(!hideMascots, centre.Mascot.IsEffectivelyVisible);
                    Assert.Equal(!hideMascots, preview.Mascot.IsEffectivelyVisible);

                    double centreY = centre.TranslatePoint(new Point(0, centre.Bounds.Height / 2), pane)!.Value.Y;
                    double previewY = preview.TranslatePoint(new Point(0, preview.Bounds.Height / 2), pane)!.Value.Y;
                    Assert.InRange(Math.Abs(centreY - previewY), 0, 1);
                }
            }
            finally
            {
                window.Close();
                page.EndLifetime();
                MascotStore.SetMode(originalMode);
            }
        });

    [Fact]
    public void TheMediaSidebarUsesTheThemedEmptyStateAndRunsItsSingleAction() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int requests = 0;
            ReaderMediaSidebar sidebar = new()
            {
                ShowPanelHeading = true, EmptyTitleKey = "emptyState.media.title", EmptyKey = "emptyState.media.description",
                EmptyActionKey = "emptyState.media.selectFirst"
            };
            sidebar.EmptyActionRequested += (_, _) => requests++;
            Window window = new() { Width = 320, Height = 820, Content = sidebar, Classes = { MotionPolicy.OffClass } };
            try
            {
                sidebar.ShowEmpty();
                window.Show();
                window.UpdateLayout();

                WorkspaceEmptyState state = Assert.Single(sidebar.GetVisualDescendants().OfType<WorkspaceEmptyState>());
                Button action = Assert.IsType<Button>(state.Action);
                Assert.Equal("ReaderMediaSidebarEmptyAction", action.Name);
                Assert.True(state.IsVisible);
                Assert.True(action.IsVisible);
                Image mascot = Assert.IsType<Image>(state.Mascot);
                Assert.DoesNotContain(WorkspaceEmptyState.NarrowClass, state.Classes);
                Assert.Equal(64, mascot.Width);
                Assert.Equal(Texts.T("emptyState.media.title"), state.Title);
                Assert.Equal(Texts.T("emptyState.media.description"), state.Sentence!.Text);
                Assert.Equal(Texts.T("emptyState.media.description"), sidebar.StatusText);

                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, requests);

                sidebar.EmptyActionEnabled = false;
                sidebar.RefreshEmptyState();
                Assert.True(action.IsVisible);
                Assert.False(action.IsEnabled);

                sidebar.ShowPlaceholder("Loading");
                window.UpdateLayout();
                Assert.False(state.IsVisible);
                Assert.Equal("Loading", sidebar.StatusText);

                sidebar.ShowEmpty();
                Assert.Same(mascot, state.Mascot);
            }
            finally { window.Close(); }
        });
}
