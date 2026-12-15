using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class ReaderWheelScrollTests
{
    private static double DipPerWheelUnit => OperatingSystem.IsLinux() ? 110 : 50;

    [Fact]
    public Task TheLargeReaderPostsHaveOnlyAVerticalScrollBarAndUseTheFullViewportHeight() =>
        WithThread((_, _, scroll, _) =>
        {
            ScrollBar bar = Assert.Single(scroll.GetVisualDescendants().OfType<ScrollBar>(),
                candidate => ReferenceEquals(candidate.TemplatedParent, scroll));
            Assert.Equal(Orientation.Vertical, bar.Orientation);
            Assert.True(bar.IsEffectivelyVisible);
            Assert.Equal(0, scroll.ScrollBarMaximum.X);
            Assert.True(scroll.ScrollBarMaximum.Y > 0);
            ScrollContentPresenter viewport = Assert.IsType<ReaderPostScrollContentPresenter>(scroll.Presenter);
            Assert.Equal(scroll.Bounds.Height, viewport.Bounds.Height);
        });

    [Fact]
    public Task WheelMovesTheViewportWithoutChangingTheSelectedPost() => WithThread((page, window, scroll, card) =>
    {
        ReaderBodyTextBlock text = card.GetVisualDescendants().OfType<ReaderBodyTextBlock>().First();
        ScrollContentPresenter viewport = Assert.IsType<ReaderPostScrollContentPresenter>(scroll.Presenter);
        ScrollGestureRecognizer gesture = Assert.Single(viewport.GestureRecognizers.OfType<ScrollGestureRecognizer>());
        Assert.True(gesture.CanVerticallyScroll);
        Assert.Equal(viewport.Viewport, gesture.Viewport);
        double start = scroll.Offset.Y;
        Assert.True(start > 220 && scroll.ScrollBarMaximum.Y - start > 220);

        Assert.True(Wheel(window, text, new Vector(0, -1)));
        Assert.Equal(start + DipPerWheelUnit, scroll.Offset.Y, 5);
        Assert.True(Wheel(window, viewport, new Vector(0, 1)));
        Assert.Equal(start, scroll.Offset.Y, 5);

        Assert.True(Wheel(window, text, new Vector(0, -1), KeyModifiers.Control));
        Assert.False(Wheel(window, text, new Vector(0, -1), KeyModifiers.Shift));
        Assert.False(Wheel(window, text, new Vector(1, 0)));
        Assert.Equal(start, scroll.Offset.Y, 5);

        ScrollGestureEventArgs touch = new(ScrollGestureEventArgs.GetNextFreeId(), new Vector(0, 25));
        text.RaiseEvent(touch);
        Assert.True(touch.Handled);
        Assert.Equal(start + 25, scroll.Offset.Y, 5);
        window.UpdateLayout();
        Assert.Equal("120", page.CurrentReaderPostId);
        Assert.True(card.IsSelected);
    });

    [Fact]
    public Task SmallTouchpadDeltasAccumulateAndWholeDeltasShareTheSameScale() => WithThread((_, window, scroll, card) =>
    {
        ReaderBodyTextBlock text = card.GetVisualDescendants().OfType<ReaderBodyTextBlock>().First();
        double start = scroll.Offset.Y;
        Assert.True(scroll.ScrollBarMaximum.Y - start > 400);
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);

        // XInput2 forwards both scroll axes in one event. Small diagonal updates must all move the viewport.
        for (int index = 0; index < 16; ++index)
        {
            double drift = index % 2 == 0 ? 0.008 : -0.012;
            Assert.True(Wheel(window, text, pointer, new Vector(drift, -0.02)));
            Assert.Equal(start + (index + 1) * 0.02 * DipPerWheelUnit, scroll.Offset.Y, 5);
        }

        foreach (double delta in new[] { -0.99, -1.0, -1.01, 0.99, 1.0, 1.01 })
        {
            double before = scroll.Offset.Y;
            Assert.True(Wheel(window, text, pointer, new Vector(0, delta)));
            Assert.Equal(before - delta * DipPerWheelUnit, scroll.Offset.Y, 5);
        }
        double expected = start + 0.32 * DipPerWheelUnit;
        Assert.Equal(expected, scroll.Offset.Y, 5);
        window.UpdateLayout();
        Assert.InRange(scroll.Offset.Y, expected - 1, expected + 1);
    });

    [Fact]
    public Task NestedViewersHandleTheirOwnWheelAndEdgesChainWithTheOriginalDelta() => WithThread((_, window, scroll, card) =>
    {
        Border content = new() { Height = 400 };
        ScrollViewer nested = new()
        {
            Content = content, Width = 100, Height = 80,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        card.GetVisualDescendants().OfType<Panel>().First().Children.Add(nested);
        window.UpdateLayout();

        ScrollContentPresenter viewport = Assert.IsType<ReaderPostScrollContentPresenter>(scroll.Presenter);
        Assert.IsType<ScrollContentPresenter>(nested.Presenter);
        double start = scroll.Offset.Y;
        Assert.True(Wheel(window, content, new Vector(0, -1)));
        Assert.Equal(50, nested.Offset.Y, 5);
        Assert.Equal(start, scroll.Offset.Y, 5);

        nested.Offset = new Vector(0, nested.ScrollBarMaximum.Y);
        Assert.True(Wheel(window, content, new Vector(0, -1)));
        Assert.Equal(start + DipPerWheelUnit, scroll.Offset.Y, 5);

        scroll.Offset = new Vector(0, 5);
        Assert.True(Wheel(window, viewport, new Vector(0, 1)));
        Assert.Equal(0, scroll.Offset.Y);
        Vector? chainedDelta = null;
        window.PointerWheelChanged += (_, e) => chainedDelta = e.Delta;
        Vector diagonal = new(0.01, 0.2);
        Assert.False(Wheel(window, viewport, diagonal));
        Assert.Equal<Vector?>(diagonal, chainedDelta);
    });

    private static async Task WithThread(Action<ArchivePage, Window, ScrollViewer, ListBoxItem> test)
    {
        using ReaderArchiveTestFixture fixture = new();
        ResourceId thread = new("4chan", "g", "100");
        CapturedPost[] captured = Enumerable.Range(0, 60).Select(index => new CapturedPost((100 + index).ToString(),
            index, PostFieldPresence.All, Html: $"Saved post {index}<br>Second line<br>Third line", Attachments: [])).ToArray();
        ArchivedThreadView view = await fixture.CaptureAsync(thread, "Wheel input", captured);

        fixture.Run(page =>
        {
            Window window = new() { Width = 1180, Height = 800, Content = page.DetachReader() };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                ReaderArchiveTestFixture.Load(page, view);
                BooruComponentDispatcher.Wait(page.FocusPostAsync("120"));
                window.UpdateLayout();
                ReaderPostList posts = page.FindControl<ReaderPostList>("ArchivePosts")!;
                ScrollViewer scroll = Assert.IsType<ScrollViewer>(posts.Scroll);
                ListBoxItem card = Assert.IsAssignableFrom<ListBoxItem>(posts.ContainerFromIndex(posts.SelectedIndex));
                test(page, window, scroll, card);
            }
            finally { window.Close(); }
        }, hosted: true);
    }

    private static bool Wheel(Window window, Control target, Vector delta, KeyModifiers modifiers = KeyModifiers.None)
    {
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        return Wheel(window, target, pointer, delta, modifiers);
    }

    private static bool Wheel(Window window, Control target, Pointer pointer, Vector delta, KeyModifiers modifiers = KeyModifiers.None)
    {
        PointerWheelEventArgs wheel = new(target, pointer, window, target.TranslatePoint(new Point(4, 4), window)!.Value,
            0, new PointerPointProperties(), modifiers, delta);
        target.RaiseEvent(wheel);
        return wheel.Handled;
    }
}
