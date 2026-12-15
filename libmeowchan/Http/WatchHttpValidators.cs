using System;
using System.Net.Http;
using System.Net.Http.Headers;

namespace MeowChan.Http;

internal sealed record WatchHttpValidators(string? EntityTag, DateTimeOffset? LastModified, string? ProviderRevision = null)
{
    internal bool IsConditional => EntityTag != null || LastModified != null;

    internal static string? ValidEntityTag(string? value)
        => EntityTagHeaderValue.TryParse(value, out var tag) && tag.Tag != "*" ? tag.ToString() : null;

    internal static WatchHttpValidators FromResponse(HttpResponseMessage response)
        => new(ValidEntityTag(response.Headers.ETag?.ToString()), response.Content.Headers.LastModified);

    internal void Apply(HttpRequestMessage request)
    {
        if (EntityTag is { } tag) request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(tag));
        request.Headers.IfModifiedSince = LastModified;
    }

    internal WatchHttpValidators MergeNotModified(WatchHttpValidators? previous)
        => new(EntityTag ?? previous?.EntityTag, LastModified ?? previous?.LastModified,
            ProviderRevision ?? previous?.ProviderRevision);
}
