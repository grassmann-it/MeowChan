using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop;

/// <summary>
/// The video speed keys (video.speed-down / -up / -reset, read from the bindings) on the surfaces that embed a player but are not the gallery, the reader or the Media
/// page: the Tagging page, the Downloads and dialog media stages and the Booru views. They take a key only for a player that is running, and never in a text field
/// (the binding match's own guard).
/// </summary>
internal static class StageVideoKeys
{
    /// <summary>The speed step the key means (-1 slower, +1 faster, 0 normal speed); null when it is no speed key or an owner's command has it.</summary>
    internal static int? SpeedStep(KeyEventArgs e, Func<Func<string, bool>, bool>? ownerClaims = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Handled || ShortcutService.IsCapturing) return null;
        bool Matches(string id) => CommandBindings.Matches(e, id);
        if (ownerClaims?.Invoke(Matches) == true) return null;
        if (Matches("video.speed-down")) return -1;
        if (Matches("video.speed-up")) return 1;
        return Matches("video.speed-reset") ? 0 : null;
    }

    /// <summary>Whether the event source is the player's speed button (it has its own right-click menu of 0.25× to 4×, which a surrounding menu host must leave alone).</summary>
    internal static bool IsSpeedControl(object? source) =>
        source is Visual visual && visual.GetSelfAndVisualAncestors().OfType<Button>().Any(button => button.Name == "GalleryVideoSpeed");

    /// <summary>Steps the speed of the slot's running player; true when the key was taken.</summary>
    internal static bool TryRoute(KeyEventArgs e, ReaderInlineVideoSlot? slot, Func<Func<string, bool>, bool>? ownerClaims = null)
    {
        if (slot is not { IsOffered: true, Player: { } player } || SpeedStep(e, ownerClaims) is not int step) return false;
        e.Handled = true;
        player.StepRate(step);
        return true;
    }
}
