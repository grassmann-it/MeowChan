using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MeowChan.Desktop.WorkViews;

/// <summary>Where the person wants one action of a customizable bar: <see cref="Default"/> = what the work view says.</summary>
public enum ToolbarPlacement { Default, Bar, Menu }

/// <summary>How the actions of a bar are labelled: icon and text (default) or the icon alone (name stays as tooltip and accessible name).</summary>
public enum ToolbarLabels { Text, Icons }

/// <summary>The person's placement, pin and label choices for one action.</summary>
public sealed record ToolbarItemChoice(string Id, ToolbarPlacement Placement, bool Pinned, ToolbarItemLabel Label = ToolbarItemLabel.Default);

/// <summary>
/// The saved choice for ONE bar (R15, Tom 06.12.): which actions stand on the bar or always under "More" (⋯), which ones are pinned
/// (the last to move under "More" when the window gets narrow), the order of the actions and the label mode. Pure data: no controls.
/// An action not named here follows the work view. <see cref="Order"/> lists action ids in the wanted order (empty = the bar's own order).
/// </summary>
public sealed record ToolbarLayout(ToolbarLabels Labels, IReadOnlyList<string> Order, IReadOnlyList<ToolbarItemChoice> Items)
{
    public static ToolbarLayout Default { get; } = new(ToolbarLabels.Text, Array.Empty<string>(), Array.Empty<ToolbarItemChoice>());

    /// <summary>Nothing chosen: the bar looks and behaves as the work view says.</summary>
    public bool IsDefault => Labels == ToolbarLabels.Text && Order.Count == 0
        && Items.All(item => item.Placement == ToolbarPlacement.Default && !item.Pinned && item.Label == ToolbarItemLabel.Default);

    public ToolbarItemChoice? Choice(string id) => Items.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));

    internal ToolbarItemLabel LabelFor(string? id) => (id == null ? null : Choice(id)?.Label) switch
    {
        ToolbarItemLabel.Text => ToolbarItemLabel.Text,
        ToolbarItemLabel.Icon => ToolbarItemLabel.Icon,
        _ => Labels == ToolbarLabels.Icons ? ToolbarItemLabel.Icon : ToolbarItemLabel.Default
    };

    /// <summary>Canonical form: valid ids only, no duplicates or default choices, ordered by id so equal layouts format equally.</summary>
    public ToolbarLayout Normalize()
    {
        List<string> order = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string id in Order ?? Array.Empty<string>())
            if (ToolbarLayoutSet.IsValidId(id) && seen.Add(id) && order.Count < ToolbarLayoutSet.MaxItemsPerBar) order.Add(id);
        Dictionary<string, ToolbarItemChoice> items = new(StringComparer.Ordinal);
        foreach (ToolbarItemChoice item in Items ?? Array.Empty<ToolbarItemChoice>())
        {
            if (item == null || !ToolbarLayoutSet.IsValidId(item.Id) || !Enum.IsDefined(item.Placement)) continue;
            ToolbarItemChoice clean = item.Placement == ToolbarPlacement.Menu ? item with { Pinned = false, Label = ToolbarItemLabel.Default }
                : Enum.IsDefined(item.Label) ? item : item with { Label = ToolbarItemLabel.Default };
            if (clean.Placement == ToolbarPlacement.Default && !clean.Pinned && clean.Label == ToolbarItemLabel.Default) continue;
            if (items.Count < ToolbarLayoutSet.MaxItemsPerBar) items[clean.Id] = clean;
        }
        return new ToolbarLayout(Enum.IsDefined(Labels) ? Labels : ToolbarLabels.Text, order,
            items.Values.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The layout after the dialog edited only <paramref name="editedIds"/> (the actions of the current work view): the choices and the order
    /// entries of every other action stay as saved, the edited ones and the label mode come from <paramref name="edited"/>.
    /// </summary>
    public static ToolbarLayout MergeEdited(ToolbarLayout saved, ToolbarLayout edited, IEnumerable<string> editedIds)
    {
        HashSet<string> shown = new(editedIds, StringComparer.Ordinal);
        string[] order = saved.Order.Where(id => !shown.Contains(id)).Concat(edited.Order).ToArray();
        ToolbarItemChoice[] items = saved.Items.Where(item => !shown.Contains(item.Id)).Concat(edited.Items).ToArray();
        return new ToolbarLayout(edited.Labels, order, items).Normalize();
    }

    public bool SameAs(ToolbarLayout other)
    {
        ToolbarLayout a = Normalize(), b = other.Normalize();
        return a.Labels == b.Labels && a.Order.SequenceEqual(b.Order, StringComparer.Ordinal) && a.Items.SequenceEqual(b.Items);
    }
}

