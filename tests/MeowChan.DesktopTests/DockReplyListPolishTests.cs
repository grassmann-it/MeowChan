using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DockReplyListPolishTests : IDisposable
{
    private static readonly Avalonia.Input.Pointer SyntheticMouse = new(1, PointerType.Mouse, true);

    public DockReplyListPolishTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void EmptyStateIsCenteredAndHeadingIsHiddenWhenTargetIsNull() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        DockReplyList view = new("DownloadsDockReplies", (_, _) => { });
        Window window = new() { Width = 600, Height = 260, Content = view, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.UpdateLayout();

            Assert.Equal(new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8, WorkspaceMetrics.Space8, WorkspaceMetrics.Space8), view.Margin);
            Assert.Equal(WorkspaceMetrics.Space4, view.RowSpacing);

            TextBlock heading = Assert.IsType<TextBlock>(view.Children[0]);
            ListBox list = Assert.IsType<ListBox>(view.Children[1]);
            TextBlock empty = Assert.IsType<TextBlock>(view.Children[2]);

            Assert.False(heading.IsVisible);
            Assert.Null(heading.Text);
            Assert.Contains("workspace-meta", heading.Classes);
            Assert.Contains("tnum", heading.Classes);

            Assert.False(list.IsVisible);
            Assert.Contains("inspector-recent-posts", list.Classes);
            Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(list));

            Assert.True(empty.IsVisible);
            Assert.Contains(WorkspaceEmptyState.TextClass, empty.Classes);
            Assert.Equal(HorizontalAlignment.Center, empty.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Center, empty.VerticalAlignment);
            Assert.Equal(TextAlignment.Center, empty.TextAlignment);
            Assert.Equal(TextWrapping.Wrap, empty.TextWrapping);
            Assert.Equal("No replies.", empty.Text);

            double emptyCenterX = (empty.Bounds.Left + empty.Bounds.Right) / 2;
            double emptyCenterY = (empty.Bounds.Top + empty.Bounds.Bottom) / 2;
            Assert.True(empty.Bounds.Left > WorkspaceMetrics.Space24);
            Assert.True(empty.Bounds.Top > WorkspaceMetrics.Space24);
            Assert.InRange(Math.Abs(emptyCenterX - view.Bounds.Width / 2), 0, 1.0);
            Assert.InRange(Math.Abs(emptyCenterY - view.Bounds.Height / 2), 0, WorkspaceMetrics.Space4);

            view.Show("4242", null);
            window.UpdateLayout();
            Assert.True(heading.IsVisible);
            Assert.Equal("No. 4242", heading.Text);
            Assert.True(empty.IsVisible);
            Assert.Equal("Loading posts…", empty.Text);

            view.Show("4242", InspectorReplyList.Empty);
            window.UpdateLayout();
            Assert.True(heading.IsVisible);
            Assert.True(empty.IsVisible);
            Assert.Equal("No replies.", empty.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ReplyRowsUseFramelessSurfaceTnumHandCursorMutedChevronAndOpenOnDoubleTapOrEnter() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        List<(string Id, Control Origin)> opened = new();
        DockReplyList view = new("DownloadsDockReplies", (id, origin) => opened.Add((id, origin)));
        Window window = new()
        {
            Width = 600,
            Height = 260,
            Content = view,
            RequestedThemeVariant = ThemeVariant.Light,
            Classes = { MotionPolicy.OffClass }
        };
        try
        {
            view.Show("4242", new InspectorReplyList([new("4246", ">>4246"), new("4250", ">>4250")], 0));
            window.Show();
            window.UpdateLayout();

            TextBlock heading = Assert.IsType<TextBlock>(view.Children[0]);
            ListBox list = Assert.IsType<ListBox>(view.Children[1]);
            TextBlock empty = Assert.IsType<TextBlock>(view.Children[2]);

            Assert.True(heading.IsVisible);
            Assert.Equal("No. 4242", heading.Text);
            Assert.True(list.IsVisible);
            Assert.False(empty.IsVisible);

            Assert.Equal(default(Thickness), list.BorderThickness);
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(list.Background).Color);

            ListBoxItem item0 = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            Grid row0 = Assert.Single(item0.GetVisualDescendants().OfType<Grid>(),
                g => g.Children.Count == 2 && g.Children[0] is TextBlock && g.Children[1] is Border);

            Assert.Equal(2, row0.ColumnDefinitions.Count);
            Assert.Equal(WorkspaceMetrics.Space8, row0.ColumnSpacing);
            Assert.Equal(Brushes.Transparent, row0.Background);
            Assert.Same(PointerCursors.Hand, row0.Cursor);
            Assert.Equal(">>4246", ToolTip.GetTip(row0));

            TextBlock label = Assert.IsType<TextBlock>(row0.Children[0]);
            Assert.Equal(">>4246", label.Text);
            Assert.Contains("tnum", label.Classes);
            Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
            Assert.Equal(VerticalAlignment.Center, label.VerticalAlignment);

            IconGlyph chevron = Assert.IsType<IconGlyph>(row0.Children[1]);
            Assert.Equal(14, chevron.Width);
            Assert.Equal(14, chevron.Height);
            Assert.False(chevron.IsHitTestVisible);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(chevron));
            Assert.Equal(1, Grid.GetColumn(chevron));

            Color lightMuted = Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(window.ActualThemeVariant, "Workspace.Muted")).Color;
            Assert.Equal(lightMuted, Assert.IsAssignableFrom<ISolidColorBrush>(chevron.Foreground).Color);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            window.UpdateLayout();

            Color darkMuted = Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(window.ActualThemeVariant, "Workspace.Muted")).Color;
            Assert.NotEqual(lightMuted, darkMuted);
            Assert.Equal(darkMuted, Assert.IsAssignableFrom<ISolidColorBrush>(chevron.Foreground).Color);
            Assert.Equal(default(Thickness), list.BorderThickness);
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(list.Background).Color);

            list.SelectedIndex = 0;
            window.UpdateLayout();
            Assert.Equal(new Thickness(2, 0, 0, 0), item0.BorderThickness);

            item0.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
                new PointerEventArgs(InputElement.PointerReleasedEvent, item0, SyntheticMouse, null, default, 0,
                    PointerPointProperties.None, KeyModifiers.None))
            { Source = item0 });
            Assert.Single(opened);
            Assert.Equal(("4246", (Control)list), opened[0]);

            list.SelectedIndex = 1;
            window.UpdateLayout();
            list.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = list });
            Assert.Equal(2, opened.Count);
            Assert.Equal(("4250", (Control)list), opened[1]);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void LanguageSwitchUpdatesHeadingEmptyStateAndAccessibleName() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        DockReplyList view = new("DownloadsDockReplies", (_, _) => { });
        Window window = new() { Width = 600, Height = 260, Content = view, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.UpdateLayout();

            TextBlock heading = Assert.IsType<TextBlock>(view.Children[0]);
            ListBox list = Assert.IsType<ListBox>(view.Children[1]);
            TextBlock empty = Assert.IsType<TextBlock>(view.Children[2]);

            Assert.Equal("No replies.", empty.Text);
            Assert.Equal("Replies", AutomationProperties.GetName(list));

            Texts.SetLanguage("de");
            Assert.Equal("Keine Antworten.", empty.Text);
            Assert.Equal("Antworten", AutomationProperties.GetName(list));

            Texts.SetLanguage("ru");
            Assert.Equal("Ответов нет.", empty.Text);
            Assert.Equal(Texts.T("bottomDock.tab.replies"), AutomationProperties.GetName(list));

            view.Show("4242", null);
            Assert.Equal(Texts.T("reader.postNumber", "4242"), heading.Text);
            Assert.Equal(Texts.T("detail.postsLoading"), empty.Text);

            Texts.SetLanguage("de");
            Assert.Equal("Nr. 4242", heading.Text);
            Assert.Equal("Posts werden geladen…", empty.Text);

            Texts.SetLanguage("en");
            Assert.Equal("No. 4242", heading.Text);
            Assert.Equal("Loading posts…", empty.Text);
        }
        finally { window.Close(); }

        DockReplyList detached = new("ArchiveDockReplies", (_, _) => { });
        detached.Show("101", InspectorReplyList.Empty);
        Assert.Equal("No. 101", Assert.IsType<TextBlock>(detached.Children[0]).Text);
        Assert.Equal("No replies.", Assert.IsType<TextBlock>(detached.Children[2]).Text);

        Texts.SetLanguage("de");
        detached.Show("101", InspectorReplyList.Empty);
        Assert.Equal("Nr. 101", Assert.IsType<TextBlock>(detached.Children[0]).Text);
        Assert.Equal("Keine Antworten.", Assert.IsType<TextBlock>(detached.Children[2]).Text);
    });
}
