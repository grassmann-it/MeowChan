using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.OfficialSources.FourChan;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;
using MeowChan.Storage;

namespace MeowChan.SourceAdapter.Tests;

public sealed class ArchiveThumbnailFallbackTests
{
    private const string PreviewVariant = "archive-preview";
    private const string CanonicalUrl = "https://2ch.su/media/res/471209.html";
    private const string ArchiveUrl = "https://2ch.life/media/arch/2022-09-23/res/471209.html";
    private const string PhotoOriginalUrl = "https://2ch.su/media/arch/2022-09-23/src/471209/16639000001230.jpg";
    private const string PhotoThumbUrl = "https://2ch.su/media/arch/2022-09-23/thumb/471209/16639000001230s.jpg";
    private const string VideoOriginalUrl = "https://2ch.su/media/arch/2022-09-23/src/471209/16639000001231.mp4";
    private const string VideoThumbUrl = "https://2ch.su/media/arch/2022-09-23/thumb/471209/16639000001231s.jpg";

    private static (PluginDescription Description, SourceDescription Source) CreateDvachDescription()
    {
        PluginDescription original = new FourChanPlugin().Describe();
        SourceDescription source = original.Sources[0] with
        {
            SourceId = "2ch",
            Name = "2ch / Двач",
            BaseUri = new Uri("https://2ch.su/"),
            Capabilities = SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog
                | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews,
            Routes =
            [
                new UrlRoute(SourceResourceKind.Board, "2ch.su", "/{board}/", IsCanonical: true),
                new UrlRoute(SourceResourceKind.Thread, "2ch.su", "/{board}/res/{thread}.html", IsCanonical: true, AllowTrailingSlash: false)
                    { ThreadIdentifierKind = RouteIdentifierKind.Decimal },
                new UrlRoute(SourceResourceKind.Thread, "2ch.life", "/{board}/arch/{date}/res/{thread}.html", AllowTrailingSlash: false)
                    { ThreadIdentifierKind = RouteIdentifierKind.Decimal }
            ],
            HttpHosts =
            [
                new HttpHostDeclaration("2ch.hk", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia),
                new HttpHostDeclaration("2ch.su", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia)
            ],
            PostOrder = PostOrderKind.DecimalPostId
        };
        return (original with { PluginId = "meowchan.source.2ch.archive-thumb-fixture", Sources = [source] }, source);
    }

    private static ThreadReadResult ArchivedSnapshotResult(ThreadReadRequest request, bool includeVideo = true)
    {
        List<SourceAttachment> attachments =
        [
            new SourceAttachment(0, "471209-0", Url: new Uri(PhotoOriginalUrl), OriginalFileName: "cover.jpg", Extension: ".jpg")
            {
                ThumbnailUrl = new Uri(PhotoThumbUrl)
            }
        ];
        if (includeVideo)
        {
            attachments.Add(new SourceAttachment(1, "471209-1", Url: new Uri(VideoOriginalUrl), OriginalFileName: "clip.mp4", Extension: ".mp4")
            {
                ThumbnailUrl = new Uri(VideoThumbUrl)
            });
        }
        SourcePost op = new("471209", 0, SourceFieldPresence.Text | SourceFieldPresence.Attachments,
            Text: "<p>Archived post</p>", Attachments: attachments.AsReadOnly());
        return new PluginSdk.ThreadSnapshot(new SourceThreadSnapshot(
            request.Thread, new Uri(CanonicalUrl), "Archived fixture", SourceThreadState.Archived, [op]));
    }

