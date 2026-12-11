using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class WorkspaceDragTests
{
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public void HighlightIsTransientAndOnlyACurrentLeftReleaseCommits(bool escape, bool stale, int expected) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var source = new Border { Background = Brushes.Transparent, Height = 60, Focusable = true };
        var target = new Border { Background = Brushes.Transparent, Height = 60 };
        var stack = new StackPanel { Children = { source, target } };
        var window = new Window { Width = 240, Height = 160, Content = stack };
        object payload = new();
        bool current = true;
        int commits = 0;
        WorkspaceDrag.Source(source, (_, _) => new(payload, () => current));
        WorkspaceDrag.Target(target, (value, _) => ReferenceEquals(value, payload)
            ? new(target, () => commits++) : null);
        try
        {
            window.Show();
            window.Activate();
            source.Focus();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsActive);
            Point from = source.TranslatePoint(new Rect(source.Bounds.Size).Center, window)!.Value;
            Point to = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.Contains("workspace-drop-target", target.Classes);
            Assert.Equal(0.65, target.Opacity);
            Assert.Equal(0, commits);
            if (escape) window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            if (stale) current = false;
            window.MouseUp(to, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expected, commits);
            Assert.DoesNotContain("workspace-drop-target", target.Classes);
            Assert.Equal(1, target.Opacity);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void MovingBetweenTargetsAndLosingCaptureRestoresOpacityAndKeepsLocalBindings() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Border source = new() { Background = Brushes.Transparent, Height = 50 };
        Border styled = new() { Background = Brushes.Transparent, Height = 50 };
        Border bound = new() { Background = Brushes.Transparent, Height = 50 };
        using IDisposable? idle = styled.SetValue(Visual.OpacityProperty, 0.85, BindingPriority.Style);
        Border opacitySource = new() { Opacity = 0.9 };
        using IDisposable binding = bound.Bind(Visual.OpacityProperty, opacitySource.GetObservable(Visual.OpacityProperty));
        StackPanel stack = new() { Children = { source, styled, bound } };
        Window window = new() { Width = 240, Height = 200, Content = stack };
        IPointer? pointer = null;
        WorkspaceDrag.Source(source, (press, _) =>
        {
            pointer = press.Pointer;
            return new(new object(), () => true);
        });
        WorkspaceDrag.Target(styled, (_, _) => new(styled, () => throw new InvalidOperationException("The drag was cancelled.")));
        WorkspaceDrag.Target(bound, (_, _) => new(bound, () => throw new InvalidOperationException("The drag was cancelled.")));
        try
        {
            window.Show();
            window.Activate();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Point At(Control control) => control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;

            window.MouseDown(At(source), MouseButton.Left);
            window.MouseMove(At(styled), RawInputModifiers.LeftMouseButton);
            Assert.Equal(0.65, styled.Opacity);
            window.MouseMove(At(bound), RawInputModifiers.LeftMouseButton);
            Assert.Equal(0.85, styled.Opacity);
            Assert.Contains("workspace-drop-target", bound.Classes);
            Assert.Equal(0.9, bound.Opacity);
            opacitySource.Opacity = 0.8;
            Assert.Equal(0.8, bound.Opacity);

            styled.IsEnabled = false;
            window.MouseMove(At(styled), RawInputModifiers.LeftMouseButton);
            Assert.DoesNotContain("workspace-drop-target", bound.Classes);
            Assert.DoesNotContain("workspace-drop-target", styled.Classes);
            styled.IsEnabled = true;
            window.MouseMove(At(styled), RawInputModifiers.LeftMouseButton);
            Assert.Equal(0.65, styled.Opacity);
            pointer!.Capture(null);
            Assert.DoesNotContain("workspace-drop-target", styled.Classes);
            Assert.Equal(0.85, styled.Opacity);
            Assert.Equal(0.8, bound.Opacity);
        }
        finally { window.Close(); }
    });
}
