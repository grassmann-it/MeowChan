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
            ["cs"] = (8815, 148, "3ad5f77a30a916a1a83a84b15353e56200ba6372075badcf1fa1fdb4ec06e0b3"),
            ["es"] = (8737, 144, "b408b82af747a2d06a45e631a88c8c61eaeca0312fbce186063a8d93e86b87c4"),
            ["fr"] = (8737, 197, "7cf54134fa7a7289554115c8f3a5fbeb16e80a94e016ee64a4d82d264a276002"),
            ["it"] = (8743, 189, "3bae9e21b6a2f7a74d952c27982680dce437db659f7e1419651e2715f215ab82"),
            ["ja"] = (8596, 99, "6724a733d242c6b2e0307b8146d512c64fc9f8194e0aa3851441a444f05b6af2"),
            ["ko"] = (8596, 99, "a8484f9d0643de77b3e5da0aab384e8677ee2d70be3928e019b277110bbe8172"),
            ["pl"] = (8815, 154, "10ad2eef876aadef10625f1ceb7592693b63ce8803907d4fefcaa5c19641977e"),
            ["pt-BR"] = (8743, 205, "398de497466f4f5a8d2eb8c9c720acd81c860c40bb0ddbec1c847f49db3fc193"),
            ["ru"] = (8794, 101, "6e6a7303329dac94cc3cf8db0c7ee6d99480ddcb2b09eb0f072dcc647c2ef56e"),
            ["zh-Hans"] = (8596, 89, "385bf5466a25ef506b1fd9b795b131c700251f6f4e4b5f27dc50efd4deea41c5"),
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
        Assert.Equal(8738, BuiltInCatalog.English.Count);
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
        Dictionary<string, string> approved = new(StringComparer.Ordinal)
        {
            ["detail.infoCountsValue"] = "{0} / {1:N0} / {2}"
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
