using System.Net;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

// M8 (review R4 Neon), catalog part: a stored rating upgrade (a watcher or another page) did not end a running preview
// or sample transfer, and a thumbnail kept in RAM under the older claim was handed out again.
public sealed class BooruPreviewCatalogUpgradeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACatalogRatingUpgradeDropsRunningAndCachedMedia(bool sample)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        BooruCatalogStore catalog = new(profile.Path, lease);
        catalog.UpsertPost(Claim(BooruPostClaimRating.General, "g"), DateTimeOffset.UnixEpoch);
        using SuspendedTransport transport = new();
        using HttpClient client = new(transport, disposeHandler: false);
        SourceDescription source = DanbooruTestPlugin.Plugin.Describe().Sources.Single(value => value.SourceId == "danbooru");
        using BooruPreviewHttp http = new(client, source);
        BooruContentSettings rules = new(BooruPostClaimRating.Sensitive, "", []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
        // The production port resolves through the original queue; this stand-in applies the stored claim the same way.
        BooruPostView? Resolve(BooruPostView post) => catalog.TryGetPost(post.Identity)?.Post is { } stored
            && stored.Rating > BooruPostClaimRating.Sensitive ? null : post;
        BooruHostPreviewPort port = new(http, source.SourceId, content: content, resolveStored: Resolve, catalog: catalog);
        BooruPostView post = BooruUiFixtures.Post("41", sample: true);

        transport.Hold = false;
        Assert.NotNull(await ReadAsync());
        Assert.Equal(1, http.RequestCount);

        // Bytes kept in RAM under the older claim are not delivered after the upgrade, and no new request starts.
        catalog.UpsertPost(Claim(BooruPostClaimRating.Explicit, "e"), DateTimeOffset.UnixEpoch.AddSeconds(1));
        Assert.Null(await ReadAsync());
        Assert.Equal(1, http.RequestCount);

        // A transfer that is already running when the catalog learns that the post is explicit ends at once.
        catalog.UpsertPost(Claim(BooruPostClaimRating.General, "g"), DateTimeOffset.UnixEpoch.AddSeconds(2));
        transport.Hold = true;
        http.InvalidateAccess(); // drop the kept bytes so this read reaches the transport
        Task<byte[]?> running = ReadAsync();
        CancellationToken onWire = await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            catalog.UpsertPost(Claim(BooruPostClaimRating.Explicit, "e"), DateTimeOffset.UnixEpoch.AddSeconds(3));
            await BooruTestSupport.WaitAsync(() => onWire.IsCancellationRequested, "the running preview transport to be cancelled");
        }
        finally { transport.Release.TrySetResult(); }
        Assert.Null(await running.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(await ReadAsync());
        Assert.Equal(2, http.RequestCount);

        async Task<byte[]?> ReadAsync() => sample
            ? (await port.LoadSampleAsync(post, 1024 * 1024, 1024 * 1024, TimeSpan.FromSeconds(10), CancellationToken.None)).Bytes
            : await port.LoadPreviewAsync(post, CancellationToken.None);
    }

    private static BooruPostClaim Claim(BooruPostClaimRating rating, string raw) =>
        new("danbooru", "41", BooruPostClaimPresence.Rating, Rating: rating, RawRating: raw);

    private sealed class SuspendedTransport : HttpMessageHandler
    {
        internal bool Hold { get; set; }
        internal TaskCompletionSource<CancellationToken> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Hold)
            {
                Entered.TrySetResult(cancellationToken);
                // A late success after cancellation exercises the publication boundary.
                await Release.Task.ConfigureAwait(false);
            }
            return new(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(BooruUiFixtures.Png(3)) };
        }
    }
}
