using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed partial class MenuIconLayoutTests
{
    [Fact]
    public void TheMenuMaskUsesTheRowForegroundForNormalDangerAndDisabledActions() => OnUi(() =>
    {
        Button anchor = new() { Content = "Menu" };
        WithWindow(anchor, window =>
        {
            ContextMenu menu = new ContextMenuBuilder()
                .Item("normal", "Open collection", () => { }, icon: "folder")
                .Item("danger", "Delete collection", () => { }, icon: "x-circle", dangerous: true)
                .Item("disabled", "Delete locked collection", () => { }, available: false, icon: "x-circle", dangerous: true)
                .Build()!;
            menu.Open(anchor);
            try
            {
                ContextGestures.Settle(window);
                Verify("normal", "folder", "MenuItemForeground");
                Verify("danger", "x-circle", "Workspace.Error");
                Verify("disabled", "x-circle", "MenuItemDisabledForeground");
            }
            finally { menu.Close(); }

            void Verify(string id, string key, string resource)
            {
                MenuItem item = Item(menu, id);
                Border mask = Assert.IsType<Border>(IconSlot(item).Content);
                AssertMask(item, mask, key);
                Assert.Equal(ResourceBrush(item, resource), BrushColor(mask.Background));
            }
        });
    });

    [Theory]
    [InlineData("de", "Bedienelemente beim Öffnen der Galerie über das aktuell ausgewählte Medium legen")]
    [InlineData("ja", "ギャラリーで現在選択しているメディアの上に操作ボタンを表示する")]
    [InlineData("zh-Hans", "在图库中打开当前选中的媒体时将操作按钮显示在媒体上方")]
    public void ContextMenuTogglesAndSubmenuShareTheIconAndStateColumn(string language, string phrase) => OnUi(() =>
    {
        Texts.SetLanguage(language);
        string label = phrase + " · " + phrase;
        bool enabled = false, second = false;
        ContextMenuBuilder Compose()
        {
            var choices = new ContextMenuBuilder()
                .Radio("mode", "first", Texts.T("gallery.layout.filmstripTop"), !second, () => second = false)
                .Radio("mode", "second", Texts.T("gallery.layout.filmstripBottom"), second, () => second = true, icon: "columns");
            var builder = new ContextMenuBuilder()
                .Check("overlay", label, enabled, () => enabled = !enabled, icon: "sliders")
                .Check("unavailable", Texts.T("gallery.layout.tools"), true, () => throw new InvalidOperationException(),
                    available: false, reason: Texts.T("gallery.layout.whyTag"), icon: "tool")
                .Item("plain", Texts.T("gallery.layout.info"), () => { })
                .Submenu("mode", Texts.T("gallery.layout.filmstrip"), choices.ToModel(), icon: "columns");
            Assert.Equal("sliders", builder.ToModel().Entries.First().Icon);
            Assert.Equal("columns", choices.ToModel().Entries.Last().Icon);
            return builder;
        }

        var anchor = new Button { Content = "Menu", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        anchor.PropertyChanged += (_, change) =>
        {
            if (change.Property == Control.ContextMenuProperty && anchor.ContextMenu is { } menu)
                Item(menu, "overlay").InputGesture = new KeyGesture(Key.Enter, KeyModifiers.Control | KeyModifiers.Shift);
        };
        using var host = new ContextMenuHost(anchor, Compose);
        WithWindow(anchor, _ =>
        {
            Assert.True(anchor.Focus(NavigationMethod.Tab));
            SendMenuKey(anchor, Key.F10, KeyModifiers.Shift);
            ContextMenu menu = Assert.IsType<ContextMenu>(host.OpenMenu);
            MenuItem check = Item(menu, "overlay");
            MenuItem unavailable = Item(menu, "unavailable");
            MenuItem submenu = Item(menu, "mode");
            AssertMenuChip(check, MenuItemToggleType.CheckBox, "sliders", isChecked: false);
            AssertAt(48, LabelOf(Item(menu, "plain")), Item(menu, "plain"));
            AssertAt(48, LabelOf(submenu), submenu);
            AssertChip(submenu, false, hasIcon: true);
            AssertMenuChip(unavailable, MenuItemToggleType.CheckBox, "tool", isChecked: true);
            Assert.False(unavailable.IsEffectivelyEnabled);
            Assert.Contains(Texts.T("gallery.layout.whyTag"), Assert.IsType<string>(ToolTip.GetTip(unavailable)));
            AssertLongLabel(check, LabelOf(check), Part<TextBlock>(check, "PART_InputGestureText"), label);

            Assert.True(submenu.Focus(NavigationMethod.Directional));
            Assert.False(submenu.IsSubMenuOpen);
            SendMenuKey(submenu, Key.Right);
            Assert.True(submenu.IsSubMenuOpen);
            MenuItem first = Item(submenu, "first"), radio = Item(submenu, "second");
            Assert.Null(MenuIcons.KeyOf(first)); // Filmstrip positions are values in a choice group.
            AssertMenuChip(first, MenuItemToggleType.Radio, null, isChecked: true);
            Assert.Single(submenu.Items.OfType<MenuItem>(), row => row.IsChecked);
            AssertMenuChip(radio, MenuItemToggleType.Radio, "columns", isChecked: false);
            Assert.True(radio.Focus(NavigationMethod.Directional));
            SendMenuKey(radio, Key.Enter);
            Assert.True(second);
            Assert.False(menu.IsOpen);
            Assert.True(anchor.IsFocused);

            SendMenuKey(anchor, Key.F10, KeyModifiers.Shift);
            menu = Assert.IsType<ContextMenu>(host.OpenMenu);
            check = Item(menu, "overlay");
            submenu = Item(menu, "mode");
            Assert.True(submenu.Focus(NavigationMethod.Directional));
            SendMenuKey(submenu, Key.Right);
            AssertMenuChip(Item(submenu, "second"), MenuItemToggleType.Radio, "columns", isChecked: true);
            SendMenuKey(Item(submenu, "first"), Key.Left);
            Assert.False(submenu.IsSubMenuOpen);
            Assert.True(check.Focus(NavigationMethod.Directional));
            SendMenuKey(check, Key.Enter);
            Assert.True(enabled);
            Assert.True(anchor.IsFocused);

            SendMenuKey(anchor, Key.F10, KeyModifiers.Shift);
            menu = Assert.IsType<ContextMenu>(host.OpenMenu);
            AssertMenuChip(Item(menu, "overlay"), MenuItemToggleType.CheckBox, "sliders", isChecked: true);
            host.Close();
        });

    });

    [Fact]
    public void IconAndCheckShareTheLeadingColumnInMenuToggles() => OnUi(() =>
    {
        Button anchor = new() { Content = "Menu", HorizontalAlignment = HorizontalAlignment.Center };
        using ContextMenuHost host = new(anchor, () => new ContextMenuBuilder()
            .GroupHeading("view.heading", "View")
            .Radio("view", "list", "List", true, () => { }, icon: "list", showChoiceIcon: true)
            .Radio("view", "grid", "Grid", false, () => { }, icon: "grid", showChoiceIcon: true)
            .Check("details", "Show details", false, () => { }, icon: "info", showChoiceIcon: true)
            .Item("command", "Command", () => { }, icon: "list"));
        WithWindow(anchor, _ =>
        {
            Assert.True(anchor.Focus(NavigationMethod.Tab));
            SendMenuKey(anchor, Key.F10, KeyModifiers.Shift);
            ContextMenu menu = Assert.IsType<ContextMenu>(host.OpenMenu);
            Assert.False(Item(menu, "view.heading").IsEnabled);
            Assert.Single(menu.Items.OfType<MenuItem>(), row => row.IsChecked);
            MenuItem command = Item(menu, "command");
            Control commandIcon = Part<Viewbox>(IconSlot(command), "PART_ChoiceIcon");
            MenuItem details = Item(menu, "details");

            AssertSlot(Item(menu, "list"));
            AssertSlot(Item(menu, "grid"));
            AssertSlot(details);
            details.IsChecked = true;
            Settle(details);
            AssertSlot(details);

            void AssertSlot(MenuItem row)
            {
                MenuStateChip chip = IconSlot(row);
                Assert.InRange(chip.Bounds.Width, MenuLayout.ChipColumn - 0.75, MenuLayout.ChipColumn + 0.75);
                var iconPart = Part<Viewbox>(chip, "PART_ChoiceIcon");
                var checkPart = Part<Border>(chip, "PART_CheckBar");
                Assert.Equal(!row.IsChecked, iconPart.IsEffectivelyVisible);
                Assert.Equal(row.IsChecked, checkPart.IsEffectivelyVisible);
                AssertAt(RelativeBounds(commandIcon, command).Left, row.IsChecked ? checkPart : iconPart, row);
                AssertAt(RelativeBounds(LabelOf(command), command).Left, LabelOf(row), row);
                var peer = Assert.IsAssignableFrom<AutomationPeer>(ControlAutomationPeer.CreatePeerForElement(row));
                Assert.Equal(row.IsChecked ? ToggleState.On : ToggleState.Off, peer.GetProvider<IToggleProvider>()!.ToggleState);
            }
            host.Close();
        });
    });

    [Fact]
    public void GalleryMenusKeepTheirMarksIconsAndFocusAcrossAllBundledLanguages() => OnUi(() =>
        BooruComponentDispatcher.Wait(ExerciseGalleryAsync()));

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("ru")]
    public void TagLayoutShortcutsFitInsideBothPopupViewports(string language) => OnUi(() =>
    {
        ShortcutBindingsSection was = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(new ShortcutBindingsSection());
            Texts.SetLanguage(language);
            BooruComponentDispatcher.Wait(CheckAsync());
        }
        finally { ShortcutService.Publish(was); }

        async Task CheckAsync()
        {
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            IGalleryTagPanelOwner owner = GalleryRatingKeyTests.LayoutOwner(new PrivateTagStore(temp.Path, lease));
            await using GalleryViewer viewer = new()
            {
                DecodeImageAsync = (_, _, _) => Task.FromResult<(Bitmap, GalleryImageInfo)>(
                    (new RenderTargetBitmap(new PixelSize(64, 96)), new(64, 96, "PNG", false)))
            };
            viewer.ApplyWorkView(WorkView.Advanced);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false));
            WithWindow(viewer, _ =>
            {
                BooruComponentDispatcher.Wait(viewer.ShowAsync(owner.Entries[0], owner.Entries, 1, CancellationToken.None));
                viewer.StartFreeTagMode(owner);
                viewer.CloseTagPanel();
                Settle(viewer);

                Assert.True(viewer.SetLayoutMenuOpen(true));
                LayoutMenuPanel panel = viewer.LayoutMenuRows;
                Settle(panel);
                string[] shortcutRows = [GalleryLayoutMenu.FilmstripId, GalleryLayoutMenu.ToolsId, GalleryLayoutMenu.InfoId, GalleryLayoutMenu.HintsId];
                foreach (string id in shortcutRows)
                {
                    Button row = Assert.IsAssignableFrom<Button>(panel.ButtonOf(id));
                    AssertGestureFits(row, ById<TextBlock>(row, id + ".label"), ById<TextBlock>(row, id + ".shortcut"), id);
                }
                Button tools = panel.ButtonOf(GalleryLayoutMenu.ToolsId)!;
                TextBlock subtitle = Assert.Single(tools.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Text == Texts.T("gallery.layout.whyTag"));
                Assert.Equal(TextWrapping.Wrap, subtitle.TextWrapping);
                Assert.True(subtitle.TextLayout.TextLines.Count > 1);
                Assert.True(viewer.SetLayoutMenuOpen(false));

                Assert.True(viewer.ShowLayoutContextMenu());
                ContextMenu menu = viewer.LayoutContextMenu!;
                Settle(menu);
                foreach (string id in shortcutRows)
                {
                    MenuItem row = Item(menu, id);
                    AssertGestureFits(row, LabelOf(row), Part<TextBlock>(row, "PART_InputGestureText"), id);
                }
                menu.Close();
            });
        }

        static void AssertGestureFits(Control row, TextBlock label, TextBlock shortcut, string id)
        {
            Assert.Equal(CommandCatalog.ShortcutDisplay(GalleryLayoutMenu.CommandOf(id)), shortcut.Text);
            AssertShortcut(row, label, shortcut);
            Assert.True(shortcut.Margin.Right >= WorkspaceMetrics.Space8);
            Assert.InRange(RelativeBounds(shortcut, row).Right + shortcut.Margin.Right, 0, row.Bounds.Width + 1);
            var clips = shortcut.GetVisualAncestors().OfType<ScrollContentPresenter>().ToArray();
            Assert.NotEmpty(clips);
            Assert.All(clips, clip =>
                Assert.InRange(RelativeBounds(shortcut, clip).Right + shortcut.Margin.Right, 0, clip.Bounds.Width + 1));
        }
    });

    [Fact]
    public void LayoutFlyoutTrimsLongLabelsAndKeepsTheShortcutWholeAt150Percent() => OnUi(() =>
    {
        const string id = "gallery.filmstrip-toggle";
        string german = string.Concat(Enumerable.Repeat("Filmstreifen für das aktuell angezeigte Medium einblenden ", 3));
        string cjk = string.Concat(Enumerable.Repeat("現在選択しているメディアのフィルムストリップを表示する", 3));
        string label = german;
        string key = "tool";
        var panel = new LayoutMenuPanel("Layout", () => new("Layout",
        [
            new(LayoutMenuRowKind.Toggle, id, label) { CommandId = id, IconKey = key },
            new(LayoutMenuRowKind.Toggle, "dynamic-column", "Original title") // Profile-defined column name, no stable action mask.
        ]), _ => { });
        var flyout = new Flyout { Content = panel, FlyoutPresenterClasses = { "gallery-overflow" } };
        var anchor = new Button { Content = "Layout", Flyout = flyout };
        ShortcutService.Publish(new ShortcutBindingsSection().Set(id, [ShortcutGesture.Parse("Primary+Shift+F7")]));
        WithWindow(anchor, window =>
        {
            window.SetRenderScaling(1.5);
            Assert.True(anchor.Focus(NavigationMethod.Tab));
            flyout.Opening += (_, _) => panel.Refresh();
            Press(anchor, Key.Enter);
            Assert.True(flyout.IsOpen);
            TopLevel.GetTopLevel(panel)!.SetRenderScaling(1.5);
            Assert.Equal(1.5, TopLevel.GetTopLevel(panel)!.RenderScaling);
            var row = Assert.IsType<ToggleButton>(panel.ButtonOf(id));
            Assert.True(panel.FocusFirst());
            Settle(row);
            Assert.True(row.IsFocused);
            var labelBlock = ById<TextBlock>(row, id + ".label");
            var shortcut = ById<TextBlock>(row, id + ".shortcut");
            Control firstIcon = AssertFlyout(row, "tool", isChecked: false);
            Assert.Null(IconSlot(panel.ButtonOf("dynamic-column")!).Content);
            AssertLongLabel(row, labelBlock, shortcut, german);
            Assert.Equal(CommandCatalog.ShortcutDisplay(id), shortcut.Text);
            Assert.Equal("⇧⌘F7 (Fn)", CommandCatalog.ShortcutDisplay(id, macOS: true));

            label = cjk;
            key = "image";
            panel.Refresh();
            Settle(row);
            Assert.True(row.IsFocused);
            AssertLongLabel(row, labelBlock, shortcut, cjk);
            Assert.NotSame(firstIcon, AssertFlyout(row, "image", isChecked: false));
            flyout.Hide();
        });
    });

    private static async Task ExerciseGalleryAsync()
    {
        await using var viewer = new GalleryViewer();
        viewer.ApplyWorkView(WorkView.Advanced);
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: false, VideoRepeat: false));
        viewer.SetPosition("1 of 8", true, true);
        WithGalleryWindow(viewer, window =>
        {
            string[] languages = ["en", "de", "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans"];
            Button more = viewer.OverflowButton;
            Assert.True(more.Focusable && more.IsTabStop);
            BooruResultActionsTests.Click(more);
            Assert.True(viewer.IsOverflowOpen);
            Assert.Contains(viewer.OverflowMenuContent, Assert.IsAssignableFrom<Visual>(Focused(more)).GetVisualAncestors());

            ToggleButton repeat = ById<ToggleButton>(viewer.OverflowMenuContent, "video.loop");
            var entry = Assert.IsType<GalleryViewer.OverflowItem>(repeat.Tag);
            Assert.Equal("repeat", entry.IconKey);
            Control repeatIcon = AssertFlyout(repeat, "repeat", isChecked: false);
            Assert.True(repeat.Focus(NavigationMethod.Directional));
            Press(repeat, Key.Space);
            Assert.True(viewer.IsOverflowOpen);
            Assert.True(repeat.IsFocused);
            Assert.Same(repeatIcon, AssertFlyout(repeat, "repeat", isChecked: true));
            foreach (string language in languages)
            {
                Texts.SetLanguage(language);
                Settle(repeat);
                string label = GalleryPlaybackCatalog.Get("viewer.playback.repeat");
                Assert.Equal(language, Texts.Language);
                Assert.Equal(label, entry.Label.Text);
                Assert.Equal(label, AutomationProperties.GetName(repeat));
                Assert.Equal(CommandCatalog.ShortcutDisplay("video.loop"), entry.Gesture.Text);
                AssertShortcut(repeat, entry.Label, entry.Gesture);
                var viewport = Assert.IsType<ScrollContentPresenter>(viewer.OverflowMenuContent.FindAncestorOfType<ScrollContentPresenter>());
                foreach (Button row in viewer.OverflowItems.Where(row => row.IsEffectivelyVisible))
                    if (row.Tag is GalleryViewer.OverflowItem item && item.Gesture.Text is { Length: > 0 })
                        Assert.True(RelativeBounds(item.Gesture, viewport).Right <= viewport.Bounds.Width + 1, item.Id);
                Assert.Same(repeatIcon, AssertFlyout(repeat, "repeat", isChecked: true));
            }
            Press(repeat, Key.Escape);
            Assert.False(viewer.IsOverflowOpen);
            Assert.Same(viewer, Focused(viewer));

            Assert.True(viewer.LayoutButton.Focusable && viewer.LayoutButton.IsTabStop);
            WorkspacePopupToggleTests.PressCommand(window, GalleryLayoutMenu.OpenCommandId);
            Assert.True(viewer.IsLayoutMenuOpen);
            LayoutMenuPanel panel = viewer.LayoutMenuRows;
            var filmstrip = Assert.IsType<ToggleButton>(panel.ButtonOf(GalleryLayoutMenu.FilmstripId));
            foreach (string language in languages)
            {
                Texts.SetLanguage(language);
                Settle(filmstrip);
                Assert.Same(filmstrip, panel.ButtonOf(GalleryLayoutMenu.FilmstripId));
                var model = panel.Model!.Find(GalleryLayoutMenu.FilmstripId)!;
                Assert.Equal(Texts.T("gallery.layout.filmstrip"), AutomationProperties.GetName(filmstrip));
                Assert.Equal("film", model.ActionIcon);
                Assert.True(filmstrip.IsFocused);
                Control filmIcon = AssertFlyout(filmstrip, "film", model.Checked);
                Press(filmstrip, Key.Space);
                Assert.True(viewer.IsLayoutMenuOpen);
                Assert.True(filmstrip.IsFocused);
                Assert.Same(filmIcon, AssertFlyout(filmstrip, "film", !model.Checked));
                Button dock = Assert.IsType<ToggleButton>(panel.ButtonOf(GalleryLayoutMenu.FilmstripTopId));
                Assert.Null(IconSlot(dock).Content);
                if (!filmstrip.IsChecked.GetValueOrDefault())
                {
                    Assert.False(dock.IsEffectivelyEnabled);
                    Assert.Contains(Texts.T("gallery.layout.whyFilmstripOff"), Assert.IsType<string>(ToolTip.GetTip(dock)));
                }
                Press(filmstrip, Key.Down);
                Assert.Equal(filmstrip.IsChecked == true ? dock : panel.ButtonOf(GalleryLayoutMenu.ToolsId), Focused(filmstrip));
                Press((Control)Focused(filmstrip)!, Key.Home);
            }
            Press(filmstrip, Key.Escape);
            Assert.False(viewer.IsLayoutMenuOpen);
            Assert.Same(viewer, Focused(viewer));

            viewer.ApplyWorkView(WorkView.Barebones);
            Settle(viewer);
            Assert.Same(viewer, Focused(viewer));
            WorkspacePopupToggleTests.PressCommand(window, GalleryLayoutMenu.OpenCommandId);
            Assert.True(viewer.IsOverflowOpen);
            var slideshow = ById<ToggleButton>(viewer.OverflowMenuContent, "gallery.slideshow-toggle");
            var slideshowEntry = Assert.IsType<GalleryViewer.OverflowItem>(slideshow.Tag);
            AssertMask(slideshow, Assert.IsType<Border>(slideshowEntry.Icon.Content), "play");
            AssertBefore(Assert.IsType<Border>(slideshowEntry.Icon.Content), slideshowEntry.Label, slideshow, 8);
            viewer.SetOverflowOpen(false);
        });
    }

    private static Border AssertFlyout(ToggleButton row, string key, bool isChecked)
    {
        Assert.Equal(isChecked, row.IsChecked);
        MenuStateChip chip = AssertChip(row, isChecked);
        Border icon = Assert.IsType<Border>(chip.Content);
        Assert.Equal(key, MenuIcons.KeyOf(icon));
        if (chip.ToggleType == MenuItemToggleType.None)
        {
            Assert.True(Part<Viewbox>(chip, "PART_ChoiceIcon").IsVisualAncestorOf(icon));
            AssertMask(row, icon, key);
            AssertAt(20, icon, row);
        }
        return icon;
    }

    private static MenuStateChip IconSlot(Control row) =>
        Assert.Single(row.GetVisualDescendants().OfType<MenuStateChip>());

    private static void AssertMenuChip(MenuItem row, MenuItemToggleType kind, string? key, bool isChecked)
    {
        Assert.Equal(kind, row.ToggleType);
        Assert.Equal(isChecked, row.IsChecked);
        Assert.Equal(key, MenuIcons.KeyOf(row));
        AssertChip(row, isChecked, key != null);
        AssertAt(48, LabelOf(row), row);
        var peer = Assert.IsAssignableFrom<AutomationPeer>(ControlAutomationPeer.CreatePeerForElement(row));
        Assert.Equal(isChecked ? ToggleState.On : ToggleState.Off, peer.GetProvider<IToggleProvider>()!.ToggleState);
    }

    private static MenuStateChip AssertChip(Control row, bool isChecked, bool hasIcon = true)
    {
        var chip = IconSlot(row);
        Assert.True(chip.IsEffectivelyVisible);
        AssertAt(16, chip, row);
        Assert.InRange(chip.Bounds.Width, 23.25, 24.75);
        Assert.InRange(chip.Bounds.Height, 23.25, 24.75);
        Assert.Equal(isChecked, chip.IsChecked);
        Assert.Equal(hasIcon && chip.ToggleType == MenuItemToggleType.None, Part<Viewbox>(chip, "PART_ChoiceIcon").IsEffectivelyVisible);
        Assert.Equal(isChecked && chip.ToggleType != MenuItemToggleType.None, Part<Border>(chip, "PART_CheckBar").IsEffectivelyVisible);
        Assert.Null(chip.Background);
        Assert.Null(chip.BorderBrush);
        return chip;
    }

    private static Color BrushColor(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static Color ResourceBrush(Control row, string key)
    {
        Assert.True(row.TryFindResource(key, row.ActualThemeVariant, out object? value), key);
        return BrushColor(Assert.IsAssignableFrom<IBrush>(value));
    }

    private static void AssertAt(double x, Control part, Control row) =>
        Assert.InRange(RelativeBounds(part, row).Left, x - 1, x + 1);

    private static void AssertMask(Control row, Border icon, string key)
    {
        Assert.Equal(key, MenuIcons.KeyOf(icon));
        Assert.Same(CommandBindings.IconMask(key), Assert.IsType<ImageBrush>(icon.OpacityMask).Source);
        Assert.NotNull(icon.Background);
        Assert.True(icon.IsEffectivelyVisible);
        Rect bounds = RelativeBounds(icon, row);
        Assert.InRange(bounds.Width, 15, 17);
        Assert.InRange(bounds.Height, 15, 17);
    }

    private static void AssertLongLabel(Control row, TextBlock label, TextBlock shortcut, string fullText)
    {
        Assert.Equal(fullText, label.Text);
        Assert.Equal(fullText, AutomationProperties.GetName(row));
        Assert.Contains(fullText, Assert.IsType<string>(ToolTip.GetTip(row)));
        Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
        Assert.True(MenuLayout.TextWidth(label, fullText) > label.Bounds.Width);
        AssertShortcut(row, label, shortcut);
    }

    private static void AssertShortcut(Control row, TextBlock label, TextBlock shortcut)
    {
        Assert.False(string.IsNullOrWhiteSpace(shortcut.Text));
        AssertBefore(label, shortcut, row, MenuLayout.MinimumShortcutGap);
        Assert.True(MenuLayout.TextWidth(shortcut, shortcut.Text!) <= shortcut.Bounds.Width + 1);
        Assert.True(RelativeBounds(shortcut, row).Right <= row.Bounds.Width + 1);
    }

    private static void AssertBefore(Control left, Control right, Control row, double gap = 0) =>
        Assert.True(RelativeBounds(left, row).Right + gap <= RelativeBounds(right, row).Left + 1);

    private static Rect RelativeBounds(Control part, Control row) =>
        new(part.TranslatePoint(default, row)!.Value, part.Bounds.Size);

    private static T Part<T>(Control row, string name) where T : Control =>
        Assert.Single(row.GetVisualDescendants().OfType<T>(), child => child.Name == name);

    private static TextBlock LabelOf(MenuItem row) => Assert.IsAssignableFrom<TextBlock>(Part<ContentPresenter>(row, "PART_HeaderPresenter").Child);

    private static MenuItem Item(ItemsControl menu, string id) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), row => AutomationProperties.GetAutomationId(row) == id);

    private static T ById<T>(Control owner, string id) where T : Control =>
        Assert.Single(owner.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void OnUi(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string language = Texts.Language;
        Texts.Initialize();
        try { test(); }
        finally { Texts.SetLanguage(language); }
    });

    private static void WithGalleryWindow(GalleryViewer viewer, Action<Window> test)
    {
        ShortcutBindingsSection before = ShortcutService.CurrentSection;
        ShortcutService.Publish(before.Set(GalleryLayoutMenu.OpenCommandId, [ShortcutGesture.Parse("Primary+Shift+J")]));
        try { WithWindow(viewer, test); }
        finally { ShortcutService.Publish(before); }
    }

    private static void WithWindow(Control content, Action<Window> test)
    {
        var window = new Window { Width = 1440, Height = 900, Content = content, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Settle(window);
            test(window);
        }
        finally { window.Close(); }
    }

    private static void Settle(Control control)
    {
        Dispatcher.UIThread.RunJobs();
        TopLevel.GetTopLevel(control)?.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static IInputElement? Focused(Control control) => TopLevel.GetTopLevel(control)?.FocusManager?.GetFocusedElement();

    private static void SendMenuKey(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
        Settle(target);
    }

    private static void Press(Control control, Key key)
    {
        var top = TopLevel.GetTopLevel(control)!;
        top.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        top.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Settle(control);
    }
}