    [Fact]
    public async Task ArchivedOriginal404IsPermanentAndDownloadsPreviewFallbackWithoutRetrySpam()
    {
        using SourceAdapterTests.TemporaryProfile profile = new();
        (PluginDescription description, SourceDescription source) = CreateDvachDescription();
        await using SourceAdapterTests.TestWorker worker = new((request, _, _) =>
            Task.FromResult(ArchivedSnapshotResult(request, includeVideo: true)), description);
        using RouteMediaHandler handler = new(uri => uri switch
        {
            PhotoOriginalUrl or VideoOriginalUrl => (HttpStatusCode.NotFound, null, null),
            PhotoThumbUrl => (HttpStatusCode.OK, "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]),
            VideoThumbUrl => (HttpStatusCode.OK, "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 4, 5, 6]),
            _ => throw new InvalidOperationException("Unexpected URL: " + uri)
        });
        using HttpClient mediaClient = new(handler, disposeHandler: false);
        string mediaRoot = Path.Combine(profile.Path, "media");

        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ThreadContentRuntime content = new(profile.Path, lease);
            await content.InitializeAsync();
            using PluginSourceImageBoard adapter = new(description, source.SourceId,
                _ => Task.FromResult<IPluginWorkerClient>(worker), mediaClient: mediaClient);
            await using DownloadQueue queue = new(2, 1048576);
            WorkStateStore work = new(profile.Path, lease);
            await using Registry registry = new(new[] { adapter }, queue, mediaRoot, TimeSpan.FromHours(1), 3600,
                contentRuntime: content, workStore: work);
            await registry.StartAsync(lease);

            AdmissionResult admitted = await registry.AddAsync(ArchiveUrl);
            Assert.Equal(AdmissionStatus.Added, admitted.Status);
            await SourceAdapterTests.WaitUntilAsync(() =>
                work.LoadResources().Single().Intent == WorkIntent.Completed && registry.Threads.Count == 0);

            // Each missing original was requested exactly once (permanent 404, no retry cycle); each thumbnail once.
            string[] requests = handler.Requests.ToArray();
            Assert.Equal(1, requests.Count(url => url == PhotoOriginalUrl));
            Assert.Equal(1, requests.Count(url => url == VideoOriginalUrl));
            Assert.Equal(1, requests.Count(url => url == PhotoThumbUrl));
            Assert.Equal(1, requests.Count(url => url == VideoThumbUrl));

            WorkResource resource = Assert.Single(work.LoadResources());
            Assert.Equal(ThreadSourceStateValue.Archived, resource.Source);
            IReadOnlyList<MediaWork> rows = work.LoadMedia(resource.Url, resource.Generation);
            MediaWork[] originals = rows.Where(row => row.Variant == "original").OrderBy(row => row.MediaIdentifier, StringComparer.Ordinal).ToArray();
            MediaWork[] previews = rows.Where(row => row.Variant == PreviewVariant).OrderBy(row => row.MediaIdentifier, StringComparer.Ordinal).ToArray();
            Assert.Equal(2, originals.Length);
            Assert.Equal(2, previews.Length);
            Assert.All(originals, row =>
            {
                Assert.Equal(MediaWorkStatus.Expired, row.Status);
                Assert.Equal(404, row.HttpStatus);
                Assert.Equal("ArchivedOriginalMissing", InternalProperty(row, "FailureReason").GetValue(row)?.ToString());
                Assert.Null(row.DueAt);
            });
            Assert.All(previews, row =>
            {
                Assert.Equal(MediaWorkStatus.Succeeded, row.Status);
                Assert.True(ReadInternal<bool>(row, "PreviewOnly"));
                Assert.EndsWith("~preview.jpg", row.DestinationPath, StringComparison.OrdinalIgnoreCase);
                Assert.False(string.IsNullOrWhiteSpace(ReadInternal<string>(row, "PreviewForRevisionKeys")));
                Assert.True(File.Exists(row.DestinationPath));
            });

            ThreadWorkSnapshot snapshot = new(resource.Url, resource.Intent, resource.Source, resource.EndObservedAt, resource.CapturePending, rows);
            Assert.Equal(2, ReadInternal<int>(snapshot, "ActiveMediaCount"));
            Assert.Equal(0, ReadInternal<int>(snapshot, "SavedOriginals"));
            Assert.Equal(2, ReadInternal<int>(snapshot, "SavedArchivePreviews"));
            Assert.Equal(2, snapshot.SavedMedia);
            Assert.Equal(0, snapshot.MissingMedia);
            Assert.Equal(0, snapshot.ErrorMedia);
            Assert.True(ReadInternal<bool>(snapshot, "HasArchivePreviewFallbacks"));
            Assert.True(ReadInternal<bool>(snapshot, "IsArchivedThumbnailsOnly"));
        }

        // Verify manifest, strict original-only resolver, preview fallback resolver, gallery classification, and export guard.
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        ResourceId threadId = new("2ch", "media", "471209");
        ArchivedThreadView view = (await reader.ReadThreadAsync(threadId))!;
        string threadDir = Path.Combine(mediaRoot, "2ch", "media", "471209");
        MediaAssetSnapshot manifest = await OpenManifestAsync(threadDir, profile.Path);
        Assert.Equal(MediaManifestStatus.Available, manifest.Status);
        Assert.Empty(manifest.AttachmentBindings); // Previews are NEVER bound as originals.
        MediaAssetReference[] assets = manifest.GetPage(0, 10).ToArray();
        Assert.Equal(2, assets.Length);
        Assert.All(assets, asset =>
        {
            Assert.True(ReadInternal<bool>(asset, "PreviewOnly"));
            Assert.Equal(PreviewVariant, asset.Variant);
            Assert.EndsWith("~preview.jpg", asset.Path, StringComparison.OrdinalIgnoreCase);
            Assert.False(string.IsNullOrWhiteSpace(ReadInternal<string>(asset, "PreviewForRevisionKeys")));
        });

        CapturedPost op = Assert.Single(view.GetPosts());
        foreach (CapturedAttachment attachment in op.Attachments!)
        {
            Assert.Null(MediaAttachmentResolver.Resolve([manifest], threadId, op.PostId, attachment));
            ResolvedMediaAttachment? preview = ResolveInternal("ResolvePreviewFallback", manifest, threadId, op.PostId, attachment);
            Assert.NotNull(preview);
            Assert.True(ReadInternal<bool>(preview.Asset, "PreviewOnly"));
            Assert.Null(preview.Binding);
            Assert.Equal(preview, ResolveInternal("ResolveOrPreview", manifest, threadId, op.PostId, attachment));
        }

        // Gallery exposes preview entries classified as Image (never Video for the .mp4 preview JPEG).
        GalleryThreadResult gallery = GallerySelection.Build(view, [manifest], allSavedVersions: false, includeOtherMedia: true);
        Assert.Equal(2, gallery.Entries.Count);
        Assert.All(gallery.Entries, entry =>
        {
            Assert.True(ReadInternal<bool>(entry.Asset, "PreviewOnly"));
            Assert.Equal(SavedMediaKind.Image, entry.Kind);
        });

        // Original exporter rejects preview-only assets rather than ever exporting them as originals.
        FavoriteExportAsset previewExport = FavoriteExportAsset.From(threadId, manifest, assets[0]);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            FavoriteOriginalExporter.ExportAsync([previewExport], Path.Combine(profile.Path, "export"), CancellationToken.None));
    }

