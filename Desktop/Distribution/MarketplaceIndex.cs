using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Updates;

namespace MeowChan.Desktop.Distribution;

internal enum MarketplaceKind { Plugin, ModelPack }
internal enum MarketplaceFileRole { Bundle, Assembly, Runtime, Resource, License, ModelManifest, Weights }
internal sealed record MarketplaceFile(MarketplaceFileRole Role, string Path, Uri Url, long Bytes, string Sha256);
internal sealed record MarketplaceLicenses(string? Code, string? Runtime, string? Weights);
internal sealed record MarketplaceEntry(Uri Repository, MarketplaceKind Kind, string Id, string Name, string Publisher, bool Official,
    string Description, SemanticVersion Version, SemanticVersion MinAppVersion, SemanticVersion MinSdkVersion, string[] Rids,
    MarketplaceLicenses Licenses, MarketplaceFile[] Files, long Bytes)
{
    internal bool Supports(string rid, SemanticVersion app, SemanticVersion sdk) =>
        (Rids.Contains("any") || Rids.Contains(rid)) && app.CompareTo(MinAppVersion) >= 0 && sdk.CompareTo(MinSdkVersion) >= 0;
}

internal static partial class MarketplaceIndex
{
    private const int MaxFiles = 128;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Lazy<HashSet<string>> LicenseIds = new(ReadLicenseIds);

