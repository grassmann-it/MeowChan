using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaTagDockTests
{
    [Theory]
    [InlineData(279, 89, false)]
    [InlineData(280, 87, false)]
    [InlineData(280, 88, true)]
    [InlineData(281, 89, true)]
    public void AutomaticDockFitsAtTheConfiguredInnerWidthAndFreeHeight(int width, int freeHeight, bool expected) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Border picture = new();
            MediaStageBar bar = new("TagDockTest");
            MediaInfoSections sections = new();
            sections.Restore(true, MediaInfoSectionKind.None, automatic: true);
            MediaTagDock dock = new();
            MediaStageLayout stage = new(picture, bar, sections) { PictureAspect = () => 2, Obscured = false };
            bool? choice = null;
            stage.AttachTagDock(dock, () => new() { InlineHeight = 88 }, () => choice, () => true, _ => { });
            double outerWidth = width + 2 * Desktop.WorkspaceMetrics.SectionInset;
            double imageHeight = Math.Max(MediaTagDockPreferences.MinimumStageDefault, Math.Ceiling(outerWidth / 2));
            double header = dock.MeasureHeader(outerWidth);
            Size bounds = new(outerWidth, imageHeight + DockStageMetrics.BandHeight + header + freeHeight);
            stage.Measure(bounds);
            stage.Arrange(new Rect(bounds));
            Assert.Equal(expected, dock.Expanded);
            Assert.True(picture.Bounds.Height >= MediaTagDockPreferences.MinimumStageDefault);
            Assert.Equal(bounds.Height, dock.Bounds.Bottom);
            Assert.True(bar.Bounds.Bottom <= dock.Bounds.Top);
            choice = false;
            stage.InvalidateMeasure();
            stage.Measure(bounds);
            Assert.False(dock.Expanded);
            stage.Protected = true;
            stage.Measure(bounds);
            Assert.False(dock.IsVisible);
            Assert.False(stage.CanOpenTagDock);
        });

    [Fact]
    public void DisclosureTogglesTwiceAndTheHeaderStaysBelowTheEditor() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaTagDock dock = new() { IsVisible = true };
            dock.EditorHost.Children.Add(new Border { Height = 90 });
            dock.Requested = dock.SetExpanded;
            dock.Header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dock.Expanded);
            dock.Measure(new Size(330, 200));
            dock.Arrange(new Rect(dock.DesiredSize));
            Control head = (Control)dock.Header.Parent!.Parent!;
            Assert.Equal(dock.Bounds.Height, head.Bounds.Bottom + head.Margin.Bottom);
            Assert.True(dock.Children[0].Bounds.Bottom <= head.Bounds.Top);
            dock.Header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(dock.Expanded);

            IExpandCollapseProvider peer = Assert.IsAssignableFrom<IExpandCollapseProvider>(
                ControlAutomationPeer.CreatePeerForElement(dock.Header));
            peer.Expand();
            Assert.True(dock.Expanded);
            dock.Header.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            Assert.False(dock.Expanded);
            dock.Header.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            Assert.True(dock.Expanded);
            dock.Header.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(dock.Expanded);
        });

    [Fact]
    public void ManualTagDockChoiceRoundTripsPerSurfaceAndResetsToAutomatic()
    {
        Config original = new()
        {
            MediaSections = new() { TagDockExpanded = false },
            TaggingSections = new() { TagDockExpanded = true }
        };
        Config read = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(original))!;
        Assert.False(read.MediaSections.TagDockExpanded);
        Assert.True(read.TaggingSections.TagDockExpanded);
        Assert.Null(read.MediaSections.RestoreAutomatic().TagDockExpanded);
    }

    [Fact]
    public void ProfileAppliesDefaultsAndClampsTagDockLimits()
    {
        Config defaults = new();
        Assert.True(defaults.TagDock.FillFreeSpace);
        Assert.Equal(MediaTagDockPreferences.MaximumStageDefault, defaults.TagDock.MaximumStage);
        Config config = JsonSerializer.Deserialize<Config>("""{"TagDock":{"FillFreeSpace":false,"InlineWidth":180,"InlineHeight":999,"MaximumStage":9999,"SuggestionRows":0,"ReplyLimit":80}}""")!;
        Assert.False(config.TagDock.FillFreeSpace);
        Assert.Equal(200, config.TagDock.InlineWidth);
        Assert.Equal(240, config.TagDock.InlineHeight);
        Assert.Equal(MediaTagDockPreferences.MaximumStageMaximum, config.TagDock.MaximumStage);
        Assert.Equal(MediaTagDockPreferences.MaximumStageMinimum, (config.TagDock with { MaximumStage = 10 }).MaximumStage);
        Assert.Equal(1, config.TagDock.SuggestionRows);
        Assert.Equal(40, config.TagDock.ReplyLimit);
    }
}
