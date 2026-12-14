using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

// Saved-media tiles route videos to the reader's local poster and everything
// else to the image decoder; the original name wins over the stored path.
[Collection("Avalonia global state")]
public sealed class ArchiveMediaTilePreviewTests
{
    [Fact]
    public void ThreadStripWithoutAQueuedDecodeDoesNotClaimItIsLoading() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchiveAttachmentView tile = new(threadStripPreview: true)
        {
            DataContext = new ArchiveAttachmentRow(new MeowChan.Archive.CapturedAttachment(0, "id", OriginalFileName: "still.jpg")) { Compact = true }
        };
        Window window = new() { Content = new ScrollViewer { Content = tile }, Width = 300, Height = 240 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Assert.NotEqual(Texts.T("archive.loadingThumbnail"), tile.PreviewStatus);
        }
        finally { window.Close(); }
    });

    private static ArchiveAssetRow Row(string? original, string storedFile)
    {
        string directory = Path.Combine(Path.GetTempPath(), "saved-media-tile-fixture");
        string sha = new('a', 64);
        var asset = new MediaAssetReference("asset-" + storedFile, storedFile, "original", storedFile, Path.Combine(directory, storedFile),
            3, sha, "https://offline.invalid/" + storedFile, OriginalFileName: original, IsCurrent: true);
        var snapshot = new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 3, "fixture", [asset]);
        return new ArchiveAssetRow(snapshot, asset);
    }

    [Theory]
    [InlineData("clip.webm", "0d614e68.webm", true)]
    [InlineData("clip.mp4", "stored.bin", true)]
    [InlineData("still.png", "still.png", false)]
    [InlineData("animation.gif", "animation.gif", false)]
    [InlineData(null, "creep_209717.webm", true)]
    public void VideosUseThePosterAndOtherFilesTheImageDecoder(string? original, string stored, bool poster) =>
        Assert.Equal(poster, ArchiveMediaTileView.UsesVideoPoster(Row(original, stored)));

    [Fact]
    public void StoredThumbnailForAVideoDecodesAsAnImageInBothArchiveViews() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string name = "clip~preview.png";
        byte[] png = MeowChan.Tests.Shared.BooruUiFixtures.Png(1);
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, name), png);
        var document = new { Version = 1, Entries = new Dictionary<string, object> { [name] = new
        {
            MediaIdentifier = "clip", SourceUrl = "https://offline.invalid/preview.png", FileName = name,
            OriginalFileName = "clip.webm", Variant = ArchivePreviewMedia.Variant, PreviewOnly = true,
            Length = png.Length, Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)),
            Md5 = Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(png))
        } } };
        await File.WriteAllTextAsync(Path.Combine(temp.Path, ".meowchan-manifest.json"),
            System.Text.Json.JsonSerializer.Serialize(document));
        MediaAssetSnapshot manifest = (await MediaAssetReader.OpenAsync(temp.Path)).ForProfile(temp.Path);
        ArchiveAssetRow preview = new(manifest, Assert.Single(manifest.GetPage()));
        Assert.True(preview.Asset.PreviewOnly);
        Assert.Equal("archive.tilePreviewUnavailable", ArchiveMediaTileView.UnavailableKey(preview));
        Assert.Equal(string.Empty, ArchiveMediaTileView.KindLabel(preview));
        Assert.EndsWith("@160x120", ArchiveListThumbnails.CacheKey(preview));
        using var tile = await ArchiveMediaTileView.DecodeAsync(preview, CancellationToken.None, temp.Path);
        Assert.NotNull(tile);
        var list = await ArchiveListThumbnails.LoadAsync(preview, temp.Path, CancellationToken.None);
        Assert.NotNull(list);
        try { Assert.Equal(tile.PixelSize, list.PixelSize); }
        finally { MediaTileThumbnails.Release(list); }
    });

    // The tile has no path line, so its fallback must not point at one (UX103 tile text).
    [Theory]
    [InlineData("clip.webm", "0d614e68.webm", "archive.tileVideoPosterUnavailable")]
    [InlineData("notes.pdf", "notes.pdf", "archive.tilePreviewUnavailable")]
    public void MissingTilePreviewNamesOnlyWhatIsMissing(string? original, string stored, string key) =>
        Assert.Equal(key, ArchiveMediaTileView.UnavailableKey(Row(original, stored)));
}

