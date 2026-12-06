using System;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal enum BooruTagBlacklistOutcome
{
    Cancelled,
    Added,
    AlreadyBlacklisted,
    Changed,
    Failed
}

internal sealed partial class BooruWorkbenchView
{
    internal const string MenuTagBlacklist = "booru.menu.tag-blacklist";

    private bool _switchingContentProfile;

    internal Func<Guid, long, Task>? SwitchContentProfile { get; set; }
    internal Func<string, Task<BooruTagBlacklistOutcome>>? AddTagToBlacklist { get; set; }

    private bool CanAddTagToBlacklist(string tag) =>
        !_closed && AddTagToBlacklist is not null
            && _model.Services.Content?.Snapshot is { State: BooruContentProfileState.Ready }
            && BooruContentBlacklist.IsStandaloneTag(tag);

    private async Task AddTagToBlacklistFromMenuAsync(string tag, object? tab)
    {
        if (AddTagToBlacklist is not { } add || !TryBeginLinkAction(out long revision))
            return;
        BooruTagBlacklistOutcome outcome = await add(tag);
        if (_closed || !ReferenceEquals(tab, _tabs.SelectedItem))
            return;
        (string Key, string Argument, bool Problem)? note = outcome switch
        {
            BooruTagBlacklistOutcome.Added => ("booru.content.blacklistTag.added", tag, false),
            BooruTagBlacklistOutcome.AlreadyBlacklisted => ("booru.content.blacklistTag.already", tag, false),
            BooruTagBlacklistOutcome.Changed => ("booru.content.blacklistTag.changed", string.Empty, true),
            BooruTagBlacklistOutcome.Failed => ("booru.content.saveError", string.Empty, true),
            _ => null
        };
        if (note is not null)
            SetLinkNote(note, revision);
    }

    private BooruContentProfileSnapshot? SwitchableProfiles =>
        SwitchContentProfile is not null && _model.Services.Content?.Snapshot is
            { State: BooruContentProfileState.Ready, Profiles.Count: > 1 } snapshot ? snapshot : null;

    private void AddContentProfilesToMenu(ContextMenuBuilder menu, Func<bool> current)
    {
        if (SwitchableProfiles is not { } snapshot) return;
        ContextMenuBuilder choices = new();
        string title = Texts.T("booru.content.profiles.title");
        foreach (var profile in snapshot.Profiles)
        {
            string label = BooruNamedContentProfileDialog.DisplayName(profile);
            bool active = profile.Id == snapshot.ActiveProfileId;
            if (active) title += " · " + label;
            choices.Radio("BooruContentProfiles", "BooruContentProfile:" + profile.Id, label, active,
                () => SwitchProfileFromMenu(profile.Id, snapshot, current), available: !_switchingContentProfile);
        }
        menu.Section().Submenu("BooruContentProfileQuickSelect", title, choices.ToModel());
    }

    private void SwitchProfileFromMenu(Guid id, BooruContentProfileSnapshot snapshot, Func<bool> current)
    {
        if (_switchingContentProfile || !current() || ShortcutServiceCapturing()
            || SwitchableProfiles is not { } live || live.Revision != snapshot.Revision
            || live.ActiveProfileId == id || SwitchContentProfile is not { } switchProfile)
            return;

        OpenActions.Start(async () =>
        {
            _switchingContentProfile = true;
            DismissActionMenus();
            try { await switchProfile(id, snapshot.Revision); }
            finally
            {
                _switchingContentProfile = false;
                if (!_closed) Render(force: false);
            }
        }, "booru.content.profiles.switch");
    }
}
