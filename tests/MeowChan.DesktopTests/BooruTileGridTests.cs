using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// Booru tile layout, preview rendering, saved preferences and keyboard routing with fixture providers.
/// </summary>
[Collection("Localization")]
public sealed class BooruTileGridTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    // ---- measures and columns -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 168)]
    [InlineData(1, 200)]
    [InlineData(2, 256)]
    public void TheCellWidthsUseTheWorkspaceSizesAndOnlyTheBorderReducesThePicture(int index, double cell)
    {
        MediaTileSize size = (MediaTileSize)index;
        Assert.Equal(cell, BooruTileMetrics.CellWidth(size));
        Assert.Equal(cell - 2, BooruTileMetrics.PictureSize(size));
    }

    [Theory]
    [InlineData(940, 4)]
    [InlineData(1440, 6)]
    public void MediumUsesUniformColumnTracksAcrossAllRows(int viewportWidth, int columns) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            BooruTilePanel panel = new() { UseLayoutRounding = false };
            for (int i = 0; i < 18; i++) panel.Children.Add(new Border());
            panel.Measure(new Size(viewportWidth, double.PositiveInfinity));
            panel.Arrange(new Rect(panel.DesiredSize));
            Rect[][] bounds = panel.Children.Select(tile => tile.Bounds).GroupBy(tile => tile.Top)
                .Select(row => row.ToArray()).ToArray();
            int expectedRows = (18 + columns - 1) / columns;
            double edge = (viewportWidth - (columns - 1) * BooruTileMetrics.Spacing) / columns;
            Assert.Equal(columns, panel.MeasuredColumns);
            Assert.Equal(expectedRows, panel.MeasuredRows);
            Assert.Equal(expectedRows, bounds.Length);
            Assert.Equal(columns, bounds[0].Length);
            foreach (Rect[] row in bounds)
            {
                for (int column = 0; column < row.Length; column++)
                {
                    Assert.Equal(edge, row[column].Width, 6);
                    Assert.Equal(edge, row[column].Height, 6);
                    Assert.Equal(column * (edge + BooruTileMetrics.Spacing), row[column].Left, 6);
                }
            }
        });

    [Theory]
    [InlineData(1000, 150, 6)]   // (1000 + 8) / 158 = 6.38
    [InlineData(624, 150, 4)]    // exactly four tiles and three gaps
    [InlineData(623, 150, 3)]
    [InlineData(100, 150, 1)]    // narrower than one cell: still one column
    [InlineData(0, 190, 1)]
    [InlineData(double.PositiveInfinity, 190, 1)]
    [InlineData(double.NaN, 190, 1)]
    [InlineData(1000, 0, 1)]
    public void TheColumnCountIsWhatFitsAndNeverBelowOne(double width, double cell, int expected) =>
        Assert.Equal(expected, BooruTileMetrics.Columns(width, cell));

    [Theory]
    [InlineData(BooruRating.General, "G")]
    [InlineData(BooruRating.Sensitive, "S")]
    [InlineData(BooruRating.Questionable, "Q")]
    [InlineData(BooruRating.Explicit, "E")]
    [InlineData(BooruRating.Unknown, "?")]
    public void ProviderRatingHasPlainTextAndKeepsZeroScore(BooruRating rating, string code) => OnDispatcher(async () =>
    {
        BooruPostView post = BooruUiFixtures.Post("42", rating: rating, score: 0);
        Assert.Equal(code + " · 0", BooruTileMetrics.Line(post.Rating, post.Score));
        Assert.Contains(BooruText.Rating(rating), BooruText.ProviderRatingAndScore(post));
        Assert.Contains("0", BooruText.ProviderRatingAndScore(post));
        Assert.Equal(code, BooruTileMetrics.Line(post.Rating, null));

        BooruPostView withoutScore = BooruPostView.From(BooruUiFixtures.Post("43", rating: rating).Post with
        {
            Fields = BooruFieldPresence.All & ~BooruFieldPresence.Score,
            Score = null
        });
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, post, withoutScore)));
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);

        await BooruTestSupport.SearchAsync(model.Search, "cat");
        await BooruTestSupport.WaitAsync(() => view.TilePanel?.Children.Count == 2, "the tiles");

        string ratingLabel = "Danbooru rating: " + BooruText.Rating(rating);
        AssertTile("42", code + " · 0", ratingLabel + " · Score: 0");
        AssertTile("43", code, ratingLabel);

        void AssertTile(string id, string line, string providerFacts)
        {
            string automationId = "BooruResult:" + id;
            Border tile = Assert.Single(view.TilePanel!.Children.OfType<Border>(), child => child.Name == automationId);
            TextBlock label = Assert.Single(tile.GetLogicalDescendants().OfType<TextBlock>(), text => text.Name == "BooruTileLine:" + id);
            Assert.Equal(line, label.Text);
            Assert.Equal("Post #" + id + " · " + providerFacts, Assert.IsType<string>(ToolTip.GetTip(tile)));
            tile.RaiseEvent(new CancelRoutedEventArgs(ToolTip.ToolTipOpeningEvent));
            ToolTip tip = Assert.IsType<ToolTip>(ToolTip.GetTip(tile));
            Assert.Equal("Post #" + id + " · " + providerFacts, tip.Content);
            Assert.True(tile.Focusable);
            Assert.True(tile.IsTabStop);
            Assert.Equal("Post #" + id + " · " + providerFacts, AutomationProperties.GetName(tile));
            Assert.Equal(automationId, AutomationProperties.GetAutomationId(tile));
        }
    });

    [Fact]
    public void TheCaptionUsesOnlyRatingCodeAndScoreAndLeavesOutAMissingScore()
    {
        Assert.Equal("Q · 87", BooruTileMetrics.Line(BooruRating.Questionable, 87));
        Assert.Equal("G · -3", BooruTileMetrics.Line(BooruRating.General, -3));
        Assert.Equal("?", BooruTileMetrics.Line(BooruRating.Unknown, null));
        Assert.Equal(new[] { "?", "G", "S", "Q", "E" }, Enum.GetValues<BooruRating>().Select(BooruTileMetrics.RatingCode));
    }

    [Fact]
    public void ThePanelUsesUniformColumnTracksAndKeepsSquareSlots()
    {
        BooruTilePanel panel = new() { MinimumColumnWidth = 150 };
        double[] heights = { 100, 140, 100, 120, 100 };
        foreach (double height in heights) panel.Children.Add(new Border { Child = new Border { Height = height } });
        panel.Measure(new Size(640, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 640, panel.DesiredSize.Height));

        Assert.Equal(new Rect(0, 0, 154, 154), panel.Children[0].Bounds);
        Assert.Equal(new Rect(162, 0, 154, 154), panel.Children[1].Bounds);
        Assert.Equal(640, panel.Children[3].Bounds.Right);
        Assert.Equal(new Rect(0, 162, 154, 154), panel.Children[4].Bounds);
        Assert.Equal(316, panel.DesiredSize.Height);

        panel.Measure(new Size(100, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 100, panel.DesiredSize.Height));
        Assert.Equal(new Size(100, 100), panel.Children[0].Bounds.Size);
        Assert.Equal(heights.Length * 100 + 4 * 8, panel.DesiredSize.Height);
    }

    [Theory]
    [InlineData(20, true, 20)]
    [InlineData(19, false, 21)]
    [InlineData(1, true, 21)]
    public void FullSingleRowsFillTheWidthAndSparseRowsKeepTheRegularTileSize(int count, bool fullPage, int slots)
    {
        const double width = 3440;
        const double spacing = 8;
        BooruTilePanel panel = new() { MinimumColumnWidth = 150, FillSingleRow = fullPage, UseLayoutRounding = false };
        for (int i = 0; i < count; i++) panel.Children.Add(new Border());

        panel.Measure(new Size(width, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, width, panel.DesiredSize.Height));

        double edge = (width - spacing * (slots - 1)) / slots;
        Assert.Equal(edge, panel.DesiredSize.Height, 6);
        for (int i = 0; i < count; i++)
        {
            Rect tile = panel.Children[i].Bounds;
            Assert.Equal(0, tile.Top);
            Assert.Equal(i * (edge + spacing), tile.Left, 6);
            Assert.Equal(edge, tile.Width, 6);
            Assert.Equal(edge, tile.Height, 6);
        }
        if (count == slots) Assert.Equal(width, panel.Children[^1].Bounds.Right, 6);
    }

    [Fact]
    public void ASparseLastRowKeepsColumnTrackSizeAndArrangeKeepsTheMeasuredHeight()
    {
        BooruTilePanel panel = new() { MinimumColumnWidth = 250, UseLayoutRounding = false };
        panel.Children.AddRange([new Border(), new Border(), new Border()]);
        panel.Measure(new Size(760, double.PositiveInfinity));
        const double edge = 376;
        Assert.Equal(edge + 8 + edge, panel.DesiredSize.Height);

        panel.Arrange(new Rect(0, 0, 900, panel.DesiredSize.Height));
        Assert.Equal(new Rect(0, 384, edge, edge), panel.Children[2].Bounds);
        Assert.Equal(panel.DesiredSize.Height, panel.Children[2].Bounds.Bottom);

        panel.Arrange(new Rect(0, 0, 600, panel.DesiredSize.Height));
        Assert.Equal(600, panel.Children[1].Bounds.Right, 6);
        Assert.InRange(panel.Children[2].Bounds.Bottom, 0, panel.DesiredSize.Height);
    }

    // ---- the arrow keys ---------------------------------------------------------------------------------------------------

    private static KeyEventArgs Press(Key key, object source) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = source };

    [Theory]
    [InlineData(Key.Left, "Previous")]
    [InlineData(Key.Right, "Next")]
    [InlineData(Key.Up, "RowUp")]
    [InlineData(Key.Down, "RowDown")]
    [InlineData(Key.Home, "First")]
    [InlineData(Key.End, "Last")]
    public void InTheTileViewTheArrowsStepByOneTileOrByARow(Key key, string expected)
    {
        Border tile = new();
        Assert.Equal(Enum.Parse<BooruHitKey>(expected), BooruHitKeys.Route(Press(key, tile), tile, tiles: true));
    }

    [Fact]
    public void InTheListLeftAndRightStayUnboundAndUpAndDownStepByOneHit()
    {
        Border card = new();
        Assert.Equal(BooruHitKey.None, BooruHitKeys.Route(Press(Key.Left, card), card));
        Assert.Equal(BooruHitKey.None, BooruHitKeys.Route(Press(Key.Right, card), card));
        Assert.Equal(BooruHitKey.Previous, BooruHitKeys.Route(Press(Key.Up, card), card));
        Assert.Equal(BooruHitKey.Next, BooruHitKeys.Route(Press(Key.Down, card), card));
    }

    [Fact]
    public void ARowStepMovesToTheClosestTileInTheNextRow()
    {
        BooruTilePanel panel = new() { MinimumColumnWidth = 150 };
        Assert.Equal(-1, panel.AdjacentRowTile(0, down: true));
        for (int index = 0; index < 7; index++) panel.Children.Add(new Border());
        Layout(466);
        // 7 tiles in uniform rows: 0 1 2 / 3 4 5 / 6.
        Assert.Equal(0, panel.AdjacentRowTile(0, down: false));
        Assert.Equal(2, panel.AdjacentRowTile(2, down: false));
        Assert.Equal(1, panel.AdjacentRowTile(4, down: false));
        Assert.Equal(2, panel.AdjacentRowTile(5, down: false));
        Assert.Equal(3, panel.AdjacentRowTile(0, down: true));
        Assert.Equal(5, panel.AdjacentRowTile(2, down: true));
        Assert.Equal(6, panel.AdjacentRowTile(3, down: true));
        Assert.Equal(6, panel.AdjacentRowTile(5, down: true));
        Assert.Equal(6, panel.AdjacentRowTile(6, down: true));

        Layout(150);
        Assert.Equal(3, panel.AdjacentRowTile(2, down: true));
        Assert.Equal(0, BooruHitKeys.Target(BooruHitKey.Previous, 0, 7));
        Assert.Equal(6, BooruHitKeys.Target(BooruHitKey.Next, 6, 7));
        Assert.Equal(2, BooruHitKeys.Target(BooruHitKey.Next, 1, 5));

        void Layout(double width)
        {
            panel.Measure(new Size(width, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, width, panel.DesiredSize.Height));
        }
    }

    // ---- saved view and size ------------------------------------------------------------------------------------------------

    [Fact]
    public void TheSavedTilePreferencesNormalizeDamagedTextAndRoundTripThroughTheConfig()
    {
        Assert.Equal(BooruResultView.Grid, BooruResultViews.Parse(" grid "));
        foreach (string? damaged in new[] { null, "", "  ", "tiles", "7" }) Assert.Equal(BooruResultView.List, BooruResultViews.Parse(damaged));

        Config config = new();
        Assert.Equal("List", config.BooruPageView);
        Assert.Equal("Medium", config.BooruTileSize);
        Assert.Equal("Crop", config.BooruTileFit);
        Assert.Equal("Hover", config.BooruTileInfo);
        config.BooruPageView = "grid";
        config.BooruTileSize = "large";
        config.BooruTileFit = " letterbox ";
        config.BooruTileInfo = "hover";
        Assert.Equal("Grid", config.BooruPageView);
        Assert.Equal("Large", config.BooruTileSize);
        Config copy = config.Clone();
        Assert.Equal("Grid", copy.BooruPageView);
        Assert.Equal("Large", copy.BooruTileSize);
        Assert.Equal("Letterbox", copy.BooruTileFit);
        Assert.Equal("Hover", copy.BooruTileInfo);
        Config target = new();
        target.CopyFrom(config);
        Assert.Equal("Large", target.BooruTileSize);
        Assert.Equal("Letterbox", target.BooruTileFit);
        Assert.Equal("Hover", target.BooruTileInfo);
        config.BooruPageView = "??";
        config.BooruTileSize = null!;
        config.BooruTileFit = null!;
        config.BooruTileInfo = "invalid";
        Assert.Equal("List", config.BooruPageView);
        Assert.Equal("Medium", config.BooruTileSize);
        Assert.Equal("Crop", config.BooruTileFit);
        Assert.Equal("Hover", config.BooruTileInfo);
    }

    [Theory]
    [InlineData("""{"PreferenceDefaultsRevision":7}""", "Hover")]
    [InlineData("""{"PreferenceDefaultsRevision":7,"BooruTileInfo":"Always"}""", "Always")]
    [InlineData("""{"PreferenceDefaultsRevision":7,"BooruTileInfo":"Off"}""", "Off")]
    public void TheLegacyDefaultMovesToHoverAndAnExplicitChoiceRoundTrips(string json, string expected)
    {
        Config profile = System.Text.Json.JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!;
        Assert.Equal(expected, profile.BooruTileInfo);
        foreach (string choice in new[] { "Always", "Off" })
        {
            profile.BooruTileInfo = choice;
            string saved = System.Text.Json.JsonSerializer.Serialize(profile, ConfigJsonContext.Default.Config);
            Assert.Equal(choice, System.Text.Json.JsonSerializer.Deserialize(saved, ConfigJsonContext.Default.Config)!.BooruTileInfo);
        }
    }

    // ---- shortcuts ------------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> Platforms() => Enum.GetValues<ShortcutPlatform>().Select(platform => new object[] { platform });

    [Theory]
    [MemberData(nameof(Platforms))]
    public void TheMediaTileSizeKeysRunInTheBooruContextOnEveryPlatformWhateverTheLayoutTypes(ShortcutPlatform platform)
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
        KeyModifiers primary = platform == ShortcutPlatform.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;
        KeyEventArgs Key_(Key key, string? symbol) => new() { Key = key, KeyModifiers = primary, KeySymbol = symbol };
        // The number pad keys work on every layout; the digit row's 0 matches on the key, whatever character the layout types (AZERTY types "à").
        foreach (string context in new[] { "booru", "media", "tagging" })
        {
            Assert.True(bindings.Matches(Key_(Avalonia.Input.Key.Add, "+"), "media.tile-size.larger", context), context);
            Assert.True(bindings.Matches(Key_(Avalonia.Input.Key.Subtract, "-"), "media.tile-size.smaller", context), context);
            foreach (string? symbol in new string?[] { "0", "à", null })
                Assert.True(bindings.Matches(Key_(Avalonia.Input.Key.D0, symbol), "media.tile-size.reset", context), context + " " + symbol);
            Assert.True(bindings.Matches(Key_(Avalonia.Input.Key.NumPad0, "0"), "media.tile-size.reset", context), context);
        }
        foreach (string id in new[] { "media.tile-size.larger", "media.tile-size.smaller", "media.tile-size.reset" })
            Assert.Contains("booru", CommandCatalog.Get(id).ExecutionContexts);
    }

    [Fact]
    public void NoOtherCommandOfTheBooruContextTakesTheTileSizeGestures()
    {
        // Same gesture, another command that also runs in "booru": that would make the keys ambiguous on the page.
        string[] sizeCommands = { "media.tile-size.larger", "media.tile-size.smaller", "media.tile-size.reset" };
        foreach (ShortcutPlatform platform in Enum.GetValues<ShortcutPlatform>())
        {
            EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
            foreach (string size in sizeCommands)
                foreach (ShortcutGesture gesture in bindings.For(size))
                    foreach (CommandDefinition other in CommandCatalog.All.Where(c => c.IsImplemented && !sizeCommands.Contains(c.Id) && c.ExecutionContexts.Contains("booru")))
                        Assert.DoesNotContain(bindings.For(other.Id), candidate => candidate.Equals(gesture));
        }
    }

    // ---- a real view -------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(2560, 1440, true, 680)]
    [InlineData(2560, 1440, false, 680)]
    [InlineData(1920, 1040, true, 360)]
    [InlineData(1920, 1040, false, 360)]
    [InlineData(1380, 1040, true, 360)]
    [InlineData(1380, 1040, false, 360)]
    public void FullResultPagesRespectSmallMediumAndLargeTileSizes(int width, int height, bool details, int sidebarWidth) =>
        WithFullGrid(width, details, MediaTileSize.Medium, (page, window, _, _) =>
        {
            Assert.Equal(details, page.View.MediaSidebarForTests.IsEffectivelyVisible);
            var measured = new Dictionary<MediaTileSize, (int Columns, double Edge)>();
            foreach (MediaTileSize size in new[] { MediaTileSize.Small, MediaTileSize.Medium, MediaTileSize.Large })
            {
                page.View.ChooseTileSize(size);
                ContextGestures.Settle(window);
                BooruTilePanel panel = Assert.IsType<BooruTilePanel>(page.View.TilePanel);
                Assert.Equal(BooruTileMetrics.CellWidth(size), panel.MinimumColumnWidth);
                Rect[][] rows = panel.Children.Select(tile => tile.Bounds).GroupBy(tile => tile.Top)
                    .Select(row => row.ToArray()).ToArray();
                int expectedColumns = BooruTileMetrics.Columns(panel.Bounds.Width, BooruTileMetrics.CellWidth(size));
                Assert.Equal(expectedColumns, panel.MeasuredColumns);
                Assert.Equal(expectedColumns, rows[0].Length);
                Assert.InRange(rows[0][^1].Right, panel.Bounds.Width - 1, panel.Bounds.Width + 1);
                double edge = rows[0][0].Width;
                Assert.True(edge >= BooruTileMetrics.CellWidth(size) - 1);
                foreach (Rect[] row in rows)
                {
                    for (int column = 0; column < row.Length; column++)
                    {
                        Rect tile = row[column];
                        Assert.InRange(tile.Width - edge, -1, 1);
                        Assert.InRange(tile.Width - tile.Height, -1, 1);
                        Assert.InRange(tile.Left - rows[0][column].Left, -1, 1);
                    }
                }
                measured[size] = (expectedColumns, edge);
            }
            Assert.True(measured[MediaTileSize.Small].Columns > measured[MediaTileSize.Medium].Columns);
            Assert.True(measured[MediaTileSize.Medium].Columns > measured[MediaTileSize.Large].Columns);
            Assert.True(measured[MediaTileSize.Small].Edge < measured[MediaTileSize.Medium].Edge);
            Assert.True(measured[MediaTileSize.Medium].Edge < measured[MediaTileSize.Large].Edge);
        }, height, sidebarWidth);

    [Fact]
    public void ViewFlyoutTileSizeImmediatelyChangesColumnsAndTileSizeAt2560x1440() =>
        WithFullGrid(2560, details: true, MediaTileSize.Medium, (page, window, _, _) =>
        {
            Assert.True(page.View.MediaSidebarForTests.IsEffectivelyVisible);
            List<MediaTileSize> saved = [];
            page.View.SaveTileSize = saved.Add;
            Button trigger = SidePanelDesignTests.ById<Button>(page, "BooruViewButton");
            Flyout flyout = Assert.IsType<Flyout>(trigger.Flyout);

            (int mediumColumns, double mediumEdge) = MeasureGrid();
            Assert.NotEqual(5, mediumColumns);

            ContextGestures.Click(trigger);
            ContextGestures.Settle(window);
            Assert.True(flyout.IsOpen);

            ClickSize("booru.tiles.small");
            (int smallColumns, double smallEdge) = MeasureGrid();
            Assert.Equal(MediaTileSize.Small, page.View.TileSize);
            Assert.True(smallColumns > mediumColumns);
            Assert.True(smallEdge < mediumEdge);

            ClickSize("booru.tiles.large");
            (int largeColumns, double largeEdge) = MeasureGrid();
            Assert.Equal(MediaTileSize.Large, page.View.TileSize);
            Assert.True(largeColumns < mediumColumns);
            Assert.True(largeEdge > mediumEdge);

            ClickSize("booru.tiles.medium");
            (int restoredColumns, double restoredEdge) = MeasureGrid();
            Assert.Equal(MediaTileSize.Medium, page.View.TileSize);
            Assert.Equal(mediumColumns, restoredColumns);
            Assert.InRange(restoredEdge - mediumEdge, -1, 1);
            Assert.Equal(new[] { MediaTileSize.Small, MediaTileSize.Large, MediaTileSize.Medium }, saved);
            flyout.Hide();

            void ClickSize(string id)
            {
                ToggleButton choice = Assert.Single(
                    Assert.IsAssignableFrom<Control>(flyout.Content).GetVisualDescendants().OfType<ToggleButton>(),
                    control => AutomationProperties.GetAutomationId(control) == id);
                ContextGestures.Click(choice);
                ContextGestures.Settle(window);
                Assert.True(choice.IsChecked);
            }

            (int Columns, double Edge) MeasureGrid()
            {
                BooruTilePanel panel = Assert.IsType<BooruTilePanel>(page.View.TilePanel);
                Rect[][] rows = panel.Children.Select(tile => tile.Bounds).GroupBy(tile => tile.Top)
                    .Select(row => row.ToArray()).ToArray();
                Assert.True(rows.Length >= 2);
                Assert.InRange(rows[0][^1].Right, panel.Bounds.Width - 1, panel.Bounds.Width + 1);
                double edge = rows[0][0].Width;
                foreach (Rect[] row in rows)
                {
                    for (int column = 0; column < row.Length; column++)
                    {
                        Assert.InRange(row[column].Width - edge, -1, 1);
                        Assert.InRange(row[column].Width - row[column].Height, -1, 1);
                        Assert.InRange(row[column].Left - rows[0][column].Left, -1, 1);
                    }
                }
                return (rows[0].Length, edge);
            }
        }, height: 1440, sidebarWidth: 680, query: "black_cat no_humans");

    [Theory]
    [InlineData((int)MediaTileSize.Small)]
    [InlineData((int)MediaTileSize.Medium)]
    [InlineData((int)MediaTileSize.Large)]
    public void TheNarrowGridKeepsTheDetailsToggleAndLastResultReachable(int size) =>
        WithFullGrid(960, true, (MediaTileSize)size, (page, window, panel, scroll) =>
        {
            Assert.True(page.View.MediaSidebarForTests.IsEffectivelyVisible);
            var details = SidePanelDesignTests.ById<Button>(page, "BooruMediaToggle");
            ContextGestures.Click(details);
            ContextGestures.Settle(window);
            Assert.False(page.View.MediaSidebarForTests.IsEffectivelyVisible);
            ContextGestures.Click(details);
            ContextGestures.Settle(window);
            Assert.True(page.View.MediaSidebarForTests.IsEffectivelyVisible);

            Control last = panel.Children[^1];
            Assert.True(last.Focus());
            last.BringIntoView();
            ContextGestures.Settle(window);
            Assert.Equal(last, window.FocusManager!.GetFocusedElement());
            Assert.True(scroll.Offset.Y > 0);
            Assert.InRange(last.Bounds.Bottom - scroll.Offset.Y, 1, scroll.Viewport.Height + 1);
            Assert.Equal(0, scroll.Offset.X);
        });

    private static void WithFullGrid(int width, bool details, MediaTileSize size,
        Action<BooruPage, Window, BooruTilePanel, ScrollViewer> check, int height = 1040, int sidebarWidth = 360,
        string query = "landscape") => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruPostView[] posts = Enumerable.Range(101, 20)
            .Select(id => BooruUiFixtures.Post(id.ToString(), tags: [], preview: false)).ToArray();
        harness.Search.OnSearch = (queryText, number, _) => Task.FromResult(
            BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(queryText, number, true, posts)));
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = width, Height = height };
        try
        {
            window.Show();
            page.View.RestoreResultView(BooruResultView.Grid, size);
            page.View.ApplyMediaSidebarWidthForTests(sidebarWidth);
            page.View.RestoreMediaSidebar(details);
            page.ShowQuery(query);
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);

            BooruTilePanel panel = Assert.IsType<BooruTilePanel>(page.View.TilePanel);
            Assert.Equal(20, panel.Children.Count);
            ScrollViewer scroll = SidePanelDesignTests.ById<ScrollViewer>(page, "BooruResultScroll");
            check(page, window, panel, scroll);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(1280)]
    [InlineData(1600)]
    [InlineData(1920)]
    [InlineData(3440)]
    public void TwentyTilesFillTheGridWidthWithAndWithoutDetails(int width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruPostView[] posts = Enumerable.Range(101, 20)
            .Select(id => BooruUiFixtures.Post(id.ToString(), tags: [], preview: false)).ToArray();
        harness.Search.OnSearch = (query, number, _) => Task.FromResult(
            BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, number, true, posts)));
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = width, Height = 720 };
        try
        {
            window.Show();
            page.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Small);
            page.View.RestoreMediaSidebar(false);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);

            BooruTilePanel panel = Assert.IsType<BooruTilePanel>(page.View.TilePanel);
            ScrollViewer viewport = SidePanelDesignTests.ById<ScrollViewer>(page, "BooruResultScroll");
            double fullWidth = CheckGrid(details: false);

            page.View.ApplyMediaSidebarWidthForTests(650);
            page.View.RestoreMediaSidebar(true);
            double narrowWidth = CheckGrid(details: true);
            Assert.True(narrowWidth < fullWidth);

            page.View.ApplyMediaSidebarWidthForTests(360);
            double splitWidth = CheckGrid(details: true);
            Assert.InRange(splitWidth, narrowWidth + 1, fullWidth - 1);

            page.View.RestoreMediaSidebar(false);
            Assert.InRange(CheckGrid(details: false), fullWidth - 1, fullWidth + 1);

            double CheckGrid(bool details)
            {
                ContextGestures.Settle(window);
                Assert.Equal(details, page.View.MediaSidebarForTests.IsEffectivelyVisible);
                Assert.Same(panel, page.View.TilePanel);
                Assert.True(panel.IsMeasureValid && panel.IsArrangeValid);
                Assert.Equal(20, panel.Children.Count);
                Assert.InRange(panel.Bounds.Width - viewport.Viewport.Width, -1, 1);

                Rect[][] rows = panel.Children.Select(tile => tile.Bounds).GroupBy(bounds => bounds.Y)
                    .Select(row => row.ToArray()).ToArray();
                int columns = BooruTileMetrics.Columns(viewport.Viewport.Width, panel.MinimumColumnWidth);
                int expectedRows = (20 + columns - 1) / columns;
                Assert.Equal(columns, panel.MeasuredColumns);
                Assert.Equal(expectedRows, rows.Length);
                double expectedEdge = rows[0][0].Width;
                for (int rowIndex = 0; rowIndex < rows.Length; rowIndex++)
                {
                    Rect[] row = rows[rowIndex];
                    bool fullRow = rowIndex < rows.Length - 1 || 20 % columns == 0;
                    Assert.Equal(fullRow ? columns : 20 % columns, row.Length);
                    Assert.InRange(row[0].Left, 0, 1);
                    if (fullRow) Assert.InRange(row[^1].Right - panel.Bounds.Width, -1, 1);
                    for (int column = 0; column < row.Length; column++)
                    {
                        Rect tile = row[column];
                        Assert.True(tile.Width >= panel.MinimumColumnWidth - 1);
                        Assert.InRange(tile.Width - tile.Height, -1, 1);
                        Assert.InRange(tile.Width - expectedEdge, -1, 1);
                        Assert.InRange(tile.Left - rows[0][column].Left, -1, 1);
                        if (column > 0) Assert.InRange(tile.Left - row[column - 1].Right, 7, 9);
                    }
                }
                Assert.InRange(rows[^1][0].Bottom - panel.DesiredSize.Height, -1, 1);
                return panel.Bounds.Width;
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TileArrowsCrossRowsAndStopAtThePageEdges() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 2, perPage: 20);
        using BooruPage page = new(harness.Services);
        Window window = new() { Content = page, Width = 1280, Height = 720 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            page.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
            page.ShowQuery("cat");
            BooruComponentDispatcher.Wait(page.Model.Search.SubmitAsync());
            ContextGestures.Settle(window);

            BooruTilePanel panel = Assert.IsType<BooruTilePanel>(page.View.TilePanel);
            Control[] tiles = panel.Children.ToArray();
            int rowStart = Array.FindIndex(tiles, tile => tile.Bounds.Top > tiles[0].Bounds.Top);
            Assert.InRange(rowStart, 2, tiles.Length - 1);
            Assert.True(tiles[rowStart - 1].Focus());
            Press(PhysicalKey.ArrowRight, rowStart);
            Press(PhysicalKey.ArrowLeft, rowStart - 1);

            Press(PhysicalKey.Home, 0);
            Press(PhysicalKey.ArrowLeft, 0);
            Press(PhysicalKey.End, tiles.Length - 1);
            Press(PhysicalKey.ArrowRight, tiles.Length - 1);
            Assert.Single(harness.Search.Searches);

            void Press(PhysicalKey key, int index)
            {
                GridRowNavigationAssertions.Press(window, key);
                Assert.Same(tiles[index], window.FocusManager!.GetFocusedElement());
                Assert.True(PopupContentAssertions.VisibleBounds(tiles[index], window).Height > 0);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TheTileViewShowsTheHitsAsKeyboardTilesWithTheirChecksAndSaveButtonAndSavesTheChoices() => OnDispatcher(async () =>
    {
        BooruUiHarness harness = new();
        harness.Previews.OnPreview = _ => BooruUiFixtures.Png(1);
        harness.Serve(pages: 1, perPage: 3);
        harness.Queue.States["101"] = BooruLocalState.Loaded;
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.ShowInMedia = (_, _) => Task.FromResult(true);
        List<BooruResultView> savedViews = new();
        List<MediaTileSize> savedSizes = new();
        view.SaveResultView = savedViews.Add;
        view.SaveTileSize = savedSizes.Add;

        // Restoring does not save; the list is the default until the profile says otherwise.
        Assert.Equal(BooruResultView.List, view.ResultView);
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Small);
        Assert.Empty(savedViews);
        Assert.Empty(savedSizes);

        await BooruTestSupport.SearchAsync(model.Search, "cat");
        await BooruTestSupport.WaitAsync(() => view.TilePanel is { Children.Count: 3 } tilePanel
            && tilePanel.Children.OfType<Border>().Any(tile => tile.Name == "BooruResult:101" && Local(tile).IsVisible),
            "three result tiles and the local mark for post 101");
        BooruTilePanel panel = view.TilePanel!;
        Assert.Equal(168, panel.MinimumColumnWidth);
        Assert.Equal(AutomationControlType.List, AutomationProperties.GetControlTypeOverride(panel));
        List<Border> tiles = panel.Children.OfType<Border>().ToList();
        Assert.Equal(new[] { "BooruResult:101", "BooruResult:102", "BooruResult:103" }, tiles.Select(tile => tile.Name));
        Assert.Equal(new[] { 1, 2, 3 }, tiles.Select(AutomationProperties.GetPositionInSet));
        foreach (Border tile in tiles)
        {
            Assert.True(tile.Focusable);
            Assert.True(tile.IsTabStop);
            string id = tile.Name![^3..];
            // Both overlay controls stay mounted and retain their accessible identifiers.
            Assert.Single(tile.GetLogicalDescendants().OfType<CheckBox>(), box => box.Name == "BooruSelect:" + id);
            Button save = Assert.Single(tile.GetLogicalDescendants().OfType<Button>(), button => button.Name == BooruWorkbenchView.LoadPrefix + id);
            Assert.True(save.IsEffectivelyVisible || !tile.IsEffectivelyVisible);
            Assert.Equal(id != "101", save.IsEnabled);
            Assert.Equal(save.Name, AutomationProperties.GetAutomationId(save));
            Assert.True(tile.GetLogicalDescendants().OfType<CheckBox>().Single(box => box.Name == "BooruSelect:" + id).IsVisible);
            // MV2: the media page's tile look (no card, quiet actions) with the unchanged control names.
            Assert.True(tile.Classes.Contains("booru-tile"));
            Assert.False(tile.Classes.Contains("workspace-card"));
            Assert.False(tile.Classes.Contains("booru-tile-selected"));
            Assert.Equal(default(Thickness), tile.Padding);
            Assert.Single(tile.GetLogicalDescendants().OfType<Control>(), control => control.Name == "BooruViewerActions:" + id && control.Classes.Contains("booru-tile-actions"));
            Assert.False(tile.GetLogicalDescendants().OfType<Border>().Single(border => border.Name == "BooruTileBar:" + id).IsVisible);
            Assert.Contains(tile.GetLogicalDescendants().OfType<TextBlock>(), text => text.Name == "BooruTileLine:" + id && !text.Text!.Contains('#'));
        }

        Assert.True(Local(tiles[0]).IsVisible);
        Border savedLabel = Local(tiles[0]);
        Assert.False(savedLabel.IsHitTestVisible);
        Assert.Equal(default(Thickness), savedLabel.BorderThickness);
        Assert.Equal("✓ " + Texts.T("booru.panel.saved"), Assert.IsType<TextBlock>(savedLabel.Child).Text);
        Assert.False(Local(tiles[1]).IsVisible);

        // An arrow key on a tile is handled there (the move itself needs a window).
        KeyEventArgs right = Press(Key.Right, tiles[0]);
        tiles[0].RaiseEvent(right);
        Assert.True(right.Handled);
        KeyEventArgs left = Press(Key.Left, tiles[0].GetLogicalDescendants().OfType<TextBlock>().First());
        tiles[0].GetLogicalDescendants().OfType<TextBlock>().First().RaiseEvent(left);
        Assert.False(left.Handled, "a key of a part inside the tile is not the tile's");

        // The size: one step is shown at once and saved once; the same size again changes nothing.
        Assert.True(view.ChooseTileSize(MediaTileSize.Large));
        Assert.False(view.ChooseTileSize(MediaTileSize.Large));
        Assert.Equal(new[] { MediaTileSize.Large }, savedSizes);
        Assert.Equal(256, view.TilePanel!.MinimumColumnWidth);
        Assert.Equal(3, view.TilePanel.Children.Count);

        // Ctrl+Plus over the tiles steps the size (the media page's command, here in the booru context): Large is the end, Ctrl+0 is Medium.
        KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        KeyEventArgs reset = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.NumPad0, KeyModifiers = primary, Source = view.TilePanel.Children[0] };
        view.TilePanel.Children[0].RaiseEvent(reset);
        Assert.True(reset.Handled);
        Assert.Equal(MediaTileSize.Medium, view.TileSize);
        Assert.Equal(new[] { MediaTileSize.Large, MediaTileSize.Medium }, savedSizes);

        // Back to the list: the cards of the list again, saved once, and the tile panel is gone.
        view.SetResultView(BooruResultView.List, save: true);
        Assert.Equal(new[] { BooruResultView.List }, savedViews);
        Assert.Null(view.TilePanel);
        Assert.Equal(3, Cards(view).Count);
        view.SetResultView(BooruResultView.List, save: true);
        Assert.Single(savedViews);
    });

    [Fact]
    public void ASelectedHitShowsTheCheckAndTheBarAndStaysSelectedThroughTheCheckBox() => OnDispatcher(async () =>
    {
        BooruUiHarness harness = new();
        harness.Previews.OnPreview = _ => BooruUiFixtures.Png(1);
        harness.Serve(pages: 1, perPage: 2);
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
        await BooruTestSupport.SearchAsync(model.Search, "cat");
        await BooruTestSupport.WaitAsync(() => view.TilePanel?.Children.Count == 2, "the tiles");

        Border tile = view.TilePanel!.Children.OfType<Border>().First(border => border.Name == "BooruResult:101");
        CheckBox box = tile.GetLogicalDescendants().OfType<CheckBox>().Single(b => b.Name == "BooruSelect:101");
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => view.TilePanel?.Children.OfType<Border>().FirstOrDefault(b => b.Name == "BooruResult:101")?.Classes.Contains("booru-tile-selected") == true, "the selected tile");

        Assert.Same(tile, view.TilePanel!.Children.OfType<Border>().First(border => border.Name == "BooruResult:101"));
        Assert.True(tile.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == "BooruTileBar:101").IsVisible);
        Assert.True(tile.GetLogicalDescendants().OfType<CheckBox>().Single(b => b.Name == "BooruSelect:101").IsChecked);
        Border other = view.TilePanel.Children.OfType<Border>().First(border => border.Name == "BooruResult:102");
        Assert.False(other.Classes.Contains("booru-tile-selected"));
        Assert.False(other.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == "BooruTileBar:102").IsVisible);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void TheTileEdgeAndSelectionBarAreConstantAcrossSizes(int index)
    {
        MediaTileSize size = (MediaTileSize)index;
        double cell = BooruTileMetrics.CellWidth(size);
        Assert.Equal(cell, BooruTileMetrics.PictureSize(size) + 2 * BooruTileMetrics.Border);
        Assert.Equal(3, BooruTileMetrics.SelectionBar);
    }

    [Fact]
    public void TheTileStyleReservesAnEdgeForHoverFocusAndSelection()
    {
        string styles = File.ReadAllText(Path.Combine(RepoRoot(), "Desktop", "WorkspaceStyles.axaml"));
        Assert.Contains("Selector=\"Border.booru-tile\"", styles);
        Assert.Contains("Selector=\"Border.booru-tile:pointerover, Border.booru-tile:focus-within\"", styles);
        Assert.Contains("Selector=\"Border.booru-tile WrapPanel.booru-tile-actions > Button", styles);
        Assert.Contains("Border.booru-tile.booru-tile-selected", styles);
    }

    [Fact]
    public void ListThumbnailsOnlyScaleDown()
    {
        string view = File.ReadAllText(Path.Combine(RepoRoot(), "Desktop/Views/Booru/BooruWorkbenchView.cs"));
        Assert.Contains("Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly", view);
    }

    [Theory]
    [InlineData(480, 240, true, 376, 188)]
    [InlineData(480, 240, false, 188, 94)]
    [InlineData(240, 480, true, 188, 376)]
    [InlineData(2400, 240, true, 376, 38)]
    [InlineData(40, 20, true, 40, 20)]
    public void TheDecodedPreviewTargetsTheSlotAndBoundsPanoramas(int width, int height, bool crop, int expectedWidth, int expectedHeight) =>
        Assert.Equal(new PixelSize(expectedWidth, expectedHeight),
            BooruWorkbenchView.ThumbnailDecodeSize(new PixelSize(width, height), 188, crop));

    [Fact]
    public void HoverAndKeyboardFocusRevealTheCaptionWithStableBoundsButPointerSelectionDoesNot() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 6);
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
        Window window = new() { Content = view, Width = 900, Height = 750 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
            BooruComponentDispatcher.WaitUntil(() => view.TilePanel?.Children.Count == 6, "the six Booru tiles");
            window.UpdateLayout();
            BooruTilePanel panel = view.TilePanel!;
            Control[] tiles = panel.Children.ToArray();
            Control first = tiles[0];
            Rect[] bounds = tiles.Select(tile => tile.Bounds).ToArray();
            Border slot = Find<Border>(first, "BooruPreviewFrame:101");
            Border caption = Find<Border>(first, "BooruTileCaption:101");
            Button save = Find<Button>(first, BooruWorkbenchView.LoadPrefix + "101");
            CheckBox select = Find<CheckBox>(first, "BooruSelect:101");
            Assert.Equal(0, caption.Opacity);
            Assert.Equal(0, save.Opacity);
            Assert.False(select.IsHitTestVisible);

            Move(slot.TranslatePoint(new Point(slot.Bounds.Width / 2, slot.Bounds.Height / 2), window)!.Value);
            Assert.True(first.IsPointerOver);
            Assert.Equal(1, caption.Opacity);
            Assert.Equal(1, save.Opacity);
            Assert.True(select.IsHitTestVisible);
            Rect slotBounds = InTile(slot);
            Assert.True(slotBounds.Contains(InTile(caption)));
            Assert.True(slotBounds.Contains(InTile(save)));
            Assert.True(slotBounds.Contains(InTile(select)));
            Assert.True(InTile(select).Left >= InTile(save).Right);
            Assert.True(InTile(select).Center.X > slotBounds.Center.X && InTile(select).Center.Y < slotBounds.Center.Y);
            Assert.Equal(bounds, panel.Children.Select(tile => tile.Bounds).ToArray());

            Move(new Point(1, 1));
            Assert.False(first.IsPointerOver);
            Assert.Equal(0, caption.Opacity);
            Assert.Equal(0, save.Opacity);
            Point center = slot.TranslatePoint(new Point(slot.Bounds.Width / 2, slot.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            Move(new Point(1, 1));
            Assert.Equal("101", view.CursorPostId);
            Assert.Equal(0, caption.Opacity);

            Assert.True(tiles[1].Focus(NavigationMethod.Tab));
            Assert.True(first.Focus(NavigationMethod.Tab));
            Assert.Equal(1, caption.Opacity);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("102", view.CursorPostId);
            Assert.Equal(0, caption.Opacity);
            Assert.Equal(1, Find<Border>(tiles[1], "BooruTileCaption:102").Opacity);
            Assert.Equal(bounds, panel.Children.Select(tile => tile.Bounds).ToArray());

            List<BooruTileInfo> saved = [];
            view.SaveTileInfo = saved.Add;
            view.ChooseTileInfo(BooruTileInfo.Always);
            Assert.Equal(1, caption.Opacity);
            view.ChooseTileInfo(BooruTileInfo.Off);
            Assert.False(caption.IsVisible);
            Assert.Null(ToolTip.GetTip(first));
            Assert.Equal(new[] { BooruTileInfo.Always, BooruTileInfo.Off }, saved);
            window.UpdateLayout();
            Assert.Same(panel, view.TilePanel);
            Assert.Equal(tiles, panel.Children.ToArray());
            Assert.Equal(bounds, panel.Children.Select(tile => tile.Bounds).ToArray());

            Rect InTile(Control control) => new(control.TranslatePoint(default, first)!.Value, control.Bounds.Size);
            void Move(Point point)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                window.MouseMove(point, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void CropFillsTheSlotAndLetterboxKeepsTheWholePicture(bool crop, bool smallSource) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 1);
        byte[] imageBytes = StripedPreview(smallSource ? 120 : 512);
        harness.Previews.OnPreview = _ => imageBytes;
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium,
            crop ? BooruTileFit.Crop : BooruTileFit.Letterbox, BooruTileInfo.Off);
        Window window = new() { Content = view, Width = 900, Height = 750 };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
            Image? preview = null;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                preview = view.TilePanel?.GetVisualDescendants().OfType<Image>().SingleOrDefault(image =>
                    AutomationProperties.GetAutomationId(image) == "BooruPreview:101" && image.Source is Bitmap);
                return preview is not null;
            }, "the ready grid thumbnail");
            Border tile = Assert.IsAssignableFrom<Border>(Assert.Single(view.TilePanel!.Children));
            Border slot = Find<Border>(tile, "BooruPreviewFrame:101");
            Assert.InRange(tile.Bounds.Width - tile.Bounds.Height, -1, 1);
            Assert.InRange(slot.Bounds.Width - slot.Bounds.Height, -1, 1);
            Assert.InRange(slot.Bounds.Width - (tile.Bounds.Width - tile.BorderThickness.Left - tile.BorderThickness.Right), -1, 1);
            int edge = (int)Math.Ceiling(Math.Max(slot.Bounds.Width, slot.Bounds.Height) * window.RenderScaling);
            Assert.InRange(edge, 120, 256);
            PixelSize decoded = smallSource ? new(120, 60) : new(crop ? 2 * edge : edge, crop ? edge : (edge + 1) / 2);
            Assert.Equal(decoded, Assert.IsAssignableFrom<Bitmap>(preview!.Source).PixelSize);
            using WriteableBitmap rendered = Assert.IsType<WriteableBitmap>(window.CaptureRenderedFrame());
            using MemoryStream png = new();
            rendered.Save(png, PngBitmapEncoderOptions.Default);
            png.Position = 0;
            using SKBitmap pixels = SKBitmap.Decode(png);
            Assert.Equal(crop ? SKColors.Cyan : SKColors.Red, Pixel(0.06, 0.5));
            Assert.Equal(crop ? SKColors.Green : SKColors.Red, Pixel(0.94, 0.5));
            if (crop) Assert.Equal(SKColors.Cyan, Pixel(0.06, 0.06));
            else Assert.NotEqual(SKColors.Red, Pixel(0.06, 0.06));

            SKColor Pixel(double x, double y)
            {
                Point point = slot.TranslatePoint(new Point(x * slot.Bounds.Width, y * slot.Bounds.Height), window)!.Value;
                return pixels.GetPixel((int)(point.X * window.RenderScaling), (int)(point.Y * window.RenderScaling));
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData((int)MediaTileSize.Medium)]
    [InlineData((int)MediaTileSize.Small)]
    public void StretchedTileThumbnailsFollowTheFrameAndScalingWithinThePixelBudget(int size) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruPostView[] posts = Enumerable.Range(101, 20)
            .Select(id => BooruUiFixtures.Post(id.ToString(), tags: [], preview: id is 101 or 120)).ToArray();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, posts)));
        using SKBitmap source = new(1024, 1024);
        source.Erase(SKColors.Cyan);
        using SKImage image = SKImage.FromBitmap(source);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        byte[] bytes = png.ToArray();
        harness.Previews.OnPreview = _ => bytes;
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreMediaSidebar(false);
        view.RestoreResultView(BooruResultView.Grid, (MediaTileSize)size);
        Config.MediaDecoderOptions prior = Config.MediaDecoderOptions.Current;
        Window window = new() { Content = view, Width = 1280, Height = 750 };
        try
        {
            Config.MediaDecoderOptions.Configure(prior with { ActivePreviewMiB = 32 });
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
            BooruComponentDispatcher.WaitUntil(() => view.TilePanel?.Children.Count == 20, "the full grid");
            BooruTilePanel panel = view.TilePanel!;
            Border first = Find<Border>(panel, "BooruPreviewFrame:101");
            Border last = Find<Border>(panel, "BooruPreviewFrame:120");

            WaitForThumbnail(first);
            last.BringIntoView();
            ContextGestures.Settle(window);
            int originalEdge = WaitForThumbnail(last);
            double chromeWidth = window.ClientSize.Width - panel.Bounds.Width;
            double stretchedPanelWidth = 4 * (panel.MinimumColumnWidth + BooruTileMetrics.Spacing) - 16;
            double stretchedWindowWidth = stretchedPanelWidth + chromeWidth;
            BooruReviewTestPlatform.Resize(window, stretchedWindowWidth);
            ContextGestures.Settle(window);
            int stretchedEdge = WaitForThumbnail(last);
            Assert.Equal(3, panel.MeasuredColumns);
            Assert.Equal(7, panel.MeasuredRows);
            Assert.True(stretchedEdge > originalEdge);
            Assert.InRange(Math.Abs(stretchedEdge - WaitForThumbnail(first)), 0, 1);
            Assert.True(stretchedEdge > BooruTileMetrics.PictureSize(MediaTileSize.Medium));

            const int scale = 3;
            window.SetRenderScaling(scale);
            BooruReviewTestPlatform.Resize(window, stretchedWindowWidth);
            ContextGestures.Settle(window);
            Assert.Equal(scale, window.RenderScaling);
            const int budgetEdge = 457; // floor(sqrt(32 MiB / (20 tiles * 8 bytes per crop slot pixel)))
            Assert.True(Math.Max(last.Bounds.Width, last.Bounds.Height) * window.RenderScaling > budgetEdge);
            Assert.Equal(budgetEdge, WaitForThumbnail(last, budgetEdge));
            Assert.Same(panel, view.TilePanel);
            Assert.Equal(2, harness.Previews.Requests);
            Assert.Single(harness.Search.Searches);
        }
        finally
        {
            window.Close();
            Config.MediaDecoderOptions.Configure(prior);
        }

        int WaitForThumbnail(Border frame, int budgetEdge = int.MaxValue)
        {
            int expected = 0;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                expected = (int)Math.Min(Math.Ceiling(Math.Max(frame.Bounds.Width, frame.Bounds.Height) * window.RenderScaling), budgetEdge);
                return frame.GetVisualDescendants().OfType<Image>()
                    .Any(preview => preview.Source is Bitmap bitmap && bitmap.PixelSize == new PixelSize(expected, expected));
            }, $"the fitted thumbnail for {frame.Name}");
            return expected;
        }
    });

    private static byte[] StripedPreview(int width)
    {
        int height = width / 2;
        using SKBitmap bitmap = new(width, height);
        using SKCanvas canvas = new(bitmap);
        using SKPaint paint = new();
        canvas.Clear(SKColors.Red);
        paint.Color = SKColors.Cyan;
        canvas.DrawRect(width * 0.2f, 0, width * 0.3f, height, paint);
        paint.Color = SKColors.Green;
        canvas.DrawRect(width * 0.5f, 0, width * 0.3f, height, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static string RepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null && !File.Exists(Path.Combine(directory, "MeowChan.csproj"))) directory = Path.GetDirectoryName(directory);
        return directory ?? throw new DirectoryNotFoundException("repository root");
    }

    private static Border Local(Border tile) => tile.GetLogicalDescendants().OfType<Border>().Single(border => border.Name?.StartsWith("BooruResultLocal:", StringComparison.Ordinal) == true);

    private static List<Border> Cards(BooruWorkbenchView view) =>
        ((StackPanel)typeof(BooruWorkbenchView).GetField("_results", Private)!.GetValue(view)!).Children.OfType<Border>().ToList();

    private static void OnDispatcher(Func<Task> test) =>
        BooruComponentDispatcher.Run(test, timeout: TimeSpan.FromSeconds(10));
}
