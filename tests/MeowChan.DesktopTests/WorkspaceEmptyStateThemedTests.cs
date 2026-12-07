using Avalonia.Layout;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// UIX-15: optional title/mascot form, one action, compact first-run band and shared theme bitmaps.
[Collection("Avalonia global state")]
public sealed class WorkspaceEmptyStateThemedTests
{
    [Fact]
    public void TheThemedStateKeepsOneMascotOneTitleOneSentenceAndOneAction() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int clicks = 0;
            Button action = new() { Name = "EmptyAction", Content = "Open reader" };
            action.Click += (_, _) => clicks++;
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("ThemedEmpty", "Choose a thread to read it.", action);
            state.Title = "Open a thread";
            Window window = new() { Width = 900, Height = 600, Content = state, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.NotNull(state.Mascot);
                Assert.NotNull(state.TitleText);
                Assert.Equal("Open a thread", state.TitleText!.Text);
                Assert.Equal("Open a thread", AutomationProperties.GetName(state));
                Assert.Equal("Choose a thread to read it.", AutomationProperties.GetHelpText(state));
                Assert.Same(action, state.Action);
                Assert.Single(state.GetVisualDescendants().OfType<Image>(), image => ReferenceEquals(image, state.Mascot));
                Assert.Single(state.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button, action));
                Assert.Equal(new Control[] { state.Mascot, state.TitleText, state.Sentence, action }, state.Children.ToArray());

                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, clicks);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void RefreshingTheSentenceUpdatesTheAccessibilityHelpText()
    {
        WorkspaceEmptyState state = WorkspaceEmptyState.Create("AccessibleEmpty", "First sentence.");
        state.Title = "Empty";
        Assert.Equal("First sentence.", AutomationProperties.GetHelpText(state));

        state.Sentence!.Text = "Second sentence.";
        state.RefreshAutomation();

        Assert.Equal("Second sentence.", AutomationProperties.GetHelpText(state));
    }

    [Fact]
    public void TheCompactStateFitsTheFirstRunBandAndCanReturnToTheVerticalForm() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button action = new() { Name = "FolderPath", Content = "Enter folder path", HorizontalAlignment = HorizontalAlignment.Left };
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("SetupEmpty", "Choose a download folder to get started.", action);
            state.Title = "Welcome to MeowChan";
            state.IsCompact = true;
            Window window = new() { Width = 544, Height = 400, Content = state, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.True(state.IsCompact);
                Assert.Equal(Orientation.Horizontal, state.Orientation);
                Assert.Equal(2, state.Children.Count);
                Assert.Same(state.Mascot, state.Children[0]);
                Assert.True(state.Bounds.Height <= 104, $"the first-run band is {state.Bounds.Height} dip high");
                Assert.True(state.Sentence!.Bounds.Bottom <= action.Bounds.Top + 0.5);
                Assert.True(action.Bounds.Bottom <= state.Bounds.Bottom + 0.5);
                Assert.Equal(HorizontalAlignment.Left, state.HorizontalAlignment);
                Assert.Equal(TextAlignment.Left, state.TitleText!.TextAlignment);
                Assert.Equal(TextAlignment.Left, state.Sentence.TextAlignment);

                state.IsCompact = false;
                window.UpdateLayout();
                Assert.Equal(Orientation.Vertical, state.Orientation);
                Assert.Equal(new Control[] { state.Mascot, state.TitleText, state.Sentence, action }, state.Children.ToArray());
            }
            finally { window.Close(); }
        });

    [Fact]
    public void TheMascotFollowsTheThemeAndReusesTheSharedDecodedBitmap() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            WorkspaceEmptyState first = WorkspaceEmptyState.Create("FirstEmpty", "First.");
            WorkspaceEmptyState second = WorkspaceEmptyState.Create("SecondEmpty", "Second.");
            first.Title = second.Title = "Themed";
            Window window = new()
            {
                Width = 900, Height = 600, Content = new StackPanel { Children = { first, second } },
                RequestedThemeVariant = ThemeVariant.Light, Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Same(ThemeLogo.BitmapFor(ThemeVariant.Light), first.Mascot!.Source);
                Assert.Same(first.Mascot.Source, second.Mascot!.Source);

                window.RequestedThemeVariant = ThemeVariant.Dark;
                window.UpdateLayout();
                Assert.Same(ThemeLogo.BitmapFor(ThemeVariant.Dark), first.Mascot.Source);
                Assert.NotSame(ThemeLogo.BitmapFor(ThemeVariant.Light), first.Mascot.Source);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void HiddenMascotsReleaseTheirSourceAndKeepTheCopyAndActionDuringModeChanges() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string originalMode = MascotStore.Mode;
            Button action = new() { Content = "Open reader" };
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("Empty", "Choose a thread.", action);
            state.Title = "Open a thread";
            Window window = new() { Width = 180, Height = 300, Content = state };
            try
            {
                MascotStore.SetMode(Config.MascotModeHidden);
                window.Show();
                window.UpdateLayout();
                Image mascot = Assert.IsType<Image>(state.Mascot);
                Assert.Contains(WorkspaceEmptyState.NarrowClass, state.Classes);
                Assert.Equal(32, mascot.Width);
                Assert.False(mascot.IsEffectivelyVisible);
                Assert.Null(mascot.Source);
                Assert.True(state.TitleText!.IsEffectivelyVisible);
                Assert.True(state.Sentence!.IsEffectivelyVisible);
                Assert.True(action.IsEffectivelyVisible);
                double hiddenHeight = state.Bounds.Height;

                MascotStore.SetMode(Config.MascotModeBuiltin);
                window.UpdateLayout();
                Assert.True(mascot.IsEffectivelyVisible);
                Assert.Same(ThemeLogo.BitmapFor(mascot.ActualThemeVariant), mascot.Source);
                Assert.True(state.Bounds.Height > hiddenHeight);

                MascotStore.SetMode(Config.MascotModeHidden);
                window.UpdateLayout();
                Assert.False(mascot.IsEffectivelyVisible);
                Assert.Null(mascot.Source);
                Assert.Equal(hiddenHeight, state.Bounds.Height);
                Assert.Same(action, state.Action);
                Assert.Equal("Choose a thread.", AutomationProperties.GetHelpText(state));
            }
            finally
            {
                window.Close();
                MascotStore.SetMode(originalMode);
            }
        });
}