/// <summary>
/// The layouts of all customizable bars of a profile, keyed by the bar's key (its x:Name). Immutable; stored as one short JSON text in the
/// settings (<c>ToolbarLayouts</c>) so it travels with the settings export. Reading never throws: damaged parts are dropped.
/// </summary>
public sealed class ToolbarLayoutSet
{
    public const int MaxBars = 32, MaxItemsPerBar = 96, MaxIdLength = 96, MaxKeyLength = 64, MaxTextLength = 64 * 1024; // in UTF-8 bytes (64 KiB)

    public static ToolbarLayoutSet Empty { get; } = new(new Dictionary<string, ToolbarLayout>(StringComparer.Ordinal));

    private readonly Dictionary<string, ToolbarLayout> _bars;
    private readonly Dictionary<string, ToolbarItemChoice> _byItem = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _orderIndex = new(StringComparer.Ordinal);

    private ToolbarLayoutSet(Dictionary<string, ToolbarLayout> bars)
    {
        _bars = bars;
        foreach (ToolbarLayout layout in bars.Values)
        {
            foreach (ToolbarItemChoice item in layout.Items) _byItem[item.Id] = item;
            for (int i = 0; i < layout.Order.Count; i++) _orderIndex[layout.Order[i]] = i;
        }
    }

    public bool IsEmpty => _bars.Count == 0;

    public IEnumerable<string> BarKeys => _bars.Keys;

    public ToolbarLayout For(string barKey) => _bars.TryGetValue(barKey, out ToolbarLayout? layout) ? layout : ToolbarLayout.Default;

    /// <summary>The person's choice for one action id (null: the work view decides).</summary>
    public ToolbarItemChoice? ChoiceOf(string id) => _byItem.GetValueOrDefault(id);

    /// <summary>The position of an action in the order its bar's layout lists, or -1 when the person never ordered it.</summary>
    public int OrderIndexOf(string id) => _orderIndex.TryGetValue(id, out int index) ? index : -1;

    /// <summary>The set with <paramref name="barKey"/>'s layout replaced; a default layout removes the bar.</summary>
    public ToolbarLayoutSet With(string barKey, ToolbarLayout layout)
    {
        if (!IsValidKey(barKey)) return this;
        Dictionary<string, ToolbarLayout> bars = new(_bars, StringComparer.Ordinal);
        ToolbarLayout clean = layout.Normalize();
        if (clean.IsDefault) bars.Remove(barKey);
        else if (bars.ContainsKey(barKey) || bars.Count < MaxBars) bars[barKey] = clean;
        return new ToolbarLayoutSet(bars);
    }

    public bool SameAs(ToolbarLayoutSet other) => Format() == other.Format();

    internal static bool IsValidKey(string? key) => !string.IsNullOrEmpty(key) && key.Length <= MaxKeyLength && key.All(IsKeyChar);

    internal static bool IsValidId(string? id) => !string.IsNullOrEmpty(id) && id.Length <= MaxIdLength && id.All(IsKeyChar);

