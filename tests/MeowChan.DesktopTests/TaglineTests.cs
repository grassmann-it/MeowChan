using System.Text.Json;
using System.Text.RegularExpressions;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>The header tagline: which form fits, how the quip is picked (deterministically), the pool per language, providers and the settings.</summary>
[Collection("Localization")]
public sealed class TaglineTests : IDisposable
{
    private static readonly string[] AllLanguages = { "en", "de", "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" };
    private static readonly DateOnly Day = new(2026, 11, 14);

    public TaglineTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static TaglineEntry Quip(string id, string since = "1.0.0", string? text = null, TaglineTone tone = TaglineTone.Playful,
        TaglineCategory category = TaglineCategory.General, TaglineSeason? season = null) =>
        new(id, Version.Parse(since), tone, text ?? "text " + id, category, season);

    private static TaglineEntry[] Pool(params (string Id, string Since)[] entries) =>
        entries.Select(e => Quip(e.Id, e.Since, category: TaglineCategory.Release)).ToArray();

    // ---- fit -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheWholeSentenceIsShownOnlyWhenItFitsWithTheTolerance()
    {
        Assert.Equal(HeaderTaglineStage.Full, HeaderTaglineFit.Choose(400, 330, 160));
        Assert.Equal(HeaderTaglineStage.Full, HeaderTaglineFit.Choose(331, 330, 160));
        Assert.Equal(HeaderTaglineStage.Quip, HeaderTaglineFit.Choose(330.5, 330, 160));
        Assert.Equal(HeaderTaglineStage.Quip, HeaderTaglineFit.Choose(330, 330, 160));
        Assert.Equal(HeaderTaglineStage.Quip, HeaderTaglineFit.Choose(161, 330, 160));
        Assert.Equal(HeaderTaglineStage.None, HeaderTaglineFit.Choose(160.5, 330, 160));
        Assert.Equal(HeaderTaglineStage.None, HeaderTaglineFit.Choose(160, 330, 160));
        Assert.Equal(HeaderTaglineStage.None, HeaderTaglineFit.Choose(40, 330, 160));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnUnusableColumnShowsNothing(double available) =>
        Assert.Equal(HeaderTaglineStage.None, HeaderTaglineFit.Choose(available, 10, 5));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(double.NaN, double.NaN)]
    [InlineData(double.PositiveInfinity, double.PositiveInfinity)]
    public void AnUnmeasuredFormNeverCountsAsFitting(double full, double quip) =>
        Assert.Equal(HeaderTaglineStage.None, HeaderTaglineFit.Choose(500, full, quip));

    [Fact]
    public void AnUnmeasuredWholeSentenceStillAllowsTheShortForm() =>
        Assert.Equal(HeaderTaglineStage.Quip, HeaderTaglineFit.Choose(500, double.NaN, 100));

    // ---- picker ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheDayHashIsAStableFnv1aOfTheDate()
    {
        // Independent FNV-1a 32 values (not string.GetHashCode, which differs per process).
        Assert.Equal(1880875346u, TaglinePicker.DayHash(new DateOnly(2026, 11, 14)));
        Assert.Equal(1897652965u, TaglinePicker.DayHash(new DateOnly(2026, 11, 15)));
        Assert.Equal(2629323111u, TaglinePicker.DayHash(new DateOnly(2000, 1, 1)));
    }

    [Fact]
    public void TheDailyRuleIsTheSameAllDayAndIgnoresTheOrderOfThePool()
    {
        TaglineEntry[] pool = Pool(("a", "1.0.0"), ("b", "1.0.0"), ("c", "1.0.0"), ("d", "1.0.0"), ("e", "1.0.0"), ("f", "1.0.0"),
            ("g", "1.0.0"), ("h", "1.0.0"), ("i", "1.0.0"), ("j", "1.0.0"), ("k", "1.0.0"), ("l", "1.0.0"));
        TaglinePick first = TaglinePicker.Pick("Daily", "a", pool, Day, null, null, false, new Random(1));
        TaglinePick again = TaglinePicker.Pick("Daily", "a", pool.AsEnumerable().Reverse().ToArray(), Day, null, null, false, new Random(99));
        Assert.Equal("c", first.Entry!.Id); // 1880875346 % 12 == 2 over the id-sorted pool
        Assert.Equal(first.Entry.Id, again.Entry!.Id);
        Assert.False(first.ReleaseHighlight);
        Assert.Equal("b", TaglinePicker.Pick("Daily", "a", pool, new DateOnly(2026, 11, 15), null, null, false, new Random(1)).Entry!.Id);
    }

    [Fact]
    public void ThePerStartRuleUsesTheInjectedRandomAndOnlyThePool()
    {
        TaglineEntry[] pool = Pool(("a", "1.0.0"), ("b", "1.0.0"), ("c", "1.0.0"));
        Random seeded = new(7);
        Random same = new(7);
        for (int i = 0; i < 20; i++)
            Assert.Equal(TaglinePicker.Pick("PerStart", "a", pool, Day, null, null, false, seeded).Entry!.Id,
                TaglinePicker.Pick("PerStart", "a", pool, Day, null, null, false, same).Entry!.Id);
        Assert.Equal(3, Enumerable.Range(0, 200).Select(n => TaglinePicker.Pick("PerStart", "a", pool, Day, null, null, false, new Random(n)).Entry!.Id).Distinct().Count());
    }

