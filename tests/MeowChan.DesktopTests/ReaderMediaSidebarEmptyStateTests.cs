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
                Assert.Contains(WorkspaceEmptyState.NarrowClass, state.Classes);
                Assert.Equal(32, mascot.Width);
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
