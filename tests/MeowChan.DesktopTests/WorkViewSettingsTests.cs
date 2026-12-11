using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

/// <summary>
/// WV8: the settings page under the work views. The rows of the policy, the groups of the markup and the pure decisions
/// (flat or collapsed, when a change opens a group, the counter header) on windowless controls. The page itself is
/// covered by the smoke cells of work-views-settings.
/// </summary>
// One collection: both register controls in the static work-view registry, which reads them from whichever thread asks.
[Collection("Work views")]
public sealed class WorkViewSettingsTests
{
    private static string RepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Wv = "using:MeowChan.Desktop.WorkViews";

    private static XDocument Markup() => XDocument.Load(Path.Combine(RepositoryRoot(), "Desktop/Views/Settings/SettingsEditor.axaml"));

    private static string? NameOf(XElement element) => (string?)element.Attribute(X + "Name");

    private static string? IdOf(XElement element) => (string?)element.Attribute(Wv + "WorkViewElement.Id");

    private static bool IsGroup(XElement element) =>
        element.Name.LocalName == "Expander" && IdOf(element)?.StartsWith(WorkViewPolicy.SettingsGroupPrefix, StringComparison.Ordinal) == true;

    private static XElement Named(XDocument markup, string name) => Assert.Single(markup.Descendants(), element => NameOf(element) == name);

    private static string[] GroupRows() => WorkViewPolicy.Entries
        .Where(entry => entry.Page == WorkViewPage.Settings && entry.Id.StartsWith(WorkViewPolicy.SettingsGroupPrefix, StringComparison.Ordinal))
        .Select(entry => entry.Id).ToArray();

    // The shortcut table is built in code (a custom control); its group id is the only one not in the markup.
    private static readonly string[] GroupsBuiltInCode = ["settings.group.shortcuts"];

    [Fact]
    public void GroupsAreCollapsedInBarebonesAndDirectInAdvancedAndFourStayDirectInSimple()
    {
        // Plan §1.13: Simple keeps animations/density, check interval/parallel safety, reading and media and behaviour direct.
        string[] directInSimple = ["settings.group.interface-more", "settings.group.downloads-more", "settings.group.reading-media", "settings.group.behavior"];
        Assert.NotEmpty(GroupRows());
        foreach (string id in GroupRows())
        {
            WorkViewEntry row = WorkViewPolicy.Get(id);
            Assert.Equal(WorkViewKind.Section, row.Kind);
            Assert.Equal(Presence.Collapsed, row.Barebones);
            Assert.Equal(directInSimple.Contains(id) ? Presence.Direct : Presence.Collapsed, row.Simple);
            Assert.Equal(Presence.Direct, row.Advanced);
            Assert.False(row.Safety);
        }
    }

    [Fact]
    public void EveryGroupRowHasAnExpanderAndEveryGroupExpanderHasARow()
    {
        string[] inMarkup = Markup().Descendants().Where(IsGroup).Select(IdOf).OfType<string>().ToArray();
        Assert.Equal(inMarkup.Length, inMarkup.Distinct().Count());
        Assert.Equal(GroupRows().Order(StringComparer.Ordinal), inMarkup.Concat(GroupsBuiltInCode).Order(StringComparer.Ordinal));
        string editor = File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop/Commands/ShortcutEditor.cs"));
        foreach (string id in GroupsBuiltInCode) Assert.Contains("WorkViewElement.SetId(_more, \"" + id + "\")", editor);
    }