    internal static MarketplaceEntry[] Parse(ReadOnlyMemory<byte> bytes, Uri repository, MarketplaceSettings settings)
    {
        if (bytes.Length == 0 || bytes.Length > settings.IndexBytes) throw Invalid("index size");
        try { _ = StrictUtf8.GetCharCount(bytes.Span); }
        catch (DecoderFallbackException error) { throw new InvalidDataException("Marketplace index is not UTF-8.", error); }
        using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24, AllowDuplicateProperties = false });
        JsonElement root = document.RootElement;
        if (Number(root, "schemaVersion") != 1) throw Invalid("schemaVersion");
        JsonElement entries = Array(root, "entries", 0, settings.Entries);
        List<MarketplaceEntry> parsed = [];
        Dictionary<(MarketplaceKind, string), HashSet<string>> targets = [];
        foreach (JsonElement item in entries.EnumerateArray())
        {
            MarketplaceEntry entry = ParseEntry(item, repository, settings.DownloadBytes);
            if (!targets.TryGetValue((entry.Kind, entry.Id), out HashSet<string>? used))
                targets.Add((entry.Kind, entry.Id), used = new(StringComparer.Ordinal));
            if (used.Contains("any") || (entry.Rids.Contains("any") && used.Count != 0) || entry.Rids.Any(rid => !used.Add(rid)))
                throw Invalid("overlapping package targets");
            parsed.Add(entry);
        }
        return parsed.ToArray();
    }

    private static MarketplaceEntry ParseEntry(JsonElement item, Uri repository, long limit)
    {
        MarketplaceKind kind = Text(item, "kind", 16) switch
        {
            "plugin" => MarketplaceKind.Plugin,
            "model-pack" => MarketplaceKind.ModelPack,
            _ => throw Invalid("kind")
        };
        string id = Text(item, "id", 100);
        if (!PackageId().IsMatch(id)) throw Invalid("id");
        string[] rids = Array(item, "rids", 1, 16).EnumerateArray().Select(value => TextValue(value, "rids", 40)).ToArray();
        if (rids.Any(rid => !RuntimeId().IsMatch(rid)) || rids.Distinct(StringComparer.Ordinal).Count() != rids.Length ||
            (rids.Contains("any") && rids.Length != 1)) throw Invalid("rids");

        MarketplaceFile[] files = Array(item, "files", 1, MaxFiles).EnumerateArray()
            .Select(file => ParseFile(file, MarketplaceSettings.IndexUri(repository))).ToArray();
        long total = 0;
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        foreach (MarketplaceFile file in files)
        {
            if (!paths.Add(file.Path)) throw Invalid("duplicate file path");
            if (file.Bytes > limit - total) throw Invalid("download size");
            total += file.Bytes;
        }
        foreach (string path in paths)
            for (int separator = path.IndexOf('/'); separator >= 0; separator = path.IndexOf('/', separator + 1))
                if (paths.Contains(path[..separator])) throw Invalid("file path overlaps a directory");
        ValidateRoles(kind, files);
        JsonElement licenses = Property(item, "licenses");
        bool plugin = kind == MarketplaceKind.Plugin;
        MarketplaceLicenses declared = new(License(licenses, "code", plugin),
            License(licenses, "runtime", files.Any(file => file.Role == MarketplaceFileRole.Runtime)), License(licenses, "weights", !plugin));
        if ((!plugin && (declared.Code != null || declared.Runtime != null)) || (plugin && declared.Weights != null))
            throw Invalid("license categories");

        JsonElement official = Property(item, "official");
        if (official.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid("official");
        return new(repository, kind, id, Text(item, "name", 120), Text(item, "publisher", 120),
            official.GetBoolean() && repository.AbsoluteUri == MarketplaceSettings.DefaultSource,
            Text(item, "description", 2000, multiline: true), Version(item, "version"),
            Version(item, "minAppVersion"), Version(item, "minSdkVersion"), rids, declared, files, total);
    }

    private static void ValidateRoles(MarketplaceKind kind, MarketplaceFile[] files)
    {
        if (kind == MarketplaceKind.Plugin)
        {
            if (files.Count(file => file.Role == MarketplaceFileRole.Bundle && !file.Path.Contains('/') &&
                    file.Path.EndsWith(".plugin.json", StringComparison.Ordinal)) != 1 ||
                files.Count(file => file.Role == MarketplaceFileRole.Bundle) != 1 ||
                files.Count(file => file.Role == MarketplaceFileRole.Assembly && file.Path.EndsWith(".dll", StringComparison.Ordinal)) != 1 ||
                files.Count(file => file.Role == MarketplaceFileRole.Assembly) != 1 ||
                files.Any(file => file.Role is MarketplaceFileRole.ModelManifest or MarketplaceFileRole.Weights))
                throw Invalid("plugin files");
        }
        else if (files.Count(file => file is { Role: MarketplaceFileRole.ModelManifest, Path: "manifest.json" }) != 1 ||
                 files.Count(file => file is { Role: MarketplaceFileRole.Weights, Path: "model.onnx" }) != 1 ||
                 files.Count(file => file.Role != MarketplaceFileRole.License) != 2)
            throw Invalid("model files");
    }

    private static MarketplaceFile ParseFile(JsonElement item, Uri index)
    {
        MarketplaceFileRole role = Text(item, "role", 16) switch
        {
            "bundle" => MarketplaceFileRole.Bundle, "assembly" => MarketplaceFileRole.Assembly,
            "runtime" => MarketplaceFileRole.Runtime, "resource" => MarketplaceFileRole.Resource,
            "license" => MarketplaceFileRole.License, "model-manifest" => MarketplaceFileRole.ModelManifest,
            "weights" => MarketplaceFileRole.Weights, _ => throw Invalid("file role")
        };
        string path = Text(item, "path", 200);
        string url = Text(item, "url", 2048);
        long bytes = Number(item, "bytes");
        string hash = Text(item, "sha256", 64);
        if (!SafePath(path) || bytes <= 0 || !IsHash(hash)) throw Invalid("file path, size or hash");
        Uri target = SafePath(url) ? new Uri(index, url) : PublicHttps(url);
        return new(role, path, target, bytes, hash);
    }

    internal static Uri PublicHttps(string value)
    {
        if (!value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.Contains('\\') ||
            value.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)) ||
            !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0 || MediaSourceMenu.PublicUrl(value) is null)
            throw Invalid("public HTTPS URL");
        return uri;
    }

    internal static bool SafePath(string value) => value.Length is > 0 and <= 200 && value.Split('/').All(part =>
        part.Length is > 0 and <= 100 && part[0] != '.' && !part.EndsWith('.') &&
        part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && !DeviceName().IsMatch(part));

    internal static bool IsHash(string? value) => value is { Length: 64 } &&
        value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static string? License(JsonElement item, string name, bool required)
    {
        if (item.ValueKind != JsonValueKind.Object) throw Invalid("licenses");
        if (!item.TryGetProperty(name, out JsonElement value) && !required) return null;
        string id = TextValue(value, name, 100);
        return LicenseIds.Value.Contains(id) ? id : throw Invalid("SPDX license");
    }

    private static HashSet<string> ReadLicenseIds()
    {
        using Stream stream = typeof(MarketplaceIndex).Assembly.GetManifestResourceStream("MeowChan.Marketplace.SpdxLicenseIds.txt")
            ?? throw new InvalidOperationException("Missing bundled SPDX identifiers.");
        using StreamReader reader = new(stream);
        HashSet<string> ids = new(StringComparer.Ordinal);
        while (reader.ReadLine() is { } id) ids.Add(id);
        return ids;
    }

    private static SemanticVersion Version(JsonElement item, string name)
    {
        string value = Text(item, name, 100);
        return !value.StartsWith('v') && SemanticVersion.TryParse(value, out SemanticVersion? version) ? version : throw Invalid(name);
    }

    private static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) ? value : throw Invalid(name);
    private static JsonElement Array(JsonElement item, string name, int min, int max)
    {
        JsonElement value = Property(item, name);
        return value.ValueKind == JsonValueKind.Array && value.GetArrayLength() >= min && value.GetArrayLength() <= max
            ? value : throw Invalid(name);
    }
    private static long Number(JsonElement item, string name)
    {
        JsonElement value = Property(item, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : throw Invalid(name);
    }
    private static string Text(JsonElement item, string name, int max, bool multiline = false) => TextValue(Property(item, name), name, max, multiline);
    private static string TextValue(JsonElement value, string name, int max, bool multiline = false)
    {
        if (value.ValueKind != JsonValueKind.String) throw Invalid(name);
        string? text;
        try { text = value.GetString(); }
        catch (InvalidOperationException) { throw Invalid(name); }
        return string.IsNullOrWhiteSpace(text) || text.Length > max || text != text.Trim() ||
            text.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ||
                (char.IsControl(c) && !(multiline && c == '\n'))) ? throw Invalid(name) : text;
    }

    private static InvalidDataException Invalid(string field) => new("Invalid marketplace " + field + ".");

    [GeneratedRegex(@"\A[a-z0-9]+(?:[.-][a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PackageId();
    [GeneratedRegex(@"\A(?:any|[a-z0-9]+(?:-[a-z0-9]+)+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex RuntimeId();
    [GeneratedRegex(@"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\.|\z)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();
}
