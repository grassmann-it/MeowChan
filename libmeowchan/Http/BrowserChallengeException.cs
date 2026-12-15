namespace MeowChan.Http;

using System;
using System.Linq;
using System.Net;
using System.Net.Http;

internal sealed class BrowserChallengeException(HttpStatusCode observedStatus) : HttpRequestException(Description)
{
    internal const string Code = "browser-challenge";
    internal const string Description = "The site requires a browser check. Try again later.";

    // Not HttpRequestException.StatusCode: a challenged 404 is not a missing file,
    // and a challenged 429/503 must not enter the ordinary HTTP retry path.
    internal HttpStatusCode ObservedStatus { get; } = observedStatus;

    internal static bool IsChallenge(HttpResponseMessage response) =>
        response.Headers.TryGetValues("cf-mitigated", out var values)
        && values.Any(value => string.Equals(value.Trim(), "challenge", StringComparison.OrdinalIgnoreCase));

    internal static void ThrowIfPresent(HttpResponseMessage response)
    {
        if (IsChallenge(response)) throw new BrowserChallengeException(response.StatusCode);
    }
}