    // Every setting is either in a group or on this list of core fields. A new setting lands in a group unless someone
    // consciously adds it here, so the reduced views cannot silently grow back.
    private static readonly string[] CoreInputs =
    [
        "WorkspaceModeInput", "LanguageInput", "ThemeInput", "UseSystemAccentInput", "UseSystemFontInput",
        "WindowMaterialInput", "WindowMaterialTitleBarInput", "WindowMaterialNavigationInput", "WindowMaterialDocksInput",
        "WindowMaterialSettingsAndAboutInput", "WindowMaterialGrainInput", "WindowMaterialPauseDuringActivityInput",
        "MascotModeInput", "MascotLicenseInput", "WindowBorderColorInput",
        "DownloadPathInput", "BandwidthInput", "ParallelDownloadsInput", "ReserveInput",
        "AutomaticUpdatesInput", "PrereleaseUpdatesInput", "UpdateIntervalInput", "UpdateRetryInput",
        "InformationNotificationsInput", "WarningNotificationsInput", "ErrorNotificationsInput",
        "ToastPositionInput", "DownloadToastLevelInput", "LibraryToastLevelInput", "SourceToastLevelInput",
        "ApplicationToastLevelInput", "ToastVisibleCountInput", "ToastMinimumWidthInput", "ToastMaximumWidthInput",
        "WorkViewSwitchNoticeSecondsInput",
        // F1: "Show Booru actions" sits with the footer setting in the main interface section (it replaces the footer's "Show Booru" box).
        "ShowBooruActionsInput",
    ];

