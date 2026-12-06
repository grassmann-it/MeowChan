using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>
/// Shared menu identity, target naming and eligibility rules for the Q3 deletion mark
/// ("Mark for deletion" / "Remove deletion mark") in the Gallery and Media library.
/// Only provably stable saved originals (<see cref="MediaRejectStore.KeyOf"/>) are offered.
/// </summary>
internal readonly record struct MediaRejectMenuChoice(bool Offer, bool Available, bool Marked,
    string Label, string TargetName, string HelpText, string? Reason);

internal static class MediaRejectMenu
{
    internal const string ActionId = "gallery.delete-mark.toggle";
    internal const string Icon = "x-circle";
    internal const string UnavailableErrorKey = "gallery.deleteMark.error.unavailable";

    internal static string TargetName(GalleryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return FirstNonBlank(MediaFileActions.FileName(entry.Asset.OriginalFileName, entry.Asset.Path),
            entry.Asset.MediaIdentifier, entry.Asset.AssetId);
    }

    internal static string TargetName(MediaLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return FirstNonBlank(MediaFileActions.FileName(entry.Name), entry.MediaId, entry.AssetId);
    }

    internal static MediaRejectMenuChoice Evaluate(GalleryEntry entry, bool? marked, bool wired)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!wired || MediaRejectStore.KeyOf(entry) == null)
            return default;
        return EvaluateKnownIdentity(TargetName(entry), marked, several: false);
    }

    internal static MediaRejectMenuChoice Evaluate(MediaLibraryEntry entry, bool? marked, bool several, bool wired)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!wired || MediaRejectStore.KeyOf(entry) == null)
            return default;
        return EvaluateKnownIdentity(TargetName(entry), marked, several);
    }

    internal static MenuItem? BuildMenuItem(MediaMenuSession session, MediaRejectMenuChoice choice, Func<Task> action,
        Func<bool> available, Func<Func<Task>, Task> run)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(available);
        ArgumentNullException.ThrowIfNull(run);
        if (!choice.Offer) return null;
        MenuItem item = MediaMenuBuilder.ContextItem(session, ActionId, choice.Label, action,
            () => choice.Available && available(), run, choice.Reason, Icon);
        if (item.IsEnabled && !string.IsNullOrWhiteSpace(choice.HelpText))
        {
            ToolTip.SetTip(item, choice.HelpText);
            AutomationProperties.SetHelpText(item, choice.HelpText);
        }
        return item;
    }

    private static MediaRejectMenuChoice EvaluateKnownIdentity(string targetName, bool? marked, bool several)
    {
        if (several)
        {
            string label = Texts.T(marked == true ? "gallery.deleteMark.action.unmark" : "gallery.deleteMark.action.mark");
            return new(Offer: true, Available: false, Marked: marked == true, Label: label,
                TargetName: targetName, HelpText: MediaMenuReasons.SeveralSelected, Reason: MediaMenuReasons.SeveralSelected);
        }
        if (marked == null)
        {
            string label = Texts.T("gallery.deleteMark.action.mark");
            string reason = Texts.T(UnavailableErrorKey);
            return new(Offer: true, Available: false, Marked: false, Label: label,
                TargetName: targetName, HelpText: reason, Reason: reason);
        }
        bool isMarked = marked.Value;
        string actionLabel = Texts.T(isMarked ? "gallery.deleteMark.action.unmark" : "gallery.deleteMark.action.mark");
        string help = string.IsNullOrWhiteSpace(targetName)
            ? actionLabel
            : Texts.T(isMarked ? "gallery.deleteMark.action.unmarkTarget" : "gallery.deleteMark.action.markTarget", targetName);
        return new(Offer: true, Available: true, Marked: isMarked, Label: actionLabel,
            TargetName: targetName, HelpText: help, Reason: null);
    }

    private static string FirstNonBlank(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        return string.Empty;
    }
}

internal sealed partial class GalleryViewer
{
    /// <summary>Reads whether <paramref name="entry"/> is marked for deletion; null when unavailable, unreadable or outside the boundary.</summary>
    internal Func<GalleryEntry, bool?>? ReadMediaRejected { get; set; }

    /// <summary>Requests marking or unmarking the exact single entry for deletion. Never auto-advances the viewer.</summary>
    internal event Action<GalleryEntry, bool>? MediaRejectSetRequested;

    /// <summary>Raised when the host notifies this viewer that persisted deletion-mark state changed or loaded.</summary>
    internal event Action? MediaRejectStateChanged;

    internal void NotifyMediaRejectStateChanged()
    {
        if (_terminalRetirement) return;
        if (MediaMenu?.IsOpen == true) InvalidateMediaMenu();
        _filmstrip?.RefreshRejects();
        MediaRejectStateChanged?.Invoke();
    }

    private void AddMediaRejectMenuItem(List<Control> context, MediaMenuSession session, GalleryEntry entry, Func<Func<Task>, Task> run)
    {
        bool wired = !_terminalRetirement && ReadMediaRejected != null && MediaRejectSetRequested != null
            && AllowsMedia?.Invoke(entry) != false;
        bool? marked = wired ? ReadMediaRejected!(entry) : null;
        MediaRejectMenuChoice choice = MediaRejectMenu.Evaluate(entry, marked, wired);
        if (MediaRejectMenu.BuildMenuItem(session, choice,
                Sync(() => MediaRejectSetRequested?.Invoke(entry, !choice.Marked)),
                () => !_terminalRetirement && MediaRejectSetRequested != null && AllowsMedia?.Invoke(entry) != false, run) is { } item)
            context.Add(item);
    }
}