    [Fact]
    public void TheVisibleReleaseBecomesTheDailyChoiceAndTheNextDayUsesNormalRotation()
    {
        TaglineEntry[] pool = [Quip("a"), Quip("b"), Quip("updated", "1.1.0", category: TaglineCategory.Release)];
        var older = new Version(1, 0, 0);
        var current = new Version(1, 1, 0);
        TaglineHistory history = new();
        history.RecordVisible("a", Day);
        TaglinePick release = TaglinePicker.Pick("Daily", "", pool, Day, current, older, true, new Random(1), history);
        Assert.True(release.ReleaseHighlight);
        Assert.Equal("updated", release.Entry!.Id);
        history.RecordVisible(release.Entry.Id, Day);
        history.RecordVisible("b"); // A manual selection updates recency without replacing the daily choice.

        TaglineHistory restarted = TaglineHistory.Decode(history.Encode());
        TaglinePick sameDay = TaglinePicker.Pick("Daily", "", pool, Day, current, current, true, new Random(2), restarted);
        Assert.Equal("updated", sameDay.Entry!.Id);
        Assert.False(sameDay.ReleaseHighlight);
        TaglinePick tomorrow = TaglinePicker.Pick("Daily", "", pool, Day.AddDays(1), current, current, true, new Random(3), restarted);
        Assert.Equal("a", tomorrow.Entry!.Id);
        Assert.False(tomorrow.ReleaseHighlight);
    }

    [Theory]
    [InlineData("PerStart")]
    [InlineData("Interval")]
    [InlineData("Daily")]
    public void ADecemberSingletonReturnsWithoutDominatingThirtyVisibleChoices(string mode)
    {
        TaglineEntry snow = TaglineCatalog.Available().Single(entry => entry.Id == "snowed");
        TaglineEntry[] pool = [snow, .. Enumerable.Range(0, 10).Select(index => Quip("regular" + index))];
        TaglineHistory history = new();
        Random random = new(7);
        List<string> shown = [];
        for (int index = 0; index < 30; index++)
        {
            DateOnly date = new DateOnly(2026, 12, 1).AddDays(mode == "Daily" ? index : 0);
            TaglineEntry entry = TaglinePicker.Pick(mode, "", pool, date, null, null, true, random, history).Entry!;
            shown.Add(entry.Id);
            history.RecordVisible(entry.Id, mode == "Daily" ? date : null);
            // Each draw can be in a fresh process with only the profile value available.
            history = TaglineHistory.Decode(history.Encode());
        }

        Assert.Equal("snowed", shown[0]);
        Assert.Equal(8, shown.Count(id => id == "snowed"));
        string[] regular = shown.Where(id => id != "snowed").ToArray();
        Assert.Equal(10, regular.Take(10).Distinct().Count());
        Assert.Equal(regular.Take(10), regular.Skip(10).Take(10));
    }

    [Fact]
    public void AVisibleButLongAbsentChoiceComesBeforeMoreRecentChoices()
    {
        TaglineEntry[] pool = [Quip("a"), Quip("b"), Quip("c")];
        TaglineHistory history = new();
        foreach (string id in new[] { "b", "c", "a" }) history.RecordVisible(id);
        TaglineHistory restarted = TaglineHistory.Decode(history.Encode());
        Assert.Equal("b", TaglinePicker.Pick("PerStart", "", pool, Day, null, null, true, new Random(2), restarted).Entry!.Id);
        Assert.Equal("b", TaglinePicker.Rotate(pool, "a", Day, new Random(3), restarted)!.Id);
    }

    [Theory]
    [InlineData("snowed", 11, 30, false)]
    [InlineData("snowed", 12, 1, true)]
    [InlineData("snowed", 12, 31, true)]
    [InlineData("snowed", 1, 1, true)]
    [InlineData("snowed", 1, 6, true)]
    [InlineData("snowed", 1, 7, false)]
    [InlineData("trickorthread", 10, 23, false)]
    [InlineData("trickorthread", 10, 24, true)]
    [InlineData("trickorthread", 11, 1, true)]
    [InlineData("trickorthread", 11, 2, false)]
    public void BuiltInSeasonsIncludeBothEndsAndExcludeTheOtherDays(string id, int month, int day, bool inSeason)
    {
        TaglineEntry season = TaglineCatalog.Available().Single(entry => entry.Id == id);
        DateOnly date = new(2026, month, day);
        TaglineEntry? expected = inSeason ? season : null;
        foreach (string mode in new[] { "Daily", "PerStart", "Interval" })
            Assert.Equal(expected, TaglinePicker.Pick(mode, "", [season], date, null, null, true, new Random(1)).Entry);
        Assert.Equal(expected, TaglinePicker.Rotate([season], season.Id, date, new Random(1)));
        Assert.False(TaglinePicker.CanRotate([season], season.Id, date));
    }

