using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruGalleryHitsDockTests
{
    [Theory]
    [InlineData(240, 2)]
    [InlineData(360, 4)]
    [InlineData(480, 5)]
    public void TilesAreSquareAndFillTheInsetWidth(int width, int columns)
    {
        var plan = BooruGalleryHitsDockPlan.ForWidth(width, BooruGalleryDockView.Tiles);
        Assert.Equal(columns, plan.Columns);
        Assert.Equal(plan.CellWidth, plan.CellHeight);
        Assert.Equal(width - 8, plan.Left(columns - 1) + plan.CellWidth, 8);
    }

    [Fact]
    public void TheWindowAddsTwoRowsOnEachSideAndUsesTheActivePreviewBudget()
    {
        var plan = BooruGalleryHitsDockPlan.ForWidth(360, BooruGalleryDockView.Tiles);
        var rows = plan.VisibleRows(5 * plan.RowStride, 2 * plan.RowStride, 200);
        Assert.Equal(new GalleryFilmstripPlan.TileRange(5, 6), rows);
        Assert.Equal(new GalleryFilmstripPlan.TileRange(12, 35), plan.Items(rows, 200, overscan: 2));
        Assert.Equal(new GalleryFilmstripPlan.TileRange(196, 198),
            plan.Items(plan.VisibleRows(plan.Top(196), 240, 199), 199, overscan: 0));

        GalleryFilmstripPlan.TileRange realized = new(0, 199);
        GalleryFilmstripPlan.TileRange visible = new(80, 110);
        var window = BooruGalleryHitsDockPlan.DecodeWindow(realized, visible, 256, 8 * 1048576);
        Assert.Equal(32, window.Count);
        Assert.True(window.Contains(visible.First));
        Assert.True(window.Contains(visible.Last));
        Assert.Equal(64, BooruGalleryHitsDockPlan.DecodeWindow(realized, visible, 256, 32 * 1048576).Count);
        Assert.Equal(5 * plan.RowStride, plan.RevealOffset(20, 6 * plan.RowStride, 240, 200));
        Assert.Equal(5 * plan.RowStride, plan.RevealOffset(20, 5 * plan.RowStride, 240, 200));
    }

    [Fact]
    public void HeightsPreserveSpaceForDetailsAndTheMagnetOnlyCollapsesAnIntentionalResize()
    {
        Assert.Equal((240d, false), BooruGalleryHitsDockPlan.ClampHeight(240, 668));
        Assert.Equal((212d, false), BooruGalleryHitsDockPlan.ClampHeight(640, 420));
        Assert.Equal((128d, false), BooruGalleryHitsDockPlan.ClampHeight(240, 336));
        Assert.Equal((36d, true), BooruGalleryHitsDockPlan.ClampHeight(240, 335));
        Assert.Equal((640d, false), BooruGalleryHitsDockPlan.ClampHeight(1000, 1200));
        Assert.Equal((128d, true), BooruGalleryHitsDockPlan.Snap(100, 668));
        Assert.Equal((128d, false), BooruGalleryHitsDockPlan.Snap(116, 668));
        Assert.Equal((36d, false), BooruGalleryHitsDockPlan.Snap(100, 335));
    }

    [Fact]
    public void SettingsRoundTripAndLegacySettingsGetTheDefaults()
    {
        Assert.Equal((240, 128, 640),
            (Config.BooruGalleryDockHeightDefault, Config.BooruGalleryDockHeightMinimum, Config.BooruGalleryDockHeightMaximum));
        Config legacy = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal((240, true, BooruGalleryDockView.Tiles), Read(legacy));

        foreach ((int height, bool open, BooruGalleryDockView view) in new[]
        {
            (128, false, BooruGalleryDockView.List),
            (432, false, BooruGalleryDockView.List),
            (640, true, BooruGalleryDockView.Tiles),
        })
        {
            using TempDirectory directory = new();
            Config config = new()
            {
                DownloadPath = Path.Combine(directory.Path, "media"),
                BooruGalleryDockHeight = height,
                BooruGalleryDockOpen = open,
                BooruGalleryDockView = view,
            };
            config.Validate();
            Assert.Equal(Read(config), Read(config.Clone()));

            Config copy = new();
            copy.CopyFrom(config);
            Assert.Equal(Read(config), Read(copy));

            Config settingsCopy = new();
            settingsCopy.CopySettingsFieldsFrom(config.Clone());
            Assert.Equal(Read(config), Read(settingsCopy));

            string json = JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config);
            Assert.Equal(Read(config), Read(JsonSerializer.Deserialize(json, ConfigJsonContext.Default.Config)!));

            config.SaveConfig(directory.Path);
            Config loaded = Config.LoadConfig(directory.Path);
            Assert.Equal(ProfileOrigin.ExistingValid, loaded.Origin);
            Assert.Null(loaded.LoadWarning);
            Assert.Equal(Read(config), Read(loaded));

            Assert.Equal(Read(config), Read(SettingsTransfer.CreatePortableSnapshot(config)));
            JsonObject exported = SettingsTransfer.Export(config, "1.2.0");
            Assert.Equal(height, exported[nameof(Config.BooruGalleryDockHeight)]!.GetValue<int>());
            Assert.Equal(open, exported[nameof(Config.BooruGalleryDockOpen)]!.GetValue<bool>());
            Assert.Equal(view.ToString(), exported[nameof(Config.BooruGalleryDockView)]!.GetValue<string>());

            SettingsImportResult imported = SettingsTransfer.TryImport(exported.ToJsonString());
            Assert.Equal(SettingsImportError.None, imported.Error);
            Assert.Equal(Read(config), Read(Assert.IsType<Config>(imported.Settings)));
        }

        foreach (int invalid in new[] { 127, 641, 0, -10, int.MinValue, int.MaxValue })
            Assert.Equal(nameof(Config.BooruGalleryDockHeight),
                Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruGalleryDockHeight = invalid }.Validate()).ParamName);
        Assert.Equal(nameof(Config.BooruGalleryDockView),
            Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruGalleryDockView = (BooruGalleryDockView)99 }.Validate()).ParamName);

        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruGalleryDockHeight":127}""").Error);
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruGalleryDockHeight":641}""").Error);
        Assert.Equal(SettingsImportError.InvalidJson,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruGalleryDockOpen":"yes"}""").Error);
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruGalleryDockView":"Unknown"}""").Error);
        Assert.Equal(SettingsImportError.InvalidJson,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruGalleryDockView":1}""").Error);
        Assert.Equal(SettingsImportError.InvalidJson,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruGalleryDockView":null}""").Error);

        static (int, bool, BooruGalleryDockView) Read(Config c) => (c.BooruGalleryDockHeight, c.BooruGalleryDockOpen, c.BooruGalleryDockView);
    }

    [Theory]
    [InlineData("340", 340, "false", false, "\"List\"", BooruGalleryDockView.List)]
    [InlineData("50", 128, "true", true, "\"list\"", BooruGalleryDockView.List)]
    [InlineData("10000", 640, "\"yes\"", true, "1", BooruGalleryDockView.List)]
    [InlineData("200.5", 240, "1", true, "\"Unknown\"", BooruGalleryDockView.Tiles)]
    [InlineData("\"tall\"", 240, "null", true, "99", BooruGalleryDockView.Tiles)]
    [InlineData("null", 240, "{}", true, "null", BooruGalleryDockView.Tiles)]
    [InlineData("{}", 240, "[]", true, "{}", BooruGalleryDockView.Tiles)]
    public void LoadingRepairsOnlyTheBooruGalleryDockPreferences(
        string rawHeight, int expectedHeight,
        string rawOpen, bool expectedOpen,
        string rawView, BooruGalleryDockView expectedView)
    {
        using TempDirectory directory = new();
        new Config { DownloadPath = Path.Combine(directory.Path, "media"), MaxParallelDownloads = 7 }.SaveConfig(directory.Path);
        string path = Path.Combine(directory.Path, "settings.json");
        JsonObject document = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        document[nameof(Config.BooruGalleryDockHeight)] = JsonNode.Parse(rawHeight);
        document[nameof(Config.BooruGalleryDockOpen)] = JsonNode.Parse(rawOpen);
        document[nameof(Config.BooruGalleryDockView)] = JsonNode.Parse(rawView);
        File.WriteAllText(path, document.ToJsonString());

        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(ProfileOrigin.ExistingValid, loaded.Origin);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal((expectedHeight, expectedOpen, expectedView),
            (loaded.BooruGalleryDockHeight, loaded.BooruGalleryDockOpen, loaded.BooruGalleryDockView));
        Assert.Equal(7, loaded.MaxParallelDownloads);

        loaded.SaveConfig(directory.Path);
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(expectedHeight, saved.RootElement.GetProperty(nameof(Config.BooruGalleryDockHeight)).GetInt32());
        Assert.Equal(expectedOpen, saved.RootElement.GetProperty(nameof(Config.BooruGalleryDockOpen)).GetBoolean());
        Assert.Equal(expectedView.ToString(), saved.RootElement.GetProperty(nameof(Config.BooruGalleryDockView)).GetString());

        document.Remove(nameof(Config.BooruGalleryDockHeight));
        document.Remove(nameof(Config.BooruGalleryDockOpen));
        document.Remove(nameof(Config.BooruGalleryDockView));
        File.WriteAllText(path, document.ToJsonString());
        Config defaults = Config.LoadConfig(directory.Path);
        Assert.Equal((Config.BooruGalleryDockHeightDefault, true, BooruGalleryDockView.Tiles),
            (defaults.BooruGalleryDockHeight, defaults.BooruGalleryDockOpen, defaults.BooruGalleryDockView));
    }

    [Fact]
    public void ScrollRefreshPolicyAndCollapseKeepTheThumbnailWindowBounded() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        byte[] preview = BooruUiFixtures.Png(7);
        harness.Previews.OnPreview = _ => preview;
        harness.Serve(pages: 1, perPage: 1);
        using BooruWorkbenchModel model = new(harness.Services);
        await BooruTestSupport.SearchAsync(model.Search, "cat");
        await BooruTestSupport.SettleAsync(model.Search);

        // Stress the dock with a synthetic view beyond the provider's page limit.
        BooruSearchView page = model.Search.View with
        {
            Rows = [.. Enumerable.Range(1, 200).Select(index => new BooruResultRowView(
                BooruUiFixtures.Post(index.ToString()), Preview: BooruPreviewState.Ready, PreviewBytes: preview))]
        };
        Assert.Equal(200, page.VisibleRows.Length);
        BooruPreviewTreatment policy = BooruPreviewTreatment.Show;
        using BooruGalleryHitsDock dock = new() { Treatment = _ => policy, Width = 360, Height = 240 };
        Window window = new() { Content = dock, Width = 500, Height = 400 };
        window.Show();
        try
        {
            window.PlatformImpl!.Activated?.Invoke();
            dock.Configure(expanded: true, canExpand: true, BooruGalleryDockView.Tiles);
            dock.Present(page, "1");
            await BooruTestSupport.WaitAsync(() => dock.BitmapCount > 0, "the dock previews");
            Assert.InRange(dock.RealizedCount, 1, 24);
            Assert.InRange(dock.BitmapCount, 1, 64);
            int requests = harness.Previews.Requests;

            ScrollViewer scroll = Find<ScrollViewer>(dock, "BooruGalleryHitsScroll");
            Panel hitPanel = Find<Panel>(dock, "BooruGalleryHits");
            int columns = BooruGalleryHitsDockPlan.ForWidth(scroll.Viewport.Width, BooruGalleryDockView.Tiles).Columns;
            Assert.InRange(columns, 2, page.Rows.Length - 1);
            Assert.True(hitPanel.Focus());
            string? activated = null;
            dock.ActivatePost = post => activated = post;
            for (int step = 1; step <= columns; step++) GridRowNavigationAssertions.Press(window, PhysicalKey.ArrowRight);
            GridRowNavigationAssertions.Press(window, PhysicalKey.Enter);
            Assert.Equal(page.Rows[columns].Post.PostId, activated);
            GridRowNavigationAssertions.Press(window, PhysicalKey.ArrowLeft);
            GridRowNavigationAssertions.Press(window, PhysicalKey.Enter);
            Assert.Equal(page.Rows[columns - 1].Post.PostId, activated);
            dock.FollowCurrent();
            ContextGestures.Settle(window);
            Assert.Equal(0, scroll.Offset.Y);

            dock.Present(page, "120");
            dock.FollowCurrent();
            await BooruTestSupport.WaitAsync(() => scroll.Offset.Y > 0, "the dock following post 120");
            Vector offset = scroll.Offset;
            dock.Present(page with { Rows = page.Rows.SetItem(119, page.Rows[119] with { }) }, "120");
            window.UpdateLayout();
            Assert.Equal(offset, scroll.Offset);
            Assert.Equal(requests, harness.Previews.Requests);

            policy = BooruPreviewTreatment.Hide;
            dock.Present(page, "120");
            Assert.Equal(0, dock.BitmapCount);
            Assert.All(dock.GetVisualDescendants().OfType<Image>(), image => Assert.Null(image.Source));
            dock.Configure(expanded: false, canExpand: true, BooruGalleryDockView.Tiles);
            Assert.Equal(0, dock.RealizedCount);
            Assert.Equal(0, dock.BitmapCount);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DockKeyboardUsesTheGalleryCursorAndSelection() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"), BooruUiFixtures.Post("102"), BooruUiFixtures.Post("103"))));
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreResultView(BooruResultView.Gallery, MediaTileSize.Medium);
        view.RestoreMediaSidebar(true);
        Window window = new() { Content = view, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            window.PlatformImpl!.Activated?.Invoke();
            await BooruTestSupport.SearchAsync(model.Search, "cat");
            BooruGalleryHitsDock dock = Find<BooruGalleryHitsDock>(view, "BooruGalleryHitsDock");
            await BooruTestSupport.WaitAsync(() => dock.RealizedCount == 3, "the three gallery hits");

            Control hits = Find<Panel>(dock, "BooruGalleryHits");
            Assert.True(hits.Focus(NavigationMethod.Tab));
            Press(PhysicalKey.ArrowRight);
            Assert.Equal("101", view.Gallery.CurrentPostId);
            Press(PhysicalKey.Enter);
            Assert.Equal("102", view.Gallery.CurrentPostId);
            Assert.Contains(dock.GetVisualDescendants().OfType<Border>(),
                cell => AutomationProperties.GetName(cell) == Texts.T("booru.gallery.dock.current", Texts.T("booru.ui.post.title", "102")));
            Press(PhysicalKey.Space);
            Assert.True(view.Gallery.SelectBox.IsChecked);
            Press(PhysicalKey.Escape);
            Assert.Same(view.Gallery.Stage, window.FocusManager!.GetFocusedElement());

            ContextGestures.Click(Find<ToggleButton>(dock, "BooruGalleryHitsList"));
            Border third = Assert.Single(dock.GetVisualDescendants().OfType<Border>(),
                cell => AutomationProperties.GetAutomationId(cell) == "BooruGalleryHit:103");
            Assert.Equal(52, third.Bounds.Height);
            ContextGestures.DoubleClick(third);
            Assert.Equal("103", view.Gallery.CurrentPostId);
            Assert.False(view.Gallery.SelectBox.IsChecked);

            view.SetResultView(BooruResultView.Grid, save: false);
            window.UpdateLayout();
            Assert.False(dock.IsEffectivelyVisible);
            Assert.Equal(0, dock.RealizedCount);
        }
        finally { window.Close(); }

        void Press(PhysicalKey key)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    });

    private static T Find<T>(Control owner, string name) where T : Control =>
        Assert.Single(owner.GetVisualDescendants().OfType<T>(), control => control.Name == name);
}
