namespace MeowChan.Desktop.Localization;

/// <summary>Texts for batch tag deletion in the tag manager dialog. Registered in BuiltInCatalog.</summary>
internal static class TagManagerBatchCatalog
{
    internal static readonly (string Key, string English, string German)[] Entries =
    {
        ("tags.manage.deleteMany", "Delete {0} tags…", "{0} Tags löschen…"),
        ("tags.manage.confirmMany", "Delete {0} selected tags? They will be removed from threads ({1}) and media ({2}). This cannot be undone.", "{0} ausgewählte Tags löschen? Sie werden von Threads ({1}) und Medien ({2}) entfernt. Das lässt sich nicht rückgängig machen."),
        ("tags.manage.confirmAliasesMany", "This also deletes the aliases of these tags.", "Die Aliasnamen dieser Tags werden ebenfalls gelöscht."),
        ("tags.manage.confirmDeleteMany", "Delete {0} tags", "{0} Tags löschen"),
        ("tags.manage.keepMany", "Keep tags", "Tags behalten"),
        ("tags.manage.deletedMany", "{0} tags deleted.", "{0} Tags gelöscht."),
    };
}
