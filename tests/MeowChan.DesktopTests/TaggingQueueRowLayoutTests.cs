using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Tags;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TaggingQueueRowLayoutTests
{
    [Fact]
    public void CompactRowsKeepKnownTagCountsAndTheFilenameExtension() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaggingQueueRowView row = new(tagCount: _ => 1073, showPreview: false, compactTable: true);
        TagQueueItem item = TaggingLayoutRhythmTests.Item() with { Name = new string('w', 64) + ".webm" };
        row.Show(new TaggingQueueRow(item, 0, false, "Fixture"));
        row.Measure(new Size(450, 64));
        row.Arrange(new Rect(0, 0, 450, 64));
        Assert.False(row.Children.Single(child => Grid.GetColumn(child) == 5).IsVisible);
        TextBlock count = Assert.IsType<TrimTipTextBlock>(row.Children.Single(child => Grid.GetColumn(child) == 6));
        Assert.Equal(Texts.Number(1073), count.Text);
        Avalonia.Media.TextFormatting.TextLine line = Assert.Single(row.FileName.TextLayout.TextLines);
        Assert.True(line.HasCollapsed);
        string text = string.Concat(line.TextRuns.Select(run => run.Text.ToString()));
        Assert.EndsWith(".webm", text);
        Assert.Equal(item.Name, ToolTip.GetTip(row.FileName));
    });

    [Fact]
    public void PreviewAndFocusFitInsideRealRowsAfterTogglingAndScrolling() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        DesktopSessionHost host = new(profile.Path, []);
        TaggingPage page = new(host);
        page.ChooseMediaTileSize = _ => true;
        Window window = new() { Width = 1100, Height = 550, Content = page };
        try
        {
            window.Show();
            TagQueueGroup group = new("fixture", "Fixture group", 0, []);
            TagQueueItem[] items = Enumerable.Range(0, 80).Select(index => TaggingLayoutRhythmTests.Item() with
            {
                AssetId = "asset-" + index, MediaId = "media-" + index, GroupId = index == 0 ? group.Id : null,
                Name = "A filename long enough to wrap into a second line in the normal preview of the tagging queue.png"
            }).ToArray();
            TagQueueSnapshot queue = new(1, 0, [], items, TagQueueLoadState.Ready, [group]);
            TaggingLayoutRhythmTests.RenderSnapshot(page, queue);
            page.RestorePreviewColumn(true);

            object? chevron = null;
            ResourceDictionary? published = null;
            foreach (bool compact in new[] { false, true })
            {
                var config = new Config { CompactDensity = compact };
                var resources = new ResourceDictionary();
                DesignTokenRuntime.WriteResources(resources,
                    ThemeTokenResolver.Resolve(null, ThemeTokenTheme.Dark, config.PersonalDesignTokens).Tokens!);
                ListBoxItem realized = ScrollTo(page.List, 0);
                var dictionaries = window.Resources.MergedDictionaries;
                if (published == null) dictionaries.Add(resources);
                else dictionaries[dictionaries.IndexOf(published)] = resources;
                published = resources;
                Assert.Same(realized, ScrollTo(page.List, 0));
                foreach (bool preview in new[] { true, false, true })
                {
                    page.RestorePreviewColumn(preview);
                    double height = compact ? 28 : preview ? 56 : 32;
                    chevron = CheckRow(0, height, preview, compact);
                    CheckRow(65, height, preview, compact);
                }
            }
            page.RestoreViewMode(TaggingViewMode.Grid);
            // Let the switch carry keyboard focus to the last focused entry before scrolling elsewhere.
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ListBoxItem tileItem = ScrollTo(page.TileGrid, 0);
            TaggingQueueTileView tile = ById<TaggingQueueTileView>(tileItem, "TaggingQueueTile");
            Assert.Equal("#1", tile.NumberText.Text);
            TaggingQueueNextMarker tileMarker = Assert.Single(tile.GetVisualDescendants().OfType<TaggingQueueNextMarker>());
            Assert.Same(chevron, MarkerGeometry(tileMarker));
            Assert.Equal(Texts.T("tagging.page.next"), ToolTip.GetTip(tileMarker));
            Assert.StartsWith(tile.Row!.AccessibleName, AutomationProperties.GetName(tile));
            TextBlock groupLine = ById<TextBlock>(tile, "TaggingTileGroup");
            Assert.Equal(group.Name, groupLine.Text);
            Assert.True(new Rect(tile.Bounds.Size).Contains(BoundsIn(groupLine, tile)));

            // Both caption gaps are 4 DIP. The list ends at the shared page inset.
            Assert.Equal(12, page.Bounds.Height - BoundsIn(ById<Border>(page, "TaggingListSurface"), page).Bottom, 1);
            Assert.True(page.MediaTileSizeInput!.StepBy(-1));
            foreach (MediaTileSize size in Enum.GetValues<MediaTileSize>())
            {
                tileItem = ScrollTo(page.TileGrid, 0);
                tile = ById<TaggingQueueTileView>(tileItem, "TaggingQueueTile");
                groupLine = ById<TextBlock>(tile, "TaggingTileGroup");
                Rect preview = BoundsIn(tile.Preview, tile);
                Rect name = BoundsIn(tile.NameText, tile);
                Rect groupBounds = BoundsIn(groupLine, tile);
                MediaTilePanel panel = Assert.Single(page.TileGrid.GetVisualDescendants().OfType<MediaTilePanel>());
                Assert.Equal(MediaTileMetrics.ForTagging(size).CellWidth, panel.ColumnWidth);
                // The first cell starts at zero. Its far edges snap to the nearest pixel.
                Assert.Equal(Math.Round(panel.ItemWidth), tileItem.Bounds.Width);
                Assert.Equal(Math.Round(panel.ItemHeight), tileItem.Bounds.Height);
                Assert.Equal(Math.Ceiling(MediaTileMetrics.ImageHeight(preview.Width)), preview.Height);
                Assert.Equal(tile.Bounds.Width - 2 * WorkspaceMetrics.Space4, preview.Width);
                Assert.True(new Rect(tileItem.Bounds.Size).Contains(BoundsIn(tile, tileItem)));
                Assert.Equal(WorkspaceMetrics.Space4, preview.Top, 1);
                Grid grid = Assert.IsType<Grid>(tile.Child);
                Assert.Equal(WorkspaceMetrics.Space4, grid.RowSpacing);
                Assert.Equal(new Thickness(WorkspaceMetrics.Space4), grid.Margin);
                // The fractional preview and caption tracks snap independently at 1x.
                // Keep the exact grid spacing and allow one pixel between arranged edges.
                foreach (double gap in new[] { name.Top - preview.Bottom, groupBounds.Top - name.Bottom,
                    tile.Bounds.Height - groupBounds.Bottom })
                    Assert.Equal(WorkspaceMetrics.Space4, gap, 1d);
                if (size != MediaTileSize.Large) Assert.True(page.MediaTileSizeInput.StepBy(1));
            }
        }
        finally
        {
            window.Close();
            page.End();
            BooruComponentDispatcher.Wait(host.DisposeAsync().AsTask());
        }

        ListBoxItem ScrollTo(ListBox list, int index)
        {
            window.UpdateLayout();
            list.ScrollIntoView(index);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            return Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
        }

        object? CheckRow(int index, double height, bool preview, bool compact)
        {
            ListBoxItem item = ScrollTo(page.List, index);
            TaggingQueueRowView row = Assert.Single(item.GetVisualDescendants().OfType<TaggingQueueRowView>());
            Assert.True(item.Focus(NavigationMethod.Tab));
            Assert.NotNull(item.FocusAdorner);
            Assert.Equal(preview, row.Preview.IsEffectivelyVisible);
            Rect outer = new(item.Bounds.Size);
            Rect inner = BoundsIn(row, item);
            Assert.True(outer.Height == height && outer.Inflate(1).Contains(inner),
                $"compact={compact}, preview={preview}, index={index}, outer={outer}, inner={inner}, expected height={height}");
            Assert.Equal(preview && !compact ? 2 : 1, row.FileName.TextLayout.TextLines.Count);
            Assert.True(outer.Contains(BoundsIn(row.FileName, item)));
            if (preview)
            {
                Rect picture = BoundsIn(row.Preview, item);
                Assert.Equal(compact ? 24 : 48, picture.Height);
                Assert.True(outer.Contains(picture), $"outer={outer}, picture={picture}");
            }
            TaggingQueueNextMarker marker = Assert.Single(row.GetVisualDescendants().OfType<TaggingQueueNextMarker>());
            Assert.Equal(row.Row!.AccessibleName, AutomationProperties.GetName(item));
            Assert.Equal(index == 0, marker.IsEffectivelyVisible);
            Assert.Equal(index == 0 ? Texts.T("tagging.page.next") : null, ToolTip.GetTip(marker));
            return index == 0 ? MarkerGeometry(marker) : null;
        }
    });

    private static Rect BoundsIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static T ById<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static Geometry MarkerGeometry(TaggingQueueNextMarker marker)
    {
        IconGlyph glyph = Assert.IsType<IconGlyph>(marker.Child);
        Assert.Equal(WorkspaceIcons.ChevronRight, glyph.Role);
        return Assert.IsAssignableFrom<Geometry>(Assert.IsType<Avalonia.Controls.Shapes.Path>(glyph.Child).Data);
    }
}
