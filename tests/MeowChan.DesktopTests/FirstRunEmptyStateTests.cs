using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FirstRunEmptyStateTests : IDisposable
{
    public FirstRunEmptyStateTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage("en");

    [Fact]
    public void TheFirstRunBandShowsMilaOrSimbaAndFocusesTheFolderField() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            FirstRunSetupWindow window = new(new Config { DownloadPath = folder.Path },
                _ => Task.FromResult(new FirstRunSetupCommitResult(false))) { Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();
                WorkspaceEmptyState state = window.FindControl<WorkspaceEmptyState>("SetupEmptyState")!;
                Button action = window.FindControl<Button>("SetupEmptyAction")!;
                TextBox path = window.FindControl<TextBox>("SetupFolderInput")!;

                Assert.True(state.IsCompact);
                Assert.NotNull(state.Mascot);
                Assert.Equal(Texts.T("emptyState.welcome.title"), state.Title);
                Assert.Equal(Texts.T("emptyState.welcome.description"), state.Sentence!.Text);
                Assert.Equal(Texts.T("emptyState.welcome.action"), action.Content);
                Assert.Same(action, state.Action);
                Assert.True(state.Bounds.Height <= 104, $"the first-run band is {state.Bounds.Height} dip high");
                Assert.Single(window.GetVisualDescendants().OfType<WorkspaceEmptyState>(), candidate => ReferenceEquals(candidate, state));

                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(path.IsKeyboardFocusWithin);
                Assert.Equal(0, path.SelectionStart);
                Assert.Equal(path.Text?.Length ?? 0, path.SelectionEnd);
            }
            finally { window.Close(); }
        });
}
