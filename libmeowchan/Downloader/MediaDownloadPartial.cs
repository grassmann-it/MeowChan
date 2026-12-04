namespace MeowChan.Downloader;

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using MeowChan.Persistence;

internal sealed record MediaRangeValidator(Uri Uri, long Length, EntityTagHeaderValue? ETag, DateTimeOffset? LastModified)
{
    internal static MediaRangeValidator? FromResponse(HttpResponseMessage response, Uri requestedUri)
    {
        if (response.StatusCode != HttpStatusCode.OK || !HasIdentityEncoding(response)
            || response.Content.Headers.ContentLength is not long length || length <= 0) return null;
        Uri uri = response.RequestMessage?.RequestUri ?? requestedUri;
        EntityTagHeaderValue? tag = response.Headers.ETag;
        if (tag is { IsWeak: false } && tag != EntityTagHeaderValue.Any)
            return new(uri, length, tag, null);
        // RFC 9110 permits a date in If-Range only when there is no ETag and
        // the HTTP date is strong. The response Date supplies that evidence.
        if (tag == null && response.Content.Headers.LastModified is { } modified
            && response.Headers.Date is { } date && date - modified >= TimeSpan.FromMinutes(1))
            return new(uri, length, null, modified);
        return null;
    }

    internal void SetRange(HttpRequestMessage request, long offset)
    {
        request.Headers.Range = new RangeHeaderValue(offset, null);
        request.Headers.IfRange = ETag != null ? new RangeConditionHeaderValue(ETag) : new RangeConditionHeaderValue(LastModified!.Value);
    }

    internal bool MatchesTail(HttpResponseMessage response, Uri requestedUri, long offset)
    {
        HttpContentHeaders headers = response.Content.Headers;
        ContentRangeHeaderValue? range = headers.ContentRange;
        return response.StatusCode == HttpStatusCode.PartialContent && HasIdentityEncoding(response)
            && (response.RequestMessage?.RequestUri ?? requestedUri) == Uri
            && range != null && string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            && range.From == offset && range.To == Length - 1 && range.Length == Length
            && (headers.ContentLength == null || headers.ContentLength == Length - offset)
            && !string.Equals(headers.ContentType?.MediaType, "multipart/byteranges", StringComparison.OrdinalIgnoreCase)
            && (ETag != null ? ETag.Equals(response.Headers.ETag)
                : headers.LastModified == null || LastModified == headers.LastModified);
    }

    private static bool HasIdentityEncoding(HttpResponseMessage response)
        => response.Content.Headers.ContentEncoding.All(encoding =>
            string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase));
}

internal sealed record MediaDownloadPartial(string Path, DownloadItem Item, string Revision,
    MediaRangeValidator Validator, RegularProfileFileIdentity Identity)
{
    internal long Offset => Identity.Size;
}

internal sealed class ResumeMediaFromStartException : Exception { }