    [Fact]
    public void EverySettingIsCoreOrInAGroupAndCoreFieldsAreNeverInOne() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using SettingsEditor editor = new();
        Control[] inputs = editor.GetLogicalDescendants().OfType<Control>()
            .Where(control => control is CheckBox or ToggleSwitch or ComboBox or TextBox or NumericUpDown)
            .Where(control => control.Name?.EndsWith("Input", StringComparison.Ordinal) == true).ToArray();
        Assert.True(inputs.Length > 60);
        foreach (Control input in inputs)
        {
            bool grouped = input.GetLogicalAncestors().OfType<Expander>().Any(expander =>
                WorkViewElement.GetId(expander)?.StartsWith(WorkViewPolicy.SettingsGroupPrefix, StringComparison.Ordinal) == true);
            bool core = CoreInputs.Contains(input.Name);
            Assert.True(grouped != core, input.Name + (core ? " is a core field but sits in a group." : " is neither core nor in a group."));
        }
        foreach (string name in CoreInputs) Assert.Single(inputs, input => input.Name == name);
    });

    [Theory]
    [InlineData("settings.group.interface-more", "SettingsInterfaceMoreGroup", new[] { "AnimationsInput", "CompactDensityInput" })]
    [InlineData("settings.group.downloads-more", "SettingsDownloadsMoreGroup", new[] { "RecheckTimerInput", "ParallelDownloadsSafetyInput", "ParallelDownloadsPerSourceInput", "CheckInactiveMediaOnlyOnChangeInput", "CompletedMediaVerificationHoursInput", "CompletedMediaVerificationsPerMinuteInput" })]
    [InlineData("settings.group.reading-media", "SettingsReadingMediaGroup", new[] { "ReadingFontSizeInput", "GalleryPlaybackModeInput", "VideoVolumeInput", "ShowShortcutHelpInput" })]
    [InlineData("settings.group.behavior", "SettingsBehaviorGroup", new[] { "MonitorClipboardUrlsInput", "CloseToTrayInput", "StatsSampleIntervalMsInput", "StatsMaxSourcesInput" })]
    [InlineData("settings.group.limits", "SettingsLimitsGroup", new[] { "BooruCatalogMiBInput", "ClipboardTextLimitKiBInput", "ProductionWorkersInput", "ImportCatalogLimitMiBInput" })]
    public void GroupsHoldTheSettingsThePlanAssignsToThem(string groupId, string groupName, string[] members)
    {
        XDocument markup = Markup();
        XElement group = Named(markup, groupName);
        Assert.Equal(groupId, IdOf(group));
        foreach (string member in members)
            Assert.Contains(Named(markup, member).Ancestors(), ancestor => ReferenceEquals(ancestor, group));
    }

    // R5: the disk reserve, Save/Discard and the error banner are on the surface in every view and in no group.
    [Fact]
    public void SafetyAndStateStayOutsideEveryGroup()
    {
        XDocument markup = Markup();
        foreach (string id in new[] { "settings.safety.reserve", "settings.footer.actions", "settings.error.banner" })
        {
            WorkViewEntry row = WorkViewPolicy.Get(id);
            Assert.True(row.Safety);
            Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Required, row.For(view)));
            XElement element = Assert.Single(markup.Descendants(), candidate => IdOf(candidate) == id);
            Assert.DoesNotContain(element.AncestorsAndSelf(), IsGroup);
        }
        Assert.All(WorkViewSetting.All, view => Assert.Equal(Presence.Required, WorkViewPolicy.Get("settings.search").For(view)));
        // The disk reserve row is the one of the ReserveInput.
        XElement reserve = Named(markup, "ReserveInput");
        Assert.Contains(reserve.Ancestors(), ancestor => IdOf(ancestor) == "settings.safety.reserve");
        // Error lines of grouped fields live inside their group; the group opens when one shows (see the editor's sweep).
        Assert.NotEmpty(markup.Descendants().Where(element => NameOf(element)?.EndsWith("InputError", StringComparison.Ordinal) == true
            && element.Ancestors().Any(IsGroup)));
    }

    [Fact]
    public void GroupsAreFlatOnlyWhereTheViewShowsThemDirectly()
    {
        foreach (string id in GroupRows())
        {
            Assert.False(SettingsGroupRules.IsFlat(id, WorkView.Barebones));
            Assert.Equal(WorkViewPolicy.Get(id).Simple == Presence.Direct, SettingsGroupRules.IsFlat(id, WorkView.Simple));
            Assert.True(SettingsGroupRules.IsFlat(id, WorkView.Advanced));
        }
    }

    [Fact]
    public void ChangedValuesAndErrorsOpenGroupsOnlyWhenTheyAreNew()
    {
        Assert.False(SettingsGroupRules.IsNonDefault(0, false));
        Assert.True(SettingsGroupRules.IsNonDefault(1, false));
        Assert.True(SettingsGroupRules.IsNonDefault(0, true));
        // The first change, a further change and a first error open; the same state again leaves a closed group closed.
        Assert.True(SettingsGroupRules.ShouldOpen(0, 1, false, false));
        Assert.True(SettingsGroupRules.ShouldOpen(1, 2, false, false));
        Assert.True(SettingsGroupRules.ShouldOpen(0, 0, false, true));
        Assert.False(SettingsGroupRules.ShouldOpen(1, 1, false, false));
        Assert.False(SettingsGroupRules.ShouldOpen(1, 1, true, true));
        // A change that is taken back never opens anything.
        Assert.False(SettingsGroupRules.ShouldOpen(2, 1, false, false));
    }

    [Fact]
    public void ConfirmedFooterDisplaysDoNotCountAsDraftEdits() => BooruComponentDispatcher.Run(() =>
    {
        TokenApplication.Bind();
        Config config = new() { WorkspaceMode = WorkView.Barebones.ToSetting(), ShowTitleBarNetwork = false, ShowTitleBarDisk = false };
        SettingsEditor editor = new(config);
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.False(InterfaceGroup().Expanded);
            Assert.False(editor.HasUnsavedChanges);

            config.ShowTitleBarNetwork = config.ShowTitleBarDisk = true;
            config.ShowTitleBarStatus = false;
            editor.RefreshConfirmedFooterDisplays();
            Dispatcher.UIThread.RunJobs();

            Assert.True(editor.ShowTitleBarNetwork);
            Assert.True(editor.ShowTitleBarDisk);
            Assert.False(editor.ShowTitleBarStatus);
            Assert.Equal(0, InterfaceGroup().Changed);
            Assert.False(InterfaceGroup().Expanded);
            Assert.False(editor.HasUnsavedChanges);

            editor.ShowTitleBarNetwork = false;
            editor.ShowTitleBarProblems = false;
            editor.CompactDensity = !config.CompactDensity;
            Dispatcher.UIThread.RunJobs();
            Assert.True(InterfaceGroup().Expanded);
            Assert.Equal(3, InterfaceGroup().Changed);

            config.ShowTitleBarNetwork = config.ShowTitleBarDisk = false;
            editor.RefreshConfirmedFooterDisplays();
            Dispatcher.UIThread.RunJobs();

            Assert.False(editor.ShowTitleBarNetwork);
            Assert.False(editor.ShowTitleBarDisk);
            Assert.False(editor.ShowTitleBarProblems);
            Assert.NotEqual(config.CompactDensity, editor.CompactDensity);
            Assert.Equal(2, InterfaceGroup().Changed);
            Assert.True(editor.HasUnsavedChanges);
        }
        finally { editor.EndLifetime(); }

        SettingsEditor.GroupState InterfaceGroup() => Assert.Single(editor.GroupStates(), group => group.Id == "settings.group.interface-more");
    });

    [Fact]
    public void InterfaceResetKeepsItsFooterDraftAndCountsChangesAgainstTheConfirmedDisplays() => BooruComponentDispatcher.Run(() =>
    {
        TokenApplication.Bind();
        Config config = new();
        SettingsEditor editor = new(config);
        try
        {
            Assert.True(editor.ShowTitleBarNetwork);
            editor.ResetDraft(SettingsEditor.SettingsResetScope.Interface);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, InterfaceGroup().Changed);

            // FIX-112-CI round 2 review: a confirmed footer menu choice changes the reference while a reset holds the draft.
            config.ShowTitleBarNetwork = false;
            editor.RefreshConfirmedFooterDisplays();
            Dispatcher.UIThread.RunJobs();

            Assert.True(editor.ShowTitleBarNetwork && editor.ShowTitleBarDisk && editor.ShowTitleBarStatus);
            Assert.Equal(1, InterfaceGroup().Changed);
            Assert.True(editor.HasUnsavedChanges);

            config.ShowTitleBarNetwork = true;
            editor.RefreshConfirmedFooterDisplays();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, InterfaceGroup().Changed);
        }
        finally { editor.EndLifetime(); }

        SettingsEditor.GroupState InterfaceGroup() => Assert.Single(editor.GroupStates(), group => group.Id == "settings.group.interface-more");
    });

    [Fact]
    public void HeaderCarriesTheCounterAndTheChangedCountOnlyWhenThereIsOne()
    {
        Func<int, string> changed = count => count + " changed";
        Assert.Equal("More settings (29)", SettingsGroupRules.Header("More settings", 29, 0, changed));
        Assert.Equal("More settings (29) · 3 changed", SettingsGroupRules.Header("More settings", 29, 3, changed));
    }

    // R13/R6 on real expanders: a view change collapses or opens, a non-default state opens, a session choice survives without a view change.
    [Fact]
    public void ExpandersFollowTheViewAndOpenOnStateInEveryView()
    {
        foreach (string id in GroupRows())
        {
            Expander group = new();
            WorkViewElement.SetId(group, id);
            foreach (WorkView view in new[] { WorkView.Barebones, WorkView.Simple })
            {
                // A group the view shows directly opens on entering it; only a collapsed one closes.
                bool collapsed = WorkViewPolicy.Resolve(id, view) == Presence.Collapsed;
                group.IsExpanded = true;
                WorkViewPresenter.ApplyExpander(group, view, viewChanged: true);
                Assert.Equal(!collapsed, group.IsExpanded);
                group.IsExpanded = false;
                WorkViewPresenter.ApplyExpander(group, view, viewChanged: true);
                Assert.Equal(!collapsed, group.IsExpanded);
                WorkViewPresenter.ApplyExpander(group, view, viewChanged: true, nonDefaultState: true);
                Assert.True(group.IsExpanded, id + " with a change or an error in " + view);
                group.IsExpanded = false;
                WorkViewPresenter.ApplyExpander(group, view, viewChanged: false);
                Assert.False(group.IsExpanded); // the user's choice stays until the view changes
            }
            group.IsExpanded = false;
            WorkViewPresenter.ApplyExpander(group, WorkView.Advanced, viewChanged: true);
            Assert.True(group.IsExpanded);
        }
    }

    // The editor finds groups by prefix: a group of a later package slots in with a row and an expander, without a list here.
    [Fact]
    public void GroupIdsFollowTheGenericShapeSoLaterGroupsSlotIn()
    {
        Assert.All(GroupRows(), id => Assert.Matches(@"^settings\.group\.[a-z]+(-[a-z]+)*$", id));
        string editor = File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop/Views/Settings/SettingsEditor.WorkViews.cs"));
        Assert.Contains("WorkViewPolicy.SettingsGroupPrefix", editor);
        Assert.DoesNotContain("\"settings.group.", editor);
    }
}
