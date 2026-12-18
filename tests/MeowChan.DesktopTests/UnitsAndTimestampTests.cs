using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Desktop.Booru;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.PluginSdk;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class UnitsAndTimestampTests : IDisposable
{
    public UnitsAndTimestampTests() => Reset();
    public void Dispose() => Reset();

    private static void Reset()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    private static readonly string[] ForbiddenUnitTokens = ["KIB", "KB", "MB", "GB"];

    [Theory]
    [InlineData("de", "1,5 KiB", "1,5 MiB", "2,5 GiB", "1,27 MiB/s", "0,98 KiB/s", "1,5")]
    [InlineData("en", "1.5 KiB", "1.5 MiB", "2.5 GiB", "1.27 MiB/s", "0.98 KiB/s", "1.5")]
    [InlineData("ru", "1,5 KiB", "1,5 MiB", "2,5 GiB", "1,27 MiB/s", "0,98 KiB/s", "1,5")]
    [InlineData("ja", "1.5 KiB", "1.5 MiB", "2.5 GiB", "1.27 MiB/s", "0.98 KiB/s", "1.5")]
    public void BinaryUnitsUseExactKiBMiBGiBSpellingAndLocalizedDecimalSeparators(
        string language, string expectedKiB, string expectedMiB, string expectedGiB,
        string expectedMiBRate, string expectedKiBRate, string expectedRuleMiB)
    {
        Texts.SetLanguage(language);

        Assert.Equal(expectedKiB, SizeText.Format(1_536));
        Assert.Equal(expectedMiB, SizeText.Format(1_572_864));
        Assert.Equal(expectedGiB, SizeText.Format(2_684_354_560));

        Assert.Equal("2 KiB", ByteUnits.Size(1_536));
        Assert.Equal(expectedMiB, ByteUnits.Size(1_572_864));
        Assert.Equal(expectedGiB, ByteUnits.Size(2_684_354_560));

        Assert.Equal(expectedMiBRate, ByteUnits.Rate(1.27 * 1_048_576));
        Assert.Equal(expectedKiBRate, ByteUnits.Rate(1_000));
        Assert.Equal("0 B/s", ByteUnits.Rate(0));

        Assert.Equal("file.bin · " + expectedKiB, ProfileCopyWindow.FormatProgressStatus("/tmp/file.bin", 1_536));
        Assert.Equal("file.bin · " + expectedGiB, ProfileCopyWindow.FormatProgressStatus("/tmp/file.bin", 2_684_354_560));
        Assert.Equal("file.bin", ProfileCopyWindow.FormatProgressStatus("/tmp/file.bin", 0));

        Assert.Equal(expectedRuleMiB, RulesPage.FormatMebibytes(1_572_864, Texts.Culture));

        foreach (string text in new[] { SizeText.Format(1_536), ByteUnits.Size(1_572_864), ByteUnits.Rate(1_000), ByteUnits.Rate(1.27 * 1_048_576) })
        {
            foreach (string forbidden in ForbiddenUnitTokens)
                Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("ru")]
    [InlineData("ja")]
    public void DetailTimestampConvertsUtcToLocalTimeAndIsNeverAmbiguous(string language)
    {
        Texts.SetLanguage(language);
        // Nov 12, 2026: classic M/d vs d/M ambiguity ("11/12/2026").
        DateTimeOffset utc = new(2026, 11, 12, 11, 30, 0, TimeSpan.Zero);
        DateTimeOffset shifted = utc.ToOffset(TimeSpan.FromHours(-5));
        DateTime local = utc.ToLocalTime().DateTime;

        string formattedUtc = TimestampText.Detail(utc);
        string formattedShifted = TimestampText.Detail(shifted);
        Assert.Equal(formattedUtc, formattedShifted);
        Assert.Equal(TimestampText.Detail(local, Texts.Culture), formattedUtc);
        Assert.DoesNotContain("11/12/2026", formattedUtc, StringComparison.Ordinal);
        Assert.DoesNotContain("12/11/2026", formattedUtc, StringComparison.Ordinal);
        Assert.DoesNotContain("/", formattedUtc, StringComparison.Ordinal);
        Assert.Contains(local.Minute.ToString("00", CultureInfo.InvariantCulture), formattedUtc);

        if (language == "ja")
        {
            Assert.Contains("2026年11月12日", formattedUtc);
        }
        else
        {
            string expectedMonth = Texts.Culture.DateTimeFormat.GetAbbreviatedMonthName(local.Month);
            Assert.Contains(expectedMonth, formattedUtc);
            Assert.Contains("2026", formattedUtc);
        }
    }

    [Fact]
    public void RepeatedDetailDatesBuildOnePatternAndStillUseTheCurrentCultureCalendarAndTime()
    {
        CultureInfo culture = new("en-US");
        culture.DateTimeFormat.LongDatePattern = "dddd, MMMM d, yyyy 'fixture'";
        culture.DateTimeFormat.ShortTimePattern = "HH:mm";
        DateTime date = new(2026, 11, 12, 14, 30, 45);
        using (var run = PerformanceDiagnostics.BeginRun("timestamp-detail-pattern", "", "", countEveryEvent: true))
        {
            for (int minute = 0; minute < 100; minute++)
            {
                DateTime value = date.AddMinutes(minute);
                Assert.Equal(value.ToString("MMM d, yyyy 'fixture', HH:mm", culture), TimestampText.Detail(value, culture));
            }
            Assert.Equal(3, Assert.Single(run.Snapshot().Events, item => item.Phase == "timestamp.pattern.build").Value);
        }

        culture.DateTimeFormat.ShortTimePattern = "h:mm tt";
        culture.DateTimeFormat.LongTimePattern = "HH:mm:ss";
        Assert.Equal(date.ToString("MMM d, yyyy 'fixture', h:mm tt", culture), TimestampText.Detail(date, culture));
        Assert.Equal(date.ToString("MMM d, yyyy 'fixture', HH:mm:ss", culture), TimestampText.Detail(date, culture, includeSeconds: true));
        culture.DateTimeFormat.LongDatePattern = "yyyy MMMM d, dddd";
        Assert.Equal(date.ToString("yyyy MMM d, h:mm tt", culture), TimestampText.Detail(date, culture));

        CultureInfo japanese = new("ja-JP");
        japanese.DateTimeFormat.LongDatePattern = "gg y MMMM d";
        string western = TimestampText.Detail(date, japanese);
        japanese.DateTimeFormat.Calendar = new JapaneseCalendar();
        japanese.DateTimeFormat.LongDatePattern = "gg y MMMM d";
        Assert.NotEqual(western, TimestampText.Detail(date, japanese));
        Assert.Equal(date.ToString("gg y MMM d " + japanese.DateTimeFormat.ShortTimePattern, japanese), TimestampText.Detail(date, japanese));

        DateTimeOffset instant = new(date, TimeSpan.Zero);
        Texts.SetLanguage("en");
        Assert.Equal("59 s ago", TimestampText.List(instant, instant.AddSeconds(59)));
        Assert.Equal("1 min ago", TimestampText.List(instant, instant.AddMinutes(1)));
        Assert.Equal("59 s ago", DisplayTime.List(instant, instant.AddSeconds(59)));
        Texts.SetLanguage("de");
        Assert.Equal("vor 1 Min.", DisplayTime.List(instant, instant.AddMinutes(1)));
    }

    [Fact]
    public void DisplayTimeReusesItsOwnDateAndMonthDayTransformations()
    {
        CultureInfo culture = new("en-US");
        culture.DateTimeFormat.LongDatePattern = culture.DateTimeFormat.MonthDayPattern = "dddd, MMMM d 'display fixture'";
        using var run = PerformanceDiagnostics.BeginRun("displaytime-pattern", "", "", countEveryEvent: true);
        for (int index = 0; index < 100; index++)
        {
            Assert.Equal("MMM d 'display fixture'", DisplayTime.DatePattern(culture));
            Assert.Equal("dddd, MMM d 'display fixture'", DisplayTime.MonthDayPattern(culture));
        }
        Assert.Equal(new long[] { 2, 1 }, run.Snapshot().Events.Where(item => item.Phase == "displaytime.pattern.build").Select(item => item.Value));
    }

    [Theory]
    [InlineData("de", "vor 2 Std.")]
    [InlineData("en", "2 h ago")]
    [InlineData("ru", "2 ч назад")]
    [InlineData("ja", "2時間前")]
    public void ListTimestampUsesRelativeUnder24HoursAndShortUnambiguousDateAbove(string language, string expectedRelative)
    {
        Texts.SetLanguage(language);
        DateTimeOffset now = new(2026, 11, 12, 15, 30, 0, TimeSpan.Zero);

        string recent = TimestampText.List(now.AddHours(-2), now);
        Assert.Equal(expectedRelative, recent);

        DateTimeOffset sameYear = new(2026, 3, 9, 8, 5, 0, TimeSpan.Zero);
        string sameYearText = TimestampText.List(sameYear, now);
        Assert.DoesNotContain("2026", sameYearText, StringComparison.Ordinal);
        Assert.DoesNotContain("/", sameYearText, StringComparison.Ordinal);

        DateTimeOffset priorYear = new(2025, 11, 12, 8, 5, 0, TimeSpan.Zero);
        string priorYearText = TimestampText.List(priorYear, now);
        Assert.Contains("2025", priorYearText, StringComparison.Ordinal);
        Assert.DoesNotContain("/", priorYearText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("ru")]
    [InlineData("ja")]
    public void ProductTimestampCallersUseLocalTimeAndUnambiguousFormats(string language) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage(language);

        DateTimeOffset sampleUtc = new(2026, 11, 12, 11, 30, 0, TimeSpan.Zero);
        string expectedDetail = TimestampText.Detail(sampleUtc);

        // ArchiveThreadRow.LastCapture
        ArchiveThreadRow archiveRow = new(new ArchiveThreadSummary(
            new ResourceId("synthetic", "b", "1"), "", "", "",
            ThreadSourceState.Active, true, sampleUtc, sampleUtc, 1, 0));
        Assert.Equal(expectedDetail, archiveRow.LastCapture);

        // SessionFeedback.TimeLabel
        SessionFeedback feedback = new(1, sampleUtc, FeedbackCategory.Warning, "op", "ctx", "summary", null, 1);
        Assert.Equal(expectedDetail, feedback.TimeLabel);

        // PostFilterDialogModel.PostLabel
        HiddenPost hidden = new(new ResourceId("synthetic", "b", "1"), "99", false, sampleUtc);
        string postLabel = PostFilterDialogModel.PostLabel(hidden);
        Assert.Contains(TimestampText.List(sampleUtc), postLabel);
        Assert.DoesNotContain("11/12/2026", postLabel, StringComparison.Ordinal);

        // ArchivePage.AppliedFilterLabels date range chips
        ArchiveSearchSpec dateSpec = new(dateRange: new ArchiveDateRange(new DateOnly(2026, 11, 12), new DateOnly(2026, 12, 4), "UTC"));
        string dateChip = Assert.Single(ArchivePage.AppliedFilterLabels(dateSpec)).Label;
        Assert.Contains(TimestampText.Date(new DateOnly(2026, 11, 12)), dateChip);
        Assert.Contains(TimestampText.Date(new DateOnly(2026, 12, 4)), dateChip);
        Assert.DoesNotContain("11/12/2026", dateChip, StringComparison.Ordinal);

        // MediaPage.Panel posted fact converts UTC to local time unambiguously
        Assert.Equal(expectedDetail, MediaPage.SourcePostedFact(sampleUtc));
        Assert.Null(MediaPage.SourcePostedFact(null));

        // BooruWorkbenchView.List compact list row vs tooltip detail
        BooruPostView booruPost = BooruPostView.From(new BooruPost(
            new BooruPostId("danbooru", "42"),
            BooruFieldPresence.Rating | BooruFieldPresence.Score | BooruFieldPresence.FavoriteCount | BooruFieldPresence.CreatedAt,
            CreatedAt: sampleUtc, Rating: BooruRating.General, Score: 10, FavoriteCount: 5));
        TextBlock listFacts = BooruWorkbenchView.CreateListFacts(booruPost);
        Assert.Contains(TimestampText.List(sampleUtc), listFacts.Text);
        Assert.DoesNotContain("11/12/2026", listFacts.Text, StringComparison.Ordinal);
        string? tooltip = ToolTip.GetTip(listFacts) as string;
        Assert.NotNull(tooltip);
        Assert.Contains(expectedDetail, tooltip);

        // GalleryViewer.AddFileFacts converts UTC/offset PostedAt to local time and uses TimestampText.Detail
        DateTimeOffset shifted = sampleUtc.ToOffset(TimeSpan.FromHours(-5));
        MediaAssetReference asset = new("a1", "m1", "original", "pic.jpg", "/tmp/pic.jpg", 1024, "abcd",
            "https://example.invalid/pic.jpg", "pic.jpg", true);
        MediaAssetSnapshot manifest = new("/tmp", MediaManifestStatus.Available, 1, "gen1", [asset]);
        CapturedPost post = new("100", 1, PostFieldPresence.PostedAt, PostedAt: shifted);
        GalleryEntry galleryEntry = new(new GalleryAssetKey(new ResourceId("synthetic", "b", "1"), "/tmp", "a1"),
            manifest, asset, post, null, false, false);
        StackPanel galleryPanel = new();
        GalleryViewer.AddFileFacts(galleryPanel, galleryEntry);
        MediaFactGrid galleryFacts = Assert.IsType<MediaFactGrid>(Assert.Single(galleryPanel.Children));
        Assert.Contains(galleryFacts.Children.OfType<SelectableTextBlock>(), block => block.Text == expectedDetail);
        Assert.DoesNotContain(galleryFacts.Children.OfType<SelectableTextBlock>(),
            block => block.Text?.Contains("11/12/2026", StringComparison.Ordinal) == true);

        // Watcher messages use the compact form. Media details and diagnostics use the full timestamp.
        Assert.Equal(DisplayTime.Compact(sampleUtc), BooruText.Time(shifted));
        Assert.DoesNotContain("11/12/2026", BooruText.Time(shifted), StringComparison.Ordinal);
        string findingText = BooruMediaDetailsDialog.FindingText(new BooruMediaFinding(
            BooruFindingKind.Search, null, "cat", sampleUtc, BooruMediaWatcherStatus.NotWatcher, null));
        Assert.Contains(expectedDetail, findingText);
        Assert.DoesNotContain("11/12/2026", findingText, StringComparison.Ordinal);

        FailureInfo failure = new(FailureKind.Http, "retry", HttpStatusCode.TooManyRequests) { RetryAt = sampleUtc };
        string headline = DiagnosticFailurePresentation.Headline(failure, DiagnosticOperation.Thread);
        Assert.Contains(expectedDetail, headline);
        Assert.DoesNotContain("11/12/2026", headline, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(1536L, "1,5 KiB", "3 KiB")]
    [InlineData(1572864L, "1,5 MiB", "3 MiB")]
    [InlineData(1610612736L, "1,5 GiB", "3 GiB")]
    public void InterruptedTransfersDialogUsesTextsCultureForDatesAndSizes(long bytes, string rowSize, string totalSize) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Texts.SetLanguage("de");

            DateTimeOffset importedUtc = new(2026, 11, 12, 11, 30, 0, TimeSpan.Zero);
            InterruptedNativeMediaOperation op = new(false, Guid.NewGuid(), "sha256", new ResourceId("s", "b", "1"),
                NativeMediaImportOperationState.Prepared, importedUtc, bytes);
            InterruptedTransfersDialog dialog = new([op, op with { Merge = true, OperationId = Guid.NewGuid() }]);
            try
            {
                dialog.Show();
                dialog.UpdateLayout();
                StackPanel rows = Assert.Single(dialog.GetVisualDescendants().OfType<StackPanel>(),
                    panel => panel.Name == "InterruptedTransfersRows");
                Assert.Equal(2, rows.Children.Count);
                foreach (Control child in rows.Children)
                {
                    TextBlock row = Assert.Single(child.GetVisualDescendants().OfType<TextBlock>());
                    Assert.Contains(TimestampText.Detail(importedUtc, CultureInfo.GetCultureInfo("de")), row.Text);
                    Assert.DoesNotContain("11/12/2026", row.Text, StringComparison.Ordinal);
                    Assert.Contains(rowSize, row.Text);
                    Assert.Equal(row.Text, AutomationProperties.GetName(row));
                }

                Button discard = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "InterruptedTransfersDiscard");
                Border confirmPanel = Assert.Single(dialog.GetVisualDescendants().OfType<Border>(),
                    border => border.Name == "InterruptedTransfersConfirmPanel");
                TextBlock confirmText = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Name == "InterruptedTransfersConfirmText");
                Button confirmDiscard = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "InterruptedTransfersConfirmDiscard");
                Assert.False(confirmPanel.IsVisible);
                Assert.False(confirmDiscard.IsEffectivelyVisible);

                discard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.UpdateLayout();
                string confirmation = $"Unterbrochene Operationen (2) verwerfen und {totalSize} löschen?";
                Assert.False(discard.IsEnabled);
                Assert.False(discard.IsEffectivelyVisible);
                Assert.Equal(Texts.T("transfer.interrupted.discard"), discard.Content);
                Assert.True(confirmPanel.IsVisible);
                Assert.Equal(confirmation, confirmText.Text);
                Assert.True(confirmDiscard.IsEffectivelyVisible);
                Assert.Equal("Verwerfen", confirmDiscard.Content);
                Assert.Equal("Verwerfen", AutomationProperties.GetName(confirmDiscard));
                Assert.False(dialog.Decision.IsCompleted);
            }
            finally { dialog.Close(); }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    });
}
