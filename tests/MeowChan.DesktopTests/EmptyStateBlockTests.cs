using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// Rule 2.6 (polish plan 04.12.2026, X3/A1): the code-built empty state stands centred in the area that otherwise shows the content,
// with one sentence and at most one action; "really empty" and "filtered empty" switch the sentence in place.
[Collection("Avalonia global state")]
public sealed class EmptyStateBlockTests
{
    [Fact]
    public void TheStateIsCentredInItsAreaWithOneSentenceAndAtMostOneAction() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button reset = new() { Name = "ResetFilters", Content = "Reset filters" };
            WorkspaceEmptyState state = WorkspaceEmptyState.Create("CollectionsEmpty", "No collections yet. Save the current filters to create one.");
            Grid area = new() { Children = { state } };
            Window window = new() { Width = 900, Height = 600, Content = area, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                BooruComponentDispatcher.DrainJobs();
                window.UpdateLayout();
                TextBlock sentence = Assert.IsType<TextBlock>(state.Sentence);
                Assert.Equal(WorkspaceEmptyState.SentenceName, sentence.Name);
                Assert.Contains(WorkspaceEmptyState.TextClass, sentence.Classes);
                Assert.Null(state.Action);
                Assert.Equal(HorizontalAlignment.Center, state.HorizontalAlignment);
                Assert.Equal(VerticalAlignment.Center, state.VerticalAlignment);
                Point centre = state.TranslatePoint(new Point(state.Bounds.Width / 2, state.Bounds.Height / 2), area)!.Value;
                string layout = $"{state.Name} in {window.ActualThemeVariant}: bounds {state.Bounds}, area {area.Bounds}, clip {area.ClipToBounds}";
                double halfPixel = 0.5 / window.RenderScaling;
                Assert.Equal(area.Bounds.Width / 2, centre.X, tolerance: halfPixel);
                Assert.Equal(area.Bounds.Height / 2, centre.Y, tolerance: halfPixel);
                Assert.True(state.Bounds.Width > 0 && state.Bounds.Width <= 400 + 0.5, layout);

                state.Show("No collection matches the filters.", reset);
                BooruComponentDispatcher.DrainJobs();
                window.UpdateLayout();
                Assert.Same(sentence, state.Sentence);
                Assert.Equal("No collection matches the filters.", sentence.Text);
                Assert.Same(reset, state.Action);
                Assert.Equal(new Control[] { state.Mascot, sentence, reset }, state.Children.Where(child => child.IsVisible));
                Assert.True(reset.TranslatePoint(default, state)!.Value.Y >= sentence.Bounds.Bottom, "the action stands below the sentence");
                Assert.True(reset.IsEffectivelyVisible && reset.IsEnabled && reset.Focusable);
                Assert.Equal("Reset filters", reset.Content);
                Assert.True(new Rect(state.Bounds.Size).Contains(reset.Bounds),
                    $"{reset.Name}: {reset.Bounds}, state {state.Bounds}, clip {state.ClipToBounds}, theme {window.ActualThemeVariant}");

                Button other = new() { Content = "Open settings" };
                state.Show("Still empty.", other);
                Assert.Equal(new Control[] { state.Mascot, sentence, other }, state.Children.Where(child => child.IsVisible));
                state.Show("Nothing here.");
                Assert.Equal(new Control[] { state.Mascot, sentence }, state.Children.Where(child => child.IsVisible));
                Assert.Null(state.Action);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AnUntitledStateKeepsTheCallersAccessibilityName()
    {
        WorkspaceEmptyState state = WorkspaceEmptyState.Create("Untitled", "Nothing here.");
        AutomationProperties.SetName(state, "Caller supplied name");

        state.Show("Still nothing.");

        Assert.Equal("Caller supplied name", AutomationProperties.GetName(state));
    }

    [Fact]
    public void AnActionMovesOutOfItsOldPanelAndAStateWithoutSentenceGetsOne()
    {
        Button action = new();
        StackPanel old = new() { Children = { action } };
        WorkspaceEmptyState state = new();
        state.Show("Empty.", action);
        Assert.Empty(old.Children);
        Assert.Equal("Empty.", state.Sentence!.Text);
        Assert.Same(state.Sentence, Assert.Single(state.Children.OfType<TextBlock>()));
        Assert.Same(action, state.Action);
        WorkspaceEmptyState named = WorkspaceEmptyState.Create(null, "x", sentenceName: "OwnSentence");
        Assert.Equal("OwnSentence", named.Sentence!.Name);

        Border icon = new();
        Button existing = new();
        WorkspaceEmptyState xaml = new() { Children = { icon,
            new TextBlock { Classes = { WorkspaceEmptyState.TextClass } }, existing } };
        xaml.Show("Replacement.");
        Assert.Contains(icon, xaml.Children);
        Assert.DoesNotContain(existing, xaml.Children);
        Assert.Null(xaml.Action);
    }
}
