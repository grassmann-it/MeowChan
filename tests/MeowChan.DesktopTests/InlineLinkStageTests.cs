using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class InlineLinkStageTests
{
    [Fact]
    public void MacThreadLinkUsesCommandForMediaAndControlForTheMenu() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: true);
        InlineLinkText link = new() { Background = Brushes.Transparent };
        List<bool> activated = [];
        int menus = 0;
        link.Present(new("Thread", "Open", 1, (_, alternate) => activated.Add(alternate), _ =>
        {
            menus++;
            return OriginLinkMenus.Thread(NoAction, NoAction, NoAction, NoAction);
        }));
        Window window = new() { Width = 400, Height = 220, Content = link };
        try
        {
            window.Show();
            window.Activate();
            ContextGestures.Settle(window);
            ContextGestures.Click(link, modifiers: RawInputModifiers.Meta);
            Assert.True(Assert.Single(activated));
            Assert.Equal(0, menus);
            ContextGestures.ControlClick(link);
            Assert.Equal(1, menus);
            Assert.Single(activated);
        }
        finally { window.Close(); }
        static void NoAction() { }
    });

    [Fact]
    public void HeaderLinkReleasesBelowTheDragThresholdAndKeepsItsOwnKeys() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter(macOS: false);
        Button before = new() { Content = "Before" };
        InlineLinkText link = new() { Background = Brushes.Transparent };
        Grid header = new() { Height = 40, Background = Brushes.Transparent, Children = { link } };
        StackPanel root = new() { Children = { before, header } };
        Window window = new() { Width = 400, Height = 220, Content = root };
        List<bool> activated = [];
        int drags = 0;
        link.Present(new("A thread title", "Open thread in reader", 1, (_, alternate) => activated.Add(alternate)));
        WorkspaceDrag.Source(header, (press, _) =>
        {
            if (press.KeyModifiers != KeyModifiers.None) return null;
            press.Handled = true;
            return new(new object(), () => true, dragging => { if (dragging) drags++; });
        });
        try
        {
            window.Show();
            window.Activate();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Point from = link.TranslatePoint(new Rect(link.Bounds.Size).Center, window)!.Value;
            window.MouseDown(from, MouseButton.Left);
            Assert.Empty(activated);
            Point almost = from + new Vector(5, 0);
            window.MouseMove(almost, RawInputModifiers.LeftMouseButton);
            window.MouseUp(almost, MouseButton.Left);
            Assert.Equal(new[] { false }, activated);
            Assert.Equal(0, drags);

            window.MouseDown(from, MouseButton.Left);
            Point threshold = from + new Vector(6, 0);
            window.MouseMove(threshold, RawInputModifiers.LeftMouseButton);
            window.MouseMove(from, RawInputModifiers.LeftMouseButton);
            window.MouseUp(from, MouseButton.Left);
            Assert.Single(activated);
            Assert.Equal(1, drags);

            ContextGestures.MiddleClick(link);
            ContextGestures.ControlClick(link);
            Assert.Equal(new[] { false, true, true }, activated);
            Assert.True(before.Focus(NavigationMethod.Tab));
            Press(window, Key.Tab, PhysicalKey.Tab);
            Assert.True(link.IsFocused);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(new[] { false, true, true, false }, activated);

            link.Present(null);
            Assert.False(link.IsTabStop);
            Assert.Null(link.Text);
            Assert.Null(ToolTip.GetTip(link));
            Assert.Null(AutomationProperties.GetName(link));
            Assert.Null(AutomationProperties.GetHelpText(link));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void GoToIsLocalToTheStageAndKeepsThePositionSlotWhenEditing() => BooruComponentDispatcher.Run(() =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button outside = new() { Content = "Outside the stage" };
        MediaStageBar bar = new("GoToTestBar");
        StackPanel stage = new() { Children = { bar } };
        Window window = new() { Width = 400, Height = 220, Content = new StackPanel { Children = { outside, stage } } };
        List<int> jumps = [];
        bar.BindPositionJump(stage, jumps.Add);
        bar.SetPosition(2, 20, "Medium 2 of 20", "post A");
        var editor = Assert.Single(bar.Children.OfType<TextBox>());
        var shortcut = CommandBindings.Gesture("media.stage.goto")!;
        RawInputModifiers modifiers = shortcut.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
        try
        {
            window.Show();
            window.Activate();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Rect previous = bar.Previous.Bounds, next = bar.Next.Bounds;
            Assert.True(outside.Focus(NavigationMethod.Tab));
            Press(window, shortcut.Key, PhysicalKey.G, modifiers);
            Assert.False(editor.IsVisible);

            Assert.True(bar.Previous.Focus(NavigationMethod.Tab));
            Press(window, shortcut.Key, PhysicalKey.G, modifiers);
            Assert.True(editor.IsFocused);
            Assert.Equal("2", editor.SelectedText);
            window.UpdateLayout();
            Assert.Equal(previous, bar.Previous.Bounds);
            Assert.Equal(next, bar.Next.Bounds);
            editor.Text = "21";
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Empty(jumps);
            Assert.Contains("workspace-invalid", editor.Classes);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(editor.IsVisible);
            Assert.Equal("2 / 20", bar.Position.Text);
            Assert.True(bar.Position.IsFocused);

            ContextGestures.Click(bar.Position);
            editor.Text = "20";
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(new[] { 20 }, jumps);
            Assert.False(editor.IsVisible);

            Press(window, shortcut.Key, PhysicalKey.G, modifiers);
            Assert.True(editor.IsFocused);
            bar.SetPosition(2, 20, "Medium 2 of 20", "post B");
            Assert.False(editor.IsVisible);
            bar.SetPositionExposed(false);
            Assert.Equal(string.Empty, bar.Position.Text);
            Assert.Null(ToolTip.GetTip(bar.Position));
            Assert.Null(AutomationProperties.GetName(bar.Position));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SingleAttachmentHidesOnlyThePostCounterAndKeepsNeighbourNavigation() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            MediaStageBar bar = new("AttachmentBar");
            bar.BindPositionJump(bar, _ => { });
            bar.SetAttachmentPosition(1, 1, "post A", false, true);
            Assert.Equal(string.Empty, bar.Position.Text);
            Assert.False(bar.Position.IsLink);
            Assert.Null(ToolTip.GetTip(bar.Position));
            Assert.True(bar.Next.IsEnabled);
            Assert.False(bar.Previous.IsEnabled);
            bar.SetAttachmentPosition(2, 3, "post B", true, true);
            Assert.Equal("2 / 3", bar.Position.Text);
            Assert.True(bar.Position.IsLink);
            bar.SetPosition(1, 1, null);
            Assert.Equal("1 / 1", bar.Position.Text);
        });

    [Fact]
    public void OriginMenusExposeOnlyReadNavigationAndCopyCommands()
    {
        static void NoAction() { }
        static string?[] Commands(ContextMenuBuilder menu)
        {
            ContextMenuEntry[] entries = menu.ToModel().Entries.ToArray();
            Assert.All(entries, entry => Assert.False(entry.Dangerous));
            return entries.Select(entry => entry.CommandId).ToArray();
        }
        Assert.Equal(new[] { "board.show-in-media", "board.browse-archive", "location.open-source" },
            Commands(OriginLinkMenus.BoardMenu(NoAction, NoAction, NoAction)));
        Assert.Equal(new[] { "gallery.show-in-thread", "thread.show-in-media", "location.open-source", "post.copy-link" },
            Commands(OriginLinkMenus.Thread(NoAction, NoAction, NoAction, NoAction)));
        Assert.Equal(new[] { "post.copy-number", "post.copy-link", "post.open-source" },
            Commands(OriginLinkMenus.Post(NoAction, NoAction, NoAction)));
        Assert.Equal(new[] { "post.copy-number" }, Commands(OriginLinkMenus.Post(NoAction)));
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
        ContextGestures.Settle(window);
    }
}
