using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

// R15 (Tom 06.12.): customizable toolbars. The value (ToolbarLayout / ToolbarLayoutSet), its saved text, the placement, priority and order rules are pure;
// the profile settings keep the text and carry it through the settings export; the texts exist in every language. The dialog and the bars are driven in
// the desktop smoke; here the source contracts of the wiring are pinned.
[Collection("Localization")]
public sealed class ToolbarLayoutTests : IDisposable
{
    public ToolbarLayoutTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string Read(string relative, [CallerFilePath] string caller = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(caller)!, "../..", relative))).ReplaceLineEndings("\n");

    private static ToolbarLayout Layout(ToolbarLabels labels = ToolbarLabels.Text, string[]? order = null, params ToolbarItemChoice[] items) =>
        new(labels, order ?? [], items);

    // ---- The saved text ----

    [Fact]
    public void AnEmptySetHasNoTextAndNoBar()
    {
        Assert.Equal(string.Empty, ToolbarLayoutSet.Empty.Format());
        Assert.True(ToolbarLayoutSet.Parse(null).IsEmpty);
        Assert.True(ToolbarLayoutSet.Parse("").IsEmpty);
        Assert.True(ToolbarLayoutSet.Parse("   ").IsEmpty);
        Assert.Equal(ToolbarLayout.Default, ToolbarLayoutSet.Empty.For("ReaderToolbar"));
    }

    [Fact]
    public void ALayoutSurvivesTheSavedText()
    {
        ToolbarLayout layout = Layout(ToolbarLabels.Icons, ["reader.toolbar.find", "reader.toolbar.gallery"],
            new ToolbarItemChoice("reader.toolbar.tags", ToolbarPlacement.Bar, true),
            new ToolbarItemChoice("reader.toolbar.export", ToolbarPlacement.Menu, false),
            new ToolbarItemChoice("reader.toolbar.find", ToolbarPlacement.Default, true));
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty.With("ReaderToolbar", layout).With("MediaToolbar", Layout(items: new ToolbarItemChoice("media.toolbar.refresh", ToolbarPlacement.Menu, false)));
        ToolbarLayoutSet read = ToolbarLayoutSet.Parse(set.Format());
        Assert.True(layout.SameAs(read.For("ReaderToolbar")));
        Assert.Equal(set.Format(), read.Format());
        Assert.Equal(ToolbarPlacement.Menu, read.ChoiceOf("reader.toolbar.export")!.Placement);
        Assert.True(read.ChoiceOf("reader.toolbar.tags")!.Pinned);
        Assert.Equal(1, read.OrderIndexOf("reader.toolbar.gallery"));
        Assert.Equal(-1, read.OrderIndexOf("reader.toolbar.tags"));
        Assert.Equal(ToolbarLabels.Icons, read.For("ReaderToolbar").Labels);
        Assert.Equal(ToolbarLabels.Text, read.For("MediaToolbar").Labels);
    }

    [Fact]
    public void ADefaultLayoutRemovesTheBarAndAMenuEntryIsNeverPinned()
    {
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty.With("ReaderToolbar", Layout(items: new ToolbarItemChoice("reader.toolbar.find", ToolbarPlacement.Bar, false)));
        Assert.False(set.IsEmpty);
        Assert.True(set.With("ReaderToolbar", ToolbarLayout.Default).IsEmpty);
        // A choice that says "as the view, not pinned" is nothing; a pin on a menu entry is dropped.
        Assert.True(Layout(items: new ToolbarItemChoice("a.b", ToolbarPlacement.Default, false)).Normalize().IsDefault);
        ToolbarItemChoice menu = Assert.Single(Layout(items: new ToolbarItemChoice("a.b", ToolbarPlacement.Menu, true)).Normalize().Items);
        Assert.False(menu.Pinned);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"ReaderToolbar\": 5}")]
    [InlineData("{\"bad key!\": {\"menu\": [\"a.b\"]}}")]
    [InlineData("{\"ReaderToolbar\": {\"menu\": 7, \"order\": [1, null, {}]}}")]
    [InlineData("{\"ReaderToolbar\": {\"labels\": \"sparkles\"}}")]
    public void DamagedTextReadsAsNothingNeverAsAnException(string text)
    {
        ToolbarLayoutSet set = ToolbarLayoutSet.Parse(text);
        Assert.True(set.IsEmpty);
        Assert.Equal(string.Empty, ToolbarLayoutSet.Canonical(text));
    }

    [Fact]
    public void DamageInOnePartKeepsTheRest()
    {
        ToolbarLayoutSet set = ToolbarLayoutSet.Parse("{\"ReaderToolbar\":{\"menu\":[\"reader.toolbar.find\",\"no good\",5],\"labels\":\"icons\"},\"Other\":false}");
        Assert.Equal(ToolbarPlacement.Menu, set.ChoiceOf("reader.toolbar.find")!.Placement);
        Assert.Null(set.ChoiceOf("no good"));
        Assert.Equal(ToolbarLabels.Icons, set.For("ReaderToolbar").Labels);
        Assert.Equal(["ReaderToolbar"], set.BarKeys);
    }

    [Fact]
    public void TheTextIsBounded()
    {
        string many = "{\"ReaderToolbar\":{\"order\":[" + string.Join(",", Enumerable.Range(0, 500).Select(i => "\"id" + i + "\"")) + "]}}";
        Assert.Equal(ToolbarLayoutSet.MaxItemsPerBar, ToolbarLayoutSet.Parse(many).For("ReaderToolbar").Order.Count);
        Assert.True(ToolbarLayoutSet.Parse(new string(' ', ToolbarLayoutSet.MaxTextLength + 1) + "{}").IsEmpty);
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty;
        for (int i = 0; i < ToolbarLayoutSet.MaxBars + 8; i++)
            set = set.With("Bar" + i, Layout(ToolbarLabels.Icons));
        Assert.Equal(ToolbarLayoutSet.MaxBars, set.BarKeys.Count());
    }

    // ---- Placement: the work view stays the default and the safety net ----

    [Fact]
    public void ABarChoicePutsAnActionOnTheBarAndAMenuChoiceUnderMore()
    {
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty.With("ReaderToolbar", Layout(items:
        [new ToolbarItemChoice("x.on", ToolbarPlacement.Bar, false), new ToolbarItemChoice("x.off", ToolbarPlacement.Menu, false)]));
        Assert.Equal(Presence.Direct, ToolbarCustomization.Customize(set, "x.on", Presence.Overflow));
        Assert.Equal(Presence.Direct, ToolbarCustomization.Customize(set, "x.on", Presence.Direct));
        Assert.Equal(Presence.Overflow, ToolbarCustomization.Customize(set, "x.off", Presence.Direct));
        Assert.Equal(Presence.Overflow, ToolbarCustomization.Customize(set, "x.off", Presence.Overflow));
        Assert.Equal(Presence.Direct, ToolbarCustomization.Customize(set, "x.other", Presence.Direct));
        Assert.Equal(Presence.Overflow, ToolbarCustomization.Customize(set, "x.other", Presence.Overflow));
        Assert.True(ToolbarCustomization.IsForcedMenu(set, "x.off"));
        Assert.False(ToolbarCustomization.IsForcedMenu(set, "x.on"));
    }

    [Theory]
    [InlineData(Presence.Required)]
    [InlineData(Presence.Hidden)]
    public void MandatoryAndLeftOutActionsNeverMove(Presence presence)
    {
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty.With("ReaderToolbar", Layout(items:
        [new ToolbarItemChoice("x.a", ToolbarPlacement.Menu, false), new ToolbarItemChoice("x.b", ToolbarPlacement.Bar, false)]));
        Assert.Equal(presence, ToolbarCustomization.Customize(set, "x.a", presence));
        Assert.Equal(presence, ToolbarCustomization.Customize(set, "x.b", presence));
    }

    [Fact]
    public void OnlyToolbarActionsThePolicyLetsMoveAreCustomizable()
    {
        foreach (WorkViewEntry entry in WorkViewPolicy.Entries)
            foreach (WorkView view in Enum.GetValues<WorkView>())
            {
                bool expected = entry.Kind == WorkViewKind.Action && entry.For(view) is not (Presence.Required or Presence.Hidden);
                Assert.Equal(expected, ToolbarCustomization.IsCustomizable(entry, view));
            }
        // The way back, the close button and Full screen of the reader stay put in every view.
        foreach (string id in new[] { "reader.toolbar.close", "reader.toolbar.fullscreen", "reader.toolbar.thread-favorite" })
            Assert.False(ToolbarCustomization.IsCustomizable(WorkViewPolicy.Get(id), WorkView.Advanced));
        Assert.True(ToolbarCustomization.IsCustomizable(WorkViewPolicy.Get("reader.toolbar.find"), WorkView.Barebones));
        Assert.True(ToolbarCustomization.IsCustomizable(WorkViewPolicy.Get("reader.toolbar.thread-info"), WorkView.Simple));
    }

    [Fact]
    public void TheEmptySetLeavesTheWholePolicyUntouched()
    {
        foreach (WorkViewEntry entry in WorkViewPolicy.Entries)
            foreach (WorkView view in Enum.GetValues<WorkView>())
                Assert.Equal(entry.For(view), ToolbarCustomization.Customize(ToolbarLayoutSet.Empty, entry.Id, entry.For(view)));
    }

    // ---- Priority (what leaves a narrow bar first) and order ----

    [Fact]
    public void PinnedActionsLeaveTheBarLastAndTheListedOrderComesBeforeTheUnlisted()
    {
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty.With("ReaderToolbar", Layout(order: ["c", "a", "b"],
            items: new ToolbarItemChoice("b", ToolbarPlacement.Default, true)));
        int a = ToolbarCustomization.Priority(set, "a", 500), b = ToolbarCustomization.Priority(set, "b", 500), c = ToolbarCustomization.Priority(set, "c", 500);
        int unlisted = ToolbarCustomization.Priority(set, "z", 5), unlistedLate = ToolbarCustomization.Priority(set, "y", 50);
        Assert.True(b < c && c < a, "pinned first, then the listed order (lower stays longer)");
        Assert.True(a < unlisted && unlisted < unlistedLate, "unlisted follow the listed ones in the policy's order");
        // Without a layout the policy's own order is what the bar always used (the empty set returns the policy's rank unchanged).
        Assert.Equal(10, ToolbarCustomization.Priority(ToolbarLayoutSet.Empty, "p", 10));
        Assert.Equal(0, ToolbarCustomization.Priority(ToolbarLayoutSet.Empty, "q", 0));
    }

    [Fact]
    public void TheOrderMovesOnlyInsideAGroupAndLeavesIdlessItemsAlone()
    {
        (string? Id, int Group)[] bar = [("a", 1), ("b", 1), (null, 1), ("c", 2), ("d", 2), ("e", 3)];
        IReadOnlyList<string?> arranged = ToolbarCustomization.ArrangeOrder(bar, ["b", "a", "d", "c", "e"]);
        Assert.Equal(new string?[] { "b", "a", null, "d", "c", "e" }, arranged);
        // A name from another group never lands in this one.
        Assert.Equal(new string?[] { "a", "b", null, "c", "d", "e" }, ToolbarCustomization.ArrangeOrder(bar, ["e", "z"]));
        // No order wanted: nothing moves.
        Assert.Equal(new string?[] { "a", "b", null, "c", "d", "e" }, ToolbarCustomization.ArrangeOrder(bar, []));
        // Items the order does not name keep their slots between the named ones.
        Assert.Equal(new string?[] { "b", "a", null, "c", "d", "e" }, ToolbarCustomization.ArrangeOrder(bar, ["b", "a"]));
    }

    [Fact]
    public void MovingARowChangesOnlyItsPlace()
    {
        string[] abc = ["a", "b", "c"];
        Assert.Equal(["b", "c", "a"], ToolbarCustomization.Move(abc, 0, 2));
        Assert.Equal(["c", "a", "b"], ToolbarCustomization.Move(abc, 2, 0));
        Assert.Equal(abc, ToolbarCustomization.Move(abc, 1, 5));
        Assert.Equal(abc, ToolbarCustomization.Move(abc, -1, 1));
    }

    // ---- The dialog's rows ----

    [Fact]
    public void TheDialogOffersOnlyMovableActionsAndStartsFromTheEffectivePlacement()
    {
        // No controls needed: the rows come from (id, control) pairs, so a pair per policy row is enough for the filter itself.
        string[] ids = ["reader.toolbar.fullscreen", "reader.toolbar.find", "reader.toolbar.thread-info", "reader.toolbar.find", "not.a.row"];
        IEnumerable<(string, Avalonia.Controls.Control)> pairs = ids.Select(id => (id, (Avalonia.Controls.Control)null!));
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty.With("ReaderToolbar", Layout(items:
        [new ToolbarItemChoice("reader.toolbar.thread-info", ToolbarPlacement.Bar, true)]));
        Assert.Equal(["reader.toolbar.find"], ToolbarCustomizer.RowIds(WorkView.Simple, pairs.Take(2), ToolbarLayoutSet.Empty));
        Assert.Equal(["reader.toolbar.find", "reader.toolbar.thread-info"], ToolbarCustomizer.RowIds(WorkView.Simple, pairs.Where(p => p.Item1 != "reader.toolbar.fullscreen"), set));
    }

    [Fact]
    public void ARowMovesWithAltOrThePrimaryKeyAndNotWithAPlainArrow()
    {
        Assert.True(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.Alt));
        Assert.True(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.Meta));
        Assert.True(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.Control));
        Assert.False(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.None));
        Assert.False(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.Shift));
    }

    // ---- The profile's settings ----

    [Fact]
    public void TheProfileKeepsTheTextCanonicallyAndTheExportCarriesIt()
    {
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty.With("ReaderToolbar", Layout(ToolbarLabels.Icons, ["a.b"]));
        Config config = new() { ToolbarLayouts = "  " + set.Format() + "  " };
        Assert.Equal(set.Format(), config.ToolbarLayouts);
        Assert.Equal(set.Format(), config.Clone().ToolbarLayouts);
        Config copy = new();
        copy.CopyFrom(config);
        Assert.Equal(set.Format(), copy.ToolbarLayouts);
        Assert.Equal(string.Empty, new Config().ToolbarLayouts);
        Assert.Equal(string.Empty, new Config { ToolbarLayouts = "garbage" }.ToolbarLayouts);
        JsonObject export = SettingsTransfer.Export(config, "1.0.0");
        Assert.Equal(set.Format(), (string?)export["ToolbarLayouts"]);
    }

    // ---- Texts ----

    private static readonly string[] BarNames = ["ReaderToolbar", "ReaderMediaTools", "ReaderMediaActions", "ArchiveResultActions", "ArchiveHeaderActions", "WorkspaceListActions", "MediaToolbar", "GalleryToolbar"];

    [Fact]
    public void EveryBarHasANameAndEveryTextExistsInEveryLanguage()
    {
        Assert.Equal(BarNames.Order(), ToolbarCustomizer.BarKeys.Order());
        string[] keys = ToolbarCustomizeCatalog.Entries.Select(entry => entry.Key).ToArray();
        foreach (string bar in BarNames) Assert.Contains("toolbar.name." + bar, keys);
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
            {
                string text = Texts.T(key, "KEY");
                Assert.False(string.IsNullOrWhiteSpace(text), code + " " + key);
                Assert.NotEqual(key, text);
            }
            // The one hint that names a key shows it; the others carry no placeholder.
            Assert.Contains("KEY", Texts.T("toolbar.customize.keys", "KEY"));
            Assert.DoesNotContain("{0}", Texts.T("toolbar.customize.hint"));
        }
    }

    // ---- Wiring (source contracts: the pages are driven in the desktop smoke) ----

    [Fact]
    public void TheSavedMediaLayoutMovesCommandsIntoTheTitleAndKeepsTheMenuOrder() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        const string collections = "media.toolbar.collections", refresh = "media.toolbar.refresh";
        const string ratings = "media.toolbar.manage-ratings", sizes = "media.toolbar.size-overview";
        string previous = ToolbarCustomization.Current.Format();
        var saved = ToolbarLayoutSet.Empty.With(ToolbarCustomizer.MediaBarKey, Layout(order: [sizes, refresh, ratings],
            items: [new(collections, ToolbarPlacement.Bar, false), new(refresh, ToolbarPlacement.Menu, false)]));
        MediaPage page = new(_ => throw new InvalidOperationException("The toolbar does not read media."));
        Window window = new() { Content = page, Width = 1920, Height = 750 };
        try
        {
            ToolbarCustomization.Load(saved.Format());
            page.AttachCollections(new MediaCollectionStore(lease));
            page.IsAvailable = true;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            StackPanel titleActions = page.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "MediaHeaderActions");
            string[] Visible() => titleActions.Children.Where(control => control.IsEffectivelyVisible).Select(control => control.Name!).ToArray();
            Assert.Equal(new[] { "MediaCollections", "MediaMore" }, Visible());
            Assert.DoesNotContain(collections, page.HeaderMoreIds);
            Assert.Equal(new[] { sizes, refresh, ratings }, page.HeaderMoreIds.Where(id => id == refresh || id == ratings || id == sizes));
            Assert.IsType<ContextMenu>(page.ToolbarRow.ContextMenu);

            var more = Assert.IsType<Button>(titleActions.Children[^1]);
            var menu = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
            menu.ShowAt(more);
            Assert.True(menu.IsOpen);
            Assert.Equal(new[] { "MediaFormatsAndSizes", "MediaRefresh", "MediaManageRatings" }, menu.Items.OfType<MenuItem>()
                .Where(item => item.Name is "MediaFormatsAndSizes" or "MediaRefresh" or "MediaManageRatings").Select(item => item.Name));
            menu.Hide();

            ToolbarCustomization.Load(null);
            page.ApplyToolbarLayouts();
            window.UpdateLayout();
            Assert.Equal(new[] { "MediaMore" }, Visible());
            Assert.Contains(collections, page.HeaderMoreIds);
            Assert.Equal(new[] { refresh, ratings, sizes }, page.HeaderMoreIds.Where(id => id == refresh || id == ratings || id == sizes));
        }
        finally
        {
            window.Close();
            page.EndLifetime();
            ToolbarCustomization.Load(previous);
        }
    });

    [Fact]
    public void TheHooksStandWhereEveryBarDecidesItsPlacement()
    {
        // One funnel for presence, one for the keep-visible priority, one for order and labels.
        Assert.Contains("ToolbarCustomization.Customize(id, presence)", Read("Desktop/WorkViews/WorkViewPolicy.cs"));
        string presenter = Read("Desktop/WorkViews/WorkViewPresenter.cs");
        Assert.Contains("ToolbarCustomization.IsForcedMenu(", presenter);
        Assert.Contains("ToolbarCustomization.Priority(id,", presenter);
        Assert.Contains("ToolbarBarPresenter.Apply(toolbar)", presenter);
        Assert.Contains("ToolbarCustomization.OrderOf(", Read("Desktop/Views/Media/MediaPage.WorkView.cs"));
        Assert.Contains("ToolbarCustomization.OrderOf(", Read("Desktop/GalleryViewer.WorkView.cs"));
        Assert.Contains("Resolve(row.Id, view)", Read("Desktop/WorkViews/WorkViewPolicy.Gallery.cs"));
        Assert.Contains("ToolbarBarPresenter.Apply(toolbar)", Read("Desktop/Views/Archive/ArchivePage.ActionToolBar.cs"));
    }

    [Fact]
    public void EveryCustomizableBarIsAttachedAndTheLayoutIsLoadedSavedAndSharedWithTheSettings()
    {
        string archive = Read("Desktop/Views/Archive/ArchivePage.ActionToolBar.cs");
        foreach (string bar in new[] { "ReaderToolbar", "ReaderMediaTools", "ReaderMediaActions", "ArchiveResultActions", "ArchiveHeaderActions" })
            Assert.Contains(bar, archive[archive.IndexOf("InitializeToolbarCustomization()", StringComparison.Ordinal)..]);
        Assert.Contains("ToolbarCustomizer.Attach(WorkspaceListActions", Read("Desktop/Shell/MainWindow.DownloadsHeader.cs"));
        Assert.Contains("ToolbarCustomizer.MediaBarKey", Read("Desktop/Views/Media/MediaPage.Toolbar.cs"));
        Assert.Contains("ToolbarCustomizer.GalleryBarKey", Read("Desktop/GalleryViewer.cs"));
        string window = Read("Desktop/Shell/MainWindow.ToolbarLayouts.cs");
        Assert.Contains("ToolbarCustomization.Load(_session.Config.ToolbarLayouts)", window);
        Assert.Contains("SaveViewPreferencesAsync(config => config.ToolbarLayouts = text)", window);
        Assert.Contains("_archivePage?.ApplyToolbarLayouts()", window);
        Assert.Contains("_mediaPage?.ApplyToolbarLayouts()", window);
        Assert.Contains("_gallery?.ApplyWorkView(", window);
        Assert.Contains("ToolbarLayouts = source.ToolbarLayouts", Read("Desktop/Settings/SettingsTransfer.cs"));
        string config = Read("Desktop/Config.cs");
        Assert.Contains("ToolbarLayouts = ToolbarLayouts,", config);
        Assert.Contains("ToolbarLayouts = source.ToolbarLayouts;", config);
    }

    [Fact]
    public void IconsOnlyHidesTheTextBesideTheIconOnTheBarAndNeverUnderMore()
    {
        string styles = Read("Desktop/WorkspaceStyles.axaml");
        Assert.Contains("Button.bar-icons-only:not(:in-overflow) StackPanel > TextBlock", styles);
        string presenter = Read("Desktop/WorkViews/ToolbarBarPresenter.cs");
        Assert.Contains("IconButtons.KeyOf(button) != null && button.Content is string", presenter); // only an icon-and-text button may lose its text
        Assert.Contains("AutomationProperties.SetName(item, text)", presenter); // the name stays for assistive technology
        Assert.Contains("ToolTip.SetTip(item, text)", presenter);
    }
    // ---- Astra review (Misc, wave 2) ----

    [Fact]
    public void SavingOneWorkViewKeepsTheChoicesOfActionsThatViewDoesNotOffer()
    {
        // Work view A edited x.a and x.b; the person had also placed y.only (offered in work view B) and ordered it.
        ToolbarLayout saved = Layout(ToolbarLabels.Text, ["y.only", "x.a"],
            new ToolbarItemChoice("y.only", ToolbarPlacement.Menu, false), new ToolbarItemChoice("x.a", ToolbarPlacement.Bar, false));
        ToolbarLayout edited = Layout(ToolbarLabels.Icons, ["x.b", "x.a"], new ToolbarItemChoice("x.b", ToolbarPlacement.Menu, false));
        ToolbarLayout merged = ToolbarLayout.MergeEdited(saved, edited, ["x.a", "x.b"]);
        ToolbarLayoutSet reloaded = ToolbarLayoutSet.Parse(ToolbarLayoutSet.Empty.With("ReaderToolbar", merged).Format());
        Assert.Equal(ToolbarPlacement.Menu, reloaded.ChoiceOf("y.only")!.Placement); // kept
        Assert.Null(reloaded.ChoiceOf("x.a")); // edited back to the default
        Assert.Equal(ToolbarPlacement.Menu, reloaded.ChoiceOf("x.b")!.Placement);
        Assert.Equal(["y.only", "x.b", "x.a"], reloaded.For("ReaderToolbar").Order);
        Assert.Equal(ToolbarLabels.Icons, reloaded.For("ReaderToolbar").Labels);
    }

    [Fact]
    public void AnUnchangedOrderOfTheEditedActionsStillKeepsTheOrderOfTheOthers()
    {
        ToolbarLayout saved = Layout(ToolbarLabels.Text, ["y.only", "x.a"]);
        ToolbarLayout merged = ToolbarLayout.MergeEdited(saved, Layout(), ["x.a"]);
        Assert.Equal(["y.only"], merged.Order);
    }

    [Fact]
    public void ARowMovesOnlyInsideItsGroup()
    {
        int[] groups = [0, 0, 1, 1, 1, 2];
        Assert.Equal(1, ToolbarCustomization.ClampToGroup(groups, 0, 4));
        Assert.Equal(2, ToolbarCustomization.ClampToGroup(groups, 3, 0));
        Assert.Equal(3, ToolbarCustomization.ClampToGroup(groups, 3, 3));
        Assert.Equal(5, ToolbarCustomization.ClampToGroup(groups, 5, 0));
        string dialog = Read("Desktop/Controls/ToolbarCustomizeDialog.cs");
        Assert.Contains("Row.Group != view.Row.Group", dialog); // the arrows and keys cannot offer what the bar would not apply
    }

    [Fact]
    public void PinsAndLabelModeAreOfferedPerBarAndSpacingIsOnTheGrid()
    {
        string dialog = Read("Desktop/Controls/ToolbarCustomizeDialog.cs");
        Assert.Contains("IsVisible = _pinsOffered", dialog);
        Assert.Contains("_pinsOffered && row.OnBar && row.Pinned", dialog);
        Assert.DoesNotContain("Thickness(6", dialog);
        Assert.DoesNotContain("ColumnSpacing = 6", dialog);
        string customizer = Read("Desktop/WorkViews/ToolbarCustomizer.cs");
        Assert.Contains("labelsOffered: true, pinsOffered: true", customizer);
        Assert.Contains("labelsOffered: false, pinsOffered: false", customizer);
    }

    [Fact]
    public void TheDefaultBarCopiesNoControlsWhenItIsApplied()
    {
        string presenter = Read("Desktop/WorkViews/ToolbarBarPresenter.cs");
        int early = presenter.IndexOf("if (!state.Reordered && layout.Order.Count == 0) return false;", StringComparison.Ordinal);
        int copy = presenter.IndexOf("toolbar.Items.OfType<Control>().ToArray()", presenter.IndexOf("private static bool ApplyOrder", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(early > 0 && early < copy);
    }

    [Fact]
    public void TheTextLimitIsCountedInUtf8Bytes()
    {
        // 40000 two-byte characters are 40000 UTF-16 units but 80000 bytes: over the 64 KiB limit.
        string padding = new('é', 40_000);
        string text = "{\"ReaderToolbar\":{\"menu\":[\"reader.toolbar.find\"]},\"x\":\"" + padding + "\"}";
        Assert.True(text.Length < ToolbarLayoutSet.MaxTextLength);
        Assert.True(ToolbarLayoutSet.Parse(text).IsEmpty);
        string small = "{\"ReaderToolbar\":{\"menu\":[\"reader.toolbar.find\"]},\"x\":\"" + new string('é', 1000) + "\"}";
        Assert.False(ToolbarLayoutSet.Parse(small).IsEmpty);
    }
}
