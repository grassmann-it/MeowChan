using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;

namespace MeowChan.Desktop.Theming;

internal sealed record UserTheme(Guid Id, string Name, ThemeTokenTheme BaseTheme, ThemeColorOverrides Overrides)
{
    internal ThemeTokenDocument? Document { get; init; }
    internal Guid? PackageId { get; init; }
    internal bool FollowsSystem => Document?.Variants.Count == 2;
    internal string Preference => ThemePreference.ForUser(Id);
}

internal enum UserThemeError { None, InvalidName, DuplicateName }

/// <summary>Named palettes and versioned documents saved alongside the independent Dark and Light colour overrides.</summary>
public sealed class UserThemeLibrary
{
    internal const int MaximumNameLength = 80;

    internal static UserThemeLibrary Empty { get; } = new([]);
    internal ImmutableArray<UserTheme> Themes { get; }

    private UserThemeLibrary(ImmutableArray<UserTheme> themes) => Themes = themes;

    internal UserTheme? Find(string? preference) => ThemePreference.TryGetUserId(preference, out Guid id)
        ? Themes.FirstOrDefault(theme => theme.Id == id) : null;

    internal static bool TryNormalizeName(string? name, out string normalized)
    {
        normalized = name?.Trim() ?? string.Empty;
        if (normalized.Length is 0 or > MaximumNameLength) return false;
        for (int i = 0; i < normalized.Length; i++)
        {
            char character = normalized[i];
            if (char.IsControl(character) || character is '\u2028' or '\u2029') return false;
            if (!char.IsSurrogate(character)) continue;
            if (!char.IsSurrogatePair(normalized, i)) return false;
            i++;
        }
        return true;
    }

    internal UserThemeError TryAdd(string? name, ThemeTokenTheme baseTheme, ThemeColorOverrides overrides,
        out UserThemeLibrary library, out UserTheme? theme, ThemeTokenDocument? document = null, Guid? packageId = null)
    {
        library = this;
        theme = null;
        UserThemeError error = ValidateName(name, out string normalized);
        if (error != UserThemeError.None) return error;

        if (document != null)
        {
            document = document.WithColors(baseTheme, overrides) with { Meta = document.Meta with { Name = normalized } };
            theme = new UserTheme(Guid.NewGuid(), normalized, document.DefaultBase, ThemeTokenResolver.ColorOverrides(document))
                { Document = document, PackageId = packageId };
        }
        else theme = new UserTheme(Guid.NewGuid(), normalized, baseTheme, KeepBase(baseTheme, overrides));
        library = new UserThemeLibrary(Themes.Add(theme));
        return UserThemeError.None;
    }

    internal UserThemeError ValidateName(string? name) => ValidateName(name, out _);

    private UserThemeError ValidateName(string? name, out string normalized)
    {
        if (!TryNormalizeName(name, out normalized)) return UserThemeError.InvalidName;
        foreach (UserTheme theme in Themes)
            if (StringComparer.OrdinalIgnoreCase.Equals(theme.Name, normalized)) return UserThemeError.DuplicateName;
        return UserThemeError.None;
    }

    internal UserThemeLibrary Update(UserTheme theme, ThemeColorOverrides overrides, ThemeTokenTheme? variant = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        UserTheme current = Find(theme.Preference) ?? throw new ArgumentException("The theme is no longer in the library.", nameof(theme));
        if (current.Document is { } document)
        {
            ThemeTokenDocument updated = document.WithColors(variant ?? current.BaseTheme, overrides);
            return ReferenceEquals(document, updated) ? this : new UserThemeLibrary(Themes.Replace(current,
                current with { Overrides = ThemeTokenResolver.ColorOverrides(updated), Document = updated }));
        }
        ThemeColorOverrides next = KeepBase(current.BaseTheme, overrides);
        return current.Overrides.Equals(next) ? this : new UserThemeLibrary(Themes.Replace(current, current with { Overrides = next }));
    }

    internal UserThemeLibrary Remove(UserTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (Find(theme.Preference) is not { } current) return this;
        return Themes.Length == 1 ? Empty : new UserThemeLibrary(Themes.Remove(current));
    }