    [Theory]
    [InlineData("adventthreads", 12, 1, 12, 24)]
    [InlineData("fairylightfolders", 12, 1, 12, 31)]
    [InlineData("shortdays", 12, 1, 2, 29)]
    [InlineData("localsnow", 12, 1, 2, 29)]
    [InlineData("springcleaning", 3, 1, 5, 31)]
    [InlineData("opentabhorror", 10, 24, 11, 1)]
    [InlineData("thumbnailcostume", 10, 24, 11, 1)]
    [InlineData("yearinreview", 12, 30, 1, 2)]
    public void VoteSeasonQuipsRespectTheirWindowsExceptInFixedMode(string id, int startMonth, int startDay, int endMonth, int endDay)
    {
        TaglineEntry entry = TaglineCatalog.Available().Single(quip => quip.Id == id);
        Assert.Equal(TaglineCategory.Seasonal, entry.Category);
        Assert.Equal(new Version(1, 2, 0), entry.Since);
        DateOnly start = new(2027, startMonth, startDay);
        DateOnly end = new(endMonth < startMonth ? 2028 : 2027, endMonth, endDay);
        Random random = new(1);

        Assert.Equal(entry, TaglinePicker.Rotate([entry], "", start, random));
        Assert.Equal(entry, TaglinePicker.Rotate([entry], "", end, random));
        Assert.Null(TaglinePicker.Rotate([entry], "", start.AddDays(-1), random));
        Assert.Null(TaglinePicker.Rotate([entry], "", end.AddDays(1), random));
        Assert.Equal(entry, TaglinePicker.Pick("Fixed", id, [entry], start.AddDays(-1), null, null, true, random).Entry);
    }

    [Fact]
    public void SmallPoolsCanAlternateAndSingleChoicesStayAvailable()
    {
        TaglineEntry snow = TaglineCatalog.Available().Single(entry => entry.Id == "snowed");
        TaglineEntry regular = Quip("cats");
        TaglineEntry[] pool = [regular, snow];
        DateOnly lastDay = new(2027, 1, 6);
        TaglineHistory history = new();
        Assert.True(history.RecordVisible(snow.Id));
        Assert.False(history.RecordVisible(snow.Id));
        Assert.Equal(regular, TaglinePicker.Rotate(pool, snow.Id, lastDay, new Random(1), history));
        history.RecordVisible(regular.Id);
        Assert.Equal(snow, TaglinePicker.Rotate(pool, regular.Id, lastDay, new Random(2), history));
        Assert.Equal(regular, TaglinePicker.Rotate(pool, regular.Id, lastDay.AddDays(1), new Random(2), history));
        Assert.False(TaglinePicker.CanRotate(pool, regular.Id, lastDay.AddDays(1)));
        Assert.True(TaglinePicker.CanRotate(pool, regular.Id, lastDay));
        Assert.Equal(snow, TaglinePicker.Pick("Fixed", snow.Id, pool, lastDay.AddDays(1), null, null, true, new Random(1), history).Entry);
    }

    [Theory]
    [InlineData("Daily")]
    [InlineData("PerStart")]
    [InlineData("Interval")]
    public void AnUpdateHighlightsTheReleaseBeforeAnActiveSeason(string mode)
    {
        TaglineEntry snow = TaglineCatalog.Available().Single(entry => entry.Id == "snowed");
        TaglineEntry release = Quip("release", "1.1.2", category: TaglineCategory.Release);
        TaglinePick pick = TaglinePicker.Pick(mode, "", [snow, release], new DateOnly(2026, 12, 1),
            release.Since, new Version(1, 1, 1), true, new Random(1));
        Assert.Equal(new TaglinePick(release, true), pick);
    }

    [Fact]
    public void OffShowsNothingAndFixedShowsTheStoredOneWithFallbacks()
    {
        TaglineEntry[] pool = Pool(("booru", "1.1.0"), ("cats", "1.0.0"), ("plain", "1.0.0"));
        Assert.Null(TaglinePicker.Pick("Off", "cats", pool, Day, new Version(1, 1, 0), null, true, new Random(1)).Entry);
        Assert.Null(TaglinePicker.Pick("PerStart", "cats", [], Day, null, null, true, new Random(1)).Entry);
        Assert.Equal("plain", TaglinePicker.Pick("Fixed", "plain", pool, Day, null, null, false, new Random(1)).Entry!.Id);
        Assert.Equal("cats", TaglinePicker.Pick("Fixed", "gone", pool, Day, null, null, false, new Random(1)).Entry!.Id);
        Assert.Equal("booru", TaglinePicker.Pick("Fixed", "gone", Pool(("booru", "1.1.0"), ("plain", "1.0.0")), Day, null, null, false, new Random(1)).Entry!.Id);
    }

    [Fact]
    public void FixedIsNeverOverriddenByTheReleaseHighlight()
    {
        TaglineEntry[] pool = Pool(("cats", "1.0.0"), ("booru", "1.1.0"));
        TaglinePick pick = TaglinePicker.Pick("Fixed", "cats", pool, Day, new Version(1, 1, 0), new Version(1, 0, 0), true, new Random(1));
        Assert.Equal("cats", pick.Entry!.Id);
        Assert.False(pick.ReleaseHighlight);
    }

    [Fact]
    public void TheFirstStartAfterAnUpdateShowsTheReleaseQuipOnce()
    {
        TaglineEntry[] pool = Pool(("cats", "1.0.0"), ("plain", "1.0.0"), ("booru", "1.1.0"), ("flashbang", "1.1.0"), ("future", "1.2.0"));
        Version current = new(1, 1, 0);
        foreach (string mode in new[] { "PerStart", "Daily", "Interval" })
        {
            TaglinePick first = TaglinePicker.Pick(mode, "cats", pool, Day, current, new Version(1, 0, 0), true, new Random(3));
            Assert.True(first.ReleaseHighlight);
            Assert.Contains(first.Entry!.Id, new[] { "booru", "flashbang" });
            // Once the version counts as seen, the normal rule applies; a pick that is not the start never highlights.
            Assert.False(TaglinePicker.Pick(mode, "cats", pool, Day, current, current, true, new Random(3)).ReleaseHighlight);
            Assert.False(TaglinePicker.Pick(mode, "cats", pool, Day, current, new Version(1, 0, 0), false, new Random(3)).ReleaseHighlight);
        }
        // A quip of a version newer than the running one is never "the release".
        Assert.DoesNotContain(TaglinePicker.ReleaseCandidates(pool, current, new Version(1, 0, 0)), entry => entry.Id == "future");
    }

