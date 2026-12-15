using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using MeowChan.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    internal static readonly string MenuTagRemove = "booru.menu.tag-remove";
    internal static readonly string MenuTagOpenWiki = "booru.menu.tag-open-wiki";
    internal const string MenuTagNewTab = "booru.menu.tag-new-tab";
    internal const string MenuTagFollow = "booru.menu.tag-follow";
    internal const string MenuTagPin = "booru.menu.tag-pin";
    private readonly List<ContextMenuHost> _resultTagMenus = new();
    private readonly List<(Button Button, ChipOutline Outline, BooruTag Tag, string Category)> _resultTagChips = new();
    private (string Source, string Instance, BooruInputMode Mode, string Input)? _shownTagDraft;

    internal ContextMenuBuilder? ComposeTagMenu(string tag, BooruResultTarget? target = null, Action? afterDraftEdit = null,
        bool clickRemoves = false)
    {
        ResultLinkScope? scope = CaptureResultLink(target);
        object? tab = _tabs.SelectedItem;
        bool Available() => !_closed && IsSearchItem(tab) && ReferenceEquals(tab, _tabs.SelectedItem)
            && (scope is not { } bound || IsCurrentResultLink(bound));
        if (!Available()) return null;

        ContextMenuBuilder menu = new ContextMenuBuilder().Named(tag)
            .Item(MenuTagAdd, Texts.T("booru.ui.tags.menuAdd"), () => Edit(BooruTagDraftAction.Include), availableWhen: Available, icon: "plus",
                gestureText: afterDraftEdit is null || clickRemoves ? null : Texts.T("booru.panel.tagAddGesture"))
            .Item(MenuTagExclude, Texts.T("booru.ui.tags.menuExclude"), () => Edit(BooruTagDraftAction.Exclude), availableWhen: Available, icon: "minus",
                gestureText: afterDraftEdit is null ? null : Texts.T("booru.panel.tagExcludeGesture"))
            .Item(MenuTagNewTab, Texts.T("booru.tabs.searchNew"), () =>
            {
                if (Available()) SearchTagInNewTab(tag, scope);
            }, availableWhen: Available, icon: "search",
                gestureText: PlatformKeyNames.Primary() + "+" + Texts.T("booru.panel.tagAddGesture"));
        if (target is not null && _model.Search.SupportsWatchers(_model.Search.View) && !_model.Search.WatchersWithheld(_model.Search.View))
        {
            bool CanFollow() => Available() && _model.CanFollowTag(tag, target);
            menu.Item(MenuTagFollow, Texts.T("booru.ui.tags.follow"), () =>
            {
                if (CanFollow()) OpenActions.Start(() => _model.FollowTagAsync(tag, target), MenuTagFollow);
            }, availableWhen: CanFollow, icon: "eye",
                tooltip: Texts.T("booru.ui.watchers.intro", _model.Search.View.ProviderName));
        }
        BooruSearchView view = _model.Search.View;
        BooruSearchMemoryScope memoryScope = new(target?.Post.SourceId ?? view.ProviderId, target?.Post.Identity.InstanceId ?? view.InstanceId);
        if (CanPinSearchMemoryTag(tag, memoryScope))
        {
            bool CanPin() => Available() && CanPinSearchMemoryTag(tag, memoryScope);
            menu.Item(MenuTagPin, Texts.T("booru.searchMemory.pin"), () =>
            {
                if (CanPin()) OpenActions.Start(() => PinTagFromMenuAsync(tag, memoryScope, scope), MenuTagPin);
            }, availableWhen: CanPin, icon: "tag");
        }
        if ((target?.Post.SourceId ?? _model.Search.View.ProviderId) == DanbooruPostReference.ProviderId && !string.IsNullOrWhiteSpace(tag))
        {
            string url = $"https://{DanbooruPostReference.MetadataHost}/wiki_pages?title={Uri.EscapeDataString(tag)}";
            menu.Item(MenuTagOpenWiki, Texts.T("booru.ui.tags.openWiki"), () =>
            {
                if (Available()) OpenActions.Start(() => OpenLinkAsync(url, target, "booru.ui.tags.openWikiFailed"), MenuTagOpenWiki);
            }, availableWhen: Available, icon: "external-link", tooltip: Texts.T("booru.ui.tags.openWikiTip", url));
        }
        menu
            .Item(MenuTagRemove, Texts.T("action.remove"), () => Edit(BooruTagDraftAction.Remove), availableWhen: Available, icon: "x",
                gestureText: clickRemoves ? Texts.T("booru.panel.tagAddGesture") : null)
            .Section()
            .Command("tags.copy-name", () =>
            {
                if (Available()) OpenActions.Start(() => CopyTagNameAsync(tag, scope), "booru.tags.copy");
            }, availableWhen: Available);
        if (CanAddTagToBlacklist(tag))
        {
            bool CanBlacklist() => Available() && CanAddTagToBlacklist(tag);
            menu.Section().Item(MenuTagBlacklist, Texts.T("booru.content.blacklistTag.menu"), () =>
            {
                if (CanBlacklist()) OpenActions.Start(() => AddTagToBlacklistFromMenuAsync(tag, tab), MenuTagBlacklist);
            }, availableWhen: CanBlacklist, icon: "eye-off");
        }
        return menu;

        void Edit(BooruTagDraftAction action)
        {
            if (!Available()) return;
            EditTagDraft(tag, action, scope);
            afterDraftEdit?.Invoke();
        }
    }

    private void SearchTagInNewTab(string tag, ResultLinkScope? scope)
    {
        if (!CanOpenNewSearchTab || (scope is { } bound && !IsCurrentResultLink(bound))) return;
        BooruSearchView view = _model.Search.View;
        if (!BooruSourceTagSearch.Plan([tag], view.ProviderId, _model.Search.ProfileFor(view)).IsValid)
        {
            if (TryBeginLinkAction(out long revision)) SetLinkNote(("booru.ui.tags.unusable", tag, true), revision, scope);
            return;
        }
        if (TryShowQueryInNewTab(tag, isSafebooru: SearchTabs.ActiveIsSafebooru))
            OpenActions.Start(() => SubmitSearchAsync(), AlternateSubmitCommand);
    }

    private async Task CopyTagNameAsync(string tag, ResultLinkScope? scope)
    {
        if (!TryBeginLinkAction(out long revision)) return;
        if (await MenuClipboard.CopyAsync(this, tag, _ => SetLinkNote(("booru.ui.link.copyFailed", string.Empty, true), revision, scope)))
            SetLinkNote(("booru.ui.tags.copied", tag, false), revision, scope);
    }

    private void RenderTagDraft(BooruSearchView view)
    {
        if (_shownTagDraft == (view.ProviderId, view.InstanceId, view.Mode, view.Input)) return;
        _shownTagDraft = (view.ProviderId, view.InstanceId, view.Mode, view.Input);
        var query = view.Mode == BooruInputMode.Tags ? BooruInput.ReadTagDraft(view.Input, out _, view.ProviderId, _model.Search.ProfileFor(view)) : null;
        foreach (var (button, outline, tag, category) in _resultTagChips)
        {
            BooruTagDraftState state = BooruTagDraft.State(query, tag.Name);
            outline.Classes.Set(WorkspaceChips.Selected, state == BooruTagDraftState.Included);
            outline.Classes.Set(WorkspaceChips.Exclude, state is BooruTagDraftState.Excluded or BooruTagDraftState.Both);

            string tagAndCategory = Texts.T("media.breakdown.summary", category, tag.Name);
            string included = Texts.T("booru.ui.tags.alreadyInSearch", tagAndCategory);
            string excluded = Texts.T("media.filter.combo.excluded", tagAndCategory);
            string name = state switch
            {
                BooruTagDraftState.Included => included,
                BooruTagDraftState.Excluded => excluded,
                BooruTagDraftState.Both => included + " " + excluded,
                _ => Texts.T("booru.ui.tags.addFor", tag.Name, category)
            };
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);
        }
    }

    /// <summary>Edits the live search draft locally. The result binding is checked before the field can change.</summary>
    internal void AddTagToSearch(string tag, bool exclude = false) =>
        EditTagDraft(tag, exclude ? BooruTagDraftAction.Exclude : BooruTagDraftAction.Include);

    private void EditTagDraft(string tag, BooruTagDraftAction action, ResultLinkScope? scope = null)
    {
        if (_closed || (scope is { } bound && !IsCurrentResultLink(bound))) return;
        BooruSearchView view = _model.Search.View;
        var profile = _model.Search.ProfileFor(view);
        BooruTagDraftEdit edit = BooruTagDraft.Edit(view.Mode, view.Input, tag, action, view.ProviderId, profile);
        if (edit.Replacement is { } query)
        {
            _model.Search.SetMode(BooruInputMode.Tags);
            _input.Text = query;
            _model.Search.SetInput(query);
        }

        string term = action == BooruTagDraftAction.Exclude ? "-" + tag : tag;
        (string Key, string Argument, bool Problem)? note = edit switch
        {
            { Issue: BooruInputIssue.TooManyTags } => ("booru.ui.tags.searchFull",
                BooruSourceTagSearch.MaximumTagsFor(view.ProviderId, profile).ToString(Texts.Culture), true),
            { Issue: not BooruInputIssue.None } => (BooruText.Prefix + "issue." + edit.Issue, string.Empty, true),
            { UnusableTag: true } => ("booru.ui.tags.unusable", tag, true),
            _ when action == BooruTagDraftAction.Remove => null,
            { Replacement: null } => ("booru.ui.tags.alreadyInSearch", term, false),
            _ => ("booru.ui.tags.addedToSearch", term, false)
        };
        if (TryBeginLinkAction(out long revision)) SetLinkNote(note, revision, scope);
    }

    private void DisposeResultTagMenus()
    {
        foreach (ContextMenuHost menu in _resultTagMenus) menu.Dispose();
        _resultTagMenus.Clear();
        _resultTagChips.Clear();
        _shownTagDraft = null;
    }

    private sealed class DraftTagButton : Button
    {
        private KeyModifiers? _pointerClickModifiers;

        protected override Type StyleKeyOverride => typeof(Button);
        internal bool ExcludeOnClick => (_pointerClickModifiers.GetValueOrDefault() & (KeyModifiers.Alt | KeyModifiers.Shift)) != 0;

        internal bool NewTabOnClick { get; private set; }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!MiddleClickTracker.IsPress(e, this))
            {
                base.OnPointerPressed(e);
                return;
            }
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            bool middle = MiddleClickTracker.IsRelease(e);
            if (middle)
            {
                if (!ReferenceEquals(e.Pointer.Captured, this)) return;
                e.Handled = true;
                e.Pointer.Capture(null);
                if (!new Rect(Bounds.Size).Contains(e.GetPosition(this))) return;
            }
            _pointerClickModifiers = e.KeyModifiers;
            NewTabOnClick = middle || e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            try
            {
                if (middle) OnClick();
                else base.OnPointerReleased(e);
            }
            finally
            {
                NewTabOnClick = false;
                _pointerClickModifiers = null;
            }
        }
    }
}
