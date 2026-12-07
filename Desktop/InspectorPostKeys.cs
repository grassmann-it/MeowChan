using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>
/// MR-04: the keys of the mini-reader and the help texts that name them. A text carries its keys as placeholders ({0} Space, {1} Enter,
/// {2} Escape, {3} Left, {4} Right), so macOS shows its glyphs (␣ ⎋ ↩ ← →) and Windows/Linux the localized key names.
/// </summary>
internal static class InspectorPostKeys
{
    /// <summary>Space, Enter, Escape, Left and Right as the platform spells them: the {0}…{4} of the help texts.</summary>
    internal static string[] Keys(ShortcutPlatform? platform = null)
    {
        ShortcutPlatform target = platform ?? EffectiveShortcutBindings.CurrentPlatform;
        return [Key("Space", target), Key("Enter", target), Key("Escape", target), Key("Left", target), Key("Right", target)];
    }

    private static string Key(string key, ShortcutPlatform platform) => new ShortcutGesture(key, []).Display(platform);

    /// <summary>The help text of a reply's row: what Space does on it, how it folds, what Enter does.</summary>
    internal static string RowHelp(bool open, int images, ShortcutPlatform? platform = null) =>
        Texts.T(!open ? "detail.expandRecentPost"
            : images == 0 ? "detail.collapseRecentTextPost"
            : images == 1 ? "detail.collapseRecentPost"
            : "detail.collapseRecentManyImages", Keys(platform));

    internal static string SplitRowHelp(int images)
    {
        string[] keys = Keys();
        string reader = $"{Texts.T("detail.openRecentPost")} ({keys[1]})";
        if (images == 0) return reader;
        string media = images > 1 ? $"{keys[0]}, {keys[3]}, {keys[4]}" : keys[0];
        return $"{Texts.T("detail.mediaPane")} ({media}) · {reader}";
    }

    internal static string OpeningRowHelp(int images)
    {
        string reader = $"{Texts.T("detail.openRecentPost")} ({Keys()[1]})";
        return images == 0 ? reader : $"{ImageHelp(images)} · {reader}";
    }

    /// <summary>The help text of an image of an opened reply.</summary>
    internal static string ImageHelp(int images, ShortcutPlatform? platform = null) =>
        Texts.T(images > 1 ? "detail.postImageSwitch" : "detail.postImageOpen", Keys(platform));
}
