using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
using MeowChan.Desktop.Localization;
using MeowChan.DesktopTests.Support;
using MeowChan.Persistence;
using MeowChan.Tags;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class IconTextAlignmentTests
{
    // File | number of explicit Left assignments | role
    private const string LeftAlignedButtonExceptions = """
        Desktop/Controls/MediaInfoSections.cs|1|Disclosure heading for the media details section
        Desktop/Controls/SearchScopeChip.cs|2|Field prefix set at construction and restored after standalone mode
        Desktop/GalleryViewer.InfoLine.cs|1|Rating value displayed as a link in the status row
        Desktop/MediaLibraryTileView.cs|2|Text links inside media tiles
        Desktop/Shell/ReadingHistoryFlyout.cs|1|Flyout menu row
        Desktop/Views/Archive/MediaHashSearchDialog.cs|1|Search result row
        Desktop/Views/Booru/BooruGalleryHitsDock.cs|1|Disclosure header
        Desktop/Views/Diagnostics/DiagnosticsPage.axaml|1|Disclosure header
        Desktop/Views/Settings/SettingsEditor.Sections.cs|1|Settings category navigation
        """;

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

    [Theory]
    [InlineData(1, false), InlineData(1.25, false), InlineData(1.5, false)]
    [InlineData(1, true), InlineData(1.25, true), InlineData(1.5, true)]
    public void StretchedFilterToggleCentersItsContent(double scaling, bool light) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        FilterToggleButton filter = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        Button menu = new() { Classes = { "bar-flat", "icon-square" }, Width = WorkspaceMetrics.InputHeight };
        Grid row = new()
        {
            Width = 300 + menu.Width + WorkspaceMetrics.Space8,
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { filter, menu }
        };
        Grid.SetColumn(menu, 1);
        Window window = MakeWindow(row);
        window.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        string originalLanguage = Texts.Language;
        Texts.Initialize();
        try
        {
            Show(window, scaling);
            NearPixel(300, filter.Bounds.Width, window);
            IconLabel content = Content(filter);
            Assert.False(content.SlotThenCenter);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                string text = Texts.T("archive.filters");
                filter.LabelVisible = true;
                filter.Show(text, 0, text);
                ContextGestures.Settle(window);
                AssertLabelFits(content.Label, window);
                AssertGroupCentered(filter, content, content.Label, window);

                filter.Show(text, 3, Texts.T("archive.filters.countName", 3));
                ContextGestures.Settle(window);
                AssertLabelFits(content.Label, window);
                AssertGroupCentered(filter, content, filter.Badge, window);
                NearPixel(content.LabelGap, Bounds(filter.Badge, filter).Left - Bounds(content.Label, filter).Right, window);

                filter.LabelVisible = false;
                ContextGestures.Settle(window);
                AssertGroupCentered(filter, content, filter.Badge, window);
                NearPixel(content.LabelGap, Bounds(filter.Badge, filter).Left - Bounds(content.IconSlot, filter).Right, window);
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(originalLanguage);
        }
    });

    [Theory]
    [InlineData(1, false), InlineData(1.25, false), InlineData(1.5, false)]
    [InlineData(1, true), InlineData(1.25, true), InlineData(1.5, true)]
    public void QuickTagFooterActionsFollowTheSlotThenCenterRule(double scaling, bool light) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        TagId changedTag = store.Define("fixture").Tag;
        using QuickTagSession session = new(QuickTagTarget.For(QuickTagSurfaceTests.Single(store, QuickTagSurfaceTests.Entry("a", 'a'))));
        using QuickTagSurface stacked = new(session) { Width = 240, FocusOnAttach = false };
        using QuickTagSurface sidebar = new(session) { Width = 280, FocusOnAttach = false };
        using QuickTagSurface wrapping = new(session) { Width = 300, FocusOnAttach = false };
        sidebar.UseSidebarHeader();
        sidebar.SetSidebarDock(new GalleryThreadDock());
        Button show = PanelButton("gallery.show-in-thread", "Show");
        PanelActionStack galleryActions = new("GalleryPostActions")
        {
            FillRow = true, StackBelowWidth = WorkspaceMetrics.MediaFactStackWidth, Children = { show }
        };
        sidebar.SetSidebarInfo(new TextBlock { Text = "Media info" }, galleryActions);
        wrapping.UseWrappingActions();

        Window window = MakeWindow(new StackPanel { Orientation = Orientation.Horizontal, Children = { stacked, sidebar, wrapping } });
        window.Height = 720;
        window.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        string originalLanguage = Texts.Language;
        Texts.Initialize();
        try
        {
            Show(window, scaling);
            Assert.False(wrapping.UndoButton.IsEffectivelyVisible);
            await session.ToggleAsync(changedTag);
            ContextGestures.Settle(window);
            Assert.Contains(changedTag, session.Carried());
            Assert.True(wrapping.UndoButton.IsEffectivelyVisible);
            Assert.Contains(wrapping.UndoButton, wrapping.StatusRow.Children);
            Assert.True(stacked.FooterStacked);
            Assert.Equal(2, Assert.IsType<PanelActionStack>(Assert.Single(sidebar.Footer.Children)).FixedColumns);
            Rect undoCell = Bounds(sidebar.UndoButton, sidebar.Footer);
            Rect stampCell = Bounds(sidebar.StampButton, sidebar.Footer);
            NearPixel(undoCell.Top, stampCell.Top, window);
            Assert.True(undoCell.Right < stampCell.Left);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                ContextGestures.Settle(window);
                AssertEqualActions(sidebar.UndoButton, sidebar.StampButton);
                AssertEqualActions(show, sidebar.AdvancedButton);
                Assert.Equal(Texts.T("gallery.post.tags.edit"), Content(sidebar.AdvancedButton).Text);
                AssertWrappingLabel(wrapping.UndoButton, "tags.quick.undo");
                Assert.False(wrapping.StampButton.IsVisible); // r92: an empty stamp takes no room outside the gallery panel
                AssertWrappingLabel(wrapping.AdvancedButton, "tags.quick.advanced");
            }

            Texts.SetLanguage("en");
            ContextGestures.Settle(window);
            // r92: Undo left the footer (status row, shown only with a step); the footer's own button keeps the slot-then-center rule.
            Button advanced = wrapping.AdvancedButton;
            IconLabel content = Content(advanced);
            Assert.False(content.SlotThenCenter);
            double width = advanced.Width;
            advanced.Width = advanced.Bounds.Width + WorkspaceMetrics.Space24;
            ContextGestures.Settle(window);
            AssertGroupCentered(advanced, content, content.Label, window);
            advanced.Width = width;

            await wrapping.UndoAsync();
            ContextGestures.Settle(window);
            Assert.DoesNotContain(changedTag, session.Carried());
            Assert.False(wrapping.UndoButton.IsEffectivelyVisible);
            Assert.True(sidebar.UndoButton.IsEffectivelyVisible);
            Assert.False(sidebar.UndoButton.IsEnabled);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(originalLanguage);
        }

        void AssertWrappingLabel(Button button, string key)
        {
            IconLabel content = Content(button);
            Assert.Equal(Texts.T(key), content.Text);
            AssertLabelFits(content.Label, window);
        }

        void AssertEqualActions(params Button[] buttons)
        {
            foreach (Button button in buttons)
            {
                IconLabel content = Content(button);
                Assert.True(content.SlotThenCenter);
                Rect inner = ButtonInterior(button);
                Rect slot = Bounds(content.IconSlot, button);
                Rect label = Bounds(content.Label, button);
                NearPixel(buttons[0].Bounds.Width, button.Bounds.Width, window);
                NearPixel(Bounds(Content(buttons[0]).IconSlot, buttons[0]).Left, slot.Left, window);
                NearPixel(inner.Left, slot.Left, window);
                NearPixel(content.LabelGap, label.Left - slot.Right, window);
                NearPixel((slot.Right + content.LabelGap + inner.Right) / 2, label.Center.X, window);
                Assert.Equal(TextAlignment.Center, content.Label.TextAlignment);
                AssertLabelFits(content.Label, window);
            }
        }
    });

    [Fact]
    public void ExportActionLabelsCenterWhenWrapped() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Button button = new() { Width = 160 };
        Window window = MakeWindow(button);
        string originalLanguage = Texts.Language;
        Texts.Initialize();
        try
        {
            Show(window, scaling: 1.5);
            Texts.SetLanguage("fr");
            ArchivePage.ApplyExportActionLabel(button, Texts.T("export.legacyFind"));
            ContextGestures.Settle(window);
            TextBlock label = Assert.IsType<TextBlock>(button.Content);
            Assert.True(label.TextLayout.TextLines.Count > 1);
            Assert.Equal(TextAlignment.Center, label.TextAlignment);
            Assert.Equal(TextTrimming.None, label.TextTrimming);
            string[] keys = ["export.legacyFind", "export.legacyAssociate", "export.previous", "export.associate"];
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                foreach (string key in keys)
                {
                    string text = Texts.T(key);
                    ArchivePage.ApplyExportActionLabel(button, text);
                    ContextGestures.Settle(window);
                    Assert.Same(label, button.Content);
                    Assert.Equal(text, label.Text);
                    AssertLabelFits(label, window);
                }
            }
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(originalLanguage);
        }
    });

    [Fact]
    public void ActionButtonsDoNotLeftAlignContent()
    {
        var allowed = LeftAlignedButtonExceptions.Split('\n')
            .Select(line => line.Trim().Split('|'))
            .ToDictionary(fields => fields[0], fields => int.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture));
        List<string> errors = [];
        foreach (string file in Directory.EnumerateFiles(Root("Desktop"), "*.*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(Root(""), file).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.Split('/').Any(part => part is "bin" or "obj")) continue;
            string extension = Path.GetExtension(file);
            if (extension is not (".cs" or ".axaml")) continue;
            string source = File.ReadAllText(file);
            if (!source.Contains("HorizontalContentAlignment", StringComparison.Ordinal)) continue;
            int count = extension == ".cs" ? CountLeftAssignments(source) : CountLeftMarkup(source);
            if (count != allowed.GetValueOrDefault(relative))
                errors.Add($"{relative}: {count} Left assignments, {allowed.GetValueOrDefault(relative)} documented");
        }
        Assert.True(errors.Count == 0, "Left alignment on a button needs a row, field, navigation, disclosure or card role.\n"
            + string.Join("\n", errors));
    }

    private static int CountLeftAssignments(string source) => CSharpSyntaxTree.ParseText(source).GetRoot()
        .DescendantNodes().OfType<AssignmentExpressionSyntax>().Count(assignment =>
            assignment.Left.GetLastToken().ValueText == "HorizontalContentAlignment"
            && assignment.Right.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => name.Identifier.ValueText == "Left"));

    private static int CountLeftMarkup(string source) => XDocument.Parse(source).Descendants().Count(element =>
        !element.AncestorsAndSelf().Any(owner => owner.Name.LocalName is "CheckBox" or "ComboBox"
            || (string?)owner.Attribute("TargetType") is "CheckBox" or "ComboBox")
        && (element.Attributes().Any(attribute => attribute.Name.LocalName.Split('.').Last() == "HorizontalContentAlignment"
            && attribute.Value.Trim() == "Left")
            || element.Name.LocalName == "Setter"
            && ((string?)element.Attribute("Property"))?.Split('.').Last() == "HorizontalContentAlignment"
            && ((string?)element.Attribute("Value"))?.Trim() == "Left"));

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
            // Match MainWindow's text rasterization when measuring the painted capital.
            TextOptions.SetTextRenderingMode(window, TextRenderingMode.Antialias);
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
                // Give partially covered edge pixels the same weight on both sides.
                Assert.True(Math.Abs(capitalInk.OpticalCenter.Y - iconInk.OpticalCenter.Y) <= 0.5,
                    $"{label.FontWeight} {label.FontSize} DIP, {content.Icon.GetType().Name} in {slot}: " +
                    $"capital {capitalInk.Bounds} centered at {capitalInk.OpticalCenter}, " +
                    $"icon {iconInk.Bounds} centered at {iconInk.OpticalCenter}.");
                double heightRatio = iconInk.Bounds.Height / capitalInk.Bounds.Height;
                // A half-pixel difference in ink height can put the 12 DIP Inter DemiBold sample below 1.25.
                double minimumRatio = fontSize == 12 && label.FontWeight == FontWeight.DemiBold ? 1.20 : 1.25;
                Assert.True(heightRatio >= minimumRatio && heightRatio <= 1.6,
                    $"{label.FontFamily} {label.FontWeight} {label.FontSize} DIP at {window.RenderScaling:P0}, " +
                    $"{content.Icon.GetType().Name} in {slot}: ink ratio {heightRatio:F4}, capital {capitalInk.Bounds}, icon {iconInk.Bounds}, " +
                    $"optical center {iconInk.OpticalCenter}.");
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
    [InlineData("Desktop/Controls/QuickTagSurface.cs", "private static void BuildFooterButton", "private static void SizeFooterButton")]
    [InlineData("Desktop/GalleryViewer.LayoutMenu.cs", "_layoutButtonLabel = new GalleryToolbarActionContent", "_galleryView = new")]
    [InlineData("Desktop/Views/Media/MediaPage.Layout.cs", "private void InitializeLayoutButton()", "private void OnMediaViewKeyDown")]
    [InlineData("Desktop/Controls/ViewFlyout.cs", "internal static void SetTrigger", "internal static void LocalizeTrigger")]
    public void MigratedIconAndLabelBuildersUseTheSharedSpacing(string path, string start, string end)
    {
        string source = File.ReadAllText(Root(path));
        int first = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0);
        int last = source.IndexOf(end, first, StringComparison.Ordinal);
        Assert.True(last > first);
        string builder = source[first..last];
        string iconBuilder = builder.Contains("GalleryToolbarActionContent", StringComparison.Ordinal)
            ? File.ReadAllText(Root("Desktop/Controls/GalleryToolbarPanel.cs"))
            : builder.Contains("ViewFlyout.SetTrigger", StringComparison.Ordinal)
                ? File.ReadAllText(Root("Desktop/Controls/ViewFlyout.cs")) : builder;
        Assert.Contains("IconLabel", iconBuilder);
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

    private static void NearPixel(double expected, double actual, Window window) =>
        Assert.InRange(Math.Abs(expected - actual) * window.RenderScaling, 0, 1.001);

    private static Rect ButtonInterior(Button button) => new Rect(button.Bounds.Size).Deflate(button.Padding + button.BorderThickness);

    private static void AssertGroupCentered(Button button, IconLabel content, Control last, Window window)
    {
        Rect inner = ButtonInterior(button);
        double left = Bounds(content.IconSlot, button).Left;
        double right = Bounds(last, button).Right;
        NearPixel(inner.Center.X, (left + right) / 2, window);
        NearPixel(left - inner.Left, inner.Right - right, window);
        Assert.True((left - inner.Left) * window.RenderScaling > 1, "The group must leave space beyond the leading padding.");
    }

    private static void AssertLabelFits(TextBlock label, Window window)
    {
        Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
        double pixel = 1 / window.RenderScaling;
        Assert.True(label.TextLayout.Width <= label.Bounds.Width + pixel
            && label.TextLayout.Height <= label.Bounds.Height + pixel, $"{Texts.Language}: \"{label.Text}\" exceeds {label.Bounds.Size}.");
    }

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