    [Fact]
    public void OnlyReleaseQuipsCanHighlightAnUpdateInAnyLanguage()
    {
        Version baseline = new(1, 0, 0), previous = new(1, 1, 1), current = new(1, 1, 2);
        string[] currentRelease = ["favefinal", "firstclick", "fivestars", "heartsandstars", "polishontop"];
        string[] seasonal = ["archivebewithyou", "baselwheels", "bikeride", "blackcat", "breathingthumbs", "catday",
            "catsnacks", "catsvote", "cloudindependence", "dontpanic", "eighthours", "fireworksgif", "giftbox", "goodfolder",
            "inmyfavorites", "lastyeardownload", "mirrorghost", "newyearbacklog", "nocloud", "pistars", "pithreads",
            "queueovertime", "redheart", "smallmoon", "snowed", "treasuremisc", "trickorthread", "unodostres", "unpaidmods",
            "worldbackup"];
        foreach (string language in AllLanguages)
        {
            Texts.SetLanguage(language);
            IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available();
            Assert.Equal(["booru", "flashbang", "pink", "tags", "workflow", "workviews"],
                TaglinePicker.ReleaseCandidates(pool, new Version(1, 1, 0), baseline).Select(entry => entry.Id));
            Assert.Equal(["boorutabs", "downloadall", "taglinesfeature"],
                TaglinePicker.ReleaseCandidates(pool, previous, baseline).Select(entry => entry.Id));
            Assert.Equal(currentRelease, TaglinePicker.ReleaseCandidates(pool, current, previous).Select(entry => entry.Id));
            Assert.Empty(TaglinePicker.ReleaseCandidates(pool, new Version(1, 1, 3), current));
            Assert.Empty(TaglinePicker.ReleaseCandidates(pool, new Version(1, 2, 0), new Version(1, 1, 3)));
            foreach (string mode in new[] { TaglinePicker.ModeDaily, TaglinePicker.ModePerStart, TaglinePicker.ModeInterval })
            {
                TaglinePick first = TaglinePicker.Pick(mode, "cats", pool, Day, current, previous, true, new Random(3));
                TaglinePick normal = TaglinePicker.Pick(mode, "cats", pool, Day, current, current, true, new Random(3));
                Assert.NotNull(first.Entry);
                Assert.True(first.ReleaseHighlight);
                Assert.Contains(first.Entry!.Id, currentRelease);
                Assert.NotNull(normal.Entry);
                Assert.False(normal.ReleaseHighlight);
            }
            Assert.Empty(TaglinePicker.ReleaseCandidates(pool, baseline, null));
            Assert.Equal(TaglineCategory.General, pool.Single(entry => entry.Id == "tabsbreed").Category);
            TaglineEntry[] seasonEntries = pool.Where(entry => entry.Category == TaglineCategory.Seasonal && entry.Since < new Version(1, 2, 0)).ToArray();
            Assert.Equal(seasonal, seasonEntries.Select(entry => entry.Id));
            Assert.All(seasonEntries, entry => Assert.Equal(current, entry.Since));
        }
    }

    [Fact]
    public void AFreshProfileGetsTheNewestReleaseQuipAndAnUnreadableVersionNone()
    {
        TaglineEntry[] pool = Pool(("cats", "1.0.0"), ("booru", "1.1.0"));
        Assert.Equal(["booru"], TaglinePicker.ReleaseCandidates(pool, new Version(1, 1, 0), null).Select(e => e.Id).ToArray());
        Assert.Empty(TaglinePicker.ReleaseCandidates(pool, null, null));
        // Skipping a version shows the newest of the skipped releases' quips only.
        Assert.Equal(["booru"], TaglinePicker.ReleaseCandidates(Pool(("a", "1.0.0"), ("x", "1.1.0"), ("booru", "1.2.0")), new Version(1, 2, 0), new Version(1, 0, 0)).Select(e => e.Id).ToArray());
        // A release without quips of its own leaves the normal rule.
        Assert.Empty(TaglinePicker.ReleaseCandidates(pool, new Version(1, 1, 1), new Version(1, 1, 0)));
    }

    [Fact]
    public void AnotherQuipIsADifferentOneWhenThereIsOne()
    {
        TaglineEntry[] pool = Pool(("a", "1.0.0"), ("b", "1.0.0"), ("c", "1.0.0"));
        for (int seed = 0; seed < 50; seed++)
            Assert.NotEqual("b", TaglinePicker.Rotate(pool, "b", Day, new Random(seed))!.Id);
        Assert.Equal("a", TaglinePicker.Rotate(Pool(("a", "1.0.0")), "a", Day, new Random(1))!.Id);
        Assert.Null(TaglinePicker.Rotate([], "a", Day, new Random(1)));
    }

    [Theory]
    [InlineData("Off", "Off")]
    [InlineData("fixed", "Fixed")]
    [InlineData(" DAILY ", "Daily")]
    [InlineData("perstart", "PerStart")]
    [InlineData("perreopen", "PerReopen")]
    [InlineData("mixED", "Mixed")]
    [InlineData("", "Mixed")]
    [InlineData("Sometimes", "Mixed")]
    [InlineData(null, "Mixed")]
    public void AModeReadsCaseInsensitivelyAndAnythingElseIsTheDefault(string? value, string expected) =>
        Assert.Equal(expected, TaglinePicker.NormalizeMode(value));

