using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// The reader toolbar groups Read, the settings gear, Full screen and the sidebar switches. The page needs an Avalonia
/// application, so the contract is checked on the catalog, the XAML, the policy, the popover's
/// layout and the pure rules; the look and the behaviour (separators, the dot, the popover rows) are the reader-toolbar smokes.
/// </summary>
[Collection("Localization")]
public sealed class ReaderToolbarRl1Tests : IDisposable
{
    public ReaderToolbarRl1Tests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string Root(string path, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", path));

    private static XElement[] ToolbarItems() => XDocument.Load(Root("Desktop/Views/Archive/ArchivePage.axaml")).Descendants()
        .Single(element => element.Name.LocalName == "ActionToolBar" && (string?)element.Attribute(X + "Name") == "ReaderToolbar").Elements().Where(element => !element.Name.LocalName.Contains('.')).ToArray();

    private static string Name(XElement item) => (string)item.Attribute(X + "Name")!;
    private static int Group(XElement item) => int.Parse((string?)item.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == "ActionToolBar.Group")?.Value ?? "0");

    // ---- the bar --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheBarStandsInItsGroupsInTheOrderOfTheSpec()
    {
        XElement[] items = ToolbarItems();
        string[] all = items.Select(Name).ToArray();
        Assert.Equal(["ArchiveCurrentThreadFavorite", "ReaderSkipUnavailableGroupMember", "ArchiveReadPosts", "ArchiveOpenGallery", "ReaderFindOpen",
            "ReaderThreadDayOpen", "ReaderTagsOpen", "ExportArchiveButton", "ReaderThreadInfoOpen", "ReaderThreadOpen", "ReaderPostFiltersOpen",
            "ArchivePostLinkOpen", "ArchiveTransferPreview", "ArchiveTransferExport", "ArchiveCleanupOpen", "RefreshArchiveButton", "ReaderCopyPostLink", "ArchiveReaderPageMenu",
            "ReaderUnreadReturn", "ArchiveHistoryBack", "ArchiveHistoryForward", "ArchiveReaderFullscreen", "ReaderSettingsOpen", "ReaderSidebarToggles"], all);
        Dictionary<string, int> groups = items.ToDictionary(Name, Group);
        Assert.All(items.Take(2), item => Assert.Equal(0, Group(item)));
        Assert.All(items.Skip(2).Take(4), item => Assert.Equal(1, Group(item)));
        Assert.Equal(2, groups["ReaderTagsOpen"]); Assert.Equal(2, groups["ExportArchiveButton"]);
        // R15: the thread overview stands with the Thread menu and the gear (the thread group), no longer beside Find.
        Assert.Equal(3, groups["ReaderPostFiltersOpen"]); Assert.Equal(3, groups["ReaderThreadOpen"]); Assert.Equal(3, groups["ReaderThreadInfoOpen"]);
        Assert.All(items.Skip(11), item => Assert.Equal(4, Group(item)));
        Assert.Equal(4, GroupsOf(all, groups).Zip(GroupsOf(all, groups).Skip(1)).Count(pair => pair.First != pair.Second));
        XElement[] slots = items.Where(item => item.Attributes().Any(att => att.Name.LocalName == "ActionToolBar.PanelSlot")).ToArray();
        Assert.Equal(["ArchiveReaderFullscreen", "ReaderSettingsOpen", "ReaderSidebarToggles"], slots.Select(Name));
        Assert.All(slots, slot =>
        {
            Assert.Equal("Right", slot.Attributes().Single(att => att.Name.LocalName == "ActionToolBar.PanelSlot").Value);
            Assert.Equal("Never", slot.Attributes().Single(att => att.Name.LocalName == "ToolBar.OverflowMode").Value);
        });
        Assert.Equal("SidebarToggleGroup", slots[2].Name.LocalName);
        Assert.Equal(["ArchiveThreadListToggle", "ReaderMediaSidebarToggle"], slots[2].Elements().Select(Name));
    }

    private static int[] GroupsOf(string[] names, Dictionary<string, int> groups) => names.Select(name => groups[name]).ToArray();

