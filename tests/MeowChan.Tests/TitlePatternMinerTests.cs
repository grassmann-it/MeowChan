using MeowChan.Admission;

namespace MeowChan.Tests;

public sealed class TitlePatternMinerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] ExpectedCounterAndPrefixRules = ["film camera club", "recent photo thread"];
    private static readonly string[] ExpectedTiedRules = ["/a/", "/z/"];

    [Fact]
    public void SlashPatternKeepsTheOriginalExampleAndUsesDistinctFirstSightings()
    {
        BoardTitleHistory[] rows = [Row(5, "/RPT/ #5", 3), Row(1, "/rpt/ #1", 11),
            Row(2, "/p/ /rpt/ #2", 9), Row(3, "/rpt/ #3", 7), Row(4, "/rpt/ #4", 5),
            Row(6, "A question about lenses", 2), Row(7, "Sony vs Fuji", 1)];

        var result = TitlePatternMiner.Mine(rows, "p", Now, 3, 12);
        var suggestion = Assert.Single(result.Items);
        Assert.Equal("/rpt/", suggestion.RuleText);
        Assert.Equal(5, suggestion.Count);
        Assert.Equal(Now.AddDays(-11), suggestion.FirstSeenAt);
        Assert.Equal(Now.AddDays(-3), suggestion.LastSeenAt);
        Assert.Equal(TimeSpan.FromDays(2), suggestion.Rhythm);
        Assert.Equal("/RPT/ #5", suggestion.ExampleTitle);
        Assert.Equal(7, result.Scanned);
    }

    [Fact]
    public void CounterAndPrefixGroupsYieldOnlyLiteralPhrases()
    {
        BoardTitleHistory[] rows = [Row(1, "Recent Photo Thread 12", 6), Row(2, "recent photo thread #13", 5),
            Row(3, "RECENT PHOTO THREAD – 14", 4), Row(4, "Film Camera Club – Autumn edition", 3),
            Row(5, "Film Camera Club Winter", 2), Row(6, "Film Camera Club Summer topics", 1)];

        Assert.Equal(ExpectedCounterAndPrefixRules,
            TitlePatternMiner.Mine(rows, "p", Now, 3, 12).Items.Select(item => item.RuleText));
    }

    [Theory]
    [InlineData("Lens Advice Crew Autumn", "  LENS ADVICE CREW\tWinter  ", "Vol. 3 Lens Advice Crew — spring", "lens advice crew")]
    [InlineData("Lens \U00010400 Advice Crew Autumn", "LENS \U00010428 ADVICE CREW Winter", "Lens \U00010400 Advice Crew—Spring",
        "lens \U00010428 advice crew")]
    public void PlainAndNonCanonicalTitlesKeepTheirLiteralPrefixGrouping(string first, string second, string third, string expected)
    {
        BoardTitleHistory[] rows = [Row(1, first, 3), Row(2, second, 2), Row(3, third, 1)];

        var suggestion = Assert.Single(TitlePatternMiner.Mine(rows, "p", Now, 3, 12).Items);

        Assert.Equal(expected, suggestion.RuleText);
        Assert.Equal(3, suggestion.Count);
        Assert.Equal(third, suggestion.ExampleTitle);
    }

    [Fact]
    public void NormalizedInternalWhitespaceDoesNotCountAsALiteralMatch()
    {
        BoardTitleHistory[] rows = [Row(1, "Lens Advice\tCrew autumn", 3), Row(2, "Lens Advice Crew winter", 2),
            Row(3, "Lens Advice  Crew spring", 1)];

        Assert.Empty(TitlePatternMiner.Mine(rows, "p", Now, 3, 12).Items);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void FourAndFiveRulesCountOverlappingCaseFoldedLiteralsOncePerThread(
        bool withFifthRule, bool excessOutsideMatch)
    {
        List<BoardTitleHistory> rows = [
            Row(1, "Café photo thread #1", 6), Row(2, "CAFÉ PHOTO THREAD #2", 4), Row(3, "Café Photo Thread #3", 2),
            Row(4, "Weekly CAFÉ PHOTO THREAD. Café photo thread details", 5),
            Row(5, "Weekly café PHOTO thread, northern field", 3), Row(6, "Weekly Café Photo Thread for winter", 1),
            Row(7, "/scan/ #7", 3), Row(8, "/SCAN/ #8", 2), Row(9, "/scan/ #9", 1),
            Row(10, "/lab/ #10", 3), Row(11, "/LAB/ #11", 2), Row(12, "/lab/ #12", 1)
        ];
        // The extra slash group changes the matching path while keeping the same total title count.
        rows.AddRange(withFifthRule
            ? [Row(13, "/gear/ #13", 3), Row(14, "/GEAR/ #14", 2), Row(15, "/gear/ #15", 1)]
            : [Row(13, "A question about repairs", 3), Row(14, "An evening development", 2), Row(15, "Has anyone tried this", 1)]);
        // The short phrase already occurs in three of its twelve outside titles, one at two positions.
        if (excessOutsideMatch) rows.Add(Row(16, "Overview: CAFÉ PHOTO THREAD requests", 1));

        BoardTitleSuggestions result = TitlePatternMiner.Mine(rows, "p", Now, 3, 12);

        List<string> expected = ["/lab/", "/scan/", "weekly café photo thread"];
        if (withFifthRule) expected.Add("/gear/");
        if (!excessOutsideMatch) expected.Add("café photo thread");
        Assert.Equal(rows.Count, result.Scanned);
        Assert.Equal(expected.Order(StringComparer.Ordinal), result.Items.Select(item => item.RuleText).Order(StringComparer.Ordinal));
        Assert.All(result.Items, suggestion => Assert.Equal(3, suggestion.Count));
    }

    [Fact]
    public void RejectsBroadAndNonliteralPatternsAndOrdersTiesDeterministically()
    {
        BoardTitleHistory[] rows = [Row(1, "Thread #1", 1), Row(2, "Thread #2", 2), Row(3, "Thread #3", 3),
            Row(4, "A different thread", 1), Row(5, "/z/ thread", 1), Row(6, "/z/ thread", 2), Row(7, "/z/ thread", 3),
            Row(8, "/a/ thread", 1), Row(9, "/a/ thread", 2), Row(10, "/a/ thread", 3),
            Row(11, "Ｆｕｌｌｗｉｄｔｈ #1", 1), Row(12, "Ｆｕｌｌｗｉｄｔｈ #2", 2), Row(13, "Ｆｕｌｌｗｉｄｔｈ #3", 3),
            Row(14, "", 1), Row(15, "１５", 1), Row(16, " a ", 1)];

        var expected = TitlePatternMiner.Mine(rows, "p", Now, 3, 12);
        Assert.Equal(ExpectedTiedRules, expected.Items.Select(item => item.RuleText));
        Assert.Equal(expected.Items.ToArray(), TitlePatternMiner.Mine(rows.Reverse().ToArray(), "p", Now, 3, 12).Items.ToArray());
        Assert.Equal("/a/", Assert.Single(TitlePatternMiner.Mine(rows, "p", Now, 3, 1).Items).RuleText);
    }

    private static BoardTitleHistory Row(int id, string title, int age) => new(id.ToString(), title, Now.AddDays(-age), Now);
}
