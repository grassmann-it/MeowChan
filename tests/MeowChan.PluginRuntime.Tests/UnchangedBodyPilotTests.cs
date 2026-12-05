using System.Net;
using System.Text;
using MeowChan.Http;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

// P-098 shadow pilot: predicts unchanged 200 reads from a complete base, compares with the full result, never skips.
[Collection(nameof(UnchangedBodyPilotTests))]
public sealed class UnchangedBodyPilotTests : IDisposable
{
    private static readonly Uri Thread = new("https://chan.test/b/res/1.html");

    public UnchangedBodyPilotTests() => UnchangedBodyPilot.Reset();
    public void Dispose()
    {
        UnchangedBodyPilot.EnabledOverride = null;
        UnchangedBodyPilot.Reset();
    }

    [Fact]
    public void ThePilotIsOffUnlessASourceIsNamed()
    {
        Assert.Empty(UnchangedBodyPilot.Parse(null));
        Assert.Empty(UnchangedBodyPilot.Parse(" , "));
        Assert.Equal(new[] { "8kun", "chan" }, UnchangedBodyPilot.Parse(" 8kun ,chan").Order());
        Assert.False(UnchangedBodyPilot.IsEnabled("not-configured-" + Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public void EveryPartOfTheBaseChangesTheKey()
    {
        UnchangedBodyEvidence body = Evidence("body");
        string key = Key(body)!;
        Assert.Equal(key, Key(Evidence("body")));
        Assert.NotEqual(key, Key(Evidence("body2")));
        Assert.NotEqual(key, UnchangedBodyPilot.Key("chan", Thread, "exec2", "conf", 1, "/target", body));
        Assert.NotEqual(key, UnchangedBodyPilot.Key("chan", Thread, "exec", "conf2", 1, "/target", body));
        Assert.NotEqual(key, UnchangedBodyPilot.Key("chan", Thread, "exec", "conf", 2, "/target", body));
        Assert.NotEqual(key, UnchangedBodyPilot.Key("chan", Thread, "exec", "conf", 1, "/other", body));
        Assert.NotEqual(key, UnchangedBodyPilot.Key("other", Thread, "exec", "conf", 1, "/target", body));
        Assert.NotEqual(key, UnchangedBodyPilot.Key("chan", new Uri("https://chan.test/b/res/2.html"), "exec", "conf", 1, "/target", body));
        // An incomplete base never predicts.
        Assert.Null(UnchangedBodyPilot.Key("chan", Thread, "exec", "conf", 1, "/target", null));
        Assert.Null(UnchangedBodyPilot.Key("chan", Thread, "", "conf", 1, "/target", body));
    }

    [Fact]
    public void EvidenceCoversEndpointStatusContentTypeAndExactBytes()
    {
        Dictionary<string, string> html = new(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "text/html" };
        Dictionary<string, string> json = new(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "application/json" };
        UnchangedBodyEvidence baseline = UnchangedBodyEvidence.From(Thread, 200, html, [1, 2, 3]);
        Assert.Equal(baseline, UnchangedBodyEvidence.From(Thread, 200, html, [1, 2, 3]));
        Assert.NotEqual(baseline.Digest, UnchangedBodyEvidence.From(Thread, 200, json, [1, 2, 3]).Digest);
        Assert.NotEqual(baseline.Digest, UnchangedBodyEvidence.From(Thread, 200, html, [1, 2, 4]).Digest);
        Assert.NotEqual(baseline.Digest, UnchangedBodyEvidence.From(new Uri("https://chan.test/other"), 200, html, [1, 2, 3]).Digest);
        Assert.Equal(3, baseline.Length);
    }

    [Fact]
    public void PredictionsAreComparedWithTheFullResultAndCountedSeparately()
    {
        string result = UnchangedBodyPilot.ResultDigest(Snapshot("a"));
        string changed = UnchangedBodyPilot.ResultDigest(Snapshot("b"));
        string key = Key(Evidence("body"))!;

        UnchangedBodyPilot.Baseline? first = UnchangedBodyPilot.Observe("chan", null, key, result, 100);
        // Same key and same full result: a confirmed prediction, its body bytes are what an early exit would save.
        UnchangedBodyPilot.Baseline? second = UnchangedBodyPilot.Observe("chan", first, key, result, 100);
        // Same key, different full result (e.g. changed parser or rules outside the key): a false prediction.
        UnchangedBodyPilot.Baseline? third = UnchangedBodyPilot.Observe("chan", second, key, changed, 100);
        // Different body, same result: a missed opportunity, never a wrong decision.
        UnchangedBodyPilot.Baseline? fourth = UnchangedBodyPilot.Observe("chan", third, Key(Evidence("other"))!, changed, 50);
        // No complete base: no prediction and no new baseline.
        Assert.Null(UnchangedBodyPilot.Observe("chan", fourth, null, changed, 50));

        UnchangedBodyPilot.Snapshot counters = Assert.Single(UnchangedBodyPilot.Read());
        Assert.Equal(5, counters.Observed);
        Assert.Equal(2, counters.Predicted);
        Assert.Equal(1, counters.Confirmed);
        Assert.Equal(1, counters.FalsePredictions);
        Assert.Equal(2, counters.Missed);
        Assert.Equal(100, counters.SavedWorkerBytes);
    }

    [Fact]
    public void ValidatorsAreNotPartOfTheResult()
    {
        SourceThreadSnapshot snapshot = Snapshot("a");
        Assert.Equal(UnchangedBodyPilot.ResultDigest(snapshot),
            UnchangedBodyPilot.ResultDigest(snapshot with { Validators = new SourceValidators(EntityTag: "\"x\"") }));
    }

    [Fact]
    public async Task TheHistoryKeepsEvidenceOnlyForASingleCompleted200()
    {
        // A fresh policy per case: request pacing must not turn a first request into a deferral.
        using (Transport handler = new())
        using (HttpClient transport = new(handler, disposeHandler: false))
        using (PluginHostHttp host = new(transport, new RequestPolicyState(), [ChanSource()]))
        using (PluginHostHttp.MetadataHistory history = new())
        {
            history.ExpectBodyEvidence();
            Assert.IsType<HostHttpResponse>(await host.SendAsync(Get("/ok")));
            UnchangedBodyEvidence? evidence = history.CompletedBodyEvidence();
            Assert.NotNull(evidence);
            Assert.Equal(Encoding.UTF8.GetByteCount("same body"), evidence.Length);
            // A second request in the same operation (answered or paced) makes the read ambiguous: no evidence.
            await host.SendAsync(Get("/ok"));
            Assert.Null(history.CompletedBodyEvidence());
        }

        using (Transport handler = new())
        using (HttpClient transport = new(handler, disposeHandler: false))
        using (PluginHostHttp host = new(transport, new RequestPolicyState(), [ChanSource()]))
        using (PluginHostHttp.MetadataHistory history = new())
        {
            history.ExpectBodyEvidence();
            await host.SendAsync(Get("/missing"));
            Assert.Null(history.CompletedBodyEvidence());
        }

        using (Transport handler = new())
        using (HttpClient transport = new(handler, disposeHandler: false))
        using (PluginHostHttp host = new(transport, new RequestPolicyState(), [ChanSource()]))
        using (PluginHostHttp.MetadataHistory history = new())
        {
            // Not expected (pilot off): nothing is hashed or kept.
            Assert.IsType<HostHttpResponse>(await host.SendAsync(Get("/ok")));
            Assert.Null(history.CompletedBodyEvidence());
        }
    }

    private static HostHttpRequest Get(string path) => new("chan", HostHttpMethod.Get, new Uri("https://chan.test" + path));

    private static UnchangedBodyEvidence Evidence(string body)
        => UnchangedBodyEvidence.From(Thread, 200, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(body));

    private static string? Key(UnchangedBodyEvidence evidence)
        => UnchangedBodyPilot.Key("chan", Thread, "exec", "conf", 1, "/target", evidence);

    private static SourceThreadSnapshot Snapshot(string text) => new(new SourceThreadId("chan", "b", "1"), Thread, "title",
        SourceThreadState.Active, [new SourcePost("1", 0, SourceFieldPresence.Text, Text: text, TextFormat: SourceTextFormat.Html)]);

    private static SourceDescription ChanSource() => new(
        "chan", "Chan", new("https://chan.test/"),
        SourceCapabilities.ThreadRead, [],
        [new("chan.test", HttpHostPurpose.Metadata)], new("1", []));

    private sealed class Transport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            HttpStatusCode status = request.RequestUri!.AbsolutePath == "/missing" ? HttpStatusCode.NotFound : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent("same body") });
        }
    }
}