    // ---- catalog, providers, versions -----------------------------------------------------------------------------------------------

    [Fact]
    public void VersionsReadWithoutSuffixesAndOtherTextIsNoVersion()
    {
        Assert.Equal(new Version(1, 1, 0), TaglineCatalog.ParseVersion("1.1.0"));
        Assert.Equal(new Version(1, 1, 0), TaglineCatalog.ParseVersion("1.1.0+abc123"));
        Assert.Equal(new Version(1, 1, 0), TaglineCatalog.ParseVersion("1.1.0-beta.2"));
        Assert.Equal(new Version(1, 1, 0), TaglineCatalog.ParseVersion("v1.1"));
        Assert.Null(TaglineCatalog.ParseVersion("banana"));
        Assert.Null(TaglineCatalog.ParseVersion(""));
        Assert.Null(TaglineCatalog.ParseVersion(null));
        Assert.Equal("1.1.0", TaglineCatalog.NormalizeVersion("1.1.0+x"));
        Assert.Equal("", TaglineCatalog.NormalizeVersion("junk"));
    }

    [Theory]
    [InlineData("cats", "cats")]
    [InlineData(" booru ", "booru")]
    [InlineData("theme.mila/night-1", "theme.mila/night-1")]
    [InlineData("", "cats")]
    [InlineData("has space", "cats")]
    [InlineData("caf\u00e9", "cats")]
    public void AnIdIsKeptWhenWellFormedAndOtherwiseTheClassicOne(string value, string expected) =>
        Assert.Equal(expected, TaglineCatalog.NormalizeId(value));

    [Fact]
    public void AnOverlongIdIsNotAnId() =>
        Assert.Equal("cats", TaglineCatalog.NormalizeId(new string('a', TaglineCatalog.MaximumIdLength + 1)));

    private sealed class FixedProvider(string id, params TaglineEntry[] entries) : ITaglineProvider
    {
        public string ProviderId => id;
        public IReadOnlyList<TaglineEntry> Entries() => entries;
    }

    private sealed class ThrowingProvider : ITaglineProvider
    {
        public string ProviderId => "throws";
        public IReadOnlyList<TaglineEntry> Entries() => throw new InvalidOperationException("broken theme");
    }

    [Fact]
    public void AnExtraProviderAddsItsFortunesAndAnUnregisteredOneRemovesThem()
    {
        FixedProvider theme = new("theme", Quip("theme.mila/night", "1.2.0", "purrs in the dark"));
        int before = TaglineCatalog.Available().Count;
        using (TaglineCatalog.Register(theme))
        {
            IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available();
            Assert.Equal(before + 1, pool.Count);
            Assert.Contains(pool, entry => entry.Id == "theme.mila/night" && entry.Text == "purrs in the dark");
        }
        Assert.Equal(before, TaglineCatalog.Available().Count);
    }

    [Fact]
    public void ABrokenOrCarelessProviderIsSkippedAndTheFirstProviderWinsAnIdClash()
    {
        ITaglineProvider good = new FixedProvider("good", Quip("a", "1.0.0", "first"), Quip("b", "1.0.0", "  padded  "));
        ITaglineProvider clash = new FixedProvider("clash", Quip("a", "1.0.0", "second"), Quip("bad id", "1.0.0", "x"),
            Quip("empty", "1.0.0", "   "), Quip("long", "1.0.0", new string('x', TaglineCatalog.MaximumTextLength + 1)),
            Quip("ctl", "1.0.0", "two\nlines"));
        IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available([new ThrowingProvider(), good, clash]);
        Assert.Equal(["a", "b"], pool.Select(entry => entry.Id).ToArray());
        Assert.Equal("first", pool[0].Text);
        Assert.Equal("padded", pool[1].Text);
    }

    [Fact]
    public void ThePoolOfALanguageHoldsOnlyWhatItsPackTranslated()
    {
        Dictionary<string, string> translated = new() { ["shell.tagline.quip.cats"] = "Katzen", ["shell.tagline.quip.plain"] = "schlicht" };
        BuiltInTaglineProvider provider = new(key => translated.GetValueOrDefault(key));
        Assert.Equal(["cats", "plain"], TaglineCatalog.Available([provider]).Select(entry => entry.Id).ToArray());
    }

    // ---- texts in all twelve languages ---------------------------------------------------------------------------------------------

    [Fact]
    public void EveryLanguageHasTheLeadAndEveryQuipAndTheLeadPlusTheCatQuipIsTheAboutSentence()
    {
        string? dailyId = null;
        foreach (string language in AllLanguages)
        {
            Texts.SetLanguage(language);
            Assert.Equal(Texts.T("shell.subtitle"), Texts.T("shell.tagline.lead") + " — " + Texts.T("shell.tagline.quip.cats"));
            IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available();
            Assert.Equal(BuiltInTaglineProvider.Ids.Order(StringComparer.Ordinal).ToArray(), pool.Select(entry => entry.Id).ToArray());
            Assert.Equal(pool.Count, pool.Select(entry => entry.Text).Distinct(StringComparer.Ordinal).Count());
            string selectedId = TaglinePicker.Pick("Daily", "", pool, Day, null, null, true, new Random(1)).Entry!.Id;
            dailyId ??= selectedId;
            Assert.Equal(dailyId, selectedId);
            foreach (TaglineEntry entry in pool)
            {
                Assert.True(entry.Text.Length is > 3 and <= TaglineCatalog.MaximumTextLength, language + " " + entry.Id);
                Assert.DoesNotContain("YChan", entry.Text);
            }
        }
    }

