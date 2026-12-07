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
            ["cs"] = (8356, 141, "6dcd06089fb731d952210f950c7c6384acdec763e62f9becdbd21d744c543ce9"),
            ["es"] = (8279, 137, "cb2957cbd86e5f5160b381ae5cb99986b7dc369197dd9fc7f23a3902e35b7822"),
            ["fr"] = (8279, 183, "1ff75f7ac2746292d7de102cf1f60f2f13d16f6f7cc8177b610820e96ea2462e"),
            ["it"] = (8285, 183, "590c5f86b556234a8322baded6ddcbd33a7fb615e8032601c3b84dc4d38a01ce"),
            ["ja"] = (8139, 96, "090bbac7a42de1ed41ea82de01550ca75edc96d65671df9632bbf11ad207bb24"),
            ["ko"] = (8139, 95, "a19606fab69194b084df2b9ebeb777be25c80ebcf682cb37f3785dbf35da097d"),
            ["pl"] = (8356, 147, "440c496c87b0c2e6330c1b2330370e1a66b77c95d9b75fe56fb60743813087c3"),
            ["pt-BR"] = (8285, 197, "faff55a25deefc876c78e0ad351ea6b6d419b51a5f00cb9b83ced10a0fead4f6"),
            ["ru"] = (8335, 98, "575fed3fd6cf2943ba4670ad81ce4fa1a224a9e222fbc60c330e5b0a068b893d"),
            ["zh-Hans"] = (8139, 86, "cb8f774c3af7458ddf289a723974cc75524dd04e748333251b968d7c1a4278a3"),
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
        Assert.Equal(8280, BuiltInCatalog.English.Count);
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
