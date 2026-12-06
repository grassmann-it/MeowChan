using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaComparisonViewTests
{
    private static readonly MediaComparisonPane Landscape = new(new Size(400, 300), new Size(1600, 900));
    private static readonly MediaComparisonPane Portrait = new(new Size(400, 300), new Size(1200, 1600));

    [Fact]
    public void SharedImagePointSurvivesPanningFromEitherPaneAndResize()
    {
        MediaComparisonView view = MediaComparisonView.Fit.ZoomBy(4, Landscape, default).Clamp(Landscape, Portrait);
        view = view.Pan(Landscape, new Vector(-160, 90)).Clamp(Landscape, Portrait);
        Assert.Equal(new Point(.6, .4), view.Center);
        view = view.Pan(Portrait, new Vector(90, -120)).Clamp(Landscape, Portrait);
        Assert.Equal(.5, view.Center.X, 10);
        Assert.Equal(.5, view.Center.Y, 10);
        view = view.Pan(Portrait, new Vector(-90, -120)).Clamp(Landscape, Portrait);

        MediaComparisonPane narrow = Portrait with { Viewport = new Size(220, 280) };
        view = view.Clamp(Landscape, narrow);
        foreach (MediaComparisonPane pane in new[] { Landscape, narrow })
        {
            Rect image = view.Place(pane);
            Assert.Equal(.6, (pane.Viewport.Width / 2 - image.X) / image.Width, 10);
            Assert.Equal(.6, (pane.Viewport.Height / 2 - image.Y) / image.Height, 10);
        }
    }

    [Fact]
    public void WheelKeepsThePointerOnTheSameImagePointWhenInsideSharedLimits()
    {
        Point anchor = new(60, -120);
        MediaComparisonView before = MediaComparisonView.Fit.ZoomBy(2, Landscape, default);
        MediaComparisonView after = before.ZoomBy(2, Landscape, anchor).Clamp(Landscape, Portrait);
        Size previous = Landscape.AtZoom(before.Zoom), next = Landscape.AtZoom(after.Zoom);
        Assert.Equal(before.Center.X + anchor.X / previous.Width, after.Center.X + anchor.X / next.Width, 10);
        Assert.Equal(before.Center.Y + anchor.Y / previous.Height, after.Center.Y + anchor.Y / next.Height, 10);
    }

    [Fact]
    public void ThePaneWithLessRoomToPanLimitsBothPanes()
    {
        MediaComparisonView view = new MediaComparisonView(2, new Point(1, 0)).Clamp(Landscape, Portrait);
        Assert.Equal(1 - 400.0 / 900, view.Center.X, 10);
        Assert.Equal(300.0 / 900, view.Center.Y, 10);
        Assert.Equal(MediaComparisonView.Fit, view.ZoomBy(.01, Landscape, default).Clamp(Landscape, Portrait));
    }

    [Fact]
    public void ZoomStatusIsRelativeToFitInEnglishAndGerman()
    {
        string language = Texts.Language;
        try
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            Assert.Equal("Fit", MediaComparisonView.FormatZoomStatus(1.0));
            Assert.Equal("1.25× of fit", MediaComparisonView.FormatZoomStatus(1.25, CultureInfo.GetCultureInfo("en")));
            Assert.Equal("2× of fit", MediaComparisonView.FormatZoomStatus(2.0, CultureInfo.GetCultureInfo("en")));
            Texts.SetLanguage("de");
            Assert.Equal("Eingepasst", MediaComparisonView.FormatZoomStatus(1.0));
            Assert.Equal("1,25× gegenüber eingepasst", MediaComparisonView.FormatZoomStatus(1.25, CultureInfo.GetCultureInfo("de")));
            Assert.Equal("2× gegenüber eingepasst", MediaComparisonView.FormatZoomStatus(2.0, CultureInfo.GetCultureInfo("de")));
        }
        finally { Texts.Initialize(); Texts.SetLanguage(language); }
    }

    [Theory]
    [InlineData(double.NaN, true)]
    [InlineData(1, true)]
    [InlineData(1.25, false)]
    public void FitZoomIsRecognised(double zoom, bool fit) => Assert.Equal(fit, MediaComparisonView.IsFitZoom(zoom));

    [Theory]
    [InlineData("cs")] [InlineData("es")] [InlineData("fr")] [InlineData("it")] [InlineData("ja")]
    [InlineData("ko")] [InlineData("pl")] [InlineData("pt-BR")] [InlineData("ru")] [InlineData("zh-Hans")]
    public void ZoomStatusIsTranslatedInEveryLanguagePack(string code)
    {
        string path = Source("Desktop/Localization/Packs/" + code + ".json");
        using JsonDocument pack = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement strings = pack.RootElement.GetProperty("strings");
        string fit = strings.GetProperty("media.compare.zoomFit").GetString()!;
        string relative = strings.GetProperty("media.compare.zoomRelative").GetString()!;
        Assert.NotEqual("Fit", fit);
        Assert.NotEqual("{0}× of fit", relative);
        Assert.Contains("{0}", relative);
        Assert.DoesNotContain("{0}", fit);
        Assert.DoesNotContain("%", fit + relative);
    }

    private static string Source(string relative, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", relative));
}
