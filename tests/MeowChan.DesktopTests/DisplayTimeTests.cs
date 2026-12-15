using System.Globalization;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

// Rule 2.8 (polish plan 04.12.2026, B6): one formatting of a point in time: local time, app language, month as a word (never
// "11/12/2026", which reads both ways), relative under 24 hours in lists, the exact point with the year for tooltips.
[Collection("Localization")]
public sealed class DisplayTimeTests : IDisposable
{
    private static readonly DateTimeOffset Now = Local(2026, 12, 4, 15, 55);

    public DisplayTimeTests() => Texts.Initialize();
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Fact]
    public void EnglishAndGermanReadTheWayThePlanShowsThem()
    {
        Texts.SetLanguage("de");
        Assert.Equal("15:55", DisplayTime.Compact(Now, Now));
        Assert.Equal("12. Nov. 11:30", DisplayTime.Compact(Local(2026, 11, 12, 11, 30), Now));
        Assert.Equal("12. Nov. 2025 11:30", DisplayTime.Compact(Local(2025, 11, 12, 11, 30), Now));
        Assert.Equal("4. Dez. 2026 15:55", DisplayTime.Exact(Now));
        Assert.Equal("vor 2 Std.", DisplayTime.List(Now.AddHours(-2), Now));
        Assert.Equal("gerade eben", DisplayTime.List(Now, Now));
        Assert.Equal("3. Dez. 15:55", DisplayTime.List(Now.AddHours(-24), Now));

        Texts.SetLanguage("en");
        Assert.Equal(Now.ToString("t", Texts.Culture), DisplayTime.Compact(Now, Now));
        Assert.StartsWith("Nov 12 ", DisplayTime.Compact(Local(2026, 11, 12, 11, 30), Now));
        Assert.StartsWith("Dec 4, 2026 ", DisplayTime.Exact(Now));
        Assert.Equal("2 h ago", DisplayTime.List(Now.AddHours(-2), Now));
    }

    [Fact]
    public void AFutureTimeIsNeverRelativeAndAnInstantInAnotherOffsetIsShownInLocalTime()
    {
        Texts.SetLanguage("de");
        // "in 55 min" needs a sentence of its own; a future point stays an absolute time, so "Retry at {0}" still reads.
        Assert.Equal(Now.AddMinutes(55).ToString("HH:mm", Texts.Culture), DisplayTime.List(Now.AddMinutes(55), Now));
        DateTimeOffset elsewhere = Now.ToOffset(Now.Offset + TimeSpan.FromHours(5));
        Assert.Equal(DisplayTime.Exact(Now), DisplayTime.Exact(elsewhere));
        Assert.Equal("15:55", DisplayTime.Compact(elsewhere, Now));
    }

    [Fact]
    public void EveryBundledLanguageNamesTheMonthAndTheYearAndDropsTheWeekday()
    {
        foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(language);
            CultureInfo culture = Texts.Culture;
            DateTimeFormatInfo format = culture.DateTimeFormat;
            string exact = DisplayTime.Exact(Now);
            Assert.Contains("2026", exact);
            Assert.DoesNotContain(format.GetDayName(Now.DayOfWeek), exact, StringComparison.OrdinalIgnoreCase);
            // A culture writes either an abbreviated month name or its own month marker (ja/zh 月, ko 월), never only numbers with slashes.
            string month = format.AbbreviatedMonthGenitiveNames[11], plain = format.AbbreviatedMonthNames[11];
            Assert.True(exact.Contains(month, StringComparison.OrdinalIgnoreCase) || exact.Contains(plain, StringComparison.OrdinalIgnoreCase),
                language + ": " + exact);
            Assert.DoesNotContain("/", exact);
            string thisYear = DisplayTime.Compact(Local(2026, 11, 12, 11, 30), Now);
            Assert.DoesNotContain("2026", thisYear);
            Assert.DoesNotContain("/", thisYear);
            Assert.DoesNotContain("{", DisplayTime.List(Now.AddMinutes(-5), Now));
        }
    }

    [Fact]
    public void BooruTimesUseTheSharedCompactForm()
    {
        Texts.SetLanguage("en");
        DateTimeOffset today = DateTimeOffset.Now;
        Assert.Equal(DisplayTime.Compact(today), BooruText.Time(today));
        Assert.Equal(Texts.T("booru.ui.watcher.never"), BooruText.Time(null, "booru.ui.watcher.never"));

        CultureInfo system = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Texts.SetLanguage("de");
            Assert.Equal("15:55", BooruText.ShortFindingTime(Now, Now));
            Assert.Equal(Now.AddDays(-1).ToLocalTime().ToString("M", Texts.Culture),
                BooruText.ShortFindingTime(Now.AddDays(-1), Now));
        }
        finally { CultureInfo.CurrentCulture = system; }
    }

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute)
    {
        DateTime wall = new(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(wall, TimeZoneInfo.Local.GetUtcOffset(wall));
    }
}
