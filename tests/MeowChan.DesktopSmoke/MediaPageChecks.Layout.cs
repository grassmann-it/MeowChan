using MeowChan.Desktop.Controls;
using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

// MP5 on the real page (smoke id media-page, run after the Booru/tag list checks in the filter surface fixture; the chip "surface" is applied when
// this starts and when it ends). The Layout menu composes the page: the tag list left or right with its drag handle and width, the rows above
// the grid, the caption parts and the size of the tiles, three presets and Reset. Applying a layout never presents the grid again (PresentCount),
// starts no tag count while the list is off (TagCountRuns), keeps the realized tiles' previews and survives the focus mode. Compile-checked only
// when written (no GUI smokes at that time); the central run decides.
internal static partial class MediaPageChecks
{
    private static async Task CheckNarrowMediaToolbarAsync(Window window, MediaPage page)
    {
        MediaPageLayout saved = page.PageLayout;
        double width = window.Width;
        Exception? primaryFailure = null;
        try
        {
            page.ApplyLayout(saved with { TagList = true, TagListSide = MediaTagListSide.Left }, save: false);
            window.Width = 832;
            await UntilAsync(() => Math.Abs(page.Bounds.Width - 832) < 0.5);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Control more = C<Control>(page, "MediaMore");
            Control row = page.ToolbarRow;
            double moreLeft = more.TranslatePoint(default, page)!.Value.X;
            double moreRight = moreLeft + more.Bounds.Width;
            double moreInRow = more.TranslatePoint(new Point(more.Bounds.Width, 0), row)!.Value.X;
            Require(more.IsEffectivelyVisible && more.Bounds.Width > 0 && moreLeft >= 0 && moreRight <= page.Bounds.Width + 0.5
                && moreInRow <= row.Bounds.Width + 0.5 && row.Bounds.Width >= MediaToolbarLayout.NarrowestRowWidth - 0.5,
                $"At 832 DIP More must fit inside the toolbar and the page (row {row.Bounds.Width}, More right {moreRight}).");
            Require(!page.TagSidebar.IsEffectivelyVisible && page.IsPanelShown && page.IsPanelAtBottom && page.PageLayout.TagListWidth == saved.TagListWidth,
                "Narrowing must fold the tag sidebar, dock the media panel at the bottom, and preserve the list preference.");
            Console.WriteLine($"SMOKE media More at 832 DIP: toolbar {row.Bounds.Width:0.##}, More right {moreRight:0.##}.");
            Program.CaptureWindow(window, "smoke-media-more-832.png");
        }
        catch (Exception error)
        {
            primaryFailure = error;
            throw;
        }
        finally
        {
            await SmokeCleanup.RunAsync(primaryFailure, async () =>
            {
                window.Width = width;
                page.ApplyLayout(saved, save: false);
                await UntilAsync(() => Math.Abs(page.Bounds.Width - width) < 0.5);
            }, error => Console.Error.WriteLine("SMOKE narrow media toolbar cleanup: " + error));
        }
    }