    [Fact]
    public void AllTwelveLanguagesLocalizeTheQuipsExceptForTheApprovedSharedEnglish()
    {
        // TAGEDIT retains the approved "EN überall" texts for the remaining quips.
        string[] sharedEnglish = ["archivitah", "believebackup", "buttersthumbnail", "curiosity", "kakarot", "pinkyfinal",
            "polishontop", "popofaster", "teafirst", "threadcowboy", "threadlightly", "trickorthread", "wholethreadjpeg"];
        Texts.SetLanguage("en");
        Dictionary<string, string> english = TaglineCatalog.Available().ToDictionary(entry => entry.Id, entry => entry.Text);
        foreach (string language in AllLanguages.Where(code => code != "en"))
        {
            Texts.SetLanguage(language);
            IEnumerable<string> exactEnglish = TaglineCatalog.Available().Where(entry => entry.Text == english[entry.Id]).Select(entry => entry.Id);
            if (language == "de")
                Assert.Equal(sharedEnglish, exactEnglish);
            else
                Assert.Equal(sharedEnglish, exactEnglish.Where(id => sharedEnglish.Contains(id, StringComparer.Ordinal)));
        }
    }

    [Fact]
    public void TheCatalogShipsTheCuratedGeneralSeasonalAndReleaseQuips()
    {
        Texts.SetLanguage("en");
        IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available();
        Assert.Equal(138, pool.Count);
        Assert.Equal(86, pool.Count(entry => entry.Category == TaglineCategory.General));
        Assert.Equal(38, pool.Count(entry => entry.Category == TaglineCategory.Seasonal));
        Assert.Equal(14, pool.Count(entry => entry.Category == TaglineCategory.Release));
        Version roundFour = new(1, 1, 3);
        Assert.Equal(10, pool.Count(entry => entry.Since == roundFour && entry.Category == TaglineCategory.General));
        Version release120 = new(1, 2, 0);
        Assert.Equal(35, pool.Count(entry => entry.Since == release120 && entry.Category == TaglineCategory.General));
        Assert.Contains(pool, entry => entry.Id == TaglineCatalog.DefaultId);
        Assert.Equal("now with 100% more cats", pool.Single(entry => entry.Id == "cats").Text);
        Assert.Equal("now with booru support", pool.Single(entry => entry.Id == "booru").Text);
        Assert.Equal("light mode now less flashbang", pool.Single(entry => entry.Id == "flashbang").Text);
        Assert.Equal("a new row of Booru tabs", pool.Single(entry => entry.Id == "morebooru").Text);
        Assert.Equal("dark mode for late-night scrolling", pool.Single(entry => entry.Id == "darkerdarkmode").Text);
        Assert.Equal("the cat packed the download queue", pool.Single(entry => entry.Id == "lessjdownloader").Text);
        Assert.Equal("the cat tidied up the workspace", pool.Single(entry => entry.Id == "lessbloat").Text);
        Assert.Equal("the cat lets the CPU nap in the tray", pool.Single(entry => entry.Id == "lessidlecpu").Text);
        Assert.Equal("even the disk gets a turn to nap", pool.Single(entry => entry.Id == "fewerreads").Text);
        Assert.Equal("naps in the tray, wakes up for new posts", pool.Single(entry => entry.Id == "traynap").Text);
        Assert.Equal("the cat saves its zoomies for new posts", pool.Single(entry => entry.Id == "idlezoomies").Text);
        Assert.Equal("close the tab, keep the thread", pool.Single(entry => entry.Id == "lighter4chantab").Text);
        Assert.Equal("checks your files without reading them all", pool.Single(entry => entry.Id == "checkwithoutreading").Text);
        Assert.Equal("knows a changed file when it sees one", pool.Single(entry => entry.Id == "knowschangedfile").Text);
        Assert.Equal("endchan, and now also its other half", pool.Single(entry => entry.Id == "endchanotherhalf").Text);
        Assert.Equal("reply links that actually link", pool.Single(entry => entry.Id == "replylinks").Text);
        Assert.Equal("knocks threads off the internet, gently", pool.Single(entry => entry.Id == "knocksthreads").Text);
        Assert.Equal("fewer bugs than last time. probably.", pool.Single(entry => entry.Id == "fewerbugsprobably").Text);
        Assert.Contains(pool, entry => entry.Tone == TaglineTone.Plain);
        Assert.NotEmpty(TaglinePicker.ReleaseCandidates(pool, new Version(1, 1, 0), null));
    }

    [Fact]
    public void ThePerformanceQuipsAreGeneral120EntriesLocalizedInAllTwelveLanguages()
    {
        (string Id, string English)[] expected =
        [
            ("lessjdownloader", "the cat packed the download queue"),
            ("lessbloat", "the cat tidied up the workspace"),
            ("lessidlecpu", "the cat lets the CPU nap in the tray"),
            ("fewerreads", "even the disk gets a turn to nap")
        ];
        Version release120 = new(1, 2, 0);
        foreach (string language in AllLanguages)
        {
            Texts.SetLanguage(language);
            IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available();
            foreach (var (id, english) in expected)
            {
                TaglineEntry entry = Assert.Single(pool, item => item.Id == id);
                Assert.Equal(release120, entry.Since);
                Assert.Equal(TaglineTone.Playful, entry.Tone);
                Assert.Equal(TaglineCategory.General, entry.Category);
                Assert.Null(entry.Season);
                if (language == "en") Assert.Equal(english, entry.Text);
                else Assert.NotEqual(english, entry.Text);
            }
        }
    }