    private static bool IsKeyChar(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_';

    // ---- Text form: {"ReaderToolbar":{"labels":"icons","order":[..],"bar":[..],"menu":[..],"pin":[..],"text":[..],"icon":[..]}} ----

    /// <summary>The set as its saved text; "" when nothing is customized.</summary>
    public string Format()
    {
        if (_bars.Count == 0) return string.Empty;
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            foreach (string key in _bars.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                ToolbarLayout layout = _bars[key];
                writer.WriteStartObject(key);
                if (layout.Labels == ToolbarLabels.Icons) writer.WriteString("labels", "icons");
                WriteList(writer, "order", layout.Order);
                WriteList(writer, "bar", layout.Items.Where(i => i.Placement == ToolbarPlacement.Bar).Select(i => i.Id));
                WriteList(writer, "menu", layout.Items.Where(i => i.Placement == ToolbarPlacement.Menu).Select(i => i.Id));
                WriteList(writer, "pin", layout.Items.Where(i => i.Pinned).Select(i => i.Id));
                WriteList(writer, "text", layout.Items.Where(i => i.Label == ToolbarItemLabel.Text).Select(i => i.Id));
                WriteList(writer, "icon", layout.Items.Where(i => i.Label == ToolbarItemLabel.Icon).Select(i => i.Id));
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteList(Utf8JsonWriter writer, string name, IEnumerable<string> ids)
    {
        string[] list = ids.ToArray();
        if (list.Length == 0) return;
        writer.WriteStartArray(name);
        foreach (string id in list) writer.WriteStringValue(id);
        writer.WriteEndArray();
    }

    /// <summary>Reads a saved text; null, empty, oversized or damaged text gives what could be read (at worst <see cref="Empty"/>), never an exception.</summary>
    public static ToolbarLayoutSet Parse(string? text)
    {
        // A UTF-16 unit is at least one byte: a longer string is surely too big, a shorter one is measured as encoded.
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength || Encoding.UTF8.GetByteCount(text) > MaxTextLength) return Empty;
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return Empty;
            Dictionary<string, ToolbarLayout> bars = new(StringComparer.Ordinal);
            foreach (JsonProperty bar in document.RootElement.EnumerateObject())
            {
                if (bars.Count >= MaxBars) break;
                if (!IsValidKey(bar.Name) || bar.Value.ValueKind != JsonValueKind.Object) continue;
                ToolbarLayout layout = ReadBar(bar.Value).Normalize();
                if (!layout.IsDefault) bars[bar.Name] = layout;
            }
            return bars.Count == 0 ? Empty : new ToolbarLayoutSet(bars);
        }
        catch (JsonException) { return Empty; }
    }

    /// <summary>The saved spelling of <paramref name="text"/> (what <c>Config.ToolbarLayouts</c> stores).</summary>
    public static string Canonical(string? text) => Parse(text).Format();

    private static ToolbarLayout ReadBar(JsonElement bar)
    {
        ToolbarLabels labels = ToolbarLabels.Text;
        List<string> order = new();
        Dictionary<string, ToolbarItemChoice> items = new(StringComparer.Ordinal);
        foreach (JsonProperty member in bar.EnumerateObject())
        {
            switch (member.Name)
            {
                case "labels":
                    if (member.Value.ValueKind == JsonValueKind.String
                        && string.Equals(member.Value.GetString(), "icons", StringComparison.OrdinalIgnoreCase)) labels = ToolbarLabels.Icons;
                    break;
                case "order": order.AddRange(Strings(member.Value)); break;
                case "bar": foreach (string id in Strings(member.Value)) Set(items, id, i => i with { Placement = ToolbarPlacement.Bar }); break;
                case "menu": foreach (string id in Strings(member.Value)) Set(items, id, i => i with { Placement = ToolbarPlacement.Menu }); break;
                case "pin": foreach (string id in Strings(member.Value)) Set(items, id, i => i with { Pinned = true }); break;
                case "text": foreach (string id in Strings(member.Value)) Set(items, id, i => i with { Label = ToolbarItemLabel.Text }); break;
                case "icon": foreach (string id in Strings(member.Value)) Set(items, id, i => i with { Label = ToolbarItemLabel.Icon }); break;
            }
        }
        return new ToolbarLayout(labels, order, items.Values.ToArray());
    }

    private static void Set(Dictionary<string, ToolbarItemChoice> items, string id, Func<ToolbarItemChoice, ToolbarItemChoice> change)
    {
        if (items.Count >= MaxItemsPerBar && !items.ContainsKey(id)) return;
        items[id] = change(items.GetValueOrDefault(id) ?? new ToolbarItemChoice(id, ToolbarPlacement.Default, false));
    }

    private static IEnumerable<string> Strings(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array) yield break;
        int count = 0;
        foreach (JsonElement element in array.EnumerateArray())
        {
            if (++count > MaxItemsPerBar) yield break;
            if (element.ValueKind == JsonValueKind.String && element.GetString() is { } id && IsValidId(id)) yield return id;
        }
    }
}
