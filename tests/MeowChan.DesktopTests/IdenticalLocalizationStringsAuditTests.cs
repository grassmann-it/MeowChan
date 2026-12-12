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
            ["cs"] = (9101, 160, "1cd8d6ec63dee32f65b51f89efe43be6acbbeacf8dc4884a88402f30377327ae"),
            ["es"] = (9018, 157, "ffe3d1f426192d3acaa04a7ad7c33ac23c3acbff3aa7e7c40d0f519b7a65a298"),
            ["fr"] = (9018, 213, "0e097070fc7db74ce492eb626841d08fdf2d21be8325558460888900b49a5766"),
            ["it"] = (9024, 206, "408c2212649fe9aba077283d69520703d5a70f84b6020dc947b9d243008ca6c8"),
            ["ja"] = (8867, 112, "1ad5ce6ea250bc1e1ef0171ca26c3961d74fdb864b29191cef3b3daa5d171126"),
            ["ko"] = (8867, 112, "f111121fa169445ee6b2bb05536c30de5f1cb6681921ed8a7891f2bda6089a18"),
            ["pl"] = (9101, 168, "eaf7ff4fa14d79a33dcb5f2c0e3bcecbc1cb5682b1af42343676f8672f7b86fe"),
            ["pt-BR"] = (9024, 219, "7191305f1946066f41099c545e42a6ca9913b196d00b3a087abf8e9c4f535af1"),
            ["ru"] = (9080, 114, "39ff1621da5a69e1f24e5cceca959b54323c3c3a0ae642cf71155e5d12fa5139"),
            ["zh-Hans"] = (8867, 102, "7bd1d3fdd703cc2a67fdb877b6d9cf7f83b796bd4cb1c826e937193700873722"),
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
        Assert.Equal(9019, BuiltInCatalog.English.Count);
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
