using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
    [Fact]
    public Task WholeWheelNotchesMoveTheViewportWithoutChangingTheSelectedPost() => WithThread((page, window, scroll, card) =>
    {
        ReaderBodyTextBlock text = card.GetVisualDescendants().OfType<ReaderBodyTextBlock>().First();
        ScrollContentPresenter viewport = Assert.IsType<ReaderPostScrollContentPresenter>(scroll.Presenter);
        ScrollGestureRecognizer gesture = Assert.Single(viewport.GestureRecognizers.OfType<ScrollGestureRecognizer>());
        Assert.True(gesture.CanVerticallyScroll);
        Assert.Equal(viewport.Viewport, gesture.Viewport);
        double start = scroll.Offset.Y;
        Assert.True(start > 220 && scroll.ScrollBarMaximum.Y - start > 220);

        Assert.True(Wheel(window, text, new Vector(0, -1)));
        Assert.Equal(start + 110, scroll.Offset.Y, 5);
        Assert.True(Wheel(window, viewport, new Vector(0, 1)));
        Assert.Equal(start, scroll.Offset.Y, 5);
        Assert.True(Wheel(window, text, new Vector(0, -0.5)));
        Assert.Equal(start + 25, scroll.Offset.Y, 5);

        Assert.True(Wheel(window, text, new Vector(0, -1), KeyModifiers.Control));
        Assert.False(Wheel(window, text, new Vector(0, -1), KeyModifiers.Shift));
        Assert.False(Wheel(window, text, new Vector(1, 0)));
        Assert.Equal(start + 25, scroll.Offset.Y, 5);
        window.UpdateLayout();
        Assert.Equal("120", page.CurrentReaderPostId);
        Assert.True(card.IsSelected);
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
        Assert.Equal(start + 110, scroll.Offset.Y, 5);

        scroll.Offset = new Vector(0, 5);
        Assert.True(Wheel(window, viewport, new Vector(0, 1)));
        Assert.Equal(0, scroll.Offset.Y);
        Vector? chainedDelta = null;
        window.PointerWheelChanged += (_, e) => chainedDelta = e.Delta;
        Assert.False(Wheel(window, viewport, new Vector(0, 1)));
        Assert.Equal<Vector?>(new Vector(0, 1), chainedDelta);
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
        PointerWheelEventArgs wheel = new(target, pointer, window, target.TranslatePoint(new Point(4, 4), window)!.Value,
            0, new PointerPointProperties(), modifiers, delta);
        target.RaiseEvent(wheel);
        return wheel.Handled;
    }
}
