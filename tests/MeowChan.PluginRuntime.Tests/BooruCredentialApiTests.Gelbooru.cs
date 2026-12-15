using System.Net;
using System.Text;
using System.Text.Json;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginProtocol;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

public sealed partial class BooruCredentialApiTests
{
    private const string GelbooruUserId = "1280";

    [Theory]
    [InlineData("""[{"id":1280,"width":1280,"height":720,"rating":"general","tags":"scenery"}]""", null)]
    [InlineData("""{"@attributes":{"count":1280,"limit":1,"offset":0},"post":[{"id":1280,"score":1280,"width":"1280"}]}""", null)]
    [InlineData("""{"post":{"id":"12\u00380","width":1280,"height":720}}""", GelbooruUserId)]
    [InlineData("""{"post":[{"id":42,"creator_id":1280,"preview_width":"1280","preview_height":1280}]}""", null)]
    public async Task GelbooruPublicNumbersMayCoincideWithTheAccountId(string body, string? postId)
    {
        SourceDescription source = Rig.Gelbooru();
        using Rig rig = new(source);
        await rig.SaveAsync(source, GelbooruUserId);
        await rig.GrantAsync(source, BooruAccountGrant.Foreground);
        rig.Network.Reply = () => Json(body);

        HostHttpResponse result = Assert.IsType<HostHttpResponse>(await rig.SendAsync(source, postId: postId).WaitAsync(Timeout));
        Uri sent = Assert.Single(rig.Network.Requests).Uri;
        Assert.Equal(GelbooruUserId, Value(sent, "user_id"));
        Assert.Equal(Canary, Value(sent, "api_key"));
        Assert.Null(Value(result.FinalUri, "api_key"));
        Assert.Null(Value(result.FinalUri, "user_id"));

        var worker = Assert.IsType<HostHttpResponse>(WireJson.Read<HostHttpResult>(await WorkerHttpReplyAsync(result)));
        Assert.Equal(body, Encoding.UTF8.GetString(worker.Body));
        Assert.Equal(result.FinalUri, worker.FinalUri);
    }

    [Theory]
    [InlineData("key")]
    [InlineData("auth-url")]
    [InlineData("encoded-auth-url")]
    [InlineData("html-tag-key")]
    [InlineData("etag")]
    [InlineData("user-id-text")]
    [InlineData("user-id-url")]
    [InlineData("user-id-field")]
    [InlineData("nested-id")]
    [InlineData("error-status")]
    public async Task GelbooruRejectsEchoesEvenWithCoincidingPublicNumbers(string echo)
    {
        SourceDescription source = Rig.Gelbooru();
        using Rig rig = new(source);
        await rig.SaveAsync(source, GelbooruUserId);
        await rig.GrantAsync(source, BooruAccountGrant.Foreground);
        rig.Network.Reply = () =>
        {
            string authUrl = rig.Network.Requests[^1].Uri.AbsoluteUri;
            string body = echo switch
            {
                "key" => "\"source\":" + JsonSerializer.Serialize(Canary),
                "auth-url" => "\"source\":" + JsonSerializer.Serialize(authUrl),
                "encoded-auth-url" => "\"source\":" + JsonSerializer.Serialize(Convert.ToBase64String(Encoding.UTF8.GetBytes(authUrl))),
                "html-tag-key" => "\"tags\":" + JsonSerializer.Serialize(string.Concat(Canary.Select(character => $"&#{(int)character};"))),
                "user-id-text" => "\"tags\":\"user " + GelbooruUserId + "\"",
                "user-id-url" => "\"source\":\"https://gelbooru.com/index.php?user_id=" + GelbooruUserId + "\"",
                "user-id-field" => "\"user_id\":" + GelbooruUserId,
                "nested-id" => "\"nested\":{\"id\":" + GelbooruUserId + "}",
                _ => "\"rating\":\"general\""
            };
            var response = Json($$"""{"post":[{"id":{{GelbooruUserId}},"width":{{GelbooruUserId}},{{body}}}]}""");
            if (echo == "etag") response.Headers.TryAddWithoutValidation("ETag", "\"" + authUrl + "\"");
            if (echo == "error-status") response.StatusCode = HttpStatusCode.BadRequest;
            return response;
        };

        HostHttpResult result = await rig.SendAsync(source).WaitAsync(Timeout);
        Assert.Equal("http-network", Failure(result));
        JsonElement reply = await WorkerHttpReplyAsync(result);
        Assert.Equal("http-network", Failure(WireJson.Read<HostHttpResult>(reply)));
        string ipc = reply.GetRawText();
        Assert.DoesNotContain("api_key", ipc, StringComparison.Ordinal);
        Assert.DoesNotContain("user_id", ipc, StringComparison.Ordinal);
        Assert.DoesNotContain(GelbooruUserId, ipc, StringComparison.Ordinal);
        Assert.DoesNotContain(Canary, ipc, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1280")]
    [InlineData("\"12\\u00380\"")]
    public async Task GelbooruNeverExemptsTheKeyInANumericField(string width)
    {
        SourceDescription source = Rig.Gelbooru();
        using Rig rig = new(source);
        await rig.SaveAsync(source, GelbooruUserId, apiKey: GelbooruUserId);
        await rig.GrantAsync(source, BooruAccountGrant.Foreground);
        rig.Network.Reply = () => Json($$"""[{"id":42,"width":{{width}}}]""");

        Assert.Equal("http-network", Failure(await rig.SendAsync(source).WaitAsync(Timeout)));
    }
}
