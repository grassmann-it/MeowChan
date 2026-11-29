namespace MeowChan.Desktop;

internal static class HelpGuide
{
    internal static string Address => "https://github.com/grassmann-it/MeowChan/blob/v1.2.0/docs/Help.md"
        + (Localization.Texts.Language == "de" ? "#erste-schritte-mit-120" : "");
}
