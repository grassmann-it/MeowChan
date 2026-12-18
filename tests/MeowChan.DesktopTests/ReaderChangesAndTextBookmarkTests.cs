using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Archive;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ReaderChangesAndTextBookmarkTests
{
    [Fact]
    public void ComparesObservedTextAndSeparatesBackfilledPostFromChanges()
    {
        ResourceId id = new("4chan", "g", "100");
        ArchivedThreadView View(long revision, params CapturedPost[] posts)
            => new(new(id, "", "", "", ThreadSourceState.Active, true, default, null, posts.Length, revision), posts);

        ArchivedThreadView baseline = View(10,
            new("100", 0, PostFieldPresence.Html, Html: "<p>before</p>"),
            new("102", 1, PostFieldPresence.Html, Html: "<b>same</b>"),
            new("103", 2, PostFieldPresence.None),
            new("104", 3, PostFieldPresence.Html, Html: "retained"),
            new("105", 4, PostFieldPresence.Subject, Subject: "previous title"),
            new("106", 5, PostFieldPresence.Html, Html: "was deleted"));

        ArchivedThreadView updated = View(11,
            new("100", 0, PostFieldPresence.Html, Html: "<p>after</p>"),
            new("101", 1, PostFieldPresence.Html, Html: "backfill"),
            new("102", 2, PostFieldPresence.Html, Html: "<i>same</i>"),
            new("103", 3, PostFieldPresence.Html, Html: "learned"),
            ArchiveCaptureMerge.MergePost(baseline.Posts[3], new("104", 4, PostFieldPresence.Author, Author: "someone")),
            new("105", 5, PostFieldPresence.Subject),
            new("106", 6, PostFieldPresence.IsDeleted | PostFieldPresence.Html, IsDeleted: true));

        Assert.Equal(new[]
        {
            new ReaderPostChange("100", false, ReaderChangedText.Body),
            new ReaderPostChange("101", true),
            new ReaderPostChange("105", false, ReaderChangedText.Subject)
        }, ReaderThreadChanges.Compare(baseline, updated));
        Assert.Equal("101", ReaderThreadChanges.NewPostForRefresh(baseline, updated, latest: false, out int firstLookups));
        Assert.Equal("101", ReaderThreadChanges.NewPostForRefresh(baseline, updated, latest: true, out int lastLookups));
        Assert.Equal(2, firstLookups);
        Assert.Equal(updated.PostCount, lastLookups);
        Assert.Empty(ReaderThreadChanges.Compare(updated, baseline));
        Assert.Empty(ReaderThreadChanges.Compare(baseline, baseline));
        Assert.Equal(new ReaderPostChange("100", false, ReaderChangedText.Body),
            Assert.Single(ReaderThreadChanges.Compare(baseline, View(12, updated.Posts[0]))));
    }

    [Fact]
    public void DisplayAnnotationsDoNotEnterTheFingerprintAndSpoilersCannotBeAnchored()
    {
        const string body = "Here >>1 then 🙂.";
        ReaderBodyDocument display = new("Here >>1 (OP) then 🙂.",
        [
            new(ReaderBodySegmentKind.Text, 0, 5),
            new(ReaderBodySegmentKind.Quote, 5, 3),
            new(ReaderBodySegmentKind.QuoteMarker, 8, 5),
            new(ReaderBodySegmentKind.Text, 13, 9)
        ], false);

        Assert.Equal((5, 8), ReaderBookmarkText.SourceRange(display, 5, 18));
        Assert.Null(ReaderBookmarkText.SourceRange(display, 8, 13));
        PostBookmarkTextAnchor anchor = PostBookmarkTextAnchor.Create(body, 5, 13)!;
        Assert.Equal(5, anchor.Locate(body));
        Assert.Equal(new[] { (5, 3), (13, 5) }, ReaderBookmarkText.DisplayRanges(display, 5, 8));

        ReaderBodyDocument hidden = display with
        {
            Segments = display.Segments.Select(segment => segment.Start == 13
                ? segment with { Style = ArchiveTextStyle.Spoiler } : segment).ToArray()
        };
        Assert.Null(ReaderBookmarkText.SourceRange(hidden, 5, 18));
        Assert.Empty(ReaderBookmarkText.DisplayRanges(hidden, 5, 8));
    }

    [Fact]
    public void TryDismissOverlayClosesReaderChangesDialogWithoutRunningExportClose() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        ResourceId threadId = new("fixture", "g", "100");
        CapturedPost[] posts =
        [
            new("100", 0, PostFieldPresence.All, Html: "<p>before</p>"),
            new("101", 1, PostFieldPresence.All, Html: "<p>reply</p>")
        ];
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease))
            await catalog.CaptureAsync(new(threadId, "https://offline.invalid/g/thread/100", "Changes",
                ThreadSourceState.Active, DateTimeOffset.UnixEpoch, profile.Path, posts));

        ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask, _ => { })
        {
            IsAvailable = true
        };
        Window owner = new() { Width = 1440, Height = 840, Content = page };
        Task? reviewTask = null;
        try
        {
            owner.Show();
            owner.PlatformImpl!.Activated?.Invoke();
            await page.LoadThreadAsync(threadId);
            Dispatcher.UIThread.RunJobs();
            owner.UpdateLayout();

            FieldInfo exportRequestField = typeof(ArchivePage).GetField("_exportRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo exportClosedField = typeof(ArchivePage).GetField("_exportClosed", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo dialogField = typeof(ArchivePage).GetField("_readerChangesDialog", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo reviewMethod = typeof(ArchivePage).GetMethod("ReviewReaderChangesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

            int exportClosedCalls = 0;
            exportClosedField.SetValue(page, new Action(() => exportClosedCalls++));
            int exportRequestBefore = (int)exportRequestField.GetValue(page)!;

            reviewTask = (Task)reviewMethod.Invoke(page, null)!;
            await BooruTestSupport.WaitAsync(() => dialogField.GetValue(page) is Window { IsVisible: true },
                "the reader changes dialog to open");
            Window dialog = Assert.IsType<Window>(dialogField.GetValue(page));
            Assert.True(page.IsReaderDialogOpen);

            Assert.True(page.TryDismissOverlay());
            Assert.Equal(exportRequestBefore, (int)exportRequestField.GetValue(page)!);
            Assert.Equal(0, exportClosedCalls);

            await reviewTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            reviewTask = null;
            Assert.False(dialog.IsVisible);
            Assert.Null(dialogField.GetValue(page));
            Assert.False(page.IsReaderDialogOpen);
        }
        finally
        {
            page.EndLifetime();
            if (reviewTask != null) await reviewTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            owner.Close();
        }
    });
}
