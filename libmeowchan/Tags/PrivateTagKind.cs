using System;
using System.Collections.Generic;

namespace MeowChan.Tags;

/// <summary>Language-neutral identity: a built-in key or a profile-local GUID, never a display name.</summary>
internal readonly record struct PrivateTagKind
{
    private readonly string? _key;
    private PrivateTagKind(string key) => _key = key;

    internal static PrivateTagKind Unassigned => default;
    internal static PrivateTagKind Artist { get; } = new("artist");
    internal static PrivateTagKind Character { get; } = new("character");
    internal static PrivateTagKind Copyright { get; } = new("copyright");
    internal static PrivateTagKind General { get; } = new("general");
    internal static PrivateTagKind Meta { get; } = new("meta");
    internal static IReadOnlyList<PrivateTagKind> BuiltInKinds { get; } =
        Array.AsReadOnly<PrivateTagKind>([Unassigned, Artist, Character, Copyright, General, Meta]);

    internal string Key => _key ?? "unassigned";
    internal bool IsCustom => _key?.Length == 36;

    internal static PrivateTagKind Custom(Guid id) => id != Guid.Empty
        ? new(id.ToString("D")) : throw new ArgumentException("A kind ID is required.", nameof(id));

    internal static bool TryParse(string? key, out PrivateTagKind kind)
    {
        kind = key switch
        {
            "artist" => Artist,
            "character" => Character,
            "copyright" => Copyright,
            "general" => General,
            "meta" => Meta,
            _ => Unassigned
        };
        if (kind != Unassigned || key == "unassigned") return true;
        if (key?.Length != 36 || !Guid.TryParseExact(key, "D", out Guid id) || id == Guid.Empty) return false;
        PrivateTagKind custom = Custom(id);
        if (custom.Key != key) return false;
        kind = custom;
        return true;
    }
}

internal sealed record PrivateTagKindDefinition(PrivateTagKind Id, PrivateTagName Name);
