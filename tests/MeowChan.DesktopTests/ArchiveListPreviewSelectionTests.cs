using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Diagnostics;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;
using Xunit.Abstractions;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

/// <summary>The thread-list row shows the opening post's first saved medium (attachment position order).</summary>
[Collection("Avalonia global state")]
public sealed class ArchiveListPreviewSelectionTests(ITestOutputHelper output)
{
    private static readonly ResourceId ThreadId = new("endchan", "porn", "532");

    private static CapturedAttachment Attachment(int position, string name, bool deleted = false) =>
        new(position, "m" + position, "original", "https://fixture.invalid/" + name, name, null, null, null, deleted);

    [Fact]
    public void ListThumbnailReadsOnePostFromALongThreadWithOpaquePostIds() => WithCatalogList(499, async (_, _, row) =>
    {
        using var trace = PerformanceDiagnostics.BeginRun("archive-list-thumbnail", "", "", countEveryEvent: true);
        Assert.Null(await LoadListAsync(row)); // a text file has no bitmap
        var entry = Assert.IsType<MeowChan.Gallery.GalleryEntry>(row.DisplayEntry);
        Assert.Equal("opening", entry.Post?.PostId);
        Assert.Equal("opening text", entry.Post?.Html);
        Assert.Equal("old.txt", entry.Attachment?.OriginalFileName);
        var reads = trace.Snapshot().Events.Where(item => item.Phase == "archive.posts.read").ToArray();
        Assert.Equal(1, reads.Sum(item => item.Value));
        Assert.Equal("list-preview", Assert.Single(reads).Outcome);
    });

