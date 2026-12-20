using MeowChan.Desktop;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

public sealed class WideSidebarRuleTests
{
    [Theory]
    [InlineData(1599, false, false)]
    [InlineData(1600, false, true)]
    [InlineData(1568, true, true)]
    [InlineData(1567, true, false)]
    public void ThePageWidthHasSeparateEntryAndExitEdges(int width, bool previous, bool expected)
    {
        Config config = new();
        Assert.True(config.WideSidebarAutoOpen);
        Assert.Equal(1600, config.WideSidebarThreshold);
        Assert.Equal(expected, WideSidebarRule.IsWide(width, previous, config.WideSidebarAutoOpen, config.WideSidebarThreshold));
        Assert.False(WideSidebarRule.IsWide(width, previous, false, config.WideSidebarThreshold));
    }

    [Theory]
    [InlineData(MediaSidebarPlacement.Auto, true)]
    [InlineData(MediaSidebarPlacement.Left, true)]
    [InlineData(MediaSidebarPlacement.Right, true)]
    [InlineData(MediaSidebarPlacement.FixedRight, true)]
    [InlineData(MediaSidebarPlacement.Top, false)]
    [InlineData(MediaSidebarPlacement.Bottom, false)]
    public void OnlyFittingSideDocksUseTheWideChoice(MediaSidebarPlacement placement, bool expected)
    {
        Assert.Equal(expected, WideSidebarRule.UseWideChoice(true, placement, true));
        Assert.False(WideSidebarRule.UseWideChoice(true, placement, false));
        Assert.False(WideSidebarRule.UseWideChoice(false, placement, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReopeningAtEitherWidthClearsOnlyTheWideVeto(bool wide)
    {
        Assert.True(WideSidebarRule.ClosedAfterToggle(true, false, opening: false));
        Assert.False(WideSidebarRule.ClosedAfterToggle(false, false, opening: false));
        Assert.True(WideSidebarRule.ClosedAfterToggle(false, true, opening: false));
        Assert.False(WideSidebarRule.ClosedAfterToggle(wide, true, opening: true));
        Assert.Equal(!wide, WideSidebarRule.IsOpen(wide, closedWide: true, narrowOpen: true));
        Assert.Equal(wide, WideSidebarRule.IsOpen(wide, closedWide: false, narrowOpen: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EitherDownloadsOrBooruAloneEnablesTheSharedReset(bool downloads)
    {
        Config config = new() { DownloadsInspectorClosedWide = downloads, BooruMediaSidebarClosedWide = !downloads };
        Assert.True(config.HasWideSidebarChoices);
        config.ResetWideSidebarChoices();
        Assert.False(config.DownloadsInspectorClosedWide);
        Assert.False(config.BooruMediaSidebarClosedWide);
        Assert.False(config.HasWideSidebarChoices);
    }

    [Fact]
    public void DirectChoicesSurviveRestartImportAndAnOrdinaryDraftButNotReset()
    {
        using TempDirectory directory = new();
        Config config = Config.LoadConfig(directory.Path);
        Config draft = config.Clone();
        config.ReaderMediaSidebarClosedWide = config.TaggingPagePanelClosedWide = true;
        config.MediaLayout = (MediaPageLayout.Standard with
        {
            Panel = false,
            PanelClosedWide = new(true, false, true)
        }).Format();
        draft.WideSidebarAutoOpen = false;
        draft.WideSidebarThreshold = 2000;
        config.CopySettingsFieldsFrom(draft);
        config.SaveConfig();
        Config loaded = Config.LoadConfig(directory.Path);
        Check(loaded);
        Check(loaded.Clone());
        Config copy = new();
        copy.CopyFrom(loaded);
        Check(copy);
        var portable = SettingsTransfer.Export(loaded);
        Check(Assert.IsType<Config>(SettingsTransfer.TryImport(portable.ToJsonString()).Settings));
        foreach (int width in new[] { 1199, 3841 })
        {
            portable[nameof(Config.WideSidebarThreshold)] = width;
            Assert.Equal(SettingsImportError.OutOfRange, SettingsTransfer.TryImport(portable.ToJsonString()).Error);
            copy.WideSidebarThreshold = width;
            Assert.Equal(width == 1199 ? 1200 : 3840, copy.WideSidebarThreshold);
        }

        draft.WideSidebarResetRequested = true;
        loaded.CopySettingsFieldsFrom(draft);
        Assert.False(loaded.ReaderMediaSidebarClosedWide);
        Assert.False(loaded.TaggingPagePanelClosedWide);
        MediaPageLayout reset = MediaPageLayout.Parse(loaded.MediaLayout, false);
        Assert.False(reset.Panel);
        Assert.Equal(default(MediaPageLayout.WideChoices), reset.PanelClosedWide);

        static void Check(Config saved)
        {
            Assert.False(saved.WideSidebarAutoOpen);
            Assert.Equal(2000, saved.WideSidebarThreshold);
            Assert.True(saved.ReaderMediaSidebarClosedWide);
            Assert.True(saved.TaggingPagePanelClosedWide);
            var choices = MediaPageLayout.Parse(saved.MediaLayout, false).PanelClosedWide;
            Assert.True(choices.For(WorkView.Barebones));
            Assert.False(choices.For(WorkView.Simple));
            Assert.True(choices.For(WorkView.Advanced));
        }
    }
}
