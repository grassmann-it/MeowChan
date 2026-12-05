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

    private static readonly IReadOnlyDictionary<string, (int Entries, int ExactEnglish, string Digest)> Expected =
        new Dictionary<string, (int, int, string)>(StringComparer.Ordinal)
        {
            ["cs"] = (7200, 114, "18e262bbf9995c842c4d3863fd3ab83734d86585636960d0f77cfa0205d6be2f"),
            ["es"] = (7132, 108, "48044ec30b4dc00e143405a749f7879a41982524947d4cbe987c148f03eea8fa"),
            ["fr"] = (7132, 146, "d2e2d8a414d2893557b928adec130ba7ccd0a911f2fd722adfa9a8a1a4bed614"),
            ["it"] = (7138, 155, "f536e9809de1195083582747046769808effba08156bc18b5fd15f4415fe04c5"),
            ["ja"] = (7003, 80, "60ec499c31cbca0c92b8ffeeaa7d796d0d0a8a5046924862b97d2c21f3f8a3b1"),
            ["ko"] = (7003, 78, "5eee10c795f1e9e85b0456a9d4fbe6b6b387985e4dca551ff904af87a641ee6a"),
            ["pl"] = (7200, 119, "92448cc9c858c0fd2da42ee900ff9d9a8dc0c2878804e2908f16ee6385c01a65"),
            ["pt-BR"] = (7138, 165, "4b012bb7ef756bdc69417c6df8c7768e71d3ec52419425a8e0c2ca03d3e7ead4"),
            ["ru"] = (7178, 82, "1ef682fedece7690679ffc968d21ed8fd86d770be6bee0a54202705e25a6c114"),
            ["zh-Hans"] = (7003, 71, "458e78814b0da28bc6b0ecd932a766abb06ac9178274ed284bb6275f3321e92d"),
        };

    // The provider number, unit and precision retain the same punctuation in these packs.
    // "Dimensions" is French and "File" is conventional Italian UI terminology.
    // Spanish and Brazilian Portuguese use "bytes" with the same punctuation.
    private static readonly string[] SharedHintFormat = ["cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru"];

    internal static string[] AllowedMediaFacts(string code)
    {
        List<string> keys = [];
        if (SharedHintFormat.Contains(code, StringComparer.Ordinal)) keys.Add("media.fact.sizeHint");
        if (code == "fr") keys.Add("media.fact.dimensions");
        if (code == "it") keys.Add("media.fact.file");
        if (code is "es" or "pt-BR") keys.Add("media.fact.byteSize");
        return keys.Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void BuiltInCatalogsHaveTheAuditedInventoryAndTheSameKeys()
    {
        Assert.Equal(7133, BuiltInCatalog.English.Count);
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
