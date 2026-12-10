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
            ["cs"] = (8856, 149, "2f63e32ce7815403a59c0c794a1472ff9be71d899449d2b07473d428ed82711d"),
            ["es"] = (8777, 145, "08a4f400aa3f854ecce1e9e86d60bb26b165f7db0195f2647d67b4f8c606a7c9"),
            ["fr"] = (8777, 198, "7f345a3ec3cdff1d2c013e08b053eb293a40c473a619c135a2432697ea73b642"),
            ["it"] = (8783, 191, "9183ef60eb843d19d7af041266b25066d1c26239fe77b877900b68d9ff26f427"),
            ["ja"] = (8635, 100, "449ca09d67b07e5adef6d2e0e9d2bc84ef6979fcfc77cf6a7731b2949a36d407"),
            ["ko"] = (8635, 100, "51cc787f5253cd772f98d469b7c31a007eb3313b61600c433b8cb44d9a456634"),
            ["pl"] = (8856, 155, "403e304d78a3044e8eb104045aa425484be6cd121d0c5ec668603358d60fb562"),
            ["pt-BR"] = (8783, 206, "65e12224849895070bb3d9c39b992d929ee6e363f8225e7c820f8b40688070f2"),
            ["ru"] = (8835, 102, "f9042c78e0f7926ddc3f0856a72f46576b39281654231ba9c9e28d3d88af095a"),
            ["zh-Hans"] = (8635, 90, "3c8c63f00449590c741622886c14bb08c98d2edecc5791e5eca8b20154229571"),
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
        Assert.Equal(8778, BuiltInCatalog.English.Count);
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
        // The media trash names the checksum algorithm by its standard identifier.
        Dictionary<string, string> approved = new(StringComparer.Ordinal)
        {
            ["detail.infoCountsValue"] = "{0} / {1:N0} / {2}",
            ["mediaTrash.sha256"] = "SHA-256"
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
