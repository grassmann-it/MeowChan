using Avalonia;
using Avalonia.Controls;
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
            Assert.Equal(0, commits);
            if (escape) window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            if (stale) current = false;
            window.MouseUp(to, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expected, commits);
            Assert.DoesNotContain("workspace-drop-target", target.Classes);
        }
        finally { window.Close(); }
    });
}
