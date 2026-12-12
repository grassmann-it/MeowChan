using System.Linq;
using MeowChan.Tags;

namespace MeowChan.Desktop.Localization;

internal static class PrivateTagKindCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    [
        ("privateTagKind.artist", "Artist", "Urheber"),
        ("privateTagKind.character", "Character", "Figur"),
        ("privateTagKind.copyright", "Work / series", "Werk / Serie"),
        ("privateTagKind.general", "General", "Allgemein"),
        ("privateTagKind.meta", "Meta", "Meta"),
        ("privateTagKind.unassigned", "Unassigned", "Nicht zugeordnet"),
        ("privateTagKind.unknown", "Unknown tag kind", "Unbekannte Tag-Art"),
        ("budgets.privateTagCustomKinds", "Custom tag kind limit", "Grenze für eigene Tag-Arten"),
        ("budgets.privateTagCustomKindsHint", "Maximum number of custom tag kinds in this profile. Lowering the limit keeps existing kinds. Default: {0}. Allowed: {1} to {2}.", "Höchstzahl eigener Tag-Arten in diesem Profil. Beim Senken bleiben vorhandene Arten erhalten. Standard: {0}. Erlaubt: {1} bis {2}.")
    ];

    /// <summary>Private-kind presentation for future pickers and lists. Use Label as the accessible name, not the icon.</summary>
    internal static (string Label, string Icon, string BrushKey) Present(PrivateTagKind id, PrivateTagStoreSnapshot snapshot) => id.Key switch
    {
        "artist" => (Texts.T("privateTagKind.artist"), "edit-2", "Workspace.TagCategory.Artist"),
        "character" => (Texts.T("privateTagKind.character"), "image", "Workspace.TagCategory.Character"),
        "copyright" => (Texts.T("privateTagKind.copyright"), "book-open", "Workspace.TagCategory.Copyright"),
        "general" => (Texts.T("privateTagKind.general"), "tag", "Workspace.TagCategory.General"),
        "meta" => (Texts.T("privateTagKind.meta"), "info", "Workspace.TagCategory.Meta"),
        "unassigned" => (Texts.T("privateTagKind.unassigned"), "minus", "Workspace.Muted"),
        _ => (snapshot.CustomKinds.FirstOrDefault(kind => kind.Id == id)?.Name.Display ?? Texts.T("privateTagKind.unknown"),
            "tag", "Workspace.TagCategory.General")
    };
}
