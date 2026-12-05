using System.Collections.Concurrent;
using System.Net;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;
using MeowChan.OfficialSources.FourChan;
using Microsoft.Data.Sqlite;

namespace MeowChan.SourceAdapter.Tests;

public sealed class ArchiveSourceContractTests
{
    [Fact]
    public async Task DeclarativeDecimalPostOrderSurvivesFinalSnapshotAndOfflineRestart()
    {
        using SourceAdapterTests.TemporaryProfile profile = new();
        PluginDescription original = new FourChanPlugin().Describe();
        SourceDescription source = original.Sources[0] with
        {
            SourceId = "numeric-fixture", Name = "Numeric fixture", BaseUri = new Uri("https://numeric.test/"),
            Routes = new[] { new UrlRoute(SourceResourceKind.Board, "numeric.test", "/{board}/", true),
                new UrlRoute(SourceResourceKind.Thread, "numeric.test", "/{board}/thread/{thread}", true) },
            HttpHosts = new[] { new HttpHostDeclaration("numeric.test", HttpHostPurpose.Metadata) },
            PostOrder = PostOrderKind.DecimalPostId
        };
        PluginDescription description = original with { PluginId = "numeric-plugin", Sources = new[] { source } };
        await using SourceAdapterTests.TestWorker worker = new((request, _, _) => Task.FromResult<ThreadReadResult>(new PluginSdk.ThreadSnapshot(
            new SourceThreadSnapshot(request.Thread, new Uri("https://numeric.test/b/thread/1"), "numbers", SourceThreadState.Archived,
                new[] { "100", "2", "10" }.Select(id => new SourcePost(id, 0, SourceFieldPresence.Text, Text: id)).ToArray()))), description);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ThreadContentRuntime content = new(profile.Path, lease);
            await content.InitializeAsync();
            using PluginSourceImageBoard adapter = new(description, source.SourceId, _ => Task.FromResult<IPluginWorkerClient>(worker));
            await using DownloadQueue queue = new(1, 1048576);
            WorkStateStore work = new(profile.Path, lease);
            await using Registry registry = new(new[] { adapter }, queue, Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 3600,
                contentRuntime: content, workStore: work);
            await registry.StartAsync(lease);
            AdmissionResult admitted = await registry.AddAsync("https://numeric.test/b/thread/1");
            await SourceAdapterTests.WaitUntilAsync(() => admitted.Thread!.SourceState == ThreadSourceState.Archived);
            await SourceAdapterTests.WaitUntilAsync(() => admitted.Thread!.GetSnapshot(default!).Content!.LastCapturedAt != null);
            Assert.Contains("DecimalPostOrder", work.LoadResources().Single().FinalSnapshotJson);
        }
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path);
        ArchivedThreadView view = (await reader.ReadThreadAsync(new ResourceId("numeric-fixture", "b", "1")))!;
        Assert.Equal(new[] { "2", "10", "100" }, view.GetPosts().Select(post => post.PostId));
    }

    [Fact]
    public async Task VersionTwoCatalogIsReadableThenMigratesIdempotentlyWithoutLosingLegacyOrder()
    {
        using SourceAdapterTests.TemporaryProfile profile = new();
        ResourceId id = new("4chan", "g", "1");
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(id, "https://boards.4chan.org/g/thread/1", "old",
                ThreadSourceState.Archived, DateTimeOffset.UtcNow, Path.Combine(profile.Path, "media"),
                new[] { "100", "2", "10" }.Select(post => new CapturedPost(post, 0, PostFieldPresence.Html, Html: post)).ToArray()));
        }
        using (SqliteConnection connection = new(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(profile.Path, "archive.db"), Pooling = false }.ToString()))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE archive_source_contracts;";
            command.ExecuteNonQuery();
            // No media-operation journals existed at version2. Remove only these
            // asserted-empty fixture tables instead of restamping v10 as legacy.
            foreach (string table in new[] { "archive_media_import_operations", "archive_media_import_receipts",
                "archive_media_merge_operations", "archive_media_merge_receipts" })
            {
                command.CommandText = $"SELECT count(*) FROM {table}";
                Assert.Equal(0L, (long)command.ExecuteScalar()!);
                command.CommandText = $"DROP TABLE {table}";
                command.ExecuteNonQuery();
            }
            // Version2 predates explicit null-versus-empty attachment presence. This
            // fixture has no such observations; restore the real old column shape before
            // testing migration, rather than stamping today's schema as version2.
            command.CommandText = "SELECT count(*) FROM archive_posts WHERE attachments_were_null <> 0";
            Assert.Equal(0L, (long)command.ExecuteScalar()!);
            command.CommandText = "ALTER TABLE archive_posts DROP COLUMN attachments_were_null";
            command.ExecuteNonQuery();
            using SqliteCommand version = connection.CreateCommand();
            version.CommandText = "PRAGMA user_version=2";
            version.ExecuteNonQuery();
        }
        for (int attempt = 0; attempt < 3; attempt++)
        {
            await using (ArchiveReader reader = await ArchiveReader.OpenAsync(profile.Path))
            {
                ArchivedThreadView view = (await reader.ReadThreadAsync(id))!;
                Assert.Equal(new[] { "2", "10", "100" }, view.GetPosts().Select(post => post.PostId));
            }
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile.Path, lease);
        }
    }

    [Fact]
    public async Task ArchiveThreadUrlAutoActivatesArchiveOnceAndMapsSameThreadWithoutRedownloadingMedia()
    {
        using SourceAdapterTests.TemporaryProfile profile = new();
        PluginDescription original = new FourChanPlugin().Describe();
        SourceDescription source = original.Sources[0] with
        {
            SourceId = "2ch", Name = "2ch / Двач", BaseUri = new Uri("https://2ch.su/"),
            Capabilities = SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog | SourceCapabilities.PostCapture | SourceCapabilities.OriginalMedia,
            Routes =
            [
                new UrlRoute(SourceResourceKind.Board, "2ch.su", "/{board}/", IsCanonical: true),
                new UrlRoute(SourceResourceKind.Thread, "2ch.su", "/{board}/res/{thread}.html", IsCanonical: true, AllowTrailingSlash: false)
                    { ThreadIdentifierKind = RouteIdentifierKind.Decimal },
                new UrlRoute(SourceResourceKind.Thread, "2ch.life", "/{board}/arch/{date}/res/{thread}.html", AllowTrailingSlash: false)
                    { ThreadIdentifierKind = RouteIdentifierKind.Decimal },
                new UrlRoute(SourceResourceKind.Thread, "2ch.org", "/{board}/arch/{date}/res/{thread}.html", AllowTrailingSlash: false)
                    { ThreadIdentifierKind = RouteIdentifierKind.Decimal }
            ],
            HttpHosts =
            [
                new HttpHostDeclaration("2ch.hk", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia),
                new HttpHostDeclaration("2ch.su", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)
            ],
            PostOrder = PostOrderKind.DecimalPostId
        };
        PluginDescription description = original with { PluginId = "meowchan.source.2ch.fixture", Sources = [source] };
        const string canonicalUrl = "https://2ch.su/media/res/471209.html";
        const string archiveUrl = "https://2ch.life/media/arch/2022-09-23/res/471209.html";
        const string mirrorArchiveUrl = "https://2ch.org/media/arch/2022-09-23/res/471209.html";
        bool serveArchived = false;
        int workerCalls = 0;
        await using SourceAdapterTests.TestWorker worker = new((request, _, _) =>
        {
            Interlocked.Increment(ref workerCalls);
            SourcePost op = new("471209", 0, SourceFieldPresence.Text | SourceFieldPresence.Attachments,
                Text: "<p>Opening</p>",
                Attachments: [new SourceAttachment(0, "471209-0",
                    Url: new Uri(serveArchived
                        ? "https://2ch.su/media/arch/2022-09-23/src/471209/16639000001230.png"
                        : "https://2ch.hk/media/src/471209/16639000001230.png"),
                    OriginalFileName: "first.png", Extension: ".png")]);
            SourcePost[] posts = serveArchived
                ? [op, new SourcePost("471210", 0, SourceFieldPresence.Text | SourceFieldPresence.Attachments,
                    Text: "<p>Archived reply</p>",
                    Attachments: [new SourceAttachment(0, "471210-0",
                        Url: new Uri("https://2ch.su/media/arch/2022-09-23/src/471209/16639000012340.png"),
                        OriginalFileName: "second.png", Extension: ".png")])]
                : [op];
            return Task.FromResult<ThreadReadResult>(new PluginSdk.ThreadSnapshot(new SourceThreadSnapshot(
                request.Thread, new Uri(canonicalUrl), "Archived fixture",
                serveArchived ? SourceThreadState.Archived : SourceThreadState.Active, posts)));
        }, description);
        using StaticMediaHandler mediaHandler = new();
        using HttpClient mediaClient = new(mediaHandler, disposeHandler: false);
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime content = new(profile.Path, lease);
        await content.InitializeAsync();
        using PluginSourceImageBoard adapter = new(description, source.SourceId, _ => Task.FromResult<IPluginWorkerClient>(worker), mediaClient: mediaClient);
        await using DownloadQueue queue = new(2, 1048576);
        WorkStateStore work = new(profile.Path, lease);
        await using Registry registry = new(new[] { adapter }, queue, Path.Combine(profile.Path, "media"), TimeSpan.FromHours(1), 3600,
            contentRuntime: content, workStore: work);
        await registry.StartAsync(lease);

        // 1. Live watch downloads attachment 0 once from the live host.
        AdmissionResult live = await registry.AddAsync(canonicalUrl);
        Assert.Equal(AdmissionStatus.Added, live.Status);
        await SourceAdapterTests.WaitUntilAsync(() => live.Thread!.DownloadedMediaCount == 1);
        Assert.Equal(new[] { "https://2ch.hk/media/src/471209/16639000001230.png" }, mediaHandler.Requests.ToArray());

        // 2. Adding the archive URL while the normal watch is active maps to the exact same thread.
        AdmissionResult duplicate = await registry.AddAsync(archiveUrl);
        Assert.Equal(AdmissionStatus.AlreadyPresent, duplicate.Status);
        Assert.Same(live.Thread, duplicate.Thread);

        // 3. Remove the live watch, then add the archive URL: auto-activates ArchiveOnce, skips re-downloading
        // already-saved attachment 0 despite its rewritten /arch/{date}/src/ URL, and downloads only attachment 1.
        await registry.RemoveThreadAsync(live.Thread!);
        serveArchived = true;
        int callsBeforeArchive = Volatile.Read(ref workerCalls);
        AdmissionResult archived = await registry.AddAsync(archiveUrl);
        Assert.Equal(AdmissionStatus.Added, archived.Status);
        await SourceAdapterTests.WaitUntilAsync(() =>
            work.LoadResources().Single().Intent == WorkIntent.Completed && registry.Threads.Count == 0);

        WorkResource finalWork = Assert.Single(work.LoadResources());
        Assert.True(finalWork.ArchiveOnce);
        Assert.Equal(ThreadSourceStateValue.Archived, finalWork.Source);
        Assert.Equal(callsBeforeArchive + 1, Volatile.Read(ref workerCalls));
        Assert.Equal(new[]
        {
            "https://2ch.hk/media/src/471209/16639000001230.png",
            "https://2ch.su/media/arch/2022-09-23/src/471209/16639000012340.png"
        }, mediaHandler.Requests.ToArray());

        // 4. Re-adding another mirror's archive URL for the completed archived thread does not re-fetch or duplicate.
        AdmissionResult completedDuplicate = await registry.AddAsync(mirrorArchiveUrl);
        Assert.Equal(AdmissionStatus.AlreadyPresent, completedDuplicate.Status);
        Assert.Equal(callsBeforeArchive + 1, Volatile.Read(ref workerCalls));
    }

    private sealed class StaticMediaHandler : HttpMessageHandler
    {
        private static readonly byte[] Payload = [1, 2, 3, 4];
        internal ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Enqueue(request.RequestUri!.AbsoluteUri);
            HttpResponseMessage response = new(HttpStatusCode.OK) { RequestMessage = request };
            try
            {
                ByteArrayContent content = new(Payload);
                try { content.Headers.ContentType = new("image/png"); }
                catch { content.Dispose(); throw; }
                response.Content = content;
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
