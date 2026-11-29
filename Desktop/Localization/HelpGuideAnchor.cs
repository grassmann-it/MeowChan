namespace MeowChan.Desktop.Localization;

/// <summary>Language-specific jump target inside docs/Help.md (the guide keeps one English and one German section).</summary>
internal static class HelpGuideAnchor
{
    internal static string Current => Texts.Language == "de" ? "#erste-schritte-mit-120" : "";
}
