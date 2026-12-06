using Avalonia.Input;

namespace MeowChan.Desktop;

internal static class MediaTrashKeys
{
    internal static bool Matches(KeyEventArgs e, bool macOS) =>
        e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None
        || macOS && e.Key == Key.Back && e.KeyModifiers == KeyModifiers.Meta;
}
