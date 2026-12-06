using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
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

    private readonly ComboBox _contentProfiles = new() { MinWidth = 100, MaxWidth = 180, IsVisible = false };
    private BooruNamedContentProfileDialog.Choice[] _contentProfileChoices = [];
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

    private void InitializeContentProfiles()
    {
        AutomationProperties.SetAutomationId(_contentProfiles, "BooruContentProfileQuickSelect");
        // Keep long profile names inside the bounded header width with an ellipsis instead of running under the dropdown chevron.
        _contentProfiles.SelectionBoxItemTemplate = new FuncDataTemplate<object>((value, _) => new TextBlock
        {
            Text = value?.ToString(),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        _contentProfiles.SelectionChanged += (_, _) => TrySwitchContentProfile();
        _contentProfiles.DropDownClosed += (_, _) => Dispatcher.Post(TrySwitchContentProfile);
    }

    private void TrySwitchContentProfile()
    {
        if (_applying || _switchingContentProfile || _closed || ShortcutServiceCapturing()
            || _contentProfiles.IsDropDownOpen
            || _contentProfiles.SelectedItem is not BooruNamedContentProfileDialog.Choice choice
            || _model.Services.Content?.Snapshot is not { State: BooruContentProfileState.Ready } snapshot
            || snapshot.ActiveProfileId == choice.Id || SwitchContentProfile is not { } switchProfile
            || !CommandRouter.IsRoutingContextActive(_contentProfiles, _contentProfiles))
            return;
        bool hadFocus = _contentProfiles.IsKeyboardFocusWithin;
        OpenActions.Start(async () =>
        {
            _switchingContentProfile = true;
            _contentProfiles.IsEnabled = false;
            try { await switchProfile(choice.Id, snapshot.Revision); }
            finally
            {
                _switchingContentProfile = false;
                if (!_closed)
                {
                    Render(force: false);
                    if (hadFocus && _contentProfiles.IsEffectivelyVisible && _contentProfiles.IsEffectivelyEnabled
                        && TopLevel.GetTopLevel(_contentProfiles)?.FocusManager?.GetFocusedElement() is null)
                        _contentProfiles.Focus();
                }
            }
        }, "booru.content.profiles.switch");
    }

    private void RenderContentProfiles()
    {
        BooruContentProfileSnapshot? snapshot = _model.Services.Content?.Snapshot;
        bool available = snapshot is { State: BooruContentProfileState.Ready, Profiles.Count: > 1 };
        _contentProfiles.IsVisible = available;
        if (!available || snapshot is null) return;
        string title = Texts.T("booru.content.profiles.title");
        AutomationProperties.SetName(_contentProfiles, title);
        ToolTip.SetTip(_contentProfiles, title);
        _contentProfiles.IsEnabled = !_switchingContentProfile && SwitchContentProfile is not null;
        var choices = snapshot.Profiles.Select(profile => new BooruNamedContentProfileDialog.Choice(
            profile.Id, BooruNamedContentProfileDialog.DisplayName(profile))).ToArray();
        if (!_contentProfileChoices.SequenceEqual(choices))
        {
            _contentProfileChoices = choices;
            _contentProfiles.ItemsSource = choices;
        }
        if (!_contentProfiles.IsDropDownOpen)
            _contentProfiles.SelectedItem = _contentProfileChoices.FirstOrDefault(choice => choice.Id == snapshot.ActiveProfileId);
    }
}
