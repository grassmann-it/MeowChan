using System.Reflection;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class StartupArchiveBindBatchTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static string ThreadUrl(int id) => $"https://stub.test/g/thread/{id}";

    [Fact]
    public async Task RestoringMultipleContentThreadsCommitsArchiveBindInOneTransactionAndReusesDecisionKeys()
    {
        using TempDirectory profile = new();
        int[] threadIds = [501, 502, 503, 504];

        // Phase 1: seed work journal, archive posts/attachments and candidate decisions.
        using (ProfileLease seedLease = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore seedWork = new(profile.Path, seedLease);
            await using ThreadContentRuntime seedRuntime = new(profile.Path, seedLease);
            await seedRuntime.InitializeAsync().WaitAsync(Deadline);
            using StubImageBoard seedProvider = new();

            foreach (int id in threadIds)
            {
                string url = ThreadUrl(id);
                seedWork.CommitIntent(new WorkResource
                {
                    Url = url,
                    OutputRoot = profile.Path,
                    Generation = 1,
                    Intent = WorkIntent.Watching,
                    IsThread = true
                });

                ContentProbeThread thread = new(seedProvider.Board, new Uri(url));
                await seedRuntime.BindAsync(thread, profile.Path, restored: false).WaitAsync(Deadline);
                ThreadContentContext context = GetContext(thread);
                string threadDir = StorageLayout.GetThreadDirectory(profile.Path, thread);
                ResourceId resourceId = new(seedProvider.Name, seedProvider.Board.BoardCode, thread.ThreadId);

                CapturedAttachment[] attachments =
                [
                    new CapturedAttachment(0, $"{id}-a", Url: $"https://stub.test/media/{id}-a.png",
                        OriginalFileName: $"{id}-a.png", PlannedPath: Path.Combine(threadDir, $"{id}-a.png"),
                        ExpectedSize: 1024),
                    new CapturedAttachment(1, $"{id}-b", Url: $"https://stub.test/media/{id}-b.png",
                        OriginalFileName: $"{id}-b.png", PlannedPath: Path.Combine(threadDir, $"{id}-b.png"),
                        ExpectedSize: 2048)
                ];
                CapturedThreadSnapshot snapshot = new(resourceId, url, $"Saved title {id}", ThreadSourceState.Active,
                    DateTimeOffset.UtcNow, threadDir,
                    [new CapturedPost(thread.ThreadId, 0, PostFieldPresence.All, Html: $"Opening {id}", Attachments: attachments)]);
                await context.CaptureAsync(snapshot, CancellationToken.None).WaitAsync(Deadline);

                DownloadItem[] candidates =
                [
                    new DownloadItem(new Uri($"https://stub.test/media/{id}-a.png"),
                        Path.Combine(threadDir, $"{id}-a.png"), seedProvider, thread, $"{id}-a",
                        expectedSize: 1024, originalFileName: $"{id}-a.png"),
                    new DownloadItem(new Uri($"https://stub.test/media/{id}-b.png"),
                        Path.Combine(threadDir, $"{id}-b.png"), seedProvider, thread, $"{id}-b",
                        expectedSize: 2048, originalFileName: $"{id}-b.png")
                ];
                IReadOnlyList<DownloadItem>? selected = await context.SelectAsync(thread, candidates, CancellationToken.None).WaitAsync(Deadline);
                Assert.NotNull(selected);
                Assert.Equal(2, selected!.Count);
            }
        }

        // Phase 2: cold reopen and restore via Registry.StartAsync.
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync().WaitAsync(Deadline);

        int writeDispatches = 0;
        int writeCommits = 0;
        runtime.Catalog.BeforeWriteDispatchForTests = _ => Interlocked.Increment(ref writeDispatches);
        runtime.Catalog.AfterWriteCommitForTests = _ => Interlocked.Increment(ref writeCommits);

        using StubImageBoard provider = new();
        provider.ThreadFactory = uri => new ContentProbeThread(provider.Board, uri);
        await using DownloadQueue queue = new(1, 1024 * 1024);
        await queue.SetPausedAsync(true);
        await using Registry registry = new([provider], queue, profile.Path, TimeSpan.FromHours(1), 3600,
            contentRuntime: runtime, workStore: work, persistSession: true);

        await registry.StartAsync(lease).WaitAsync(Deadline);

        Assert.Equal(threadIds.Length, registry.Threads.Count);
        // All 4 restored threads are registered and read in a single archive write transaction.
        Assert.Equal(1, writeDispatches);
        Assert.Equal(1, writeCommits);
        // Every restored attachment matched its loaded CandidateDecision, so zero SHA-256 keys were recomputed.
        Assert.Equal(0, runtime.RememberPostIdHashDerivations);

        foreach (IThread restored in registry.Threads)
        {
            ContentProbeThread contentThread = Assert.IsType<ContentProbeThread>(restored);
            ThreadContentContext context = GetContext(contentThread);
            Assert.Equal($"Saved title {contentThread.ThreadId}", contentThread.Title);
            Assert.Equal($"Opening {contentThread.ThreadId}", context.OpeningTitle);
        }

        await registry.StopAsync().WaitAsync(Deadline);
    }

    [Fact]
    public async Task RememberPostIdsReusesKnownDecisionKeyAndComputesKeyOnProviderMismatch()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        await using ThreadContentRuntime runtime = new(profile.Path, lease);
        await runtime.InitializeAsync().WaitAsync(Deadline);
        using StubImageBoard provider = new();
        string url = ThreadUrl(601);
        ContentProbeThread thread = new(provider.Board, new Uri(url));
        await runtime.BindAsync(thread, profile.Path, restored: false).WaitAsync(Deadline);
        ThreadContentContext context = GetContext(thread);
        string threadDir = StorageLayout.GetThreadDirectory(profile.Path, thread);
        ResourceId resourceId = new(provider.Name, provider.Board.BoardCode, thread.ThreadId);

        DownloadItem candidate = new(new Uri("https://stub.test/media/601-a.png"),
            Path.Combine(threadDir, "601-a.png"), provider, thread, "601-a",
            expectedSize: 512, originalFileName: "601-a.png");
        Assert.NotNull(await context.SelectAsync(thread, [candidate], CancellationToken.None).WaitAsync(Deadline));

        MediaProviderMetadata matchingProvider = new("601-a", "original", "https://stub.test/media/601-a.png", "601-a.png", 512, null, null);
        string matchingRevision = MediaRevisionKeys.CreateAttachmentKey(resourceId, "601", 0, matchingProvider);
        long beforeMatching = runtime.RememberPostIdHashDerivations;
        context.RememberPostIds([new CapturedPost("601", 0, PostFieldPresence.Attachments, Attachments:
        [
            new CapturedAttachment(0, "601-a", Url: "https://stub.test/media/601-a.png", OriginalFileName: "601-a.png",
                ExpectedSize: 512) { AttachmentRevisionKey = matchingRevision }
        ])]);
        Assert.Equal(beforeMatching, runtime.RememberPostIdHashDerivations);

        // Changing ExpectedSize invalidates decision reuse and forces fresh key derivation.
        MediaProviderMetadata changedProvider = new("601-a", "original", "https://stub.test/media/601-a.png", "601-a.png", 999, null, null);
        string changedRevision = MediaRevisionKeys.CreateAttachmentKey(resourceId, "601", 1, changedProvider);
        context.RememberPostIds([new CapturedPost("601", 0, PostFieldPresence.Attachments, Attachments:
        [
            new CapturedAttachment(1, "601-a", Url: "https://stub.test/media/601-a.png", OriginalFileName: "601-a.png",
                ExpectedSize: 999) { AttachmentRevisionKey = changedRevision }
        ])]);
        Assert.Equal(beforeMatching + 1, runtime.RememberPostIdHashDerivations);
    }

    private static ThreadContentContext GetContext(BaseThread thread) =>
        (ThreadContentContext)typeof(BaseThread).GetField("_content", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(thread)!;

    private sealed class ContentProbeThread(IBoard board, Uri uri) : ProbeThread(board, uri)
    {
        public override bool SupportsContent => true;
    }
}
