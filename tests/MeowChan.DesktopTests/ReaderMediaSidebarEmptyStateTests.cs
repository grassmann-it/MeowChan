using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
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
    public void ArchiveAndQuietPreviewRespectTheMascotPreferenceAtEveryWidth(string side, bool hideMascots) =>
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
                foreach ((int requested, int width) in new[] { (480, 320), (479, 479), (279, 279), (280, 280) })
                {
                    page.ApplyReaderMediaPreferences(preferences with { SidebarWidth = requested });
                    ContextGestures.Settle(window);

                    Assert.True(page.IsMediaSidebarShown);
                    ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                    Assert.Equal(width, sidebar.Bounds.Width);
                    WorkspaceEmptyState preview = Assert.Single(sidebar.GetVisualDescendants().OfType<WorkspaceEmptyState>());
                    Assert.True(centre.IsEffectivelyVisible);
                    Assert.True(preview.IsEffectivelyVisible);
                    Assert.Equal(Texts.T("emptyState.archive.title"), centre.Title);
                    Assert.Equal(Texts.T("emptyState.readerSidebar.title"), preview.Title);
                    Button action = Assert.IsType<Button>(centre.Action);
                    Assert.True(action.IsEffectivelyVisible);
                    Assert.Contains("primary", action.Classes);
                    Assert.Equal(centre.Bounds.Width, action.Bounds.Width);
                    Assert.Equal(32, action.Bounds.Height);
                    IconLabel group = Assert.Single(action.GetVisualDescendants().OfType<IconLabel>());
                    Assert.Equal(Texts.T("archive.postLink.open"), group.Label.Text);
                    Assert.True(group.IconSlot.IsEffectivelyVisible);
                    Point groupCentre = group.TranslatePoint(new Rect(group.Bounds.Size).Center, action)!.Value;
                    Assert.InRange(Math.Abs(groupCentre.X - action.Bounds.Width / 2), 0, 1);
                    Assert.Null(preview.Action);

                    Assert.Equal(15, centre.TitleText!.FontSize);
                    Assert.Equal(20, centre.TitleText.LineHeight);
                    Assert.Equal(13, preview.TitleText!.FontSize);
                    Assert.Equal(18, preview.TitleText.LineHeight);
                    Assert.Equal(FontWeight.SemiBold, centre.TitleText.FontWeight);
                    Assert.Equal(FontWeight.SemiBold, preview.TitleText.FontWeight);
                    Assert.Equal(13, centre.Sentence!.FontSize);
                    Assert.Equal(centre.Sentence.FontSize, preview.Sentence!.FontSize);

                    bool narrow = width < 280;
                    Assert.Equal(narrow, preview.Classes.Contains(WorkspaceEmptyState.NarrowClass));
                    Assert.False(preview.Classes.Contains("workspace-empty-small"));
                    Assert.Equal(Assert.IsType<double>(preview.FindResource("Workspace.Layout.Space.ControlGap")), preview.Spacing);
                    Assert.Equal(new Thickness(8), preview.Margin);
                    Assert.Equal(64, centre.Mascot!.Width);
                    Assert.Equal(!hideMascots, centre.Mascot.IsEffectivelyVisible);
                    Assert.Equal(!hideMascots, preview.Mascot.IsEffectivelyVisible);
                    Assert.Equal(!hideMascots, preview.Mascot.Source != null);
                    Assert.Equal(narrow ? 32d : 64d, preview.Mascot.Width);
                    Border icon = Assert.Single(preview.Children.OfType<Border>());
                    Assert.Equal(hideMascots, icon.IsEffectivelyVisible);
                    if (hideMascots) Assert.Equal(new Size(40, 40), icon.Bounds.Size);

                    Panel emptyStates = Assert.IsType<Panel>(centre.Parent);
                    Assert.Equal("ArchiveReaderEmptyStates", emptyStates.Name);
                    double centreY = centre.TranslatePoint(new Point(0, centre.Bounds.Height / 2), emptyStates)!.Value.Y;
                    Assert.InRange(Math.Abs(centreY - emptyStates.Bounds.Height / 2), 0, 1);
                    Grid previewHost = Assert.IsType<Grid>(preview.Parent);
                    Assert.Equal(1, Grid.GetRow(preview));
                    double header = previewHost.RowDefinitions[0].ActualHeight + previewHost.RowSpacing;
                    double previewY = preview.TranslatePoint(new Point(0, preview.Bounds.Height / 2), previewHost)!.Value.Y;
                    Assert.InRange(Math.Abs(previewY - (header + previewHost.Bounds.Height) / 2), 0, 1);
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
                ShowPanelHeading = true, EmptyTitleKey = "emptyState.media.noPicture", EmptyKey = "emptyState.media.description",
                EmptyActionKey = "emptyState.media.selectFirst"
            };
            sidebar.EmptyActionRequested += (_, _) => requests++;
            Window window = new() { Width = 320, Height = 820, Content = sidebar, Classes = { MotionPolicy.OffClass } };
            try
            {
                sidebar.ShowEmpty();
                window.Show();
                ContextGestures.Settle(window);

                WorkspaceEmptyState state = Assert.Single(sidebar.GetVisualDescendants().OfType<WorkspaceEmptyState>());
                Button action = Assert.IsType<Button>(state.Action);
                Assert.Equal("ReaderMediaSidebarEmptyAction", action.Name);
                Assert.True(state.IsVisible);
                Assert.True(action.IsVisible);
                Image mascot = Assert.IsType<Image>(state.Mascot);
                Assert.DoesNotContain(WorkspaceEmptyState.NarrowClass, state.Classes);
                Assert.Equal(64, mascot.Width);
                Assert.Equal(Texts.T("emptyState.media.noPicture"), state.Title);
                Assert.Equal(Texts.T("emptyState.media.description"), state.Sentence!.Text);
                Assert.Equal(Texts.T("emptyState.media.description"), sidebar.StatusText);

                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, requests);

                sidebar.EmptyActionEnabled = false;
                sidebar.RefreshEmptyState();
                Assert.True(action.IsVisible);
                Assert.False(action.IsEnabled);

                sidebar.ShowPlaceholder("Loading");
                ContextGestures.Settle(window);
                Assert.True(state.IsEffectivelyVisible);
                Assert.False(state.IsHitTestVisible);
                Assert.Null(state.Action);
                Assert.Equal("Loading", state.Sentence!.Text);
                Assert.Equal("Loading", sidebar.StatusText);

                sidebar.EmptyActionEnabled = true;
                sidebar.ShowEmpty();
                ContextGestures.Settle(window);
                Assert.Same(mascot, state.Mascot);
                Assert.True(state.IsHitTestVisible);
                Assert.Same(action, state.Action);
                Assert.True(action.IsEffectivelyVisible && action.IsEnabled);
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, requests);

                BooruReviewTestPlatform.Resize(window, 220);
                ContextGestures.Settle(window);
                Assert.Contains("workspace-empty-small", state.Classes);
                Assert.Equal(4, state.Spacing);
            }
            finally { window.Close(); }
        });
}
