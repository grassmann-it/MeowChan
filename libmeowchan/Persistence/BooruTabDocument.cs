using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Http;

namespace MeowChan.Persistence;

/// <summary>Projects every supported on-disk tab format onto the same typed draft boundary.</summary>
internal static class BooruTabDocument
{
    internal const int Version = 3;
    internal const int MaximumTabs = 33;
    internal const int DefaultPages = 5;
    internal const string FileName = "booru-search-tabs.json";
    internal const string TitlesFileName = "booru-tab-titles.json";
    internal const string AIBooruGeneralOnlyMember = "aiBooruGeneralOnly";
    internal const int MaximumFileBytes = 16 * 1024 * 1024;
    internal const int MaximumTitlesBytes = 64 * 1024;

    // On-disk values of BooruInputMode in all supported formats.
    private const int TagsMode = 0;
    private const int PostMode = 1;

    internal static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 16, AllowDuplicateProperties = false };
    internal static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 16
    };

    private static readonly string[] TargetMembers = ["sourceId", "instanceId", "postId", "query", "page", "mode", "isEnd",
        "empty", "rows", "maximumPage", "postsPerPage", "lastResultPage", "customTitle", "isSafebooru", "input", "draft",
        AIBooruGeneralOnlyMember];

    internal static JsonObject Parse(string text) => JsonNode.Parse(text, documentOptions: DocumentOptions) as JsonObject
        ?? throw InvalidDocument();

    internal static bool IsUnsupported(JsonObject root) => Integer(root, "version") > Version || Integer(root, "Version") > 1
        || Integer(root, "version") == 1 && String(root, "providerId") is { } source
            && BooruPostKey.IsToken(source) && source != DanbooruPostReference.ProviderId;

    internal static bool Normalize(JsonObject root)
    {
        int? version = Integer(root, "version");
        int? scopedVersion = Integer(root, "Version");
        if (version > Version || scopedVersion > 1)
            throw new InvalidDataException($"The profile file '{FileName}' uses unsupported format {(version > Version ? version : scopedVersion)}.");

        JsonObject state;
        if (version is 2 or Version)
        {
            CheckMembers(root, "version", "state");
            state = root["state"] as JsonObject ?? throw InvalidDocument();
        }
        else
        {
            state = scopedVersion == 1 ? ConvertScoped(root) : version == 1 ? ConvertUnscoped(root) : throw InvalidDocument();
            root.Clear();
            root["state"] = state;
        }

        CheckMembers(state, "activeIndex", "tabs", "startDraft");
        JsonArray tabs = ReadTabs(state);
        if (Integer(state, "activeIndex") is not int active || active < 0 || active >= tabs.Count
            || state["startDraft"] is not null && (tabs.Count != 1 || tabs[0] is not null))
            throw InvalidDocument();
        bool changed = version != Version;
        changed |= NormalizeTarget(state["startDraft"], legacy: version != Version, start: true);
        foreach (JsonNode? tab in tabs) changed |= NormalizeTarget(tab, legacy: version != Version);
        if (changed) root["version"] = Version;
        return changed;
    }

    /// <summary>
    /// Whether written tab caches pass through the profile's content filter. Ready rules filter; unreadable or newer
    /// rules fail closed through their filter. A profile without a document (older releases, before the first choice)
    /// keeps its cached rows: they predate any choice and stay hidden until the user confirms one.
    /// </summary>
    internal static bool RedactsCachedRows(BooruContentProfileState state) => state != BooruContentProfileState.Missing;

    // Called after normalization. The SDK's persisted enums have the same numeric values as the
    // corresponding archive enums. Only the claims used by the content policy are needed here.
    internal static bool RedactCachedRows(JsonObject document, BooruContentFilter filter) =>
        RedactCachedRows(document, claim => filter.Evaluate(claim).IsAllowed);

    /// <summary>Redacts with the newer evidence of the profile's catalog and pending fence; null catalog: nothing passes.</summary>
    internal static bool RedactCachedRows(JsonObject document, BooruContentFilter filter, BooruCatalogSnapshot? catalog) =>
        RedactCachedRows(document, claim => catalog?.AllowsCachedClaim(claim, filter) == true);

    internal static bool RedactCachedRows(JsonObject document, Func<BooruPostClaim, bool> allows)
    {
        bool changed = false;
        foreach (JsonNode? node in ReadTabs((JsonObject)document["state"]!))
        {
            if (node is not JsonObject target || target["rows"] is not JsonArray rows) continue;
            string source = String(target, "sourceId") ?? DanbooruPostReference.ProviderId;
            string instance = String(target, "instanceId") ?? BooruPostKey.DefaultInstance;
            for (int index = 0; index < rows.Count; index++)
            {
                if (rows[index] is not JsonObject row || row["post"] is not JsonObject post || post["id"] is not JsonObject id
                    || String(id, "sourceId") != source || String(id, "postId") is not { } postId
                    || !new BooruPostKey(source, instance, postId).IsValid)
                    throw InvalidDocument();
                if ((id.Count == 2 && IsKeyOnly(row, post)) || AllowsCachedPost(post, source, instance, postId, allows)) continue;
                rows[index] = new JsonObject
                {
                    ["post"] = new JsonObject
                    {
                        ["id"] = new JsonObject { ["sourceId"] = source, ["postId"] = postId },
                        ["fields"] = 0
                    },
                    ["preview"] = null
                };
                changed = true;
            }
        }
        return changed;
    }

    internal static System.Collections.Generic.IEnumerable<(BooruPostKey, BooruPostClaimPresence)> CachedContent(string directory)
    {
        byte[]? bytes = RegularProfileFile.ReadBoundedBytes(Path.Combine(directory, FileName), MaximumFileBytes);
        if (bytes is null) yield break;
        if (bytes.Length > 0) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, bytes.Length);
        string text;
        using (MemoryStream input = new(bytes, writable: false))
        using (StreamReader reader = new(input, Encoding.UTF8))
            text = reader.ReadToEnd();
        var document = Parse(text);
        Normalize(document);
        foreach (var target in ReadTabs((JsonObject)document["state"]!).OfType<JsonObject>())
        {
            if (target["rows"] is not JsonArray rows) continue;
            foreach (var row in rows.OfType<JsonObject>())
            {
                if (row["post"] is not JsonObject post || post["id"] is not JsonObject id
                    || String(id, "sourceId") is not { } source || String(id, "postId") is not { } postId) throw InvalidDocument();
                var fields = (BooruPostClaimPresence)(Integer(post, "fields") ?? 0);
                yield return (new(source, String(target, "instanceId") ?? BooruPostKey.DefaultInstance, postId),
                    fields & (BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags | BooruPostClaimPresence.Score));
            }
        }
    }

    private static bool IsKeyOnly(JsonObject row, JsonObject post) =>
        row.Count == 2 && row.ContainsKey("preview") && row["preview"] is null && Integer(post, "fields") == 0
        && post.All(property => property.Key switch
        {
            "id" or "fields" => true,
            "rating" => property.Value is JsonValue rating && rating.TryGetValue<int>(out int number) && number == 0,
            "isDeleted" or "isBanned" => property.Value is JsonValue flag && flag.TryGetValue<bool>(out bool enabled) && !enabled,
            "postUrl" or "createdAt" or "rawRating" or "score" or "favoriteCount" or "tags" or "media" or "sourceClaim"
                => property.Value is null,
            _ => false
        });

    private static bool AllowsCachedPost(JsonObject post, string source, string instance, string postId,
        Func<BooruPostClaim, bool> allows)
    {
        try
        {
            BooruPostClaimPresence fields = (BooruPostClaimPresence)(Integer(post, "fields") ?? 0);
            if ((fields & ~BooruPostClaimPresence.All) != 0 || !fields.HasFlag(BooruPostClaimPresence.Rating))
                return false;
            int? score = fields.HasFlag(BooruPostClaimPresence.Score) && Integer(post, "score") is int value and >= 0
                ? value : null;
            BooruPostClaimTag[]? tags = fields.HasFlag(BooruPostClaimPresence.Tags) && post["tags"] is JsonArray items
                ? items.Select(item => item is JsonObject tag && String(tag, "name") is { } name
                    ? new BooruPostClaimTag(name, BooruPostClaimTagCategory.Unknown) : throw InvalidDocument()).ToArray()
                : null;
            bool incomplete = false;
            if (post.ContainsKey("tagsIncomplete")
                && (post["tagsIncomplete"] is not JsonValue flag || !flag.TryGetValue(out incomplete))) return false;
            if (incomplete && !fields.HasFlag(BooruPostClaimPresence.Tags)) return false;
            return allows(new(source, postId, fields, Rating: (BooruPostClaimRating)(Integer(post, "rating") ?? 0),
                RawRating: String(post, "rawRating"), Score: score, Tags: tags, InstanceId: instance)
                { TagsIncomplete = incomplete });
        }
        catch (InvalidDataException) { return false; }
    }

    private static JsonObject ConvertScoped(JsonObject root)
    {
        CheckMembers(root, "Version", "State");
        JsonObject state = root["State"] as JsonObject ?? throw InvalidDocument();
        CheckMembers(state, "ActiveIndex", "Tabs");
        JsonArray tabs = new();
        foreach (JsonNode? tab in ReadTabs(state, "Tabs"))
        {
            if (tab is null)
            {
                tabs.Add(null);
                continue;
            }
            JsonObject target = tab as JsonObject ?? throw InvalidDocument();
            CheckMembers(target, "SourceId", "InstanceId", "PostId", "Query", "Page");
            tabs.Add(new JsonObject
            {
                ["sourceId"] = String(target, "SourceId"),
                ["instanceId"] = String(target, "InstanceId"),
                ["postId"] = String(target, "PostId"),
                ["query"] = String(target, "Query"),
                ["page"] = target.ContainsKey("Page") ? Integer(target, "Page") ?? throw InvalidDocument() : 1
            });
        }
        int active = state.ContainsKey("ActiveIndex") ? Integer(state, "ActiveIndex") ?? throw InvalidDocument() : 0;
        return new() { ["activeIndex"] = active, ["tabs"] = tabs };
    }

    private static JsonObject ConvertUnscoped(JsonObject root)
    {
        CheckMembers(root, "version", "providerId", "activeIndex", "tabs", "allTabsClosable", "draft");
        if (String(root, "providerId") != DanbooruPostReference.ProviderId) throw InvalidDocument();
        JsonArray tabs = ReadTabs(root);
        if (Integer(root, "activeIndex") is not int active || (tabs.Count == 0 ? active != -1 : active < 0 || active >= tabs.Count))
            throw InvalidDocument();
        bool allClosable = root.ContainsKey("allTabsClosable")
            ? Boolean(root, "allTabsClosable") ?? throw InvalidDocument() : false;
        if (tabs.Count == 0 || allClosable && tabs.Count == 1 && tabs[0] is null)
            return Start(root["draft"]);
        if (root["draft"] is not null) throw InvalidDocument();

        JsonArray retained = new(tabs.Select(ConvertLegacyTarget).ToArray());
        if (!allClosable && IsStartPlaceholder(retained[0]))
        {
            retained.RemoveAt(0);
            active = Math.Max(0, active - 1);
        }
        return retained.Count == 0 ? Start(null) : new() { ["activeIndex"] = active, ["tabs"] = retained };

        static JsonObject Start(JsonNode? draft) => new()
        {
            ["activeIndex"] = 0,
            ["tabs"] = new JsonArray((JsonNode?)null),
            ["startDraft"] = ConvertLegacyTarget(draft) ?? new JsonObject
            {
                ["postId"] = null, ["query"] = null, ["mode"] = TagsMode
            }
        };
    }

    private static JsonObject? ConvertLegacyTarget(JsonNode? node)
    {
        if (node is null) return null;
        JsonObject tab = node as JsonObject ?? throw InvalidDocument();
        string[] required = ["mode", "input", "query", "postId", "page", "isEnd", "empty", "rows"];
        CheckMembers(tab, [.. required, "maximumPage", "postsPerPage", "lastResultPage"]);
        if (!required.All(tab.ContainsKey)) throw InvalidDocument();
        return (JsonObject)tab.DeepClone();
    }

    private static bool IsStartPlaceholder(JsonNode? node) => node is null || node is JsonObject tab
        && String(tab, "input") == string.Empty && Integer(tab, "mode") == TagsMode && tab["query"] is null && tab["postId"] is null
        && Integer(tab, "page") == 1 && (tab["rows"] is null or JsonArray { Count: 0 })
        && Boolean(tab, "empty") == false && Boolean(tab, "isEnd") is not null
        && (Integer(tab, "maximumPage") ?? DefaultPages) is >= 1 and <= DanbooruTagQuery.MaximumSearchPages
        && (Integer(tab, "postsPerPage") ?? DanbooruTagQuery.MaximumSearchPageSize) is >= 1 and <= DanbooruTagQuery.MaximumSearchPageSize;

    private static bool NormalizeTarget(JsonNode? node, bool legacy, bool start = false)
    {
        if (node is null) return false;
        JsonObject target = node as JsonObject ?? throw InvalidDocument();
        CheckMembers(target, TargetMembers);
        string source = String(target, "sourceId") ?? DanbooruPostReference.ProviderId;
        string instance = String(target, "instanceId") ?? BooruPostKey.DefaultInstance;
        string? executedPost = String(target, "postId");
        string? executedQuery = String(target, "query");
        if (!BooruPostKey.IsValidScope(source, instance)
            || !target.ContainsKey("query") || !target.ContainsKey("postId")
            || executedPost is not null && !new BooruPostKey(source, instance, executedPost).IsValid
            || executedQuery is not null && (!BooruProfileQuery.TryNormalizeStored(source, executedQuery, out string canonical)
                || canonical != executedQuery)
            || Boolean(target, AIBooruGeneralOnlyMember) == true && (source != AIBooruSource.Id || executedQuery is null)
            || start && (executedQuery is not null || executedPost is not null))
            throw InvalidDocument();

        int? mode = Integer(target, "mode");
        if (mode is not (null or TagsMode or PostMode)) throw InvalidDocument();
        bool postMode = mode == PostMode || mode is null && executedPost is not null;
        bool hadDraft = target.TryGetPropertyValue("draft", out JsonNode? original);
        // V2 Philomena could reduce a pasted link to digits. The stored mode is the only
        // remaining evidence for a bare number, so Tags keeps it as a numeric query.
        BooruTabDraft? draft = legacy ? BooruTabDraft.FromInput(source, instance, postMode, String(target, "input"))
            : ReadDraft(original, source, instance, postMode);
        bool changed = target.Remove("input");
        if (legacy)
        {
            target["sourceId"] = source;
            target["instanceId"] = instance;
        }
        JsonNode? typed = draft is null ? null : JsonSerializer.SerializeToNode(draft, Json);
        if (typed is null) return target.Remove("draft") || changed;
        if (hadDraft && JsonNode.DeepEquals(original, typed)) return changed;
        target["draft"] = typed;
        return true;
    }

    private static BooruTabDraft? ReadDraft(JsonNode? node, string source, string instance, bool postMode)
    {
        if (node is not JsonObject draft) return null;
        try
        {
            if (Integer(draft, "kind") is not int kind) return null;
            BooruTabDraft typed = new((BooruTabDraftKind)kind, String(draft, "query"), String(draft, "postId"));
            return typed.IsValidFor(source, instance, postMode) ? typed : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static JsonArray ReadTabs(JsonObject state, string name = "tabs") =>
        state[name] is JsonArray { Count: <= MaximumTabs } tabs ? tabs : throw InvalidDocument();

    private static void CheckMembers(JsonObject obj, params string[] members)
    {
        if (obj.Any(property => !members.Contains(property.Key, StringComparer.Ordinal))) throw InvalidDocument();
    }

    private static string? String(JsonObject obj, string name) => obj[name] is null ? null
        : obj[name] is JsonValue value && value.TryGetValue<string>(out string? text) ? text : throw InvalidDocument();

    private static int? Integer(JsonObject obj, string name) => obj[name] is null ? null
        : obj[name] is JsonValue value && value.TryGetValue<int>(out int number) ? number : throw InvalidDocument();

    private static bool? Boolean(JsonObject obj, string name) => obj[name] is null ? null
        : obj[name] is JsonValue value && value.TryGetValue<bool>(out bool flag) ? flag : throw InvalidDocument();

    private static InvalidDataException InvalidDocument() => new("The saved Booru tab targets are invalid.");
}
