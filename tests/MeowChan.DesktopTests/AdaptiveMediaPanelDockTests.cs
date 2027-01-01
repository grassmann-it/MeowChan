using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tags;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class AdaptiveMediaPanelDockTests : IDisposable
{
    [Fact]
    public void DockEdgesUseFourDistinctPanelIcons()
    {
        PanelDragEdge[] order = [PanelDragEdge.Left, PanelDragEdge.Right, PanelDragEdge.Top, PanelDragEdge.Bottom];
        Assert.Equal(new[] { "panel-left", "panel-right", "panel-top", "panel-bottom" }, order.Select(PanelDragZones.Icon));
    }

    public AdaptiveMediaPanelDockTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    // ---- 1. Shared pure rule (thresholds, hysteresis, height, placement) ----

    [Fact]
    public void SharedRuleUsesSymmetricWidthHysteresisBoundedByHardMinimum()
    {
        const double nominal = 1000;
        const double hardMin = 898;

        // Initial pass uses nominal threshold.
        Assert.Equal(1000, AdaptiveMediaDockRules.SideWidthThreshold(nominal, hardMin, currentlyOnSide: null));
        Assert.False(AdaptiveMediaDockRules.FitsOnSide(999, nominal, hardMin, currentlyOnSide: null));
        Assert.True(AdaptiveMediaDockRules.FitsOnSide(1000, nominal, hardMin, currentlyOnSide: null));

        // While on the side, stays on the side down to nominal - 32 (968), never below hardMin.
        Assert.Equal(968, AdaptiveMediaDockRules.SideWidthThreshold(nominal, hardMin, currentlyOnSide: true));
        Assert.True(AdaptiveMediaDockRules.FitsOnSide(968, nominal, hardMin, currentlyOnSide: true));
        Assert.False(AdaptiveMediaDockRules.FitsOnSide(967, nominal, hardMin, currentlyOnSide: true));

        // While at bottom/collapsed, returns to side only at nominal + 32 (1032).
        Assert.Equal(1032, AdaptiveMediaDockRules.SideWidthThreshold(nominal, hardMin, currentlyOnSide: false));
        Assert.False(AdaptiveMediaDockRules.FitsOnSide(1031, nominal, hardMin, currentlyOnSide: false));
        Assert.True(AdaptiveMediaDockRules.FitsOnSide(1032, nominal, hardMin, currentlyOnSide: false));

        // When nominal equals hardMin, leaving side never drops below hardMin.
        Assert.Equal(898, AdaptiveMediaDockRules.SideWidthThreshold(898, 898, currentlyOnSide: true));
        Assert.Equal(930, AdaptiveMediaDockRules.SideWidthThreshold(898, 898, currentlyOnSide: false));
    }

    [Fact]
    public void SharedRuleAppliesHeightThresholdsHysteresisAndClamping()
    {
        double nominalHeight = AdaptiveMediaDockRules.ContentMinimumHeight
            + AdaptiveMediaDockRules.GripHeight
            + AdaptiveMediaDockRules.BottomHeightMinimum; // 296 + 18 + 160 = 474

        Assert.Equal(474, nominalHeight);
        Assert.Equal(474, AdaptiveMediaDockRules.BottomHeightThreshold(currentlyAtBottom: null));
        Assert.Equal(458, AdaptiveMediaDockRules.BottomHeightThreshold(currentlyAtBottom: true));
        Assert.Equal(490, AdaptiveMediaDockRules.BottomHeightThreshold(currentlyAtBottom: false));

        Assert.False(AdaptiveMediaDockRules.FitsAtBottom(473));
        Assert.True(AdaptiveMediaDockRules.FitsAtBottom(474));
        Assert.True(AdaptiveMediaDockRules.FitsAtBottom(458, currentlyAtBottom: true));
        Assert.False(AdaptiveMediaDockRules.FitsAtBottom(457, currentlyAtBottom: true));
        Assert.False(AdaptiveMediaDockRules.FitsAtBottom(489, currentlyAtBottom: false));
        Assert.True(AdaptiveMediaDockRules.FitsAtBottom(490, currentlyAtBottom: false));

        // Effective height clamps to [160, available - contentMin - grip].
        Assert.Equal(340, AdaptiveMediaDockRules.ClampBottomHeight(double.NaN));
        Assert.Equal(160, AdaptiveMediaDockRules.ClampBottomHeight(40));
        Assert.Equal(1200, AdaptiveMediaDockRules.ClampBottomHeight(5000));
        Assert.Equal(280, AdaptiveMediaDockRules.EffectiveBottomHeight(280, availableHeight: 780));
        Assert.Equal(186, AdaptiveMediaDockRules.EffectiveBottomHeight(360, availableHeight: 500)); // 500 - 296 - 18 = 186
    }

    [Fact]
    public void BottomContentWaitsForReturnRoomBeforePuttingPreviewBesideDetails()
    {
        Assert.False(AdaptiveMediaDockRules.FitsHorizontalContent(479, null));
        Assert.True(AdaptiveMediaDockRules.FitsHorizontalContent(480, null));
        Assert.True(AdaptiveMediaDockRules.FitsHorizontalContent(480, true));
        Assert.False(AdaptiveMediaDockRules.FitsHorizontalContent(479, true));
        Assert.False(AdaptiveMediaDockRules.FitsHorizontalContent(487, false));
        Assert.True(AdaptiveMediaDockRules.FitsHorizontalContent(488, false));
    }

    [Fact]
    public void SharedRuleResolvesAutoRightBottomAndManualClose()
    {
        // Manually closed stays closed regardless of dimensions or placement.
        foreach (MediaSidebarPlacement placement in Enum.GetValues<MediaSidebarPlacement>())
        {
            AdaptiveMediaDockPlan closed = AdaptiveMediaDockRules.Resolve(
                panelEnabled: false, placement, hostWidth: 1920, nominalSideWidth: 1000, hardMinimumSideWidth: 898,
                availableHeight: 800, desiredBottomHeight: 280);
            Assert.Equal(AdaptiveMediaDockSlot.None, closed.Slot);
            Assert.False(closed.IsCollapsed);
        }

        // Auto: wide -> Side (even when short), narrow+tall -> Bottom, narrow+short -> None (collapsed).
        Assert.Equal(AdaptiveMediaDockSlot.Side, AdaptiveMediaDockRules.Resolve(
            true, MediaSidebarPlacement.Auto, 1280, 1000, 898, availableHeight: 360, desiredBottomHeight: 280).Slot);
        AdaptiveMediaDockPlan autoBottom = AdaptiveMediaDockRules.Resolve(
            true, MediaSidebarPlacement.Auto, 950, 1000, 898, availableHeight: 760, desiredBottomHeight: 300);
        Assert.Equal(AdaptiveMediaDockSlot.Bottom, autoBottom.Slot);
        Assert.Equal(300, autoBottom.BottomHeight);
        Assert.False(autoBottom.IsCollapsed);

        AdaptiveMediaDockPlan autoCollapsed = AdaptiveMediaDockRules.Resolve(
            true, MediaSidebarPlacement.Auto, 950, 1000, 898, availableHeight: 360, desiredBottomHeight: 300);
        Assert.Equal(AdaptiveMediaDockSlot.None, autoCollapsed.Slot);
        Assert.True(autoCollapsed.CollapsedByWidth);
        Assert.True(autoCollapsed.CollapsedByHeight);

        // Right: wide -> Side, narrow -> None (CollapsedByWidth only, never Bottom).
        AdaptiveMediaDockPlan rightNarrow = AdaptiveMediaDockRules.Resolve(
            true, MediaSidebarPlacement.Right, 950, 1000, 898, availableHeight: 760, desiredBottomHeight: 280);
        Assert.Equal(AdaptiveMediaDockSlot.None, rightNarrow.Slot);
        Assert.True(rightNarrow.CollapsedByWidth);
        Assert.False(rightNarrow.CollapsedByHeight);

        // Bottom: tall -> Bottom (even when wide), short -> None (CollapsedByHeight).
        AdaptiveMediaDockPlan bottomWide = AdaptiveMediaDockRules.Resolve(
            true, MediaSidebarPlacement.Bottom, 1920, 1000, 898, availableHeight: 760, desiredBottomHeight: 320);
        Assert.Equal(AdaptiveMediaDockSlot.Bottom, bottomWide.Slot);
        Assert.Equal(320, bottomWide.BottomHeight);
        AdaptiveMediaDockPlan topWide = AdaptiveMediaDockRules.Resolve(
            true, MediaSidebarPlacement.Top, 1920, 1000, 898, availableHeight: 760, desiredBottomHeight: 320);
        Assert.Equal(AdaptiveMediaDockSlot.Top, topWide.Slot);
        Assert.Equal(bottomWide.BottomHeight, topWide.BottomHeight);
        AdaptiveMediaDockPlan bottomShort = AdaptiveMediaDockRules.Resolve(
            true, MediaSidebarPlacement.Bottom, 1920, 1000, 898, availableHeight: 360, desiredBottomHeight: 320);
        Assert.Equal(AdaptiveMediaDockSlot.None, bottomShort.Slot);
        Assert.True(bottomShort.CollapsedByHeight);
    }

    [Theory]
    [InlineData(MediaSidebarPlacement.Bottom)]
    [InlineData(MediaSidebarPlacement.Top)]
    public void AutomaticHeightTracksAvailablePageRoomAndPreservesManualSizes(MediaSidebarPlacement placement)
    {
        AdaptiveMediaDockState state = new();
        double Height(double room, int saved = 340, bool manual = false, int percent = Config.MediaDockAutoHeightPercentDefault) =>
            state.Resolve(true, placement, 1920, 1000, 898, room, saved,
                heightPercent: percent, manualHeight: manual).BottomHeight;
        Assert.Equal(45, new Config().MediaDockAutoHeightPercent);
        Assert.Equal(340, Height(756));
        Assert.Equal(340, Height(850, percent: 40));
        Assert.Equal(540, Height(1200));
        Assert.Equal(240, Height(1200, percent: 20));
        Assert.Equal(720, Height(1200, percent: 60));
        Assert.Equal(186, Height(500));
        Assert.Equal(1200, Height(4000));
        Assert.Equal(340, Height(1200, manual: true));
        Assert.Equal(336, Height(1200, saved: 336));
        state.DragBottomHeight = 340;
        Assert.Equal(340, Height(1200));
        state.ClearDrag();
        Assert.Equal(540, Height(1200));
    }

    // ---- 2. Persistence & separation from shared MediaLayout.PanelWidth ----

    [Fact]
    public void PerPageDockHeightsAndPlacementsPersistSeparatelyFromSharedPanelWidth()
    {
        Config defaults = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.Equal(MediaSidebarPlacement.Auto, defaults.MediaPanelPlacement);
        Assert.Equal(340, defaults.MediaPanelDockHeight);
        Assert.Equal(MediaSidebarPlacement.Auto, defaults.ReaderMediaSidebarPlacement);
        Assert.Equal(340, defaults.ReaderMediaSidebarDockHeight);
        Assert.Equal(MediaSidebarPlacement.Auto, defaults.TaggingPanelPlacement);
        Assert.Equal(340, defaults.TaggingPanelDockHeight);
        Assert.Equal(MediaSidebarPlacement.Auto, defaults.BooruMediaSidebarPlacement);
        Assert.Equal(340, defaults.BooruMediaSidebarDockHeight);

        MediaPageLayout sharedLayout = MediaPageLayout.Standard with { PanelWidth = 412 };
        Config source = new()
        {
            MediaLayout = sharedLayout.Format(),
            MediaPanelPlacement = MediaSidebarPlacement.Bottom,
            MediaPanelDockHeight = 340,
            MediaPanelDockHeightManual = true,
            ReaderMediaSidebarDockHeightManual = true,
            TaggingPanelDockHeightManual = true,
            BooruMediaSidebarDockHeightManual = true,
            ReaderMediaSidebarWidth = 520,
            ReaderMediaSidebarPlacement = MediaSidebarPlacement.Right,
            ReaderMediaSidebarDockHeight = 220,
            TaggingPanelPlacement = MediaSidebarPlacement.Bottom,
            TaggingPanelDockHeight = 312,
            BooruMediaSidebarPlacement = MediaSidebarPlacement.Right,
            BooruMediaSidebarDockHeight = 264,
            DownloadsInspectorClosedWide = true,
            BooruMediaSidebarClosedWide = true,
            BooruMediaStageWidth = 504
        };
        source.Validate();

        Config clone = source.Clone();
        Config copied = new();
        copied.CopyFrom(clone);
        JsonObject exported = SettingsTransfer.Export(copied, "1.2.0");
        SettingsImportResult importedResult = SettingsTransfer.TryImport(exported.ToJsonString());
        Assert.Equal(SettingsImportError.None, importedResult.Error);
        Config imported = Assert.IsType<Config>(importedResult.Settings);

        foreach (Config candidate in new[] { clone, copied, imported,
            JsonSerializer.Deserialize(JsonSerializer.Serialize(source, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)! })
        {
            Assert.Equal(412, MediaPageLayout.Parse(candidate.MediaLayout, candidate.MediaBooruMode).PanelWidth);
            Assert.Equal(MediaSidebarPlacement.Bottom, candidate.MediaPanelPlacement);
            Assert.Equal(340, candidate.MediaPanelDockHeight);
            Assert.True(candidate.MediaPanelDockHeightManual);
            Assert.True(candidate.ReaderMediaSidebarDockHeightManual);
            Assert.True(candidate.TaggingPanelDockHeightManual);
            Assert.True(candidate.BooruMediaSidebarDockHeightManual);
            Assert.Equal(520, candidate.ReaderMediaSidebarWidth);
            Assert.Equal(MediaSidebarPlacement.Right, candidate.ReaderMediaSidebarPlacement);
            Assert.Equal(220, candidate.ReaderMediaSidebarDockHeight);
            Assert.Equal(MediaSidebarPlacement.Bottom, candidate.TaggingPanelPlacement);
            Assert.Equal(312, candidate.TaggingPanelDockHeight);
            Assert.Equal(MediaSidebarPlacement.Right, candidate.BooruMediaSidebarPlacement);
            Assert.Equal(264, candidate.BooruMediaSidebarDockHeight);
            Assert.Equal(504, candidate.BooruMediaStageWidth);
            Assert.True(candidate.DownloadsInspectorClosedWide);
            Assert.True(candidate.BooruMediaSidebarClosedWide);
        }

        // Direct view preferences survive a SettingsEditor draft copy untouched.
        Config settingsDraft = new();
        copied.CopySettingsFieldsFrom(settingsDraft);
        Assert.Equal(MediaSidebarPlacement.Bottom, copied.MediaPanelPlacement);
        Assert.Equal(340, copied.MediaPanelDockHeight);
        Assert.Equal(MediaSidebarPlacement.Right, copied.ReaderMediaSidebarPlacement);
        Assert.Equal(220, copied.ReaderMediaSidebarDockHeight);
        Assert.Equal(MediaSidebarPlacement.Bottom, copied.TaggingPanelPlacement);
        Assert.Equal(312, copied.TaggingPanelDockHeight);
        Assert.Equal(MediaSidebarPlacement.Right, copied.BooruMediaSidebarPlacement);
        Assert.Equal(264, copied.BooruMediaSidebarDockHeight);
        Assert.Equal(504, copied.BooruMediaStageWidth);
        Assert.True(copied.DownloadsInspectorClosedWide);
        Assert.True(copied.BooruMediaSidebarClosedWide);
        settingsDraft.WideSidebarResetRequested = true;
        copied.CopySettingsFieldsFrom(settingsDraft);
        Assert.False(copied.DownloadsInspectorClosedWide);
        Assert.False(copied.BooruMediaSidebarClosedWide);

        // Strict import rejects out-of-range heights and unknown placement names.
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"MediaPanelDockHeight":159}""").Error);
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"ReaderMediaSidebarDockHeight":1201}""").Error);
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"TaggingPanelDockHeight":159}""").Error);
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruMediaSidebarDockHeight":1201}""").Error);
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"MediaPanelPlacement":"Floating"}""").Error);
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"TaggingPanelPlacement":"Floating"}""").Error);
        Assert.Equal(SettingsImportError.OutOfRange,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruMediaSidebarPlacement":"Floating"}""").Error);
        Assert.Equal(MediaSidebarPlacement.Left,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"BooruMediaSidebarPlacement":"Left"}""").Settings!.BooruMediaSidebarPlacement);
    }

    [Theory]
    [InlineData(MediaSidebarPlacement.Left)]
    [InlineData(MediaSidebarPlacement.FixedRight)]
    public void DockLockAndFixedTaggingEdgeSurviveReloadAndSettingsTransfer(MediaSidebarPlacement edge)
    {
        Config defaults = JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!;
        Assert.False(defaults.ReaderMediaSidebarLayoutLocked);
        Assert.False(defaults.TaggingPanelLayoutLocked);
        Assert.False(defaults.BooruMediaSidebarLayoutLocked);
        Config legacy = JsonSerializer.Deserialize("""{"TaggingPanelPlacement":"Right"}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal(MediaSidebarPlacement.Right, legacy.TaggingPanelPlacement);

        using TempDirectory profile = new();
        Config config = new()
        {
            MediaLayout = (MediaPageLayout.Standard with { PanelSide = MediaPanelSide.Right }).Format(),
            ReaderMediaSidebarSide = Config.ReaderMediaSidebarSideLeft,
            ReaderMediaSidebarPlacement = MediaSidebarPlacement.Right,
            ReaderMediaSidebarLayoutLocked = true,
            TaggingPanelPlacement = edge,
            TaggingPanelLayoutLocked = true,
            BooruMediaSidebarPlacement = MediaSidebarPlacement.Bottom,
            BooruMediaSidebarLayoutLocked = true
        };
        config.SaveConfig(profile.Path);
        Config loaded = Config.LoadConfig(profile.Path);
        SettingsImportResult transfer = SettingsTransfer.TryImport(SettingsTransfer.Export(loaded, "1.2.0").ToJsonString());
        Assert.Equal(SettingsImportError.None, transfer.Error);
        Config copied = new();
        copied.CopyFrom(config.Clone());

        foreach (Config restored in new[] { loaded, Assert.IsType<Config>(transfer.Settings), copied })
        {
            Assert.True(restored.ReaderMediaSidebarLayoutLocked);
            Assert.Equal(MediaSidebarPlacement.Right, restored.ReaderMediaSidebarPlacement);
            Assert.Equal(Config.ReaderMediaSidebarSideLeft, restored.ReaderMediaSidebarSide);
            Assert.True(restored.TaggingPanelLayoutLocked);
            Assert.Equal(edge, restored.TaggingPanelPlacement);
            Assert.True(restored.BooruMediaSidebarLayoutLocked);
            Assert.Equal(MediaSidebarPlacement.Bottom, restored.BooruMediaSidebarPlacement);
            Assert.Equal(MediaPanelSide.Right, MediaPageLayout.Parse(restored.MediaLayout, restored.MediaBooruMode).PanelSide);
        }
    }

    [Fact]
    public void AdaptiveDockLocalizationKeysExistInBuiltInsAndAllBundledPacks()
    {
        string[] keys =
        [
            "media.layout.panel.collapsedHeight",
            "media.sidebar.placement",
            "media.sidebar.dock.resize",
            "media.sidebar.dock.resizeHint",
            "reader.sidebar.collapsedHeight"
        ];
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
            {
                string value = Texts.T(key, 480);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: {key}");
                Assert.NotEqual(key, value);
                if (code != "en")
                    Assert.NotEqual(BuiltInCatalog.English[key], Texts.Own(key));
            }
        }
    }

    [Fact]
    public void MediaUnifiedPlacementLocalizationKeysExistInBuiltInsAndAllBundledPacks()
    {
        string[] keys =
        [
            "media.layout.dockLeft",
            "media.layout.dockRight",
            "media.layout.dockBottom",
            "media.layout.lockedDrag",
            "media.layout.panelSide.left",
            "media.layout.panelSide.right",
            "media.layout.panelPlacement.bottom",
            "media.layout.panelPlacement.auto",
            "media.layout.panelPlacement.needsPanel",
            "media.layout.panelPlacement.needsWidth",
            "media.layout.panelPlacement.needsHeight"
        ];
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
            {
                string value = Texts.T(key, 1000);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: {key}");
                Assert.NotEqual(key, value);
                if (code != "en")
                    Assert.NotEqual(BuiltInCatalog.English[key], Texts.Own(key));
            }
        }
    }

    [Fact]
    public void MediaLayoutLockLocalizationKeysExistInBuiltInsAndAllBundledPacks()
    {
        string[] keys =
        [
            "media.layout.lock",
            "media.layout.lockHelp",
            "media.layout.lockedReason",
            "media.layout.reset.locked"
        ];
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
            {
                string value = Texts.T(key);
                Assert.False(string.IsNullOrWhiteSpace(value), $"{code}: {key}");
                Assert.NotEqual(key, value);
                if (code != "en")
                    Assert.NotEqual(BuiltInCatalog.English[key], Texts.Own(key));
            }
        }
    }

    [Fact]
    public void DockHeadingsAndHintsExistInAllTwelveLanguages()
    {
        string[] keys =
        [
            "media.layout.panelDrag.hint", "media.layout.tagListDrag.hint",
            "archive.threadList.left", "archive.threadList.right", "archive.threadList.dragHint"
        ];
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
            {
                Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), code);
                if (code != "en") Assert.NotEqual(BuiltInCatalog.English[key], Texts.Own(key));
            }
        }
    }

    [Fact]
    public void MediaPanelDragDefaultsOnAndAnExplicitOffSurvivesProfileAndSettingsTransfer()
    {
        Assert.True(JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!.MediaPanelDrag);
        Config source = new() { MediaPanelDrag = false };
        Config restored = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(source, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Assert.False(restored.MediaPanelDrag);
        Config copy = new();
        copy.CopyFrom(restored.Clone());
        Assert.False(copy.MediaPanelDrag);
        copy.CopySettingsFieldsFrom(new Config());
        Assert.False(copy.MediaPanelDrag);
        SettingsImportResult imported = SettingsTransfer.TryImport(SettingsTransfer.Export(copy, "1.2.0").ToJsonString());
        Assert.Equal(SettingsImportError.None, imported.Error);
        Assert.False(Assert.IsType<Config>(imported.Settings).MediaPanelDrag);
        Assert.Equal(SettingsImportError.InvalidJson,
            SettingsTransfer.TryImport("""{"SchemaVersion":1,"MediaPanelDrag":"false"}""").Error);
    }

    [Theory]
    [InlineData(2560, 1440, 440)]
    [InlineData(1920, 1000, 437.92)]
    [InlineData(1380, 770, 313.72)]
    [InlineData(960, 840, 217.12)]
    [InlineData(900, 840, 203.32)]
    [InlineData(640, 900, 144)]
    [InlineData(300, 180, 94.666667)]
    public void PanelDragHitRuleUsesFullHeightSidesAndLeavesTheCenterFree(double width, double height, double sideWidth)
    {
        const double inset = 8;
        Size area = new(width, height);
        var bounds = Enum.GetValues<PanelDragEdge>().ToDictionary(edge => edge, edge => PanelDragZones.ZoneBounds(area, edge));
        Rect left = bounds[PanelDragEdge.Left], right = bounds[PanelDragEdge.Right];
        Rect top = bounds[PanelDragEdge.Top], bottom = bounds[PanelDragEdge.Bottom];
        Assert.Equal(inset, left.Left);
        Assert.Equal(width - inset, right.Right, 6);
        Assert.Equal(sideWidth, left.Width, 6);
        Assert.Equal(sideWidth, right.Width, 6);
        foreach (Rect side in new[] { left, right })
        {
            Assert.Equal(inset, side.Top);
            Assert.Equal(height - inset, side.Bottom);
        }
        Assert.Equal(inset, top.Top);
        Assert.Equal(height - inset, bottom.Bottom, 6);
        foreach (Rect horizontal in new[] { top, bottom })
        {
            Assert.Equal(inset, horizontal.Left - left.Right, 6);
            Assert.Equal(inset, right.Left - horizontal.Right, 6);
            Assert.Equal(Math.Min(380, (height - 2 * inset) * .28), horizontal.Height, 6);
        }
        foreach ((PanelDragEdge edge, Rect zone) in bounds)
        {
            Assert.True(zone.Width > 0 && zone.Height > 0);
            Assert.True(zone.Left > 0 && zone.Top > 0 && zone.Right < width && zone.Bottom < height);
            foreach ((PanelDragEdge other, Rect candidate) in bounds)
            {
                if (other != edge)
                    Assert.True(zone.Right < candidate.Left || zone.Left > candidate.Right
                        || zone.Bottom < candidate.Top || zone.Top > candidate.Bottom);
            }
            bool horizontal = edge is PanelDragEdge.Top or PanelDragEdge.Bottom;
            Point center = zone.Center;
            Assert.Equal(edge, PanelDragZones.HitTest(area, center, sideFits: true, bottomFits: true));
            Assert.Equal(edge, PanelDragZones.HitTest(area, center, sideFits: !horizontal, bottomFits: horizontal));
            Assert.Null(PanelDragZones.HitTest(area, center, sideFits: horizontal, bottomFits: !horizontal));
        }
        Assert.Equal(PanelDragEdge.Left, PanelDragZones.HitTest(area, new Point(inset + 2, inset + 2), true, true));
        Assert.Equal(PanelDragEdge.Right, PanelDragZones.HitTest(area, new Point(width - inset - 2, height - inset - 2), true, true));
        Assert.Equal(PanelDragEdge.Top, PanelDragZones.HitTest(area, new Point(width / 2, inset + 2), true, true));
        Assert.Null(PanelDragZones.HitTest(area, new Point(left.Right + inset / 2, inset + 2), true, true));
        Assert.Null(PanelDragZones.HitTest(area, new Point(width / 2, height / 2), true, true));
        Assert.Null(PanelDragZones.HitTest(area, new Point(-1, height / 2), true, true));
        Assert.Null(PanelDragZones.HitTest(area, new Point(width / 2, height + 1), true, true));
        Assert.Null(PanelDragZones.HitTest(default, default, true, true));
    }

    [Theory]
    [InlineData(960)]
    [InlineData(640)]
    public void PanelDragHorizontalZonesUseTheSpaceOfMissingSides(double width)
    {
        Size area = new(width, 700);
        Point upperLeft = new(10, 10), upperRight = new(width - 10, 10);
        Assert.Equal(default, PanelDragZones.ZoneBounds(area, PanelDragEdge.Left, includeLeft: false));
        Assert.Equal(default, PanelDragZones.ZoneBounds(area, PanelDragEdge.Right, sideFits: false));
        Rect right = PanelDragZones.ZoneBounds(area, PanelDragEdge.Right);
        foreach (PanelDragEdge edge in new[] { PanelDragEdge.Top, PanelDragEdge.Bottom })
        {
            Rect oneSide = PanelDragZones.ZoneBounds(area, edge, includeLeft: false);
            Assert.Equal(8, oneSide.Left);
            Assert.Equal(right.Left - 8, oneSide.Right, 6);
            Rect noSides = PanelDragZones.ZoneBounds(area, edge, sideFits: false);
            Assert.Equal(8, noSides.Left);
            Assert.Equal(width - 8, noSides.Right, 6);
            Assert.Equal(default, PanelDragZones.ZoneBounds(area, edge, bottomFits: false));
        }
        Assert.Equal(PanelDragEdge.Top, PanelDragZones.HitTest(area, upperLeft, true, true, includeLeft: false));
        Assert.Equal(PanelDragEdge.Right, PanelDragZones.HitTest(area, upperRight, true, true, includeLeft: false));
        Assert.Equal(PanelDragEdge.Top, PanelDragZones.HitTest(area, upperLeft, false, true));
        Assert.Equal(PanelDragEdge.Top, PanelDragZones.HitTest(area, upperRight, false, true));
        Assert.Equal(PanelDragEdge.Left, PanelDragZones.HitTest(area, upperLeft, true, false));
        Assert.Null(PanelDragZones.HitTest(area, new Point(width / 2, upperLeft.Y), true, false));
        Assert.Null(PanelDragZones.HitTest(area, upperLeft, false, false));
        Assert.Null(PanelDragZones.HitTest(area, new Point(width / 2, area.Height / 2), false, true));
    }

    [Fact]
    public void GearPlacementEntriesStayOnReaderAndTaggingAndAreSuppressedOnMedia() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        foreach ((string context, bool expectGearPlacement) in new[] { ("reader", true), ("tagging", true), ("media", false) })
        {
            ReaderMediaSidebar sidebar = new() { DecisionKeyContext = context };
            sidebar.ConfigurePlacementChoice(() => MediaSidebarPlacement.Auto, _ => { });
            MenuFlyout menu = Assert.IsType<MenuFlyout>(sidebar.SettingsButton.Flyout);
            MenuItem[] placementItems = menu.Items.OfType<MenuItem>()
                .Where(item => item.Name?.StartsWith("ReaderMediaSidebarPlacement", StringComparison.Ordinal) == true)
                .ToArray();
            Assert.Equal(expectGearPlacement ? 4 : 0, placementItems.Length);
        }

        // Setting DecisionKeyContext = "media" after ConfigurePlacementChoice also strips any gear placement rows.
        ReaderMediaSidebar lateMedia = new();
        lateMedia.ConfigurePlacementChoice(() => MediaSidebarPlacement.Auto, _ => { });
        lateMedia.DecisionKeyContext = "media";
        MenuFlyout lateMenu = Assert.IsType<MenuFlyout>(lateMedia.SettingsButton.Flyout);
        Assert.DoesNotContain(lateMenu.Items.OfType<MenuItem>(),
            item => item.Name?.StartsWith("ReaderMediaSidebarPlacement", StringComparison.Ordinal) == true);
    });

    // ---- 3. Media page matrix (640/950/1280/1920 × 480/900), horizontal layout, resize, Esc/✕, live video ----

    [Fact]
    public void DraggingTheTagsHeaderSwapsWithDetailsOnlyWhenTheSavedWidthsNeedMoreRoom() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaPage page = new(_ => throw new InvalidOperationException("The drag fixture uses a synthetic index."))
            {
                IsAvailable = true,
                PanelMinimumPageWidthSource = () => 1000,
                TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
            };
            page.ApplyLayout(page.PageLayout with
            {
                Panel = true, TagList = true, PanelSide = MediaPanelSide.Right, TagListSide = MediaTagListSide.Left,
                PanelWidth = 480, TagListWidth = 360
            }, save: false);
            List<MediaPageLayout> saved = [];
            page.SaveLayoutAsync = layout => { saved.Add(layout); return Task.CompletedTask; };
            Window window = new() { Content = page, Width = 1300, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                page.ShowSnapshotForTests(new MediaLibrarySnapshot([MediaTagCountsTests.Entry(1)], [], [], complete: true));
                Settle(window, 1300, 900);
                page.SelectFirstShownMedium();
                Settle(window, 1300, 900);
                Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
                Control header = page.TagSidebar.HeaderRow;
                Grid body = Assert.IsType<Grid>(page.TagSidebar.Parent);
                Point start = new(12, 12);

                DragDock(window, body, header, PanelDragEdge.Right, includeBottom: true, localStart: start);
                Assert.Equal(MediaTagListSide.Right, saved[^1].TagListSide);
                Assert.Equal(MediaPanelSide.Left, saved[^1].PanelSide);
                Assert.Equal(360, saved[^1].TagListWidth);
                Assert.Equal(480, saved[^1].PanelWidth);

                Settle(window, 1920, 900);
                DragDock(window, body, header, PanelDragEdge.Left, includeBottom: true, localStart: start);
                Assert.Equal(MediaTagListSide.Left, saved[^1].TagListSide);
                Assert.Equal(MediaPanelSide.Left, saved[^1].PanelSide);
                Assert.Equal(0, page.Grid.SelectedIndex);
            }
            finally
            {
                window.Close();
                page.EndLifetime();
            }
        });

    [Fact]
    public void DraggingTheMediaHeaderDocksInEachPositionAndPreservesTheLivePlayerAndGridAnchor() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using DockLayoutCycleProbe cycles = new();
            MediaPage page = new(_ => throw new InvalidOperationException("The drag fixture uses a synthetic index."))
            {
                IsAvailable = true,
                PanelMinimumPageWidthSource = () => 1000,
                TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
            };
            page.ConfigurePanelInfo(ReaderMediaPreferences.Default with { MediaSidebarPinned = true });
            page.ApplyLayout(page.PageLayout with { Panel = true, TagList = false, PanelSide = MediaPanelSide.Right }, save: false);
            List<MediaSidebarPlacement> savedPlacements = [];
            page.SavePanelDockAsync = (placement, _, _) => { savedPlacements.Add(placement); return Task.CompletedTask; };
            MediaLibraryEntry[] entries = Enumerable.Range(1, 200).Select(index => MediaTagCountsTests.Entry(index) with
            {
                Sha256 = index.ToString("x64")
            }).ToArray();
            Window window = new() { Width = 1920, Height = 900, Content = page, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                page.ShowSnapshotForTests(new MediaLibrarySnapshot(entries, [], [], complete: true));
                Settle(window, 1920, 900);
                page.SelectFirstShownMedium();
                Settle(window, 1920, 900);
                BooruComponentDispatcher.Wait(page.PanelTask);
                Settle(window, 1920, 900);
                Assert.True(window.IsActive);
                Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
                Assert.Equal(entries.Length, page.Grid.ItemCount);
                Assert.Equal(0, page.Grid.SelectedIndex);
                ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                Visual? panelParent = sidebar.GetVisualParent();
                Grid gridHost = page.GetVisualDescendants().OfType<Grid>().Single(control => control.Name == "MediaBodyRow");

                ReaderInlineVideoSlot slot = page.EnsurePanelVideo(sidebar);
                BooruComponentDispatcher.Wait(page.PanelVideoController.ConfigureAsync(
                    new ReaderInlineVideoOptions(true, false, 2, 256) { SidebarAutoplay = false }));
                RecordingVideoPlayer player = new();
                Assert.True(BooruComponentDispatcher.Wait(page.PanelVideoController.PlayAsync(slot, () => player)));
                int detaches = 0;
                Border probe = new() { Width = 4, Height = 4 };
                probe.DetachedFromVisualTree += (_, _) => detaches++;
                sidebar.FrameArea.Children.Add(probe);
                Settle(window, 1920, 900);

                MediaTilePanel tiles = Assert.IsType<MediaTilePanel>(page.Grid.ItemsPanelRoot);
                tiles.RestoreAnchor(tiles.Columns * 8, -17);
                Settle(window, 1920, 900);

                PanelDragZones? VisibleZones() => gridHost.Children.OfType<PanelDragZones>().SingleOrDefault(zones => zones.IsDragging);
                Point WindowPoint(Point local) => Assert.IsType<Point>(gridHost.TranslatePoint(local, window));
                Point DropPoint(PanelDragEdge edge) => WindowPoint(edge switch
                {
                    // Exercise the new side targets where the horizontal ones used to be.
                    PanelDragEdge.Left => new Point(12, 12),
                    PanelDragEdge.Right => new Point(gridHost.Bounds.Width - 12, gridHost.Bounds.Height - 12),
                    _ => PanelDragZones.ZoneBounds(gridHost.Bounds.Size, edge).Center
                });
                Point PressHeader(bool gripEnabled = true)
                {
                    // Idle compact video controls stop taking hits. Approach the title
                    // with the pointer so the real overlay has to reveal its drag handle.
                    Point TitleCenter() => Assert.IsType<Point>(sidebar.Title.TranslatePoint(new Rect(sidebar.Title.Bounds.Size).Center, window));
                    ContextGestures.CommitRender(window);
                    window.MouseMove(TitleCenter());
                    ContextGestures.CommitRender(window);
                    Point start = TitleCenter();
                    Visual hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(start));
                    Assert.Contains(sidebar, hit.GetSelfAndVisualAncestors());
                    if (gripEnabled)
                    {
                        Assert.Contains(sidebar.HeaderRow, hit.GetSelfAndVisualAncestors());
                        Assert.Null(WorkspaceDrag.Part<Button>(hit, sidebar.HeaderRow));
                    }
                    window.MouseDown(start, MouseButton.Left);
                    return start;
                }
                void MoveTo(Point point) => window.MouseMove(point, RawInputModifiers.LeftMouseButton);

                foreach ((PanelDragEdge edge, MediaSidebarPlacement placement, MediaPanelSide side) in new[]
                {
                    (PanelDragEdge.Top, MediaSidebarPlacement.Top, MediaPanelSide.Right),
                    (PanelDragEdge.Bottom, MediaSidebarPlacement.Bottom, MediaPanelSide.Right),
                    (PanelDragEdge.Left, MediaSidebarPlacement.Right, MediaPanelSide.Left),
                    (PanelDragEdge.Right, MediaSidebarPlacement.Right, MediaPanelSide.Right)
                })
                {
                    (int index, double offset) = Assert.IsType<ValueTuple<int, double>>(tiles.CaptureAnchor());
                    Assert.True(index > 0);
                    int column = Grid.GetColumn(sidebar), row = Grid.GetRow(sidebar);
                    Point start = PressHeader();
                    MoveTo(new Point(start.X + 5, start.Y));
                    Assert.Null(VisibleZones());
                    MoveTo(new Point(start.X + 6, start.Y));
                    PanelDragZones zones = Assert.IsType<PanelDragZones>(VisibleZones());
                    Point target = DropPoint(edge);
                    MoveTo(target);
                    Settle(window, 1920, 900);
                    PanelDragEdge idle = edge == PanelDragEdge.Left ? PanelDragEdge.Right : PanelDragEdge.Left;
                    Border active = zones.Zone(edge);
                    Assert.Equal(0.82, zones.Zone(idle).Opacity, 2);
                    Assert.Equal(1, active.Opacity, 2);
                    Assert.Contains("workspace-drop-target", active.Classes);
                    Assert.Equal(PanelDragZones.ZoneBounds(gridHost.Bounds.Size, edge), active.Bounds);
                    StackPanel content = Assert.IsType<StackPanel>(active.Child);
                    Assert.InRange(Math.Abs(content.Bounds.Center.X - active.Bounds.Width / 2), 0, 1);
                    Assert.InRange(Math.Abs(content.Bounds.Center.Y - active.Bounds.Height / 2), 0, 1);
                    Assert.Equal(Texts.T(PanelDragZones.LabelKey(edge)), active.GetVisualDescendants().OfType<TextBlock>().Single().Text);
                    Assert.Equal(column, Grid.GetColumn(sidebar));
                    Assert.Equal(row, Grid.GetRow(sidebar));
                    window.MouseUp(target, MouseButton.Left);
                    Settle(window, 1920, 900);
                    Assert.Null(VisibleZones());
                    Assert.DoesNotContain("workspace-drop-target", zones.Zone(edge).Classes);
                    Assert.Equal(placement, page.PanelPlacement);
                    Assert.Equal(side, page.PageLayout.PanelSide);
                    Assert.Equal(edge == PanelDragEdge.Bottom, page.IsPanelAtBottom);
                    Assert.Equal(edge == PanelDragEdge.Right ? 2 : 0, Grid.GetColumn(sidebar));
                    Assert.True(page.IsPanelShown);
                    Assert.Same(sidebar, page.Panel);
                    Assert.Same(panelParent, sidebar.GetVisualParent());
                    Assert.Equal(0, detaches);
                    Assert.Equal(1, page.PanelVideoController.Created);
                    Assert.Equal(1, page.PanelVideoController.LiveCount);
                    Assert.Equal(1, page.PanelVideoController.PlayingCount);
                    Assert.Equal(0, player.PauseCalls);
                    Assert.Equal(0, player.DisposeCalls);
                    Assert.Equal(0, page.Grid.SelectedIndex);
                    Assert.Same(tiles, page.Grid.ItemsPanelRoot);
                    (int newIndex, double newOffset) = Assert.IsType<ValueTuple<int, double>>(tiles.CaptureAnchor());
                    Assert.Equal(index / tiles.Columns * tiles.Columns, newIndex);
                    Assert.InRange(Math.Abs(newOffset - offset), 0, 1);
                    cycles.AssertNoCycles($"Drag to {edge}");
                }
                Assert.Equal(new[] { MediaSidebarPlacement.Top, MediaSidebarPlacement.Bottom, MediaSidebarPlacement.Right }, savedPlacements);

                Point left = DropPoint(PanelDragEdge.Left);
                PressHeader();
                MoveTo(left);
                Assert.NotNull(VisibleZones());
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.Null(VisibleZones());
                window.MouseUp(left, MouseButton.Left);
                Settle(window, 1920, 900);
                Assert.Equal(MediaPanelSide.Right, page.PageLayout.PanelSide);

                page.ApplyLayoutLock(true, save: false);
                Assert.True(sidebar.HeaderRow.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "MediaPanelLayoutLock").IsVisible);
                Assert.Null(sidebar.HeaderRow.Cursor);
                Point lockedStart = PressHeader(gripEnabled: false);
                PanelDragZones feedback = Assert.Single(gridHost.Children.OfType<PanelDragZones>());
                MoveTo(new Point(lockedStart.X + 5, lockedStart.Y));
                Assert.False(feedback.IsVisible);
                MoveTo(left);
                Assert.Null(VisibleZones());
                Assert.True(feedback.IsVisible);
                Assert.Contains(feedback.Children, child => child.Name == "LockedLayoutNotice" && child.IsVisible);
                window.MouseUp(left, MouseButton.Left);
                Settle(window, 1920, 900);
                Assert.Equal(MediaPanelSide.Right, page.PageLayout.PanelSide);
                page.ApplyLayoutLock(false, save: false);

                page.ConfigurePanelDrag(enabled: false);
                PressHeader(gripEnabled: false);
                MoveTo(left);
                Assert.Null(VisibleZones());
                window.MouseUp(left, MouseButton.Left);
                Settle(window, 1920, 900);
                Assert.Equal(MediaPanelSide.Right, page.PageLayout.PanelSide);
                page.ConfigurePanelDrag(true);

                Assert.True(page.TryRunPanelPlacementCommand(MediaPanelKeys.PlacementAutoCommandId, save: false));
                Settle(window, 1920, 900);
                PressHeader();
                MoveTo(DropPoint(PanelDragEdge.Bottom));
                Assert.NotNull(VisibleZones());
                Settle(window, 640, 900);
                Assert.Null(VisibleZones());
                window.MouseUp(DropPoint(PanelDragEdge.Bottom), MouseButton.Left);
                Settle(window, 640, 900);
                Assert.Equal(MediaSidebarPlacement.Auto, page.PanelPlacement);
                Assert.True(page.IsPanelAtBottom);

                foreach (int width in new[] { 640, 960 })
                {
                    Settle(window, width, 900);
                    PressHeader();
                    MoveTo(DropPoint(PanelDragEdge.Left));
                    Settle(window, width, 900);
                    PanelDragZones narrow = Assert.IsType<PanelDragZones>(VisibleZones());
                    Assert.False(narrow.Zone(PanelDragEdge.Left).IsVisible);
                    Assert.False(narrow.Zone(PanelDragEdge.Right).IsVisible);
                    Assert.DoesNotContain("workspace-drop-target", narrow.Zone(PanelDragEdge.Left).Classes);
                    foreach (PanelDragEdge edge in new[] { PanelDragEdge.Top, PanelDragEdge.Bottom })
                    {
                        Border horizontal = narrow.Zone(edge);
                        Assert.True(horizontal.IsVisible);
                        Assert.Equal(PanelDragZones.ZoneBounds(gridHost.Bounds.Size, edge, sideFits: false), horizontal.Bounds);
                    }
                    Border top = narrow.Zone(PanelDragEdge.Top);
                    Assert.Contains("workspace-drop-target", top.Classes);
                    Point neutral = WindowPoint(new Rect(gridHost.Bounds.Size).Center);
                    MoveTo(neutral);
                    Assert.DoesNotContain("workspace-drop-target", top.Classes);
                    window.MouseUp(neutral, MouseButton.Left);
                    Settle(window, width, 900);
                    Assert.Null(VisibleZones());
                    Assert.Equal(MediaSidebarPlacement.Auto, page.PanelPlacement);
                }
                Assert.Same(sidebar, page.Panel);
                Assert.Equal(0, detaches);
                Assert.Equal(0, player.PauseCalls);
                Assert.Equal(0, player.DisposeCalls);
                cycles.AssertNoCycles("Cancelled and disabled drags");
            }
            finally
            {
                try { window.Close(); }
                finally { page.EndLifetime(); }
            }
        });

    [Fact]
    public void MediaPageDocksAcrossMatrixPreservesLiveVideoFocusAndPersistsBottomHeightSeparately()
    {
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using MediaTileEnterTests.Fixture fixture = new(archiveVideo: true);
            using DockLayoutCycleProbe cycles = new();
            MediaPage page = fixture.Page;
            page.PanelMinimumPageWidthSource = () => 1000;
            int sharedPanelWidth = 372;
            List<(MediaSidebarPlacement Placement, int Height)> savedDock = [];
            List<MediaPageLayout> savedLayouts = [];
            page.SavePanelDockAsync = (placement, height, _) => { savedDock.Add((placement, height)); return Task.CompletedTask; };
            page.SaveLayoutAsync = layout => { savedLayouts.Add(layout); return Task.CompletedTask; };

            page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = sharedPanelWidth }, save: false);
            fixture.Grid.SelectedIndex = 1;
            page.ReadPostOptions = () => null;
            fixture.ShowPanelOn(1);
            savedLayouts.Clear();

            // The section ScrollViewer and layout flyout need a styled visual root.
            using TestWindows windows = TestWindows.Enter();
            Window window = new() { Content = fixture.RootControl, Width = 1280, Height = 900 };
            window.Show();
            void MeasureAt(int width, int height)
            {
                window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
                for (int pass = 0; pass < 4; pass++)
                {
                    foreach (Layoutable child in page.GetVisualDescendants().OfType<Layoutable>().Reverse())
                        child.InvalidateMeasure();
                    page.InvalidateMeasure();
                    page.Measure(new Size(width, height));
                    page.Arrange(new Rect(0, 0, width, height));
                    BooruComponentDispatcher.DrainJobs();
                }
                cycles.AssertNoCycles($"Media at {width}×{height}");
            }

            MeasureAt(1280, 900);
            Assert.True(page.IsPanelShown);
            Assert.False(page.IsPanelAtBottom);
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            Assert.Empty(page.GetLogicalDescendants().OfType<BottomDockHost>());

            // The recording player supplies no pixels. Publish its poster before
            // expanding the post, just as a checked archive video would.
            BooruComponentDispatcher.Wait(panel.MetadataTask);
            var poster = new RenderTargetBitmap(new PixelSize(160, 90));
            panel.ShowPicture(poster, bitmap => bitmap.Dispose(), playable: true,
                double.PositiveInfinity, double.PositiveInfinity, mediumKey: panel.DescribedMediumKey, source: poster.PixelSize);
            ContextGestures.Settle(window);
            Assert.True(panel.CanExposeStageSections);
            page.RestorePanelPost(expanded: false);
            Assert.True(page.CanTogglePanelPost, $"Post unavailable for {page.PanelRow?.Entry.PostId}, exposed={panel.CanExposeStageSections}");

            // Start a live inline video player and attach a visual probe inside FrameArea to detect any detachment.
            ReaderInlineVideoSlot slot = page.EnsurePanelVideo(panel);
            BooruComponentDispatcher.Wait(page.PanelVideoController.ConfigureAsync(
                new ReaderInlineVideoOptions(true, false, 2, 256) { SidebarAutoplay = false }));
            RecordingVideoPlayer livePlayer = new();
            Assert.True(BooruComponentDispatcher.Wait(page.PanelVideoController.PlayAsync(slot, () => livePlayer)));
            int detachCount = 0;
            Border probe = new() { Width = 4, Height = 4 };
            probe.DetachedFromVisualTree += (_, _) => detachCount++;
            panel.FrameArea.Children.Add(probe);

            // A post takes space from the same picture host, with the player already attached.
            MediaStagePostSection post = Assert.IsType<MediaStagePostSection>(page.PostDock);
            foreach (int panelWidth in new[] { 320, 360, 420 })
            {
                page.ApplyLayout(page.PageLayout with { PanelWidth = panelWidth }, save: false);
                MeasureAt(1440, 900);
                Assert.True(post.HasPost, $"Post missing at {panelWidth}, exposed={panel.CanExposeStageSections}, visible={panel.IsEffectivelyVisible}, poster={panel.Shown != null}, row={page.PanelRow?.Entry.PostId}");
                Rect barBefore = new(post.StageBar.TranslatePoint(default, panel)!.Value, post.StageBar.Bounds.Size);
                post.SetExpanded(true);
                MeasureAt(1440, 900);
                Assert.True(post.Disclosure.IsEffectivelyVisible);
                Assert.True(post.Replies.Bounds.Height > 0, $"Replies {post.Replies.Bounds} in {post.Bounds}, expanded={post.IsExpanded}");
                Assert.Equal(0, detachCount);
                Assert.Equal(1, page.PanelVideoController.PlayingCount);
                Assert.Equal(DockStageMetrics.TabHeight, post.Disclosure.Bounds.Height);
                post.SetExpanded(false);
                MeasureAt(1440, 900);
                Assert.False(post.Disclosure.IsEffectivelyVisible);
                Assert.Equal(barBefore, new Rect(post.StageBar.TranslatePoint(default, panel)!.Value, post.StageBar.Bounds.Size));
                Assert.Equal(0, livePlayer.PauseCalls);
                Assert.Equal(0, livePlayer.DisposeCalls);
            }
            page.ApplyLayout(page.PageLayout with { PanelWidth = sharedPanelWidth }, save: false);
            MeasureAt(950, 900);
            Assert.True(post.HasPost);
            post.SetExpanded(true);
            MeasureAt(950, 900);
            Assert.True(page.IsPanelAtBottom);
            // The compact bottom dock opens a full-width drawer above the action bar.
            MediaStageLayout bottomStage = Assert.IsType<MediaStageLayout>(post.Child);
            Assert.True(bottomStage.Sections.HasOpenDrawer);
            Assert.Equal(bottomStage.Bounds.Width, bottomStage.Sections.Bounds.Width);
            Assert.True(post.Replies.IsEffectivelyVisible && post.Replies.Bounds.Height > 0);
            Assert.True(post.Replies.TranslatePoint(new Point(0, post.Replies.Bounds.Height), post)!.Value.Y
                <= post.StageBar.TranslatePoint(default, post)!.Value.Y);
            Assert.Equal(0, detachCount);
            Assert.Equal(1, page.PanelVideoController.PlayingCount);
            post.SetExpanded(false);

            // Matrix at 900 DIP height: 1920 & 1280 -> Side; 950 & 640 -> Bottom (same panel & live player!).
            foreach ((int width, bool expectBottom) in new[] { (1440, false), (1280, false), (1920, false), (950, true), (640, true), (360, true), (1920, false), (1280, false), (950, true) })
            {
                MeasureAt(width, 900);
                Assert.Same(panel, page.Panel);
                Assert.True(page.IsPanelShown, $"Shown at {width}x900");
                Assert.Equal(expectBottom, page.IsPanelAtBottom);
                Assert.Equal(expectBottom, panel.IsBottomDock);
                Assert.Empty(page.GetLogicalDescendants().OfType<BottomDockHost>());
                Assert.Equal(0, detachCount);
                Assert.Equal(1, page.PanelVideoController.Created);
                Assert.Equal(1, page.PanelVideoController.LiveCount);
                Assert.Equal(1, page.PanelVideoController.PlayingCount);
                Assert.Equal(0, livePlayer.PauseCalls);
                Assert.Equal(0, livePlayer.DisposeCalls);
                Assert.Equal(1, fixture.Grid.SelectedIndex);

                Assert.False(panel.UsesHorizontalContentLayout);
                Assert.Equal(expectBottom, ((MediaStageLayout)post.Child!).Horizontal);
            }

            // Resize bottom dock height with PanelResizeGrip keyboard Up/Down and double-click reset; shared PanelWidth stays untouched.
            PanelResizeGrip grip = page.PanelResizeGrip;
            Assert.Equal(Orientation.Horizontal, grip.Orientation);
            Assert.Equal(Texts.T("media.sidebar.dock.resize"), AutomationProperties.GetName(grip));
            Assert.Equal(Texts.T("media.sidebar.dock.resizeHint"), AutomationProperties.GetHelpText(grip));
            Assert.Equal(AdaptiveMediaDockRules.GripHeight, grip.Bounds.Height, 0.5);
            Rect handle = PanelResizeGrip.HandleBounds(grip.Bounds.Size, grip.Orientation);
            Assert.Equal(new Size(32, 2), handle.Size);
            Assert.Equal(new Rect(grip.Bounds.Size).Center, handle.Center);
            int beforeResize = (int)Math.Round(panel.Bounds.Height + DesignTokenRuntime.Current(page.ActualThemeVariant).Layout.PageInset.Bottom);
            Assert.True(grip.ResizeKey!(Key.Up));
            MeasureAt(950, 900);
            Assert.Equal(beforeResize + (int)AdaptiveMediaDockRules.KeyStep, page.PanelDockHeight);
            double dockInset = DesignTokenRuntime.Current(page.ActualThemeVariant).Layout.PageInset.Bottom;
            Assert.Equal(page.PanelDockHeight, panel.Bounds.Height + dockInset, 1);
            Assert.Equal(sharedPanelWidth, page.PageLayout.PanelWidth);
            Assert.Empty(savedLayouts);
            Assert.Contains(savedDock, item => item.Height == page.PanelDockHeight);

            grip.ResetRequested!();
            MeasureAt(950, 900);
            Assert.Equal(AdaptiveMediaDockRules.BottomHeightDefault, page.PanelDockHeight);

            // Returning to Side updates grip accessibility label back to the side resize label (not inverted).
            MeasureAt(1280, 900);
            Assert.False(page.IsPanelAtBottom);
            Assert.Equal(Texts.T("media.panel.resize"), AutomationProperties.GetName(grip));
            Assert.Null(AutomationProperties.GetHelpText(grip));
            MeasureAt(950, 900);
            Assert.True(page.IsPanelAtBottom);
            Assert.Equal(Texts.T("media.sidebar.dock.resize"), AutomationProperties.GetName(grip));

            // On Media, placement lives solely in the unified Layout menu (gear menu carries no placement items).
            MenuFlyout settingsMenu = Assert.IsType<MenuFlyout>(panel.SettingsButton.Flyout);
            Assert.DoesNotContain(settingsMenu.Items.OfType<MenuItem>(),
                item => item.Name?.StartsWith("ReaderMediaSidebarPlacement", StringComparison.Ordinal) == true);

            Border surface = page.GetLogicalDescendants().OfType<Border>().Single(control => control.Name == "MediaGridSurface");
            ViewFlyout layoutRows = page.MediaView;
            layoutRows.Flyout.ShowAt(page.LayoutButton);

            // At 950x900, Left and Right do not fit the width: they are disabled in the Layout menu and commands, naming the required DIP width.
            layoutRows.Refresh();
            foreach (string sideRowId in new[] { MediaLayoutMenu.PanelSideLeftId, MediaLayoutMenu.PanelSideRightId })
            {
                Button sideButton = Assert.IsAssignableFrom<Button>(layoutRows.EditorOf(sideRowId));
                Assert.False(sideButton.IsEnabled);
                string reason = Assert.IsType<string>(layoutRows.Model.Find(sideRowId)!.DisabledReason);
                Assert.Contains("DIP", reason, StringComparison.Ordinal);
                Assert.Equal(reason, AutomationProperties.GetHelpText(sideButton));
            }
            Assert.False(page.CanRunPanelPlacementCommand(MediaPanelKeys.PlacementLeftCommandId));
            Assert.False(page.CanRunPanelPlacementCommand(MediaPanelKeys.PlacementRightCommandId));
            Assert.True(page.CanRunPanelPlacementCommand(MediaPanelKeys.PlacementBottomCommandId));
            Assert.True(page.CanRunPanelPlacementCommand(MediaPanelKeys.PlacementAutoCommandId));

            // At 1920x900, all four positions fit: reach each one by mouse click on the Layout menu rows and by keyboard commands while live video keeps playing.
            MeasureAt(1920, 900);
            layoutRows.Refresh();
            foreach (string rowId in MediaLayoutMenu.PanelPlacementRowIds)
                Assert.True(layoutRows.EditorOf(rowId)!.IsEnabled, rowId);

            void ClickLayoutRow(string rowId)
            {
                if (!layoutRows.IsOpen) layoutRows.Flyout.ShowAt(page.LayoutButton);
                layoutRows.Refresh();
                Button rowButton = Assert.IsAssignableFrom<Button>(layoutRows.EditorOf(rowId));
                Assert.True(rowButton.IsEnabled, rowId);
                rowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                MeasureAt(1920, 900);
            }

            void AssertLiveVideoIntact()
            {
                Assert.Same(panel, page.Panel);
                Assert.Equal(0, detachCount);
                Assert.Equal(1, page.PanelVideoController.Created);
                Assert.Equal(1, page.PanelVideoController.LiveCount);
                Assert.Equal(1, page.PanelVideoController.PlayingCount);
                Assert.Equal(0, livePlayer.PauseCalls);
                Assert.Equal(0, livePlayer.DisposeCalls);
            }

            ClickLayoutRow(MediaLayoutMenu.PanelSideLeftId);
            Assert.Equal(MediaPanelSide.Left, page.PageLayout.PanelSide);
            Assert.Equal(MediaSidebarPlacement.Right, page.PanelPlacement);
            Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
            Assert.True(panel.TranslatePoint(default, page)!.Value.X < surface.TranslatePoint(default, page)!.Value.X);
            AssertLiveVideoIntact();

            ClickLayoutRow(MediaLayoutMenu.PanelSideRightId);
            Assert.Equal(MediaPanelSide.Right, page.PageLayout.PanelSide);
            Assert.Equal(MediaSidebarPlacement.Right, page.PanelPlacement);
            Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
            Assert.True(panel.TranslatePoint(default, page)!.Value.X > surface.TranslatePoint(default, page)!.Value.X);
            AssertLiveVideoIntact();

            ClickLayoutRow(MediaLayoutMenu.PanelPlacementBottomId);
            Assert.Equal(MediaSidebarPlacement.Bottom, page.PanelPlacement);
            Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
            AssertLiveVideoIntact();

            ClickLayoutRow(MediaLayoutMenu.PanelPlacementAutoId);
            Assert.Equal(MediaSidebarPlacement.Auto, page.PanelPlacement);
            Assert.Equal(MediaPanelSide.Right, page.PageLayout.PanelSide);
            Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
            AssertLiveVideoIntact();

            // Keyboard-only: command execution (shortcut / command palette target) reaches all four positions without interrupting live video.
            Assert.True(page.TryRunPanelPlacementCommand(MediaPanelKeys.PlacementLeftCommandId));
            MeasureAt(1920, 900);
            Assert.Equal(MediaPanelSide.Left, page.PageLayout.PanelSide);
            Assert.Equal(MediaSidebarPlacement.Right, page.PanelPlacement);
            Assert.True(page.TryRunPanelPlacementCommand(MediaPanelKeys.PlacementBottomCommandId));
            MeasureAt(1920, 900);
            Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
            Assert.True(page.TryRunPanelPlacementCommand(MediaPanelKeys.PlacementRightCommandId));
            MeasureAt(1920, 900);
            Assert.Equal(MediaPanelSide.Right, page.PageLayout.PanelSide);
            Assert.False(page.IsPanelAtBottom);
            Assert.True(page.TryRunPanelPlacementCommand(MediaPanelKeys.PlacementAutoCommandId));
            MeasureAt(1920, 900);
            Assert.Equal(MediaSidebarPlacement.Auto, page.PanelPlacement);
            AssertLiveVideoIntact();

            // At 1920x480, side fits (live video stays alive) while Bottom does not fit the available vertical room and states the height reason.
            MeasureAt(1920, 480);
            layoutRows.Refresh();
            Button bottomButtonShort = Assert.IsAssignableFrom<Button>(layoutRows.EditorOf(MediaLayoutMenu.PanelPlacementBottomId));
            Assert.False(bottomButtonShort.IsEnabled);
            string heightReason = Assert.IsType<string>(layoutRows.Model.Find(MediaLayoutMenu.PanelPlacementBottomId)!.DisabledReason);
            Assert.Contains("DIP", heightReason, StringComparison.Ordinal);
            Assert.False(page.CanRunPanelPlacementCommand(MediaPanelKeys.PlacementBottomCommandId));
            Assert.Equal(heightReason, page.PanelPlacementDisabledReason(MediaPanelKeys.PlacementBottomCommandId));
            AssertLiveVideoIntact();

            // Full reset from "Bottom, 420 high" restores Automatic placement and 340 DIP bottom height and persists both while preserving live video.
            MeasureAt(1920, 900);
            page.ApplyPanelPlacement(MediaSidebarPlacement.Bottom);
            page.ApplyPanelDockHeight(420);
            MeasureAt(1920, 900);
            Assert.Equal(MediaSidebarPlacement.Bottom, page.PanelPlacement);
            Assert.Equal(420, page.PanelDockHeight);
            Assert.True(page.IsPanelAtBottom);
            savedDock.Clear();
            ClickLayoutRow(MediaLayoutMenu.ResetId);
            Assert.Equal(MediaPageLayout.Reset, page.PageLayout);
            Assert.Equal(MediaSidebarPlacement.Auto, page.PanelPlacement);
            Assert.Equal(340, page.PanelDockHeight);
            Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
            Assert.Contains((MediaSidebarPlacement.Auto, 340), savedDock);
            AssertLiveVideoIntact();

            MeasureAt(950, 900);
            Assert.True(page.IsPanelShown && page.IsPanelAtBottom);

            // Matrix at 480 DIP height: 1920 & 1280 -> Side (still shown); 950 & 640 -> Hidden (height too short, toggle stays available).
            foreach ((int width, bool expectShown) in new[] { (1920, true), (1280, true), (950, false), (640, false) })
            {
                MeasureAt(width, 480);
                Assert.Equal(expectShown, page.IsPanelShown);
                Assert.False(page.IsPanelAtBottom);
                Assert.True(page.PanelToggleButton.IsVisible);
                Assert.Equal(!expectShown, page.IsPanelCollapsedByHeight);
            }
            // Collapsing at 950x480 cleanly retired the live player.
            Assert.Equal(1, livePlayer.DisposeCalls);

            page.ConfigurePanelInfo(ReaderMediaPreferences.Default with { WideSidebarAutoOpen = false });
            // Back to 950x900 restores the bottom dock automatically; manual close (✕) keeps it closed across all widths.
            MeasureAt(950, 900);
            Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
            page.ClosePanel();
            foreach ((int w, int h) in new[] { (950, 900), (1920, 900), (640, 900) })
            {
                MeasureAt(w, h);
                Assert.False(page.IsPanelShown);
            }
            foreach (int width in new[] { 640, 950, 1280, 1440, 1920 })
            {
                MeasureAt(width, 900);
                page.TogglePanelByShortcut();
                MeasureAt(width, 900);
                Assert.True(page.IsPanelShown);
                page.TogglePanelByShortcut();
                MeasureAt(width, 900);
                Assert.False(page.IsPanelShown);
            }
        });
    }

    [Fact]
    public void MediaLayoutLockFreezesSplittersPositionsAndResetAcrossNarrowWideResizeAndRestartWhileKeepingAutoSwitchAndUnlock()
    {
        using TempDirectory profileDir = new();
        Config profile = new() { DownloadPath = Path.Combine(profileDir.Path, "Downloads") };

        MediaTileEnterTests.Run(fixture =>
        {
            using DockLayoutCycleProbe cycles = new();
            MediaPage page = fixture.Page;
            Window window = Assert.IsType<Window>(TopLevel.GetTopLevel(page));
            page.PanelMinimumPageWidthSource = () => 1100;
            List<MediaPageLayout> savedLayouts = [];
            List<(MediaSidebarPlacement Placement, int Height)> savedDock = [];
            List<bool> savedLocks = [];
            page.SaveLayoutAsync = layout =>
            {
                savedLayouts.Add(layout);
                profile.MediaBooruMode = layout.TagList;
                profile.MediaLayout = layout.Format();
                return Task.CompletedTask;
            };
            page.SavePanelDockAsync = (placement, height, manual) =>
            {
                savedDock.Add((placement, height));
                profile.MediaPanelPlacement = placement;
                profile.MediaPanelDockHeight = height;
                profile.MediaPanelDockHeightManual = manual;
                return Task.CompletedTask;
            };
            page.SaveLayoutLockAsync = locked =>
            {
                savedLocks.Add(locked);
                profile.MediaLayoutLocked = locked;
                return Task.CompletedTask;
            };

            void MeasureAt(int width, int height)
            {
                Settle(window, width, height);
                cycles.AssertNoCycles($"Locked Media at {width}×{height}");
            }

            // Configure customized tag list (Left, 310), media sidebar (Right, 412, Auto, bottom 336), and start live inline video.
            page.ApplyLayout(page.PageLayout with
            {
                TagList = true,
                TagListSide = MediaTagListSide.Left,
                TagListWidth = 310,
                Panel = true,
                PanelSide = MediaPanelSide.Right,
                PanelWidth = 412
            });
            page.ApplyPanelPlacement(MediaSidebarPlacement.Auto);
            page.ApplyPanelDockHeight(336);
            fixture.Grid.SelectedIndex = 1;
            MeasureAt(1920, 900);

            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            PanelResizeGrip grip = page.PanelResizeGrip;
            GridSplitter tagGrip = page.TagListHandle;
            Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
            Assert.True(grip.IsVisible && grip.IsEnabled && grip.Focusable);
            Assert.True(tagGrip.IsVisible && tagGrip.IsEnabled && tagGrip.Focusable);
            Assert.True(page.CanDragLayout);

            ReaderInlineVideoSlot slot = page.EnsurePanelVideo(panel);
            BooruComponentDispatcher.Wait(page.PanelVideoController.ConfigureAsync(
                new ReaderInlineVideoOptions(true, false, 2, 256) { SidebarAutoplay = false }));
            RecordingVideoPlayer livePlayer = new();
            Assert.True(BooruComponentDispatcher.Wait(page.PanelVideoController.PlayAsync(slot, () => livePlayer)));
            int detachCount = 0;
            Border probe = new() { Width = 4, Height = 4 };
            probe.DetachedFromVisualTree += (_, _) => detachCount++;
            panel.FrameArea.Children.Add(probe);

            double initialSidePanelBoundsWidth = panel.Bounds.Width;
            savedLayouts.Clear();
            savedDock.Clear();
            savedLocks.Clear();

            // Lock layout from the Layout menu.
            ViewFlyout layoutRows = page.MediaView;
            layoutRows.Flyout.ShowAt(page.LayoutButton);
            layoutRows.Refresh();
            Button lockButton = Assert.IsAssignableFrom<Button>(layoutRows.EditorOf(MediaLayoutMenu.LockId));
            Assert.True(lockButton.IsEnabled);
            Assert.IsType<ToggleSwitch>(lockButton).IsChecked = true;
            MeasureAt(1920, 900);

            Assert.True(page.IsLayoutLocked);
            Assert.False(page.CanDragLayout);
            Assert.Equal([true], savedLocks);
            Assert.True(profile.MediaLayoutLocked);
            Assert.True(grip.IsVisible && !grip.IsEnabled && !grip.Focusable);
            Assert.True(tagGrip.IsVisible && !tagGrip.IsEnabled && !tagGrip.Focusable);

            // Position rows and Reset are disabled with reasons; Lock row remains enabled and checked in both flyout and context-menu items.
            layoutRows.Refresh();
            Assert.True(Assert.IsType<ToggleSwitch>(layoutRows.EditorOf(MediaLayoutMenu.LockId)).IsChecked == true);
            Assert.True(layoutRows.EditorOf(MediaLayoutMenu.LockId)!.IsEnabled);
            foreach (string lockedRowId in new[]
            {
                MediaLayoutMenu.SideLeftId, MediaLayoutMenu.SideRightId,
                MediaLayoutMenu.PanelSideLeftId, MediaLayoutMenu.PanelSideRightId,
                MediaLayoutMenu.PanelPlacementTopId, MediaLayoutMenu.PanelPlacementBottomId, MediaLayoutMenu.PanelPlacementAutoId,
                MediaLayoutMenu.ResetId
            })
            {
                Button rowBtn = Assert.IsAssignableFrom<Button>(layoutRows.EditorOf(lockedRowId));
                Assert.False(rowBtn.IsEnabled, lockedRowId);
                Assert.False(string.IsNullOrWhiteSpace(layoutRows.Model.Find(lockedRowId)!.DisabledReason), lockedRowId);
                rowBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            MenuItem lockContextItem = Assert.Single(page.LayoutMenuItems().OfType<MenuItem>(), item => Equals(item.Tag, MediaLayoutMenu.LockId));
            Assert.True(lockContextItem.IsEnabled && lockContextItem.IsChecked);

            foreach (string cmdId in MediaPanelKeys.PlacementCommandIds)
            {
                Assert.False(page.CanRunPanelPlacementCommand(cmdId));
                Assert.False(page.TryRunPanelPlacementCommand(cmdId));
                Assert.Equal(Texts.T("media.layout.lockedReason"), page.PanelPlacementDisabledReason(cmdId));
            }

            // Side splitters: neither drag events nor arrow/reset keys write any width while locked.
            foreach (GridSplitter handle in new GridSplitter[] { tagGrip, grip })
            {
                handle.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragStartedEvent, Vector = default });
                handle.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragDeltaEvent, Vector = new Vector(-80, 0) });
                handle.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent, Vector = new Vector(-80, 0) });
                foreach (Key key in new[] { Key.Left, Key.Right, Key.Home, Key.End, Key.Enter })
                {
                    handle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                    handle.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
                }
            }
            Assert.Empty(savedLayouts);
            Assert.Empty(savedDock);
            Assert.Equal(310, page.PageLayout.TagListWidth);
            Assert.Equal(412, page.PageLayout.PanelWidth);
            Assert.Equal(initialSidePanelBoundsWidth, panel.Bounds.Width, 0.5);

            // Narrowing the window still triggers automatic Side -> Bottom switching while preserving live video and saved height (336).
            MeasureAt(950, 900);
            Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
            Assert.Same(panel, page.Panel);
            Assert.Equal(336, page.PanelDockHeight);
            double bottomInset = DesignTokenRuntime.Current(page.ActualThemeVariant).Layout.PageInset.Bottom;
            Assert.Equal(bottomInset, panel.Margin.Bottom);
            Assert.Equal(336, panel.Bounds.Height + bottomInset, 1);
            Assert.True(grip.IsVisible && !grip.IsEnabled && !grip.Focusable);
            Assert.DoesNotContain(panel.GetVisualDescendants().OfType<QuickTagSurface>(), control => control.IsEffectivelyVisible);

            // Bottom splitter: neither drag, nor keyboard Up/Down/Home/End/Enter, nor double-click reset writes a height while locked.
            grip.ResizeStarted?.Invoke();
            grip.ResizeMoved?.Invoke(80);
            grip.ResizeCompleted?.Invoke();
            grip.ResetRequested?.Invoke();
            foreach (Key key in new[] { Key.Up, Key.Down, Key.Home, Key.End, Key.Enter })
            {
                Assert.False(grip.ResizeKey!(key));
                grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            }
            grip.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragStartedEvent, Vector = default });
            grip.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragDeltaEvent, Vector = new Vector(0, -60) });
            grip.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent, Vector = new Vector(0, -60) });
            page.ApplyPanelDockHeight(220);
            page.ApplyPanelPlacement(MediaSidebarPlacement.Right);
            MeasureAt(950, 900);

            Assert.Empty(savedLayouts);
            Assert.Empty(savedDock);
            Assert.Equal(MediaSidebarPlacement.Auto, page.PanelPlacement);
            Assert.Equal(336, page.PanelDockHeight);
            Assert.Equal(bottomInset, panel.Margin.Bottom);
            Assert.Equal(336, panel.Bounds.Height + bottomInset, 1);

            // Widening back returns to the right side at the exact saved sizes, with reading, flyouts and panel on/off intact.
            MeasureAt(1920, 900);
            Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
            Assert.Equal(MediaPanelSide.Right, page.PageLayout.PanelSide);
            Assert.Equal(412, page.PageLayout.PanelWidth);
            Assert.Equal(310, page.PageLayout.TagListWidth);
            Assert.Equal(initialSidePanelBoundsWidth, panel.Bounds.Width, 0.5);
            Assert.Equal(0, detachCount);
            Assert.Equal(1, page.PanelVideoController.PlayingCount);
            Assert.Equal(0, livePlayer.PauseCalls);
            Assert.Equal(0, livePlayer.DisposeCalls);

            // Reading selection and Panel on/off remain active while locked.
            fixture.Grid.SelectedIndex = 0;
            Assert.Equal(0, fixture.Grid.SelectedIndex);
            Assert.NotNull(panel.SettingsButton.Flyout);
            page.TogglePanelByShortcut();
            MeasureAt(1920, 900);
            Assert.False(page.IsPanelShown);
            Assert.True(page.IsLayoutLocked);
            page.TogglePanelByShortcut();
            MeasureAt(1920, 900);
            Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);
            Assert.Equal(412, page.PageLayout.PanelWidth);
            Assert.Equal(336, page.PanelDockHeight);

            profile.SaveConfig(profileDir.Path);
        }, showWindow: true);

        // Simulate app restart: reload Config from disk and restore onto a fresh MediaPage.
        Config restartedConfig = Config.LoadConfig(profileDir.Path);
        Assert.True(restartedConfig.MediaLayoutLocked);
        Assert.Equal(MediaSidebarPlacement.Auto, restartedConfig.MediaPanelPlacement);
        Assert.Equal(336, restartedConfig.MediaPanelDockHeight);

        MediaTileEnterTests.Run(restartedFixture =>
        {
            MediaPage restarted = restartedFixture.Page;
            Window window = Assert.IsType<Window>(TopLevel.GetTopLevel(restarted));
            restarted.PanelMinimumPageWidthSource = () => 1100;
            restarted.SaveLayoutLockAsync = locked => { restartedConfig.MediaLayoutLocked = locked; return Task.CompletedTask; };
            restarted.RestoreLayout(MediaPageLayout.Parse(restartedConfig.MediaLayout, restartedConfig.MediaBooruMode));
            restarted.RestorePanelDock(restartedConfig.MediaPanelPlacement, restartedConfig.MediaPanelDockHeight, restartedConfig.MediaPanelDockHeightManual);
            restarted.RestoreLayoutLock(restartedConfig.MediaLayoutLocked);
            restartedFixture.Grid.SelectedIndex = 1;

            Settle(window, 1920, 900);

            Assert.True(restarted.IsLayoutLocked);
            Assert.Equal(MediaTagListSide.Left, restarted.PageLayout.TagListSide);
            Assert.Equal(310, restarted.PageLayout.TagListWidth);
            Assert.Equal(MediaPanelSide.Right, restarted.PageLayout.PanelSide);
            Assert.Equal(412, restarted.PageLayout.PanelWidth);
            Assert.Equal(MediaSidebarPlacement.Auto, restarted.PanelPlacement);
            Assert.Equal(336, restarted.PanelDockHeight);
            Assert.False(restarted.PanelResizeGrip.IsEnabled);
            Assert.False(restarted.TagListHandle.IsEnabled);

            // Unlock is always reachable in the Layout menu; unlocking re-enables splitters, position rows and Reset.
            ViewFlyout restartedRows = restarted.MediaView;
            restartedRows.Flyout.ShowAt(restarted.LayoutButton);
            restartedRows.Refresh();
            Button unlockBtn = Assert.IsAssignableFrom<Button>(restartedRows.EditorOf(MediaLayoutMenu.LockId));
            Assert.True(unlockBtn.IsEnabled);
            Assert.False(restartedRows.EditorOf(MediaLayoutMenu.ResetId)!.IsEnabled);

            Assert.IsType<ToggleSwitch>(unlockBtn).IsChecked = false;
            restartedRows.Refresh();
            Assert.False(restarted.IsLayoutLocked);
            Assert.False(restartedConfig.MediaLayoutLocked);
            Assert.True(restarted.PanelResizeGrip.IsEnabled && restarted.PanelResizeGrip.Focusable);
            Assert.True(restarted.TagListHandle.IsEnabled && restarted.TagListHandle.Focusable);

            Button resetBtn = Assert.IsAssignableFrom<Button>(restartedRows.EditorOf(MediaLayoutMenu.ResetId));
            Assert.True(resetBtn.IsEnabled);
            resetBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(MediaPageLayout.Reset, restarted.PageLayout);
            Assert.Equal(MediaSidebarPlacement.Auto, restarted.PanelPlacement);
            Assert.Equal(340, restarted.PanelDockHeight);
        }, showWindow: true);
    }

    // ---- 4. Archive/Reader matrix (640/950/1280/1920 × 480/900), live video umdocking, Esc/✕, persistence ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThreadListDragSwapsWithMediaWhenTightAndSharesTheSideWhenWide(bool largeReader) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            Config saved = new()
            {
                ReaderMediaSidebar = true,
                ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                ReaderMediaSidebarPlacement = MediaSidebarPlacement.Right,
                ReaderMediaSidebarMinimumWidth = 800,
                ReaderMediaSidebarWidth = 550
            };
            page.ArchiveSplitPreference = 560;
            page.ReaderLargeThreadListShownPreference = largeReader;
            page.SaveReaderMediaSwitches = (update, _) => { update(saved); return Task.CompletedTask; };
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(saved));
            Control content = largeReader ? page.DetachReader() : page;
            Window window = new() { Content = content, Width = 1450, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Settle(window, 1450, 900);
                Assert.True(page.IsMediaSidebarShown && !page.IsMediaSidebarAtBottom);
                Grid list = page.FindControl<Grid>("ArchiveListPane")!;
                Control header = page.FindControl<Grid>("ArchiveThreadListHeader")!;
                Control search = page.FindControl<Control>("ArchiveSearchText")!;
                Grid host = Assert.IsType<Grid>(list.Parent);
                Assert.True(search.Focus());
                // The card list also offers the strip positions at the top and bottom (r111).
                Point Start() => new(header.Bounds.Width - 64, header.Bounds.Height - 12);

                DragDock(window, host, header, PanelDragEdge.Right, cancel: true, includeBottom: true, localStart: Start());
                Assert.False(saved.ArchiveThreadListRight);
                DragDock(window, host, header, PanelDragEdge.Right, includeBottom: true, localStart: Start());
                Assert.True(saved.ArchiveThreadListRight);
                Assert.False(page.ReaderMedia.SidebarRight);
                Assert.Equal(2, Grid.GetColumn(list));
                Assert.Equal(560, list.Bounds.Width, 1);
                Assert.True(search.IsKeyboardFocusWithin);

                Settle(window, 1920, 900);
                DragDock(window, host, header, PanelDragEdge.Left, includeBottom: true, localStart: Start());
                Assert.False(saved.ArchiveThreadListRight);
                Assert.False(page.ReaderMedia.SidebarRight);
                Assert.Equal(0, Grid.GetColumn(list));
                Assert.Equal(560, list.Bounds.Width, 1);
                Assert.True(search.IsKeyboardFocusWithin);
                Assert.Same(host, list.Parent);
            }
            finally
            {
                if (largeReader)
                {
                    window.Content = null;
                    page.AttachReader(content);
                }
                window.Close();
                page.EndLifetime();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReaderMediaSidebarDocksAcrossMatrixPreservesLiveVideoFocusAndPersistsHeight(bool largeReader) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using DockLayoutCycleProbe cycles = new();
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            if (largeReader) page.ArchiveThreadListHiddenPreference = true;
            FieldInfo largeField = typeof(ArchivePage).GetField("_largeReader", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Config saved = new()
            {
                ReaderMediaSidebar = true,
                ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                ReaderMediaSidebarWidth = 560, // nominal side width = 560 / 0.55 = 1018.18 -> 640 & 950 Bottom, 1280 & 1920 Side
                ReaderMediaSidebarMinimumWidth = 1280
            };
            int saves = 0;
            page.SaveReaderMediaSwitches = (update, _) => { saves++; update(saved); return Task.CompletedTask; };
            page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(saved));

            ResourceId threadId = new("4chan", "g", "500");
            ArchivedThreadView view = new(
                new ArchiveThreadSummary(threadId, "https://boards.4chan.org/g/thread/500", "Adaptive dock thread", "",
                    ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 6, 3),
                Enumerable.Range(0, 6).Select(i => new CapturedPost((500 + i).ToString(), i, PostFieldPresence.All,
                    Html: "post body " + i, Author: "anon",
                    Attachments: i % 2 == 0 ? [new CapturedAttachment(0, "m" + i, OriginalFileName: $"clip{i}.mp4")] : null)).ToArray(),
                decimalPostOrder: true);

            Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
            Control root = pane;
            if (largeReader)
            {
                ((Grid)pane.Parent!).Children.Remove(pane);
                largeField.SetValue(page, true);
                root = (Control)typeof(ArchivePage).GetMethod("WrapLargeReader", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(page, [pane])!;
            }
            else
            {
                // Isolate the reader pane dimensions directly for the 640/950/1280/1920 × 480/900 matrix, keeping ArchiveSplit parent check intact.
                root = page;
            }

            Window window = new() { Content = root, Width = 1920, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.LoadThreadAsync(view.Summary.Id, true, view);
                ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
                ActionToolBar toolbar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
                Assert.Equal(6, posts.ItemCount);
                posts.SelectedIndex = 0;
                Settle(window, 1920, 900);
                await page.MediaLoadTask;
                await page.MediaSidebarTask;

                Assert.True(page.IsMediaSidebarShown);
                Assert.False(page.IsMediaSidebarAtBottom);
                ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                Assert.Empty(root.GetLogicalDescendants().OfType<BottomDockHost>());

                // Start a live video player in the Reader sidebar and verify it survives Side <-> Bottom umdocking.
                ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.SidebarInlineVideo);
                await page.InlineVideo.ConfigureAsync(page.InlineVideo.Options with { Enabled = true, SidebarAutoplay = false });
                RecordingVideoPlayer livePlayer = new();
                Assert.True(await page.InlineVideo.PlayAsync(slot, () => livePlayer));
                int detachCount = 0;
                Border probe = new() { Width = 4, Height = 4 };
                probe.DetachedFromVisualTree += (_, _) => detachCount++;
                sidebar.FrameArea.Children.Add(probe);

                // Verify focus on the keyboard-accessible media frame survives Side <-> Bottom umdocking.
                sidebar.Describe("No. 500", "clip0.mp4", "1280×720", canOpen: true);
                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                Assert.True(sidebar.IsKeyboardFocusWithin);

                void ResizeHost(int width, int height)
                {
                    string Describe() => $"bottom={page.IsMediaSidebarAtBottom}, {DockLayoutCycleProbe.DescribeToolbar(toolbar)}";
                    string initial = Describe();
                    int before = toolbar.DirectHost!.FitPassCount;
                    bool wasAtBottom = page.IsMediaSidebarAtBottom;
                    if (!largeReader)
                    {
                        // Size the reader pane to the exact matrix width/height when testing embedded reader directly.
                        // Keep the fixed-size pane at the workspace origin as in the stretching production grid.
                        // Centering it in the extra 60 DIP would move just the dock, not the thread list.
                        pane.VerticalAlignment = VerticalAlignment.Top;
                        pane.Width = width;
                        pane.Height = height;
                        Settle(window, Math.Max(1400, width + 400), Math.Max(900, height + 60));
                    }
                    else
                    {
                        Settle(window, width, height);
                    }
                    string operation = $"Reader at {width}×{height}, detached={largeReader}";
                    cycles.AssertNoCycles(operation);
                    // A dock-edge change gives the toolbar a new slot as well as a new window constraint.
                    string resized = Describe();
                    int settled = toolbar.DirectHost.FitPassCount;
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    ContextGestures.Settle(window);
                    operation += $" before [{initial}], resized [{resized}], rendered [{Describe()}]";
                    DockLayoutCycleProbe.AssertToolbarFit(toolbar, settled, operation, maximum: 0);
                    DockLayoutCycleProbe.AssertToolbarFit(toolbar, before, operation,
                        maximum: wasAtBottom == page.IsMediaSidebarAtBottom ? 2 : 3);
                    cycles.AssertNoCycles(operation);
                }

                ResizeHost(1920, 900);
                Control dockGrip = sidebar.HeaderRow;
                Grid dockHost = largeReader ? Assert.IsType<Grid>(root) : page.FindControl<Grid>("ArchiveSplit")!;
                foreach (PanelDragEdge edge in new[] { PanelDragEdge.Bottom, PanelDragEdge.Top, PanelDragEdge.Left, PanelDragEdge.Right })
                {
                    int before = saves;
                    DragDock(window, dockHost, dockGrip, edge, nearTop: true);
                    Assert.Equal(before + 1, saves);
                    if (edge == PanelDragEdge.Top)
                    {
                        Rect InWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
                        Rect dock = InWindow(sidebar);
                        Assert.True(dock.Bottom <= InWindow(toolbar).Top);
                        var list = page.FindControl<Grid>("ArchiveListPane")!;
                        if (list.IsEffectivelyVisible)
                            Assert.True(dock.Bottom <= InWindow(list).Top, $"Dock {dock}, list {InWindow(list)}, margin {list.Margin}");
                        CheckEndActions(window, toolbar.DirectHost!);
                    }
                    Assert.Equal(edge == PanelDragEdge.Bottom, page.IsMediaSidebarAtBottom);
                    Assert.Equal(edge == PanelDragEdge.Right ? 2 : 0, Grid.GetColumn(sidebar));
                    Assert.Equal(edge switch
                    {
                        PanelDragEdge.Top => MediaSidebarPlacement.Top,
                        PanelDragEdge.Bottom => MediaSidebarPlacement.Bottom,
                        _ => MediaSidebarPlacement.Right
                    },
                        saved.ReaderMediaSidebarPlacement);
                    Assert.Equal(edge != PanelDragEdge.Left, page.ReaderMedia.SidebarRight);
                    Assert.Same(slot, page.SidebarInlineVideo);
                    Assert.Equal(1, page.InlineVideo.PlayingCount);
                    Assert.True(sidebar.IsKeyboardFocusWithin);
                    Assert.Equal(0, posts.SelectedIndex);
                    Assert.Equal(0, detachCount);
                    cycles.AssertNoCycles($"Drag reader to {edge}, detached={largeReader}");
                }
                int beforeCancel = saves;
                DragDock(window, dockHost, dockGrip, PanelDragEdge.Left, cancel: true);
                Assert.Equal(beforeCancel, saves);
                Assert.Equal(MediaSidebarPlacement.Right, saved.ReaderMediaSidebarPlacement);
                Assert.Equal(2, Grid.GetColumn(sidebar));
                ToggleDockLock(sidebar.SettingsButton);
                Assert.True(saved.ReaderMediaSidebarLayoutLocked);
                Assert.False(page.MediaSidebarResizeGrip!.IsVisible);
                int beforeLocked = saves;
                DragDock(window, dockHost, dockGrip, PanelDragEdge.Left, locked: true);
                Assert.Equal(beforeLocked, saves);
                Assert.Equal(MediaSidebarPlacement.Right, saved.ReaderMediaSidebarPlacement);
                Assert.Equal(2, Grid.GetColumn(sidebar));
                ToggleDockLock(sidebar.SettingsButton);
                Assert.False(saved.ReaderMediaSidebarLayoutLocked);
                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                page.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Auto);
                ResizeHost(640, 900);
                DragDock(window, dockHost, dockGrip, PanelDragEdge.Bottom, sideFits: false);
                Assert.Equal(MediaSidebarPlacement.Bottom, saved.ReaderMediaSidebarPlacement);
                Assert.Same(slot, page.SidebarInlineVideo);
                Assert.Equal(0, livePlayer.DisposeCalls);
                page.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Auto);

                // 900 DIP height: 1920 & 1280 -> Side; 950 & 640 -> Bottom; live player, selection and focus survive!
                foreach ((int width, bool expectBottom) in new[] { (1440, false), (1280, false), (1920, false), (950, true), (640, true), (360, true), (1920, false), (1280, false), (950, true) })
                {
                    ResizeHost(width, 900);
                    Assert.Same(sidebar, page.MediaSidebar);
                    Assert.True(page.IsMediaSidebarShown, $"Reader shown at {width}x900 (large={largeReader})");
                    Assert.Equal(expectBottom, page.IsMediaSidebarAtBottom);
                    Assert.Equal(expectBottom, sidebar.IsBottomDock);
                    Assert.Empty(root.GetLogicalDescendants().OfType<BottomDockHost>());
                    Assert.Equal(0, detachCount);
                    Assert.Equal(1, page.InlineVideo.Created);
                    Assert.Equal(1, page.InlineVideo.LiveCount);
                    Assert.Equal(1, page.InlineVideo.PlayingCount);
                    Assert.Equal(0, livePlayer.PauseCalls);
                    Assert.Equal(0, livePlayer.DisposeCalls);
                    Assert.Equal(0, posts.SelectedIndex);
                    Assert.True(sidebar.IsKeyboardFocusWithin, $"Focus survived umdocking at {width}x900 (large={largeReader})");

                    Assert.False(sidebar.UsesHorizontalContentLayout);
                    if (expectBottom)
                        Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<QuickTagSurface>(), control => control.IsEffectivelyVisible);
                }

                // Focus also survives Side <-> Bottom umdocking when MediaSidebarAutoHide is enabled.
                page.ApplyReaderMediaPreferences(page.ReaderMedia with { MediaSidebarAutoHide = true });
                sidebar.Describe("No. 500", "clip0.mp4", "1280×720", canOpen: true);
                ResizeHost(1280, 900);
                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                ResizeHost(950, 900);
                Assert.True(page.IsMediaSidebarAtBottom);
                Assert.True(sidebar.IsKeyboardFocusWithin);
                ResizeHost(1280, 900);
                Assert.False(page.IsMediaSidebarAtBottom);
                Assert.True(sidebar.IsKeyboardFocusWithin);
                page.ApplyReaderMediaPreferences(page.ReaderMedia with { MediaSidebarAutoHide = false });
                ResizeHost(950, 900);

                // Resize Reader bottom dock height and verify persistence in Config.ReaderMediaSidebarDockHeight (without touching SidebarWidth).
                PanelResizeGrip grip = Assert.IsType<PanelResizeGrip>(page.MediaSidebarResizeGrip);
                Assert.Equal(Orientation.Horizontal, grip.Orientation);
                int beforeResize = (int)Math.Round(sidebar.Bounds.Height);
                Assert.True(grip.ResizeKey!(Key.Up));
                ResizeHost(950, 900);
                Assert.Equal(beforeResize + (int)AdaptiveMediaDockRules.KeyStep, saved.ReaderMediaSidebarDockHeight);
                Assert.Equal(560, saved.ReaderMediaSidebarWidth);

                // Escape inside bottom-docked sidebar: embedded Archive returns focus to posts;
                // Large Reader (D55) exits the reader regardless of focus without turning off the sidebar.
                int closeRequests = 0;
                page.CloseReaderRequested = () => closeRequests++;
                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                KeyEventArgs esc = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = sidebar.Frame };
                sidebar.Frame.RaiseEvent(esc);
                Assert.True(esc.Handled);
                Assert.True(page.IsMediaSidebarShown && page.IsMediaSidebarAtBottom);
                if (largeReader) Assert.Equal(1, closeRequests);
                else Assert.True(posts.IsKeyboardFocusWithin);

                // 480 DIP height: 1920 & 1280 -> Side; 950 & 640 -> Hidden (height insufficient).
                foreach ((int width, bool expectShown) in new[] { (1920, true), (1280, true), (950, false), (640, false) })
                {
                    ResizeHost(width, 480);
                    Assert.Equal(expectShown, page.IsMediaSidebarShown);
                    Assert.False(page.IsMediaSidebarAtBottom);
                }
                Assert.Equal(1, livePlayer.DisposeCalls);

                page.ApplyReaderMediaPreferences(page.ReaderMedia with { WideSidebarAutoOpen = false });
                // Restoring height brings back bottom dock; manual close (✕) keeps it closed.
                ResizeHost(950, 900);
                Assert.True(page.IsMediaSidebarShown && page.IsMediaSidebarAtBottom);
                page.CloseMediaSidebar();
                ResizeHost(1920, 900);
                Assert.False(page.IsMediaSidebarShown);

                foreach (int width in new[] { 640, 950, 1280, 1440, 1920 })
                {
                    ResizeHost(width, 900);
                    ToggleAndCheck(true);
                    ToggleAndCheck(false);

                    void ToggleAndCheck(bool visible)
                    {
                        int before = toolbar.DirectHost!.FitPassCount;
                        page.ToggleMediaSidebar();
                        ResizeHost(width, 900);
                        Assert.Equal(visible, page.IsMediaSidebarShown);
                        DockLayoutCycleProbe.AssertToolbarFit(toolbar, before,
                            $"Reader panel visible={visible} at {width} DIP, detached={largeReader}");
                    }
                }
            }
            finally
            {
                window.Content = null;
                window.Close();
                largeField.SetValue(page, false);
                page.EndLifetime();
            }
        });

    // ---- 5. Tagging matrix (640/950/1280/1920 × 480/900), live video, focus, gear menu, Esc/✕, persistence ----

    [Fact]
    public void TaggingPageDocksAcrossMatrixPreservesLiveVideoFocusAndPersistsBottomHeightSeparately() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using DockLayoutCycleProbe cycles = new();
            using TempDirectory profile = new();
            new Config
            {
                AutomaticUpdateChecks = false,
                SaveUrlsOnExit = false,
                DownloadPath = Path.Combine(profile.Path, "media"),
                MediaPanelMinimumPageWidth = Config.MediaPanelMinimumPageWidthDefault
            }.SaveConfig(profile.Path);

            DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
            TaggingPage? page = null;
            Window window = new() { Width = 1920, Height = 900, Classes = { MotionPolicy.OffClass } };
            try
            {
                await host.StartAsync();
                TagQueueItem[] items = Enumerable.Range(1, 5).Select(index => TaggingLayoutRhythmTests.Item() with
                {
                    AssetId = "tag-asset-" + index,
                    MediaId = "tag-media-" + index,
                    Name = $"clip-{index}.mp4"
                }).ToArray();
                await host.EnqueueTagQueueAsync(items);

                int sharedWidth = 372;
                MediaPanelSide sharedSide = MediaPanelSide.Right;
                List<int> savedWidths = [];
                List<(MediaSidebarPlacement Placement, int Height)> savedDock = [];
                List<bool> savedLocks = [];
                List<bool> savedEnabled = [];
                page = new TaggingPage(host)
                {
                    TagServices = host.SelectionTagServices(),
                    OpenGallery = (_, _) => Task.CompletedTask,
                    ReadPanelLayout = () => MediaPageLayout.Standard with { PanelWidth = sharedWidth, PanelSide = sharedSide },
                    SavePanelWidth = width => { sharedWidth = width; savedWidths.Add(width); },
                    SavePanelDock = (placement, height, _) => savedDock.Add((placement, height)),
                    SavePanelLayoutLock = locked => savedLocks.Add(locked),
                    SavePanelEnabled = (narrow, _) => { if (narrow.HasValue) savedEnabled.Add(narrow.Value); }
                };
                page.RestorePanelEnabled(true);
                window.Content = page;
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.ActivateAsync();
                page.Filter = TaggingQueueFilter.All;
                page.ShownList.SelectedIndex = 0;
                Settle(window, 1920, 900);

                Assert.True(page.IsPanelShown);
                Assert.False(page.IsPanelAtBottom);
                ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
                Assert.Empty(page.GetLogicalDescendants().OfType<BottomDockHost>());

                ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.PanelVideo);
                await page.PanelVideoController.ConfigureAsync(
                    new ReaderInlineVideoOptions(true, false, 2, 256) { SidebarAutoplay = false });
                RecordingVideoPlayer livePlayer = new();
                Assert.True(await page.PanelVideoController.PlayAsync(slot, () => livePlayer));
                int detachCount = 0;
                Border probe = new() { Width = 4, Height = 4 };
                probe.DetachedFromVisualTree += (_, _) => detachCount++;
                panel.FrameArea.Children.Add(probe);

                panel.Describe("No. 1", "clip-1.mp4", "1920×1080", canOpen: true, mediumKey: panel.DescribedMediumKey);
                Assert.True(panel.Open.Focus(NavigationMethod.Tab));
                Assert.True(panel.IsKeyboardFocusWithin);

                // Deliver and arrange each headless resize before running the deferred dock layout.
                int rowChanges = 0;
                panel.PropertyChanged += (_, e) => { if (e.Property == Grid.RowProperty) rowChanges++; };
                window.PlatformImpl!.Resize(new Size(640, 900), WindowResizeReason.User);
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                window.UpdateLayout();
                Assert.Equal(640, page.Bounds.Width);
                window.PlatformImpl!.Resize(new Size(1920, 900), WindowResizeReason.User);
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                window.UpdateLayout();
                Assert.Equal(1920, page.Bounds.Width);
                Settle(window, 1920, 900);
                Assert.Equal(0, rowChanges);
                Assert.False(page.IsPanelAtBottom);

                Control dockGrip = panel.HeaderRow;
                Grid dockHost = Assert.IsType<Grid>(panel.GetVisualParent());
                foreach ((PanelDragEdge edge, MediaSidebarPlacement expected) in new[]
                {
                    (PanelDragEdge.Top, MediaSidebarPlacement.Top),
                    (PanelDragEdge.Bottom, MediaSidebarPlacement.Bottom),
                    (PanelDragEdge.Left, MediaSidebarPlacement.Left),
                    (PanelDragEdge.Right, MediaSidebarPlacement.FixedRight)
                })
                {
                    DragDock(window, dockHost, dockGrip, edge);
                    Assert.Equal(expected, savedDock[^1].Placement);
                    if (edge == PanelDragEdge.Top)
                    {
                        Control header = page.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "TaggingSections");
                        Rect dock = new(panel.TranslatePoint(default, page)!.Value, panel.Bounds.Size);
                        Rect tools = new(header.TranslatePoint(default, page)!.Value, header.Bounds.Size);
                        Assert.True(header.IsEffectivelyVisible && dock.Bottom <= tools.Top, $"Tagging {dock} above {tools}");
                    }
                    Assert.Equal(edge == PanelDragEdge.Bottom, page.IsPanelAtBottom);
                    Assert.Equal(edge == PanelDragEdge.Right ? 2 : 0, Grid.GetColumn(panel));
                    Assert.Equal(MediaPanelSide.Right, sharedSide);
                    Assert.Same(slot, page.PanelVideo);
                    Assert.Equal(1, page.PanelVideoController.PlayingCount);
                    Assert.True(panel.IsKeyboardFocusWithin);
                    Assert.Equal(0, page.ShownList.SelectedIndex);
                    Assert.Equal(0, detachCount);
                    cycles.AssertNoCycles($"Drag Tagging to {edge}");
                }
                DragDock(window, dockHost, dockGrip, PanelDragEdge.Left, cancel: true);
                Assert.Equal(MediaSidebarPlacement.FixedRight, page.PanelPlacement);
                ToggleDockLock(panel.SettingsButton);
                Assert.Equal(new[] { true }, savedLocks);
                Assert.False(page.PanelResizeGrip.IsVisible);
                DragDock(window, dockHost, dockGrip, PanelDragEdge.Left, locked: true);
                Assert.Equal(MediaSidebarPlacement.FixedRight, page.PanelPlacement);
                ToggleDockLock(panel.SettingsButton);
                Assert.Equal(new[] { true, false }, savedLocks);
                Assert.True(panel.Open.Focus(NavigationMethod.Tab));
                page.ApplyPanelPlacement(MediaSidebarPlacement.Auto, save: false);
                Settle(window, 640, 900);
                DragDock(window, dockHost, dockGrip, PanelDragEdge.Bottom, sideFits: false);
                Assert.Equal(MediaSidebarPlacement.Bottom, savedDock[^1].Placement);
                Assert.Same(slot, page.PanelVideo);
                Assert.Equal(0, livePlayer.DisposeCalls);
                Control stageGrip = Assert.IsAssignableFrom<Control>(panel.BottomStageGrip);
                Assert.True(stageGrip.IsEffectivelyVisible && stageGrip.IsEffectivelyEnabled);
                page.SetPanelLayoutLock(true, save: false);
                Settle(window, 640, 900);
                Assert.False(stageGrip.IsEffectivelyVisible);
                Assert.False(stageGrip.IsEffectivelyEnabled);
                page.SetPanelLayoutLock(false, save: false);
                Settle(window, 640, 900);
                Assert.True(stageGrip.IsEffectivelyVisible && stageGrip.IsEffectivelyEnabled);
                page.ApplyPanelPlacement(MediaSidebarPlacement.Auto, save: false);

                // 900 DIP height: 1920 & 1280 -> Side; 950 & 640 -> Bottom; same panel, live video, focus & selection survive.
                foreach ((int width, bool expectBottom) in new[] { (1440, false), (1280, false), (1920, false), (950, true), (640, true), (360, true), (1920, false), (1280, false), (950, true) })
                {
                    Settle(window, width, 900);
                    cycles.AssertNoCycles($"Tagging at {width}×900");
                    Assert.Same(panel, page.PanelForTests);
                    Assert.True(page.IsPanelShown, $"Tagging shown at {width}x900");
                    Assert.Equal(expectBottom, page.IsPanelAtBottom);
                    Assert.Equal(expectBottom, panel.IsBottomDock);
                    Assert.Empty(page.GetLogicalDescendants().OfType<BottomDockHost>());
                    Assert.Equal(0, detachCount);
                    Assert.Equal(1, page.PanelVideoController.Created);
                    Assert.Equal(1, page.PanelVideoController.LiveCount);
                    Assert.Equal(1, page.PanelVideoController.PlayingCount);
                    Assert.Equal(0, livePlayer.PauseCalls);
                    Assert.Equal(0, livePlayer.DisposeCalls);
                    Assert.Equal(0, page.ShownList.SelectedIndex);
                    Assert.True(panel.IsKeyboardFocusWithin, $"Tagging sidebar focus survived at {width}x900");

                    if (width == 360) Assert.False(panel.UsesHorizontalContentLayout);
                    if (expectBottom && width >= 640)
                    {
                        panel.Describe("No. 1", "clip-1.mp4", "1920×1080", canOpen: true, mediumKey: panel.DescribedMediumKey);
                        Settle(window, width, 900);
                        Assert.True(panel.UsesHorizontalContentLayout);
                        Assert.True(panel.Details.IsVisible);
                        double cardRight = panel.Card.TranslatePoint(new Point(panel.Card.Bounds.Width, 0), panel)!.Value.X;
                        double detailsLeft = panel.Details.TranslatePoint(default, panel)!.Value.X;
                        Assert.True(detailsLeft >= cardRight - 0.5, $"Preview left ({cardRight}) of details ({detailsLeft}) at {width}x900");
                    }
                }
                // The Tagging page keeps its editor, and the info popup leaves it and the preview in place.
                // This matrix uses a recording player and queue entries with synthetic paths. Decode a real
                // poster for the stage so the info control has a picture corner to attach to.
                using var posterFile = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
                foreach ((MediaPanelSide side, MediaSidebarPlacement placement, int width, bool bottom) in new[]
                {
                    (MediaPanelSide.Left, MediaSidebarPlacement.Right, 1920, false),
                    (MediaPanelSide.Right, MediaSidebarPlacement.Right, 1920, false),
                    (MediaPanelSide.Right, MediaSidebarPlacement.Bottom, 950, true),
                    (MediaPanelSide.Right, MediaSidebarPlacement.Auto, 360, true)
                })
                {
                    sharedSide = side;
                    page.ApplyPanelLayout();
                    page.ApplyPanelPlacement(placement, save: false);
                    Settle(window, width, 900);
                    Assert.Equal(bottom, panel.IsBottomDock);
                    if (!bottom) Assert.Equal(side == MediaPanelSide.Left ? 0 : 2, Grid.GetColumn(panel));
                    Assert.True(SidePanelDesignTests.ById<ToggleButton>(panel, "TaggingStageBarRating3").IsEffectivelyVisible);
                    Bitmap poster = new(posterFile.Asset.Path);
                    panel.ShowPicture(poster, bitmap => bitmap.Dispose(), playable: true,
                        double.PositiveInfinity, double.PositiveInfinity, mediumKey: panel.DescribedMediumKey, source: poster.PixelSize);
                    Settle(window, width, 900);
                    await BooruTestSupport.WaitAsync(() => ReferenceEquals(poster, panel.Shown) && panel.InfoToggle.IsEffectivelyVisible,
                        "the facts control over the decoded Tagging preview");
                    Rect frame = panel.Frame.Bounds;
                    Assert.False(panel.FactsFlyout.IsOpen);
                    ContextGestures.Click(panel.InfoToggle);
                    Assert.True(panel.FactsFlyout.IsOpen);
                    Assert.DoesNotContain(panel.FactsFlyout.Body, panel.GetVisualDescendants());
                    Assert.Equal(frame, panel.Frame.Bounds);
                    Assert.Same(poster, panel.Shown);
                    ContextGestures.Click(panel.InfoToggle);
                    Assert.False(panel.FactsFlyout.IsOpen);
                }
                page.ApplyPanelPlacement(MediaSidebarPlacement.Auto, save: false);
                Settle(window, 950, 900);

                // PanelResizeGrip resizes and resets TaggingPanelDockHeight separately from shared MediaLayout.PanelWidth.
                PanelResizeGrip grip = page.PanelResizeGrip;
                Assert.Equal(Orientation.Horizontal, grip.Orientation);
                Assert.Equal(Texts.T("media.sidebar.dock.resize"), AutomationProperties.GetName(grip));
                Assert.Equal(Texts.T("media.sidebar.dock.resizeHint"), AutomationProperties.GetHelpText(grip));
                int beforeResize = (int)Math.Round(dockHost.RowDefinitions[Grid.GetRow(panel)].ActualHeight);
                Assert.True(grip.ResizeKey!(Key.Up));
                Settle(window, 950, 900);
                Assert.Equal(beforeResize + (int)AdaptiveMediaDockRules.KeyStep, page.PanelDockHeight);
                Assert.Equal(page.PanelDockHeight, dockHost.RowDefinitions[Grid.GetRow(panel)].ActualHeight, tolerance: 1);
                Assert.Equal(page.PanelDockHeight, panel.Bounds.Height + panel.Margin.Top + panel.Margin.Bottom, tolerance: 1);
                Assert.Equal(372, sharedWidth);
                Assert.Empty(savedWidths);
                Assert.Contains(savedDock, item => item.Height == page.PanelDockHeight);

                grip.ResetRequested!();
                Settle(window, 950, 900);
                Assert.Equal(Config.TaggingPanelDockHeightDefault, page.PanelDockHeight);

                // Escape on the grip returns focus to the queue without closing the bottom dock.
                Assert.True(grip.Focus(NavigationMethod.Tab));
                KeyEventArgs esc = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = grip };
                grip.RaiseEvent(esc);
                Assert.True(esc.Handled);
                Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
                Assert.True(page.ShownList.IsKeyboardFocusWithin);

                // Returning to Side restores the side resize label cleanly.
                Settle(window, 1280, 900);
                Assert.False(page.IsPanelAtBottom);
                Assert.Equal(Texts.T("media.panel.resize"), AutomationProperties.GetName(grip));
                Assert.Null(AutomationProperties.GetHelpText(grip));

                // Sidebar gear menu switches placement (Bottom / Auto) and persists TaggingPanelPlacement.
                MenuFlyout settingsMenu = Assert.IsType<MenuFlyout>(panel.SettingsButton.Flyout);
                settingsMenu.ShowAt(panel.SettingsButton);
                MenuItem bottomRadio = Assert.Single(settingsMenu.Items.OfType<MenuItem>(), item => item.Name == "ReaderMediaSidebarPlacementBottom");
                MenuItem autoRadio = Assert.Single(settingsMenu.Items.OfType<MenuItem>(), item => item.Name == "ReaderMediaSidebarPlacementAuto");
                settingsMenu.Hide();
                bottomRadio.Command!.Execute(null);
                Settle(window, 1920, 900);
                Assert.Equal(MediaSidebarPlacement.Bottom, page.PanelPlacement);
                Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
                autoRadio.Command!.Execute(null);
                Settle(window, 1920, 900);
                Assert.Equal(MediaSidebarPlacement.Auto, page.PanelPlacement);
                Assert.True(page.IsPanelShown && !page.IsPanelAtBottom);

                // 480 DIP height: 1920 & 1280 -> Side; 950 & 640 -> Hidden (height insufficient) and live video retires cleanly.
                foreach ((int width, bool expectShown) in new[] { (1920, true), (1280, true), (950, false), (640, false) })
                {
                    Settle(window, width, 480);
                    Assert.Equal(expectShown, page.IsPanelShown);
                    Assert.False(page.IsPanelAtBottom);
                    Assert.True(page.PanelToggle.IsVisible);
                    Assert.Equal(!expectShown, page.IsPanelCollapsedByHeight);
                }
                Assert.Equal(1, livePlayer.DisposeCalls);

                // Exercise the single manual choice with automatic wide opening disabled.
                page.ConfigurePanelInfo(ReaderMediaPreferences.Default with { WideSidebarAutoOpen = false });
                // Restoring height brings back bottom dock; ✕ closes and persists across all widths.
                Settle(window, 950, 900);
                Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
                panel.Close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle(window, 950, 900);
                Assert.Contains(false, savedEnabled);
                foreach ((int w, int h) in new[] { (950, 900), (1920, 900), (640, 900) })
                {
                    Settle(window, w, h);
                    Assert.False(page.IsPanelShown);
                }
                foreach (int width in new[] { 640, 950, 1280, 1440, 1920 })
                {
                    Settle(window, width, 900);
                    page.TogglePanel();
                    Settle(window, width, 900);
                    Assert.True(page.IsPanelShown);
                    page.TogglePanel();
                    Settle(window, width, 900);
                    Assert.False(page.IsPanelShown);
                    cycles.AssertNoCycles($"Tagging panel open and close at {width} DIP");
                }

                page.TogglePanel();
                MediaSidebarPlacement previousPlacement = page.PanelPlacement;
                page.ApplyPanelPlacement(MediaSidebarPlacement.Bottom, save: false);
                Settle(window, 1920, 900);
                Control lockedStageGrip = Assert.IsAssignableFrom<Control>(panel.BottomStageGrip);
                Assert.True(lockedStageGrip.IsEffectivelyEnabled && lockedStageGrip.IsTabStop);
                page.SetPanelLayoutLock(true, save: false);
                Settle(window, 1920, 900);
                Assert.False(lockedStageGrip.IsEffectivelyEnabled);
                Assert.False(lockedStageGrip.IsTabStop);
                page.SetPanelLayoutLock(false, save: false);
                page.ApplyPanelPlacement(previousPlacement, save: false);
                page.SetPanelLayoutLock(true, save: false);
                Settle(window, 1920, 900);
                ListBox queue = page.ShownList;
                TagQueueKey source = page.Rows[0].Key, target = page.Rows[1].Key;
                Point RowPoint(int index)
                {
                    var row = Assert.IsType<ListBoxItem>(queue.ContainerFromIndex(index));
                    var local = new Point(row.Bounds.Width * 0.4, row.Bounds.Height / 2);
                    return Assert.IsType<Point>(row.TranslatePoint(local, window));
                }
                Point from = RowPoint(0), to = RowPoint(1);
                window.MouseDown(from, MouseButton.Left);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                Assert.DoesNotContain(dockHost.Children.OfType<PanelDragZones>(), zones => zones.IsDragging);
                window.MouseUp(to, MouseButton.Left);
                BooruComponentDispatcher.WaitUntil(() => page.Queue.IndexOf(source) > page.Queue.IndexOf(target),
                    "the dragged Tagging entry was reordered");
                Assert.Equal(MediaSidebarPlacement.Auto, page.PanelPlacement);
            }
            finally
            {
                window.Close();
                page?.Dispose();
                await host.DisposeAsync();
            }
        });

    // ---- 6. Booru matrix (640/950/1280/1920 × 480/900), Info-Dock, Posts-Dock, Preview Privacy, resize, Esc/✕ ----

    [Fact]
    public void BooruMediaSidebarDocksAcrossMatrixKeepsInfoPostsDockAndPrivacyIntact() =>
        BooruMediaSidebarTests.InWindow((harness, model, view, window) =>
        {
            using DockLayoutCycleProbe cycles = new();
            int sharedWidth = 372;
            List<int> savedWidths = [];
            List<(MediaSidebarPlacement Placement, int Height)> savedDock = [];
            List<bool> savedLocks = [];
            List<bool> savedOpen = [];
            view.ReadMediaSidebarWidth = () => sharedWidth;
            view.SaveMediaSidebarWidth = width => { sharedWidth = width; savedWidths.Add(width); };
            view.SaveMediaSidebarDock = (placement, height, _) => savedDock.Add((placement, height));
            view.SaveMediaSidebarLayoutLock = locked => savedLocks.Add(locked);
            view.SaveMediaSidebar = open => savedOpen.Add(open);

            harness.Serve(pages: 1, perPage: 3);
            view.SetResultView(BooruResultView.Grid, save: false);
            view.ApplyListProfile(new Config { BooruDetailSections = new() { Grid = new(Info: true) } });
            BooruMediaSidebarTests.Search(model, view);
            Settle(window, 1920, 900);

            BooruMediaSidebar sidebar = BooruMediaSidebarTests.Sidebar(view);
            Assert.True(view.IsMediaSidebarShown && !view.IsMediaSidebarAtBottom);
            Assert.Empty(view.GetLogicalDescendants().OfType<BottomDockHost>());
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<Border>(), border => border.Name == "BooruMediaOverlayShadow");

            // Watch the preview frame directly so any reparenting/detachment across Side <-> Bottom is caught.
            int previewDetachCount = 0;
            sidebar.PreviewFrameForTests.DetachedFromVisualTree += (_, _) => previewDetachCount++;

            Control dockGrip = sidebar.HeaderRow;
            Grid dockHost = Assert.IsType<Grid>(sidebar.GetVisualParent()!.GetVisualParent());
            foreach ((PanelDragEdge edge, MediaSidebarPlacement expected) in new[]
            {
                (PanelDragEdge.Bottom, MediaSidebarPlacement.Bottom),
                (PanelDragEdge.Left, MediaSidebarPlacement.Left),
                (PanelDragEdge.Right, MediaSidebarPlacement.Right)
            })
            {
                DragDock(window, dockHost, dockGrip, edge);
                Assert.Equal(expected, savedDock[^1].Placement);
                Assert.Equal(edge == PanelDragEdge.Bottom, view.IsMediaSidebarAtBottom);
                Assert.Equal(0, previewDetachCount);
                cycles.AssertNoCycles($"Drag Booru to {edge}");
            }
            DragDock(window, dockHost, dockGrip, PanelDragEdge.Bottom, cancel: true);
            Assert.Equal(MediaSidebarPlacement.Right, view.MediaSidebarPlacement);
            view.SetMediaSidebarLayoutLock(true);
            Assert.Equal(new[] { true }, savedLocks);
            Assert.False(view.MediaSidebarResizeGrip!.IsVisible);
            DragDock(window, dockHost, dockGrip, PanelDragEdge.Bottom, locked: true);
            Assert.Equal(MediaSidebarPlacement.Right, view.MediaSidebarPlacement);
            view.SetMediaSidebarLayoutLock(false);
            Assert.Equal(new[] { true, false }, savedLocks);
            view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Auto);
            Settle(window, 640, 900);
            DragDock(window, dockHost, dockGrip, PanelDragEdge.Bottom, sideFits: false);
            Assert.Equal(MediaSidebarPlacement.Bottom, savedDock[^1].Placement);
            view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Auto);

            // Enable Blur preview privacy and verify it stays intact across Side <-> Bottom umdocking.
            BooruPreviewTreatment activeTreatment = BooruPreviewTreatment.Blur;
            sidebar.Treatment = _ => activeTreatment;
            sidebar.RefreshPreviewTreatment();
            BooruPreviewPresentation presentation = Assert.Single(sidebar.GetVisualDescendants().OfType<BooruPreviewPresentation>());
            Assert.Equal(BooruPreviewTreatment.Blur, presentation.Treatment);
            Assert.False(presentation.IsPictureExposed);

            // 900 DIP height: 1920, 1280 -> Side; 950 and 640 -> Bottom (horizontal preview + details).
            foreach ((int width, bool expectBottom) in new[] { (1440, false), (1280, false), (1920, false), (950, true), (640, true), (360, true), (1920, false), (1280, false), (640, true) })
            {
                Settle(window, width, 900);
                cycles.AssertNoCycles($"Booru at {width}×900");
                Assert.True(view.IsMediaSidebarShown, $"Booru shown at {width}x900");
                Assert.Equal(expectBottom, view.IsMediaSidebarAtBottom);
                Assert.Equal(expectBottom, sidebar.IsBottomDock);
                Assert.Equal(0, previewDetachCount);
                Assert.Equal(BooruPreviewTreatment.Blur, presentation.Treatment);
                Assert.False(presentation.IsPictureExposed);
                Assert.Empty(view.GetLogicalDescendants().OfType<BottomDockHost>());

                if (expectBottom)
                {
                    Assert.True(sidebar.SourceTagsAvailable);
                    Assert.False(sidebar.ShowsSourceTagContent);
                    Assert.Null(sidebar.Tags.Content);
                    Rect previewRect = BooruMediaSidebarTests.In(sidebar.PreviewFrameForTests, sidebar);
                    Rect detailsRect = BooruMediaSidebarTests.In(sidebar.DetailsColumnForTests, sidebar);
                    Assert.True(previewRect.Right <= detailsRect.Left + 0.5);
                }
            }

            // Hide privacy treatment also stays intact at bottom and when switching back to Side.
            activeTreatment = BooruPreviewTreatment.Hide;
            sidebar.RefreshPreviewTreatment();
            Assert.Equal(BooruPreviewTreatment.Hide, presentation.Treatment);
            Assert.False(presentation.IsPictureExposed);
            Settle(window, 1280, 900);
            Assert.Equal(BooruPreviewTreatment.Hide, presentation.Treatment);
            Assert.False(presentation.IsPictureExposed);
            Settle(window, 640, 900);
            Assert.Equal(BooruPreviewTreatment.Hide, presentation.Treatment);
            Assert.False(presentation.IsPictureExposed);

            // Hidden media must not expose facts, even in a horizontal dock.
            ContentControl facts = sidebar.Facts;
            Assert.False(facts.IsEffectivelyVisible);
            activeTreatment = BooruPreviewTreatment.Show;
            sidebar.RefreshPreviewTreatment();
            Settle(window, 640, 900);

            // An explicit Info choice survives redocking between different layouts.
            Assert.True(facts.IsEffectivelyVisible);
            Rect previewBeforeFacts = sidebar.PreviewFrameForTests.Bounds;
            BooruMediaSidebarTests.ExpandInfo(sidebar, window);
            Assert.True(facts.IsEffectivelyVisible);
            Assert.True(facts.Bounds.Height > 0);
            Assert.Equal(previewBeforeFacts, sidebar.PreviewFrameForTests.Bounds);
            sidebar.ToggleFacts();
            Settle(window, 640, 900);
            Assert.False(sidebar.Facts.IsEffectivelyVisible,
                $"After closing Info at {sidebar.Bounds.Size}, checked={sidebar.Info.IsChecked}, inline={sidebar.IsVisualAncestorOf(facts)}");
            Settle(window, 1280, 900);
            Assert.False(sidebar.Facts.IsEffectivelyVisible);
            Settle(window, 640, 900);
            Assert.False(sidebar.Facts.IsEffectivelyVisible);
            BooruMediaSidebarTests.ExpandInfo(sidebar, window);
            Assert.True(sidebar.Facts.IsEffectivelyVisible);

            // PanelResizeGrip resizes and resets BooruMediaSidebarDockHeight separately from shared MediaLayout.PanelWidth.
            PanelResizeGrip grip = Assert.IsType<PanelResizeGrip>(view.MediaSidebarResizeGrip);
            Assert.Equal(Orientation.Horizontal, grip.Orientation);
            Assert.Equal(Texts.T("media.sidebar.dock.resize"), AutomationProperties.GetName(grip));
            Assert.Equal(Texts.T("media.sidebar.dock.resizeHint"), AutomationProperties.GetHelpText(grip));
            int beforeResize = (int)Math.Round(sidebar.GetVisualParent()!.Bounds.Height);
            Assert.True(grip.ResizeKey!(Key.Up));
            Settle(window, 640, 900);
            Assert.Equal(beforeResize + (int)AdaptiveMediaDockRules.KeyStep, view.MediaSidebarDockHeight);
            Assert.Equal(372, sharedWidth);
            Assert.Empty(savedWidths);
            Assert.Contains(savedDock, item => item.Height == view.MediaSidebarDockHeight);

            grip.ResetRequested!();
            Settle(window, 640, 900);
            Assert.Equal(AdaptiveMediaDockRules.BottomHeightDefault, view.MediaSidebarDockHeight);

            // Gallery mode with Posts-Dock at 640x900: Details and Posts-Dock sit side-by-side without detaching and stay collapsible.
            Assert.True(view.OpenGallery("101"));
            Settle(window, 640, 900);
            Assert.True(view.IsMediaSidebarShown && view.IsMediaSidebarAtBottom);
            Assert.False(sidebar.ShowPreview);
            Assert.True(sidebar.TagsOpen && sidebar.ShowsSourceTagContent);
            BooruGalleryHitsDock postsDock = Assert.Single(view.GetVisualDescendants().OfType<BooruGalleryHitsDock>(),
                dock => dock.Name == "BooruGalleryHitsDock");
            int postsDetachCount = 0;
            postsDock.DetachedFromVisualTree += (_, _) => postsDetachCount++;
            Assert.True(postsDock.IsEffectivelyVisible);
            Rect sidebarInView = BooruMediaSidebarTests.In(sidebar, view);
            Rect postsInView = BooruMediaSidebarTests.In(postsDock, view);
            Assert.True(postsInView.Left >= sidebarInView.Right - 0.5,
                $"Gallery Posts-Dock ({postsInView}) should sit beside Details ({sidebarInView}) at 640x900");

            ToggleButton postsDisclosure = Assert.Single(postsDock.GetVisualDescendants().OfType<ToggleButton>(),
                button => button.Name == "BooruGalleryHitsDisclosure");
            Assert.True(postsDisclosure.IsEnabled && postsDisclosure.IsChecked == true);
            ContextGestures.Click(postsDisclosure);
            Settle(window, 640, 900);
            Assert.True(postsDisclosure.IsEnabled && postsDisclosure.IsChecked == false);
            Assert.True(BooruMediaSidebarTests.In(postsDock, view).Top >= BooruMediaSidebarTests.In(sidebar, view).Bottom - 1);
            ContextGestures.Click(postsDisclosure);
            Settle(window, 640, 900);
            Assert.True(postsDisclosure.IsChecked == true);
            Assert.True(BooruMediaSidebarTests.In(postsDock, view).Left >= BooruMediaSidebarTests.In(sidebar, view).Right - 0.5);

            // Returning to Side restores vertical Gallery Posts-Dock with its own resize grip and zero detachment.
            Settle(window, 1280, 900);
            Assert.False(view.IsMediaSidebarAtBottom);
            Assert.Equal(0, postsDetachCount);
            Assert.Equal(Texts.T("media.panel.resize"), AutomationProperties.GetName(grip));
            PanelResizeGrip galleryGrip = BooruMediaSidebarTests.ById<PanelResizeGrip>(view, "BooruGalleryHitsGrip");
            Assert.True(galleryGrip.IsEffectivelyVisible);
            view.SetMediaSidebarLayoutLock(true, save: false);
            Settle(window, 1280, 900);
            Assert.False(galleryGrip.IsEffectivelyVisible);
            Assert.False(galleryGrip.IsEffectivelyEnabled);
            Assert.False(galleryGrip.ResizeKey!(Key.Up));
            view.SetMediaSidebarLayoutLock(false, save: false);
            Settle(window, 1280, 900);
            Assert.True(galleryGrip.IsEffectivelyVisible && galleryGrip.IsEffectivelyEnabled);

            // Placement switch (Bottom / Auto) works and persists BooruMediaSidebarPlacement.
            view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Bottom);
            Settle(window, 1920, 900);
            Assert.Equal(MediaSidebarPlacement.Bottom, view.MediaSidebarPlacement);
            Assert.True(view.IsMediaSidebarShown && view.IsMediaSidebarAtBottom);
            view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Auto);
            Settle(window, 1920, 900);
            Assert.Equal(MediaSidebarPlacement.Auto, view.MediaSidebarPlacement);
            Assert.True(view.IsMediaSidebarShown && !view.IsMediaSidebarAtBottom);

            // 480 DIP height: 1920, 1280, 950 -> Side; 640 -> Hidden (height insufficient).
            view.SetResultView(BooruResultView.Grid, save: false);
            foreach ((int width, bool expectShown) in new[] { (1920, true), (1280, true), (950, true), (640, false) })
            {
                Settle(window, width, 480);
                Assert.Equal(expectShown, view.IsMediaSidebarShown);
                Assert.False(view.IsMediaSidebarAtBottom);
                Assert.Equal(!expectShown, view.IsMediaSidebarCollapsedByHeight);
            }

            // Returning to 640x900 restores bottom dock; ✕ closes and persists BooruMediaSidebar = false across all widths.
            Settle(window, 640, 900);
            Assert.True(view.IsMediaSidebarShown && view.IsMediaSidebarAtBottom);
            sidebar.Close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window, 640, 900);
            Assert.Contains(false, savedOpen);
            foreach ((int w, int h) in new[] { (640, 900), (1280, 900), (1920, 900) })
            {
                Settle(window, w, h);
                Assert.False(view.IsMediaSidebarShown);
            }
            foreach (int width in new[] { 640, 950, 1280, 1440, 1920 })
            {
                Settle(window, width, 900);
                view.RestoreMediaSidebar(open: true);
                Settle(window, width, 900);
                Assert.True(view.IsMediaSidebarShown);
                view.RestoreMediaSidebar(open: false);
                Settle(window, width, 900);
                Assert.False(view.IsMediaSidebarShown);
                cycles.AssertNoCycles($"Booru panel open and close at {width} DIP");
            }
        });

    internal static void CheckEndActions(Window window, Control tools)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        BooruComponentDispatcher.DrainJobs();
        var buttons = tools.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0)
            .Select(button => (Button: button, Center: button.TranslatePoint(new Rect(button.Bounds.Size).Center, window)!.Value))
            .OrderBy(item => item.Center.X).ToArray();
        Assert.True(buttons.Length >= 2, tools.Name);
        foreach (var (button, center) in new[] { buttons.First(), buttons.Last() })
            Assert.Contains(button, Assert.IsAssignableFrom<Visual>(window.InputHitTest(center)).GetSelfAndVisualAncestors());
    }

    internal static void DragDock(Window window, Grid host, Control grip, PanelDragEdge edge,
        bool sideFits = true, bool includeLeft = true, bool cancel = false, bool locked = false,
        bool includeBottom = true, Point? localStart = null, bool nearTop = false)
    {
        ContextGestures.Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        BooruComponentDispatcher.DrainJobs();
        ContextGestures.CommitRender(window);
        Point start = Assert.IsType<Point>(grip.TranslatePoint(localStart ?? new Rect(grip.Bounds.Size).Center, window));
        // At compact widths a header action may occupy the midpoint. PanelDockDrag
        // reserves buttons and text boxes for clicks. Find a free part of the same row.
        bool Free(Point point) => window.InputHitTest(point) is Visual visual
            && visual.GetSelfAndVisualAncestors().Contains(grip)
            && WorkspaceDrag.Part<Button>(visual, grip) == null
            && WorkspaceDrag.Part<TextBox>(visual, grip) == null;
        if (localStart == null && !Free(start))
        {
            Point origin = Assert.IsType<Point>(grip.TranslatePoint(default, window));
            start = Enumerable.Range(1, (int)(grip.Bounds.Width / 4))
                .Select(i => origin + new Vector(i * 4, grip.Bounds.Height / 2)).First(Free);
        }
        Point local = nearTop && edge != PanelDragEdge.Bottom
            ? new Point(edge switch
            {
                PanelDragEdge.Left => 24,
                PanelDragEdge.Right => host.Bounds.Width - 24,
                _ => host.Bounds.Width / 2
            }, 24)
            : PanelDragZones.ZoneBounds(host.Bounds.Size, edge,
                bottomFits: includeBottom, sideFits: sideFits, includeLeft: includeLeft).Center;
        Point target = Assert.IsType<Point>(host.TranslatePoint(local, window));
        Visual hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(start));
        Assert.Contains(grip, hit.GetSelfAndVisualAncestors());
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Vector(5, 0), RawInputModifiers.LeftMouseButton);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<PanelDragZones>(), zones => zones.IsDragging);
        window.MouseMove(target, RawInputModifiers.LeftMouseButton);
        PanelDragZones feedback = Assert.Single(window.GetVisualDescendants().OfType<PanelDragZones>().Where(zones => zones.IsVisible));
        if (locked)
        {
            Assert.False(feedback.IsDragging);
            Assert.Contains(feedback.Children, child => child.Name == "LockedLayoutNotice" && child.IsVisible);
            Assert.Null(grip.Cursor);
        }
        else
        {
            Assert.True(feedback.IsDragging);
            Assert.Equal(includeLeft && sideFits, feedback.Zone(PanelDragEdge.Left).IsVisible);
            Assert.Equal(sideFits, feedback.Zone(PanelDragEdge.Right).IsVisible);
            Assert.Equal(includeBottom, feedback.Zone(PanelDragEdge.Bottom).IsVisible);
            Assert.Equal(includeBottom, feedback.Zone(PanelDragEdge.Top).IsVisible);
            Assert.Contains("workspace-drop-target", feedback.Zone(edge).Classes);
        }
        if (cancel)
        {
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(feedback.IsDragging);
        }
        window.MouseUp(target, MouseButton.Left);
        ContextGestures.Settle(window);
        Assert.False(feedback.IsDragging);
    }

    private static void ToggleDockLock(Button button)
    {
        MenuFlyout menu = Assert.IsType<MenuFlyout>(button.Flyout);
        menu.ShowAt(button);
        MenuItem row = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Tag is MediaLayoutMenu.LockId);
        MenuItem[] positions = menu.Items.OfType<MenuItem>()
            .Where(item => item.Name?.StartsWith("ReaderMediaSidebarPlacement", StringComparison.Ordinal) == true).ToArray();
        Assert.Equal(5, positions.Length);
        Assert.All(positions, item => Assert.Equal(row.IsChecked != true, item.Command!.CanExecute(null)));
        row.Command!.Execute(null);
        menu.Hide();
    }

    // ---- r111: a top dock stands above every tool row and side list of the page ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShowingTheSavedTopDockImmediatelyMovesTheArchiveThreadListBelowIt(bool largeReader) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = new();
            page.IsReadable = true;
            page.ReaderLargeThreadListShownPreference = largeReader;
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { Sidebar = false, SidebarPlacement = MediaSidebarPlacement.Top });
            Control content = largeReader ? page.DetachReader() : page;
            Window window = new() { Content = content, Width = 1450, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Settle(window, 1450, 900);
                Grid list = page.FindControl<Grid>("ArchiveListPane")!;
                Assert.False(page.IsMediaSidebarShown);
                Assert.True(list.IsEffectivelyVisible);
                Assert.Equal(0, list.Margin.Top);

                page.ToggleMediaSidebar();

                Assert.True(page.IsMediaSidebarShown);
                Assert.True(list.Margin.Top > 0);
                Settle(window, 1450, 900);
                ReaderMediaSidebar dock = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                Border posts = page.FindControl<Border>("ArchiveReaderContent")!;
                Assert.True(dock.Bounds.Width > posts.Bounds.Width);
                Rect InWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
                Rect panel = InWindow(dock);
                Assert.InRange(panel.Top, 0, WorkspaceMetrics.Space12);
                foreach (Control row in new Control[] { list, page.FindControl<StackPanel>("ReaderHeaderRows")! })
                {
                    Assert.True(row.IsEffectivelyVisible);
                    Rect tools = InWindow(row);
                    Assert.True(panel.Bottom <= tools.Top, $"{row.Name}: {panel} above {tools}, large={largeReader}");
                }
            }
            finally
            {
                if (largeReader) { window.Content = null; page.AttachReader(content); }
                window.Close();
                page.EndLifetime();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TopDockLeavesThreeThreadCardsWhenSearchToolsGrow(bool largeReader) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using DockLayoutCycleProbe cycles = new();
            ArchivePage page = new() { IsReadable = true, ReaderLargeThreadListShownPreference = largeReader };
            page.ApplyReaderMediaPreferences(page.ReaderMedia with
            {
                Sidebar = true, SidebarAlways = true, SidebarPlacement = MediaSidebarPlacement.Top,
                SidebarDockHeight = AdaptiveMediaDockRules.BottomHeightMaximum
            });
            Control content = largeReader ? page.DetachReader() : page;
            Window window = new() { Content = content, Width = 1450, Height = 1000 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Settle(window, 1450, 1000);
                ListBox list = page.FindControl<ListBox>("ArchiveThreads")!;
                list.ItemsSource = Enumerable.Range(1, 10).Select(i => new ArchiveThreadRow(new ArchiveThreadSummary(
                    new ResourceId("synthetic", "b", i.ToString()), "", "Thread", "", ThreadSourceState.Archived,
                    true, DateTimeOffset.UnixEpoch, null, 1, 1))).ToArray();
                Settle(window, 1450, 1000);
                ReaderMediaSidebar dock = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                double initial = dock.Bounds.Height;
                ScrollViewer search = page.FindControl<ScrollViewer>("ArchiveSearchPanelScroll")!;
                search.MinHeight = search.MaxHeight;
                Settle(window, 1450, 1000);
                Assert.True(dock.Bounds.Height < initial);
                double expanded = dock.Bounds.Height;
                page.ArchiveThreadPreviewSizePreference = Config.ArchiveThreadPreviewSizeMaximum;
                Settle(window, 1450, 1000);
                Assert.True(page.IsMediaSidebarShown && dock.Bounds.Height < expanded);
                double withLargeCards = dock.Bounds.Height;
                Control third = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(2));
                double bottom = third.TranslatePoint(new Point(0, third.Bounds.Height), list)!.Value.Y;
                Assert.InRange(bottom, 3 * Config.ArchiveThreadPreviewSizeMaximum, list.Bounds.Height + 1);

                search.ClearValue(Control.MinHeightProperty);
                Settle(window, 1450, 1000);
                Assert.True(dock.Bounds.Height > withLargeCards);
                double withList = dock.Bounds.Height;
                page.ToggleThreadList();
                Settle(window, 1450, 1000);
                Assert.False(page.IsThreadListVisible);
                Assert.True(dock.Bounds.Height > withList);
                Assert.Equal(AdaptiveMediaDockRules.BottomHeightMaximum, page.ReaderMedia.SidebarDockHeight);
                cycles.AssertNoCycles("Top dock with a changing thread list header");
            }
            finally
            {
                if (largeReader) { window.Content = null; page.AttachReader(content); }
                window.Close();
                page.EndLifetime();
            }
        });

    [Fact]
    public void MediaPanelAtTheTopStandsAboveTheToolbarAndTheTagList() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaPage page = new(_ => throw new InvalidOperationException("The fixture uses a synthetic index."))
            {
                IsAvailable = true,
                PanelMinimumPageWidthSource = () => 1000,
                TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
            };
            page.ApplyLayout(page.PageLayout with
            {
                Panel = true, TagList = true, PanelSide = MediaPanelSide.Right, TagListSide = MediaTagListSide.Left,
                PanelWidth = 420, TagListWidth = 260
            }, save: false);
            Window window = new() { Content = page, Width = 1600, Height = 1000 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                page.ShowSnapshotForTests(new MediaLibrarySnapshot([MediaTagCountsTests.Entry(1)], [], [], complete: true));
                Settle(window, 1600, 1000);
                page.SelectFirstShownMedium();
                Settle(window, 1600, 1000);
                ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                Visual panelParent = panel.GetVisualParent()!;

                BooruComponentDispatcher.Wait(page.TagCountTask);
                MediaTagCount[] source = Enumerable.Range(1, 500)
                    .Select(i => new MediaTagCount(MediaTagGroup.Source, $"tag{i:D3}", $"tag{i:D3}", 1)).ToArray();
                page.TagSidebar.Top = () => source.Length;
                page.TagSidebar.SetCounts(new MediaTagCountResult([], source, 1, 1, true, true), counting: false);
                Settle(window, 1600, 1000);
                ScrollViewer TagScroll() => Assert.Single(page.TagSidebar.List.GetVisualDescendants().OfType<ScrollViewer>());
                Vector offset = new(0, 1931);
                TagScroll().Offset = offset;
                Settle(window, 1600, 1000);
                Assert.Equal(offset, TagScroll().Offset);

                page.ApplyPanelPlacement(MediaSidebarPlacement.Top, save: false);
                Settle(window, 1600, 1000);
                Assert.Equal(offset, TagScroll().Offset);
                Control header = page.GetVisualDescendants().OfType<Control>().Single(control => control.Name == "MediaPageHeader");
                Rect In(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
                Rect dock = In(panel), tools = In(header), tags = In(page.TagSidebar);
                Assert.Same(panelParent, panel.GetVisualParent());
                Assert.Equal(WorkspacePageGrid.TopInset, dock.Top);
                Assert.True(dock.Bottom <= tools.Top + 1, $"{dock} above {tools}");
                Assert.True(dock.Bottom <= tags.Top + 1, $"{dock} above {tags}");
                Assert.True(dock.Width >= tools.Width + tags.Width, "The top dock spans the tag list and the grid.");
                Assert.True(page.TagSidebar.IsEffectivelyVisible);
                Assert.Equal(0, page.Grid.SelectedIndex);

                void TabFrom(Control grip, Control expected, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    Assert.True(grip.Focus(NavigationMethod.Tab));
                    window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
                    var focused = window.FocusManager?.GetFocusedElement() as Control;
                    Assert.True(expected.IsKeyboardFocusWithin,
                        $"{modifiers} Tab from {grip.Name} expected {expected.Name}, reached {focused?.GetType().Name}#{focused?.Name}");
                }

                TabFrom(page.PanelResizeGrip, page.TagSidebar);
                TabFrom(page.TagListHandle, page.Grid);

                page.ApplyLayout(page.PageLayout with { TagListSide = MediaTagListSide.Right }, save: false);
                Settle(window, 1600, 1000);
                Assert.True(In(page.TagSidebar).Left > In(header).Left);
                TabFrom(page.PanelResizeGrip, page.Grid);
                TabFrom(page.TagListHandle, page.TagSidebar);
                TabFrom(page.TagListHandle, page.Grid, RawInputModifiers.Shift);

                page.ApplyLayout(page.PageLayout with { TagListSide = MediaTagListSide.Left }, save: false);
                TagScroll().Offset = offset;
                Settle(window, 1600, 1000);
                page.ApplyPanelPlacement(MediaSidebarPlacement.Right, save: false);
                Settle(window, 1600, 1000);
                Assert.Equal(offset, TagScroll().Offset);
                Assert.Same(panelParent, panel.GetVisualParent());
                Assert.InRange(In(page.TagSidebar).Top, 0, WorkspaceMetrics.Space12);
                Assert.True(In(panel).Left > In(header).Left);
            }
            finally
            {
                window.Close();
                page.EndLifetime();
            }
        });

    [Fact]
    public void FilterToggleSpansTheThreadListAndAClickStaysAClick() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            Window window = new() { Content = page, Width = 1450, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Settle(window, 1450, 900);
                Grid header = page.FindControl<Grid>("ArchiveThreadListHeader")!;
                FilterToggleButton filters = page.FindControl<FilterToggleButton>("ArchiveFilters")!;
                Assert.Equal(HorizontalAlignment.Stretch, filters.HorizontalAlignment);
                Assert.True(filters.Bounds.Width >= header.Bounds.Width - 64, $"{filters.Bounds.Width} of {header.Bounds.Width}");
                Assert.Equal(HorizontalAlignment.Center, filters.HorizontalContentAlignment);
                Point centre = filters.TranslatePoint(new Rect(filters.Bounds.Size).Center, window)!.Value;
                // Release inside the button so an unconsumed drag would also click it.
                bool? beforeDrag = filters.IsChecked;
                Point moved = centre + new Vector(12, 0);
                window.MouseMove(centre);
                window.MouseDown(centre, MouseButton.Left);
                window.MouseMove(moved, RawInputModifiers.LeftMouseButton);
                Grid split = page.FindControl<Grid>("ArchiveSplit")!;
                PanelDragZones zones = Assert.Single(split.Children.OfType<PanelDragZones>(), z => z.IsDragging);
                Assert.True(zones.IsVisible);
                window.MouseUp(moved, MouseButton.Left);
                Settle(window, 1450, 900);
                Assert.False(zones.IsDragging);
                Assert.Equal(beforeDrag, filters.IsChecked);

                window.MouseMove(centre);
                window.MouseDown(centre, MouseButton.Left);
                window.MouseMove(centre + new Vector(3, 0), RawInputModifiers.LeftMouseButton);
                window.MouseUp(centre + new Vector(3, 0), MouseButton.Left);
                Settle(window, 1450, 900);
                Assert.True(filters.IsChecked == true);
            }
            finally
            {
                window.Close();
                page.EndLifetime();
            }
        });

    [Theory]
    [InlineData("{}", ThreadListEdge.Left)]
    [InlineData("{\"ArchiveThreadListRight\":false}", ThreadListEdge.Left)]
    [InlineData("{\"ArchiveThreadListRight\":true}", ThreadListEdge.Right)]
    [InlineData("{\"ArchiveThreadListRight\":\"Top\"}", ThreadListEdge.Top)]
    [InlineData("{\"ArchiveThreadListRight\":\"Bottom\"}", ThreadListEdge.Bottom)]
    [InlineData("{\"ArchiveThreadListRight\":\"sideways\"}", ThreadListEdge.Left)]
    public void ThreadListPlaceKeepsTheExistingProfileValue(string json, ThreadListEdge expected)
    {
        JsonSerializerOptions options = new() { Converters = { new ThreadListEdgeJsonConverter() } };
        JsonNode node = JsonNode.Parse(json)!;
        ThreadListEdge read = node["ArchiveThreadListRight"] is { } value
            ? JsonSerializer.Deserialize<ThreadListEdge>(value.ToJsonString(), options) : default;
        Assert.Equal(expected, read);
        string written = JsonSerializer.Serialize(read, options);
        Assert.Equal(expected switch
        {
            ThreadListEdge.Right => "true",
            ThreadListEdge.Top => "\"Top\"",
            ThreadListEdge.Bottom => "\"Bottom\"",
            _ => "false"
        }, written);
        Config config = new() { ArchiveThreadListEdge = expected };
        Assert.Equal(expected == ThreadListEdge.Right, config.ArchiveThreadListRight);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThreadListStripRunsAboveOrBelowTheReaderAndReturnsToTheSide(bool largeReader) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            page.ReaderLargeThreadListShownPreference = largeReader;
            Control content = largeReader ? page.DetachReader() : page;
            Window window = new() { Content = content, Width = 1380, Height = 850 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Settle(window, 1380, 850);
                Grid list = page.FindControl<Grid>("ArchiveListPane")!;
                ListBox threads = page.FindControl<ListBox>("ArchiveThreads")!;
                Grid host = Assert.IsType<Grid>(list.Parent);
                Control reader = largeReader ? host.Children.OfType<Control>().Single(child =>
                    !ReferenceEquals(child, list) && child is Grid && child is not PanelDragZones)
                    : page.FindControl<Grid>("ArchiveReaderPane")!;
                Rect In(Control control) => new(control.TranslatePoint(default, host)!.Value, control.Bounds.Size);

                threads.ItemsSource = Enumerable.Range(1, 2000).Select(id =>
                    new ArchiveThreadRow(new(new("offline", "reader", id.ToString()), "", $"Thread {id}", "",
                        ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 1, 1))).ToArray();
                Assert.Equal(104, Config.ArchiveThreadStripHeightDefault);
                Assert.Equal(84, Config.ArchiveThreadStripHeightMinimum);
                Assert.Equal(220, Config.ArchiveThreadStripHeightMaximum);
                SearchBox searchBox = page.FindControl<SearchBox>("ArchiveSearchText")!;
                SearchScopeChip scopeChip = page.FindControl<SearchScopeChip>("ArchiveSearchScope")!;
                Button searchButton = page.FindControl<Button>("SearchArchiveButton")!;
                Border resultsBar = page.FindControl<Border>("ArchiveResultsBar")!;
                foreach (ThreadListEdge edge in new[] { ThreadListEdge.Top, ThreadListEdge.Bottom })
                {
                    page.ArchiveThreadListEdgePreference = edge;
                    Settle(window, 1380, 850);
                    Assert.True(page.IsThreadListStrip);
                    Assert.Equal(2000, threads.ItemCount);
                    Assert.InRange(threads.GetRealizedContainers().Count(), 1, 40);
                    threads.ScrollIntoView(1999);
                    Settle(window, 1380, 850);
                    Assert.NotNull(threads.ContainerFromIndex(1999));
                    Assert.InRange(threads.GetRealizedContainers().Count(), 1, 40);
                    Rect strip = In(list), posts = In(reader);
                    Assert.InRange(strip.Height, ArchivePage.ThreadStripHeightMinimum, ArchivePage.ThreadStripHeightMaximum);
                    double inset = largeReader ? WorkspaceMetrics.Space12 : 0;
                    Assert.Equal(inset, strip.Left, 0.5);
                    Assert.Equal(inset, host.Bounds.Width - strip.Right, 0.5);
                    if (largeReader && edge == ThreadListEdge.Bottom) Assert.Equal(inset, host.Bounds.Height - strip.Bottom, 0.5);
                    Assert.True(posts.Width >= host.Bounds.Width - 1, $"posts {posts} in {host.Bounds}");
                    if (edge == ThreadListEdge.Top) Assert.True(strip.Bottom <= posts.Top + 1, $"{strip} above {posts}");
                    else Assert.True(posts.Bottom <= strip.Top + 1, $"{posts} above {strip}");
                    Assert.Equal(Avalonia.Layout.Orientation.Horizontal,
                        Assert.IsType<VirtualizingStackPanel>(threads.ItemsPanelRoot).Orientation);
                    Assert.Equal(ScrollBarVisibility.Hidden, ScrollViewer.GetHorizontalScrollBarVisibility(threads));
                    Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetVerticalScrollBarVisibility(threads));
                    Assert.Null(searchBox.ScopeChip);
                    Assert.True(scopeChip.Standalone);
                    Assert.False(searchButton.IsVisible);
                    Assert.False(resultsBar.IsVisible);
                    Assert.Equal(240, searchBox.Bounds.Width, 1.0);
                }

                GridSplitter splitter = page.FindControl<GridSplitter>("ArchiveSplitter")!;

                page.ArchiveThreadListEdgePreference = ThreadListEdge.Right;
                Settle(window, 1380, 850);
                Assert.False(page.IsThreadListStrip);
                Assert.Same(scopeChip, searchBox.ScopeChip);
                Assert.False(scopeChip.Standalone);
                Assert.True(searchButton.IsVisible);
                Assert.IsType<MountedStackPanel>(threads.ItemsPanelRoot);
                Assert.Equal(2, Grid.GetColumn(list));
                Assert.Equal(1, Grid.GetColumnSpan(list));
                Assert.Equal(1, Grid.GetColumn(splitter));
                Assert.Equal(1, Grid.GetColumnSpan(splitter));
                Assert.Equal(0, Grid.GetRow(splitter));
                Assert.True(splitter.IsVisible);
                Assert.True(In(list).Left > In(reader).Left);
                Assert.True(In(splitter).Left >= In(reader).Right + PanelResizeGrip.Gutter - 0.5,
                    $"splitter {In(splitter)} must stay clear of reader {In(reader)}");
                Assert.True(In(list).Left >= In(splitter).Right + PanelResizeGrip.Gutter - 0.5,
                    $"splitter {In(splitter)} must stay clear of list {In(list)}");
                Assert.Equal(largeReader ? WorkspaceMetrics.Space12 : 0, host.Bounds.Width - In(list).Right, 0.5);
                page.ArchiveThreadListEdgePreference = ThreadListEdge.Left;
                Settle(window, 1380, 850);
                Assert.Equal(1, Grid.GetColumn(splitter));
                Assert.Equal(1, Grid.GetColumnSpan(splitter));
                Assert.Equal(0, Grid.GetRow(splitter));
                Assert.True(splitter.IsVisible);
                Assert.True(In(splitter).Left >= In(list).Right + PanelResizeGrip.Gutter - 0.5,
                    $"splitter {In(splitter)} must stay clear of list {In(list)}");
                Assert.True(In(reader).Left >= In(splitter).Right + PanelResizeGrip.Gutter - 0.5,
                    $"splitter {In(splitter)} must stay clear of reader {In(reader)}");
                Assert.Equal(largeReader ? WorkspaceMetrics.Space12 : 0, In(list).Left, 0.5);
            }
            finally
            {
                if (largeReader)
                {
                    window.Content = null;
                    page.AttachReader(content);
                }
                window.Close();
                page.EndLifetime();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchiveThreadListSplitterNeverCrossesContentAcrossEdgesAndWidths(bool largeReader) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ArchivePage page = ReaderMediaSidebarLayoutTests.Page();
            page.IsReadable = true;
            page.ReaderLargeThreadListShownPreference = largeReader;
            Control content = largeReader ? page.DetachReader() : page;
            Window window = new() { Content = content, Width = 1920, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                Settle(window, 1920, 900);
                Grid list = page.FindControl<Grid>("ArchiveListPane")!;
                GridSplitter splitter = page.FindControl<GridSplitter>("ArchiveSplitter")!;
                Grid host = Assert.IsType<Grid>(list.Parent);
                Control reader = largeReader ? host.Children.OfType<Control>().Single(child =>
                    !ReferenceEquals(child, list) && child is Grid && child is not PanelDragZones)
                    : page.FindControl<Grid>("ArchiveReaderPane")!;
                Rect In(Control control) => new(control.TranslatePoint(default, host)!.Value, control.Bounds.Size);

                ThreadListEdge[] edges = [ThreadListEdge.Bottom, ThreadListEdge.Left, ThreadListEdge.Right, ThreadListEdge.Top, ThreadListEdge.Left];
                foreach (int width in new[] { 1920, 1380, 960 })
                {
                    foreach (ThreadListEdge edge in edges)
                    {
                        page.ArchiveThreadListEdgePreference = edge;
                        Settle(window, width, 900);
                        Assert.Equal(1, Grid.GetColumn(splitter));
                        Assert.Equal(1, Grid.GetColumnSpan(splitter));
                        Assert.Equal(0, Grid.GetRow(splitter));
                        bool expectSideSplitter = edge is ThreadListEdge.Left or ThreadListEdge.Right && width >= 1000;
                        Assert.Equal(expectSideSplitter, splitter.IsVisible);
                        if (!expectSideSplitter) continue;
                        Rect listBox = In(list), readerBox = In(reader), splitBox = In(splitter);
                        Assert.False(splitBox.Intersects(listBox), $"width={width} edge={edge}: splitter {splitBox} overlaps list {listBox}");
                        Assert.False(splitBox.Intersects(readerBox), $"width={width} edge={edge}: splitter {splitBox} overlaps reader {readerBox}");
                        Rect leftPane = edge == ThreadListEdge.Left ? listBox : readerBox;
                        Rect rightPane = edge == ThreadListEdge.Left ? readerBox : listBox;
                        Assert.True(splitBox.Left >= leftPane.Right + PanelResizeGrip.Gutter - 0.5,
                            $"width={width} edge={edge}: splitter {splitBox} too close to left pane {leftPane}");
                        Assert.True(rightPane.Left >= splitBox.Right + PanelResizeGrip.Gutter - 0.5,
                            $"width={width} edge={edge}: splitter {splitBox} too close to right pane {rightPane}");
                    }
                }
            }
            finally
            {
                if (largeReader)
                {
                    window.Content = null;
                    page.AttachReader(content);
                }
                window.Close();
                page.EndLifetime();
            }
        });

    private static void Settle(Window window, int width, int height)
    {
        if (window.ClientSize != new Size(width, height))
            window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        ContextGestures.Settle(window);
        ContextGestures.Settle(window);
    }

    private sealed class RecordingVideoPlayer : IReaderInlineVideoPlayer
    {
        private bool _playing = true;
        internal int PauseCalls { get; private set; }
        internal int DisposeCalls { get; private set; }
        public bool IsPlaying => _playing;
        public Task StartAsync() { _playing = true; return Task.CompletedTask; }
        public Task PlayAsync() { _playing = true; return Task.CompletedTask; }
        public Task PauseAsync() { _playing = false; PauseCalls++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { _playing = false; DisposeCalls++; return ValueTask.CompletedTask; }
    }
}
