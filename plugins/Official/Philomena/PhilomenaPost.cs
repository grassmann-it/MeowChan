using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using MeowChan.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialSources.Philomena;

internal static class PhilomenaPost
{
    internal static BooruPost Read(JsonElement value)
    {
        JsonElement image = UniqueObject(value);
        long number = Long(image, "id") ?? 0;
        string id = number.ToString(CultureInfo.InvariantCulture);
        if (!DerpibooruRules.ValidId(id) || !image.TryGetProperty("hidden_from_users", out JsonElement hidden)
            || hidden.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new JsonException();

        BooruPostId identity = new(DerpibooruRules.SourceId, id);
        Uri page = new("https://" + DerpibooruRules.Host + DerpibooruRules.ImagePath + id);
        JsonElement created = Property(image, "created_at");
        DateTimeOffset? time = created.ValueKind == JsonValueKind.String && created.TryGetDateTimeOffset(out DateTimeOffset date) ? date : null;
        BooruFieldPresence fields = BooruFieldPresence.IsDeleted | BooruFieldPresence.Rating | BooruFieldPresence.Media
            | BooruFieldPresence.Tags | BooruFieldPresence.SourceClaim | BooruFieldPresence.Score | BooruFieldPresence.FavoriteCount;
        if (time is not null) fields |= BooruFieldPresence.CreatedAt;
        if (hidden.ValueKind == JsonValueKind.True)
            return new(identity, fields, page, time, Tags: [], Media: [], IsDeleted: true);

        IReadOnlyList<BooruTag> tags = ReadTags(Property(image, "tags"));
        string? raw = DerpibooruRules.RatingOf(tags.Select(tag => tag.Name));
        BooruRating rating = DerpibooruRules.RatingRank(raw) switch
        {
            1 => BooruRating.General,
            2 => BooruRating.Sensitive,
            3 => BooruRating.Questionable,
            4 => BooruRating.Explicit,
            _ => BooruRating.Unknown
        };
        JsonElement spoilered = Property(image, "spoilered");
        IReadOnlyList<BooruMediaVariant> media = rating == BooruRating.Unknown
            || Property(image, "thumbnails_generated").ValueKind != JsonValueKind.True
            || spoilered.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False) ? [] : ReadMedia(image, id);
        int? faves = Integer(image, "faves");
        return new(identity, fields, page, time, rating, raw, Integer(image, "score"), faves >= 0 ? faves : null,
            tags, media, ReadSource(image));
    }

    private static IReadOnlyList<BooruTag> ReadTags(JsonElement tags)
    {
        if (tags.ValueKind != JsonValueKind.Array || tags.GetArrayLength() > 4096) throw new JsonException();
        List<BooruTag> result = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (JsonElement value in tags.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text
                || Encoding.UTF8.GetByteCount(text) > 256
                || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) && c != ' ')) throw new JsonException();
            string name = text.Replace(' ', '_');
            if (!names.Add(name)) continue;
            // Only a non-empty, non-whitespace artist: suffix establishes Artist; the prefix stays in Name.
            bool artist = text.StartsWith("artist:", StringComparison.OrdinalIgnoreCase)
                && HasNonWhiteSpace(text.AsSpan("artist:".Length));
            result.Add(new(name, artist ? BooruTagCategory.Artist : BooruTagCategory.Unknown));
        }
        return result;
    }

    private static bool HasNonWhiteSpace(ReadOnlySpan<char> value)
    {
        foreach (char character in value)
            if (!char.IsWhiteSpace(character)) return true;
        return false;
    }

    private static IReadOnlyList<BooruMediaVariant> ReadMedia(JsonElement image, string id)
    {
        JsonElement representations = Property(image, "representations");
        if (representations.ValueKind != JsonValueKind.Object) return [];
        UniqueObject(representations);
        Uri? original = Cdn(Text(representations, "full"), id, "full") ?? Cdn(Text(image, "view_url"), id, "full");
        Uri? preview = Representation("thumb") ?? Representation("thumb_small") ?? Representation("thumb_tiny");
        Uri? sample = Representation("large") ?? Representation("medium");
        List<BooruMediaVariant> variants = [];
        if (original is not null)
        {
            long? size = Long(image, "size");
            // Only a separately supplied MD5 can satisfy the original queue. Philomena's documented hash is SHA-512.
            string? hex = Text(image, "md5");
            string? md5 = hex is { Length: 32 } && hex.All(char.IsAsciiHexDigit)
                ? Convert.ToBase64String(Convert.FromHexString(hex)) : null;
            int? width = Integer(image, "width"), height = Integer(image, "height");
            string? extension = Text(image, "format")?.ToLowerInvariant();
            variants.Add(new(BooruMediaRole.Original, original,
                extension is "gif" or "jpg" or "jpeg" or "png" or "svg" or "webm" ? "." + extension : null,
                size > 0 ? size : null, width > 0 ? width : null, height > 0 ? height : null, md5));
        }
        if (preview is not null) variants.Add(new(BooruMediaRole.Preview, preview));
        if (sample is not null && sample != preview) variants.Add(new(BooruMediaRole.Sample, sample));
        return variants;

        Uri? Representation(string name) => Cdn(Text(representations, name), id, name);
    }

    private static string? ReadSource(JsonElement image)
    {
        JsonElement urls = Property(image, "source_urls");
        if (urls.ValueKind == JsonValueKind.Array)
            foreach (JsonElement value in urls.EnumerateArray())
                if (value.ValueKind == JsonValueKind.String && HttpsSource(value.GetString()) is { } source)
                    return source;

        return HttpsSource(Text(image, "source_url"));
    }

    private static string? HttpsSource(string? text)
    {
        if (text is not { Length: > 0 and <= 2048 } || text.Any(char.IsControl)
            || !Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.UserInfo.Length != 0 || !uri.IsDefaultPort
            || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0) return null;
        if (uri.Scheme == "http") uri = new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri;
        return uri.AbsoluteUri.Length <= 2048 ? uri.AbsoluteUri : null;
    }

    private static Uri? Cdn(string? text, string id, string representation)
    {
        if (text is not { Length: > 0 and <= 2048 } || text.Any(char.IsControl)
            || !Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Scheme != "https"
            || uri.IdnHost != DerpibooruRules.MediaHost || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.Fragment.Length != 0 || uri.Query.Length != 0 || !uri.AbsolutePath.StartsWith("/img/", StringComparison.Ordinal))
            return null;
        string[] segments = uri.AbsolutePath["/img/".Length..].Split('/');
        if (segments.Length != 5) return null;
        int dot = segments[4].LastIndexOf('.');
        if (dot <= 0) return null;
        string file = segments[4][..dot];
        if (segments[0] is "view" or "download")
            return representation == "full" && (file == id || file.StartsWith(id + "__", StringComparison.Ordinal)) ? uri : null;
        return segments[3] == id && file == representation ? uri : null;
    }

    internal static JsonElement UniqueObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new JsonException();
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!names.Add(property.Name)) throw new JsonException();
        return value;
    }

    private static JsonElement Property(JsonElement value, string name) =>
        value.TryGetProperty(name, out JsonElement item) ? item : default;

    private static string? Text(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } item ? item.GetString() : null;

    private static int? Integer(JsonElement value, string name) =>
        Long(value, name) is long number && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;

    private static long? Long(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.Number } item && item.TryGetInt64(out long number) ? number : null;
}
