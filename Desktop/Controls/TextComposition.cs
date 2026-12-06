using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>Text composition owns its keys before dialogs, filters or fullscreen routing see them.</summary>
internal static class TextComposition
{
    internal static bool IsComposing(object? source) => source is Visual visual
        && visual.GetSelfAndVisualAncestors().OfType<TextBox>().FirstOrDefault() is { } editor
        && editor.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));
}
