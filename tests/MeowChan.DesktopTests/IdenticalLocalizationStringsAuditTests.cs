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
            ["cs"] = (8895, 150, "ed12472b0f724135148078c25ddbd98972b364df7a6182c00011c91406419639"),
            ["es"] = (8815, 146, "19c6c5fc5c86c73048afc7810c24b5d5cf8c5c0bb669ab3d9a1dd009037526f7"),
            ["fr"] = (8815, 199, "dddf64268b0d10270266215181bf24e369b56738f81a14dbd164317c450ffead"),
            ["it"] = (8821, 193, "946feba4c0b4b0cf28f880ee19c234ce399a86786dc0a468880238e135429af2"),
            ["ja"] = (8672, 101, "8df56275e1c2871da504797d36d74970eadf4dd1566da6b76e554ff7b02e01f6"),
            ["ko"] = (8672, 101, "bf10cb88399e98a409fc1bdb6ec0b3b27f6c2bf43d6966939a8101d0b84b6e54"),
            ["pl"] = (8895, 157, "f0093032cfa30f7f5891d5622c254c261abc15e4cc99597c7d7fe4cdfa371b86"),
            ["pt-BR"] = (8821, 207, "2e01abf02dfdb172ce010e2d8305f9900e8c9e9f5720f9488ef7bcd1b5f15e73"),
            ["ru"] = (8874, 103, "127ca85d51491d606ed601ae9ac258729d6e2e7dab478c6e840cb34289282d23"),
            ["zh-Hans"] = (8672, 91, "246eb06cba04493b33e46c7a247dec0845a58713f0c3d8bd6955f71b0ac2d693"),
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
        Assert.Equal(8816, BuiltInCatalog.English.Count);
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
