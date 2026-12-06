using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

/// <summary>
/// The remembered bottom dock state of one view (BD-02): its state (half, rail, closed or full), the height the person chose for the
/// half-size dock and the active tab. A view preference like the window geometry, not a setting: the views write it through
/// <c>SaveViewPreferencesAsync</c>, no editor shows it and the portable settings export leaves it out. The values are immutable, so a
/// value copy shares the instance.
/// </summary>
/// <param name="Mode">The persisted name of the dock state: Pinned (half), Rail, Hidden or Full.</param>
/// <param name="Height">The remembered height of the half-size dock in DIP, or null to use the configured default.</param>
/// <param name="TabId">The id of the active tab, or null.</param>
public sealed record BottomDockViewPreference(string Mode, double? Height, string? TabId)
{
    /// <summary>Four views in 1.2.0 (the Reader follows in 1.3); the bound only keeps a hand-written document small.</summary>
    internal const int MaximumViews = 16;
    internal const int MaximumKeyLength = 32;
    internal const int MaximumTabIdLength = 64;
    internal const string ModeProperty = "Mode", HeightProperty = "Height", TabProperty = "TabId";

    /// <summary>Whether the entry may be saved as it is; the loader, the setter and Validate agree on this.</summary>
    internal bool IsValid => IsMode(Mode) && (Height is null || IsHeight(Height.Value)) && IsTabId(TabId);

    internal static bool IsValidEntry(string? key, BottomDockViewPreference? preference) =>
        preference != null && IsKey(key) && preference.IsValid;

    /// <summary>The persisted key of a view is its name.</summary>
    internal static string Key(BottomDockViewKind view) => view switch
    {
        BottomDockViewKind.Downloads => nameof(BottomDockViewKind.Downloads),
        BottomDockViewKind.Archive => nameof(BottomDockViewKind.Archive),
        BottomDockViewKind.Media => nameof(BottomDockViewKind.Media),
        BottomDockViewKind.Gallery => nameof(BottomDockViewKind.Gallery),
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    /// <summary>The persisted name of a dock state. The overlay is transient and rests on the rail, so it is remembered as the rail.</summary>
    internal static string ModeKey(DockMode mode) => mode switch
    {
        DockMode.Pinned => nameof(DockMode.Pinned),
        DockMode.Hidden => nameof(DockMode.Hidden),
        DockMode.Full => nameof(DockMode.Full),
        _ => nameof(DockMode.Rail)
    };

    internal static DockMode ParseMode(string? mode) => mode switch
    {
        nameof(DockMode.Pinned) => DockMode.Pinned,
        nameof(DockMode.Hidden) => DockMode.Hidden,
        nameof(DockMode.Full) => DockMode.Full,
        _ => DockMode.Rail
    };

    /// <summary>Tab ids are short identifiers of the view that hosts the dock; anything else is forgotten rather than saved.</summary>
    internal static string? NormalizeTabId(string? tabId) => IsTabId(tabId) ? tabId : null;

    /// <summary>The state as the dock host applies it, using the current settings when no height was remembered.</summary>
    internal BottomDockViewState ToState(BottomDockLimits limits) =>
        new(ParseMode(Mode), BottomDockPlan.NormalizeExtent(Height ?? 0, limits), TabId);

    /// <summary>
    /// Reads one entry of a saved document. Null when it is not an object or names no remembered state, so the view starts in its
    /// default state; a height or tab that cannot be read is simply not remembered.
    /// </summary>
    internal static BottomDockViewPreference? Read(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(ModeProperty, out JsonElement mode)
            || mode.ValueKind != JsonValueKind.String
            || mode.GetString() is not { } modeName
            || !IsMode(modeName)) return null;

        double? height = null;
        if (element.TryGetProperty(HeightProperty, out JsonElement heightElement) && heightElement.ValueKind == JsonValueKind.Number
            && heightElement.TryGetDouble(out double stored) && double.IsFinite(stored) && stored > 0)
            height = Math.Min(stored, BottomDockPlan.MaxStoredExtent);

        string? tabId = element.TryGetProperty(TabProperty, out JsonElement tab) && tab.ValueKind == JsonValueKind.String
            ? tab.GetString() : null;
        return new BottomDockViewPreference(modeName, height, NormalizeTabId(tabId));
    }

    /// <summary>A view name (letters and digits only): known or not, such a key is kept so a newer version's entry survives.</summary>
    internal static bool IsKey([NotNullWhen(true)] string? key) =>
        !string.IsNullOrEmpty(key) && key.Length <= MaximumKeyLength && key.All(char.IsLetterOrDigit);

    private static bool IsMode([NotNullWhen(true)] string? mode) =>
        mode is nameof(DockMode.Pinned) or nameof(DockMode.Rail) or nameof(DockMode.Hidden) or nameof(DockMode.Full);

    private static bool IsHeight(double height) =>
        double.IsFinite(height) && height > 0 && height <= BottomDockPlan.MaxStoredExtent;

