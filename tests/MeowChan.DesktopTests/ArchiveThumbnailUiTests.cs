using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ArchiveThumbnailUiTests : IDisposable
{
    private const string ThreadUrl = "https://2ch.su/media/res/471209.html";
    private static readonly ResourceId ThreadId = new("2ch", "media", "471209");
    private static readonly DateTimeOffset End = new(2026, 12, 5, 16, 0, 0, TimeSpan.Zero);

    private static readonly string[] ArchiveThumbnailKeys =
    [
        "settings.downloads.archiveThumbnails",
        "settings.downloads.archiveThumbnailsHint",
        "archive.thumbnailsOnly",
        "archive.someThumbnailsOnly",
        "media.badge.preview",
        "media.badge.previewOnly",
        "media.provenance.previewOnly",
        "work.archivedOriginalMissing",
        "work.guidance.archivedOriginalMissing",
        "diagnostics.observed.archivedOriginalMissing",
        "diagnostics.archivedOriginalMissingSummary"
    ];

    public ArchiveThumbnailUiTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Theory]
    [InlineData("en", "Archived thread – only thumbnails available")]
    [InlineData("de", "Archivierter Thread – nur Vorschaubilder verfügbar")]
    public void ArchivedThumbnailsOnlyNoticeIsSubtleAndNotAnError(string language, string expectedNotice)
    {
        Texts.SetLanguage(language);
        MediaWork[] media =
        [
            OriginalMissing("471209-0"),
            PreviewSaved("471209-0"),
            OriginalMissing("471209-1"),
            PreviewSaved("471209-1")
        ];
        ThreadWorkSnapshot work = new(ThreadUrl, WorkIntent.Completed, ThreadSourceStateValue.Archived, End, false, media);

        WorkStatusPresentation status = WorkStatusFormatter.Format(work);
        Assert.Equal(WorkStatusSeverity.Normal, status.Severity);
        Assert.Equal(100, status.Completion);
        Assert.Empty(status.IssueDetails);
        Assert.Contains(expectedNotice, status.ContextDetails, StringComparison.Ordinal);
        Assert.Contains(expectedNotice, status.Details, StringComparison.Ordinal);
        Assert.Contains(expectedNotice, status.Progress, StringComparison.Ordinal);

        ThreadSnapshot snapshot = new(ThreadId, ThreadUrl, "Archived thread", "/media/2ch/media/471209",
            ThreadActivity.Finished, ThreadSourceState.Archived, null, 2, 2,
            new Dictionary<string, FailureInfo>(), null, new DownloadCounts(0, 0)) { Work = work };
        using ThreadRow row = new(new DesktopThreadEntry(1, snapshot, "2ch", "media"));
        Assert.Equal(WorkStatusSeverity.Normal, row.WorkSeverity);
        Assert.False(row.HasBlockingError);
        Assert.Equal(0, row.MediaErrorCount);
        Assert.Equal(2, row.SelectedMedia);
        Assert.Equal(2, row.CompletedMedia);
        Assert.Contains(expectedNotice, row.ContextDetails, StringComparison.Ordinal);
        Assert.Contains(expectedNotice, row.StatusDetails, StringComparison.Ordinal);

        // No diagnostic problem rows when previews cover all archived missing originals.
        DesktopSessionView view = new([new DesktopThreadEntry(1, snapshot, "2ch", "media")], [], [], DesktopSessionState.Ready, null);
        Assert.Empty(DiagnosticsSnapshot.From(view).Entries);
    }

    [Theory]
    [InlineData("en", "Original no longer available in archive")]
    [InlineData("de", "Original im Archiv nicht mehr verfügbar")]
    public void UncoveredArchived404ShowsPermanentNoticeWithoutTwelveHourDeadline(string language, string expectedCause)
    {
        Texts.SetLanguage(language);
        MediaWork[] media = [OriginalMissing("471209-0"), OriginalMissing("471209-1"), OriginalMissing("471209-2")];
        ThreadWorkSnapshot work = new(ThreadUrl, WorkIntent.Completed, ThreadSourceStateValue.Archived, End, false, media);

        WorkStatusPresentation status = WorkStatusFormatter.Format(work);
        Assert.Contains(expectedCause, status.Progress, StringComparison.Ordinal);
        Assert.Equal(Texts.T("work.guidance.archivedOriginalMissing"), status.ActionGuidance);
        Assert.DoesNotContain(Texts.T("work.deadline", TimestampText.Detail(End.AddHours(12))), status.Details, StringComparison.Ordinal);

        // Bundled into one summary in diagnostics instead of repeating one media-item block per missing file.
        string diagWork = DiagnosticFailurePresentation.FormatWork(work, status.Details);
        Assert.Contains(Texts.T("diagnostics.observed.archivedOriginalMissing"), diagWork, StringComparison.Ordinal);
        Assert.Contains(Texts.T("diagnostics.archivedOriginalMissingSummary", 3), diagWork, StringComparison.Ordinal);
        Assert.DoesNotContain(Texts.T("diagnostics.observed.mediaItem") + ": 471209-0.jpg", diagWork, StringComparison.Ordinal);
    }

    [Fact]
    public void TwentyArchived404MediaFailuresBundleIntoOneDiagnosticEntry()
    {
        Dictionary<string, FailureInfo> failures = new(StringComparer.Ordinal);
        for (int i = 0; i < 20; i++)
            failures[$"471209-{i}"] = new FailureInfo(FailureKind.Http, "HTTP 404", HttpStatusCode.NotFound);

        ThreadSnapshot snapshot = new(ThreadId, ThreadUrl, "Archived thread", "/media/2ch/media/471209",
            ThreadActivity.Error, ThreadSourceState.Archived, null, 20, 0, failures, null, new DownloadCounts(0, 0));
        DesktopSessionView view = new([new DesktopThreadEntry(42, snapshot, "2ch", "media")], [], [], DesktopSessionState.Ready, null);

        DiagnosticEntry entry = Assert.Single(DiagnosticsSnapshot.From(view).Entries);
        Assert.Equal("thread:42:media:archived-404", entry.Key);
        Assert.Equal(Texts.T("diagnostics.archivedOriginalMissingSummary", 20), entry.Summary);
        Assert.Contains(Texts.T("diagnostics.observed.archivedOriginalMissing"), entry.Details, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "Archived thread – only thumbnails available", "Archived thread – some originals available as thumbnails only")]
    [InlineData("de", "Archivierter Thread – nur Vorschaubilder verfügbar", "Archivierter Thread – einige Originale nur als Vorschaubild verfügbar")]
    public void ReaderNoticeHandlesAllPreviewMixedOriginalOnlyAndActiveThreads(string language, string allPreview, string mixed)
    {
        Texts.SetLanguage(language);
        MediaAssetReference preview = Asset("p1", ArchivePreviewMedia.Variant, "/media/471209-0~preview.jpg", previewOnly: true);
        MediaAssetReference original = Asset("o1", "original", "/media/471209-1.jpg", previewOnly: false);

        Assert.Equal(allPreview, ArchivePage.FormatArchiveThumbnailsNotice(ThreadSourceState.Archived, [preview]));
        Assert.Equal(mixed, ArchivePage.FormatArchiveThumbnailsNotice(ThreadSourceState.Archived, [preview, original]));
        Assert.Null(ArchivePage.FormatArchiveThumbnailsNotice(ThreadSourceState.Archived, [original]));
        Assert.Null(ArchivePage.FormatArchiveThumbnailsNotice(ThreadSourceState.Active, [preview]));
    }

    [Theory]
    [InlineData("en", "Preview", "Preview only", "Preview only – original no longer available in archive")]
    [InlineData("de", "Vorschau", "Nur Vorschau", "Nur Vorschau – Original im Archiv nicht mehr verfügbar")]
    public void PreviewBadgeAndProvenanceMarkPreviewOnlyAssetsAndNeverShowFakeVideoPlayMark(
        string language, string expectedBadge, string expectedSpoken, string expectedProvenance)
    {
        Texts.SetLanguage(language);
        MediaBadgeState direct = new(Kind: MediaBadgeKind.Image, PreviewOnly: true);
        MediaBadge badge = Assert.Single(MediaBadgeModel.Resolve(direct, MediaBadgeOptions.Everything));
        Assert.Equal(MediaBadgeId.Preview, badge.Id);
        Assert.Equal(MediaBadgeCorner.BottomLeft, badge.Corner);
        Assert.Equal(2, badge.Priority);
        Assert.Null(badge.Icon);
        Assert.Equal(expectedBadge, badge.Label);
        Assert.Equal(expectedSpoken, MediaBadgeText.Describe(direct));

        // Archive asset row & attachment row for an .mp4 whose saved file is a preview JPEG.
        MediaAssetReference previewAsset = Asset("p-mp4", ArchivePreviewMedia.Variant, "/media/471209-1~preview.jpg",
            previewOnly: true, originalFileName: "clip.mp4");
        MediaAssetSnapshot manifest = new("/media", MediaManifestStatus.Available, 2, "g1", [previewAsset]);
        ArchiveAssetRow assetRow = new(manifest, previewAsset);
        MediaBadgeState assetState = ArchiveMediaBadges.ForAsset(assetRow, duration: TimeSpan.FromSeconds(12));
        Assert.True(assetState.PreviewOnly);
        Assert.Equal(MediaBadgeKind.Image, assetState.Kind);
        Assert.Null(assetState.Duration);

        CapturedAttachment attachment = new(1, "471209-1", "original", "https://2ch.su/media/arch/2022-09-23/src/471209/1.mp4",
            "clip.mp4", "/media/471209-1.mp4", null, null, false);
        ArchiveAttachmentRow attachmentRow = new(attachment) { IsPreviewOnly = true };
        MediaBadgeState attachmentState = ArchiveMediaBadges.ForAttachment(attachmentRow, duration: TimeSpan.FromSeconds(12));
        Assert.True(attachmentState.PreviewOnly);
        Assert.Equal(MediaBadgeKind.Image, attachmentState.Kind);
        Assert.Null(attachmentState.Duration);

        // Media library badge for a GIF/video preview stays Image with PreviewOnly = true.
        MediaLibraryEntry entry = new(ThreadId, "Archived", 1, End, End, "471209", 0, End, 1, null,
            "/media", "p-gif", new string('a', 64), 123, "471209-1", ArchivePreviewMedia.Variant, "legacy.gif",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        Assert.True(entry.IsPreviewOnly);
        MediaLibraryTileRow tileRow = new(new MediaLibraryTile(entry, [entry]), 0);
        MediaBadgeState tileState = MediaLibraryBadges.ForRow(tileRow, queued: false);
        Assert.True(tileState.PreviewOnly);
        Assert.Equal(MediaBadgeKind.Image, tileState.Kind);

        Assert.Equal(expectedProvenance, MediaProvenanceText.Summary(null, previewAsset));
        Assert.Equal(expectedProvenance, MediaProvenanceText.Summary(null, previewOnly: true));
    }

    [Fact]
    public void ArchiveThumbnailsSettingDefaultsToOnAndRoundTripsEverywhere()
    {
        Config defaults = new();
        Assert.True(defaults.SaveArchiveThumbnailsWhenOriginalMissing);

        Config disabled = new() { SaveArchiveThumbnailsWhenOriginalMissing = false };
        Assert.False(disabled.Clone().SaveArchiveThumbnailsWhenOriginalMissing);

        Config copied = new();
        copied.CopyFrom(disabled);
        Assert.False(copied.SaveArchiveThumbnailsWhenOriginalMissing);

        Config settingsCopied = new();
        settingsCopied.CopySettingsFieldsFrom(disabled);
        Assert.False(settingsCopied.SaveArchiveThumbnailsWhenOriginalMissing);

        JsonObject exported = SettingsTransfer.Export(disabled, "1.2.0");
        Assert.False(exported[nameof(Config.SaveArchiveThumbnailsWhenOriginalMissing)]!.GetValue<bool>());
        Config restored = JsonSerializer.Deserialize(exported.ToJsonString(), ConfigJsonContext.Default.Config)!;
        Assert.False(restored.SaveArchiveThumbnailsWhenOriginalMissing);

        using TempDirectory profile = new();
        disabled.SaveConfig(profile.Path);
        Assert.False(Config.LoadConfig(profile.Path).SaveArchiveThumbnailsWhenOriginalMissing);
    }

    [Fact]
    public void AllTwelveLanguagesProvideOwnTranslationsForEveryArchiveThumbnailKey()
    {
        foreach (string key in ArchiveThumbnailKeys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), "Missing EN: " + key);
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), "Missing DE: " + key);
            Assert.NotEqual(en, de);
        }

        foreach (string code in Texts.BundledPackCodes())
        {
            Texts.SetLanguage(code);
            Assert.Empty(Texts.Warnings);
            foreach (string key in ArchiveThumbnailKeys)
            {
                string? own = Texts.Own(key);
                Assert.False(string.IsNullOrWhiteSpace(own), $"{code} missing {key}");
                Assert.NotEqual(BuiltInCatalog.English[key], own);
            }
            string formatted = Texts.T("diagnostics.archivedOriginalMissingSummary", 7);
            Assert.Contains("7", formatted, StringComparison.Ordinal);
        }
    }

    private static MediaWork OriginalMissing(string id) => new()
    {
        ResourceUrl = ThreadUrl,
        Generation = 1,
        MediaIdentifier = id,
        Variant = "original",
        DestinationPath = $"/media/2ch/media/471209/{id}.jpg",
        TargetVolume = "vol",
        DownloadUrl = $"https://2ch.su/media/arch/2022-09-23/src/471209/{id}.jpg",
        ThumbnailUrl = $"https://2ch.su/media/arch/2022-09-23/thumb/471209/{id}s.jpg",
        OriginalFileName = $"{id}.jpg",
        Status = MediaWorkStatus.Expired,
        HttpStatus = 404,
        FailureReason = MediaWorkFailureReason.ArchivedOriginalMissing,
        Attempts = 1
    };

    private static MediaWork PreviewSaved(string id) => new()
    {
        ResourceUrl = ThreadUrl,
        Generation = 1,
        MediaIdentifier = id,
        Variant = ArchivePreviewMedia.Variant,
        DestinationPath = $"/media/2ch/media/471209/{id}~preview.jpg",
        TargetVolume = "vol",
        DownloadUrl = $"https://2ch.su/media/arch/2022-09-23/thumb/471209/{id}s.jpg",
        PreviewOnly = true,
        Status = MediaWorkStatus.Succeeded,
        Attempts = 1
    };

    private static MediaAssetReference Asset(string assetId, string variant, string path, bool previewOnly, string? originalFileName = null) =>
        new(assetId, "471209-0", variant, Path.GetFileName(path), path, 1024, new string('a', 64),
            "https://2ch.su/media/arch/2022-09-23/thumb/471209/1s.jpg", originalFileName, IsCurrent: true)
        {
            PreviewOnly = previewOnly
        };
}