    private static async Task LayoutAsync(Window window, MediaPage page, ThemeVariant theme, string code)
    {
        string state = $"layout {theme}/{code}";
        window.RequestedThemeVariant = theme;
        Texts.SetLanguage(code);
        window.Width = 1400; window.Height = 900;
        await UntilAsync(() => AutomationProperties.GetName(page.LayoutButton) == Texts.T("view.name")
            && AutomationProperties.GetName(page.BooruModeButton)?.StartsWith(Texts.T("media.tagList") + ": ", StringComparison.Ordinal) == true
            && AutomationProperties.GetName(page.PanelToggleButton)?.StartsWith(Texts.T("command.media.panel.toggle") + ": ", StringComparison.Ordinal) == true);
        MediaTagSidebar sidebar = page.TagSidebar;
        Control surface = C<Control>(page, "MediaGridSurface");
        Control chipRow = C<Control>(page, "MediaFilterChipRow"), statusRow = C<Control>(page, "MediaStatusRow");
        Control pageActions = C<Control>(page, "MediaTitleBar");
        List<MediaPageLayout> saved = new();
        page.SaveLayoutAsync = layout => { saved.Add(layout); return Task.CompletedTask; };
        Require(page.PageLayout == MediaPageLayout.Standard && page.LayoutButton.IsEffectivelyVisible && page.PanelToggleButton.IsEffectivelyVisible
            && page.PanelToggleButton.IsChecked == true && !page.IsBooruMode && page.TileAppearance == MediaTileMetrics.Standard,
            state + ": the page must start with the standard layout and its Layout button on the toolbar.");
        // The standard layout has the media panel on (right of the grid); on this wide page it is on screen, and every step below keeps it.
        await UntilAsync(() => page.IsPanelShown && page.Panel is { IsEffectivelyVisible: true });
        Control panel = page.Panel!;
        double X(Control control) => control.TranslatePoint(default, page)!.Value.X;
        int autoWidth = page.PageLayout.PanelWidthAt(page.Bounds.Width, Config.MediaPanelAutoWidthPercentDefault);
        Require(page.PageLayout.UsesAutomaticPanelWidth && X(panel) > X(surface) && Math.Abs(panel.Bounds.Width - autoWidth) < 0.5,
            state + ": the standard page must show the media panel right of the grid at its width: " + panel.Bounds + " / " + surface.Bounds);
        Require(X(page.LayoutButton) < X(page.PanelToggleButton) && ToolTip.GetTip(page.PanelToggleButton) is string panelTip
            && panelTip.StartsWith(Texts.T("command.media.panel.toggle"), StringComparison.Ordinal),
            state + ": the media-sidebar switch must sit directly to the right of Layout and explain itself: " + page.LayoutButton.Bounds + " / " + page.PanelToggleButton.Bounds);
        Require(ToolTip.GetTip(page.LayoutButton) is string viewTip && viewTip.Contains(Texts.T("view.name"), StringComparison.Ordinal) && page.LayoutButton.Flyout == page.LayoutFlyout, state + ": the button must explain itself and open a menu.");
        int presents = page.PresentCount, counts = page.TagCountRuns, tiles = page.Tiles.Count;
        MediaLibraryTileView[] Realized() => page.Grid.GetVisualDescendants().OfType<MediaLibraryTileView>().ToArray();
        Require(Realized().Length > 0 && Realized().All(tile => tile.Appearance == MediaTileMetrics.Standard && tile.StretchToCell),
            state + ": the tiles start standard and adapt to the measured column width.");
        TilePanelHeightMatches(page, state);

        // UIX-13: gap and extra rows are appearance-only. They keep the rows, selection and loaded thumbnails; no second presentation.
        Dictionary<MediaLibraryTileView, int> rebinds = Realized().ToDictionary(tile => tile, tile => tile.RebindCount);
        page.ApplyLayout(page.PageLayout with { TileGap = 16, Caption = MediaTileCaption.All & ~MediaTileCaption.Details });
        await UntilAsync(() => page.TileAppearance.Gap == 16 && Realized().All(tile => tile.Appearance.Gap == 16
            && !tile.GetVisualDescendants().OfType<Control>().Any(control => control.Name == "MediaTileDetails" && control.IsVisible)));
        Require(page.PresentCount == presents && Realized().All(tile => !rebinds.TryGetValue(tile, out int count) || tile.RebindCount == count),
            state + ": gap and extra rows must not re-present or rebind kept tiles.");
        page.ApplyLayout(MediaPageLayout.Standard);
        await UntilAsync(() => page.TileAppearance == MediaTileMetrics.Standard);

        page.LayoutButton.Flyout!.ShowAt(page.LayoutButton);
        ViewFlyout flyout = page.MediaView;
        await UntilAsync(() => flyout.IsOpen && flyout.Surface.Bounds.Height > 0);
        Require(flyout.Model.Groups.Select(group => group.TitleKey).SequenceEqual(new[] { "view.show", "view.arrange", "view.tiles" })
            && flyout.Model.Groups.Select(group => group.Rows.Count).SequenceEqual(new[] { 7, 4, 4 }),
            state + ": View must offer seven visibility, four arrangement and four tile rows.");
        Require(flyout.EditorOf(MediaLayoutMenu.TagListId) is ToggleSwitch { IsChecked: false }
            && flyout.EditorOf(MediaLayoutMenu.PresetStandardId) is ToggleButton { IsChecked: true }
            && flyout.EditorOf(MediaLayoutMenu.ResetId) is Button reset && AutomationProperties.GetName(reset) == Texts.T("view.reset"),
            state + ": View must show the standard preset, an off tag list and Reset view.");
        ToggleSwitch status = (ToggleSwitch)flyout.EditorOf(MediaLayoutMenu.StatusId)!;
        status.IsChecked = false;
        await UntilAsync(() => !page.PageLayout.StatusLine && status.IsChecked == false);
        Require(flyout.IsOpen, state + ": a switch must keep View open.");
        page.ApplyLayout(MediaPageLayout.Standard);
        flyout.Refresh();
        status.Focus(Avalonia.Input.NavigationMethod.Tab);
        status.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape });
        await UntilAsync(() => !flyout.IsOpen);
        await UntilAsync(() => page.LayoutButton.IsKeyboardFocusWithin);
        saved.Clear();

        // Booru view: tag list on the left (256 dip, with its handle), small tiles with the tag count, status line and chips on.
        page.ApplyLayout(MediaPageLayout.For(MediaLayoutPreset.BooruView, page.PageLayout));
        await UntilAsync(() => sidebar.IsEffectivelyVisible && page.TagCounts != null && page.TagCountTask.IsCompleted);
        double listLeft = sidebar.TranslatePoint(default, page)!.Value.X, gridLeft = surface.TranslatePoint(default, page)!.Value.X;
        Require(page.IsBooruMode && Math.Abs(sidebar.Bounds.Width - 256) < 0.5 && listLeft < gridLeft && page.TagListHandle.IsEffectivelyVisible
            && chipRow.IsVisible && statusRow.IsVisible, state + ": the Booru view must show the list left of the grid, the handle, the chips and the status line.");
        Require(page.TileAppearance == MediaTileMetrics.For(MediaTileSize.Small, MediaTileCaption.TagCount | MediaTileCaption.QueueMark)
            && Realized().All(tile => tile.Appearance == page.TileAppearance && tile.StretchToCell),
            state + ": the realized tiles must be small with the tag count only.");
        Require(page.PresentCount == presents && page.Tiles.Count == tiles, state + ": a layout must not present the grid again.");
        Require(saved.Count == 1 && saved[0].TagList && saved[0].TileSize == MediaTileSize.Small, state + ": the layout must be saved once.");
        Require(page.IsPanelShown && X(panel) > X(surface), state + ": the Booru view keeps the media panel right of the grid (the list on the left).");
        TilePanelHeightMatches(page, state);

        // With both sidebars on the right, the tag list stands outermost. At its maximum width the media panel must give space to the toolbar.
        page.ApplyLayout(page.PageLayout with { TagListSide = MediaTagListSide.Right, TagListWidth = 400 });
        await UntilAsync(() => sidebar.TranslatePoint(default, page)!.Value.X > surface.TranslatePoint(default, page)!.Value.X);
        Require(Math.Abs(sidebar.Bounds.Width - 400) < 0.5, state + ": the list must be 400 dip wide on the right: " + sidebar.Bounds);
        Require(page.IsPanelShown && X(surface) < X(panel) && X(panel) < X(sidebar),
            state + ": with both on the right the order must be grid, panel, tag list: " + X(surface) + " / " + X(panel) + " / " + X(sidebar));
        int preferredPanelWidth = page.PageLayout.PanelWidth;
        // The default number (360) is also a valid manual width. Reserve it explicitly
        // so the target cannot grow with the window during the shrink/restore check.
        page.ApplyLayout(page.PageLayout with { TagListWidth = int.MaxValue, ManualPanelWidth = true });
        // The toolbar keeps 616 DIP. First the list reaches its maximum, then the
        // media panel recovers its entire preferred width.
        foreach (int width in new[] { 1400, 1520, 1600 })
        {
            await SetHeaderWindowWidthAsync(window, page, width);
            double room = width - MediaToolbarLayout.NarrowestRowWidth - MediaPageLayoutPlan.BodyChrome - MediaPanelColumns.PanelChrome;
            double listWidth = Math.Min(Config.MediaTagListWidthMaximum, room - Config.MediaPanelWidthMinimum);
            double mediaWidth = Math.Min(preferredPanelWidth, room - listWidth);
            Require(Same(page.Bounds.Width, width) && page.IsPanelShown && sidebar.IsEffectivelyVisible
                && X(surface) < X(panel) && X(panel) < X(sidebar)
                && Same(sidebar.Bounds.Width, listWidth) && Same(panel.Bounds.Width, mediaWidth)
                && page.ToolbarRow.Bounds.Width >= MediaToolbarLayout.NarrowestRowWidth - 0.5
                && page.PageLayout.TagListWidth == Config.MediaTagListWidthMaximum && page.PageLayout.PanelWidth == preferredPanelWidth,
                $"{state} at {width}: expected list/panel {listWidth}/{mediaWidth}, got {sidebar.Bounds.Width}/{panel.Bounds.Width}.");
        }
        Require(Same(sidebar.Bounds.Width, Config.MediaTagListWidthMaximum) && Same(panel.Bounds.Width, preferredPanelWidth),
            state + ": widening must restore both requested widths.");

        window.Width = 1400;
        page.ApplyLayout(page.PageLayout with { TagListWidth = 256, TagListSide = MediaTagListSide.Left, ManualPanelWidth = false });
        await UntilAsync(() => Math.Abs(window.ClientSize.Width - 1400) < 1 && sidebar.IsEffectivelyVisible && page.IsPanelShown);

        // The focus mode keeps working: the rows go, the list and the tiles stay as chosen, and the rows come back as chosen.
        page.ApplyLayout(page.PageLayout with { StatusLine = false });
        await UntilAsync(() => pageActions.IsEffectivelyVisible && !statusRow.IsVisible);
        page.SetFocusMode(true);
        await UntilAsync(() => page.IsFocusMode);
        Require(!pageActions.IsEffectivelyVisible && !chipRow.IsEffectivelyVisible && sidebar.IsEffectivelyVisible && page.TileAppearance.Caption == (MediaTileCaption.TagCount | MediaTileCaption.QueueMark),
            state + ": the focus mode must hide the rows and keep the list and the tiles.");
        page.SetFocusMode(false);
        await UntilAsync(() => !page.IsFocusMode && pageActions.IsEffectivelyVisible);
        Require(!statusRow.IsVisible && chipRow.IsVisible, state + ": the rows must come back as the layout chose.");

        // Grid + media sidebar: nothing but the toolbar and the tiles in the main column; the selected medium stays in the sidebar.
        page.ApplyLayout(MediaPageLayout.For(MediaLayoutPreset.GridWithSidebar, page.PageLayout with { Panel = false }));
        await UntilAsync(() => !sidebar.IsVisible);
        int stopped = page.TagCountRuns;
        Require(!page.IsBooruMode && !chipRow.IsVisible && !statusRow.IsVisible && !page.TagListHandle.IsVisible && page.TileAppearance.Caption == MediaTileCaption.None
            && Realized().All(tile => tile.Badges.State.TagCount is null or 0 && !tile.Badges.State.Queued), state + ": grid + sidebar must show the toolbar and the tiles.");
        Require(page.PageLayout.Panel && page.IsPanelShown, state + ": the Grid + media sidebar preset must enable the media panel.");
        Require(page.Grid.Bounds.Height > 100 && page.PresentCount == presents, state + ": the grid keeps its room and is not presented again.");
        page.ApplyLayout(page.PageLayout with { TileSize = MediaTileSize.Large });
        await UntilAsync(() => page.TileAppearance.CellWidth == MediaTileMetrics.LargeCellWidth);
        await SettleHeaderAsync(page);
        Require(page.TagCountRuns == stopped && page.PresentCount == presents, state + ": no count may run while the list is off, and a size is no presentation.");
        TilePanelHeightMatches(page, state);

        // Reset: today's page again, the default width included, and the tag list switch of the toolbar follows.
        page.ApplyLayout(MediaPageLayout.Reset);
        await UntilAsync(() => page.TileAppearance == MediaTileMetrics.Standard && chipRow.IsVisible && statusRow.IsVisible && pageActions.IsEffectivelyVisible);
        Require(page.PageLayout == MediaPageLayout.Standard && !page.BooruModeButton.IsChecked.GetValueOrDefault() && page.TagListHandle.IsVisible == false
            && page.PresentCount == presents && page.TagCountRuns == counts + 1, state + ": Reset must give the standard page without presenting (one count only for the Booru view's list).");
    }

    // The panel's cell height follows the tile size: the realized tiles keep inside their cell.
    private static void TilePanelHeightMatches(MediaPage page, string state)
    {
        MediaTilePanel panel = page.Grid.GetVisualDescendants().OfType<MediaTilePanel>().Single();
        MediaTileAppearance appearance = page.TileAppearance;
        double expected = (panel.ItemWidth - appearance.Gap) * 2 / 3 + appearance.Gap + appearance.CaptionHeight;
        var cells = page.Grid.GetVisualDescendants().OfType<MediaLibraryTileView>().Where(tile => tile.IsEffectivelyVisible).ToArray();
        Require(Math.Abs(panel.ItemHeight - expected) < 0.5 && Math.Abs(panel.ColumnWidth - appearance.CellWidth) < 0.5
            && cells.Length > 0 && cells.All(tile => Math.Abs(tile.Bounds.Height - expected) < 1
                && Math.Abs(tile.Bounds.Width - panel.ItemWidth) < 1),
            $"{state}: expected 3:2 pictures and captions in {panel.ItemWidth}x{expected} DIP cells, "
            + $"got {panel.ItemHeight}, tiles {string.Join(", ", cells.Select(tile => tile.Bounds.Size).Distinct())}.");
    }
}