    internal UserThemeLibrary MergeDraft(UserThemeLibrary baseline, UserThemeLibrary edited)
    {
        if (edited.SameAs(baseline)) return this;
        if (SameAs(baseline) || SameAs(edited)) return edited;

        var merged = Themes.ToDictionary(theme => theme.Id);
        var changes = edited.Themes.ToDictionary(theme => theme.Id);
        foreach (UserTheme original in baseline.Themes)
        {
            changes.Remove(original.Id, out UserTheme? wanted);
            if (wanted == original) continue;
            UserTheme? current = merged.GetValueOrDefault(original.Id);
            if (current != original && current != wanted)
                throw new InvalidOperationException("The same theme has changed since the settings were opened.");
            if (wanted == null) merged.Remove(original.Id);
            else merged[original.Id] = wanted;
        }

        foreach (UserTheme added in changes.Values)
        {
            if (merged.TryGetValue(added.Id, out UserTheme? current) && current != added)
                throw new InvalidOperationException("A different theme with the same identity was added since the settings were opened.");
            merged[added.Id] = added;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var themes = ImmutableArray.CreateBuilder<UserTheme>();
        // Keep the live presentation order and append newly added entries in their draft order.
        foreach (UserTheme entry in Themes.Concat(edited.Themes))
        {
            if (!merged.Remove(entry.Id, out UserTheme? theme)) continue;
            if (!names.Add(theme.Name))
                throw new InvalidOperationException("A theme with this name was added since the settings were opened.");
            themes.Add(theme);
        }
        return new UserThemeLibrary(themes.ToImmutable());
    }

    private bool SameAs(UserThemeLibrary other) => ReferenceEquals(this, other) || Themes.SequenceEqual(other.Themes);

    internal bool ReferencesPackage(Guid id) => Themes.Any(theme => theme.PackageId == id);

    internal UserThemeLibrary ForPortableSettings() => Themes.IsEmpty ? this
        : new UserThemeLibrary(Themes.Select(theme => theme with
        {
            PackageId = null,
            Document = theme.Document is { } document ? PortableDocument(document) : null,
        }).ToImmutableArray());

    internal static ThemeTokenDocument PortableDocument(ThemeTokenDocument document)
    {
        ThemeTokenDocument portable = document.WithoutPackageAssets();
        if (ReferenceEquals(portable, document)) return document;

        return portable with
        {
            Variants = portable.Variants.ToFrozenDictionary(pair => pair.Key, pair => RemovePackFontMetadata(pair.Value))
        };
    }

    // The local family keeps its name and fallbacks. Licenses and extra faces belong to the bundled files.
    private static ThemeVariantLayer RemovePackFontMetadata(ThemeVariantLayer layer)
    {
        if (layer.Typography is not { } type) return layer;
        return layer with
        {
            Typography = type with { Ui = LocalFamily(type.Ui), Reading = LocalFamily(type.Reading), Mono = LocalFamily(type.Mono) }
        };

        static ThemeFontReference? LocalFamily(ThemeFontReference? font) =>
            font is { Source: "family" } ? font with { License = null, Faces = null } : font;
    }

    internal static bool IsPackLicense(string? license) => license is { Length: > 0 and <= DesignTokenBounds.MaxMetadataLength }
        && !string.IsNullOrWhiteSpace(license) && !license.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    private static ThemeColorOverrides KeepBase(ThemeTokenTheme baseTheme, ThemeColorOverrides overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        return baseTheme switch
        {
            ThemeTokenTheme.Dark => overrides.Light.Count == 0 ? overrides : overrides.ResetTheme(ThemeTokenTheme.Light),
            ThemeTokenTheme.Light => overrides.Dark.Count == 0 ? overrides : overrides.ResetTheme(ThemeTokenTheme.Dark),
            _ => throw new ArgumentOutOfRangeException(nameof(baseTheme))
        };
    }

    internal sealed class Converter : JsonConverter<UserThemeLibrary>
    {
        public Converter() { }

        public override bool HandleNull => true;

        public override UserThemeLibrary Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return Empty;
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                reader.Skip();
                Log.Warning("The user theme library in the settings was not an array and was ignored.");
                return Empty;
            }

            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            var themes = ImmutableArray.CreateBuilder<UserTheme>();
            var ids = new HashSet<Guid>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var droppedSeeds = new List<string>();
            int droppedThemes = 0;
            foreach (JsonElement entry in document.RootElement.EnumerateArray())
            {
                UserTheme? theme = null;
                // This record can contain an undecodable string even when the surrounding document parses.
                try { theme = ReadTheme(entry, droppedSeeds); }
                catch (InvalidOperationException) { }
                if (theme == null || ids.Contains(theme.Id) || names.Contains(theme.Name))
                {
                    droppedThemes++;
                    continue;
                }
                ids.Add(theme.Id);
                names.Add(theme.Name);
                themes.Add(theme);
            }
            if (droppedThemes > 0 || droppedSeeds.Count > 0)
                Log.Warning("Ignored {Themes} user themes and {Seeds} user theme colour entries in the settings.", droppedThemes, droppedSeeds.Count);
            return themes.Count == 0 ? Empty : new UserThemeLibrary(themes.ToImmutable());
        }

