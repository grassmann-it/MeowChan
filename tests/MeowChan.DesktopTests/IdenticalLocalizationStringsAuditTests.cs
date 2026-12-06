using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class IdenticalLocalizationStringsAuditTests
{
    private const string AllowlistResourcePrefix = "MeowChan.DesktopTests.LocalizationAudit.";
    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false };

    // The exact inventory of every bundled pack: entry count, texts that are exactly the English one, and the SHA-256 of those
    // texts. Recount after every catalog change. The English catalog has its own count (see BuiltInCatalogsHaveTheAuditedInventory
    // below); it is never a pack's count.
    private static readonly IReadOnlyDictionary<string, (int Entries, int ExactEnglish, string Digest)> Expected =
        new Dictionary<string, (int, int, string)>(StringComparer.Ordinal)
        {
<<<<<<< HEAD
            ["cs"] = (8236, 137, "cacc2139fecb87a2152bc6b74082b9272a064dc47abef8464b5743036e8cee3e"),
            ["es"] = (8162, 132, "774c431ef67e84161e21ace6bccfc8e78b7a8abe0c631429b555a470a9a51817"),
            ["fr"] = (8162, 172, "0f278ea7888420a27b09e70dcb1ae7bd186d74a3c4b924429083ba936638bc63"),
            ["it"] = (8168, 178, "1083f481644b1732c36bf68c535e0ef3a8a8f6c2420aad0268b4c2c646f4458a"),
            ["ja"] = (8025, 94, "e1cc721b59c4821b495a445f31bfda35d156e1967f431816ef203bfa2d2e5dab"),
            ["ko"] = (8025, 93, "262110f1c14ba486b2d4a12a16e5d903b8902a3ec84607d4ea7330700f3ee146"),
            ["pl"] = (8236, 141, "d5e89d5bae555ac4d3f48fb8f04348f46317c909399a3dd025917c61d8812ab1"),
            ["pt-BR"] = (8168, 191, "03133b03dd3773032c25b5657cd983a789c13e57a336567493cd443b55100cdb"),
            ["ru"] = (8214, 96, "fd133fcb67bcd0bd4868e4076a3a55f0e45f1b50d3243024d3ef73cc98ca1bc2"),
            ["zh-Hans"] = (8025, 85, "20376967fef0df912a8b81346e2848954467a9c3bf93fcb327295e633709dfd6"),
=======
            ["cs"] = (8229, 138, "3bbad36db5dfb668828c947e4dfc627ace25bf824dc833e11ed5233d1b0e443b"),
            ["es"] = (8155, 133, "40adf66b4fbd9ee85f4918cb4b28f561140ecd145c9acfe667548116eefbe3d2"),
            ["fr"] = (8155, 173, "89024f3e8a86c3cb8fbc9002ea9d1e3d7bda9b987007565605ebc95006315724"),
            ["it"] = (8161, 179, "f8f63507f76d7b2b54c83ca7ea2a2f940c3681dcac259fd2875c3dd07f71c7f8"),
            ["ja"] = (8018, 95, "c22e56f6df36027a214189981268a6d42d762953637df201c678d9546a44e6c8"),
            ["ko"] = (8018, 94, "06af2aaf6a39d554abc06818a3c5fb432d0bfaa88c60149ec732e680154c762a"),
            ["pl"] = (8229, 142, "2ad35826db3fc7793e7433f5109906df55581587c83a1c344b49f0d30980cea4"),
            ["pt-BR"] = (8161, 192, "1207f728cb607d3cce2b73c6e759043087755e659274319b7052f12566f7e2e7"),
            ["ru"] = (8207, 97, "7b4b8fb7c85646f4398d94a4434b5d33ded54e244c75b747e1f7db69b6b7b800"),
            ["zh-Hans"] = (8018, 85, "20376967fef0df912a8b81346e2848954467a9c3bf93fcb327295e633709dfd6"),
>>>>>>> 87b6fc978c81a66fae8453128d01ce3ccb197fe7
        };

    // The provider number, unit and precision retain the same punctuation in these packs.
    // "Dimensions" is French and "File" is conventional Italian UI terminology.
    private static readonly string[] SharedHintFormat = ["cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru"];

    internal static string[] AllowedMediaFacts(string code)
    {
        List<string> keys = ["media.fact.locationPostValue", "media.fact.locationValue", "media.fact.sha256"];
        if (SharedHintFormat.Contains(code, StringComparer.Ordinal)) keys.Add("media.fact.sizeHint");
        if (code == "fr") keys.Add("media.fact.dimensions");
        if (code == "it") keys.Add("media.fact.file");
        return keys.Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void BuiltInCatalogsHaveTheAuditedInventoryAndTheSameKeys()
    {
<<<<<<< HEAD
        Assert.Equal(8162, BuiltInCatalog.English.Count);
=======
        Assert.Equal(8156, BuiltInCatalog.English.Count);
>>>>>>> 87b6fc978c81a66fae8453128d01ce3ccb197fe7
        Assert.Equal(BuiltInCatalog.English.Keys.Order(StringComparer.Ordinal), BuiltInCatalog.German.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EnglishCatalogHasOnlyTheIntentionalEmptySentinels()
    {
        // BuiltInCatalog constructs its dictionaries with ToDictionary, which rejects duplicate source keys.
        Assert.Equal(
            new[] { "savedSearch.confirm.None", "savedSearch.prompt.None" },
            BuiltInCatalog.English.Where(entry => entry.Value.Length == 0)
                .Select(entry => entry.Key).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void BundledPackHasNoDuplicatePropertiesAndItsExactEnglishTextIsAllowlisted(string code)
    {
        using Stream? packStream = Texts.OpenBundledPack(code);
        Assert.NotNull(packStream);
        using JsonDocument pack = JsonDocument.Parse(packStream, StrictJson);

        Dictionary<string, string> approved = ReadExactEnglishAllowlist(code);
        Dictionary<string, string> exact = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in pack.RootElement.GetProperty("strings").EnumerateObject())
        {
            // Pack-specific plural variants use the English base key when there is no exact source key.
            if (!BuiltInCatalog.English.TryGetValue(entry.Name, out string? english)
                && !(PluralRules.BaseKey(entry.Name) is { } baseKey && BuiltInCatalog.English.TryGetValue(baseKey, out english)))
                continue;

            if (string.Equals(entry.Value.GetString(), english, StringComparison.Ordinal))
                exact.Add(entry.Name, english);
        }

        string[] unexpected = exact.Keys.Except(approved.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        string[] stale = approved.Keys.Except(exact.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        string[] changed = exact.Where(entry => approved.TryGetValue(entry.Key, out string? text) && entry.Value != text)
            .Select(entry => entry.Key).Order(StringComparer.Ordinal).ToArray();
        Assert.True(unexpected.Length == 0 && stale.Length == 0 && changed.Length == 0,
            $"Exact-English audit failed for {code} (LocalizationAudit/{code}.json).\n"
            + "Unapproved keys (translate or approve text with a reason): " + string.Join(", ", unexpected) + "\n"
            + "Stale allowlist keys (remove): " + string.Join(", ", stale) + "\n"
            + "Changed approved text (translate or review the approval and its reason): " + string.Join(", ", changed));

        Assert.True(Expected.TryGetValue(code, out var expected), code);
        Assert.Equal(expected.Entries, pack.RootElement.GetProperty("strings").EnumerateObject().Count());
        Assert.Equal(AllowedMediaFacts(code), exact.Keys
            .Where(key => key.StartsWith("media.fact.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        KeyValuePair<string, string>[] literalMatches = exact
            .Where(entry => BuiltInCatalog.English.ContainsKey(entry.Key) && !entry.Key.StartsWith("media.fact.", StringComparison.Ordinal))
            .OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected.ExactEnglish, literalMatches.Length);
        string payload = string.Concat(literalMatches.Select(entry => entry.Key + "\t" + entry.Value + "\n"));
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        Assert.Equal(expected.Digest, digest);
    }

    internal static Dictionary<string, string> ReadExactEnglishAllowlist(string code)
    {
        using Stream? allowlistStream = typeof(IdenticalLocalizationStringsAuditTests).Assembly
            .GetManifestResourceStream(AllowlistResourcePrefix + code + ".json");
        Assert.True(allowlistStream is not null, $"Missing exact-English allowlist for {code}: LocalizationAudit/{code}.json");
        using JsonDocument allowlist = JsonDocument.Parse(allowlistStream, StrictJson);

        Dictionary<string, string> approved = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in allowlist.RootElement.EnumerateObject())
        {
            JsonElement reason = entry.Value.GetProperty("reason");
            Assert.True(reason.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(reason.GetString()),
                $"Exact-English allowlist entry {code}/{entry.Name} needs a reason.");
            JsonElement text = entry.Value.GetProperty("text");
            Assert.True(text.ValueKind == JsonValueKind.String,
                $"Exact-English allowlist entry {code}/{entry.Name} needs the approved text.");
            approved.Add(entry.Name, text.GetString()!);
        }
        return approved;
    }
}