[Collection("Localization")]
public sealed class ArchiveMediaTileTextTests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public ArchiveMediaTileTextTests() => Texts.Initialize();

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("fr"), InlineData("ru")]
    public void TileFallbacksAreTranslatedAndDoNotMentionAPathBelow(string language)
    {
        Texts.SetLanguage(language);
        string path = Texts.T("archive.previewUnavailable");
        foreach (string key in new[] { "archive.tileVideoPosterUnavailable", "archive.tilePreviewUnavailable" })
        {
            string text = Texts.T(key);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual(key, text);
            Assert.NotEqual(path, text);
        }
        if (language != "en")
        {
            Texts.SetLanguage("en");
            string english = Texts.T("archive.tileVideoPosterUnavailable");
            Texts.SetLanguage(language);
            Assert.NotEqual(english, Texts.T("archive.tileVideoPosterUnavailable"));
        }
    }

    private static ArchiveAssetRow RowIn(string directory, string storedFile, string? original = null)
    {
        string sha = new('a', 64);
        MediaAssetReference asset = new("asset-" + storedFile, storedFile, "original", storedFile, Path.Combine(directory, storedFile),
            3, sha, "https://offline.invalid/" + storedFile, OriginalFileName: original ?? storedFile, IsCurrent: true);
        MediaAssetSnapshot snapshot = new(directory, MediaManifestStatus.Available, 3, "fixture", [asset]);
        return new ArchiveAssetRow(snapshot, asset);
    }

    [Fact]
    public void FailureKeyMapsMissingAccessTooLargeInvalidImageAndFallback()
    {
        Texts.SetLanguage("en");
        string directory = Path.Combine(Path.GetTempPath(), "archive-tile-failure-key");
        ArchiveAssetRow image = RowIn(directory, "still.png");
        ArchiveAssetRow video = RowIn(directory, "clip.webm");

        Assert.Equal("media.badge.missing", ArchiveMediaTileView.FailureKey(image, new FileNotFoundException("missing", image.Asset.Path)));
        Assert.Equal("media.badge.missing", ArchiveMediaTileView.FailureKey(image, new DirectoryNotFoundException("missing dir")));
        Assert.Equal("media.badge.missing", ArchiveMediaTileView.FailureKey(image, new AggregateException(new InvalidOperationException("wrapped", new FileNotFoundException("missing")))));
        Assert.Equal("error.cause.access", ArchiveMediaTileView.FailureKey(image, new UnauthorizedAccessException("denied")));
        Assert.Equal("error.cause.access", ArchiveMediaTileView.FailureKey(image, new IOException("wrapped", new UnauthorizedAccessException("denied"))));
        Assert.Equal("archive.tooLarge", ArchiveMediaTileView.FailureKey(image, new GalleryPreviewTooLargeException()));
        Assert.Equal("archive.tooLarge", ArchiveMediaTileView.FailureKey(image, new InvalidDataException(Texts.T("archive.tooLarge"))));
        Assert.Equal("archive.tooLarge", ArchiveMediaTileView.FailureKey(image, new InvalidDataException(Texts.T("gallery.image.error.pixelLimit"))));
        Assert.Equal("archive.invalidImage", ArchiveMediaTileView.FailureKey(image, new InvalidDataException("corrupt bytes at " + image.Asset.Path)));
        Assert.Equal("archive.previewLoadFailed", ArchiveMediaTileView.FailureKey(video, new InvalidDataException("corrupt video at " + video.Asset.Path)));
        Assert.Equal("archive.previewLoadFailed", ArchiveMediaTileView.FailureKey(image, new IOException("disk read error at " + image.Asset.Path)));
        Assert.Equal("archive.previewLoadFailed", ArchiveMediaTileView.FailureKey(image, new NotSupportedException("unsupported codec")));
    }

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("es"), InlineData("fr"), InlineData("ru"),
     InlineData("zh-Hans"), InlineData("ja"), InlineData("ko"), InlineData("pt-BR"),
     InlineData("cs"), InlineData("it"), InlineData("pl")]
    public void TileFailureTextsAreTranslatedInEveryLanguage(string language)
    {
        string[] keys = ["media.badge.missing", "error.cause.access", "archive.tooLarge", "archive.invalidImage", "archive.previewLoadFailed"];
        foreach (string key in keys)
        {
            Texts.SetLanguage(language);
            string text = Texts.T(key);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual(key, text);
            if (language != "en")
            {
                Texts.SetLanguage("en");
                string english = Texts.T(key);
                Texts.SetLanguage(language);
                Assert.NotEqual(english, text);
            }
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void ReplacingSavedPngWithSameLengthPngShowsPreviewLoadFailureWithoutMissingBadge(string language) =>
        BooruComponentDispatcher.Run(async () =>
        {
            Texts.SetLanguage(language);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            // Valid 1×1 RGB PNGs, red and blue. Equal lengths force the manifest's checksum check.
            byte[] original = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");
            byte[] replacement = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYPgPAAEDAQAIicLsAAAAAElFTkSuQmCC");
            Assert.Equal(original.Length, replacement.Length);
            string sha = Convert.ToHexString(SHA256.HashData(original));
            Assert.NotEqual(sha, Convert.ToHexString(SHA256.HashData(replacement)));
            using var replacementStream = new MemoryStream(replacement, writable: false);
            using var replacementImage = new Bitmap(replacementStream);
            Assert.Equal(new Avalonia.PixelSize(1, 1), replacementImage.PixelSize);

            const string name = "saved.png";
            string path = Path.Combine(temp.Path, name);
            await File.WriteAllBytesAsync(path, original);
            var document = new { Version = 1, Entries = new Dictionary<string, object> { [name] = new
            {
                MediaIdentifier = "saved", SourceUrl = "https://offline.invalid/saved.png", FileName = name,
                OriginalFileName = name, Variant = "original", Length = original.Length, Sha256 = sha,
                Md5 = Convert.ToBase64String(MD5.HashData(original))
            } } };
            await File.WriteAllTextAsync(Path.Combine(temp.Path, ".meowchan-manifest.json"), JsonSerializer.Serialize(document));
            MediaAssetSnapshot manifest = (await MediaAssetReader.OpenAsync(temp.Path)).ForProfile(temp.Path);
            ArchiveAssetRow row = new(manifest, Assert.Single(manifest.GetPage()));
            await File.WriteAllBytesAsync(path, replacement);
            await Assert.ThrowsAsync<InvalidDataException>(() => manifest.OpenVerifiedReadAsync(row.Asset.AssetId));

            ArchiveMediaTileView tile = new() { DataContext = row };
            Window window = new() { Width = 500, Height = 400, Content = new ListBoxItem { Content = tile } };
            try
            {
                window.Show();
                window.UpdateLayout();
                BooruComponentDispatcher.WaitUntil(
                    () => !string.IsNullOrEmpty(tile.PreviewMessage.Text)
                        && tile.PreviewMessage.Text != Texts.T("archive.loadingThumbnail"),
                    "the preview failure after the saved PNG's checksum changed");

                string text = Texts.T("archive.previewLoadFailed");
                Assert.Equal(text, tile.PreviewMessage.Text);
                Assert.False(tile.HasThumbnail);
                Assert.False(tile.Badges.State.Missing);
                Assert.DoesNotContain(tile.Badges.Plan.Badges, badge => badge.Badge.Id == MediaBadgeId.Missing);
                Assert.Contains(text, AutomationProperties.GetName(tile) ?? string.Empty);
                Assert.Contains(text, Assert.IsType<string>(ToolTip.GetTip(tile)));
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void DecoderFailuresShowLocalizedTileTextBadgesAndAccessibleNamesWithoutLeakingPaths(string language) => BooruComponentDispatcher.Run(() =>
    {
        Texts.SetLanguage(language);
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        ArchiveAssetRow missingRow = RowIn(temp.Path, "missing.png");
        ArchiveAssetRow corruptRow = RowIn(temp.Path, "corrupt.png");
        ArchiveAssetRow deniedRow = RowIn(temp.Path, "denied.png");
        ArchiveAssetRow unreadableRow = RowIn(temp.Path, "unreadable.png");

        ArchiveMediaTileView tile = new()
        {
            ThumbnailDecoder = (row, _) =>
            {
                if (ReferenceEquals(row, missingRow))
                    return Task.FromException<Bitmap?>(new FileNotFoundException("Could not find file '" + row.Asset.Path + "'.", row.Asset.Path));
                if (ReferenceEquals(row, corruptRow))
                    return Task.FromException<Bitmap?>(new InvalidDataException("Invalid image bytes at '" + row.Asset.Path + "'."));
                if (ReferenceEquals(row, deniedRow))
                    return Task.FromException<Bitmap?>(new UnauthorizedAccessException("Access to the path '" + row.Asset.Path + "' is denied."));
                return Task.FromException<Bitmap?>(new IOException("Read failed for '" + row.Asset.Path + "'."));
            },
            DataContext = missingRow
        };

        Window window = new() { Width = 500, Height = 400, Content = new ListBoxItem { Content = tile } };
        try
        {
            window.Show();
            window.UpdateLayout();

            void WaitForFailure(string expectedDescription)
            {
                BooruComponentDispatcher.WaitUntil(
                    () => !string.IsNullOrEmpty(tile.PreviewMessage.Text)
                        && tile.PreviewMessage.Text != Texts.T("archive.loadingThumbnail"),
                    expectedDescription);
                window.UpdateLayout();
            }

            void AssertNoPathLeak(string forbiddenFragment)
            {
                string visible = tile.PreviewMessage.Text ?? string.Empty;
                string name = AutomationProperties.GetName(tile) ?? string.Empty;
                string tip = Assert.IsType<string>(ToolTip.GetTip(tile));
                string help = AutomationProperties.GetHelpText(tile) ?? string.Empty;
                Assert.DoesNotContain(temp.Path, visible);
                Assert.DoesNotContain(temp.Path, tile.BadgeDescription);
                Assert.DoesNotContain(temp.Path, name);
                Assert.DoesNotContain(temp.Path, tip);
                Assert.DoesNotContain(temp.Path, help);
                Assert.DoesNotContain(forbiddenFragment, visible);
                Assert.DoesNotContain(forbiddenFragment, name);
                Assert.DoesNotContain(forbiddenFragment, tip);
            }

            WaitForFailure("the missing-file tile failure text");
            string missingText = Texts.T("media.badge.missing");
            Assert.Equal(missingText, tile.PreviewMessage.Text);
            Assert.Contains(tile.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == missingText);
            Assert.True(tile.Badges.State.Missing);
            Assert.Single(tile.Badges.Plan.Badges, badge => badge.Badge.Id == MediaBadgeId.Missing);
            string missingName = AutomationProperties.GetName(tile) ?? string.Empty;
            string missingTip = Assert.IsType<string>(ToolTip.GetTip(tile));
            Assert.Contains(missingText, missingName);
            Assert.Contains(missingText, missingTip);
            Assert.Equal(1, missingName.Split(missingText, StringSplitOptions.None).Length - 1);
            AssertNoPathLeak("Could not find file");

            tile.DataContext = corruptRow;
            WaitForFailure("the invalid-image tile failure text");
            string invalidText = Texts.T("archive.invalidImage");
            Assert.Equal(invalidText, tile.PreviewMessage.Text);
            Assert.Contains(tile.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == invalidText);
            Assert.False(tile.Badges.State.Missing);
            Assert.DoesNotContain(tile.Badges.Plan.Badges, badge => badge.Badge.Id == MediaBadgeId.Missing);
            Assert.Contains(invalidText, AutomationProperties.GetName(tile) ?? string.Empty);
            Assert.Contains(invalidText, Assert.IsType<string>(ToolTip.GetTip(tile)));
            Assert.DoesNotContain(missingText, AutomationProperties.GetName(tile) ?? string.Empty);
            AssertNoPathLeak("Invalid image bytes");

            tile.DataContext = deniedRow;
            WaitForFailure("the access-denied tile failure text");
            string deniedText = Texts.T("error.cause.access");
            Assert.Equal(deniedText, tile.PreviewMessage.Text);
            Assert.False(tile.Badges.State.Missing);
            Assert.DoesNotContain(tile.Badges.Plan.Badges, badge => badge.Badge.Id == MediaBadgeId.Missing);
            Assert.Contains(deniedText, AutomationProperties.GetName(tile) ?? string.Empty);
            Assert.Contains(deniedText, Assert.IsType<string>(ToolTip.GetTip(tile)));
            AssertNoPathLeak("Access to the path");

            tile.DataContext = unreadableRow;
            WaitForFailure("the unreadable-preview tile failure text");
            string failedText = Texts.T("archive.previewLoadFailed");
            Assert.Equal(failedText, tile.PreviewMessage.Text);
            Assert.False(tile.Badges.State.Missing);
            Assert.DoesNotContain(tile.Badges.Plan.Badges, badge => badge.Badge.Id == MediaBadgeId.Missing);
            Assert.Contains(failedText, AutomationProperties.GetName(tile) ?? string.Empty);
            Assert.Contains(failedText, Assert.IsType<string>(ToolTip.GetTip(tile)));
            AssertNoPathLeak("Read failed");
        }
        finally { window.Close(); }
    });
}