    // Null is a valid tab id (none active), so this predicate says nothing about null.
    private static bool IsTabId(string? tabId) =>
        tabId is null || tabId.Length is > 0 and <= MaximumTabIdLength && !tabId.Any(char.IsControl);
}

public partial class Config
{
    // ---- Settings (portable): the limits of the bottom dock --------------------------------------------------------

    /// <summary>Height of the half-size bottom dock after Enter, a double-click on its grip or in a new profile (DIP).</summary>
    public int BottomDockDefaultHeight { get; set; } = BottomDockDefaultHeightDefault;
    internal const int BottomDockDefaultHeightDefault = 280, BottomDockDefaultHeightMinimum = 160, BottomDockDefaultHeightMaximum = 600;

    /// <summary>The smallest height of the half-size dock (DIP); dragging below half of it snaps the dock onto its rail.</summary>
    public int BottomDockMinHeight { get; set; } = BottomDockMinHeightDefault;
    internal const int BottomDockMinHeightDefault = 120, BottomDockMinHeightMinimum = 96, BottomDockMinHeightMaximum = 240;

    /// <summary>The largest share of the content height a pinned dock may take (%), subject to the main area's height floor.</summary>
    public int BottomDockMaxHeightPercent { get; set; } = BottomDockMaxHeightPercentDefault;
    internal const int BottomDockMaxHeightPercentDefault = 70, BottomDockMaxHeightPercentMinimum = 40,
        BottomDockMaxHeightPercentMaximum = 85;

    /// <summary>The minimum gallery picture height protected by the half-dock layout in DIP.</summary>
    public int GalleryMinPictureHeight { get; set; } = GalleryMinPictureHeightDefault;
    internal const int GalleryMinPictureHeightDefault = 240, GalleryMinPictureHeightMinimum = 160, GalleryMinPictureHeightMaximum = 480;

    // ---- View preference (profile-local): what each view remembers -------------------------------------------------

    private Dictionary<string, BottomDockViewPreference> _bottomDockViews = new(StringComparer.Ordinal);

    /// <summary>
    /// The remembered bottom dock state per view, keyed by the view's name. A damaged entry never invalidates the settings file: it
    /// is dropped, and the view starts in its default state. Read and write it through <see cref="GetBottomDockState"/> and
    /// <see cref="SetBottomDockState"/>.
    /// </summary>
    [JsonInclude, JsonConverter(typeof(BottomDockViewsConverter))]
    internal Dictionary<string, BottomDockViewPreference> BottomDockViews
    {
        get => _bottomDockViews;
        set => _bottomDockViews = value == null
            ? new(StringComparer.Ordinal)
            : new(value.Where(pair => BottomDockViewPreference.IsValidEntry(pair.Key, pair.Value)), StringComparer.Ordinal);
    }

    /// <summary>The three limits as the dock host consumes them (<c>BottomDockHost.Limits</c>).</summary>
    internal BottomDockLimits GetBottomDockLimits() =>
        new(BottomDockDefaultHeight, BottomDockMinHeight, BottomDockMaxHeightPercent);

    /// <summary>
    /// The remembered state of the view's bottom dock, or the view's start state when nothing is remembered.
    /// Older Downloads profiles only saved an entry after a dock action, so the former implicit half-open
    /// default migrates to hidden through this fallback. Explicit choices retain their state and extent.
    /// </summary>
    internal BottomDockViewState GetBottomDockState(BottomDockViewKind view)
    {
        BottomDockLimits limits = GetBottomDockLimits();
        if (BottomDockViews.TryGetValue(BottomDockViewPreference.Key(view), out BottomDockViewPreference? preference))
            return preference.ToState(limits);
        DockWish wish = BottomDockPlan.DefaultWish(view, limits);
        return new BottomDockViewState(wish.Mode, wish.Extent, null);
    }

    /// <summary>
    /// Remembers what a dock host captured (<c>CaptureState</c>) for the view. Call it on the draft that a
    /// <c>SaveViewPreferencesAsync</c> callback receives, like every other view preference. The overlay is transient and rests on the
    /// rail, so it is remembered as the rail.
    /// </summary>
    internal void SetBottomDockState(BottomDockViewKind view, BottomDockViewState state)
    {
        // Copy on write: the final-write loop clones the live settings on another thread and may be reading the current dictionary.
        // Mode, height and tab are normalized here, so whatever the host captured meets the saved invariant.
        Dictionary<string, BottomDockViewPreference> updated = new(BottomDockViews, StringComparer.Ordinal)
        {
            [BottomDockViewPreference.Key(view)] = new BottomDockViewPreference(
                BottomDockViewPreference.ModeKey(state.Mode),
                BottomDockPlan.NormalizeExtent(state.Height, GetBottomDockLimits()),
                BottomDockViewPreference.NormalizeTabId(state.ActiveTabId))
        };
        BottomDockViews = updated;
    }