    [Fact]
    public void TheSecond120SelectionQuipsAreGeneralEntriesLocalizedInAllTwelveLanguages()
    {
        (string Id, string English)[] expected =
        [
            ("traynap", "naps in the tray, wakes up for new posts"),
            ("idlezoomies", "the cat saves its zoomies for new posts"),
            ("lighter4chantab", "close the tab, keep the thread"),
            ("checkwithoutreading", "checks your files without reading them all"),
            ("knowschangedfile", "knows a changed file when it sees one"),
            ("endchanotherhalf", "endchan, and now also its other half"),
            ("replylinks", "reply links that actually link"),
            ("knocksthreads", "knocks threads off the internet, gently"),
            ("fewerbugsprobably", "fewer bugs than last time. probably.")
        ];
        Version release120 = new(1, 2, 0);
        foreach (string language in AllLanguages)
        {
            Texts.SetLanguage(language);
            IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available();
            foreach (var (id, english) in expected)
            {
                TaglineEntry entry = Assert.Single(pool, item => item.Id == id);
                Assert.Equal(release120, entry.Since);
                Assert.Equal(TaglineTone.Playful, entry.Tone);
                Assert.Equal(TaglineCategory.General, entry.Category);
                Assert.Null(entry.Season);
                if (language == "en") Assert.Equal(english, entry.Text);
                else Assert.NotEqual(english, entry.Text);
            }
        }
    }

    [Fact]
    public void TheTechnicalQuipsAreGeneral120EntriesLocalizedInAllTwelveLanguages()
    {
        (string Id, string English, string German)[] expected =
        [
            ("warmstartany", "archive any%. first tile already waiting. warm-cache category.",
                "Archiv any%. Erste Kachel wartet schon. Kategorie Warmstart."),
            ("doppelganger", "both JPEGs are pointing at each other in Spider-Man suits.",
                "Beide JPEGs tragen Spider-Man-Kostüme und zeigen aufeinander."),
            ("cheatcode", "typed IDKFA out of habit. the tools are in the command palette.",
                "Aus Reflex IDKFA getippt. Die Werkzeuge stecken in der Befehlspalette."),
            ("couchsplitscreen", "couch co-op split screen: posts on the left, media on the right.",
                "Couch-Koop im Splitscreen: links Beiträge, rechts Medien.")
        ];
        Version release120 = new(1, 2, 0);
        foreach (string language in AllLanguages)
        {
            Texts.SetLanguage(language);
            Assert.Equal(language, Texts.Language);
            IReadOnlyList<TaglineEntry> pool = TaglineCatalog.Available();
            foreach (var (id, english, german) in expected)
            {
                TaglineEntry entry = Assert.Single(pool, item => item.Id == id);
                Assert.Equal(release120, entry.Since);
                Assert.Equal(TaglineTone.Playful, entry.Tone);
                Assert.Equal(TaglineCategory.General, entry.Category);
                Assert.Null(entry.Season);
                if (language == "en") Assert.Equal(english, entry.Text);
                else if (language == "de") Assert.Equal(german, entry.Text);
                else Assert.NotEqual(english, entry.Text);
            }
        }
    }

