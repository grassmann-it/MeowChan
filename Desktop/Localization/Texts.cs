using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace MeowChan.Desktop.Localization;

public sealed record LanguageInfo(string Code, string NativeName)
{
    public override string ToString() => NativeName;
}

/// <summary>
/// Data-only desktop translations. Catalog snapshots are immutable and safe to read from
/// workers. Changes notify on the caller's thread; UI subscribers dispatch and unsubscribe.
/// </summary>
public static class Texts
{
    // The culture is resolved once when the catalog is built, so formatting never looks it up per call.
    private sealed record Catalog(LanguageInfo Info, IReadOnlyDictionary<string, string> Strings)
    {
        public CultureInfo Culture { get; } = CultureInfo.GetCultureInfo(Info.Code);
    }
    private sealed record State(IReadOnlyDictionary<string, Catalog> LocalCatalogs,
        IReadOnlyList<LanguageInfo> Languages, IReadOnlyList<string> Warnings, Catalog Active);

    // Bound the uncompressed input before parsing, and bound the number of entries even for small files.
    internal const int MaximumPackBytes = 2 * 1024 * 1024;
    // The largest bundles exceeded 9,000 entries. Keep the 75% check against the default
    // independent of profile overrides for external packs.
    internal const int MaximumPackKeys = Config.LanguagePackEntriesDefault;
    internal const string BundledPackResourcePrefix = "MeowChan.Desktop.Localization.Packs.";
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en");
    private static readonly object Gate = new object();
    private static readonly State BuiltIns = CreateBuiltIns();
    private static readonly Lazy<LanguageInfo[]> Bundles = new(ReadBundleIndex);
    private static State _state = BuiltIns;

    public static event EventHandler? Changed;
    public static string Language => Volatile.Read(ref _state).Active.Info.Code;
    public static CultureInfo Culture => Volatile.Read(ref _state).Active.Culture;
    internal static string Number(long value) => value.ToString("N0", Culture);
    internal static string Number(decimal value) => value.ToString("#,0.############################", Culture);
    public static IReadOnlyList<LanguageInfo> Languages => Volatile.Read(ref _state).Languages;
    public static IReadOnlyList<string> Warnings => Volatile.Read(ref _state).Warnings;

    /// <summary>Language codes of the embedded packs, in ordinal order.</summary>
    internal static IReadOnlyList<string> BundledPackCodes() => Bundles.Value.Select(info => info.Code).ToArray();

    /// <summary>Replaces the profile's user packs. Bundled translations are loaded when selected.</summary>
    public static void Initialize(string? directory = null) => InitializeCore(directory, includeBundles: true);

    internal static void Initialize(string directory, int profilePackKeys) =>
        InitializeCore(directory, includeBundles: true, profilePackKeys);

    // Isolates the original user-pack loader contract without changing normal startup defaults.
    internal static void InitializeWithoutBundlesForTests(string? directory = null) => InitializeCore(directory, includeBundles: false);

    private static void InitializeCore(string? directory, bool includeBundles, int profilePackKeys = MaximumPackKeys)
    {
        Dictionary<string, Catalog> catalogs = new(BuiltIns.LocalCatalogs, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, LanguageInfo> languages = BuiltIns.Languages.ToDictionary(info => info.Code,
            StringComparer.OrdinalIgnoreCase);
        if (includeBundles)
            foreach (LanguageInfo info in Bundles.Value)
                languages.Add(info.Code, info);
        List<string> warnings = new();
        HashSet<string> userCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    foreach (string path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
                    {
                        try
                        {
                            Catalog catalog = ReadPack(path, BuiltInCatalog.English, profilePackKeys);
                            // Only a fully validated user pack may replace a bundled preview. Never
                            // replace EN/DE or let a second user file silently win by filename order.
                            if (BuiltIns.LocalCatalogs.ContainsKey(catalog.Info.Code) || !userCodes.Add(catalog.Info.Code))
                                throw new InvalidDataException("Duplicate language code: " + catalog.Info.Code);
                            catalogs[catalog.Info.Code] = catalog;
                            languages[catalog.Info.Code] = catalog.Info;
                        }
                        catch (Exception exception) when (IsPackError(exception))
                        {
                            warnings.Add(Path.GetFileName(path) + ": " + exception.Message);
                        }
                    }
                }
            }
            catch (Exception exception) when (IsPackError(exception))
            {
                warnings.Add("Language packs: " + exception.Message);
            }
        }

