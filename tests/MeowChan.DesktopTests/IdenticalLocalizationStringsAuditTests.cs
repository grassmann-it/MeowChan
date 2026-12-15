using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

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
            ["cs"] = (9253, 159, "6c152a47f8b6065eeb57e3b5cf2b60f1c869fd1177b64cbad56aa9df7a53f6f2"),
            ["es"] = (9168, 158, "2b52add47015a7a69ea7e711135eb7cdb3dd771da5bc3e6b2978cfe372aca16c"),
            ["fr"] = (9168, 211, "1b612759cec0219e981d71670373328c7381cf802de7c4c9a42c58f64f5bc406"),
            ["it"] = (9174, 207, "d5068cdb016c9fe5fa3748376b78640140ee78ca40d88b36b4b33ca5868fee42"),
            ["ja"] = (9015, 108, "35e236368d5f3716bfbdfe0c6396252f0804c1bb8b6615e904139c6734800e61"),
            ["ko"] = (9015, 107, "406e75a635c0653da19de403d74c085a9de54a46c2349171ed1cc994dcfcda49"),
            ["pl"] = (9253, 166, "030602b0bac49aee86b8c008c70519a61a28c6f19613c02a5542156f4f1e7dea"),
            ["pt-BR"] = (9174, 220, "123184b168fe24413953cebe1a34f8920523ae39d7de6450a2997bd02e4c7b74"),
            ["ru"] = (9232, 112, "88417dd23f206ef7d45f645bd9a0c82fb3abd68120b2a1ecf0a28b2857b85c1b"),
            ["zh-Hans"] = (9015, 96, "4df7a507c47b1b4e1403916b5d5252d3c472185fbdd60922e173a3be9a1388af"),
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
        if (code is "it" or "pl") keys.Add("media.fact.post");
        return keys.Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void BuiltInCatalogsHaveTheAuditedInventoryAndTheSameKeys()
    {
        Assert.Equal(9169, BuiltInCatalog.English.Count);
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
    [MemberData(nameof(MediaFilterQueryTests.PackCodes), MemberType = typeof(MediaFilterQueryTests))]
    public void LocalizedMediaAndTagKindsRoundTripAsCanonicalSavedFilters(string code)
    {
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            MediaFilterQueryVocabulary vocabulary = new()
            {
                Aliases = MediaFilterQueryVocabulary.AliasesFrom(key => Texts.Own(key))
            };
            string kindAlias = vocabulary.Aliases.First(entry => entry.Value == MediaFilterField.Kind).Key;
            string typeAlias = vocabulary.Aliases.First(entry => entry.Value == MediaFilterField.Type).Key;
            MediaFilterTerm[] expected = [MediaFilterTerm.Type(MediaLibraryKindFilter.Video), MediaFilterTerm.Kind("artist", exclude: true)];

            MediaFilterQueryResult localized = MediaFilterQuery.Parse($"{typeAlias}:video -{kindAlias}:artist", vocabulary);
            Assert.Empty(localized.Problems);
            Assert.Equal(expected, localized.Terms);

            const string saved = "type:video -kind:artist";
            Assert.Equal(saved, MediaFilterQuery.Serialize(localized.AllTerms));
            MediaFilterQueryResult restored = MediaFilterQuery.Parse(saved);
            Assert.Empty(restored.Problems);
            Assert.Equal(expected, restored.Terms);
            Assert.Equal(expected, MediaFilterQuery.Parse(saved, vocabulary).Terms);
        }
        finally { Texts.SetLanguage(previous); }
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

        // The Downloads detail panel uses the same three-number layout in every language.
        // Archive metadata and media trash use the standard checksum identifiers.
        Dictionary<string, string> approved = new(StringComparer.Ordinal)
        {
            ["detail.infoCountsValue"] = "{0} / {1:N0} / {2}",
            ["mediaTrash.sha256"] = "SHA-256",
            ["archive.details.sha1"] = "SHA-1"
        };
        // These packs join two translated labels with the same colon and spacing as English.
        if (code is "cs" or "es" or "it" or "ko" or "pl" or "pt-BR" or "ru")
            approved.Add("menu.inlineChoice", "{0}: {1}");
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