    [Fact]
    public void TheReaderLabelPlanNamesUniquePolicyActionsInItsToolbar()
    {
        ToolbarLabelPlan plan = WorkViewPolicy.ReaderToolbarLabels;
        Assert.Equal("ReaderToolbar", plan.Key);
        string[] ids = plan.Always!.Concat(plan.Core).Concat(plan.Secondary).Concat(plan.Never).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        var toolbarIds = ToolbarItems().SelectMany(item => item.DescendantsAndSelf())
            .SelectMany(item => item.Attributes()).Where(attribute => attribute.Name.LocalName == "WorkViewElement.Id")
            .Select(attribute => attribute.Value).ToHashSet();
        Assert.All(ids, id =>
        {
            Assert.NotNull(WorkViewPolicy.Find(id));
            // Gallery and media returns are hosted in the adjacent header when present.
            if (id is "reader.toolbar.gallery-return" or "reader.toolbar.media-return")
                Assert.Contains(id, File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.axaml")));
            else
                Assert.Contains(id, toolbarIds);
        });
    }

    [Fact]
    public void TheReaderFitsPreferredLabelsBeforeOptionalIcons()
    {
        ToolbarLabelPlan labels = WorkViewPolicy.ReaderToolbarLabels;
        var (labelClass, rank) = labels.RankOf("reader.toolbar.thread");
        ToolbarSpaceItem[] items =
        [
            new(32, 90, 1, false, ToolbarSpaceMode.Optional, 1, labelClass, rank),
            new(32, 130, 2, false, ToolbarSpaceMode.Optional, 2)
        ];
        ToolbarSpacePlan plan = ToolbarSpacePlan.Build(items, moreWidth: 40, itemGap: 4, groupGap: 12);
        bool[] shown = new bool[items.Length], labelled = new bool[items.Length];
        const double available = 130; // Thread with its label and More, or both icons.
        plan.Project(plan.Resolve(available, plan.Steps.Count), available, shown, labelled);

        Assert.Equal([true, false], shown);
        Assert.Equal([true, false], labelled);
    }

    [Fact]
    public void TheSeparatorRuleDrawsALineOnlyBetweenShownItemsOfDifferentGroups()
    {
        int[] groups = [0, 0, 1, 1, 1, 2, 2, 3, 4];
        Assert.Equal([2, 5, 7, 8], ActionToolBarPanel.GroupStarts(groups, groups.Select(_ => true).ToArray()));
        // A group that moved under More leaves no line behind: without Find and the tags the lines stand between the groups still shown.
        bool[] shown = [true, true, true, true, false, false, false, true, false];
        Assert.Equal([2, 7], ActionToolBarPanel.GroupStarts(groups, shown));
        // Nothing hidden before the first shown item gives a line in front of it; one group alone has none.
        Assert.Empty(ActionToolBarPanel.GroupStarts([0, 0, 0], [true, true, true]));
        Assert.Equal([2], ActionToolBarPanel.GroupStarts([0, 0, 1], [false, true, true]));
        // A toolbar that never sets a group (every other bar) has none.
        Assert.Equal(0, ActionToolBar.GetGroup(new Avalonia.Controls.Button()));
    }

    [Fact]
    public void LargeReaderCarriesTheOpenElsewhereIconAndTheListsReadKeepsTheEye()
    {
        // Tom 15.11. (supersedes RL1 "Read as the eye"): the button that opens the large reader says so and shows that it opens the thread
        // elsewhere. The icon catalog has no expand arrow ("maximize" is full screen's frame on the same bar), so it is external-link.
        Assert.Equal("external-link", CommandCatalog.Get("reader.expand").Icon);
        Assert.NotEqual(CommandCatalog.Get("window.fullscreen").Icon, CommandCatalog.Get("reader.expand").Icon);
        Assert.Equal("eye", CommandCatalog.Get("thread.read").Icon);
        Assert.Equal("external-link", CommandCatalog.Get("location.open-source").Icon);
        Assert.Equal("tag", CommandCatalog.Get("thread.tags").Icon);
        Assert.Equal("sliders", CommandCatalog.Get("reader.quick-settings").Icon);
        string source = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.axaml.cs"));
        Assert.Contains("CommandBindings.ShowIconBeforeText(ReaderThreadOpen, \"file-text\", opensMenu: true);", source);
        string actions = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.EmptyState.cs"));
        Assert.Contains("CommandBindings.ApplyLabeled(ArchiveReadPosts, \"reader.expand\", Texts.T(\"command.reader.expand.compact\")", actions);
        Assert.Contains("CommandBindings.Tooltip(\"reader.expand\", NoThreadSelectedReason(), Texts.T(\"archive.reader.continue\"), \"reader\")", actions);
        Assert.Contains("ViewFlyout.SetTrigger(ReaderSettingsOpen, _readerViewLabel);", File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.QuickSettings.cs")));
        // "file-text" means Thread everywhere; the eye stays the list's "Read posts".
        string[] eye = CommandCatalog.All.Where(entry => entry.Icon == "eye").Select(entry => entry.Id).ToArray();
        Assert.DoesNotContain("reader.expand", eye);
        Assert.Contains("thread.read", eye);
    }

    [Fact]
    public void ReadAndTheListsPostsReadAreOneThingInTheLabelsOfBothLanguages()
    {
        Assert.Equal("Reader", CommandCatalog.Label("reader.expand"));
        Assert.Equal("Reader", Texts.T("command.reader.expand.compact"));
        Assert.Equal("Thread tags…", CommandCatalog.Label("thread.tags"));
        Assert.Equal("Find", Texts.T("readerFind.open"));
        Assert.Equal("Reader settings", Texts.T("reader.settings.button")); // A2: not confused with the Settings page
        Assert.Equal("A view filter is on", Texts.T("reader.settings.active"));
        Texts.SetLanguage("de");
        Assert.Equal("Leseansicht", CommandCatalog.Label("reader.expand"));
        Assert.Equal("Leseansicht", Texts.T("command.reader.expand.compact"));
        Assert.Equal("Thread-Tags…", CommandCatalog.Label("thread.tags"));
        Assert.Equal("Suchen", Texts.T("readerFind.open"));
        Assert.Equal("Reader-Einstellungen", Texts.T("reader.settings.button"));
        Assert.Equal("Ein Ansichtsfilter ist aktiv", Texts.T("reader.settings.active"));
        Assert.Equal("Ansicht (nur diese Sitzung)", Texts.T("quicksettings.reader.section.view"));
        Assert.Equal("Medien", Texts.T("quicksettings.reader.section.media"));
        Assert.Equal("Text und Layout", Texts.T("quicksettings.reader.section.text"));
        Assert.Equal("Thread", Texts.T("quicksettings.reader.section.thread"));
        Assert.Equal("In der Threadliste: Enter", CommandCatalog.ScopeHint("reader.expand"));
        Assert.Equal("reader.view.menu", Texts.T("reader.view.menu")); // the key is gone: the lookup answers with the key itself
    }

    [Fact]
    public void TheNewAndChangedTextsAreRealTranslationsInAllTwelveLanguagesAndTheViewMenuKeyIsGone()
    {
        string[] keys = ["command.reader.expand", "command.thread.tags", "readerFind.open", "reader.settings.button", "reader.settings.active",
            "quicksettings.reader.section.view", "quicksettings.reader.section.media", "quicksettings.reader.section.text", "quicksettings.reader.section.thread",
            "command.scope.reader.expand", "reader.thread.bookmarksUnavailable"];
        Assert.False(BuiltInCatalog.English.ContainsKey("reader.view.menu"));
        foreach (string code in new[] { "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" })
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement strings = document.RootElement.GetProperty("strings");
            Assert.False(strings.TryGetProperty("reader.view.menu", out _), code);
            foreach (string key in keys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), code + " lacks " + key);
                string text = value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(text), code + " " + key);
                // Loan words that are the same in English (Italian "Thread", "Media"; Polish "Media") are the packs' own terms elsewhere too.
                bool loanWord = key is "quicksettings.reader.section.media" && code is "it" or "pl" || key is "quicksettings.reader.section.thread" && code == "it";
                if (!loanWord) Assert.NotEqual(BuiltInCatalog.English[key], text);
            }
        }
        // The glossary (F6): the thread's tags are "Thread tags" in every language, not the bare word that also names a media's tags.
        Assert.All(new[] { "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" }, code =>
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument document = JsonDocument.Parse(stream);
            Assert.NotEqual(document.RootElement.GetProperty("strings").GetProperty("tags.open").GetString(),
                document.RootElement.GetProperty("strings").GetProperty("command.thread.tags").GetString());
        });
    }

    // ---- work views ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheGearIsTheViewsOldRowAndFullScreenStaysOnTheToolbar()
    {
        Assert.Throws<KeyNotFoundException>(() => WorkViewPolicy.Get("reader.toolbar.view"));
        WorkViewEntry gear = WorkViewPolicy.Get("reader.toolbar.settings");
        Assert.Equal((Presence.Direct, Presence.Direct, Presence.Direct), (gear.Barebones, gear.Simple, gear.Advanced));
        Assert.Equal("reader.quick-settings", gear.CommandId);
        WorkViewEntry full = WorkViewPolicy.Get("reader.toolbar.fullscreen");
        Assert.Equal((Presence.Required, Presence.Required, Presence.Required), (full.Barebones, full.Simple, full.Advanced));
        Assert.Equal("window.fullscreen", full.CommandId);
        foreach (WorkView view in WorkViewSetting.All)
            Assert.Equal(OverflowMode.Never,
                WorkViewPresenter.ToolBarMode(WorkViewPolicy.Resolve("reader.toolbar.fullscreen", view)));
        // R38 (7d41f7c67): Copy post link is Direct at wide widths and keeps the last keep-visible rank so it yields first.
        Assert.Equal(["reader.toolbar.gallery", "reader.toolbar.read", "reader.toolbar.find", "reader.toolbar.thread",
                "reader.toolbar.settings", "reader.toolbar.post-filters", "reader.toolbar.history-back", "reader.toolbar.history-forward",
                "reader.toolbar.copy-post-link"],
            WorkViewPolicy.ReaderToolbarKeepVisibleOrder.Where(id => WorkViewPolicy.Get(id).Advanced == Presence.Direct));
        // Every bar item of the XAML has its row (the id registry is checked against the page by the work-view tests).
        XElement[] items = ToolbarItems();
        string[] ids = items.Where(item => item.Name.LocalName != "SidebarToggleGroup").Select(item => item.Attributes().Single(attribute => attribute.Name.LocalName == "WorkViewElement.Id").Value).ToArray();
        Assert.Contains("reader.toolbar.settings", ids);
        Assert.DoesNotContain("reader.toolbar.view", ids);
        XElement fullscreen = items.Single(item => Name(item) == "ArchiveReaderFullscreen");
        Assert.Contains("icon-square", ((string)fullscreen.Attribute("Classes")!).Split(' '));
        Assert.Contains("CommandBindings.Apply(ArchiveReaderFullscreen, \"window.fullscreen\", iconOnly: true);",
            File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.axaml.cs")));
    }

    // ---- the popover ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePopoverHasTheSixSectionsInTheirOrderAndNothingOfTheOldViewMenuIsLost()
    {
        IReadOnlyList<QuickSettingsEntry> layout = ReaderQuickSettings.Layout;
        string[] sections = layout.OfType<QuickSettingsSection>().Select(section => section.TitleKey).ToArray();
        Assert.Equal(["quicksettings.reader.section.view", "quicksettings.reader.section.media", "quicksettings.reader.section.postVideo",
            "quicksettings.reader.section.sidebarVideo", "quicksettings.reader.section.text", "quicksettings.reader.section.thread"], sections);
        Assert.Equal(SettingsFieldId.ReaderColorScheme, Assert.IsType<QuickSettingsFieldEntry>(layout[0]).Field.Id);
        Assert.IsType<QuickSettingsSection>(layout[1]);
        // Section "view (this session only)": the three switches and the post filters action.
        Assert.Equal(["reader.view.media-only", "reader.view.hide-media", "reader.view.conversation", "reader.post-filters"],
            layout.Skip(2).TakeWhile(entry => entry is QuickSettingsSessionEntry).Cast<QuickSettingsSessionEntry>().Select(entry => entry.CommandId));
        Assert.True(layout.OfType<QuickSettingsSessionEntry>().Single(entry => entry.CommandId == "reader.post-filters").IsAction);
        // Section "thread" holds "Show new posts automatically".
        Assert.Equal("watch.follow-live", ((QuickSettingsSessionEntry)layout[^1]).CommandId);

        // Every option the View menu had is reachable here: as a session row, or as the setting (with its command's key) that the option toggles.
        string[] viewOptions = ["reader.view.hide-media", "reader.view.media-only", "reader.view.conversation", "reader.view.textless-large",
            "reader.view.focused-enlarge", "reader.view.hover-enlarge", "reader.sidebar.toggle", "watch.follow-live", "reader.post-filters", "reader.quick-settings"];
        string[] sessionRows = layout.OfType<QuickSettingsSessionEntry>().Select(entry => entry.CommandId).ToArray();
        string[] shortcutRows = layout.OfType<QuickSettingsFieldEntry>().Select(entry => entry.ShortcutCommandId).OfType<string>().ToArray();
        foreach (string option in viewOptions.Where(option => option != "reader.quick-settings"))
            Assert.True(sessionRows.Contains(option) || shortcutRows.Contains(option), option);
        // The settings those three switches were are the ones of the media section; the sidebar row shows Ctrl+Shift+M.
        Assert.Equal("reader.sidebar.toggle", layout.OfType<QuickSettingsFieldEntry>().Single(entry => entry.Field.Id == SettingsFieldId.ReaderMediaSidebar).ShortcutCommandId);
        Assert.Equal("Primary+Shift+M", CommandCatalog.Get("reader.sidebar.toggle").Shortcut);
        Assert.Equal("Primary+Shift+L", CommandCatalog.Get("watch.follow-live").Shortcut);
    }

    [Fact]
    public void ConditionalRowsFollowTheOnOffSettingTheyDependOnAndTheClickOnAMediumComesFirstInTheMediaSection()
    {
        IReadOnlyList<QuickSettingsEntry> layout = ReaderQuickSettings.Layout;
        QuickSettingsFieldEntry[] conditional = layout.OfType<QuickSettingsFieldEntry>().Where(entry => entry.WhenFieldId != null).ToArray();
        Assert.Equal([(SettingsFieldId.ReaderMediaSidebarScope, SettingsFieldId.ReaderMediaSidebar),
            (SettingsFieldId.MediaSidebarInfo, SettingsFieldId.ReaderMediaSidebar),
            (SettingsFieldId.ReaderMediaSidebarSide, SettingsFieldId.ReaderMediaSidebar),
            (SettingsFieldId.ReaderTextlessMediaWidth, SettingsFieldId.ReaderTextlessLargeImages),
            (SettingsFieldId.ReaderFocusedMediaScalePercent, SettingsFieldId.ReaderFocusedMediaEnlarge),
            (SettingsFieldId.ReaderHoverEnlargeDelayMs, SettingsFieldId.ReaderHoverEnlarge)],
            conditional.Select(entry => (entry.Field.Id, entry.WhenFieldId!)));
        Assert.All(conditional, entry => Assert.Equal(QuickSettingKind.Toggle, ReaderQuickSettings.Fields.Single(field => field.Id == entry.WhenFieldId).Kind));
        // The first row of the media section is "Clicking a medium" (bound to the temporary field until the inline video package is merged).
        QuickSettingsEntry first = layout.SkipWhile(entry => entry is not QuickSettingsSection { TitleKey: "quicksettings.reader.section.media" }).Skip(1).First();
        Assert.Equal(ReaderQuickSettings.MediaClickFieldId, ((QuickSettingsFieldEntry)first).Field.Id);
        // A condition on a setting that comes later, or on one that is no switch, is refused when the layout is made.
        QuickSettingField toggle = ReaderQuickSettings.Fields.First(field => field.Kind == QuickSettingKind.Toggle);
        QuickSettingField number = ReaderQuickSettings.Fields.First(field => field.Kind == QuickSettingKind.Integer);
        Assert.Throws<ArgumentException>(() => QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsFieldEntry(number), new QuickSettingsFieldEntry(toggle, number.Id)]));
        Assert.Throws<ArgumentException>(() => QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsFieldEntry(toggle, toggle.Id)]));
        Assert.Throws<ArgumentException>(() => QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsFieldEntry(toggle), new QuickSettingsFieldEntry(toggle)]));
        QuickSettingsSpec spec = QuickSettingsSpec.WithLayout("x", "t", "a", [new QuickSettingsSection("s"), new QuickSettingsFieldEntry(toggle), new QuickSettingsFieldEntry(number, toggle.Id)]);
        Assert.Equal([toggle.Id, number.Id], spec.Fields.Select(field => field.Id));
    }

    [Fact]
    public void EveryRowKeyOfThePopoverExistsInBothLanguagesAndEveryCommandOfARowIsARealCommand()
    {
        foreach (QuickSettingsSection section in ReaderQuickSettings.Layout.OfType<QuickSettingsSection>())
            Assert.NotEqual(section.TitleKey, Texts.T(section.TitleKey));
        foreach (QuickSettingsSessionEntry entry in ReaderQuickSettings.Layout.OfType<QuickSettingsSessionEntry>())
        {
            Assert.Contains("reader-settings", CommandCatalog.Get(entry.CommandId).Contexts);
            Assert.False(string.IsNullOrWhiteSpace(CommandCatalog.Label(entry.CommandId)));
        }
        foreach (string id in ReaderQuickSettings.Layout.OfType<QuickSettingsFieldEntry>().Select(entry => entry.ShortcutCommandId).OfType<string>())
            Assert.Contains("reader-settings", CommandCatalog.Get(id).Contexts);
        Texts.SetLanguage("de");
        foreach (QuickSettingsSection section in ReaderQuickSettings.Layout.OfType<QuickSettingsSection>())
            Assert.NotEqual(section.TitleKey, Texts.T(section.TitleKey));
    }

    [Fact]
    public void TheViewShortcutsStillWorkWithoutAMenuBecauseTheKeyHandlerStaysOnThePane()
    {
        // Ctrl+Shift+M (sidebar) goes through the option's key handler on the reader pane; Ctrl+Shift+L is routed by the shell.
        string view = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.ReaderView.cs"));
        Assert.Contains("ArchiveReaderPane.AddHandler(KeyDownEvent, OnReaderViewKeyDown, RoutingStrategies.Tunnel);", view);
        Assert.Contains("CommandRouter.IsRoutingContextActive(context, e.Source)", view);
        Assert.Contains("CommandBindings.Matches(e, option.CommandId)", view);
        Assert.Contains("internal bool ToggleReaderViewOption(string commandId)", view);
        Assert.Contains("RegisterViewOption(\"reader.view.media-only\"", view);
        string shortcuts = File.ReadAllText(Root("Desktop/Shell/MainWindow.Shortcuts.cs"));
        Assert.Contains("if (_shortcutRouter == null || _archivePage is not { } archive || _archiveTagAndFilterCommandsRegistered) return;", shortcuts);
        Assert.Contains("_archiveTagAndFilterCommandsRegistered = true;", shortcuts);
        Assert.Contains("if (archive.FindControl<Control>(\"ArchiveReaderPane\") is { } readerPane)", shortcuts);
        Assert.Contains("new CommandRegistration(\"watch.follow-live\", readerPane, ReaderShown,", shortcuts);
        Assert.Contains("() => archive.CanToggleFollowLiveByShortcut, archive.ToggleFollowLiveByShortcut", shortcuts);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(shortcuts, @"new CommandRegistration\(""watch\.follow-live""").Count);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(shortcuts, @"\bToggleFollowLiveByShortcut\b").Count);
        string live = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.Live.cs"));
        Assert.Contains("RegisterViewOption(\"watch.follow-live\"", live);
        Assert.Contains("shortcutViaRouter: true", live);
        Assert.Contains("if (option.ShortcutViaRouter) continue;", view);
        Assert.True(view.IndexOf("if (option.ShortcutViaRouter) continue;", StringComparison.Ordinal)
            < view.IndexOf("CommandBindings.Matches(e, option.CommandId)", StringComparison.Ordinal));
        Assert.Equal("Primary+Shift+M", CommandCatalog.Get("reader.sidebar.toggle").Shortcut);
        // The popover is the gear's: it opens under it and falls back to More.
        string settings = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.QuickSettings.cs"));
        // TOGGLE-2: the reader and archive toolbars share the anchor rule (the opener while it is shown, else More).
        Assert.Contains("ToolbarPopupAnchor(ReaderSettingsOpen, ReaderToolbar, ReaderToolbar)", settings);
        string toolbar = File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.ActionToolBar.cs"));
        Assert.Contains("if (opener.IsEffectivelyVisible && toolbar.IsVisualAncestorOf(opener)) return opener;", toolbar);
        Assert.Contains("toolbar.More is { IsEffectivelyVisible: true } more", toolbar);
        Assert.Contains("Click=\"OnReaderSettingsClick\"", File.ReadAllText(Root("Desktop/Views/Archive/ArchivePage.axaml")));
    }

    [Fact]
    public void AViewFilterOfTheSessionChangesThePostFilterActiveState()
    {
        ReaderViewState state = new();
        Assert.True(state.IsDefault);
        state.MediaOnly = true;
        Assert.False(state.IsDefault);
        state.MediaOnly = false;
        state.HideMedia = true;
        Assert.False(state.IsDefault);
        state.HideMedia = false;
        state.Conversation = true;
        Assert.False(state.IsDefault);
        state.Conversation = false;
        Assert.True(state.IsDefault);
    }
}