    [Fact]
    public async Task OriginalArrivingLaterReplacesPreviewOnDiskInManifestAndInWorkState()
    {
        using SourceAdapterTests.TemporaryProfile profile = new();
        (PluginDescription description, SourceDescription source) = CreateDvachDescription();
        await using SourceAdapterTests.TestWorker worker = new((request, _, _) =>
            Task.FromResult(ArchivedSnapshotResult(request, includeVideo: false)), description);
        bool originalAvailable = false;
        using RouteMediaHandler handler = new(uri => uri switch
        {
            PhotoOriginalUrl => Volatile.Read(ref originalAvailable)
                ? (HttpStatusCode.OK, "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 9, 8, 7, 6, 5, 4])
                : (HttpStatusCode.NotFound, null, null),
            PhotoThumbUrl => (HttpStatusCode.OK, "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]),
            _ => throw new InvalidOperationException("Unexpected URL: " + uri)
        });
        using HttpClient mediaClient = new(handler, disposeHandler: false);
        string mediaRoot = Path.Combine(profile.Path, "media");
        string previewPath;
        string originalPath;

        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ThreadContentRuntime content = new(profile.Path, lease);
            await content.InitializeAsync();
            using PluginSourceImageBoard adapter = new(description, source.SourceId,
                _ => Task.FromResult<IPluginWorkerClient>(worker), mediaClient: mediaClient);
            await using DownloadQueue queue = new(2, 1048576);
            WorkStateStore work = new(profile.Path, lease);
            await using Registry registry = new(new[] { adapter }, queue, mediaRoot, TimeSpan.FromHours(1), 3600,
                contentRuntime: content, workStore: work);
            await registry.StartAsync(lease);

            AdmissionResult admitted = await registry.AddAsync(ArchiveUrl);
            Assert.Equal(AdmissionStatus.Added, admitted.Status);
            await SourceAdapterTests.WaitUntilAsync(() =>
                work.LoadResources().Single().Intent == WorkIntent.Completed && registry.Threads.Count == 0);

            WorkResource firstResource = Assert.Single(work.LoadResources());
            IReadOnlyList<MediaWork> beforeRows = work.LoadMedia(firstResource.Url, firstResource.Generation);
            MediaWork beforePreview = Assert.Single(beforeRows, row => row.Variant == PreviewVariant);
            MediaWork beforeOriginal = Assert.Single(beforeRows, row => row.Variant == "original");
            previewPath = beforePreview.DestinationPath;
            originalPath = beforeOriginal.DestinationPath;
            Assert.True(File.Exists(previewPath));
            Assert.False(File.Exists(originalPath));

            // Original becomes available later: manual repair downloads original and retires preview.
            Volatile.Write(ref originalAvailable, true);
            int accepted = await registry.RetryCompletedMediaAsync(CanonicalUrl);
            Assert.Equal(1, accepted);
            await SourceAdapterTests.WaitUntilAsync(() =>
                work.LoadResources().Single().Intent == WorkIntent.Completed && registry.Threads.Count == 0);

            IReadOnlyList<MediaWork> afterRows = work.LoadMedia(firstResource.Url, firstResource.Generation);
            MediaWork afterOriginal = Assert.Single(afterRows, row => row.Variant == "original");
            MediaWork afterPreview = Assert.Single(afterRows, row => row.Variant == PreviewVariant);
            Assert.Equal(MediaWorkStatus.Succeeded, afterOriginal.Status);
            Assert.Equal(MediaWorkStatus.Excluded, afterPreview.Status);
            Assert.True(File.Exists(originalPath));
            Assert.False(File.Exists(previewPath));
        }

        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        ResourceId threadId = new("2ch", "media", "471209");
        ArchivedThreadView view = (await reader.ReadThreadAsync(threadId))!;
        string threadDir = Path.Combine(mediaRoot, "2ch", "media", "471209");
        MediaAssetSnapshot manifest = await OpenManifestAsync(threadDir, profile.Path);
        MediaAssetReference saved = Assert.Single(manifest.GetPage(0, 10));
        Assert.False(ReadInternal<bool>(saved, "PreviewOnly"));
        Assert.Equal("original", saved.Variant);
        Assert.NotEmpty(manifest.AttachmentBindings);

        CapturedPost op = Assert.Single(view.GetPosts());
        ResolvedMediaAttachment? resolved = MediaAttachmentResolver.Resolve([manifest], threadId, op.PostId, op.Attachments![0]);
        Assert.NotNull(resolved);
        Assert.False(ReadInternal<bool>(resolved.Asset, "PreviewOnly"));
        Assert.NotNull(resolved.Binding);

        GalleryThreadResult gallery = GallerySelection.Build(view, [manifest], allSavedVersions: false, includeOtherMedia: true);
        GalleryEntry entry = Assert.Single(gallery.Entries);
        Assert.False(ReadInternal<bool>(entry.Asset, "PreviewOnly"));
        Assert.Equal("original", entry.Asset.Variant);
    }

    [Fact]
    public async Task SettingOffDisablesThumbnailFallbackWhileKeepingArchived404Permanent()
    {
        using SourceAdapterTests.TemporaryProfile profile = new();
        (PluginDescription description, SourceDescription source) = CreateDvachDescription();
        await using SourceAdapterTests.TestWorker worker = new((request, _, _) =>
            Task.FromResult(ArchivedSnapshotResult(request, includeVideo: false)), description);
        using RouteMediaHandler handler = new(uri => uri switch
        {
            PhotoOriginalUrl => (HttpStatusCode.NotFound, null, null),
            _ => throw new InvalidOperationException("Thumbnail must not be requested when setting is off: " + uri)
        });
        using HttpClient mediaClient = new(handler, disposeHandler: false);

        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime content = new(profile.Path, lease);
        await content.InitializeAsync();
        using PluginSourceImageBoard adapter = new(description, source.SourceId,
            _ => Task.FromResult<IPluginWorkerClient>(worker), mediaClient: mediaClient);
        await using DownloadQueue queue = new(2, 1048576);
        InternalProperty(queue, "DownloadArchivedThumbnailsOnMissingOriginals").SetValue(queue, false);
        WorkStateStore work = new(profile.Path, lease);
        await using Registry registry = new(new[] { adapter }, queue, Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 3600,
            contentRuntime: content, workStore: work);
        await registry.StartAsync(lease);

        AdmissionResult admitted = await registry.AddAsync(ArchiveUrl);
        Assert.Equal(AdmissionStatus.Added, admitted.Status);
        await SourceAdapterTests.WaitUntilAsync(() =>
            work.LoadResources().Single().Intent == WorkIntent.Completed && registry.Threads.Count == 0);

        Assert.Equal(new[] { PhotoOriginalUrl }, handler.Requests.ToArray());
        WorkResource resource = Assert.Single(work.LoadResources());
        MediaWork original = Assert.Single(work.LoadMedia(resource.Url, resource.Generation));
        Assert.Equal(MediaWorkStatus.Expired, original.Status);
        Assert.Equal(404, original.HttpStatus);
        Assert.Equal("ArchivedOriginalMissing", InternalProperty(original, "FailureReason").GetValue(original)?.ToString());
        Assert.Null(original.DueAt);

        ThreadWorkSnapshot snapshot = new(resource.Url, resource.Intent, resource.Source, resource.EndObservedAt, resource.CapturePending, [original]);
        Assert.True(ReadInternal<bool>(snapshot, "HasArchivedOriginalsMissing"));
        Assert.False(ReadInternal<bool>(snapshot, "HasArchivePreviewFallbacks"));
        Assert.Equal(0, ReadInternal<int>(snapshot, "SavedArchivePreviews"));
    }

    // Inspect the persisted and projected fallback state without changing the library's public surface.
    private static PropertyInfo InternalProperty(object instance, string name) =>
        instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingMemberException(instance.GetType().FullName, name);

    private static T ReadInternal<T>(object instance, string name) =>
        Assert.IsType<T>(InternalProperty(instance, name).GetValue(instance));

    private static Task<MediaAssetSnapshot> OpenManifestAsync(string directory, string profile)
    {
        MethodInfo open = typeof(MediaAssetReader).GetMethod(nameof(MediaAssetReader.OpenAsync),
            BindingFlags.Static | BindingFlags.NonPublic,
            [typeof(string), typeof(string), typeof(CancellationToken), typeof(bool)])
            ?? throw new MissingMethodException(nameof(MediaAssetReader), nameof(MediaAssetReader.OpenAsync));
        return Assert.IsAssignableFrom<Task<MediaAssetSnapshot>>(
            open.Invoke(null, [directory, profile, CancellationToken.None, true]));
    }

    private static ResolvedMediaAttachment? ResolveInternal(string method, MediaAssetSnapshot manifest,
        ResourceId thread, string postId, CapturedAttachment attachment) =>
        (ResolvedMediaAttachment?)typeof(MediaAttachmentResolver).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [new[] { manifest }, thread, postId, attachment]);

    private sealed class RouteMediaHandler(Func<string, (HttpStatusCode Status, string? ContentType, byte[]? Body)> route) : HttpMessageHandler
    {
        internal ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string uri = request.RequestUri!.AbsoluteUri;
            Requests.Enqueue(uri);
            (HttpStatusCode status, string? contentType, byte[]? body) = route(uri);
            HttpResponseMessage response = new(status) { RequestMessage = request };
            try
            {
                if (body != null)
                {
                    ByteArrayContent content = new(body);
                    try
                    {
                        if (contentType != null) content.Headers.ContentType = new(contentType);
                    }
                    catch { content.Dispose(); throw; }
                    response.Content = content;
                }
                return Task.FromResult(response);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }
}
