using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Archive;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>The kind of a tag as the reader's tag bar shows it. TA-04's own tag kind can be put in front of <see cref="ReaderTagKinds.Detect"/>.</summary>
internal enum ReaderTagKind { General, Artist, Character, Copyright, Meta }

/// <summary>How one tag kind looks: its catalog icon, its colour token (Workspace.TagCategory.*), the typed prefix and the localization key of its name.</summary>
internal sealed record ReaderTagKindStyle(ReaderTagKind Kind, string Icon, string BrushKey, string Prefix, string TextKey, string NamedKey);

/// <summary>Pure, UI-free rules for tag kinds in the reader tag bar: prefix parsing, detection from known sources and the chip order.</summary>
internal static class ReaderTagKinds
{
    internal static readonly IReadOnlyList<ReaderTagKindStyle> Styles = new[]
    {
        new ReaderTagKindStyle(ReaderTagKind.General, "tag", "Workspace.TagCategory.General", string.Empty, "tags.kind.general", "tags.kind.general"),
        new ReaderTagKindStyle(ReaderTagKind.Artist, "edit-2", "Workspace.TagCategory.Artist", "artist:", "tags.kind.artist", "tags.kind.artistNamed"),
        new ReaderTagKindStyle(ReaderTagKind.Character, "image", "Workspace.TagCategory.Character", "character:", "tags.kind.character", "tags.kind.characterNamed"),
        new ReaderTagKindStyle(ReaderTagKind.Copyright, "book-open", "Workspace.TagCategory.Copyright", "copyright:", "tags.kind.copyright", "tags.kind.copyrightNamed"),
        new ReaderTagKindStyle(ReaderTagKind.Meta, "info", "Workspace.TagCategory.Meta", "meta:", "tags.kind.meta", "tags.kind.metaNamed")
    };

    internal static ReaderTagKindStyle StyleOf(ReaderTagKind kind) => Styles[(int)kind];

    /// <summary>The kind a name states by an explicit prefix ("artist:name"); null without one. A prefix alone, without a name behind it, states nothing.</summary>
    internal static ReaderTagKind? FromPrefix(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string text = name.TrimStart();
        foreach (ReaderTagKindStyle style in Styles)
            if (style.Prefix.Length > 0 && text.Length > style.Prefix.Length
                && text.StartsWith(style.Prefix, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(text[style.Prefix.Length..])) return style.Kind;
        return null;
    }

    /// <summary>
    /// The kind of a tag, first match wins: (a) <paramref name="primary"/>, the profile's own kind of the tag (TA-04 slot, may be null),
    /// (b) an explicit prefix, (c) <paramref name="source"/>, what the loaded provider catalog knows about the name (a memory lookup, no I/O).
    /// Null when nothing is known; callers then show no mark.
    /// </summary>
    internal static ReaderTagKind? Detect(string name, Func<string, ReaderTagKind?>? primary = null, Func<string, ReaderTagKind?>? source = null)
    {
        if (primary?.Invoke(name) is { } own && own != ReaderTagKind.General) return own;
        if (FromPrefix(name) is { } prefixed) return prefixed;
        ReaderTagKind? known = source?.Invoke(name);
        return known is { } kind && kind != ReaderTagKind.General ? kind : null;
    }

    /// <summary>The name without a kind prefix that <see cref="FromPrefix"/> recognises, for the label of a chip that already has the mark.</summary>
    internal static string StripPrefix(string name)
    {
        if (FromPrefix(name) is not { } kind) return name;
        string text = name.TrimStart();
        return text[StyleOf(kind).Prefix.Length..].TrimStart();
    }

    /// <summary>Adds the prefix of <paramref name="kind"/> to a typed name unless it states a kind itself; General adds nothing.</summary>
    internal static string WithPrefix(string name, ReaderTagKind kind)
    {
        string prefix = StyleOf(kind).Prefix;
        if (prefix.Length == 0 || string.IsNullOrWhiteSpace(name) || FromPrefix(name) != null) return name;
        return prefix + name.Trim();
    }

    /// <summary>Chips: artists first, then the rest in their given order (a stable sort).</summary>
    internal static IReadOnlyList<T> ArtistsFirst<T>(IEnumerable<T> items, Func<T, ReaderTagKind?> kindOf)
    {
        T[] all = items.ToArray();
        return all.Where(item => kindOf(item) == ReaderTagKind.Artist).Concat(all.Where(item => kindOf(item) != ReaderTagKind.Artist)).ToArray();
    }
}

/// <summary>One quick suggestion of the reader tag bar: a name, and the own tag behind it when there is one.</summary>
internal sealed record ReaderTagQuickSuggestion(PrivateTagName Name, TagId? Id, int Uses, bool FromSlash);

/// <summary>
/// The combined quick suggestions of the reader tag bar: the /slash/ tags of title and first post, then the profile's most used own tags that
/// the open thread does not have yet, at most <c>limit</c> of the latter (the setting <c>ReaderTagQuickSuggestionLimit</c>). Pure, no I/O.
/// </summary>
internal static class ReaderTagQuickSuggestions
{
    internal const int DefaultLimit = 8, MinimumLimit = 0, MaximumLimit = 24;

    internal static int Clamp(int limit) => Math.Clamp(limit, MinimumLimit, MaximumLimit);

    internal static IReadOnlyList<ReaderTagQuickSuggestion> Combine(IEnumerable<PrivateTagName> slash, PrivateTagStoreSnapshot? snapshot,
        IReadOnlySet<TagId> assigned, int limit)
    {
        List<ReaderTagQuickSuggestion> result = new();
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (PrivateTagName name in slash)
            if (keys.Add(name.Key)) result.Add(new ReaderTagQuickSuggestion(name, null, 0, FromSlash: true));
        limit = Clamp(limit);
        if (snapshot == null || limit == 0) return result;
        IReadOnlyDictionary<TagId, int> uses = TagSuggestionIndex.UsesOf(snapshot);
        int taken = 0;
        foreach (TagSuggestion item in TagSuggestionIndex.For(snapshot).MostUsed(assigned, snapshot.Tags.Count))
        {
            if (taken >= limit) break;
            if (item.Id is not { } id || uses.GetValueOrDefault(id) <= 0 || !keys.Add(item.Name.Key)) continue;
            result.Add(new ReaderTagQuickSuggestion(item.Name, id, item.Uses, FromSlash: false));
            taken++;
        }
        return result;
    }
}

/// <summary>The inline undo of a removed tag: one entry, bound to the thread it was removed from; a thread change or a new removal replaces it.</summary>
internal sealed class ReaderTagUndoState
{
    internal ResourceId? Thread { get; private set; }
    internal string? Name { get; private set; }
    internal TagId? Tag { get; private set; }
    internal bool IsActive => Thread != null && Tag != null && Name != null;

    internal void Set(ResourceId thread, TagId tag, string name) { Thread = thread; Tag = tag; Name = name; }
    internal void Clear() { Thread = null; Tag = null; Name = null; }

    /// <summary>Keeps the entry only while the bar still shows the thread it belongs to.</summary>
    internal void Follow(ResourceId? shown) { if (IsActive && shown != Thread) Clear(); }
}
