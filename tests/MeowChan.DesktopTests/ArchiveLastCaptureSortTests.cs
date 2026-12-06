using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Collections;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

// The "Last capture" column sorts chronologically by <see cref="ArchiveThreadSummary.LastCapturedAt"/> regardless of UI
// language, and threads without a known timestamp rank after every dated thread (null-last, stable tie-breaking).
[Collection("Localization")]
public sealed class ArchiveLastCaptureSortTests : IDisposable
{
    private const string Table = "ArchiveThreadTable";

    private readonly string _previousLanguage;

    public ArchiveLastCaptureSortTests() { _previousLanguage = Texts.Language; Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_previousLanguage); }

    private static ArchiveThreadRow Row(string thread, DateTimeOffset? lastCapturedAt) =>
        new(new ArchiveThreadSummary(new ResourceId("synthetic", "b", thread), "", "", "",
            ThreadSourceState.NotFound, true, DateTimeOffset.Now, lastCapturedAt, 1, 1));

    private static string[] Sorted(IEnumerable<ArchiveThreadRow> rows, ListSortDirection direction)
    {
        DataGridCollectionView view = new(rows.ToList());
        view.SortDescriptions.Add(DataGridSortDescription.FromComparer(ArchiveThreadRow.LastCaptureComparer.Instance, direction));
        return view.Cast<ArchiveThreadRow>().Select(row => row.Summary.Id.Thread!).ToArray();
    }

    private static ArchiveThreadRow[] SameYearRows() =>
    [
        Row("apr1", new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero)),
        Row("feb2", new DateTimeOffset(2026, 2, 2, 12, 0, 0, TimeSpan.Zero)),
        Row("unknown1", null),
        Row("mar10", new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero)),
        Row("unknown2", null),
    ];

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ja")]
    [InlineData("fr")]
    public void ComparerIsChronologicalInEveryLanguage(string language)
    {
        Texts.SetLanguage(language);
        Assert.Equal(new[] { "feb2", "mar10", "apr1", "unknown1", "unknown2" }, Sorted(SameYearRows(), ListSortDirection.Ascending));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void SortingTheDisplayTextAlphabeticallyIsNotChronological(string language)
    {
        Texts.SetLanguage(language);
        string[] byText = SameYearRows().Where(row => row.Summary.LastCapturedAt != null)
            .OrderBy(row => row.LastCapture, StringComparer.Ordinal).Select(row => row.Summary.Id.Thread!).ToArray();
        Assert.NotEqual(new[] { "feb2", "mar10", "apr1" }, byText);
    }

    [Fact]
    public void ChronologicalSortAcrossLanguagesOrderedCorrectlyWithNullsLastAscending()
    {
        // Create rows with dates spanning months where alphabetical ordering fails:
        // Feb 2 < Mar 10 < Apr 1 chronologically, but some locales format them so that alpha ≠ chrono.
        DateTimeOffset feb2 = new(2026, 2, 2, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset mar10 = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset apr1 = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);

        ArchiveThreadRow[] rows =
        [
            Row("apr1", apr1),           // 1. Apr
            Row("feb2", feb2),           // 2. Feb
            Row("unknown1", null),       // unknown
            Row("mar10", mar10),         // 10. März
            Row("unknown2", null),       // unknown
        ];

        // Test across all four languages: result must always be chronological with nulls last.
        foreach (string lang in new[] { "en", "de", "ja", "fr" })
        {
            Texts.SetLanguage(lang);
            Assert.Equal(new[] { "feb2", "mar10", "apr1", "unknown1", "unknown2" }, Sorted(rows, ListSortDirection.Ascending));
        }
    }

    [Fact]
    public void DescendingMirrorsTheWholeOrderLikeTheTagColumnComparer()
    {
        DateTimeOffset feb2 = new(2026, 2, 2, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset mar10 = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset apr1 = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);

        ArchiveThreadRow[] rows =
        [
            Row("apr1", apr1),
            Row("feb2", feb2),
            Row("unknown1", null),
            Row("mar10", mar10),
        ];

        // FromComparer negates Compare for Descending (same as TagColumnComparer in ArchiveTagColumnTests): the whole
        // order is mirrored, so unknown threads come first and dated ones latest-first.
        Assert.Equal(new[] { "unknown1", "apr1", "mar10", "feb2" }, Sorted(rows, ListSortDirection.Descending));
        Assert.Equal(new[] { "unknown1", "unknown2", "apr1", "mar10", "feb2" },
            Sorted(rows.Append(Row("unknown2", null)), ListSortDirection.Descending));
    }

    [Fact]
    public void SameTimestampDifferentOffsetsCompareEqual()
    {
        // Different timezones representing the exact same UTC moment.
        DateTimeOffset utc = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset plus2 = new(2026, 3, 15, 12, 0, 0, new TimeSpan(2, 0, 0));
        DateTimeOffset minus5 = new(2026, 3, 15, 5, 0, 0, new TimeSpan(-5, 0, 0));

        ArchiveThreadRow a = Row("a", utc);
        ArchiveThreadRow b = Row("b", plus2);
        ArchiveThreadRow c = Row("c", minus5);
        ArchiveThreadRow earlier = Row("earlier", new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));

        // Same moment should compare equal regardless of offset.
        var comparer = ArchiveThreadRow.LastCaptureComparer.Instance;
        Assert.Equal(0, comparer.Compare(a, b));
        Assert.Equal(0, comparer.Compare(a, c));
        Assert.Equal(0, comparer.Compare(b, c));
        // Earlier thread still comes first.
        Assert.True(comparer.Compare(earlier, a) < 0);
    }

    [Fact]
    public void NullTieKeepsListOrderAndNullEqualsNull()
    {
        var comparer = ArchiveThreadRow.LastCaptureComparer.Instance;
        ArchiveThreadRow noDate1 = Row("1", null);
        ArchiveThreadRow noDate2 = Row("2", null);
        ArchiveThreadRow noDate3 = Row("3", null);
        ArchiveThreadRow hasDate = Row("has", DateTimeOffset.Now);

        // Two nulls compare equal (stable sort preserves list order).
        Assert.Equal(0, comparer.Compare(noDate1, noDate2));
        Assert.Equal(0, comparer.Compare(noDate2, noDate3));
        // Null ranks after dated thread.
        Assert.True(comparer.Compare(noDate1, hasDate) > 0);
        Assert.True(comparer.Compare(hasDate, noDate1) < 0);
    }

    [Fact]
    public void ComparerTreatsNullAsAfterAllDated()
    {
        var comparer = ArchiveThreadRow.LastCaptureComparer.Instance;
        ArchiveThreadRow dated = Row("dated", DateTimeOffset.Now.AddDays(1));
        ArchiveThreadRow undated = Row("undated", null);

        Assert.True(comparer.Compare(dated, undated) < 0); // dated before undated
        Assert.True(comparer.Compare(undated, dated) > 0); // undated after dated
        Assert.Equal(0, comparer.Compare(undated, undated)); // null == null
    }

    [Fact]
    public void SourceVerificationShowsWiringInPreferencesAndUnchangedXaml()
    {
        string xaml = Source("Desktop/Views/Archive/ArchivePage.axaml");
        string capture = xaml[xaml.IndexOf("<DataGridTemplateColumn Header=\"Last capture\"", StringComparison.Ordinal)..];
        capture = capture[..capture.IndexOf("</DataGridTemplateColumn>", StringComparison.Ordinal)];
        Assert.Contains("SortMemberPath=\"LastCapture\"", capture);

        string preferences = Source("Desktop/Views/Archive/ArchivePage.ViewPreferences.cs");
        string colFit = Source("Desktop/Views/Archive/ArchivePage.ColumnFit.cs");
        Assert.Contains("\"lastCapture\", \"tags\"", preferences);
        Assert.Contains("CustomSortComparer = ArchiveThreadRow.LastCaptureComparer.Instance", colFit);
        Assert.Contains("class LastCaptureComparer", Source("Desktop/ArchivePresentation.cs"));
        Assert.DoesNotContain("LastCaptureComparer", Source("Desktop/ArchiveThreadRow.Tags.cs"));
    }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", relative)));
}
