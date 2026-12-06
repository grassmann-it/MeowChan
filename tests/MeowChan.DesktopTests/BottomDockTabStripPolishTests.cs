using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.DesktopTests.DesignLint;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BottomDockTabStripPolishTests : IDisposable
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private readonly string _language = Texts.Language;

    public BottomDockTabStripPolishTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void TabAlignmentSpacingTnumBadgeAndCompactActionButtonsMatchMetrics() => Show((window, host) =>
    {
        BottomDockTabStrip strip = host.TabStrip;
        Grid row = Assert.IsType<Grid>(strip.Child);
        Button postsButton = Find<Button>(host, "BottomDockTab_posts");
        TextBlock postsTitle = Find<TextBlock>(host, "BottomDockTabTitle_posts");
        TextBlock mediaTitle = Find<TextBlock>(host, "BottomDockTabTitle_media");
        TextBlock mediaBadge = Find<TextBlock>(host, "BottomDockTabBadge_media");
        StackPanel mediaLabel = Assert.IsType<StackPanel>(mediaTitle.Parent);

        Assert.Equal(new Thickness(WorkspaceMetrics.Space4, 0, WorkspaceMetrics.Space4, 0), row.Margin);
        Assert.Equal(new Thickness(WorkspaceMetrics.Space8, 0), postsButton.Padding);
        Assert.Equal(WorkspaceMetrics.Space12, row.Margin.Left + postsButton.Padding.Left);

        Point titleOrigin = postsTitle.TranslatePoint(default, strip)!.Value;
        Assert.Equal(WorkspaceMetrics.Space12 + postsButton.BorderThickness.Left, titleOrigin.X, 0.5);

        Assert.Contains("bottom-dock-tab-title", postsTitle.Classes);
        Assert.Contains("bottom-dock-tab-title", mediaTitle.Classes);
        Assert.Contains("bottom-dock-tab-badge", mediaBadge.Classes);
        Assert.Contains("tnum", mediaBadge.Classes);
        Assert.Equal(WorkspaceMetrics.Space4, mediaLabel.Spacing);

        Point mediaTitleOrigin = mediaTitle.TranslatePoint(default, strip)!.Value;
        Point mediaBadgeOrigin = mediaBadge.TranslatePoint(default, strip)!.Value;
        Assert.Equal(WorkspaceMetrics.Space4, mediaBadgeOrigin.X - (mediaTitleOrigin.X + mediaTitle.Bounds.Width), 0.5);

        string[] actionNames =
        [
            "BottomDockExpand",
            "BottomDockRail",
            "BottomDockHalf",
            "BottomDockFull",
            "BottomDockClose"
        ];
        foreach (string name in actionNames)
        {
            Button action = Find<Button>(host, name);
            Assert.Equal(WorkspaceMetrics.FilterChipHeight, action.Width);
            Assert.Equal(WorkspaceMetrics.FilterChipHeight, action.Height);
            Assert.Equal(0, action.MinWidth);
            Assert.Equal(0, action.MinHeight);
            Assert.Equal(VerticalAlignment.Center, action.VerticalAlignment);
        }

        // Rail mode: Expand button is 28x28 with 2 DIP clearance top and bottom inside the 32 DIP strip.
        Assert.Equal(BottomDockPlan.RailHeight, strip.Bounds.Height, 0.5);
        AssertActionClearance(strip, Find<Button>(host, "BottomDockExpand"));

        // Half (Pinned) mode: active Half action and visible open actions are 28x28 with 2 DIP clearance.
        host.Open();
        Settle(window);
        Button rail = Find<Button>(host, "BottomDockRail");
        Button half = Find<Button>(host, "BottomDockHalf");
        Button full = Find<Button>(host, "BottomDockFull");
        Button close = Find<Button>(host, "BottomDockClose");
        Assert.Contains("bottom-dock-action-active", half.Classes);
        Assert.DoesNotContain("bottom-dock-action-active", full.Classes);
        foreach (Button button in new[] { rail, half, full, close })
            AssertActionClearance(strip, button);

        // Full mode: Full becomes active and keeps 2 DIP clearance.
        host.ToggleFull();
        Settle(window);
        Assert.Contains("bottom-dock-action-active", full.Classes);
        Assert.DoesNotContain("bottom-dock-action-active", half.Classes);
        AssertActionClearance(strip, full);
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void TabHoverAndActiveStatesFollowThemeTokens(string theme) => Show((window, host) =>
    {
        host.Open();
        Settle(window);

        Button postsButton = Find<Button>(host, "BottomDockTab_posts");
        TextBlock postsTitle = Find<TextBlock>(host, "BottomDockTabTitle_posts");
        TextBlock postsBadge = Find<TextBlock>(host, "BottomDockTabBadge_posts");
        Button mediaButton = Find<Button>(host, "BottomDockTab_media");
        TextBlock mediaTitle = Find<TextBlock>(host, "BottomDockTabTitle_media");
        TextBlock mediaBadge = Find<TextBlock>(host, "BottomDockTabBadge_media");

        Color Resource(string key) => Assert.IsAssignableFrom<ISolidColorBrush>(
            window.FindResource(window.ActualThemeVariant, key)).Color;
        Color TextColor(TextBlock block) => Assert.IsAssignableFrom<ISolidColorBrush>(block.Foreground).Color;

        Assert.Contains("bottom-dock-tab-active", postsButton.Classes);
        Assert.DoesNotContain("bottom-dock-tab-active", mediaButton.Classes);
        Assert.Equal(FontWeight.SemiBold, postsTitle.FontWeight);
        Assert.Equal(FontWeight.Normal, mediaTitle.FontWeight);

        Assert.Equal(Resource("Workspace.Text"), TextColor(postsTitle));
        Assert.Equal(Resource("Workspace.Text"), TextColor(postsBadge));
        Assert.Equal(0.8, postsBadge.Opacity, 0.01);

        Assert.Equal(Resource("Workspace.Muted"), TextColor(mediaTitle));
        Assert.Equal(Resource("Workspace.Muted"), TextColor(mediaBadge));
        Assert.Equal(1.0, mediaBadge.Opacity, 0.01);

        // Hovering an inactive tab brightens its title to Workspace.Text; leaving restores Workspace.Muted.
        Point mediaCenter = mediaButton.TranslatePoint(new Point(mediaButton.Bounds.Width / 2, mediaButton.Bounds.Height / 2), window)!.Value;
        window.MouseMove(mediaCenter);
        BooruComponentDispatcher.WaitUntil(() => mediaButton.IsPointerOver, "inactive bottom-dock tab pointerover");
        Settle(window);
        Assert.Equal(Resource("Workspace.Text"), TextColor(mediaTitle));

        window.MouseMove(new Point(-1, -1));
        BooruComponentDispatcher.WaitUntil(() => !mediaButton.IsPointerOver, "inactive bottom-dock tab pointer exit");
        Settle(window);
        Assert.Equal(Resource("Workspace.Muted"), TextColor(mediaTitle));

        // Hovering the active tab reveals the Workspace.Hover background pill on PART_ContentPresenter.
        Point postsCenter = postsButton.TranslatePoint(new Point(postsButton.Bounds.Width / 2, postsButton.Bounds.Height / 2), window)!.Value;
        window.MouseMove(postsCenter);
        BooruComponentDispatcher.WaitUntil(() => postsButton.IsPointerOver, "active bottom-dock tab pointerover");
        Settle(window);
        ContentPresenter postsPresenter = Assert.Single(postsButton.GetVisualDescendants().OfType<ContentPresenter>(),
            part => part.Name == "PART_ContentPresenter");
        Assert.Equal(Resource("Workspace.Hover"), Assert.IsAssignableFrom<ISolidColorBrush>(postsPresenter.Background).Color);
    }, theme: theme);

    [Theory]
    [InlineData("de", 1280)]
    [InlineData("ru", 1280)]
    [InlineData("ru", 900)]
    public void LongLocalizedTabTitlesStayAlignedAndCompact(string language, double width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage(language);
        BottomDockHost host = new()
        {
            MainContent = new Border { Name = "MainArea" }
        };
        host.SetTabs(
        [
            new("thread", () => new Border { Name = "ThreadBody" }, titleKey: "bottomDock.tab.thread", badge: "1234"),
            new("media", () => new Border { Name = "MediaBody" }, titleKey: "bottomDock.tab.media", badge: "56"),
            new("replies", () => new Border { Name = "RepliesBody" }, titleKey: "bottomDock.tab.replies", badge: "7")
        ], "thread");
        Window window = new()
        {
            Width = width,
            Height = 720,
            Classes = { MotionPolicy.OffClass },
            Content = new Border { Child = host }
        };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            host.Open();
            Settle(window);

            BottomDockTabStrip strip = host.TabStrip;
            Grid row = Assert.IsType<Grid>(strip.Child);
            Button firstButton = Find<Button>(host, "BottomDockTab_thread");
            TextBlock firstTitle = Find<TextBlock>(host, "BottomDockTabTitle_thread");
            Assert.Equal(Texts.T("bottomDock.tab.thread"), firstTitle.Text);
            Assert.Equal(1, firstTitle.MaxLines);
            Assert.Equal(TextTrimming.CharacterEllipsis, firstTitle.TextTrimming);
            Assert.Equal(BottomDockPlan.RailHeight, strip.Bounds.Height, 0.5);
            Assert.Equal(WorkspaceMetrics.Space12 + firstButton.BorderThickness.Left, firstTitle.TranslatePoint(default, strip)!.Value.X, 0.5);

            foreach (string actionName in new[] { "BottomDockRail", "BottomDockHalf", "BottomDockFull", "BottomDockClose" })
            {
                Button action = Find<Button>(host, actionName);
                AssertActionClearance(strip, action);
                Point topRight = action.TranslatePoint(new Point(action.Bounds.Width, 0), row)!.Value;
                Assert.True(topRight.X <= row.Bounds.Width + 0.5, $"{language}/{width}: {actionName} overflowed row");
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void StylesUseDynamicTokensAndBottomDockTabStripPassesDesignLint()
    {
        XElement stylesRoot = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!;
        XElement Style(string selector) => Assert.Single(stylesRoot.Elements(A + "Style"),
            element => (string?)element.Attribute("Selector") == selector);
        string? Setting(string selector, string property) => (string?)Assert.Single(Style(selector).Elements(A + "Setter"),
            setter => (string?)setter.Attribute("Property") == property).Attribute("Value");

        Assert.Equal("{DynamicResource Workspace.Text.Meta}", Setting("Button.bottom-dock-tab", "FontSize"));
        Assert.Equal("{DynamicResource Workspace.Radius.Control}",
            Setting("Button.bottom-dock-tab /template/ ContentPresenter#PART_ContentPresenter", "CornerRadius"));
        Assert.Equal("{DynamicResource Workspace.Hover}",
            Setting("Button.bottom-dock-tab.bottom-dock-tab-active:pointerover /template/ ContentPresenter#PART_ContentPresenter", "Background"));
        Assert.Equal("{DynamicResource Workspace.Muted}",
            Setting("Button.bottom-dock-tab TextBlock.bottom-dock-tab-title", "Foreground"));
        Assert.Equal("{DynamicResource Workspace.Text}",
            Setting("Button.bottom-dock-tab:pointerover TextBlock.bottom-dock-tab-title", "Foreground"));
        Assert.Equal("{DynamicResource Workspace.Text}",
            Setting("Button.bottom-dock-tab.bottom-dock-tab-active TextBlock.bottom-dock-tab-title", "Foreground"));
        Assert.Equal("SemiBold",
            Setting("Button.bottom-dock-tab.bottom-dock-tab-active TextBlock.bottom-dock-tab-title", "FontWeight"));
        Assert.Equal("{DynamicResource Workspace.Muted}",
            Setting("TextBlock.bottom-dock-tab-badge", "Foreground"));
        Assert.Equal("{DynamicResource Workspace.Text}",
            Setting("Button.bottom-dock-tab.bottom-dock-tab-active TextBlock.bottom-dock-tab-badge", "Foreground"));
        Assert.Equal("0.8",
            Setting("Button.bottom-dock-tab.bottom-dock-tab-active TextBlock.bottom-dock-tab-badge", "Opacity"));

        string tabStripPath = "Desktop/Controls/Docking/BottomDockTabStrip.cs";
        Assert.Empty(DesignLintScanner.ScanFile(tabStripPath, File.ReadAllText(Root(tabStripPath))));
    }

    private static void AssertActionClearance(BottomDockTabStrip strip, Button button)
    {
        Assert.True(button.IsVisible);
        Assert.Equal(WorkspaceMetrics.FilterChipHeight, button.Bounds.Width, 0.5);
        Assert.Equal(WorkspaceMetrics.FilterChipHeight, button.Bounds.Height, 0.5);
        double top = button.TranslatePoint(default, strip)!.Value.Y;
        double bottomGap = strip.Bounds.Height - (top + button.Bounds.Height);
        Assert.Equal(2.0, top, 0.5);
        Assert.Equal(2.0, bottomGap, 0.5);
    }

    private static T Find<T>(BottomDockHost host, string name) where T : Control =>
        Assert.Single(host.GetVisualDescendants().OfType<T>(), element => element.Name == name);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Show(Action<Window, BottomDockHost> exercise, string theme = "Dark") =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BottomDockHost host = new()
            {
                MainContent = new Border { Name = "MainArea" }
            };
            host.SetTabs(
            [
                new("posts", () => new Border { Name = "PostsBody" }, title: "Posts", badge: "12"),
                new("media", () => new Border { Name = "MediaBody" }, title: "Media", badge: "42"),
                new("replies", () => new Border { Name = "RepliesBody" }, title: "Replies", badge: "7")
            ], "posts");
            Window window = new()
            {
                Width = 1280,
                Height = 720,
                Classes = { MotionPolicy.OffClass },
                RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light,
                Content = new Border { Child = host }
            };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Settle(window);
                exercise(window, host);
            }
            finally { window.Close(); }
        });

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