    [Fact]
    public void RecycledListRowUsesOnlyCurrentAttachmentCandidates() => WithCatalogList(1, async (catalog, snapshot, row) =>
    {
        // The row still carries old.txt, and its manifest entry/file remains available.
        await catalog.CapturePreservingRevisionsAsync(snapshot with
        {
            CapturedAt = snapshot.CapturedAt.AddSeconds(1),
            Posts = [snapshot.Posts[0] with { Attachments = [Attachment(0, "old.txt", deleted: true), Attachment(1, "new.txt")] }]
        });
        Assert.Null(await LoadListAsync(row));
        Assert.Equal("new.txt", row.DisplayEntry?.Attachment?.OriginalFileName);

        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LoadListAsync(row, canceled.Token));
        Assert.Equal("new.txt", row.DisplayEntry?.Attachment?.OriginalFileName);
        await catalog.DeleteThreadsAsync([snapshot.Id]);
        Assert.Null(await LoadListAsync(row));
        Assert.Null(row.DisplayEntry);
    });

    [Fact]
    public void ARowForTheFallbackPostDoesNotShowMediaAfterTheOpeningPostArrives() => WithCatalogList(1, async (catalog, snapshot, row) =>
    {
        Assert.Null(await LoadListAsync(row));
        Assert.Equal("opening", row.DisplayEntry?.Post?.PostId);
        await catalog.CapturePreservingRevisionsAsync(snapshot with
        {
            CapturedAt = snapshot.CapturedAt.AddSeconds(1),
            Posts = [new(snapshot.Id.Thread!, 2, PostFieldPresence.Attachments, Attachments: [Attachment(1, "new.txt")])]
        });
        Assert.Null(await LoadListAsync(row));
        Assert.Null(row.DisplayEntry);
    });

    [Fact]
    public void WarmImageCacheRequiresEveryOccurrenceAndDoesNotRehashWarmRebinds() => WithCatalogList(0, async (catalog, snapshot, row) =>
    {
        using var trace = PerformanceDiagnostics.BeginRun("warm-archive-list-thumbnail", "", "", countEveryEvent: true);
        Bitmap cold = Assert.IsType<Bitmap>(await LoadListAsync(row));
        string original = row.DisplayEntry!.Asset.Path;
        string assetId = row.DisplayEntry.Asset.AssetId;
        MediaTileThumbnails.Release(cold);

        const int warmBinds = 50;
        int hashes = Count("media.original.verify", "verified");
        int decodes = Count("gallery.thumbnail.decode", "end");
        Assert.Equal(1, hashes);
        Assert.Equal(1, decodes);
        double[] bindTimes = new double[warmBinds];
        for (int i = 0; i < warmBinds; i++)
        {
            long started = Stopwatch.GetTimestamp();
            Bitmap warm = Assert.IsType<Bitmap>(await LoadListAsync(row));
            bindTimes[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Assert.Same(cold, warm);
            MediaTileThumbnails.Release(warm);
        }
        int warmHashes = Count("media.original.verify", "verified") - hashes;
        int memoHits = Count("archive.list.preview", "remembered");
        int warmDecodes = Count("gallery.thumbnail.decode", "end") - decodes;
        Array.Sort(bindTimes);
        double p95 = bindTimes[(int)Math.Ceiling(warmBinds * 0.95) - 1];
        output.WriteLine(FormattableString.Invariant(
            $"Warm archive binds {warmBinds}, p95 {p95:F2} ms, memo hits {memoHits}, original hashes {warmHashes}, decodes {warmDecodes}"));

        DateTime writeTime = File.GetLastWriteTimeUtc(original);
        byte[] intact = await File.ReadAllBytesAsync(original);
        byte[] changed = (byte[])intact.Clone();
        changed[^1] ^= 1;
        await File.WriteAllBytesAsync(original + ".replacement", changed);
        File.SetLastWriteTimeUtc(original + ".replacement", writeTime);
        File.Move(original + ".replacement", original, overwrite: true);
        await Assert.ThrowsAsync<InvalidDataException>(() => LoadListAsync(row));
        Assert.Null(row.DisplayEntry);
        Assert.Null(row.ShownAttachment);
        Assert.Equal(0, warmDecodes);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(0, warmHashes);
            Assert.Equal(warmBinds, memoHits);
            Assert.Equal(warmBinds, Count("archive.list.preview", "cached"));
        }

        // Delete the original just before handoff, after it was verified and the bitmap was leased.
        // The Windows handle denies deletion. The other handoff checks also run there.
        await File.WriteAllBytesAsync(original, intact);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(await LoadListAsync(row, current: () => { File.Delete(original); return true; }));
            Assert.Null(row.DisplayEntry);
        }

        await File.WriteAllBytesAsync(original, intact);
        string manifest = Path.Combine(snapshot.MediaDirectory, ".meowchan-manifest.json");
        string manifestText = await File.ReadAllTextAsync(manifest);
        if (!OperatingSystem.IsWindows() || RegularProfileFile.TryGetIdentity(manifest) is { } identity
            && RegularProfileFile.IsStableWindowsHandleIdentity(identity))
        {
            Assert.Null(await LoadListAsync(row, current: () => { File.WriteAllText(manifest, manifestText + " "); return true; }));
            Assert.Null(row.DisplayEntry);
        }
        Assert.Null(await LoadListAsync(row, current: () => false));
        Assert.Null(row.DisplayEntry);

        // A second manifest occurrence has identical bytes, but cannot draw the first file's cached bitmap.
        await catalog.CapturePreservingRevisionsAsync(snapshot with
        {
            CapturedAt = snapshot.CapturedAt.AddSeconds(1),
            Posts = [snapshot.Posts[0] with { Attachments = [Attachment(0, "old.png", deleted: true), Attachment(1, "new.png")] }]
        });
        File.Delete(Path.Combine(snapshot.MediaDirectory, "new.png"));
        await Assert.ThrowsAnyAsync<IOException>(() => LoadListAsync(row));
        Assert.Null(row.DisplayEntry);

        int Count(string phase, string outcome) => trace.Snapshot().Events.Count(item => item.Phase == phase
            && item.Outcome == outcome && item.Asset == assetId);
    }, image: true);

    private static async Task<Bitmap?> LoadListAsync(ArchiveAttachmentRow row, CancellationToken token = default, Func<bool>? current = null)
    {
        Bitmap? bitmap = null;
        await row.LoadListPreview!(160, 120, current ?? (() => true), picture => bitmap = picture, token);
        return bitmap;
    }

    private static void WithCatalogList(int replyCount, Func<ArchiveCatalog, CapturedThreadSnapshot, ArchiveAttachmentRow, Task> test,
        bool image = false) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable scope = image ? BooruReviewTestPlatform.Enter() : AvaloniaLocator.EnterScope();
            if (!image)
            {
                TokenApplication.Bind();
                AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            }
            using TempDirectory profile = new();
            string media = Directory.CreateDirectory(Path.Combine(profile.Path, "media")).FullName;
            string extension = image ? ".png" : ".txt";
            string first = "old" + extension, second = "new" + extension;
            if (image)
            {
                using SKBitmap picture = new(8, 8);
                picture.Erase(new SKColor((uint)Random.Shared.Next() | 0xff000000));
                using SKData encoded = picture.Encode(SKEncodedImageFormat.Png, 100);
                byte[] bytes = encoded.ToArray();
                await WriteManifestAsync(media, (0, first, bytes), (1, second, bytes));
            }
            else await ManifestAsync(media, (0, first), (1, second));
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            CapturedThreadSnapshot snapshot = new(new("fixture", "g", "opaque-thread"), "https://fixture.invalid/thread/opaque-thread",
                "Fixture", ThreadSourceState.Active, DateTimeOffset.UnixEpoch, media,
                [new("opening", 0, PostFieldPresence.Attachments | PostFieldPresence.Html, Html: "opening text",
                    Attachments: [Attachment(0, first)]),
                 .. Enumerable.Range(1, replyCount).Select(index => new CapturedPost($"reply-{index}", index,
                    PostFieldPresence.Html, Html: new string('x', 1024)))]);
            await catalog.CapturePreservingRevisionsAsync(snapshot);
            ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask, _ => { })
            {
                IsReadable = true,
                IsAvailable = true
            };
            try
            {
                await page.ActivateAsync();
                var thread = Assert.Single(page.FindControl<DataGrid>("ArchiveThreadTable")!.ItemsSource!.Cast<ArchiveThreadRow>());
                await test(catalog, snapshot, Assert.IsType<ArchiveAttachmentRow>(thread.PreviewAttachment));
            }
            finally { page.EndLifetime(); }
        });

    // One legacy manifest holding the named files; an attachment matches by media identity, variant and source URL.
    private static Task<MediaAssetSnapshot> ManifestAsync(string directory, params (int Position, string Name)[] saved) =>
        WriteManifestAsync(directory, saved.Select(item => (item.Position, item.Name, new byte[] { 1, 2, 3, (byte)item.Position })).ToArray());

    private static async Task<MediaAssetSnapshot> WriteManifestAsync(string directory, params (int Position, string Name, byte[] Bytes)[] saved)
    {
        Dictionary<string, object> entries = new();
        foreach ((int position, string name, byte[] bytes) in saved)
        {
            await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes);
            entries[name] = new
            {
                MediaIdentifier = "m" + position, Variant = "original", SourceUrl = "https://fixture.invalid/" + name, FileName = name,
                Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                Md5 = Convert.ToBase64String(MD5.HashData(bytes)), OriginalFileName = name
            };
        }
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        return await MediaAssetReader.OpenAsync(directory);
    }

    [Fact]
    public async Task TheFirstMediumByPositionIsShownWhenSeveralAreSaved()
    {
        using TempDirectory temp = new();
        MediaAssetSnapshot manifest = await ManifestAsync(temp.Path, (0, "IMG_4328.jpeg"), (1, "IMG_4327.jpeg"), (2, "IMG_4332.jpeg"));
        // Handed over out of order: the position decides, not the list order.
        CapturedAttachment[] candidates = [Attachment(2, "IMG_4332.jpeg"), Attachment(0, "IMG_4328.jpeg"), Attachment(1, "IMG_4327.jpeg")];

        var chosen = ArchivePage.SelectListPreview([manifest], ThreadId, "532", candidates);

        Assert.NotNull(chosen);
        Assert.Equal(0, chosen.Value.Attachment.Position);
        Assert.Equal("IMG_4328.jpeg", chosen.Value.Resolved.Asset.OriginalFileName);
    }

    [Fact]
    public async Task AFirstMediumThatIsNotSavedGivesWayToTheFirstSavedOne()
    {
        using TempDirectory temp = new();
        MediaAssetSnapshot manifest = await ManifestAsync(temp.Path, (1, "IMG_4327.jpeg"), (2, "IMG_4332.jpeg"));
        CapturedAttachment[] candidates = [Attachment(0, "IMG_4328.jpeg"), Attachment(1, "IMG_4327.jpeg"), Attachment(2, "IMG_4332.jpeg")];

        var chosen = ArchivePage.SelectListPreview([manifest], ThreadId, "532", candidates);

        Assert.NotNull(chosen);
        Assert.Equal(1, chosen.Value.Attachment.Position);
        Assert.Equal("IMG_4327.jpeg", chosen.Value.Resolved.Asset.OriginalFileName);
    }

    [Fact]
    public async Task ListAndInspectorResolveHealthyRootWhileHistoricalManifestIsLocked()
    {
        using TempDirectory old = new();
        using TempDirectory current = new();
        await ManifestAsync(old.Path, (0, "old.png"));
        await ManifestAsync(current.Path, (1, "current.png"));
        CapturedAttachment[] candidates = [Attachment(0, "old.png"), Attachment(1, "current.png")];
        ArchiveThreadSummary summary = new(ThreadId, "https://fixture.invalid/thread/532", "Fixture", old.Path,
            ThreadSourceState.Active, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, 1);
        ArchivedThreadView thread = new(summary, [new CapturedPost("532", 0, PostFieldPresence.Attachments,
            Attachments: candidates)], [old.Path, current.Path]);

        using FileStream locked = new(Path.Combine(old.Path, ".meowchan-manifest.json"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAnyAsync<IOException>(() => MediaAssetReader.OpenAsync(old.Path));
        var chosen = await ArchivePage.ReadListPreviewAsync(ThreadId, thread.MediaDirectories, thread.ProfileDirectory,
            "532", candidates, CancellationToken.None);
        Assert.NotNull(chosen);
        Assert.Equal(1, chosen.Value.Attachment.Position);
        Assert.Equal(Path.Combine(current.Path, "current.png"), chosen.Value.Resolved.Asset.Path);
        var entry = Assert.Single(await MainWindow.ReadInspectorGalleryAsync(thread, null, CancellationToken.None));
        Assert.Equal(Path.Combine(current.Path, "current.png"), entry.Asset.Path);
    }

    [Fact]
    public async Task ADeletedFirstMarkerIsSkipped()
    {
        using TempDirectory temp = new();
        MediaAssetSnapshot manifest = await ManifestAsync(temp.Path, (0, "IMG_4328.jpeg"), (1, "IMG_4327.jpeg"));
        CapturedAttachment[] candidates = [Attachment(0, "IMG_4328.jpeg", deleted: true), Attachment(1, "IMG_4327.jpeg")];

        Assert.Equal(1, ArchivePage.SelectListPreview([manifest], ThreadId, "532", candidates)!.Value.Attachment.Position);
    }

    [Fact]
    public async Task APreviewableMediumIsPreferredOverAnEarlierSavedFileThatCannotBeDrawn()
    {
        using TempDirectory temp = new();
        MediaAssetSnapshot manifest = await ManifestAsync(temp.Path, (0, "notes.txt"), (1, "IMG_4327.jpeg"));
        CapturedAttachment[] candidates = [Attachment(0, "notes.txt"), Attachment(1, "IMG_4327.jpeg")];

        Assert.Equal(1, ArchivePage.SelectListPreview([manifest], ThreadId, "532", candidates)!.Value.Attachment.Position);

        // Nothing previewable at all: the first saved one is still the row's medium (it just has no picture).
        Assert.Equal(0, ArchivePage.SelectListPreview([manifest], ThreadId, "532", [Attachment(0, "notes.txt")])!.Value.Attachment.Position);
    }

    [Fact]
    public async Task OneMediumBehavesAsBeforeSavedIsShownUnsavedIsNothing()
    {
        using TempDirectory temp = new();
        MediaAssetSnapshot saved = await ManifestAsync(temp.Path, (0, "one.png"));
        Assert.Equal(0, ArchivePage.SelectListPreview([saved], ThreadId, "532", [Attachment(0, "one.png")])!.Value.Attachment.Position);

        using TempDirectory other = new();
        MediaAssetSnapshot empty = await ManifestAsync(other.Path);
        Assert.Null(ArchivePage.SelectListPreview([empty], ThreadId, "532", [Attachment(0, "one.png")]));
        Assert.Null(ArchivePage.SelectListPreview([saved], ThreadId, "532", [Attachment(0, "one.png", deleted: true)]));
    }

    [Fact]
    public void NoMediaMeansNoPreview()
    {
        Assert.Null(ArchivePage.SelectListPreview([], ThreadId, "532", []));
    }

    [Fact]
    public void ARowFollowsTheMediumItActuallyShowsAndTheNoteDoesNotHideThePicture()
    {
        ArchiveAttachmentRow row = new(Attachment(0, "IMG_4328.jpeg"));
        Assert.StartsWith("IMG_4328.jpeg", row.FileLine);
        row.ShownAttachment = Attachment(1, "IMG_4327.jpeg");
        Assert.StartsWith("IMG_4327.jpeg", row.FileLine);
        Assert.StartsWith("IMG_4327.jpeg", row.Label);
        Assert.Equal(0, row.Attachment.Position); // the identity of the row stays the first medium
    }

    [Fact]
    public void TheNoteUnderTheThumbnailIsOnlyTextAndNeverDecidesWhetherTheImageIsDrawn()
    {
        string view = File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop/ArchiveAttachmentView.cs"));
        // The image visibility is set from the decoded bitmap alone; the provenance line has its own visibility.
        Assert.Contains("_image.IsVisible = bitmap != null;", view);
        Assert.Contains("_provenance.IsVisible = !compact && !string.IsNullOrEmpty(_provenance.Text);", view);
        Assert.Contains("compact ? ArchiveMediaBadges.Append(row!.FileLine, _provenance.Text ?? string.Empty", view);
    }

    private static string RepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));
}