    private void ValidateBottomDock()
    {
        if (BottomDockDefaultHeight is < BottomDockDefaultHeightMinimum or > BottomDockDefaultHeightMaximum)
            throw new ArgumentOutOfRangeException(nameof(BottomDockDefaultHeight), $"Supported range is {BottomDockDefaultHeightMinimum} to {BottomDockDefaultHeightMaximum}.");
        if (BottomDockMinHeight is < BottomDockMinHeightMinimum or > BottomDockMinHeightMaximum)
            throw new ArgumentOutOfRangeException(nameof(BottomDockMinHeight), $"Supported range is {BottomDockMinHeightMinimum} to {BottomDockMinHeightMaximum}.");
        if (BottomDockMaxHeightPercent is < BottomDockMaxHeightPercentMinimum or > BottomDockMaxHeightPercentMaximum)
            throw new ArgumentOutOfRangeException(nameof(BottomDockMaxHeightPercent), $"Supported range is {BottomDockMaxHeightPercentMinimum} to {BottomDockMaxHeightPercentMaximum}.");
        if (GalleryMinPictureHeight is < GalleryMinPictureHeightMinimum or > GalleryMinPictureHeightMaximum)
            throw new ArgumentOutOfRangeException(nameof(GalleryMinPictureHeight), $"Supported range is {GalleryMinPictureHeightMinimum} to {GalleryMinPictureHeightMaximum}.");

        // The default height is what Enter, a double-click on the grip and a new profile use; it must be a height the dock can have.
        if (BottomDockDefaultHeight < BottomDockMinHeight)
            throw new ArgumentOutOfRangeException(nameof(BottomDockDefaultHeight), "The default height of the bottom dock must be at least its minimum height.");
        if (BottomDockViews == null || BottomDockViews.Count > BottomDockViewPreference.MaximumViews)
            throw new InvalidDataException("Saved bottom dock state is invalid.");
        foreach ((string key, BottomDockViewPreference preference) in BottomDockViews)
            if (!BottomDockViewPreference.IsValidEntry(key, preference))
                throw new InvalidDataException("Saved bottom dock state is invalid.");
    }

    private void CopyBottomDockLimitsFrom(Config source)
    {
        BottomDockDefaultHeight = source.BottomDockDefaultHeight;
        BottomDockMinHeight = source.BottomDockMinHeight;
        BottomDockMaxHeightPercent = source.BottomDockMaxHeightPercent;
        GalleryMinPictureHeight = source.GalleryMinPictureHeight;
    }

    /// <summary>
    /// A hand-edited file or one written by a version with other ranges may lie outside today's limits: clamp it like the other
    /// stored limits. An edited candidate has to pass Validate untouched instead.
    /// </summary>
    private void ClampStoredBottomDockLimits()
    {
        BottomDockDefaultHeight = Math.Clamp(BottomDockDefaultHeight, BottomDockDefaultHeightMinimum, BottomDockDefaultHeightMaximum);
        BottomDockMinHeight = Math.Clamp(BottomDockMinHeight, BottomDockMinHeightMinimum, BottomDockMinHeightMaximum);
        BottomDockMaxHeightPercent = Math.Clamp(BottomDockMaxHeightPercent, BottomDockMaxHeightPercentMinimum, BottomDockMaxHeightPercentMaximum);
        if (BottomDockDefaultHeight < BottomDockMinHeight) BottomDockDefaultHeight = BottomDockMinHeight;
        GalleryMinPictureHeight = Math.Clamp(GalleryMinPictureHeight, GalleryMinPictureHeightMinimum, GalleryMinPictureHeightMaximum);
    }
}

// Invalid presentation preferences must not discard valid download/session settings.
internal sealed class BottomDockViewsConverter : JsonConverter<Dictionary<string, BottomDockViewPreference>>
{
    public override bool HandleNull => true;

    public override Dictionary<string, BottomDockViewPreference> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        Dictionary<string, BottomDockViewPreference> result = new(StringComparer.Ordinal);
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return result;
        }
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            if (result.Count >= BottomDockViewPreference.MaximumViews) break;
            if (!BottomDockViewPreference.IsKey(property.Name)
                || BottomDockViewPreference.Read(property.Value) is not { } preference) continue;
            result[property.Name] = preference;
        }
        return result;
    }

    // Keyed by view name in ordinal order, so an unchanged state always serializes to the same bytes.
    public override void Write(Utf8JsonWriter writer, Dictionary<string, BottomDockViewPreference> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value != null)
            foreach ((string key, BottomDockViewPreference preference) in value.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(key);
                writer.WriteStartObject();
                writer.WriteString(BottomDockViewPreference.ModeProperty, preference.Mode);
                if (preference.Height is { } height)
                    writer.WriteNumber(BottomDockViewPreference.HeightProperty, height);
                writer.WriteString(BottomDockViewPreference.TabProperty, preference.TabId);
                writer.WriteEndObject();
            }
        writer.WriteEndObject();
    }
}
