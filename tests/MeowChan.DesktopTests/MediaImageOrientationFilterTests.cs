using MeowChan.Archive;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class MediaImageOrientationFilterTests
{
    [Theory]
    [InlineData(1, "landscape")]
    [InlineData(2, "landscape")]
    [InlineData(3, "landscape")]
    [InlineData(4, "landscape")]
    [InlineData(5, "portrait")]
    [InlineData(6, "portrait")]
    [InlineData(7, "portrait")]
    [InlineData(8, "portrait")]
    public void OrientationUsesTheDisplayedExifAxes(int exif, string expected)
    {
        using MemoryStream stream = new(ExifOrientationTests.Jpeg(exif));
        Assert.Equal(expected, MediaPage.ReadImageOrientation(stream, CancellationToken.None));
    }

    [Fact]
    public void OrientationPreservesAnExplicitUnknownAndRoundTripsCollections()
    {
        using MemoryStream unreadable = new([0, 1, 2]);
        Assert.Equal("unknown", MediaPage.ReadImageOrientation(unreadable, CancellationToken.None));
        MediaFilterTerm orientation = MediaFilterTerm.Orientation("unknown");
        string query = MediaFilterQuery.Serialize([orientation]);
        Assert.Equal("orientation:unknown", query);
        Assert.Equal(orientation, Assert.Single(MediaFilterQuery.Parse(query).Tokens).Term);
        Assert.Equal(orientation, Assert.Single(MediaCollectionDefinition.Capture([orientation], ArchiveTagMatch.All).FilterTerms()));
    }
}
