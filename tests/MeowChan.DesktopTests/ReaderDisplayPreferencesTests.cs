using System;
using System.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderDisplayPreferencesTests
{
    [Fact]
    public void DefaultsUseCompactThumbnailsAndRetainTheDecoderBudgets()
    {
        ReaderDisplayPreferences preferences = new();

        Assert.Equal(96, preferences.ReaderThumbnailWidth);
        Assert.Equal(200, preferences.OpeningMediaWidth);
        Assert.Equal(ReaderDateStyle.System, preferences.ReaderDateStyle);
        Assert.Equal(124, ReaderDisplayPreferences.EffectiveThumbnailWidth(preferences.ReaderThumbnailWidth, false) + 28);
        Assert.Equal(new(240, 180), ReaderDisplayPreferences.DecodeBounds(preferences.ReaderThumbnailWidth, false));
        Assert.Equal(new(1040, 720), ReaderDisplayPreferences.DecodeBounds(preferences.ReaderThumbnailWidth, true));
    }

    [Theory]
    [InlineData(int.MinValue, 64)]
    [InlineData(120, 120)]
    [InlineData(300, 300)]
    [InlineData(480, 480)]
    [InlineData(int.MaxValue, 480)]
    public void ThumbnailWidthIsClampedAtItsPreferenceBoundary(int input, int expected)
    {
        ReaderDisplayPreferences preferences = new() { ReaderThumbnailWidth = input };

        Assert.Equal(expected, preferences.ReaderThumbnailWidth);
        Assert.Equal(expected, ReaderDisplayPreferences.EffectiveThumbnailWidth(preferences.ReaderThumbnailWidth, false));
        Assert.Equal(expected * 3 / 2, ReaderDisplayPreferences.EffectiveThumbnailWidth(preferences.ReaderThumbnailWidth, true));
    }

    [Fact]
    public void NormalDecodeBoundsGrowWithConfiguredWidthButKeepThreeQuarterHeight()
    {
        Assert.Equal(new(480, 360), ReaderDisplayPreferences.DecodeBounds(480, false));
        // A smaller preference does not undercut the existing decoder floor.
        Assert.Equal(new(240, 180), ReaderDisplayPreferences.DecodeBounds(120, false));
    }

    [Theory]
    [InlineData(96, false, false, 456)]
    [InlineData(96, false, true, 496)]
    [InlineData(200, true, false, 560)]
    [InlineData(200, true, true, 600)]
    [InlineData(640, true, false, 1000)]
    [InlineData(640, true, true, 1040)]
    [InlineData(480, false, true, 880)]
    public void PostLayoutReservesTextRoomBeforeUsingTheConfiguredImageEdge(int configured, bool opening, bool large, int threshold)
    {
        foreach (bool fullSize in new[] { false, true })
        {
            ReaderPostLayout layout = new() { IsOpeningPost = opening, MediaWidth = opening ? configured : 0 };
            layout.SetValue(ReaderPostLayout.ThumbnailWidthProperty, opening ? 96 : configured);
            layout.SetValue(ReaderPostLayout.LargeReaderProperty, large);
            Control media = new MeasuredControl(configured, 100);
            Control body = new MeasuredControl(150, 50);
            layout.Children.Add(media);
            layout.Children.Add(body);
            Size available = new(threshold - (fullSize ? 0 : 1), 1000);
            layout.Measure(available);
            layout.Arrange(new Rect(available));
            double image = fullSize ? configured : WorkspaceMetrics.PostThumbnailEdge + (large ? 16 : 28);
            Assert.Equal(Math.Min(configured, image), media.Bounds.Width);
            Assert.Equal(0d, body.Bounds.Y);
            Assert.Equal(media.Bounds.Width + 12d, body.Bounds.X);
        }
    }

    [Theory]
    [InlineData(330, 64, 64)]
    [InlineData(410, 96, 64)]
    [InlineData(720, 96, 200)]
    public void DownloadsPostListKeepsItsTextRoom(double width, int reply, int opening)
    {
        Assert.Equal(reply, ReaderDisplayPreferences.PostPreviewEdge(Config.ReaderThumbnailWidthDefault, width, 220));
        Assert.Equal(opening, ReaderDisplayPreferences.PostPreviewEdge(Config.ReaderOpeningMediaWidthDefault, width, 220));
    }

    // No fonts, native host or fixed Width/Height alignment: only the real panel's measure/arrange math.
    private sealed class MeasuredControl(double width, double height) : Control
    {
        protected override Size MeasureOverride(Size availableSize) =>
            new(Math.Min(width, availableSize.Width), Math.Min(height, availableSize.Height));
    }

    [Fact]
    public void LoadedPortraitGeometryIsNotReducedToThePlaceholderRatio()
    {
        Assert.Equal(135, ArchiveAttachmentView.PreviewHeight(240, 180, null));
        Assert.Equal(180, ArchiveAttachmentView.PreviewHeight(240, 180, new PixelSize(2, 3)));
        Assert.Equal(135, ArchiveAttachmentView.PreviewHeight(240, 180, new PixelSize(16, 9)));
        Assert.Equal(280, ArchiveAttachmentView.PreviewHeight(360, 280, new PixelSize(2, 3)));
    }

    [Fact]
    public void DateCatalogKeepsEveryRequiredPlaceholder()
    {
        Assert.Equal(new[]
        {
            "reader.date.justNow", "reader.date.ago", "reader.date.sinceOp", "reader.date.unit.d",
            "reader.date.unit.h", "reader.date.unit.min", "reader.date.unit.s"
        }, ReaderDateCatalog.Entries.Select(entry => entry.Key));
        Assert.All(ReaderDateCatalog.Entries.Where(entry => entry.Key != "reader.date.justNow"), entry =>
            Assert.Contains("{0}", entry.English, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 0, "reader.date.unit.s")]
    [InlineData(59, 59, "reader.date.unit.s")]
    [InlineData(60, 1, "reader.date.unit.min")]
    [InlineData(3600, 1, "reader.date.unit.h")]
    [InlineData(86400, 1, "reader.date.unit.d")]
    public void RelativeDateUsesTheLargestWholeUnit(int seconds, long value, string unit)
    {
        Assert.Equal((value, unit), ReaderDateText.DurationParts(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void MissingDatesStayEmptyAndSystemStyleRemainsTheOldFormat()
    {
        Assert.Equal(string.Empty, ReaderDateText.Posted(null, ReaderDateStyle.RelativeToNow));
        DateTimeOffset posted = new(2026, 11, 13, 12, 34, 56, TimeSpan.Zero);
        Assert.Equal(posted.ToLocalTime().ToString("g", Texts.Culture), ReaderDateText.Posted(posted, ReaderDateStyle.System));
        Assert.Equal(posted.ToLocalTime().ToString("F", Texts.Culture), ReaderDateText.PostedFull(posted));
    }
}
