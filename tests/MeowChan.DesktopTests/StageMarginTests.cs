using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class StageMarginTests
{
    [Fact]
    public void FittedVideoUsesTheBottomMarginOnlyWhenTransportAndFooterFit() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            ReaderMediaSidebar stage = new(fitVideoFrame: true);
            stage.AttachStageBar("Transport");
            stage.SetVideoFrameAspect(2);
            Border transport = new() { Height = 32 };
            stage.VideoRow.Children.Add(transport);
            foreach (int height in new[] { 720, 300, 720 })
            {
                ReaderMediaSidebarLayoutTests.Layout(stage, new Size(360, height));
                Control frame = stage.Frame;
                Control field = Assert.IsType<ReaderMediaSidebar.VideoFrame>(frame.Parent);
                Rect row = new(transport.TranslatePoint(default, field)!.Value, transport.Bounds.Size);
                Assert.Equal(frame.Bounds.Left + 8, row.Left, 0);
                Assert.Equal(frame.Bounds.Right - 8, row.Right, 0);
                Assert.Equal(32, row.Height);
                if (height == 720)
                {
                    Assert.Equal(frame.Bounds.Bottom + 8, row.Top, 0);
                    Assert.True(row.Bottom <= field.Bounds.Height);
                }
                else Assert.Equal(frame.Bounds.Bottom - 8, row.Bottom, 0);
            }
        });

    [Theory]
    [InlineData(39, -40)]
    [InlineData(40, 0)]
    [InlineData(48, 8)]
    public void VideoUsesTheMarginAsSoonAsButtonsAndBottomInsetFit(int margin, int offset) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            Border transport = new() { Height = 32, Margin = new Thickness(8) };
            DockPictureChrome chrome = new(() => 2, bottomBand: true) { Child = transport };
            Size field = new(360, 180 + 2 * margin);
            chrome.Measure(field);
            chrome.Arrange(new Rect(field));
            Assert.Equal(180 + margin + offset, transport.Bounds.Top);
            Assert.Equal(32, transport.Bounds.Height);
            Assert.True(transport.Bounds.Bottom <= field.Height - 8);
        });

    [Fact]
    public void PictureInfoUsesUpperMarginAndFallsBackInsideThePicture() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            Button info = new() { Width = 28, Height = 28 };
            DockPictureChrome chrome = new(() => 2) { Child = info };
            foreach (int height in new[] { 260, 200, 260 })
            {
                Size field = new(360, height);
                chrome.Measure(field);
                chrome.Arrange(new Rect(field));
                Rect picture = DockStageMetrics.Fit(field, 2);
                Assert.Equal(picture.Right - 8, info.Bounds.Right);
                if (height == 260) Assert.Equal(picture.Top - 8, info.Bounds.Bottom);
                else Assert.Equal(picture.Top + 8, info.Bounds.Top);
            }
        });
}
