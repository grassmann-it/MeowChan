using System;

namespace MeowChan.Booru;

/// <summary>The fixed public instance used by the bundled Danbooru v2 adapter.</summary>
internal static class AIBooruSource
{
    internal const string Id = "aibooru";
    internal const string Name = "AIBooru";
    internal const string MetadataHost = "aibooru.online";
    internal const string MediaHost = "cdn.aibooru.download";
    internal const string Origin = "https://" + MetadataHost + "/";

    internal static string? RestrictToGeneral(string query)
    {
        const string general = DanbooruAddress.SafeRatingTerm;
        string[] terms = query.Split(' ');
        int rating = Array.FindIndex(terms, term => term.StartsWith("rating:", StringComparison.Ordinal)
            || term.StartsWith("-rating:", StringComparison.Ordinal));
        if (rating < 0) return query + " " + general;
        if (terms[rating] == general) return query;
        if (!terms[rating].StartsWith('-') || terms[rating] == "-" + general) return null;
        terms[rating] = general;
        return string.Join(' ', terms);
    }
}
