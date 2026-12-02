using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;

namespace MeowChan.Desktop.Theming;

internal sealed record UserTheme(Guid Id, string Name, ThemeTokenTheme BaseTheme, ThemeColorOverrides Overrides)
{
    internal string Preference => ThemePreference.ForUser(Id);
}

internal enum UserThemeError { None, InvalidName, DuplicateName, Full }

/// <summary>Named one-base palettes saved alongside the independent Dark and Light colour overrides.</summary>
public sealed class UserThemeLibrary
{
    internal const int MaximumNameLength = 80;
    internal const int MaximumThemes = 64;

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
        out UserThemeLibrary library, out UserTheme? theme)
    {
        library = this;
        theme = null;
        UserThemeError error = ValidateName(name, out string normalized);
        if (error != UserThemeError.None) return error;

        theme = new UserTheme(Guid.NewGuid(), normalized, baseTheme, KeepBase(baseTheme, overrides));
        library = new UserThemeLibrary(Themes.Add(theme));
        return UserThemeError.None;
    }

    internal UserThemeError ValidateName(string? name) => ValidateName(name, out _);

    private UserThemeError ValidateName(string? name, out string normalized)
    {
        if (!TryNormalizeName(name, out normalized)) return UserThemeError.InvalidName;
        foreach (UserTheme theme in Themes)
            if (StringComparer.OrdinalIgnoreCase.Equals(theme.Name, normalized)) return UserThemeError.DuplicateName;
        return Themes.Length >= MaximumThemes ? UserThemeError.Full : UserThemeError.None;
    }

    internal UserThemeLibrary Update(UserTheme theme, ThemeColorOverrides overrides)
    {
        ArgumentNullException.ThrowIfNull(theme);
        UserTheme current = Find(theme.Preference) ?? throw new ArgumentException("The theme is no longer in the library.", nameof(theme));
        ThemeColorOverrides next = KeepBase(current.BaseTheme, overrides);
        return current.Overrides.Equals(next) ? this : new UserThemeLibrary(Themes.Replace(current, current with { Overrides = next }));
    }

    internal UserThemeLibrary Remove(UserTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (Find(theme.Preference) is not { } current) return this;
        return Themes.Length == 1 ? Empty : new UserThemeLibrary(Themes.Remove(current));
    }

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
                if (themes.Count < MaximumThemes)
                {
                    // This record can contain an undecodable string even when the surrounding document parses.
                    try { theme = ReadTheme(entry, droppedSeeds); }
                    catch (InvalidOperationException) { }
                }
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
                id == Guid.Empty || !TryNormalizeName(StringProperty(entry, "Name"), out string name) ||
                !entry.TryGetProperty("Seeds", out JsonElement seeds) || seeds.ValueKind != JsonValueKind.Object) return null;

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
