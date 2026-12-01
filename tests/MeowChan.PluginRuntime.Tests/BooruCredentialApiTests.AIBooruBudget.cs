using System.Net;
using MeowChan.Booru;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

public sealed partial class BooruCredentialApiTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AIBooruApiRetryAfterFencesParallelJobsAndCdnUntilExpiry(bool httpDate)
    {
        SourceDescription source = AIBooruBudgetSource();
        using Rig rig = new(source);
        using BooruPreviewHttp previews = new(rig.Client, source, rig.Http);
        TimeSpan spacing = BooruHostHttp.MinimumStartSpacing;
        TimeSpan pause = TimeSpan.FromSeconds(90);
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));

        DateTimeOffset retryAt = rig.Clock.GetUtcNow() + spacing + pause;
        rig.Network.Reply = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = httpDate ? new(retryAt) : new(pause) }
        };
        Task<HostHttpResult> throttling = rig.SendAsync(source);
        await rig.Clock.WaitForTimerAsync(spacing, Timeout);
        Task<HostHttpResult> watcher = rig.SendAsync(source, watcher: true, before: "42");
        Task<byte[]?> preview = previews.LoadAsync(AIBooruMedia("preview"));
        Task<byte[]?> sample = previews.LoadSampleAsync(AIBooruMedia("sample"), 128, 128);
        Assert.Single(rig.Network.Requests);
        rig.Clock.Advance(spacing);

        var deferred = Assert.IsType<HostHttpDeferred>(await throttling.WaitAsync(Timeout));
        Assert.Equal("booru-cooldown", deferred.ReasonCode);
        Assert.Equal(429, deferred.HttpStatusCode);
        Assert.Equal(retryAt, deferred.RetryAt);
        Assert.Equal(deferred, await watcher.WaitAsync(Timeout));
        Assert.Null(await preview.WaitAsync(Timeout));
        Assert.Null(await sample.WaitAsync(Timeout));
        Assert.Equal(2, rig.Network.Requests.Count);

        rig.Network.Reply = () => Json("[]");
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(rig.Danbooru).WaitAsync(Timeout));
        rig.Network.Reply = AIBooruSyntheticMedia;
        using BooruPreviewHttp danbooruPreview = new(rig.Client, rig.Danbooru, rig.Http);
        Assert.NotNull(await danbooruPreview.LoadAsync(new("https://cdn.test/other.gif")).WaitAsync(Timeout));

        rig.Clock.Advance(pause - spacing);
        Assert.Null(await previews.LoadAsync(AIBooruMedia("preview")).WaitAsync(Timeout));
        // Use the original-media redirect and request-policy wrappers, as the desktop binding does.
        using HttpClient originals = PluginOriginalMediaHttp.CreateClient(rig.Client, source, rig.Policy, null,
            (request, token) => rig.Http.SendMediaAsync(source, request.RequestUri!,
                () => rig.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token), waitForCooldown: true, token));
        Uri originalUrl = AIBooruMedia("original");
        Task<HttpResponseMessage> original = originals.GetAsync(originalUrl, HttpCompletionOption.ResponseHeadersRead);
        await rig.Clock.WaitForTimerAsync(spacing, Timeout);
        Assert.False(original.IsCompleted);
        Assert.Equal(4, rig.Network.Requests.Count);

        rig.Clock.Advance(spacing);
        using HttpResponseMessage response = await original.WaitAsync(Timeout);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(retryAt, rig.Clock.GetUtcNow());
        Assert.Equal(5, rig.Network.Requests.Count);
        Assert.Equal(originalUrl, rig.Network.Requests[^1].Uri);
        Assert.Null(rig.Network.Requests[^1].Auth);
    }

    [Fact]
    public async Task AIBooruCdnSharesRequestSpacingWithTheApiAndItsRetry()
    {
        SourceDescription source = AIBooruBudgetSource();
        using Rig rig = new(source);
        using BooruPreviewHttp previews = new(rig.Client, source, rig.Http);
        await rig.SaveAsync(source);
        await rig.GrantAsync(source, BooruAccountGrant.Foreground);
        TimeSpan spacing = BooruHostHttp.MinimumStartSpacing;
        TimeSpan retry = TimeSpan.FromSeconds(4);
        rig.Network.Reply = () => rig.Network.Requests.Count == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Headers = { RetryAfter = new(retry) } }
            : Json("[]");
        Task<HostHttpResult> metadata = rig.SendAsync(source);
        await rig.Clock.WaitForTimerAsync(retry, Timeout);
        Uri previewUrl = AIBooruMedia("preview");
        Task<byte[]?> preview = previews.LoadAsync(previewUrl);
        Assert.Single(rig.Network.Requests);

        rig.Clock.Advance(retry);
        Assert.IsType<HostHttpResponse>(await metadata.WaitAsync(Timeout));
        Assert.Equal(2, rig.Network.Requests.Count);
        Assert.False(preview.IsCompleted);
        await rig.Clock.WaitForTimerAsync(spacing, Timeout);
        rig.Network.Reply = AIBooruSyntheticMedia;
        Uri sampleUrl = AIBooruMedia("sample");
        Task<byte[]?> sample = previews.LoadSampleAsync(sampleUrl, 128, 128);

        rig.Clock.Advance(spacing);
        Assert.NotNull(await preview.WaitAsync(Timeout));
        Assert.Equal(3, rig.Network.Requests.Count);
        Assert.False(sample.IsCompleted);
        await rig.Clock.WaitForTimerAsync(spacing, Timeout);
        Task<HostHttpResult> watcher = rig.SendAsync(source, watcher: true);

        rig.Clock.Advance(spacing);
        Assert.NotNull(await sample.WaitAsync(Timeout));
        Assert.Equal(4, rig.Network.Requests.Count);
        Assert.False(watcher.IsCompleted);
        await rig.Clock.WaitForTimerAsync(spacing, Timeout);
        rig.Network.Reply = () => Json("[]");

        rig.Clock.Advance(spacing);
        Assert.IsType<HostHttpResponse>(await watcher.WaitAsync(Timeout));
        Assert.Collection(rig.Network.Requests,
            request => { Assert.Equal(AIBooruSource.MetadataHost, request.Uri.IdnHost); Assert.StartsWith("Basic ", request.Auth); },
            request => { Assert.Equal(AIBooruSource.MetadataHost, request.Uri.IdnHost); Assert.StartsWith("Basic ", request.Auth); },
            request => { Assert.Equal(previewUrl, request.Uri); Assert.Null(request.Auth); },
            request => { Assert.Equal(sampleUrl, request.Uri); Assert.Null(request.Auth); },
            request => { Assert.Equal(AIBooruSource.MetadataHost, request.Uri.IdnHost); Assert.Null(request.Auth); });
    }

    [Fact]
    public async Task AIBooruCdn429SetsTheApiCooldown()
    {
        SourceDescription source = AIBooruBudgetSource();
        using Rig rig = new(source);
        using BooruPreviewHttp previews = new(rig.Client, source, rig.Http);
        rig.Network.Reply = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests);

        Assert.Null(await previews.LoadAsync(AIBooruMedia("preview")).WaitAsync(Timeout));
        rig.Network.Reply = () => Json("[]");
        var deferred = Assert.IsType<HostHttpDeferred>(await rig.SendAsync(source, postId: "42").WaitAsync(Timeout));
        Assert.Equal(429, deferred.HttpStatusCode);
        Assert.Equal(rig.Clock.GetUtcNow() + BooruHostHttp.MinimumCooldown, deferred.RetryAt);
        Assert.Null(await previews.LoadSampleAsync(AIBooruMedia("sample"), 128, 128).WaitAsync(Timeout));
        Assert.Equal(AIBooruSource.MediaHost, Assert.Single(rig.Network.Requests).Uri.IdnHost);
    }

    private static SourceDescription AIBooruBudgetSource() =>
        InProcessDanbooruWorker.Plugin.Describe().Sources.Single(source => source.SourceId == AIBooruSource.Id);

    private static Uri AIBooruMedia(string name) => new($"https://{AIBooruSource.MediaHost}/{name}.gif");

    private static HttpResponseMessage AIBooruSyntheticMedia() => new(HttpStatusCode.OK)
        { Content = new ByteArrayContent("GIF89a"u8.ToArray()) };
}