        lock (Gate)
        {
            State state = new(new ReadOnlyDictionary<string, Catalog>(catalogs),
                Array.AsReadOnly(languages.Values.ToArray()), Array.AsReadOnly(warnings.ToArray()), BuiltIns.Active);
            Catalog? currentBundle = _state.LocalCatalogs.ContainsKey(_state.Active.Info.Code) ? null : _state.Active;
            Volatile.Write(ref _state, Select(state, _state.Active.Info.Code, currentBundle));
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    internal static string ResolveCulture(CultureInfo culture)
    {
        State state = Volatile.Read(ref _state);
        for (CultureInfo current = culture; current.Name.Length != 0; current = current.Parent)
            if (FindLanguage(state, current.Name) is { } info) return info.Code;
        return "en";
    }

    private static LanguageInfo? FindLanguage(State state, string code) =>
        state.Languages.FirstOrDefault(info => string.Equals(info.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>Unavailable saved languages fall back to English without preventing startup.</summary>
    public static void SetLanguage(string code)
    {
        bool changed;
        lock (Gate)
        {
            State state = _state;
            if (string.Equals(state.Active.Info.Code, code, StringComparison.OrdinalIgnoreCase)) return;
            State next = Select(state, code, currentBundle: null);
            changed = !ReferenceEquals(state.Active, next.Active);
            Volatile.Write(ref _state, next);
        }
        if (changed)
            Changed?.Invoke(null, EventArgs.Empty);
    }

    private static State Select(State state, string code, Catalog? currentBundle)
    {
        if (!string.IsNullOrWhiteSpace(code) && state.LocalCatalogs.TryGetValue(code, out Catalog? local))
            return state with { Active = local };

        string warning;
        if (!string.IsNullOrWhiteSpace(code) && FindLanguage(state, code) is { } info)
        {
            try { return state with { Active = currentBundle?.Info == info ? currentBundle : ReadBundledCatalog(info) }; }
            catch (Exception exception) when (IsPackError(exception))
            {
                warning = "Bundled " + code + ": " + exception.Message;
            }
        }
        else warning = "Language '" + code + "' is unavailable; using English.";
        return state with
        {
            Active = BuiltIns.Active,
            Warnings = state.Warnings.Contains(warning, StringComparer.Ordinal)
                ? state.Warnings : Array.AsReadOnly(state.Warnings.Append(warning).ToArray())
        };
    }

    internal const string BreadcrumbSeparator = " › ";

    /// <summary>
    /// The text of <paramref name="key"/> in the active language only, or null when that language's catalog does not have it
    /// (<see cref="T"/> would show English then). Used where an untranslated English text must not appear in a translated surface.
    /// </summary>
    internal static string? Own(string key)
    {
        State state = Volatile.Read(ref _state);
        return state.Active.Strings.GetValueOrDefault(key);
    }

    public static string T(string key, params object?[] arguments)
    {
        State state = Volatile.Read(ref _state);
        Catalog current = state.Active;
        // The active language first; English only when it lacks the key.
        if (!current.Strings.TryGetValue(key, out string? value))
            value = BuiltInCatalog.English.GetValueOrDefault(key) ?? key;
        if (arguments.Length == 0)
            return value;
        try
        {
            return string.Format(current.Culture, value, arguments);
        }
        catch (FormatException)
        {
            // A caller with mismatched arguments must not break the entire desktop.
            return FormatEnglishFallback(BuiltInCatalog.English.GetValueOrDefault(key) ?? key, arguments);
        }
    }

    /// <summary>
    /// Formats a counted text in the grammatical number of <paramref name="count"/>. The base key holds the
    /// general plural form; <c>key.one</c> (and, where the language has them, <c>key.few</c>, <c>key.many</c>,
    /// <c>key.two</c>, <c>key.zero</c>) hold the other forms. A missing form falls back to the base key.
    /// Each grammatically counted noun needs its own plural decision. For independent counters,
    /// format closed count phrases separately and join them with a non-counted template.
    /// Without <paramref name="arguments"/>, <paramref name="count"/> is {0}; texts with several values pass them all.
    /// </summary>
    public static string Count(string key, long count, params object?[] arguments)
    {
        State state = Volatile.Read(ref _state);
        IReadOnlyDictionary<string, string> english = BuiltInCatalog.English;
        IReadOnlyDictionary<string, string> current = state.Active.Strings;
        // A language that lacks the base text shows the English text, so it also uses the English number rules.
        bool own = current.ContainsKey(key);
        string language = own ? state.Active.Info.Code : "en";
        IReadOnlyDictionary<string, string> source = own ? current : english;
        string category = PluralRules.Category(language, count);
        string fallback = english.GetValueOrDefault(PluralRules.Variant(key, PluralRules.Category("en", count))) ?? english.GetValueOrDefault(key) ?? key;
        string value = (category != PluralRules.Other ? source.GetValueOrDefault(PluralRules.Variant(key, category)) : null)
            ?? source.GetValueOrDefault(key) ?? fallback;
        return FormatSafely(state.Active.Culture, value, fallback, arguments.Length == 0 ? new object?[] { new CountValue(count) } : arguments);
    }

    private readonly record struct CountValue(long Value) : IFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format ?? "N0", formatProvider);
    }

    private static string FormatSafely(CultureInfo culture, string value, string fallback, object?[] arguments)
    {
        try
        {
            return string.Format(culture, value, arguments);
        }
        catch (FormatException)
        {
            // A caller with mismatched arguments must not break the entire desktop.
            return FormatEnglishFallback(fallback, arguments);
        }
    }

    private static string FormatEnglishFallback(string fallback, object?[] arguments)
    {
        try { return string.Format(EnglishCulture, fallback, arguments); }
        catch (FormatException) { return fallback; }
    }

    public static bool IsValidLanguageCode(string? code) => code != null && code.Length <= 35 &&
        Regex.IsMatch(code, "^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$", RegexOptions.CultureInvariant);

    // Text -> keys of the active language, built once per catalog for the settings search.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyDictionary<string, string>, Dictionary<string, List<string>>> ReverseIndexes = new();

    /// <summary>
    /// The English source texts behind a text shown in the active language (empty in English, or when the text is not a
    /// catalog value such as a formatted one). The settings search uses them so English words find a setting in any language.
    /// </summary>
    internal static IReadOnlyList<string> EnglishEquivalents(string? shown)
    {
        if (string.IsNullOrEmpty(shown)) return Array.Empty<string>();
        State state = Volatile.Read(ref _state);
        if (string.Equals(state.Active.Info.Code, "en", StringComparison.OrdinalIgnoreCase)) return Array.Empty<string>();
        IReadOnlyDictionary<string, string> current = state.Active.Strings;
        IReadOnlyDictionary<string, string> english = BuiltInCatalog.English;
        Dictionary<string, List<string>> reverse;
        lock (ReverseIndexes)
        {
            if (!ReverseIndexes.TryGetValue(current, out reverse!))
            {
                reverse = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> pair in current)
                {
                    if (!reverse.TryGetValue(pair.Value, out List<string>? keys)) reverse[pair.Value] = keys = new List<string>(1);
                    keys.Add(pair.Key);
                }
                ReverseIndexes.Add(current, reverse);
            }
        }
        if (!reverse.TryGetValue(shown, out List<string>? matching)) return Array.Empty<string>();
        return matching.Select(key => english.GetValueOrDefault(key)).OfType<string>()
            .Where(text => !string.Equals(text, shown, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Checks the complete built-in catalogs, including formatting contracts.</summary>
    public static IReadOnlyList<string> ValidateBuiltInCatalogs()
    {
        IReadOnlyDictionary<string, string> english = BuiltInCatalog.English;
        IReadOnlyDictionary<string, string> german = BuiltInCatalog.German;
        List<string> errors = new List<string>();
        foreach (KeyValuePair<string, string> entry in english)
        {
            if (!german.TryGetValue(entry.Key, out string? translation))
            {
                errors.Add("Missing German translation: " + entry.Key);
                continue;
            }
            try
            {
                if (!Placeholders(entry.Value).SetEquals(Placeholders(translation)))
                    errors.Add("Different placeholders: " + entry.Key);
            }
            catch (FormatException) { errors.Add("Invalid placeholders: " + entry.Key); }
        }
        foreach (string key in german.Keys.Except(english.Keys, StringComparer.Ordinal))
            errors.Add("Missing English translation: " + key);
        return errors.AsReadOnly();
    }

    private static State CreateBuiltIns()
    {
        Dictionary<string, Catalog> catalogs = new Dictionary<string, Catalog>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = new Catalog(new LanguageInfo("en", "English"), BuiltInCatalog.English),
            ["de"] = new Catalog(new LanguageInfo("de", "Deutsch"), BuiltInCatalog.German)
        };
        return new State(new ReadOnlyDictionary<string, Catalog>(catalogs),
            Array.AsReadOnly(catalogs.Values.Select(catalog => catalog.Info).ToArray()), Array.Empty<string>(), catalogs["en"]);
    }

    private static LanguageInfo[] ReadBundleIndex()
    {
        using Stream index = BundledResource("index.json");
        return JsonSerializer.Deserialize<LanguageInfo[]>(index)
            ?? throw new InvalidDataException("Bundled language index is missing.");
    }

    private static Stream BundledResource(string name) =>
        typeof(Texts).Assembly.GetManifestResourceStream(BundledPackResourcePrefix + name)
            ?? throw new InvalidDataException("Bundled language resource is missing: " + name);

    // Kept seekable so bundled and user packs use the same JSON parser and byte ceiling.
    internal static Stream OpenBundledPack(string code)
    {
        using Stream resource = BundledResource(code + ".json.gz");
        return DecompressPack(resource);
    }

    internal static Stream DecompressPack(Stream resource)
    {
        using GZipStream gzip = new(resource, CompressionMode.Decompress, leaveOpen: true);
        MemoryStream unpacked = new();
        try
        {
            byte[] buffer = new byte[16 * 1024];
            int count;
            while ((count = gzip.Read(buffer, 0, (int)Math.Min(buffer.Length, MaximumPackBytes + 1 - unpacked.Length))) != 0)
            {
                if (unpacked.Length + count > MaximumPackBytes)
                    throw new InvalidDataException("Language pack exceeds 2 MiB.");
                unpacked.Write(buffer, 0, count);
            }
            unpacked.Position = 0;
            return unpacked;
        }
        catch
        {
            unpacked.Dispose();
            throw;
        }
    }

    private static Catalog ReadBundledCatalog(LanguageInfo info)
    {
        using Stream stream = OpenBundledPack(info.Code);
        Catalog catalog = ReadPack(stream, BuiltInCatalog.English);
        if (catalog.Info != info)
            throw new InvalidDataException("Bundled language metadata does not match the catalog: " + info.Code);
        return catalog;
    }

    // Invoked by the build task against the compiled desktop's resources and English catalog.
    internal static string[] ValidateBundledPacks()
    {
        HashSet<string> codes = new(BuiltIns.LocalCatalogs.Keys, StringComparer.OrdinalIgnoreCase);
        List<string> errors = new();
        foreach (LanguageInfo info in Bundles.Value)
        {
            try
            {
                if (!codes.Add(info.Code))
                    throw new InvalidDataException("Duplicate language code: " + info.Code);
                ReadBundledCatalog(info);
            }
            catch (Exception exception) when (IsPackError(exception))
            {
                errors.Add("Bundled " + info.Code + ": " + exception.Message);
            }
        }
        return errors.ToArray();
    }

    private static Catalog ReadPack(string path, IReadOnlyDictionary<string, string> english, int maximumKeys)
    {
        using FileStream stream = File.OpenRead(path);
        try { return ReadPack(stream, english, allowHistoricalFormats: true, maximumKeys); }
        finally { MeowChan.Persistence.RegularProfileFile.CountLocalDiskRead(stream.Position); }
    }

    private static Catalog ReadPack(Stream stream, IReadOnlyDictionary<string, string> english, bool allowHistoricalFormats = false,
        int maximumKeys = MaximumPackKeys)
    {
        if (stream.Length > MaximumPackBytes)
            throw new InvalidDataException("Language pack exceeds 2 MiB.");
        using JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 8 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Language pack must be an object.");

        Dictionary<string, JsonElement> metadata = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (!metadata.TryAdd(property.Name, property.Value))
                throw new InvalidDataException("Duplicate metadata: " + property.Name);
            if (property.Name.ToLowerInvariant() is not ("schemaversion" or "code" or "nativename" or "strings"))
                throw new InvalidDataException("Unknown metadata: " + property.Name);
        }
        if (!metadata.TryGetValue("schemaVersion", out JsonElement version) ||
            !version.TryGetInt32(out int schema) || schema != 1)
            throw new InvalidDataException("Unsupported language-pack schemaVersion.");

        string code = ReadString(metadata, "code");
        string nativeName = ReadString(metadata, "nativeName");
        if (!IsValidLanguageCode(code) || string.IsNullOrWhiteSpace(nativeName) || nativeName.Length > 64 ||
            nativeName.Any(char.IsControl))
            throw new InvalidDataException("Invalid language-pack metadata.");
        code = CultureInfo.GetCultureInfo(code).Name;
        if (!metadata.TryGetValue("strings", out JsonElement strings) || strings.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Missing translation object.");

        HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, string> accepted = new Dictionary<string, string>(StringComparer.Ordinal);
        bool hasHistoricalTranslation = false;
        foreach (JsonProperty entry in strings.EnumerateObject())
        {
            if (!keys.Add(entry.Name))
                throw new InvalidDataException("Duplicate translation: " + entry.Name);
            if (keys.Count > maximumKeys || entry.Name.Length > 200)
                throw new InvalidDataException("Too many or excessively long translation keys.");
            if (entry.Value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Translation must be plain text: " + entry.Name);
            string translation = entry.Value.GetString()!;
            if (string.IsNullOrWhiteSpace(translation) || translation.Length > 10_000)
                throw new InvalidDataException("Empty or excessively long translation: " + entry.Name);
            string contractKey = entry.Name;
            if (!english.TryGetValue(contractKey, out string? fallback) && PluralRules.BaseKey(contractKey) is { } baseKey)
            {
                contractKey = baseKey;
                english.TryGetValue(contractKey, out fallback);
            }
            if (fallback is null)
            {
                if (allowHistoricalFormats && IsRetiredKey(contractKey))
                {
                    _ = Placeholders(translation);
                    hasHistoricalTranslation = true;
                }
                continue;
            }
            HashSet<string> placeholders = Placeholders(translation);
            if (!placeholders.SetEquals(Placeholders(fallback)))
            {
                if (allowHistoricalFormats && HasHistoricalPlaceholderContract(contractKey, placeholders))
                {
                    hasHistoricalTranslation = true;
                    continue;
                }
                throw new InvalidDataException("Different placeholders or formats: " + entry.Name);
            }
            accepted.Add(entry.Name, translation);
        }
        if (accepted.Count == 0 && !hasHistoricalTranslation)
            throw new InvalidDataException("Language pack has no known translations.");
        return new Catalog(new LanguageInfo(code, nativeName.Trim()), new ReadOnlyDictionary<string, string>(accepted));
    }

    // Exact retired keys from older localization catalogs.
    private static bool IsRetiredKey(string key) => key is
        "admission.summary" or "archive.page" or "booru.ui.loadFilter.count" or "booru.ui.loadFilter.empty"
        or "command.archive.check-local-files" or "budgets.archiveLocalFileCheckPageSize" or "budgets.archiveLocalFileCheckPageSizeHint"
        or "booru.ui.page.resultsPerPage" or "booru.ui.post.rating" or "booru.ui.query.hint" or "detail.board" or "detail.error"
        or "detail.grid" or "detail.mediaLayout" or "detail.noError" or "detail.progress" or "detail.queue" or "detail.source"
        or "detail.stageBottomHeight" or "detail.stageNeedsHeight" or "detail.stageRightHeight" or "detail.thread"
        or "downloads.copySessionUrls" or "downloads.copySessionUrlsHint" or "downloads.searchClose"
        or "downloads.searchCloseTip" or "downloads.watcher.counts" or "downloads.watcher.findingRow"
        or "gallery.tiles" or "reader.sidebar.noMedia"
        or "reader.sidebar.threadNoMedia" or "readerFind.close" or "settings.reader.pageSize"
        or "settings.reader.pageSize.hint" or "tagging.page.progress.done" or "tagging.page.subtitle"
        or "tags.close"
        or "startup.splash.hint.toolbars" or "startup.splash.hint.themes" or "startup.splash.hint.dragDrop"
        or "startup.splash.hint.markDelete" or "startup.splash.hint.whatsNew" or "startup.splash.hint.notifications"
        || key.StartsWith("shell.tagline.quip.", StringComparison.Ordinal) && key["shell.tagline.quip.".Length..] is (
        "accidentalclosetab" or "acmeanvils" or "acmeerror" or "adalovelace" or "allfourpaws" or "almwifi"
        or "alucardpreview" or "alucardtrash" or "archivecomplete" or "archivesit" or "archivetreasure"
        or "atfield" or "blazingfast" or "boardlostthread" or "breadroses" or "brisbanearchive" or "bugshide"
        or "bulmaradar" or "burncosmo" or "cannotclosetab" or "catcaughtthread" or "catdaysearch"
        or "catkeptcopy" or "catnipresearch" or "chevronseven" or "closeddoors" or "cloudpain" or "coldprofile"
        or "crescenttag" or "daltonsize" or "dangerousdownload" or "digivolves" or "diskspaaace"
        or "dragonballstorage" or "driveshot" or "duckseason" or "dutchengine" or "elevatordownload"
        or "eternitydownload" or "evenspacing" or "everynight" or "familybusiness" or "fastershadow"
        or "fewerclicks" or "finaldownload" or "flapsatnight" or "forgottowel" or "fourstarball" or "gatekeeper"
        or "ghostarchive" or "gibsonfile" or "grandpadeck" or "greenhill" or "hackthethreads" or "hangingthread"
        or "heartedstarred" or "hellmouth" or "hoardingmock" or "ifitfits" or "imaginationarchive"
        or "impalatrunk" or "inspaaace" or "jacktheripper" or "jeicefolder" or "joegallery" or "jpegeyebrows"
        or "justsaiyan" or "keyboardcat" or "keyboardfirst" or "kingarchivists" or "knocksoff" or "kogorotyping"
        or "lagoondelivers" or "lightdark" or "linaqueue" or "linuxbirthday" or "lostthread" or "luckydime"
        or "lunawand" or "macmenu" or "macugly" or "matchpoint" or "mayoinstrument" or "mediaforall"
        or "milaspike" or "moneybinjpeg" or "moonprism" or "muldermetadata" or "mulderposter" or "nameofthemoon"
        or "narutoqueue" or "ninelives" or "ninjaway" or "noai" or "notnative" or "notthethreads" or "onepiece"
        or "onetruth" or "patternblue" or "pawprint" or "pegasusmeteor" or "penpenfolder" or "pirateparrot"
        or "pixelsbyhand" or "plunderboards" or "policegirl" or "polishrelease" or "pondertags"
        or "powerscombined" or "pueblacover" or "pullthread" or "puppetprofile" or "queueempty" or "queuetail"
        or "radarfilter" or "ranmacat" or "revyminimum" or "revyslots" or "ribbon" or "riptag" or "roanapurrules"
        or "rocktie" or "roseswilt" or "roughhearts" or "runawaybacklog" or "ryogafolder" or "saltcircle"
        or "scoobysnacks" or "scroogemedia" or "seiyatabs" or "seventhreads" or "shadowclone" or "sitboy"
        or "sixmonitors" or "sixtyseconds" or "smurfarchive" or "snakegrowth" or "sofathread" or "sortnothoard"
        or "stanleyzip" or "sunnydalefines" or "sunsetqueue" or "supereffective" or "tagquickfix" or "tamagotchi"
        or "thisispatrick" or "threadbare" or "threadevolved" or "threadslayer" or "threadsoutthere"
        or "threadswitch" or "threeepisodes" or "tidytoolbars" or "toolbar14" or "toolbarperfect"
        or "toolbarversion" or "tooltipflicker" or "transformribbons" or "trapcard" or "tray" or "traypurr"
        or "treasuretab" or "treatbag" or "treefell" or "tsubasabar" or "underbed" or "units" or "unmaskerror"
        or "unplugged" or "vacuumindependence" or "vastqueue" or "vibetested" or "waywardthread" or "whatbooru"
        or "whatsupthread" or "wildthread" or "yourarchive" or "zerolimit");

    // These keys changed format between releases. An exact older format falls back per key so the rest
    // of the user pack still loads. Shipped packs and all other mismatches must pass the current contract.
    private static bool HasHistoricalPlaceholderContract(string key, HashSet<string> placeholders) => key switch
    {
        "budgets.audioCacheEntriesHint" or "budgets.audioCacheMiBHint" or "budgets.booruCatalogHint"
            or "budgets.booruRetryAfterCooldownHint" or "budgets.clipboardTextHint" or "budgets.clipboardUrlsHint"
            or "budgets.exportConfirmFilesHint" or "budgets.exportConfirmGiBHint" or "budgets.favoriteEntriesHint"
            or "budgets.favoriteFileHint" or "budgets.filterHeapHint" or "budgets.folderSourceCatalogHint"
            or "budgets.folderSourceFilesHint" or "budgets.folderSourceGalleryWindowHint"
            or "budgets.folderSourceHashMaxFileHint" or "budgets.folderSourceParallelismHint"
            or "budgets.folderSourceRescanHint" or "budgets.folderSourceRootsHint" or "budgets.galleryImageCacheMiBHint"
            or "budgets.galleryPreloadAheadHint" or "budgets.galleryPreloadBehindHint" or "budgets.idleHint"
            or "budgets.imageTileDiskCacheMiBHint" or "budgets.importBatchGiBHint" or "budgets.importBatchesHint"
            or "budgets.importCatalogMiBHint" or "budgets.importFileMiBHint" or "budgets.importFilesHint"
            or "budgets.importTagsHint" or "budgets.importTotalHint" or "budgets.journalStartupCacheHint"
            or "budgets.mediaIndexCacheHint" or "budgets.mediaIndexEntriesHint" or "budgets.mediaIndexThreadsHint"
            or "budgets.pixelBufferReleaseSecondsHint" or "budgets.postBookmarksHint" or "budgets.posterCacheFilesHint"
            or "budgets.posterCacheMiBHint" or "budgets.privateTagCustomKindsHint" or "budgets.privateTagFileHint"
            or "budgets.privateTagParentLimitHint" or "budgets.privateTagsHint" or "budgets.profileRegistryHint"
            or "budgets.readerGroupsHint" or "budgets.reserveHint" or "budgets.savedMediaFilterLimitHint"
            or "budgets.savedSearchesHint" or "budgets.sourceHeapHint" or "budgets.sourcesWatchPreviewRowsHint"
            or "budgets.thumbnailCacheTilesHint" or "budgets.workersHint" or "budgets.writerManifestCacheHint"
            or "settings.bandwidthHint" or "settings.booruList.TagLines.hint"
            or "settings.galleryPlayback.imageSecondsHelp" or "settings.limits.booruResultTagsShown.hint"
            or "settings.parallelDownloadsPerSourceHint" or "settings.parallelHint" or "settings.parallelSafetyHint"
            or "settings.shutdownTimeLimitHint" or "settings.workViewSwitchNoticeSecondsHint" => placeholders.Count == 0,
        "savedSearch.error" or "savedSearch.readonly" or "readerGroups.loadFailed" or "readerGroups.saveFailed" =>
            placeholders.SetEquals(["{0}"]),
        "readerGroups.futureVersion" or "readerGroups.recoveryAvailable" or "readerGroups.unavailable" =>
            placeholders.SetEquals(["{0}", "{1}"]),
        "booru.ui.repair.releasesPin" or "booru.ui.repair.confirmed" or "booru.ui.repair.nothing" or "booru.ui.repair.openPlugin"
            or "booru.ui.original.NotOffered" or "booru.ui.original.Restricted" or "booru.ui.original.Withdrawn"
            or "booru.ui.load.NoOriginal" or "booru.ui.load.Restricted" or "booru.ui.watchers.intro"
            or "booru.ui.watchers.resetCooldown" or "booru.ui.watchers.resetCooldownHint"
            or "viewer.playback.numberHelp" or "gallery.wheelBrowse.help" or "import.done.cancelled"
            or "settings.galleryWheel.hint" or "settings.galleryWheel.browse" or "settings.galleryWheel.zoom"
            or "archive.media.selection.help" or "media.selection.howTo" or "shortcuts.card.hint"
            or "shortcuts.issue.booruTextInput" or "shortcuts.window.keysHelp" or "tags.merge.selectHint"
            or "booru.previewPrivacy.reveal" or "viewer.video.volumeHelp" => placeholders.Count == 0,
        "booru.media.provider.created" => placeholders.SetEquals(["{0:g}"]),
        "booru.media.provider.seen" => placeholders.SetEquals(["{0:g}", "{1:g}"]),
        "work.retryFailed" or "booru.ui.status.rateLimited" or "booru.ui.status.cooldown" or "booru.ui.status.pluginMismatch"
            or "booru.ui.repair.blocked" or "booru.ui.post.score" or "booru.ui.post.favorites" or "booru.ui.post.favorites.one"
            or "booru.ui.post.openTip" or "booru.media.detail.title" or "plugins.filesHint" => placeholders.SetEquals(["{0}"]),
        "booru.ui.add.post" or "tagging.page.continue" or "tags.quick.fieldHint" => placeholders.SetEquals(["{0}", "{1}"]),
        "booru.ui.watchers.catalogSize" => placeholders.SetEquals(["{0}", "{1}", "{2}", "{3}", "{4}", "{5}"]),
        _ => false
    };

    private static string ReadString(IReadOnlyDictionary<string, JsonElement> metadata, string key)
    {
        if (!metadata.TryGetValue(key, out JsonElement value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Missing text metadata: " + key);
        return value.GetString()!;
    }

    private static HashSet<string> Placeholders(string format)
    {
        _ = CompositeFormat.Parse(format);
        HashSet<string> placeholders = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < format.Length; index++)
        {
            if (format[index] != '{')
                continue;
            if (index + 1 < format.Length && format[index + 1] == '{')
            {
                index++;
                continue;
            }
            int end = format.IndexOf('}', index + 1);
            // CompositeFormat has already validated every unescaped opening brace.
            placeholders.Add(format.Substring(index, end - index + 1));
            index = end;
        }
        return placeholders;
    }

    private static bool IsPackError(Exception exception) => exception is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or ArgumentException or FormatException or InvalidOperationException;
}