        private static UserTheme? ReadTheme(JsonElement entry, ICollection<string> droppedSeeds)
        {
            if (entry.ValueKind != JsonValueKind.Object || !Guid.TryParseExact(StringProperty(entry, "Id"), "N", out Guid id) ||
                id == Guid.Empty || !TryNormalizeName(StringProperty(entry, "Name"), out string name)) return null;

            if (entry.TryGetProperty("Document", out JsonElement json))
            {
                if (json.ValueKind != JsonValueKind.Object) return null;
                ThemeTokenParseResult parsed = ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(json.GetRawText()),
                    DesignTokenBounds.ThemeTokenMaxEntriesMaximum, DesignTokenBounds.ThemeFileLimitKiBMaximum * 1024, savedTheme: true);
                if (!parsed.Success || parsed.Document is not { SourceFormatVersion: DesignTokenContract.FormatVersionV2 } document ||
                    document.Meta.Name != name) return null;
                Guid? packageId = null;
                if (entry.TryGetProperty("PackageId", out JsonElement package))
                {
                    if (package.ValueKind != JsonValueKind.String || !Guid.TryParseExact(package.GetString(), "N", out Guid parsedId)
                        || parsedId == Guid.Empty || !IsPackLicense(document.Meta.License)) return null;
                    packageId = parsedId;
                }
                return new UserTheme(id, name, document.DefaultBase, ThemeTokenResolver.ColorOverrides(document))
                    { Document = document, PackageId = packageId };
            }
            if (!entry.TryGetProperty("Seeds", out JsonElement seeds) || seeds.ValueKind != JsonValueKind.Object) return null;

            ThemeTokenTheme? baseTheme = StringProperty(entry, "Base") switch
            {
                ThemeColorOverrides.DarkKey => ThemeTokenTheme.Dark,
                ThemeColorOverrides.LightKey => ThemeTokenTheme.Light,
                _ => null
            };
            if (baseTheme is not { } theme) return null;
            var colors = seeds.EnumerateObject().Select(seed => new KeyValuePair<string, string?>(seed.Name,
                seed.Value.ValueKind == JsonValueKind.String ? seed.Value.GetString() : null));
            ThemeColorOverrides overrides = ThemeColorOverrides.Create(theme == ThemeTokenTheme.Light ? colors : null,
                theme == ThemeTokenTheme.Dark ? colors : null, droppedSeeds);
            return new UserTheme(id, name, theme, overrides);
        }

        private static string? StringProperty(JsonElement element, string property) =>
            element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        public override void Write(Utf8JsonWriter writer, UserThemeLibrary value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (UserTheme theme in (value ?? Empty).Themes)
            {
                writer.WriteStartObject();
                writer.WriteString("Id", theme.Id.ToString("N"));
                writer.WriteString("Name", theme.Name);
                if (theme.Document is { } document)
                {
                    if (theme.PackageId is { } pack) writer.WriteString("PackageId", pack.ToString("N"));
                    writer.WritePropertyName("Document");
                    writer.WriteRawValue(ThemeTokenDocumentFile.SerializeV2(document));
                    writer.WriteEndObject();
                    continue;
                }
                writer.WriteString("Base", theme.BaseTheme == ThemeTokenTheme.Dark ? ThemeColorOverrides.DarkKey : ThemeColorOverrides.LightKey);
                writer.WriteStartObject("Seeds");
                foreach (var (seed, hex) in theme.Overrides.For(theme.BaseTheme).OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    writer.WriteString(seed, hex);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
    }
}
