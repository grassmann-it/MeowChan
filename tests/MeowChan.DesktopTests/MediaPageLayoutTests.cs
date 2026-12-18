using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Tests.PersistenceCorruption;

namespace MeowChan.DesktopTests;

// MP5: the media page's layout. The value (MediaPageLayout), its presets, its saved text, the plan that turns it into visible blocks and the tile
// measures are pure; the profile's settings keep it and carry it through the settings export; the menu factory composes the entries as data. The page
// itself (columns, handle, realized tiles) is driven in the media-page smoke; here its source contracts are pinned (applying a layout never presents the grid).
[Collection("Localization")]
public sealed class MediaPageLayoutTests : IDisposable
{
    public MediaPageLayoutTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string Read(string relative, [CallerFilePath] string caller = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(caller)!, "../..", relative))).ReplaceLineEndings("\n");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CloneParsesTheFourMediaBaselinesTogetherAndStillCanonicalizesTheCopy(bool tagList)
    {
        string source = Read("Desktop/Config.cs");
        int start = source.IndexOf("public Config Clone()", StringComparison.Ordinal);
        int end = source.IndexOf("SettingsBaselineGalleryPlayback =", start, StringComparison.Ordinal);
        string clone = source[start..end];
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(clone, @"MediaPageLayout\.Parse\(").Count);
        Assert.Contains("MediaLayout = MediaLayout,", clone); // the canonicalizing setter remains separate

        Config config = new() { MediaBooruMode = tagList };
        config.MediaLayout = (MediaPageLayout.Standard with
        {
            TagListWidth = 399, TagListHeight = 377, PanelWidth = 391, TileGap = 9
        }).Format();
        var original = MediaPageLayout.Parse(config.MediaLayout, tagList);
        Config copy = config.Clone();
        Assert.Equal(config.MediaLayout, copy.MediaLayout);
        Assert.Equal((original.TagListWidth, original.TagListHeight, original.PanelWidth, original.TileGap),
            (copy.SettingsBaselineMediaTagListWidth, copy.SettingsBaselineMediaTagListHeight,
                copy.SettingsBaselineMediaPanelWidth, copy.SettingsBaselineMediaTileGap));

        config.MediaLayout = (original with { PanelWidth = 480 }).Format();
        Assert.Equal(original.PanelWidth, copy.SettingsBaselineMediaPanelWidth);
        Assert.Equal(480, config.Clone().SettingsBaselineMediaPanelWidth);
    }

    // ---- The value and its presets ----

    [Theory]
    [InlineData(960)]
    [InlineData(1380)]
    public void ARightPanelLeavesTheQueryAndSortRoomAndRecoversItsSavedWidth(int width)
    {
        MediaPageLayout layout = MediaPageLayout.Standard with { Panel = true, TagList = false, PanelWidth = 420 };
        var columns = MediaPanelColumns.ForSide(layout, width, true, stackedToolbar: true);
        Assert.True(columns.PanelShown);
        Assert.True(width - columns.PanelWidth - MediaPanelColumns.PanelChrome - 2 * MediaToolbarLayout.HorizontalMargin
            >= MediaToolbarLayout.NarrowestRowWidth);
        Assert.InRange(columns.PanelWidth, Config.MediaPanelWidthMinimum, 420);
        if (width == 1380) Assert.Equal(420, columns.PanelWidth);
    }

    [Fact]
    public void TheStandardLayoutIsTodaysPageAndTheWidthRangeIsASetting()
    {
        MediaPageLayout standard = MediaPageLayout.Standard;
        Assert.False(standard.TagList);
        Assert.Equal(MediaTagListSide.Left, standard.TagListSide);
        Assert.True(standard.FilterChips && standard.StatusLine);
        Assert.Equal(MediaTileCaption.Default, standard.Caption);
        Assert.False(standard.Caption.HasFlag(MediaTileCaption.Details));
        Assert.Equal(MediaTileSize.Medium, standard.TileSize);
        Assert.Equal((8, 0, 32), (standard.TileGap, Config.MediaTileGapMinimum, Config.MediaTileGapMaximum));
        Assert.Equal((256, 180, 480), (standard.TagListWidth, Config.MediaTagListWidthMinimum, Config.MediaTagListWidthMaximum));
        Assert.Equal(MediaPageLayout.Standard, MediaPageLayout.Reset);
    }

    [Fact]
    public void ThePresetsMakeTheBlockStatesTheBriefNames()
    {
        MediaPageLayout own = MediaPageLayout.Standard with { TagListWidth = 300, TagListSide = MediaTagListSide.Right, TileGap = 12 };
        // Standard: today's page; the user's own width and side stay.
        MediaPageLayout standard = MediaPageLayout.For(MediaLayoutPreset.Standard, own);
        Assert.Equal(MediaPageLayout.Standard with { TagListWidth = 300, TagListSide = MediaTagListSide.Right, TileGap = 12 }, standard);
        // Booru view: tag list on the left, compact tiles with the tag count, chips and status line on.
        MediaPageLayout booru = MediaPageLayout.For(MediaLayoutPreset.BooruView, own);
        Assert.True(booru.TagList && booru.FilterChips && booru.StatusLine);
        Assert.Equal(MediaTagListSide.Left, booru.TagListSide);
        Assert.Equal(300, booru.TagListWidth);
        Assert.Equal(12, booru.TileGap);
        Assert.Equal(MediaTileSize.Small, booru.TileSize);
        Assert.True(booru.Caption.HasFlag(MediaTileCaption.TagCount));
        Assert.False(booru.Caption.HasFlag(MediaTileCaption.Name));
        // Grid + media sidebar: everything above the tiles off, with the selected medium kept visible beside the grid.
        MediaPageLayout grid = MediaPageLayout.For(MediaLayoutPreset.GridWithSidebar, own with { Panel = false });
        Assert.False(grid.TagList || grid.FilterChips || grid.StatusLine);
        Assert.Equal(MediaTileCaption.None, grid.Caption);
        Assert.Equal(12, grid.TileGap);
        Assert.True(grid.Panel);
        Assert.Equal((MediaPanelSide.Right, MeowChan.Config.MediaPanelWidthDefault), (grid.PanelSide, grid.PanelWidth));
        // Reset takes the default width back too.
        Assert.Equal(256, MediaPageLayout.Reset.TagListWidth);
        Assert.NotEqual(own, MediaPageLayout.Reset);
    }

    [Fact]
    public void ALayoutKnowsWhichPresetItIs()
    {
        foreach (MediaLayoutPreset preset in Enum.GetValues<MediaLayoutPreset>())
        {
            MediaPageLayout layout = MediaPageLayout.For(preset, MediaPageLayout.Standard with { TagListWidth = 400 });
            Assert.Equal(preset, layout.MatchingPreset);
        }
        Assert.Equal(MediaLayoutPreset.Standard, MediaPageLayout.Standard.MatchingPreset);
        Assert.Null((MediaPageLayout.Standard with { FilterChips = false }).MatchingPreset);
        // The Standard preset preserves the user's panel preference; only the blocks that the preset owns are compared.
        Assert.Equal(MediaLayoutPreset.Standard, (MediaPageLayout.Standard with { Panel = false }).MatchingPreset);
        Assert.Equal(MediaLayoutPreset.Standard, (MediaPageLayout.Standard with { TileGap = 20 }).MatchingPreset); // presets preserve the person's gap
        Assert.Null((MediaPageLayout.For(MediaLayoutPreset.BooruView, MediaPageLayout.Standard) with { TileSize = MediaTileSize.Large }).MatchingPreset);
    }

    [Fact]
    public void TheWidthIsBroughtIntoItsRange()
    {
        Assert.Equal(180, (MediaPageLayout.Standard with { TagListWidth = 0 }).Normalized().TagListWidth);
        Assert.Equal(180, (MediaPageLayout.Standard with { TagListWidth = -50 }).Normalized().TagListWidth);
        Assert.Equal(480, (MediaPageLayout.Standard with { TagListWidth = int.MaxValue }).Normalized().TagListWidth);
        Assert.Equal(333, (MediaPageLayout.Standard with { TagListWidth = 333 }).Normalized().TagListWidth);
        MediaPageLayout broken = MediaPageLayout.Standard with { TagListSide = (MediaTagListSide)9, TileSize = (MediaTileSize)7, Caption = (MediaTileCaption)255, TileGap = 999 };
        MediaPageLayout fixedUp = broken.Normalized();
        Assert.Equal((MediaTagListSide.Left, MediaTileSize.Medium, MediaTileCaption.All, Config.MediaTileGapMaximum),
            (fixedUp.TagListSide, fixedUp.TileSize, fixedUp.Caption, fixedUp.TileGap));
        Assert.Equal(MediaTileCaption.Name,
            (MediaPageLayout.Standard with { Caption = (MediaTileCaption)128 | MediaTileCaption.Name }).Normalized().Caption);
        Assert.Equal(Config.MediaTileGapMinimum, (MediaPageLayout.Standard with { TileGap = -1 }).Normalized().TileGap);
    }

    // ---- The saved text ----

    private static IEnumerable<MediaPageLayout> LayoutSamples()
    {
        yield return MediaPageLayout.Standard;
        yield return MediaPageLayout.For(MediaLayoutPreset.BooruView, MediaPageLayout.Standard);
        yield return MediaPageLayout.For(MediaLayoutPreset.GridWithSidebar, MediaPageLayout.Standard);
        yield return new MediaPageLayout { TagList = true, TagListSide = MediaTagListSide.Right, TagListWidth = 480, FilterChips = false, StatusLine = true,
            Caption = MediaTileCaption.Name | MediaTileCaption.Source, TileSize = MediaTileSize.Large };
        yield return new MediaPageLayout { TagListWidth = 180, Caption = MediaTileCaption.QueueMark };
        yield return MediaPageLayout.Standard with { TileGap = 0, Caption = MediaTileCaption.Name };
        yield return MediaPageLayout.Standard with { TileGap = 32, Caption = MediaTileCaption.All & ~MediaTileCaption.Details };
    }

    public static IEnumerable<object[]> LayoutIndexes() => LayoutSamples().Select((_, i) => new object[] { i });

    [Theory]
    [MemberData(nameof(LayoutIndexes))]
    public void TheSavedTextRoundTrips(int index)
    {
        MediaPageLayout layout = LayoutSamples().ElementAt(index);
        string text = layout.Format();
        Assert.Equal(layout, MediaPageLayout.Parse(text, layout.TagList));
        Assert.Equal(text, MediaPageLayout.Canonical(text)); // writing it again changes nothing
        Assert.True(text.Length < 100, text);
        Assert.DoesNotContain("tags=1;", text.Replace("caption=", "c="), StringComparison.Ordinal); // the tag list switch is not part of the text
    }

    [Fact]
    public void TheStandardIsWrittenAsOneShortText() =>
        Assert.Equal("side=left;width=256;chips=1;status=1;caption=name,tags,queue,source;size=m", MediaPageLayout.Standard.Format());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("garbage")]
    [InlineData(";;;===;;")]
    [InlineData("side=;width=;chips=;status=;subtitle=;caption=;size=")]
    [InlineData("width=abc;chips=maybe;size=xl;caption=name,bogus;side=middle")]
    [InlineData("{\"json\":true}")]
    public void ADamagedTextReadsAsTheStandard(string? text)
    {
        MediaPageLayout read = MediaPageLayout.Parse(text, tagList: false);
        // "side=middle" reads as the default side (left) like every unknown value: the result is the standard layout.
        Assert.Equal(MediaPageLayout.Standard, read);
        Assert.Equal(MediaPageLayout.Standard.Format(), MediaPageLayout.Canonical(text));
    }

    [Fact]
    public void ADamagedPartCostsOnlyThatPart()
    {
        MediaPageLayout read = MediaPageLayout.Parse("side=right;width=999999;chips=0;status=banana;subtitle=0;caption=name,nonsense;size=l;unknown=1", tagList: true);
        Assert.Equal(MediaTagListSide.Right, read.TagListSide);
        Assert.Equal(480, read.TagListWidth);        // out of range: brought into it
        Assert.False(read.FilterChips);
        Assert.True(read.StatusLine);                 // "banana": the standard for that part
        Assert.DoesNotContain("subtitle=", read.Format());
        Assert.Equal(MediaTileCaption.Default, read.Caption); // one unknown part damages the whole value
        Assert.Equal(MediaTileSize.Large, read.TileSize);
        Assert.True(read.TagList);
        MediaPageLayout narrow = MediaPageLayout.Parse("width=3", tagList: false);
        Assert.Equal(180, narrow.TagListWidth);
        Assert.Equal(MediaTileCaption.None, MediaPageLayout.Parse("caption=none", false).Caption);
        Assert.Equal(MediaTileCaption.Default, MediaPageLayout.Parse("caption=name,tags,queue,source", false).Caption); // old profiles keep the dense default
        Assert.Equal(MediaTileCaption.TagCount | MediaTileCaption.QueueMark, MediaPageLayout.Parse(" CAPTION = Tags , QUEUE ;", false).Caption);
        Assert.Equal(MediaTileCaption.All, MediaPageLayout.Parse("caption=name,tags,queue,source,details", false).Caption);
        // Later entries of a key win; keys and values ignore case.
        Assert.Equal(MediaTileSize.Small, MediaPageLayout.Parse("SIZE=l;size=S", false).TileSize);
        Assert.Equal(Config.MediaTileGapMinimum, MediaPageLayout.Parse("gap=0", false).TileGap);
        MediaPageLayout negativeGap = MediaPageLayout.Parse("gap=-4;size=l", false);
        Assert.Equal(Config.MediaTileGapDefault, negativeGap.TileGap);
        Assert.Equal(MediaTileSize.Large, negativeGap.TileSize);
        Assert.Equal(Config.MediaTileGapMaximum, MediaPageLayout.Parse("gap=999", false).TileGap);
        Assert.Equal(12, MediaPageLayout.Parse("gap=12", false).TileGap);
    }

    [Fact]
    public void AnOverlongTextIsNotRead()
    {
        string huge = "size=l;" + new string('x', MediaPageLayout.MaximumTextLength);
        Assert.Equal(MediaPageLayout.Standard, MediaPageLayout.Parse(huge, false));
    }

    // ---- The plan ----

    [Fact]
    public void ThePlanShowsTheBlocksTheLayoutChoseAndFocusModeTakesTheRowsAway()
    {
        MediaPageLayout layout = MediaPageLayout.For(MediaLayoutPreset.BooruView, MediaPageLayout.Standard) with { TagListSide = MediaTagListSide.Right, TagListWidth = 320 };
        MediaPageLayoutPlan plan = MediaPageLayoutPlan.Of(layout, new MediaPageLayoutState(false, false));
        Assert.True(plan.Toolbar && plan.FilterChips && plan.StatusLine && plan.TagList);
        Assert.Equal((MediaTagListSide.Right, 320d), (plan.TagListSide, plan.TagListWidth));
        Assert.Equal(MediaTileMetrics.For(MediaTileSize.Small, MediaTileCaption.TagCount | MediaTileCaption.QueueMark), plan.Tiles);
        // Focus mode: the rows go, the tag list and the tiles stay as chosen.
        MediaPageLayoutPlan focus = MediaPageLayoutPlan.Of(layout, new MediaPageLayoutState(true, false));
        Assert.False(focus.Toolbar || focus.FilterChips || focus.StatusLine);
        Assert.True(focus.TagList);
        Assert.Equal((plan.TagListSide, plan.TagListWidth, plan.Tiles), (focus.TagListSide, focus.TagListWidth, focus.Tiles));
        // And they come back as chosen when it ends.
        Assert.Equal(plan, MediaPageLayoutPlan.Of(layout, new MediaPageLayoutState(false, false)));
    }

    [Fact]
    public void AStatusLineTheUserLeftOutStillShowsWhatIsNotACount()
    {
        MediaPageLayout quiet = MediaPageLayout.For(MediaLayoutPreset.GridWithSidebar, MediaPageLayout.Standard);
        Assert.False(MediaPageLayoutPlan.Of(quiet, new MediaPageLayoutState(false, false)).StatusLine);
        Assert.True(MediaPageLayoutPlan.Of(quiet, new MediaPageLayoutState(false, true)).StatusLine);
        Assert.False(MediaPageLayoutPlan.Of(quiet, new MediaPageLayoutState(true, true)).StatusLine); // the focus row carries the counter
        Assert.False(MediaPageLayoutPlan.Of(quiet, new MediaPageLayoutState(false, true)).FilterChips);
    }

    [Fact]
    public void EveryPresetGivesAPlanWithoutAnythingThatIsHiddenTwice()
    {
        foreach (MediaLayoutPreset preset in Enum.GetValues<MediaLayoutPreset>())
        {
            MediaPageLayoutPlan plan = MediaPageLayoutPlan.Of(MediaPageLayout.For(preset, MediaPageLayout.Standard), new MediaPageLayoutState(false, false));
            Assert.True(plan.Toolbar, preset.ToString());
        }
        MediaPageLayoutPlan grid = MediaPageLayoutPlan.Of(MediaPageLayout.For(MediaLayoutPreset.GridWithSidebar, MediaPageLayout.Standard), new MediaPageLayoutState(false, false));
        Assert.False(grid.TagList || grid.FilterChips || grid.StatusLine);
        Assert.True(grid.Toolbar);
    }

    [Fact]
    public void TheTagListNeverTakesTheRoomOfTheGrid()
    {
        Assert.Equal(480, MediaPageLayoutPlan.EffectiveTagListMaximum(double.NaN));
        Assert.Equal(480, MediaPageLayoutPlan.EffectiveTagListMaximum(0));
        Assert.Equal(480, MediaPageLayoutPlan.EffectiveTagListMaximum(1400));
        Assert.Equal(600 - MediaPageLayoutPlan.MinimumGridWidth - MediaPageLayoutPlan.BodyChrome, MediaPageLayoutPlan.EffectiveTagListMaximum(600));
        Assert.Equal(180, MediaPageLayoutPlan.EffectiveTagListMaximum(300)); // never below the range's minimum
        Assert.Equal(256, MediaPageLayoutPlan.EffectiveTagListWidth(256, 1400));
        Assert.Equal(180, MediaPageLayoutPlan.EffectiveTagListWidth(100, 1400));
        Assert.Equal(480, MediaPageLayoutPlan.EffectiveTagListWidth(9999, 1400));
        Assert.Equal(700 - MediaPageLayoutPlan.MinimumGridWidth - MediaPageLayoutPlan.BodyChrome, MediaPageLayoutPlan.EffectiveTagListWidth(480, 700));
    }

    // ---- The tile measures ----

    [Fact]
    public void TheMediumTileWithTheDenseDefaultBudgetsBothInsets()
    {
        MediaTileAppearance standard = MediaTileMetrics.Standard;
        // UIX-13: half of the 8-DIP gap on each side; the filling grid turns this into an exact 8-DIP visual gap.
        Assert.Equal((200d, 174d, 128d), (standard.CellWidth, standard.CellHeight, standard.PreviewHeight));
        Assert.Equal(MediaLibraryTileView.TileHeight, standard.CellHeight);
        Assert.Equal(192d, standard.PictureWidth);
        Assert.Equal(1.5, standard.PictureWidth / standard.PreviewHeight);
        Assert.Equal(8d, standard.Gap);
    }

    [Fact]
    public void TheTileSizesGrowAndALeftOutLineGivesItsRoomBack()
    {
        MediaTileAppearance small = MediaTileMetrics.For(MediaTileSize.Small, MediaTileCaption.All), medium = MediaTileMetrics.Standard,
            large = MediaTileMetrics.For(MediaTileSize.Large, MediaTileCaption.All), full = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All);
        Assert.True(small.CellWidth < medium.CellWidth && medium.CellWidth < large.CellWidth);
        Assert.True(small.CellHeight < full.CellHeight && full.CellHeight < large.CellHeight);
        Assert.True(small.PreviewHeight < medium.PreviewHeight && medium.PreviewHeight < large.PreviewHeight);
        MediaTileAppearance noName = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All & ~MediaTileCaption.Name);
        MediaTileAppearance noSource = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All & ~MediaTileCaption.Source);
        MediaTileAppearance noDetails = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All & ~MediaTileCaption.Details);
        MediaTileAppearance bare = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.None);
        Assert.Equal(full.CellHeight - MediaTileMetrics.NameLine, noName.CellHeight);
        Assert.Equal(full.CellHeight - MediaTileMetrics.SourceLine, noSource.CellHeight);
        Assert.Equal(full.CellHeight - MediaTileMetrics.DetailsLine, noDetails.CellHeight);
        Assert.Equal(full.CellHeight - MediaTileMetrics.NameLine - MediaTileMetrics.SourceLine - MediaTileMetrics.DetailsLine, bare.CellHeight);
        MediaTileAppearance widerGap = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All, 12);
        Assert.Equal(full.PictureWidth - 4, widerGap.PictureWidth);
        Assert.Equal(full.PreviewHeight - 4 * (2d / 3), widerGap.PreviewHeight, 6);
        Assert.Equal(full.CellHeight + 4 - 4 * (2d / 3), widerGap.CellHeight, 6);
        // The corner marks do not change the cell: the tag count and the queue mark sit on the picture.
        Assert.Equal(medium.CellHeight, MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.Name | MediaTileCaption.Source).CellHeight);
        Assert.True(medium.Shows(MediaTileCaption.TagCount) && !bare.Shows(MediaTileCaption.TagCount));
        // A tile is never shorter than its picture.
        foreach (MediaTileSize size in Enum.GetValues<MediaTileSize>())
            Assert.True(MediaTileMetrics.For(size, MediaTileCaption.None).CellHeight > MediaTileMetrics.For(size, MediaTileCaption.None).PreviewHeight);
    }

    // ---- The profile ----

    [Fact]
    public void TheConfigKeepsTheLayoutAndTheTagListSwitchStaysInItsOldKey()
    {
        Config config = new();
        Assert.Equal(MediaPageLayout.Standard.Format(), config.MediaLayout);
        Assert.False(config.MediaBooruMode);
        MediaPageLayout layout = MediaPageLayout.For(MediaLayoutPreset.BooruView, MediaPageLayout.Standard) with { TagListSide = MediaTagListSide.Right, TagListWidth = 301 };
        config.MediaLayout = layout.Format();
        config.MediaBooruMode = layout.TagList;
        Assert.Equal(layout, MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode));
        Config clone = config.Clone();
        Assert.Equal((config.MediaLayout, true), (clone.MediaLayout, clone.MediaBooruMode));
        Config copy = new();
        copy.CopyFrom(config);
        Assert.Equal(config.MediaLayout, copy.MediaLayout);
        // The setter reads whatever it is given and keeps the canonical text.
        config.MediaLayout = "width=9999; size=L";
        Assert.Equal("side=left;width=480;chips=1;status=1;caption=name,tags,queue,source;size=l", config.MediaLayout);
        config.Validate();
        // An earlier profile (only the old switch) shows the standard layout with the tag list as it was.
        Assert.Equal(MediaPageLayout.Standard with { TagList = true }, MediaPageLayout.Parse(new Config { MediaBooruMode = true }.MediaLayout, true));
    }

    [Fact]
    public void TheLayoutSurvivesSavingAndLoadingTheSettings()
    {
        using TempDirectory directory = new();
        MediaPageLayout layout = new() { TagList = true, TagListSide = MediaTagListSide.Right, TagListWidth = 411, FilterChips = false,
            Caption = MediaTileCaption.TagCount, TileSize = MediaTileSize.Large, TileGap = 14 };
        new Config { MediaLayout = layout.Format(), MediaBooruMode = layout.TagList, BooruCatalogLimitMiB = 17 }.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(ProfileOrigin.ExistingValid, loaded.Origin);
        Assert.Equal(layout, MediaPageLayout.Parse(loaded.MediaLayout, loaded.MediaBooruMode));
        Assert.Equal(17, loaded.BooruCatalogLimitMiB);
    }

    [Theory]
    [InlineData("\"garbage\"")]
    [InlineData("\"\"")]
    [InlineData("\"width=1;size=xl\"")]
    [InlineData("12345")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{\"width\":300}")]
    [InlineData("[1,2,3]")]
    public void ADamagedLayoutEntryNeverMakesTheSettingsInvalid(string damaged)
    {
        using TempDirectory directory = new();
        new Config { BooruCatalogLimitMiB = 17, MediaBooruMode = true, MediaLayout = MediaPageLayout.For(MediaLayoutPreset.GridWithSidebar, MediaPageLayout.Standard).Format() }
            .SaveConfig(directory.Path);
        string path = Path.Combine(directory.Path, "settings.json");
        JsonObject document = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        document["MediaLayout"] = JsonNode.Parse(damaged);
        File.WriteAllText(path, document.ToJsonString());
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(ProfileOrigin.ExistingValid, loaded.Origin);
        Assert.Equal(17, loaded.BooruCatalogLimitMiB);   // the other settings are kept
        Assert.True(loaded.MediaBooruMode);
        MediaPageLayout read = MediaPageLayout.Parse(loaded.MediaLayout, loaded.MediaBooruMode);
        Assert.Equal(read.Normalized(), read);            // whatever it reads as, it is a valid layout
        loaded.Validate();
    }

    [Fact]
    public void TheSettingsExportCarriesTheLayoutAndAnImportKeepsIt()
    {
        MediaPageLayout layout = MediaPageLayout.For(MediaLayoutPreset.BooruView, MediaPageLayout.Standard) with { TagListWidth = 222, TileGap = 18 };
        Config source = new() { MediaLayout = layout.Format(), MediaBooruMode = layout.TagList };
        JsonObject export = SettingsTransfer.Export(source, "1.1.0");
        Assert.Equal(layout.Format(), export[nameof(Config.MediaLayout)]!.GetValue<string>());
        Assert.True(export[nameof(Config.MediaBooruMode)]!.GetValue<bool>());
        // Read back with the settings serializer (the shape an import applies): the layout is the same.
        Config imported = System.Text.Json.JsonSerializer.Deserialize(export.ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.Equal(layout, MediaPageLayout.Parse(imported.MediaLayout, imported.MediaBooruMode));
        Assert.Contains("MediaLayout = source.MediaLayout,", Read("Desktop/Settings/SettingsTransfer.cs"));
    }

    // ---- The menu ----

    [Fact]
    public void TheMenuOffersTheBlocksTheSizeThePresetsAndReset()
    {
        LayoutMenuModel rows = MediaLayoutMenu.Rows(MediaPageLayout.Standard);
        ContextMenuModel model = LayoutMenuBuilder.ToContextMenu(rows, _ => { }, MediaLayoutMenu.MenuName).ToModel();
        // The group headings are notes (no id a person can choose): the choosable entries are the interactive rows.
        string[] ids = model.Entries.Where(entry => entry.Kind != ContextMenuEntryKind.Note).Select(entry => entry.Id).ToArray();
        Assert.Equal(
        [
            MediaLayoutMenu.TagListId, MediaLayoutMenu.SideLeftId, MediaLayoutMenu.SideRightId,
            MediaLayoutMenu.SideTopId, MediaLayoutMenu.SideBottomId,
            MediaLayoutMenu.PanelId, MediaLayoutMenu.PanelSideLeftId, MediaLayoutMenu.PanelSideRightId,
            MediaLayoutMenu.PanelPlacementTopId, MediaLayoutMenu.PanelPlacementBottomId, MediaLayoutMenu.PanelPlacementAutoId,
            MediaLayoutMenu.ChipsId, MediaLayoutMenu.StatusId,
            MediaLayoutMenu.CaptionNameId, MediaLayoutMenu.CaptionTagsId, MediaLayoutMenu.CaptionQueueId, MediaLayoutMenu.CaptionSourceId, MediaLayoutMenu.CaptionDetailsId,
            MediaLayoutMenu.SizeSmallId, MediaLayoutMenu.SizeMediumId, MediaLayoutMenu.SizeLargeId,
            MediaLayoutMenu.PresetStandardId, MediaLayoutMenu.PresetBooruId, MediaLayoutMenu.PresetGridSidebarId,
            MediaLayoutMenu.LockId, MediaLayoutMenu.ResetId
        ], ids);
        // The flyout reads the same rows: the interactive ones are the context menu's entries, in order. The menu is titled and each group names itself.
        Assert.Equal(ids, rows.Interactive.Select(row => row.Id).ToArray());
        Assert.Equal(MediaLayoutMenu.MenuName, rows.Title);
        Assert.Equal(6, rows.Rows.Count(row => row.Kind == LayoutMenuRowKind.Note && row.Label.Length > 0));
        Assert.Empty(model.OversizedSections);
        Assert.Equal(8, model.Sections.Count); // the title, then the seven groups
        // The dense default: tag list off, left side, media panel on with Automatic placement, page rows on, extra tile rows off, medium tiles, Standard preset, unlocked.
        Dictionary<string, bool> checkedState = model.Entries.ToDictionary(entry => entry.Id, entry => entry.Checked);
        Assert.False(checkedState[MediaLayoutMenu.TagListId]);
        Assert.False(checkedState[MediaLayoutMenu.LockId]);
        Assert.True(checkedState[MediaLayoutMenu.SideLeftId] && !checkedState[MediaLayoutMenu.SideRightId]);
        Assert.True(checkedState[MediaLayoutMenu.PanelId]);
        Assert.True(checkedState[MediaLayoutMenu.PanelPlacementAutoId]
            && !checkedState[MediaLayoutMenu.PanelSideLeftId]
            && !checkedState[MediaLayoutMenu.PanelSideRightId]
            && !checkedState[MediaLayoutMenu.PanelPlacementBottomId]);
        Assert.True(checkedState[MediaLayoutMenu.ChipsId] && checkedState[MediaLayoutMenu.StatusId]);
        Assert.True(checkedState[MediaLayoutMenu.CaptionNameId] && checkedState[MediaLayoutMenu.CaptionTagsId] && checkedState[MediaLayoutMenu.CaptionQueueId]
            && checkedState[MediaLayoutMenu.CaptionSourceId] && !checkedState[MediaLayoutMenu.CaptionDetailsId]);
        Assert.True(checkedState[MediaLayoutMenu.SizeMediumId] && !checkedState[MediaLayoutMenu.SizeSmallId] && !checkedState[MediaLayoutMenu.SizeLargeId]);
        Assert.True(checkedState[MediaLayoutMenu.PresetStandardId] && !checkedState[MediaLayoutMenu.PresetBooruId] && !checkedState[MediaLayoutMenu.PresetGridSidebarId]);
        Assert.All(model.Entries.Where(entry => entry.Kind != ContextMenuEntryKind.Note && entry.Id is not (MediaLayoutMenu.SideLeftId or MediaLayoutMenu.SideRightId or MediaLayoutMenu.SideTopId or MediaLayoutMenu.SideBottomId)),
            entry => Assert.True(entry.Available && entry.Label.Length > 0 && entry.Label != entry.Id, entry.Id));
        // The tag list is off: its side has no meaning yet and says why; the media panel is on, so its placement is a choice.
        Assert.All(new[] { MediaLayoutMenu.SideLeftId, MediaLayoutMenu.SideRightId, MediaLayoutMenu.SideTopId, MediaLayoutMenu.SideBottomId }, id =>
            Assert.False(string.IsNullOrEmpty(rows.Find(id)!.DisabledReason) || rows.Find(id)!.Enabled, id));
        Assert.All(rows.Interactive.Where(row => row.Id is not (MediaLayoutMenu.SideLeftId or MediaLayoutMenu.SideRightId or MediaLayoutMenu.SideTopId or MediaLayoutMenu.SideBottomId)),
            row => Assert.True(row.Enabled && row.DisabledReason == null, row.Id));
        // With both bars on, every row is a choice.
        Assert.All(MediaLayoutMenu.Rows(MediaPageLayout.Standard with { TagList = true, Panel = true }).Interactive,
            row => Assert.True(row.Enabled && row.DisabledReason == null, row.Id));
        // A placement of a bar that is off is disabled with a reason, never silently inert.
        LayoutMenuModel bothOff = MediaLayoutMenu.Rows(MediaPageLayout.Standard with { TagList = false, Panel = false });
        Assert.All(new[]
        {
            MediaLayoutMenu.SideLeftId, MediaLayoutMenu.SideRightId, MediaLayoutMenu.SideTopId, MediaLayoutMenu.SideBottomId,
            MediaLayoutMenu.PanelSideLeftId, MediaLayoutMenu.PanelSideRightId,
            MediaLayoutMenu.PanelPlacementTopId, MediaLayoutMenu.PanelPlacementBottomId, MediaLayoutMenu.PanelPlacementAutoId
        }, id => Assert.False(bothOff.Find(id)!.Enabled || string.IsNullOrEmpty(bothOff.Find(id)!.DisabledReason), id));
    }

    [Fact]
    public void UnifiedInspectorPlacementRowsSwitchAllPositionsDisableUnfittingOnesAndResetCompletelyWithoutAWindow()
    {
        MediaPageLayout custom = MediaPageLayout.Standard with
        {
            TagList = true,
            TagListWidth = 340,
            Panel = true,
            PanelSide = MediaPanelSide.Left,
            PanelWidth = 420
        };
        MediaPageLayoutChoice start = new(custom, MediaSidebarPlacement.Auto, 420);

        // 1. All placement choices belong to one exclusive group, carry their rebindable command IDs, and transition cleanly.
        (string RowId, string CommandId, MediaPanelSide ExpectedSide, MediaSidebarPlacement ExpectedPlacement)[] cases =
        [
            (MediaLayoutMenu.PanelSideLeftId, MediaPanelKeys.PlacementLeftCommandId, MediaPanelSide.Left, MediaSidebarPlacement.Right),
            (MediaLayoutMenu.PanelSideRightId, MediaPanelKeys.PlacementRightCommandId, MediaPanelSide.Right, MediaSidebarPlacement.Right),
            (MediaLayoutMenu.PanelPlacementBottomId, MediaPanelKeys.PlacementBottomCommandId, MediaPanelSide.Right, MediaSidebarPlacement.Bottom),
            (MediaLayoutMenu.PanelPlacementTopId, MediaPanelKeys.PlacementTopCommandId, MediaPanelSide.Right, MediaSidebarPlacement.Top),
            (MediaLayoutMenu.PanelPlacementAutoId, MediaPanelKeys.PlacementAutoCommandId, MediaPanelSide.Right, MediaSidebarPlacement.Auto)
        ];

        MediaPageLayoutChoice current = start;
        foreach ((string rowId, string commandId, MediaPanelSide expectedSide, MediaSidebarPlacement expectedPlacement) in cases)
        {
            Assert.Equal(rowId, MediaLayoutMenu.RowIdForCommand(commandId));
            Assert.Equal(commandId, MediaLayoutMenu.CommandIdForRow(rowId));
            current = Assert.IsType<MediaPageLayoutChoice>(MediaLayoutMenu.Apply(rowId, current));
            Assert.Equal(expectedSide, current.Layout.PanelSide);
            Assert.Equal(expectedPlacement, current.PanelPlacement);
            Assert.Equal(420, current.PanelDockHeight); // changing placement preserves the saved bottom height

            LayoutMenuModel menu = MediaLayoutMenu.Rows(current.Layout, panelPlacement: current.PanelPlacement);
            LayoutMenuRow[] groupRows = menu.Rows.Where(row => row.Group == MediaLayoutMenu.PanelSideGroup).ToArray();
            Assert.Equal(cases.Length, groupRows.Length);
            LayoutMenuRow checkedRow = Assert.Single(groupRows, row => row.Checked);
            Assert.Equal(rowId, checkedRow.Id);
            Assert.Equal(commandId, checkedRow.CommandId);
        }

        // 2. Reset from "Bottom, 420 high" (and customized layout/side/widths) resets placement to Automatic and bottom height to 340.
        MediaPageLayoutChoice bottom420 = new(custom, MediaSidebarPlacement.Bottom, 420);
        MediaPageLayoutChoice reset = Assert.IsType<MediaPageLayoutChoice>(MediaLayoutMenu.Apply(MediaLayoutMenu.ResetId, bottom420));
        Assert.Equal(MediaPageLayout.Reset, reset.Layout);
        Assert.Equal(MediaPanelSide.Right, reset.Layout.PanelSide);
        Assert.Equal(Config.MediaPanelWidthDefault, reset.Layout.PanelWidth);
        Assert.Equal(MediaSidebarPlacement.Auto, reset.PanelPlacement);
        Assert.Equal(AdaptiveMediaDockRules.BottomHeightDefault, reset.PanelDockHeight);
        Assert.Equal(340, reset.PanelDockHeight);

        // 3. Space constraints disable unfitting fixed placements with localized DIP reasons while keeping fitting ones and Automatic usable.
        MediaPanelPlacementRoom narrowRoom = MediaPanelPlacementRoom.Measure(
            hostWidth: 950, nominalSideWidth: 1000, hardMinimumSideWidth: 898, availableHeight: 760);
        Assert.False(narrowRoom.SideFits);
        Assert.True(narrowRoom.BottomFits);
        LayoutMenuModel narrowMenu = MediaLayoutMenu.Rows(MediaPageLayout.Standard, panelPlacement: MediaSidebarPlacement.Auto, panelRoom: narrowRoom);
        foreach (string sideId in new[] { MediaLayoutMenu.PanelSideLeftId, MediaLayoutMenu.PanelSideRightId })
        {
            LayoutMenuRow row = narrowMenu.Find(sideId)!;
            Assert.False(row.Enabled);
            Assert.Equal(Texts.T("media.layout.panelPlacement.needsWidth", 1000), row.DisabledReason);
            Assert.Equal(row.DisabledReason, MediaLayoutMenu.PlacementDisabledReason(MediaLayoutMenu.CommandIdForRow(sideId)!, MediaPageLayout.Standard, narrowRoom));
        }
        Assert.True(narrowMenu.Find(MediaLayoutMenu.PanelPlacementBottomId)!.Enabled);
        Assert.True(narrowMenu.Find(MediaLayoutMenu.PanelPlacementTopId)!.Enabled);
        Assert.True(narrowMenu.Find(MediaLayoutMenu.PanelPlacementAutoId)!.Enabled);

        MediaPanelPlacementRoom shortRoom = MediaPanelPlacementRoom.Measure(
            hostWidth: 1400, nominalSideWidth: 1000, hardMinimumSideWidth: 898, availableHeight: 400);
        Assert.True(shortRoom.SideFits);
        Assert.False(shortRoom.BottomFits);
        LayoutMenuModel shortMenu = MediaLayoutMenu.Rows(MediaPageLayout.Standard, panelPlacement: MediaSidebarPlacement.Bottom, panelRoom: shortRoom);
        LayoutMenuRow bottomRow = shortMenu.Find(MediaLayoutMenu.PanelPlacementBottomId)!;
        Assert.True(bottomRow.Checked); // keeps showing the chosen state while explaining why it does not fit
        Assert.False(bottomRow.Enabled);
        Assert.Equal(Texts.T("media.layout.panelPlacement.needsHeight", 474), bottomRow.DisabledReason);
        Assert.Equal(bottomRow.DisabledReason, MediaLayoutMenu.PlacementDisabledReason(MediaPanelKeys.PlacementBottomCommandId, MediaPageLayout.Standard, shortRoom));
        LayoutMenuRow topRow = shortMenu.Find(MediaLayoutMenu.PanelPlacementTopId)!;
        Assert.False(topRow.Enabled);
        Assert.Equal(bottomRow.DisabledReason, topRow.DisabledReason);
        Assert.True(shortMenu.Find(MediaLayoutMenu.PanelSideLeftId)!.Enabled);
        Assert.True(shortMenu.Find(MediaLayoutMenu.PanelSideRightId)!.Enabled);
        Assert.True(shortMenu.Find(MediaLayoutMenu.PanelPlacementAutoId)!.Enabled);

        // 4. Each placement action can be rebound in the pages that can use it and appears in the command palette.
        ShortcutTableModel table = ShortcutTableModel.Build(new ShortcutBindingsSection(), ShortcutPlatform.Linux, "media");
        ShortcutTableModel downloadsTable = ShortcutTableModel.Build(new ShortcutBindingsSection(), ShortcutPlatform.Linux, "downloads");
        CommandPaletteDialog.Entry[] paletteEntries = CommandPaletteDialog.BuildEntries(MediaPanelKeys.PlacementCommandIds);
        Assert.Equal(cases.Length, paletteEntries.Length);
        foreach (string commandId in MediaPanelKeys.PlacementCommandIds)
        {
            CommandDefinition definition = CommandCatalog.Get(commandId);
            Assert.Null(definition.Shortcut);
            Assert.Empty(definition.DefaultGestures);
            Assert.Equal(CommandScope.Media | CommandScope.Downloads, definition.Scope);
            Assert.Equal(new[] { "media", "downloads" }, definition.ExecutionContexts);
            ShortcutTableRow shortcutRow = Assert.Single(table.Rows, row => row.CommandId == commandId);
            Assert.Equal("media", shortcutRow.Group);
            Assert.True(shortcutRow.IsEditable);
            Assert.False(shortcutRow.IsBound);
            Assert.Contains(paletteEntries, entry => entry.Id == commandId && entry.Label == CommandCatalog.Label(commandId));
            ShortcutTableRow downloadsRow = Assert.Single(downloadsTable.Rows, row => row.CommandId == commandId);
            Assert.Equal("downloads", downloadsRow.Group);
            Assert.True(downloadsRow.IsEditable);
            Assert.False(downloadsRow.IsBound);
        }
    }

    [Fact]
    public void EveryRowAsksForTheLayoutItNames()
    {
        MediaPageLayout current = MediaPageLayout.Standard with { TagListWidth = 350 };
        Dictionary<string, MediaPageLayout> next = new();
        foreach (LayoutMenuRow row in MediaLayoutMenu.Rows(current).Interactive)
            next[row.Id] = MediaLayoutMenu.Apply(row.Id, current) ?? throw new InvalidOperationException(row.Id);
        Assert.Null(MediaLayoutMenu.Apply("media.layout.nothing", current));
        Assert.True(next[MediaLayoutMenu.TagListId].TagList);
        Assert.Equal(MediaTagListSide.Right, next[MediaLayoutMenu.SideRightId].TagListSide);
        Assert.False(next[MediaLayoutMenu.ChipsId].FilterChips);
        Assert.False(next[MediaLayoutMenu.StatusId].StatusLine);
        Assert.Equal(MediaTileCaption.Default & ~MediaTileCaption.Name, next[MediaLayoutMenu.CaptionNameId].Caption);
        Assert.Equal(MediaTileCaption.Default & ~MediaTileCaption.TagCount, next[MediaLayoutMenu.CaptionTagsId].Caption);
        Assert.Equal(MediaTileCaption.Default & ~MediaTileCaption.QueueMark, next[MediaLayoutMenu.CaptionQueueId].Caption);
        Assert.Equal(MediaTileCaption.Default & ~MediaTileCaption.Source, next[MediaLayoutMenu.CaptionSourceId].Caption);
        Assert.Equal(MediaTileCaption.All, next[MediaLayoutMenu.CaptionDetailsId].Caption);
        Assert.Equal(MediaTileSize.Small, next[MediaLayoutMenu.SizeSmallId].TileSize);
        Assert.Equal(MediaTileSize.Large, next[MediaLayoutMenu.SizeLargeId].TileSize);
        Assert.Equal(MediaPageLayout.For(MediaLayoutPreset.BooruView, current), next[MediaLayoutMenu.PresetBooruId]);
        Assert.Equal(MediaPageLayout.For(MediaLayoutPreset.GridWithSidebar, current), next[MediaLayoutMenu.PresetGridSidebarId]);
        Assert.Equal(current, next[MediaLayoutMenu.PresetStandardId]);
        Assert.Equal(current, next[MediaLayoutMenu.LockId]); // lock state lives in MediaPageLayoutChoice; layout blocks stay
        Assert.Equal(MediaPageLayout.Standard, next[MediaLayoutMenu.ResetId]); // the default width too
        // Nothing but the asked part differs: a switch flips one block and leaves every other as it was.
        Assert.Equal(current with { StatusLine = false }, next[MediaLayoutMenu.StatusId]);
    }

    [Fact]
    public void LockLayoutDisablesPositionRowsAndResetKeepsSidebarsBlocksAndUnlockReachableAndPersistsInProfile()
    {
        MediaPageLayout custom = new()
        {
            TagList = true,
            TagListSide = MediaTagListSide.Right,
            TagListWidth = 330,
            Panel = true,
            PanelSide = MediaPanelSide.Left,
            PanelWidth = 420,
            FilterChips = true,
            StatusLine = true,
            Caption = MediaTileCaption.Default,
            TileSize = MediaTileSize.Medium,
            TileGap = 10
        };
        MediaPageLayoutChoice unlocked = new(custom, MediaSidebarPlacement.Bottom, 380, LayoutLocked: false);
        MediaPageLayoutChoice locked = Assert.IsType<MediaPageLayoutChoice>(MediaLayoutMenu.Apply(MediaLayoutMenu.LockId, unlocked));
        Assert.True(locked.LayoutLocked);
        Assert.Equal(custom, locked.Layout);
        Assert.Equal(MediaSidebarPlacement.Bottom, locked.PanelPlacement);
        Assert.Equal(380, locked.PanelDockHeight);

        LayoutMenuModel lockedMenu = MediaLayoutMenu.Rows(
            locked.Layout,
            panelPlacement: locked.PanelPlacement,
            layoutLocked: locked.LayoutLocked);
        ContextMenuModel lockedContext = LayoutMenuBuilder.ToContextMenu(lockedMenu, _ => { }, MediaLayoutMenu.MenuName).ToModel();
        Assert.Empty(lockedContext.OversizedSections);

        // Unlocking is always reachable in the Layout menu, and its row shows the active lock state.
        LayoutMenuRow lockRow = lockedMenu.Find(MediaLayoutMenu.LockId)!;
        Assert.True(lockRow.Enabled);
        Assert.True(lockRow.Checked);
        Assert.Equal("lock", lockRow.IconKey);

        // Position rows and placement commands are disabled and explain why.
        string[] lockedPositionRowIds =
        [
            MediaLayoutMenu.SideLeftId,
            MediaLayoutMenu.SideRightId,
            MediaLayoutMenu.SideTopId,
            MediaLayoutMenu.SideBottomId,
            MediaLayoutMenu.PanelSideLeftId,
            MediaLayoutMenu.PanelSideRightId,
            MediaLayoutMenu.PanelPlacementBottomId,
            MediaLayoutMenu.PanelPlacementTopId,
            MediaLayoutMenu.PanelPlacementAutoId
        ];
        foreach (string positionRowId in lockedPositionRowIds)
        {
            LayoutMenuRow row = lockedMenu.Find(positionRowId)!;
            Assert.False(row.Enabled, positionRowId);
            Assert.Equal(Texts.T("media.layout.lockedReason"), row.DisabledReason);
            Assert.Equal(locked, MediaLayoutMenu.Apply(positionRowId, locked));
        }
        foreach (string commandId in MediaPanelKeys.PlacementCommandIds)
        {
            Assert.Equal(
                Texts.T("media.layout.lockedReason"),
                MediaLayoutMenu.PlacementDisabledReason(commandId, locked.Layout, layoutLocked: true));
        }

        // Reset requires unlocking first.
        LayoutMenuRow resetRow = lockedMenu.Find(MediaLayoutMenu.ResetId)!;
        Assert.False(resetRow.Enabled);
        Assert.Equal(Texts.T("media.layout.reset.locked"), resetRow.DisabledReason);
        Assert.Equal(locked, MediaLayoutMenu.Apply(MediaLayoutMenu.ResetId, locked));

        // Panel on/off, Tag list on/off, rows, captions, sizes and presets remain usable without moving locked sides or widths.
        Assert.True(lockedMenu.Find(MediaLayoutMenu.PanelId)!.Enabled);
        Assert.True(lockedMenu.Find(MediaLayoutMenu.TagListId)!.Enabled);
        MediaPageLayoutChoice panelOff = Assert.IsType<MediaPageLayoutChoice>(MediaLayoutMenu.Apply(MediaLayoutMenu.PanelId, locked));
        Assert.False(panelOff.Layout.Panel);
        Assert.True(panelOff.LayoutLocked);
        Assert.Equal(MediaPanelSide.Left, panelOff.Layout.PanelSide);
        Assert.Equal(420, panelOff.Layout.PanelWidth);
        Assert.Equal(MediaSidebarPlacement.Bottom, panelOff.PanelPlacement);
        Assert.Equal(380, panelOff.PanelDockHeight);

        // Even BooruView preset (which normally puts TagListSide on the Left) preserves the locked Right side and widths.
        MediaPageLayoutChoice booruWhileLocked = Assert.IsType<MediaPageLayoutChoice>(MediaLayoutMenu.Apply(MediaLayoutMenu.PresetBooruId, locked));
        Assert.Equal(MediaTagListSide.Right, booruWhileLocked.Layout.TagListSide);
        Assert.Equal(330, booruWhileLocked.Layout.TagListWidth);
        Assert.Equal(MediaPanelSide.Left, booruWhileLocked.Layout.PanelSide);
        Assert.Equal(420, booruWhileLocked.Layout.PanelWidth);

        // Unlocking re-enables position rows and Reset; Reset then restores Automatic and 280 DIP bottom height.
        MediaPageLayoutChoice unlockedAgain = Assert.IsType<MediaPageLayoutChoice>(MediaLayoutMenu.Apply(MediaLayoutMenu.LockId, locked));
        Assert.False(unlockedAgain.LayoutLocked);
        LayoutMenuModel unlockedMenu = MediaLayoutMenu.Rows(
            unlockedAgain.Layout,
            panelPlacement: unlockedAgain.PanelPlacement,
            layoutLocked: unlockedAgain.LayoutLocked);
        Assert.All(lockedPositionRowIds, id => Assert.True(unlockedMenu.Find(id)!.Enabled, id));
        Assert.True(unlockedMenu.Find(MediaLayoutMenu.ResetId)!.Enabled);
        MediaPageLayoutChoice resetAfterUnlock = Assert.IsType<MediaPageLayoutChoice>(MediaLayoutMenu.Apply(MediaLayoutMenu.ResetId, unlockedAgain));
        Assert.Equal(MediaPageLayoutChoice.Reset, resetAfterUnlock);

        // Profile persistence: SaveConfig / LoadConfig, Clone, CopyFrom, CopySettingsFieldsFrom, SettingsTransfer Export/TryImport and damaged local entry.
        using TempDirectory directory = new();
        Config saved = new()
        {
            MediaLayout = custom.Format(),
            MediaBooruMode = custom.TagList,
            MediaPanelPlacement = MediaSidebarPlacement.Bottom,
            MediaPanelDockHeight = 380,
            MediaLayoutLocked = true,
            BooruCatalogLimitMiB = 19
        };
        saved.SaveConfig(directory.Path);
        Config reloaded = Config.LoadConfig(directory.Path);
        Assert.True(reloaded.MediaLayoutLocked);
        Assert.Equal(MediaSidebarPlacement.Bottom, reloaded.MediaPanelPlacement);
        Assert.Equal(380, reloaded.MediaPanelDockHeight);

        Config cloned = reloaded.Clone();
        Assert.True(cloned.MediaLayoutLocked);
        Config copied = new();
        copied.CopyFrom(cloned);
        Assert.True(copied.MediaLayoutLocked);
        copied.CopySettingsFieldsFrom(new Config());
        Assert.True(copied.MediaLayoutLocked);

        JsonObject exported = SettingsTransfer.Export(copied, "1.2.0");
        Assert.True(exported[nameof(Config.MediaLayoutLocked)]!.GetValue<bool>());
        SettingsImportResult imported = SettingsTransfer.TryImport(exported.ToJsonString());
        Assert.Equal(SettingsImportError.None, imported.Error);
        Assert.True(Assert.IsType<Config>(imported.Settings).MediaLayoutLocked);

        foreach (string badJson in new[]
        {
            """{"SchemaVersion":1,"MediaLayoutLocked":1}""",
            """{"SchemaVersion":1,"MediaLayoutLocked":"true"}""",
            """{"SchemaVersion":1,"MediaLayoutLocked":null}"""
        })
        {
            Assert.Equal(SettingsImportError.InvalidJson, SettingsTransfer.TryImport(badJson).Error);
        }

        string settingsPath = Path.Combine(directory.Path, "settings.json");
        JsonObject damagedDoc = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        damagedDoc[nameof(Config.MediaLayoutLocked)] = "corrupted";
        File.WriteAllText(settingsPath, damagedDoc.ToJsonString());
        Config healed = Config.LoadConfig(directory.Path);
        Assert.Equal(ProfileOrigin.ExistingValid, healed.Origin);
        Assert.False(healed.MediaLayoutLocked);
        Assert.Equal(19, healed.BooruCatalogLimitMiB);
    }

    [Fact]
    public void TheContextMenuFormInvokesTheSameApplyAsTheRows()
    {
        MediaPageLayout current = MediaPageLayout.Standard with { TagListWidth = 350 };
        LayoutMenuModel rows = MediaLayoutMenu.Rows(current);
        foreach (LayoutMenuRow row in rows.Interactive)
        {
            MediaPageLayout? chosen = null;
            ContextMenuModel one = LayoutMenuBuilder.ToContextMenu(rows, picked => chosen = MediaLayoutMenu.Apply(picked.Id, current)).ToModel();
            one.Entries.Single(candidate => candidate.Id == row.Id).Invoke!();
            Assert.Equal(MediaLayoutMenu.Apply(row.Id, current), chosen);
        }
    }

    [Fact]
    public void TheMenuChecksTheMatchingPresetAndTheSwitchesOfALayoutOfTheUsersOwn()
    {
        MediaPageLayout booru = MediaPageLayout.For(MediaLayoutPreset.BooruView, MediaPageLayout.Standard);
        LayoutMenuModel rows = MediaLayoutMenu.Rows(booru);
        Assert.Equal([MediaLayoutMenu.PresetBooruId], rows.Rows.Where(row => row.Group == MediaLayoutMenu.PresetGroup && row.Checked).Select(row => row.Id));
        Assert.True(rows.Find(MediaLayoutMenu.TagListId)!.Checked);
        Assert.True(rows.Find(MediaLayoutMenu.SizeSmallId)!.Checked);
        // The groups are the exclusive choices of the context menu too.
        ContextMenuModel model = LayoutMenuBuilder.ToContextMenu(rows, _ => { }).ToModel();
        Assert.Equal([MediaLayoutMenu.PresetBooruId], model.Entries.Where(entry => entry.Group == "preset" && entry.Checked).Select(entry => entry.Id));
        // A layout that is none of the presets checks none (and never two).
        LayoutMenuModel own = MediaLayoutMenu.Rows(booru with { StatusLine = false });
        Assert.Empty(own.Rows.Where(row => row.Group == MediaLayoutMenu.PresetGroup && row.Checked));
        Assert.Empty(LayoutMenuBuilder.ToContextMenu(own, _ => { }).ToModel().Entries.Where(entry => entry.Group == "preset" && entry.Checked));
    }

    [Fact]
    public void TheCaptionsSectionUsesDistinctIconsAndMatchesTheQueueBadgeIcon()
    {
        LayoutMenuModel rows = MediaLayoutMenu.Rows(MediaPageLayout.Standard);
        string[] captionIds =
        [
            MediaLayoutMenu.CaptionNameId,
            MediaLayoutMenu.CaptionTagsId,
            MediaLayoutMenu.CaptionQueueId,
            MediaLayoutMenu.CaptionSourceId,
            MediaLayoutMenu.CaptionDetailsId
        ];
        string?[] icons = captionIds.Select(id => rows.Find(id)?.IconKey).ToArray();
        Assert.All(icons, icon => Assert.False(string.IsNullOrWhiteSpace(icon)));
        Assert.Equal(captionIds.Length, icons.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(MediaBadgeIcons.Queued, rows.Find(MediaLayoutMenu.CaptionQueueId)?.IconKey);
    }

    // ---- The page's wiring (source contracts; the page needs the asset loader, its behaviour is the media-page smoke's) ----

    [Fact]
    public void ApplyingALayoutOnlyChangesVisibilityAndSizesAndNeverPresentsTheGridAgain()
    {
        string layout = Read("Desktop/Views/Media/MediaPage.Layout.cs");
        // No presentation, no rebuild of the rows, no new count: only the plan's visibility, columns and the realized tiles' own appearance.
        Assert.DoesNotContain("Present(", layout);
        Assert.DoesNotContain("BuildAsync(", layout);
        Assert.DoesNotContain("_grid.ItemsSource", layout);
        Assert.DoesNotContain("ScheduleTagCount", layout);
        Assert.Contains("foreach (Control container in _grid.GetRealizedContainers())", layout);
        Assert.Contains("tile.Appearance = appearance;", layout);
        Assert.Contains("if (before == null || before.Tiles != plan.Tiles) ApplyTileAppearance(plan.Tiles);", layout);
        // The tag list switch is the one Tag list mode: counting starts only through it and only while the list is on.
        Assert.Contains("if (tagListChanged) SetBooruMode(layout.TagList, save: false);", layout);
        string mode = Read("Desktop/Views/Media/MediaPage.BooruMode.cs");
        Assert.Contains("if (!_booruModeOn || _lifetime.IsCancellationRequested) return;", mode);
        Assert.Contains("_layout = _layout with { TagList = on };", mode);
        // The tile only changes its own parts: no bound row is replaced and its bitmap is not reloaded.
        string tile = Read("Desktop/MediaLibraryTileView.cs");
        int start = tile.IndexOf("private void ApplyAppearance()", StringComparison.Ordinal), end = tile.IndexOf("}\n", start + 40, StringComparison.Ordinal);
        string apply = tile[start..end];
        Assert.DoesNotContain("Reset()", apply);
        Assert.DoesNotContain("LoadAsync", apply);
        Assert.DoesNotContain("DataContext =", apply);
    }

    [Fact]
    public void TheLayoutIsKeptPerProfileAndRestoredWithoutSaving() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page, session) =>
        {
            List<Task> writes = [];
            Func<MediaPageLayout, Task> saveLayout = Assert.IsType<Func<MediaPageLayout, Task>>(page.SaveLayoutAsync);
            Func<bool, Task> saveLock = Assert.IsType<Func<bool, Task>>(page.SaveLayoutLockAsync);
            page.SaveLayoutAsync = layout => { Task write = saveLayout(layout); writes.Add(write); return write; };
            page.SaveLayoutLockAsync = locked => { Task write = saveLock(locked); writes.Add(write); return write; };

            MediaPageLayout custom = MediaPageLayout.Standard with { TagList = true, TagListWidth = 260, Panel = false };
            page.ApplyLayout(custom);
            await Assert.Single(writes);
            writes.Clear();
            ContextGestures.Settle(window);

            GridSplitter grip = page.TagListHandle;
            Assert.True(grip.IsEffectivelyVisible && grip.IsEffectivelyEnabled);
            ContextGestures.CommitRender(window);
            Point start = grip.TranslatePoint(new Rect(grip.Bounds.Size).Center, window)!.Value;
            Point end = new(start.X + 24, start.Y);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            ContextGestures.Settle(window);
            Assert.Empty(writes);
            window.MouseUp(end, MouseButton.Left);
            ContextGestures.Settle(window);
            await Assert.Single(writes);
            Assert.True(page.PageLayout.TagListWidth > custom.TagListWidth);
            MediaPageLayout resized = page.PageLayout;
            writes.Clear();

            page.ApplyLayoutLock(true);
            await Assert.Single(writes);
            Config saved = Config.LoadConfig(session.ProfileDirectory);
            Assert.True(saved.MediaLayoutLocked && saved.MediaBooruMode);
            Assert.Equal(resized.Format(), saved.MediaLayout);
            using TempDirectory otherProfile = new();
            new Config().SaveConfig(otherProfile.Path);
            Config other = Config.LoadConfig(otherProfile.Path);
            Assert.False(other.MediaLayoutLocked || other.MediaBooruMode);
            Assert.NotEqual(saved.MediaLayout, other.MediaLayout);

            writes.Clear();
            page.ApplyLayoutLock(false, save: false);
            page.ApplyLayout(MediaPageLayout.Standard, save: false);
            page.RestoreLayout(MediaPageLayout.Parse(saved.MediaLayout, saved.MediaBooruMode));
            page.RestoreLayoutLock(saved.MediaLayoutLocked);
            ContextGestures.Settle(window);
            Assert.Equal(resized, page.PageLayout);
            Assert.True(page.IsLayoutLocked && grip.IsEffectivelyVisible);
            Assert.False(grip.IsEffectivelyEnabled);
            Assert.Empty(writes);
        }, duplicateBytes: false);

    [Fact]
    public void MediaViewReusesLayoutChoicesAndOverflowOpensTheSameSurface()
    {
        string layout = Read("Desktop/Views/Media/MediaPage.Layout.cs");
        string page = Read("Desktop/Views/Media/MediaPage.cs");
        string workView = Read("Desktop/Views/Media/MediaPage.WorkView.cs");
        Assert.Contains("new(\"MediaViewFlyout\", ReadMediaView, ApplyLayoutRow", layout);
        Assert.Contains("LayoutMenuBuilder.ToContextMenu(MediaLayoutMenu.Rows", layout);
        Assert.Contains("MediaLayoutMenu.Apply(rowId,", layout);
        Assert.Contains("blankItems.AddRange(LayoutMenuItems());", page);
        Assert.Contains("OpenSharedMediaMenu(row, origin);", page);
        Assert.Contains("AddItem(LayoutSubmenu(), control);", workView);
        Assert.Contains("OpenMediaView(), DispatcherPriority.Background", layout);
        Assert.Contains("ApplyLayoutPlan();", Read("Desktop/Views/Media/MediaPage.Focus.cs"));
    }

    [Fact]
    public void EveryViewAllowsTheLayoutButtonAndKeepsBothSidebarSegments()
    {
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Direct, WorkViewPolicy.Resolve("media.toolbar.layout", view)));
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Required, WorkViewPolicy.Resolve("media.toolbar.tag-list", view)));
        Assert.True(WorkViewPolicy.Get("media.toolbar.layout").OverflowOrder < WorkViewPolicy.Get("media.toolbar.focus").OverflowOrder);
        Assert.Equal(WorkViewPage.Media, WorkViewPolicy.Get("media.toolbar.layout").Page);
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Required, WorkViewPolicy.Resolve("media.toolbar.panel", view)));
        Assert.Equal("media.panel.toggle", WorkViewPolicy.Get("media.toolbar.panel").CommandId);
    }

    [Fact]
    public void TheSettingsEditorOffersTheTagListWidthAsALimitNextToTheTagCount()
    {
        string editor = Read("Desktop/Views/Settings/SettingsEditor.TagQueue.cs"), axaml = Read("Desktop/Views/Settings/SettingsEditor.axaml");
        Assert.Contains("Config.MediaTagListWidthMinimum, Config.MediaTagListWidthMaximum", editor);
        Assert.Contains("TagListWidth = tagListWidth, TagListHeight = tagListHeight, PanelWidth = panelWidth, TileGap = tileGap", editor);
        Assert.Contains("MediaTileGapInput, MediaTileGap,", editor);
        Assert.Contains("x:Name=\"MediaTileGapInput\"", axaml);
        Assert.Equal((8, 0, 32), (Config.MediaTileGapDefault, Config.MediaTileGapMinimum, Config.MediaTileGapMaximum));
        Assert.Contains("MediaTagListWidthInput, MediaTagListWidth,", editor); // part of the numeric validation list
        Assert.Contains("x:Name=\"MediaTagListWidthInput\"", axaml);
        Assert.True(axaml.IndexOf("MediaTagListTopInput", StringComparison.Ordinal) < axaml.IndexOf("MediaTagListWidthInput", StringComparison.Ordinal));
        Assert.Equal((256, 180, 480), (Config.MediaTagListWidthDefault, Config.MediaTagListWidthMinimum, Config.MediaTagListWidthMaximum));
    }

    // ---- M1: the width of the settings page reaches the saved layout without a stale draft rolling a dragged width back ----

    private static Config LiveWithWidth(int width, MediaTagListSide side = MediaTagListSide.Left) =>
        new() { MediaLayout = (MediaPageLayout.Standard with { TagListWidth = width, TagListSide = side }).Format() };

    private static int WidthOf(Config config) => MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode).TagListWidth;

    private static Config DraftWithBox(Config live, int box)
    {
        Config draft = live.Clone(); // a fresh draft captures the loaded width as its baseline
        draft.MediaLayout = (MediaPageLayout.Parse(draft.MediaLayout, draft.MediaBooruMode) with { TagListWidth = box }).Format();
        return draft;
    }

    [Fact]
    public void SavingAChangedTagListWidthBoxTakesOnlyTheWidthOverAndKeepsTheRestOfTheLiveLayout()
    {
        Config live = LiveWithWidth(256);
        Config draft = DraftWithBox(live, 300);
        Assert.Equal(256, draft.SettingsBaselineMediaTagListWidth);
        // The person switched the side from the media page while the settings were open: the stale draft must not bring the old side back.
        live.MediaLayout = (MediaPageLayout.Parse(live.MediaLayout, false) with { TagListSide = MediaTagListSide.Right }).Format();
        live.CopySettingsFieldsFrom(draft);
        MediaPageLayout saved = MediaPageLayout.Parse(live.MediaLayout, live.MediaBooruMode);
        Assert.Equal(300, saved.TagListWidth);
        Assert.Equal(MediaTagListSide.Right, saved.TagListSide);
    }

    [Fact]
    public void SavingWithTheTagListWidthBoxUntouchedKeepsTheWidthTheHandleSetWhileTheSettingsWereOpen()
    {
        Config live = LiveWithWidth(256);
        Config draft = live.Clone(); // loaded with 256, the box is never touched
        draft.RecheckTimer = 120;
        // The drag on the media page committed 340 in the meantime.
        live.MediaLayout = (MediaPageLayout.Parse(live.MediaLayout, false) with { TagListWidth = 340 }).Format();
        live.CopySettingsFieldsFrom(draft);
        Assert.Equal(340, WidthOf(live));
        Assert.Equal(120, live.RecheckTimer);
    }

    [Fact]
    public void ABoxChangedBackToTheLiveWidthAndADraftWithoutABaselineLeaveTheLayoutAlone()
    {
        Config live = LiveWithWidth(300);
        Config bare = live.Clone();
        bare.SettingsBaselineMediaTagListWidth = null; // built by hand: compared with the live value
        bare.MediaLayout = (MediaPageLayout.Parse(bare.MediaLayout, false) with { TagListWidth = 300 }).Format();
        live.CopySettingsFieldsFrom(bare);
        Assert.Equal(300, WidthOf(live));
        bare.MediaLayout = (MediaPageLayout.Parse(bare.MediaLayout, false) with { TagListWidth = 210 }).Format();
        live.CopySettingsFieldsFrom(bare);
        Assert.Equal(210, WidthOf(live));
    }

    [Fact]
    public void TheTagListWidthBaselineIsDraftStateAndNeverSaved()
    {
        Config draft = LiveWithWidth(333).Clone();
        Assert.Equal(333, draft.SettingsBaselineMediaTagListWidth);
        Assert.DoesNotContain(nameof(Config.SettingsBaselineMediaTagListWidth), JsonSerializer.Serialize(draft, ConfigJsonContext.Default.Config));
    }

    [Fact]
    public void ASavedTagListWidthSurvivesSavingAndLoadingTheSettings()
    {
        using TempDirectory directory = new();
        Config live = LiveWithWidth(256);
        live.CopySettingsFieldsFrom(DraftWithBox(live, 417));
        live.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(ProfileOrigin.ExistingValid, loaded.Origin);
        Assert.Equal(417, WidthOf(loaded));
    }

    [Fact]
    public void AChangedTileGapBoxTakesOnlyTheGapOverAndAnUntouchedBoxKeepsANewerLayoutChoice()
    {
        Config live = new() { MediaLayout = (MediaPageLayout.Standard with { TileGap = 8, Caption = MediaTileCaption.Name }).Format() };
        Config draft = live.Clone();
        Assert.Equal(8, draft.SettingsBaselineMediaTileGap);
        draft.MediaLayout = (MediaPageLayout.Parse(draft.MediaLayout, false) with { TileGap = 16 }).Format();
        live.MediaLayout = (MediaPageLayout.Parse(live.MediaLayout, false) with { TileGap = 12, Caption = MediaTileCaption.All }).Format();
        live.CopySettingsFieldsFrom(draft);
        Assert.Equal((16, MediaTileCaption.All), (GapOf(live), MediaPageLayout.Parse(live.MediaLayout, false).Caption));

        Config untouched = live.Clone();
        untouched.RecheckTimer = 90;
        live.MediaLayout = (MediaPageLayout.Parse(live.MediaLayout, false) with { TileGap = 24 }).Format();
        live.CopySettingsFieldsFrom(untouched);
        Assert.Equal(24, GapOf(live));
        Assert.Equal(90, live.RecheckTimer);
    }

    [Fact]
    public void TheTileGapBaselineIsDraftStateAndNeverSaved()
    {
        Config draft = new Config { MediaLayout = (MediaPageLayout.Standard with { TileGap = 12 }).Format() }.Clone();
        Assert.Equal(12, draft.SettingsBaselineMediaTileGap);
        Assert.DoesNotContain(nameof(Config.SettingsBaselineMediaTileGap), JsonSerializer.Serialize(draft, ConfigJsonContext.Default.Config));
    }

    private static int GapOf(Config config) => MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode).TileGap;

    [Fact]
    public void TheEditorKeepsTheLoadedWidthAsBaselineAndTheShellShowsAChangedWidthLive()
    {
        string editor = Read("Desktop/Views/Settings/SettingsEditor.TagQueue.cs"), media = Read("Desktop/Shell/MainWindow.Media.cs"),
            shell = Read("Desktop/Shell/MainWindow.axaml.cs"), page = Read("Desktop/Views/Media/MediaPage.Layout.cs");
        Assert.Contains("MediaPageLayout layout = MediaPageLayout.Parse(config.MediaLayout, config.MediaBooruMode);", editor);
        Assert.Contains("if (captureBaseline)", editor); // a section reset loads the defaults into the box but keeps the loaded baseline
        Assert.Contains("_initialMediaTagListWidth = layout.TagListWidth;", editor);
        Assert.Contains("candidate.SettingsBaselineMediaTagListWidth = _initialMediaTagListWidth;", editor);
        Assert.Contains("candidate.SettingsBaselineMediaTileGap = _initialMediaTileGap;", editor);
        Assert.Contains("frozen.SettingsBaselineMediaTagListWidth = settings.SettingsBaselineMediaTagListWidth;", Read("Desktop/DesktopSessionHost.cs"));
        Assert.Contains("frozen.SettingsBaselineMediaTileGap = settings.SettingsBaselineMediaTileGap;", Read("Desktop/DesktopSessionHost.cs"));
        Assert.Contains("ApplyMediaLayoutAfterSettings(mediaTagListWidthBefore, mediaTagListHeightBefore, mediaTileGapBefore);", shell);
        Assert.Contains("_mediaPage?.ApplySavedTagListSize(width != widthBefore ? width : null, height != heightBefore ? height : null);", media);
        Assert.Contains("ApplyLayout(_layout with { TagListWidth = width ?? _layout.TagListWidth, TagListHeight = height ?? _layout.TagListHeight }, save: false);", page);
    }

    // ---- The texts ----

    private static readonly string[] Keys =
    [
        "media.tagList", "media.tagList.tip", "settings.limits.mediaTagListTop", "settings.limits.mediaTagListWidth", "settings.limits.mediaTagListWidth.hint", "media.layout.name", "media.layout.tip", "media.layout.menuName",
        "media.layout.side.left", "media.layout.side.right", "media.layout.side.top", "media.layout.side.bottom",
        "media.layout.tagList.close", "media.layout.tagList.resizeHeight", "settings.limits.mediaTagListHeight", "settings.limits.mediaTagListHeight.hint",
        "media.layout.chips", "media.layout.status",
        "media.layout.caption.name", "media.layout.caption.tags", "media.layout.caption.queue", "media.layout.caption.source", "media.layout.caption.details",
        "settings.limits.mediaTileGap", "settings.limits.mediaTileGap.hint",
        "media.layout.size.small", "media.layout.size.medium", "media.layout.size.large",
        "media.layout.preset.standard", "media.layout.preset.booru", "media.layout.preset.gridSidebar", "media.layout.reset", "media.layout.resize"
    ];

    [Fact]
    public void EveryLanguageHasTheTagListAndLayoutTextsAndNoneStillSaysBooruMode()
    {
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            foreach (string key in Keys)
            {
                string text = Texts.T(key);
                Assert.True(text != key && text.Length > 0, code + ": " + key);
            }
            // The switch and its tooltip are named for the tag list, not for a "Booru mode"; "Booru" stays only in the one preset that names the booru view.
            Assert.DoesNotContain("Booru", Texts.T("media.tagList"));
            Assert.DoesNotContain("Booru", Texts.T("settings.limits.mediaTagListTop"));
            Assert.Contains("Booru", Texts.T("media.layout.preset.booru"));
            Assert.NotEqual(Texts.T("media.tagList"), Texts.T("media.layout.name"));
        }
        Texts.SetLanguage("en");
        Assert.Equal("Tag list", Texts.T("media.tagList"));
        Assert.Equal("Layout", Texts.T("media.layout.name"));
        Texts.SetLanguage("de");
        Assert.Equal("Tag-Liste", Texts.T("media.tagList"));
        Assert.Equal("Raster + Medienleiste", Texts.T("media.layout.preset.gridSidebar"));
        // The old keys are gone from every pack and the catalog.
        Assert.Equal("media.booruMode", Texts.T("media.booruMode"));
    }

    [Fact]
    public void EveryLanguageFormatsTheAlbumScopeWithoutALiteralCross()
    {
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            string raw = Texts.T("media.albums.scope");
            Assert.DoesNotContain("×", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("✕", raw, StringComparison.Ordinal);
            string formatted = Texts.T("media.albums.scope", "TestAlbum");
            Assert.Contains("TestAlbum", formatted, StringComparison.Ordinal);
            Assert.DoesNotContain("×", formatted, StringComparison.Ordinal);
        }
    }
}
