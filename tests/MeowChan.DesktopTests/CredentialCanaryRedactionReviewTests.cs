using System.Net;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class CredentialCanaryRedactionReviewTests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public CredentialCanaryRedactionReviewTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose() => Texts.SetLanguage(_previousLanguage);

    [Fact]
    public void ForeignUrlBeforeDanbooruUrlIsPreservedWhileTheRelevantAddressIsRedacted()
    {
        Canaries canaries = new();
        string foreign = "https://foreign.invalid/path/danbooru.donmai.us/is-not-the-host";
        string relevant = canaries.Url("danbooru.donmai.us");
        string input = "prefix " + foreign + " then " + relevant + " trailing context";

        string output = DesktopLog.RedactText(input);

        Assert.Contains(foreign, output);
        Assert.Contains("prefix", output);
        Assert.Contains("then [Danbooru address]", output);
        Assert.DoesNotContain(canaries.Secret, output);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    [InlineData("HTTP")]
    public void LongSingleSchemePrefixIsUnchangedAndFinalRelevantUrlIsStillRedacted(string scheme)
    {
        // A single-scheme run also exercises the absent-other-scheme search path.
        // No timing assertion: algorithmic bounds must not depend on machine load.
        string prefix = string.Concat(Enumerable.Repeat($"{scheme}://foreign.invalid/path ", 2048));
        Assert.Equal(prefix, DesktopLog.RedactText(prefix));
        string input = prefix + $"{scheme}://danbooru.donmai.us/posts?api_key=CANARY-SUFFIX\nnext line";
        Assert.Equal(prefix + "[Danbooru address]\nnext line", DesktopLog.RedactText(input));
    }

    [Fact]
    public void LineRemainderIsConsumedOnlyAfterAnActualDanbooruAuthority()
    {
        const string foreign = "https://foreign.invalid/notes/danbooru.donmai.us";
        string input = foreign + " and ordinary context";

        Assert.Equal(input, DesktopLog.RedactText(input));
    }

    [Fact]
    public void UnencodedSpacesInRelevantQueryStillCannotLeaveTheSecretBehind()
    {
        Canaries canaries = new();
        string input = "failure: " + canaries.Url("safebooru.donmai.us")
            .Replace("tags=cat&", "tags=cat dog&", StringComparison.Ordinal) + " trailing context";

        string output = DesktopLog.RedactText(input);

        Assert.Contains("failure: [Danbooru address]", output);
        Assert.DoesNotContain(canaries.Secret, output);
    }

    [Fact]
    public void GelbooruDapiAddressIsRedactedInLogsAndDiagnostics()
    {
        Canaries canaries = new();
        const string userId = "987654321012";
        const string foreign = "https://foreign.invalid/notes/gelbooru.com";
        string url = $"https://GELBOORU.COM/index.php?page=dapi&s=post&q=index&tags=cat dog&api_key={canaries.Secret}&user_id={userId}";
        string input = $"earlier {foreign} failure {url}\nnext line";

        Assert.Equal($"earlier {foreign} failure [Gelbooru address]\nnext line", DesktopLog.RedactText(input));
        Assert.EndsWith("[Gelbooru address]", DiagnosticFailurePresentation.WatchUrl(url));
        FailureInfo failure = new(FailureKind.Http, url, HttpStatusCode.Unauthorized);
        string detail = DiagnosticFailurePresentation.Line(failure, DiagnosticOperation.Thread);
        Assert.Contains("[Gelbooru address]", detail);
        Assert.DoesNotContain(canaries.Secret, detail);
        Assert.DoesNotContain(userId, detail);
    }

    [Fact]
    public void SharedDiagnosticPresentationRedactsMessagesAndCodesWithoutMutatingFailureFacts()
    {
        Canaries canaries = new();
        string url = canaries.Url("safebooru.donmai.us");
        FailureInfo failure = new(FailureKind.Http, "producer failure: " + url, HttpStatusCode.Unauthorized)
        {
            DiagnosticCode = "producer-code: " + url
        };
        RequestPolicyProgress progress = new(RequestPolicyPhase.Sending, TimeSpan.Zero, 1);

        string[] outputs =
        {
            DiagnosticFailurePresentation.WatchUrl(url),
            DiagnosticFailurePresentation.Line(failure, DiagnosticOperation.Thread),
            DiagnosticFailurePresentation.Inspector(failure, DiagnosticOperation.Thread),
            DiagnosticFailurePresentation.Format(failure, DiagnosticOperation.Thread, progress),
            DiagnosticFailurePresentation.FormatRequest(DiagnosticOperation.Thread, progress, "status: " + url),
            DiagnosticFailurePresentation.FormatWork(new ThreadWorkSnapshot(
                url, WorkIntent.Watching, ThreadSourceStateValue.Active, null, false, Array.Empty<MediaWork>()),
                "durable detail: " + url)
        };

        Assert.All(outputs, output =>
        {
            Assert.Contains("[Danbooru address]", output);
            Assert.DoesNotContain(canaries.Secret, output);
        });
        Assert.Contains(canaries.Secret, failure.Message);
        Assert.Contains(canaries.Secret, failure.DiagnosticCode!);
    }

    private sealed class Canaries
    {
        public string Secret { get; } = "MCCANARY-REVIEW-" + Guid.NewGuid().ToString("N");

        public string Url(string host) =>
            $"https://review-user:{Secret}@{host}/posts?tags=cat&api_key={Secret}";
    }
}
