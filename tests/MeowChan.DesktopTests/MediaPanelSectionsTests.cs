using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaPanelSectionsTests
{
    [Theory]
    [InlineData(280)]
    [InlineData(360)]
    [InlineData(480)]
    public void FixedColumnActionPairNeverStacksAndFillsTheRow(double width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button undo = new() { Content = "Undo last tag change" };
        Button stamp = new() { Content = "Apply stamp tags" };
        PanelActionStack.Present(undo, "rotate-ccw", compactLabel: true, compactSpacing: true, fill: true);
        PanelActionStack.Present(stamp, "tag", compactLabel: true, compactSpacing: true, fill: true);
        PanelActionStack actions = new("PinnedActions")
        {
            FillRow = true,
            StackBelowWidth = 0,
            FixedColumns = 2,
            Children = { undo, stamp }
        };
        MediaPanelSections sections = new() { Width = width - 32, Actions = actions };
        Window window = new() { Width = 520, Height = 500, Content = sections };
        try
        {
            window.Show();
            window.UpdateLayout();
            double rowWidth = sections.Bounds.Width;
            Assert.Equal(undo.Bounds.Top, stamp.Bounds.Top, 0.5);
            Assert.Equal(0, undo.Bounds.Left, 0.5);
            Assert.Equal(rowWidth, stamp.Bounds.Right, 0.5);
            Assert.Equal(undo.Bounds.Width, stamp.Bounds.Width, 0.5);
            Assert.Equal(undo.Bounds.Right + 8, stamp.Bounds.Left, 0.5);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(240)]
    [InlineData(280)]
    [InlineData(360)]
    [InlineData(480)]
    public void SectionsHaveOneSeparatorAndActionsWrapAtTheirMeasuredWidth(double width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button show = new() { Content = "Show in thread" };
        Button edit = new() { Content = "Edit tags" };
        PanelActionStack.Present(show, "file-text");
        PanelActionStack.Present(edit, "edit-2");
        PanelActionStack actions = new("Actions") { Children = { show, edit } };
        Control rating = new Border { Height = 32 };
        Control tags = new Border { Height = 40 };
        Control info = new Border { Height = 80 };
        MediaPanelSections sections = new() { Width = width - 32, Rating = rating, Tags = tags, Info = info, Actions = actions };
        Window window = new() { Width = 520, Height = 500, Content = sections };
        try
        {
            window.Show();
            window.UpdateLayout();
            Rect BoundsIn(Control control) => new(control.TranslatePoint(default, sections)!.Value, control.Bounds.Size);
            Assert.True(BoundsIn(rating).Bottom < BoundsIn(tags).Top);
            Assert.True(BoundsIn(tags).Bottom < BoundsIn(info).Top);
            Assert.True(BoundsIn(info).Bottom < BoundsIn(actions).Top);
            Assert.Equal(3, sections.Children.OfType<Border>().Count(divider => divider.IsVisible));
            Assert.Equal(show.DesiredSize.Width, show.Bounds.Width, 0.5);
            Assert.Equal(edit.DesiredSize.Width, edit.Bounds.Width, 0.5);
            Assert.Equal(WorkspaceMetrics.InputHeight, show.Bounds.Height, 0.5);
            bool fits = show.Bounds.Width + 8 + edit.Bounds.Width <= sections.Bounds.Width;
            Assert.Equal(fits ? show.Bounds.Top : show.Bounds.Bottom + 8, edit.Bounds.Top, 0.5);
            Assert.Equal(fits ? show.Bounds.Right + 8 : show.Bounds.Left, edit.Bounds.Left, 0.5);
            sections.Tags = null;
            window.UpdateLayout();
            Assert.Equal(2, sections.Children.OfType<Border>().Count(divider => divider.IsVisible));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(240, false)]
    [InlineData(280, false)]
    [InlineData(320, true)]
    [InlineData(480, true)]
    public void FilledActionPairSharesTheRowWidthAndStacksBelowThePanelThreshold(double width, bool sideBySide) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button show = new() { Content = "Show" };
        Button edit = new() { Content = "Edit tags" };
        PanelActionStack.Present(show, "file-text", compactLabel: true, compactSpacing: true, fill: true);
        PanelActionStack.Present(edit, "edit-2", compactLabel: true, compactSpacing: true, fill: true);
        PanelActionStack actions = new("Actions")
        {
            FillRow = true,
            StackBelowWidth = WorkspaceMetrics.MediaFactStackWidth,
            Children = { show, edit }
        };
        MediaPanelSections sections = new() { Width = width - 32, Actions = actions };
        Window window = new() { Width = 520, Height = 500, Content = sections };
        try
        {
            window.Show();
            window.UpdateLayout();
            double rowWidth = sections.Bounds.Width;
            Assert.Equal(rowWidth, actions.Bounds.Width, 0.5);
            if (sideBySide)
            {
                double expected = (rowWidth - 8) / 2;
                Assert.Equal(show.Bounds.Top, edit.Bounds.Top, 0.5);
                Assert.Equal(0, show.Bounds.Left, 0.5);
                Assert.Equal(show.Bounds.Right + 8, edit.Bounds.Left, 0.5);
                Assert.Equal(rowWidth, edit.Bounds.Right, 0.5);
                Assert.Equal(expected, show.Bounds.Width, 0.5);
                Assert.Equal(expected, edit.Bounds.Width, 0.5);
            }
            else
            {
                Assert.Equal(0, show.Bounds.Left, 0.5);
                Assert.Equal(0, edit.Bounds.Left, 0.5);
                Assert.Equal(rowWidth, show.Bounds.Width, 0.5);
                Assert.Equal(rowWidth, edit.Bounds.Width, 0.5);
                Assert.Equal(show.Bounds.Bottom + 8, edit.Bounds.Top, 0.5);
            }
            edit.IsVisible = false;
            window.UpdateLayout();
            Assert.Equal(0, show.Bounds.Left, 0.5);
            Assert.Equal(rowWidth, show.Bounds.Width, 0.5);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void FilledActionPairStacksWhenAColumnCannotFitItsLabel() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button show = new() { Content = "Show in thread" };
        Button edit = new() { Content = "Edit all assigned media tags" };
        PanelActionStack.Present(show, "file-text", compactLabel: true, compactSpacing: true, fill: true);
        PanelActionStack.Present(edit, "edit-2", compactLabel: true, compactSpacing: true, fill: true);
        PanelActionStack actions = new("Actions")
        {
            FillRow = true,
            StackBelowWidth = WorkspaceMetrics.MediaFactStackWidth,
            Children = { show, edit }
        };
        MediaPanelSections sections = new() { Width = 288, Actions = actions };
        Window window = new() { Width = 520, Height = 500, Content = sections };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Equal(288, show.Bounds.Width, 0.5);
            Assert.Equal(288, edit.Bounds.Width, 0.5);
            Assert.Equal(show.Bounds.Bottom + 8, edit.Bounds.Top, 0.5);
        }
        finally { window.Close(); }
    });
}
