using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class InspectorRecentPostPolishTests
{
    private static ResourceDictionary Published(int shapePercent)
    {
        Config config = new() { PersonalAppearance = new() { ShapePercent = shapePercent } };
        ResolvedDesignTokens tokens = ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Light, config.PersonalDesignTokens).Tokens!;
        ResourceDictionary resources = new();
        DesignTokenRuntime.WriteResources(resources, tokens);
        return resources;
    }

    private static void Publish(Window window, int shapePercent)
    {
        foreach ((object key, object? value) in Published(shapePercent))
            window.Resources[key] = value;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void QuotePreviewOpensUpwardWithTabularHeaderAndWorkspaceMetrics() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        InspectorQuotePreview preview = new();

        Assert.Equal(PlacementMode.Top, preview.Popup.Placement);
        Assert.Equal(-WorkspaceMetrics.Space4, preview.Popup.VerticalOffset);

        Border card = Assert.IsType<Border>(preview.Popup.Child);
        Assert.Equal(new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8), card.Padding);

        StackPanel stack = Assert.IsType<StackPanel>(card.Child);
        Assert.Equal(WorkspaceMetrics.Space4, stack.Spacing);

        TextBlock header = Assert.IsType<TextBlock>(stack.Children[0]);
        Assert.Contains("workspace-meta", header.Classes);
        Assert.Contains("tnum", header.Classes);

        Border target = new() { Width = 120, Height = 24 };
        Window window = new()
        {
            Width = 400,
            Height = 300,
            Content = new Grid { Children = { target, preview.Popup } }
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            preview.Show(target, new Rect(0, 0, 40, 16), ">>4244 · 12:00", "Quoted post body");
            Assert.True(preview.IsOpen);
            Assert.Equal(PlacementMode.Top, preview.Popup.Placement);
            preview.Hide();
            Assert.False(preview.IsOpen);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void TheConfiguredExcerptLinesApplyToExistingAndNewRows() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        InspectorRecentPostList list = new();
        Window window = new() { Width = 480, Height = 400, Content = list };
        InspectorRecentPost post = new("1", "Post 1", "", "First excerpt", "Full text", "");
        try
        {
            list.SetPosts([post]);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            TextBlock Excerpt(int index, string text) => Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index))
                .GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == text);

            Assert.Equal(3, Excerpt(0, post.Excerpt).MaxLines);
            list.SetExcerptLines(8);
            Assert.Equal(8, Excerpt(0, post.Excerpt).MaxLines);
            InspectorRecentPost later = post with { Id = "2", Excerpt = "Second excerpt" };
            list.SetPosts([post, later]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(8, Excerpt(1, later.Excerpt).MaxLines);
            list.SetExcerptLines(1);
            Assert.Equal(1, Excerpt(1, later.Excerpt).MaxLines);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void RecentPostRowUsesMutedCenteredDisclosureReplyGapsDynamicCardRadiusAndReadIcon() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();

        InspectorRecentPostList list = new();
        Window window = new()
        {
            Width = 480,
            Height = 400,
            RequestedThemeVariant = ThemeVariant.Light,
            Content = list
        };
        try
        {
            Publish(window, 100);
            InspectorRecentPost post = new("4244", "#4244 · 12:00", "2026-12-06 12:00", "First line", "Full body", "0 media");
            list.SetPosts([post]);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            ListBoxItem row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            Panel disclosure = row.GetVisualDescendants().OfType<Panel>().Single(panel => panel.Name == "RecentPostDisclosure");
            Assert.Equal(VerticalAlignment.Center, disclosure.VerticalAlignment);

            Assert.True(window.TryFindResource("Workspace.Muted", ThemeVariant.Light, out object? lightMuted));
            Assert.Equal(lightMuted, disclosure.GetValue(TextElement.ForegroundProperty));
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.TryFindResource("Workspace.Muted", ThemeVariant.Dark, out object? darkMuted));
            Assert.NotEqual(lightMuted, darkMuted);
            Assert.Equal(darkMuted, disclosure.GetValue(TextElement.ForegroundProperty));
            window.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();

            Assert.True(list.FocusPosts());
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("4244", list.OpenPostId);
            Assert.Equal(VerticalAlignment.Top, disclosure.VerticalAlignment);

            WrapPanel replies = row.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Name == "RecentPostReplies");
            Assert.Equal(WorkspaceMetrics.Space4, replies.ItemSpacing);
            Assert.Equal(WorkspaceMetrics.Space4, replies.LineSpacing);
            list.SetReplies("4244", new InspectorReplyList(
                [new("4246", ">>4246"), new("4247", ">>4247"), new("4248", ">>4248")], 1));

            list.SetNested("4244", new InspectorNestedPost("4243", "#4243 · 11:59", "2026-12-06 11:59", "",
                new ReaderBodyDocument("Quoted text", [], false)));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.True(replies.IsVisible);
            Assert.Equal(3, replies.Children.OfType<Button>().Count());

            Border nested = row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "RecentPostNested");
            Assert.True(nested.IsVisible);
            Assert.Equal(new CornerRadius(6), nested.CornerRadius);
            Publish(window, 0);
            Assert.Equal(default, nested.CornerRadius);
            Publish(window, 150);
            Assert.Equal(new CornerRadius(9), nested.CornerRadius);

            Button read = row.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RecentPostRead");
            Assert.IsType<string>(read.Content);
            Assert.Equal(Texts.T("detail.openRecentPost"), read.Content);
            Assert.NotNull(read.ContentTemplate);
            Assert.Equal(CommandCatalog.Get("thread.read").Icon, IconButtons.KeyOf(read));

            ContentPresenter presenter = read.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(part => part.Name == "PART_ContentPresenter");
            StackPanel iconLabel = Assert.IsType<StackPanel>(presenter.Child);
            Assert.Equal(2, iconLabel.Children.Count);
            Assert.IsType<Border>(iconLabel.Children[0]);
            TextBlock label = Assert.IsType<TextBlock>(iconLabel.Children[1]);
            Assert.Equal(Texts.T("detail.openRecentPost"), label.Text);
        }
        finally
        {
            window.Close();
        }
    });
}