    [Fact]
    public void ThePackKeysAreExactlyTheCatalogKeysAndNoPackHasAStrayTaglineKey()
    {
        string[] expected = BuiltInTaglineProvider.Ids.Select(BuiltInTaglineProvider.KeyFor).Order(StringComparer.Ordinal).ToArray();
        string[] builtInKeys = TaglineTexts.Entries
            .Select(entry => entry.Key)
            .Where(key => key.StartsWith("shell.tagline.quip.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, builtInKeys);
        foreach (string language in Texts.BundledPackCodes())
        {
            using Stream stream = Texts.OpenBundledPack(language);
            using JsonDocument document = JsonDocument.Parse(stream);
            string[] keys = document.RootElement.GetProperty("strings").EnumerateObject()
                .Select(property => property.Name).Where(name => name.StartsWith("shell.tagline.quip.", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, keys);
        }
    }

    [Fact]
    public void TheSettingAndMenuTextsExistInEveryLanguage()
    {
        string[] keys = { "shell.tagline.menuAnother", "shell.tagline.menuHide", "settings.headerTagline.label", "settings.headerTagline.hint",
            "settings.headerTagline.off", "settings.headerTagline.fixed", "settings.headerTagline.daily", "settings.headerTagline.perStart",
            "settings.headerTagline.mixed", "settings.headerTagline.perReopen",
            "settings.headerTagline.fixedLabel", "settings.headerTagline.fixedHint", "settings.headerTagline.interval",
            "settings.headerTagline.intervalLabel", "settings.headerTagline.intervalHint", "settings.headerTagline.category.general",
            "settings.headerTagline.category.release", "settings.headerTagline.category.seasonal" };
        foreach (string language in AllLanguages)
        {
            Texts.SetLanguage(language);
            foreach (string key in keys)
            {
                string? text = Texts.Own(key);
                Assert.False(string.IsNullOrWhiteSpace(text), language + " " + key);
                Assert.NotEqual(key, text);
            }
        }
    }

    // ---- configuration -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheDefaultsAreMixedRotationTheClassicOneAndNoSeenVersion()
    {
        Config config = new();
        Assert.Equal("Mixed", config.HeaderTagline);
        Assert.Equal("cats", config.HeaderTaglineFixedId);
        Assert.Equal("", config.LastTaglineVersion);
    }

    [Fact]
    public void TheValuesSurviveCloneBothCopiesAndSaveReloadAndTheSettingsCopyKeepsTheSeenVersion()
    {
        using TempDirectory directory = new();
        Config original = new() { HeaderTagline = "Fixed", HeaderTaglineFixedId = "booru", LastTaglineVersion = "1.1.0" };
        Config clone = original.Clone();
        Config live = new() { LastTaglineVersion = "1.0.5" };
        live.CopySettingsFieldsFrom(clone);
        // CopySettingsFieldsFrom carries what Settings edits; the seen version is the window's own view preference.
        Assert.Equal("Fixed", live.HeaderTagline);
        Assert.Equal("booru", live.HeaderTaglineFixedId);
        Assert.Equal("1.0.5", live.LastTaglineVersion);
        Config copy = new();
        copy.CopyFrom(original);
        copy.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        foreach (Config config in new[] { clone, copy, loaded })
            Assert.Equal(("Fixed", "booru", "1.1.0"), (config.HeaderTagline, config.HeaderTaglineFixedId, config.LastTaglineVersion));
    }

    [Theory]
    [InlineData("\"Weekly\"", "Mixed")]
    [InlineData("\"daily\"", "Daily")]
    [InlineData("42", "Mixed")]
    [InlineData("null", "Mixed")]
    [InlineData("true", "Mixed")]
    [InlineData("[]", "Mixed")]
    public void AnInvalidModeInTheSettingsFileReadsAsTheDefaultAndKeepsTheRest(string literal, string expected)
    {
        using TempDirectory directory = new();
        new Config { HeaderTagline = "Off", BooruCatalogLimitMiB = 17 }.SaveConfig(directory.Path);
        string file = Path.Combine(directory.Path, "settings.json");
        string text = File.ReadAllText(file);
        string changed = Regex.Replace(text, "(\"HeaderTagline\"\\s*:\\s*)\"Off\"", "${1}" + literal);
        Assert.NotEqual(text, changed);
        File.WriteAllText(file, changed);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(expected, loaded.HeaderTagline);
        Assert.Equal(17, loaded.BooruCatalogLimitMiB);
    }

    [Fact]
    public void AnOlderFileWithoutTheValuesGetsTheDefaults()
    {
        using TempDirectory directory = new();
        new Config { HeaderTagline = "Off", HeaderTaglineFixedId = "booru", LastTaglineVersion = "1.1.0" }.SaveConfig(directory.Path);
        string file = Path.Combine(directory.Path, "settings.json");
        string text = File.ReadAllText(file);
        string changed = Regex.Replace(text, "\\s*\"(HeaderTagline|HeaderTaglineFixedId|LastTaglineVersion)\"\\s*:\\s*\"[^\"]*\",?", "");
        Assert.NotEqual(text, changed);
        File.WriteAllText(file, changed);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(("Mixed", "cats", ""), (loaded.HeaderTagline, loaded.HeaderTaglineFixedId, loaded.LastTaglineVersion));
    }

    [Fact]
    public void RotationHistoryIsBoundedProfileStateAndSurvivesItsNormalSettingsRoundTrip()
    {
        TaglineHistory history = new();
        for (int i = 0; i <= TaglineHistory.MaximumEntries + 1; i++) history.RecordVisible("id" + i);
        Assert.True(history.RecordVisible("day", Day));
        string recent = history.Encode();

        using TempDirectory directory = new();
        Config original = new() { HeaderTaglineHistory = recent };
        Config copy = new();
        copy.CopyFrom(original.Clone());
        copy.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        TaglineHistory restored = TaglineHistory.Decode(loaded.HeaderTaglineHistory);
        Assert.Equal(TaglineHistory.MaximumEntries, restored.Recent.Count);
        Assert.DoesNotContain("id0", restored.Recent);
        Assert.Equal("day", restored.Recent[0]);
        Assert.Equal("day", restored.DailyId(Day));
        Assert.False(SettingsTransfer.Export(loaded, "1.2.0").ContainsKey(nameof(Config.HeaderTaglineHistory)));
        loaded.CopySettingsFieldsFrom(new Config());
        Assert.Equal(recent, loaded.HeaderTaglineHistory);
        Assert.Empty(TaglineHistory.Decode("999|garbage").Recent);
        Assert.Empty(TaglineHistory.Decode(new string('x', 100_000)).Recent);
        Assert.Equal(["b", "c"], TaglineHistory.Decode("1|bad date|bad id|b,b,bad id,c").Recent);
        Config repaired = JsonSerializer.Deserialize("""{"HeaderTaglineHistory":42,"MaxParallelDownloads":7}""", ConfigJsonContext.Default.Config)!;
        Assert.Empty(repaired.HeaderTaglineHistory);
        Assert.Equal(7, repaired.MaxParallelDownloads);
    }

    [Fact]
    public void AMalformedIdOrVersionReadsAsTheDefault()
    {
        Config config = new() { HeaderTaglineFixedId = "not an id", LastTaglineVersion = "soon" };
        Assert.Equal("cats", config.HeaderTaglineFixedId);
        Assert.Equal("", config.LastTaglineVersion);
    }
}
