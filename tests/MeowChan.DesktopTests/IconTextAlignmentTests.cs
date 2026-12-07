using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.DesktopTests.Support;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class IconTextAlignmentTests
{
    [Fact]
    public void RenderedHeartHelpStatusAndStarsStayCenteredInTheirSlots() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        FilterToggleButton filter = new();
        filter.Show("Filter", 2, "Filter, 2");
        IconLabel help = new(CommandBindings.NamedIcon("help-circle"), new TextBlock { Text = "Help" });
        IconLabel status = new(CommandBindings.NamedIcon("info"), new TextBlock { Text = "Status" });
        GalleryDecisionRow decisions = new("CenteredDecision", compact: true);
        decisions.Show(new GalleryDecisionView(3, GalleryDecisionCoverage.All, null, false, true));
        Window window = MakeWindow(new StackPanel { Children = { filter, new Button { Content = help }, new Button { Content = status }, decisions } });
        try
        {
            Show(window, scaling: 2);
            foreach (IconLabel content in new[] { Content(filter), help, status, Content(decisions.FavoriteButton) })
            {
                Rect slot = Bounds(content.Children[0], window);
                AssertCentered(content.Icon, slot, 1);
                Near(slot.Center.Y, Bounds(content.Label, window).Center.Y);
            }
            foreach (Button button in decisions.StarButtons)
            {
                Border glyph = Assert.IsType<Border>(button.Content);
                Rect slot = Bounds(button, window);
                Near(slot.Center.X, Bounds(glyph, window).Center.X);
                Near(slot.Center.Y, Bounds(glyph, window).Center.Y);
                AssertCentered(glyph, slot, 1);
            }
        }
        finally { window.Close(); }

        void AssertCentered(Control icon, Rect slot, double tolerance)
        {
            IconInkProbe.Ink ink = CaptureInk(window, icon, slot.Inflate(0.25));
            Assert.True(slot.Inflate(0.25).Contains(ink.Bounds), $"Icon ink {ink.Bounds} exceeds {slot}.");
            Assert.InRange(Math.Abs(ink.OpticalCenter.X - slot.Center.X), 0, tolerance);
            Assert.InRange(Math.Abs(ink.OpticalCenter.Y - slot.Center.Y), 0, tolerance);
        }
    });

    [Theory, InlineData(1), InlineData(1.25), InlineData(1.5), InlineData(2)]
    public void EqualGalleryActionsLineUpAndCenterTheLabelInTheAvailableField(double scaling) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button show = PanelButton("gallery.show-in-thread", "Show in thread");
        Button edit = PanelButton("media.tags.edit", "Edit tags…");
        PanelActionStack row = new("GalleryPostActions") { FillRow = true, FixedColumns = 2, Width = 366, Children = { show, edit } };
        Window window = MakeWindow(row);
        try
        {
            Show(window, scaling);
            Assert.Equal(show.Bounds.Width, edit.Bounds.Width, 0.5);
            IconLabel first = Content(show), second = Content(edit);
            Assert.True(first.SlotThenCenter);
            Assert.True(second.SlotThenCenter);
            Near(Bounds(first.Children[0], show).Center.X, Bounds(second.Children[0], edit).Center.X);
            foreach (IconLabel content in new[] { first, second })
            {
                Rect slot = Bounds(content.Children[0], content);
                Rect label = Bounds(content.Label, content);
                Near(0, slot.Left);
                Near(WorkspaceMetrics.IconCompact, slot.Width);
                Near(WorkspaceMetrics.IconTextGapCompact, label.Left - slot.Right);
                Near((slot.Right + content.LabelGap + content.Bounds.Width) / 2, label.Center.X);
                Near(slot.Center.Y, label.Center.Y);
                Assert.Equal(TextAlignment.Center, content.Label.TextAlignment);
                Assert.DoesNotContain(content.Label.TextLayout.TextLines, line => line.HasCollapsed);
            }

            row.Width = 136;
            ContextGestures.Settle(window);
            Assert.Contains(Content(show).Label.TextLayout.TextLines, line => line.HasCollapsed);
            Assert.Equal("Show in thread", ToolTip.GetTip(show));
        }
        finally { window.Close(); }
    });

    [Theory, InlineData(12, 14), InlineData(13, 16), InlineData(15, 18)]
    public void CapturedInkPlacesTheCapitalAndIconOnTheSameMidline(double fontSize, double slotSize) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        FontManager.Current.AddFontCollection(new Avalonia.Fonts.Inter.InterFontCollection());
        var plain = new Button { Content = "Plain" };
        CommandBindings.ShowIconBeforeText(plain, "columns");
        var wrapped = new Button { Content = "Wrapped" };
        CommandBindings.ShowIconBeforeText(wrapped, "columns", wrapLabel: true);
        var tool = new Button();
        CommandBindings.ApplyLabeled(tool, "gallery.layout-menu", "Layout");
        ActionToolBar toolbar = new() { Items = { tool } };
        var favorite = new GalleryToolbarActionContent(FavoriteStar.Create(false), "Favorite");
        var layout = new GalleryToolbarActionContent(CommandBindings.NamedIcon("columns"), "Layout",
            trailingIcon: WorkspaceIcons.CreateChevron());
        GalleryToolbarPanel gallery = new() { Children =
        {
            new Border { Width = 30 }, new Border { Width = 60 },
            new StackPanel { Orientation = Orientation.Horizontal, Children = { new Button { Content = favorite }, new Button { Content = layout } } }
        } };
        var detail = new GalleryToolbarActionContent(CommandBindings.NamedIcon("columns"), "Details");
        ActionLabelRow details = new() { Children = { new Button { Content = detail } } };
        GalleryDecisionRow decisions = new("IconAlignment", compact: true);
        decisions.Show(new GalleryDecisionView(1, GalleryDecisionCoverage.None, null, false, true));
        var header = new TextBlock { Text = "Tab" };
        TabItem tab = new() { Header = header, Icon = CommandBindings.NamedIcon("columns"), Content = "Page", FontSize = fontSize };
        TabControl tabs = new() { Items = { tab }, SelectedIndex = 0 };
        Window window = MakeWindow(new StackPanel { Children = { plain, wrapped, toolbar, gallery, details, decisions, tabs } });
        try
        {
            Show(window, scaling: 2);
            Assert.True(favorite.ShowLabel);
            Assert.True(layout.ShowLabel);
            Assert.True(detail.ShowLabel);
            var tabHeader = Assert.Single(tab.GetVisualDescendants().OfType<IconLabel>());
            foreach ((IconLabel content, TextBlock label) in new (IconLabel, TextBlock)[]
            {
                (Content(plain), Content(plain).Label),
                (Content(wrapped), Content(wrapped).Label),
                (Content(tool), Content(tool).Label),
                (favorite, favorite.Label), (layout, layout.Label), (detail, detail.Label),
                (Content(decisions.FavoriteButton), Content(decisions.FavoriteButton).Label),
                (tabHeader, header)
            })
            {
                label.FontSize = fontSize;
                label.FontFamily = new FontFamily("avares://Avalonia.Fonts.Inter/Assets#Inter");
                label.Text = "H";
                label.Foreground = Brushes.White;
                ContextGestures.Settle(window);

                Rect slot = Bounds(content.Children[0], window);
                Rect text = Bounds(label, window);
                Near(slotSize, slot.Width);
                Near(slotSize, slot.Height);
                Near(content.LabelGap, Bounds(content.Children[1], window).Left - slot.Right);
                IconInkProbe.Ink iconInk = CaptureInk(window, content.Icon, slot.Inflate(0.25));
                IconInkProbe.Ink capitalInk = CaptureInk(window, label, text);
                Near(capitalInk.Bounds.Center.Y, iconInk.OpticalCenter.Y);
                Assert.InRange(iconInk.Bounds.Height / capitalInk.Bounds.Height, 1.25, 1.6);
                Assert.True(slot.Inflate(0.25).Contains(iconInk.Bounds), $"Icon ink {iconInk.Bounds} exceeds {slot}.");
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void CommandContentEllipsizesAndSuppliesTheWholeTextWhenTheOwnerHasNoTooltip() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string label = "Open settings with an especially long label";
        Button button = new() { Width = 106, Content = label };
        CommandBindings.ShowIconBeforeText(button, "settings");
        Window window = MakeWindow(button);
        try
        {
            Show(window, scaling: 1.5);
            IconLabel content = Content(button);
            Assert.Equal(1, content.Label.MaxLines);
            Assert.Equal(TextTrimming.CharacterEllipsis, content.Label.TextTrimming);
            Assert.True(Assert.Single(content.Label.TextLayout.TextLines).HasCollapsed);
            Assert.Equal(label, ToolTip.GetTip(button));
            const string explicitTip = "Open settings · Ctrl+,";
            ToolTip.SetTip(button, explicitTip);
            Assert.Equal(explicitTip, ToolTip.GetTip(button));
            button.ClearValue(ToolTip.TipProperty);
            button.Width = 420;
            ContextGestures.Settle(window);
            Assert.False(Assert.Single(content.Label.TextLayout.TextLines).HasCollapsed);
            Assert.Null(ToolTip.GetTip(button));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("Desktop/Commands/CommandBindings.cs", "private static void ApplyButtonContent", "private static string CompactLabel")]
    [InlineData("Desktop/Commands/CommandBindings.cs", "internal static void ShowIconBeforeText", "internal static void EnsureIconBeforeText")]
    [InlineData("Desktop/Controls/PanelActionStack.cs", "internal static void Present", "protected override Size MeasureOverride")]
    [InlineData("Desktop/GalleryViewer.LayoutMenu.cs", "_layoutButtonLabel = new GalleryToolbarActionContent", "_layoutPanel = new LayoutMenuPanel")]
    [InlineData("Desktop/Views/Media/MediaPage.Layout.cs", "private void InitializeLayoutButton()", "_layoutPanel = new LayoutMenuPanel")]
    public void MigratedIconAndLabelBuildersUseTheSharedSpacing(string path, string start, string end)
    {
        string source = File.ReadAllText(Root(path));
        int first = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0);
        int last = source.IndexOf(end, first, StringComparison.Ordinal);
        Assert.True(last > first);
        string builder = source[first..last];
        Assert.Contains("IconLabel", builder.Contains("GalleryToolbarActionContent", StringComparison.Ordinal)
            ? File.ReadAllText(Root("Desktop/Controls/GalleryToolbarPanel.cs")) : builder);
        Assert.False(Regex.IsMatch(builder, @"\b(?:ColumnSpacing|Spacing|LabelGap)\s*=\s*\d"), path);
    }

    private static Button PanelButton(string command, string label)
    {
        Button button = new() { Content = label };
        PanelActionStack.Present(button, CommandCatalog.Get(command).Icon, compactLabel: true, compactSpacing: true, fill: true);
        return button;
    }

    private static IconLabel Content(Button button) => button.Content as IconLabel ??
        Assert.Single(button.GetVisualDescendants().OfType<IconLabel>());

    private static Window MakeWindow(Control content) => new()
    {
        Width = 860, Height = 480, Content = content, Background = Brushes.Black, RequestedThemeVariant = ThemeVariant.Dark
    };

    private static void Show(Window window, double scaling)
    {
        window.Show();
        window.SetRenderScaling(scaling);
        ContextGestures.Settle(window);
    }

    private static Rect Bounds(Control control, Visual root)
    {
        Matrix placement = Assert.IsType<Matrix>(control.TransformToVisual(root));
        return new Rect(control.Bounds.Size).TransformToAABB(placement);
    }

    private static void Near(double expected, double actual) => Assert.Equal(expected, actual, 0.5);

    private static IconInkProbe.Ink CaptureInk(Window window, Control subject, Rect region)
    {
        WriteableBitmap background;
        using (subject.SetValue(Visual.OpacityProperty, 0, BindingPriority.Animation))
            background = Frame(window);
        using (background)
        using (WriteableBitmap painted = Frame(window))
            return IconInkProbe.Measure(painted, region, window.RenderScaling, background);
    }

    private static WriteableBitmap Frame(Window window)
    {
        ContextGestures.Settle(window);
        return window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless window did not render.");
    }

    private static string Root(string path, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));
}
