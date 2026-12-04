using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;

namespace MeowChan.Boards.Base;

/// <summary>Reads position evidence from the provider's complete catalog, independently of discovery.</summary>
internal static class NumberedCatalogPages
{
    internal static ObservedCatalogPages? Read(ReadOnlyMemory<byte> body, DateTimeOffset now, CancellationToken token)
    {
        if (body.Span.StartsWith(System.Text.Encoding.UTF8.Preamble)) body = body[3..];
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return Read(document.RootElement, now, token);
        }
        catch (JsonException) { return null; }
    }

    internal static ObservedCatalogPages? Read(string body, DateTimeOffset now, CancellationToken token)
    {
        if (body.Length > 0 && body[0] == '\uFEFF') body = body[1..];
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return Read(document.RootElement, now, token);
        }
        catch (JsonException) { return null; }
    }

    // P-054: a board that already parsed the catalog passes its root, so one catalog page is parsed once.
    internal static ObservedCatalogPages? Read(JsonElement root, DateTimeOffset now, CancellationToken token)
    {
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return null;
        int lastPage = root.GetArrayLength();
        int expected = 0;
        var lastPageThreads = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement page in root.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (page.ValueKind != JsonValueKind.Object || !UniqueProperty(page, "page", out JsonElement number)
                || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out int actual) || actual != ++expected
                || !UniqueProperty(page, "threads", out JsonElement threads) || threads.ValueKind != JsonValueKind.Array)
                return null;
            if (actual != lastPage) continue;
            foreach (JsonElement thread in threads.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (thread.ValueKind != JsonValueKind.Object || !UniqueProperty(thread, "no", out JsonElement id)
                    || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out long value) || value <= 0) return null;
                if (thread.TryGetProperty("sticky", out JsonElement sticky)
                    && (sticky.ValueKind != JsonValueKind.Number || !sticky.TryGetInt32(out int flag) || flag != 0)) continue;
                if (!lastPageThreads.Add(value.ToString(CultureInfo.InvariantCulture))) return null;
            }
        }
        return new(lastPage, lastPageThreads, now);
    }

    private static bool UniqueProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!property.NameEquals(name)) continue;
            if (value.ValueKind != JsonValueKind.Undefined) return false;
            value = property.Value;
        }
        return value.ValueKind != JsonValueKind.Undefined;
    }
}
