using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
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
    public void OldToolbarLayoutTextKeepsItsMeaningAndSpelling()
    {
        const string text = """{"ReaderToolbar":{"labels":"icons","order":["reader.toolbar.gallery"],"pin":["reader.toolbar.gallery"]}}""";
        ToolbarLayoutSet set = ToolbarLayoutSet.Parse(text);
        ToolbarLayout reader = set.For("ReaderToolbar");
        Assert.Equal(text, set.Format());
        ToolbarItemChoice gallery = Assert.Single(reader.Items);
        Assert.Equal(ToolbarItemLabel.Default, gallery.Label);
        Assert.Equal(ToolbarItemLabel.Icon, reader.LabelFor(gallery.Id));
        Assert.True(gallery.Pinned);
    }

    [Fact]
    public void ItemLabelsRoundTripAndAnEditOnlyReplacesChoicesForTheEditedRows()
    {
        const string gallery = "reader.toolbar.gallery", refresh = "archive.header.refresh", display = "reader.toolbar.settings";
        ToolbarLayout saved = Layout(ToolbarLabels.Icons, [gallery],
            new(gallery, ToolbarPlacement.Default, false, ToolbarItemLabel.Text),
            new(refresh, ToolbarPlacement.Default, false, ToolbarItemLabel.Icon));
        ToolbarLayout edited = Layout(ToolbarLabels.Icons, items:
            new ToolbarItemChoice(display, ToolbarPlacement.Menu, true, ToolbarItemLabel.Text));
        ToolbarLayout merged = ToolbarLayout.MergeEdited(saved, edited, [refresh, display]);
        const string text = """{"ReaderToolbar":{"labels":"icons","order":["reader.toolbar.gallery"],"menu":["reader.toolbar.settings"],"text":["reader.toolbar.gallery"]}}""";
        Assert.Equal(text, ToolbarLayoutSet.Empty.With("ReaderToolbar", merged).Format());
        Assert.Equal(text, ToolbarLayoutSet.Canonical(text));
        ToolbarLayout read = ToolbarLayoutSet.Parse(text).For("ReaderToolbar");
        Assert.Null(read.Choice(refresh));
        Assert.Equal(new ToolbarItemChoice(display, ToolbarPlacement.Menu, false), read.Choice(display));
        Assert.Equal(ToolbarItemLabel.Text, read.LabelFor(gallery));
        Assert.Equal(ToolbarItemLabel.Icon, read.LabelFor(refresh));

        string both = ToolbarLayoutSet.Empty.With("ReaderToolbar", saved).Format();
        Assert.Contains("\"icon\":[\"archive.header.refresh\"]", both);
        Assert.True(saved.SameAs(ToolbarLayoutSet.Parse(both).For("ReaderToolbar")));
        Assert.False(Layout(items: new ToolbarItemChoice(refresh, ToolbarPlacement.Default, false, ToolbarItemLabel.Icon)).IsDefault);
    }

    [Theory]
    [InlineData(ToolbarLabels.Text, ToolbarItemLabel.Default, ToolbarItemLabel.Default)]
    [InlineData(ToolbarLabels.Text, ToolbarItemLabel.Text, ToolbarItemLabel.Text)]
    [InlineData(ToolbarLabels.Text, ToolbarItemLabel.Icon, ToolbarItemLabel.Icon)]
    [InlineData(ToolbarLabels.Icons, ToolbarItemLabel.Default, ToolbarItemLabel.Icon)]
    [InlineData(ToolbarLabels.Icons, ToolbarItemLabel.Text, ToolbarItemLabel.Text)]
    [InlineData(ToolbarLabels.Icons, ToolbarItemLabel.Icon, ToolbarItemLabel.Icon)]
    public void AnExplicitActionLabelWinsOverTheToolbarDefault(ToolbarLabels bar, ToolbarItemLabel action, ToolbarItemLabel expected)
    {
        const string id = "reader.toolbar.gallery";
        Assert.Equal(expected, Layout(bar, items: new ToolbarItemChoice(id, ToolbarPlacement.Default, false, action)).LabelFor(id));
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
        foreach (string id in new[] { "reader.toolbar.close", "reader.toolbar.fullscreen", "reader.toolbar.thread-list", "reader.toolbar.media-sidebar" })
            Assert.False(ToolbarCustomization.IsCustomizable(WorkViewPolicy.Get(id), WorkView.Advanced));
        Assert.True(ToolbarCustomization.IsCustomizable(WorkViewPolicy.Get("reader.toolbar.find"), WorkView.Advanced));
        Assert.True(ToolbarCustomization.IsCustomizable(WorkViewPolicy.Get("reader.toolbar.thread"), WorkView.Advanced));
        Assert.True(ToolbarCustomization.IsCustomizable(WorkViewPolicy.Get("reader.toolbar.gallery"), WorkView.Barebones));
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
    public void TheDialogOffersOnlyMovableActionsAndStartsFromTheEffectivePlacement() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string find = "reader.toolbar.find", info = "reader.toolbar.thread-info";
        Button findButton = new() { Content = "Find in thread" };
        Button infoButton = new() { Content = "Thread info" };
        ActionToolBar.SetGroup(infoButton, 2);
        (string Id, Control Control)[] actions =
        [
            ("reader.toolbar.fullscreen", new Button()), (find, findButton), (info, infoButton),
            (find, new Button()), ("not.a.row", new Button())
        ];
        IReadOnlyList<ToolbarCustomizeRow> defaults = ToolbarCustomizer.Rows(WorkView.Simple, actions, ToolbarLayoutSet.Empty);
        Assert.False(Assert.Single(defaults, row => row.Id == info).OnBar);
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty.With("ReaderToolbar", Layout(items:
        [new(find, ToolbarPlacement.Menu, false), new(info, ToolbarPlacement.Bar, true, ToolbarItemLabel.Icon)]));
        IReadOnlyList<ToolbarCustomizeRow> rows = ToolbarCustomizer.Rows(WorkView.Simple, actions, set, control => ReferenceEquals(control, infoButton));
        Assert.Collection(rows,
            row =>
            {
                Assert.Equal(find, row.Id);
                Assert.Equal("Find in thread", row.Label);
                Assert.True(row.DefaultOnBar);
                Assert.False(row.OnBar);
                Assert.False(row.Pinned);
            },
            row =>
            {
                Assert.Equal(info, row.Id);
                Assert.Equal("Thread info", row.Label);
                Assert.False(row.DefaultOnBar);
                Assert.True(row.OnBar);
                Assert.True(row.Pinned);
                Assert.Equal(2, row.Group);
                Assert.True(row.SupportsLabel);
                Assert.Equal(ToolbarItemLabel.Icon, row.LabelPreference);
            });

        ToolbarCustomizeDialog dialog = new("Reader", rows, [find, info], ToolbarLabels.Text, labelsOffered: true, pinsOffered: true);
        try
        {
            dialog.Show();
            ContextGestures.Settle(dialog);
            Grid[] offered = dialog.GetVisualDescendants().OfType<Grid>()
                .Where(row => row.IsEffectivelyVisible && row.Name?.StartsWith("ToolbarCustomizeRow_", StringComparison.Ordinal) == true).ToArray();
            Assert.Collection(offered,
                row => CheckPlacement(row, "Find in thread", onBar: false, pinned: false),
                row => CheckPlacement(row, "Thread info", onBar: true, pinned: true));

            static void CheckPlacement(Grid row, string label, bool onBar, bool pinned)
            {
                Assert.Collection(row.Children.OfType<CheckBox>(),
                    placement =>
                    {
                        Assert.Equal(label, Assert.IsType<TextBlock>(placement.Content).Text);
                        Assert.Equal(onBar, placement.IsChecked);
                    },
                    pin =>
                    {
                        Assert.Equal(onBar, pin.IsEnabled);
                        Assert.Equal(pinned, pin.IsChecked);
                    });
            }
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void ARowMovesWithAltOrThePrimaryKeyAndNotWithAPlainArrow()
    {
        Assert.True(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.Alt));
        Assert.True(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.Meta));
        Assert.True(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.Control));
        Assert.False(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.None));
        Assert.False(ToolbarCustomizeDialog.MovesRow(Avalonia.Input.KeyModifiers.Shift));
    }

    [Fact]
    public void TheToolbarDialogExplainsMenuLabelsAndSavesTheInlineChoice() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ToolbarCustomizeRow[] rows =
        [
            new("gallery", "Gallery", defaultOnBar: true, onBar: true, pinned: false, supportsLabel: true),
            new("display", "Display", defaultOnBar: true, onBar: true, pinned: false,
                supportsLabel: true, labelPreference: ToolbarItemLabel.Icon)
        ];
        ToolbarCustomizeDialog dialog = new("Reader", rows, ["gallery", "display"], ToolbarLabels.Icons, labelsOffered: true, pinsOffered: true);
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == Texts.T("toolbar.customize.labelsOff"));
            Grid gallery = Assert.Single(dialog.GetVisualDescendants().OfType<Grid>(), grid => grid.Name == "ToolbarCustomizeRow_gallery");
            Grid display = Assert.Single(dialog.GetVisualDescendants().OfType<Grid>(), grid => grid.Name == "ToolbarCustomizeRow_display");
            ComboBox galleryChoice = Assert.Single(gallery.Children.OfType<ComboBox>());
            Assert.Equal(3, galleryChoice.Items.Count);
            galleryChoice.SelectedIndex = (int)ToolbarItemLabel.Text;
            display.Children.OfType<CheckBox>().First().IsChecked = false;
            ComboBox displayChoice = Assert.Single(display.Children.OfType<ComboBox>());
            Assert.False(displayChoice.IsEnabled);
            Assert.Equal(Texts.T("toolbar.customize.labelMenu"), ToolTip.GetTip(displayChoice));
            Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => button.Name == "ToolbarCustomizeDone")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ToolbarLayout result = Assert.IsType<ToolbarLayout>(dialog.Result);
            Assert.Equal(ToolbarLabels.Icons, result.Labels);
            Assert.Equal(ToolbarItemLabel.Text, result.Choice("gallery")!.Label);
            Assert.Equal(new ToolbarItemChoice("display", ToolbarPlacement.Menu, false), result.Choice("display"));
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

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

    [Fact]
    public async Task ReopeningKeepsAllCurrentBarKeysAndRetrySavesAnUnchangedLayout()
    {
        (string Key, string Id)[] bars =
        [
            ("WorkspaceListActions", "downloads.toolbar.copy-urls"),
            ("ArchiveResultActions", "archive.results.columns"), ("ReaderToolbar", "reader.toolbar.find"),
            ("ReaderMediaTools", "reader.media.sort"), ("ReaderMediaActions", "reader.media.edit-rating"),
            ("MediaToolbar", "media.toolbar.collections"), ("GalleryToolbar", "gallery.toolbar.tags")
        ];
        ToolbarLayoutSet original = ToolbarCustomization.Current;
        Func<string, Task>? originalSave = ToolbarCustomization.Save;
        ToolbarLayoutSet set = ToolbarLayoutSet.Empty;
        foreach (var (key, id) in bars)
            set = set.With(key, Layout(ToolbarLabels.Icons, [id], new ToolbarItemChoice(id, ToolbarPlacement.Bar, true)));
        Config profile = new() { ToolbarLayouts = set.Format() };
        try
        {
            ToolbarCustomization.Load(null);
            ToolbarCustomization.Load(profile.Clone().ToolbarLayouts);
            Assert.Equal(bars.Select(bar => bar.Key).Order(), ToolbarCustomization.Current.BarKeys.Order());
            foreach (var (key, id) in bars)
            {
                ToolbarLayout layout = ToolbarCustomization.Current.For(key);
                Assert.Equal(ToolbarLabels.Icons, layout.Labels);
                Assert.Equal(id, Assert.Single(layout.Order));
                Assert.Equal(new ToolbarItemChoice(id, ToolbarPlacement.Bar, true), Assert.Single(layout.Items));
            }

            ToolbarCustomization.Save = _ => Task.FromException(new IOException("profile write failed"));
            await Assert.ThrowsAsync<IOException>(() => ToolbarCustomization.SetLayout("ReaderToolbar", ToolbarLayout.Default));
            Assert.True(ToolbarCustomization.Current.For("ReaderToolbar").IsDefault);
            Assert.False(ToolbarLayoutSet.Parse(profile.ToolbarLayouts).For("ReaderToolbar").IsDefault);
            string[] remainingKeys = bars.Where(bar => bar.Key != "ReaderToolbar").Select(bar => bar.Key).Order().ToArray();
            Assert.Equal(remainingKeys, ToolbarCustomization.Current.BarKeys.Order());
            List<string> writes = [];
            ToolbarCustomization.Save = text => { writes.Add(text); profile.ToolbarLayouts = text; return Task.CompletedTask; };
            await ToolbarCustomization.SetLayout("ReaderToolbar", ToolbarLayout.Default);
            Assert.Equal(ToolbarCustomization.Current.Format(), Assert.Single(writes));
            ToolbarCustomization.Load(profile.Clone().ToolbarLayouts);
            Assert.True(ToolbarCustomization.Current.For("ReaderToolbar").IsDefault);
            Assert.Equal(remainingKeys, ToolbarCustomization.Current.BarKeys.Order());
            foreach (string key in remainingKeys) Assert.True(set.For(key).SameAs(ToolbarCustomization.Current.For(key)));
        }
        finally
        {
            ToolbarCustomization.Save = originalSave;
            ToolbarCustomization.Load(original.Format());
        }
    }

    [Fact]
    public void EditingPlacementInAnOlderToolbarPreservesItsStoredPinWhenTheActionCanStayInline()
    {
        const string id = "media.toolbar.collections";
        ToolbarLayout saved = Layout(ToolbarLabels.Icons, items: new ToolbarItemChoice(id, ToolbarPlacement.Bar, true));
        ToolbarLayout edited = Layout(ToolbarLabels.Icons, items: new ToolbarItemChoice(id, ToolbarPlacement.Bar, false));
        Assert.Equal(saved.Choice(id), ToolbarCustomizer.PreservePins(edited, saved, [id]).Choice(id));
        ToolbarLayout menu = Layout(ToolbarLabels.Icons, items: new ToolbarItemChoice(id, ToolbarPlacement.Menu, false));
        Assert.Equal(menu.Choice(id), ToolbarCustomizer.PreservePins(menu, saved, [id]).Choice(id));
    }

    [Fact]
    public void PersonalPlacementSurvivesResizeAndTheToolbarMenuReturnsFocusToMore() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string barKey = "ReaderToolbar";
        const string pinId = "archive.header.refresh", menuId = "archive.header.transfer-export";
        ToolbarLayoutSet saved = ToolbarCustomization.Current;
        Func<string, Task>? savedWriter = ToolbarCustomization.Save;
        ActionToolBar bar = new() { Name = barKey };
        Button pin = Add(pinId, 450, "Archiv aktualisieren");
        Button other = Add("archive.header.transfer-preview", 420, "Transferpaket prüfen");
        Button forcedMenu = Add(menuId, 240, "Archiv exportieren");
        ToolbarCustomizer.Attach(bar, () => WorkView.Advanced);
        Window window = new() { Width = 800, Height = 240, Content = bar };
        try
        {
            string? persisted = null;
            ToolbarCustomization.Save = text => { persisted = text; return Task.CompletedTask; };
            ToolbarCustomization.Load(ToolbarLayoutSet.Empty.With(barKey, Layout(ToolbarLabels.Icons, items:
            [new ToolbarItemChoice(pinId, ToolbarPlacement.Bar, true), new ToolbarItemChoice(menuId, ToolbarPlacement.Menu, false)])).Format());
            WorkViewPresenter.ApplyToolBar(bar, WorkView.Advanced);
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            foreach (int width in new[] { 800, 1280, 1920, 800 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                window.UpdateLayout();
                Assert.Contains(pin, bar.DirectHost!.Children);
                Assert.Contains(forcedMenu, bar.OverflowHost!.Children);
                Assert.Equal(width == 800, bar.OverflowHost.Children.Contains(other));
                Assert.True(bar.More!.IsVisible);
            }

            var more = bar.More!;
            Assert.True(more.Focus(NavigationMethod.Tab));
            ContextMenu menu = Assert.IsType<ContextMenu>(bar.ContextMenu);
            ContextGestures.MenuKey(more);
            Assert.True(menu.IsOpen);
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Name == "ToolbarCustomizeShowLabels" && item.IsEffectivelyVisible);
            menu.Close();
            ContextGestures.Settle(window);
            Assert.Same(more, window.FocusManager!.GetFocusedElement());

            ContextGestures.MenuKey(more);
            MenuItem showLabels = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "ToolbarCustomizeShowLabels");
            Assert.Equal(Texts.T("toolbar.customize.showLabels"), showLabels.Header);
            ContextGestures.ClickMenuItem(showLabels, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(showLabels)));
            ContextGestures.Settle(window);
            ToolbarLayout changed = ToolbarCustomization.Current.For(barKey);
            Assert.Equal(ToolbarLabels.Text, changed.Labels);
            Assert.True(changed.Choice(pinId)!.Pinned);
            Assert.Equal(ToolbarPlacement.Menu, changed.Choice(menuId)!.Placement);
            Assert.Equal(ToolbarCustomization.Current.Format(), persisted);
            Assert.Same(more, window.FocusManager!.GetFocusedElement());
            ContextGestures.MenuKey(more);
            Assert.True(menu.IsOpen);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.Name == "ToolbarCustomizeShowLabels");
        }
        finally
        {
            window.Close();
            ToolbarCustomization.Save = savedWriter;
            ToolbarCustomization.Load(saved.Format());
        }

        Button Add(string id, double width, string label)
        {
            Button button = new() { Content = label, Width = width };
            WorkViewElement.SetId(button, id);
            bar.Items.Add(button);
            return button;
        }
    });

    // ---- Texts ----

    private static readonly string[] BarNames = ["ReaderToolbar", "ReaderMediaTools", "ReaderMediaActions", "ArchiveResultActions", "WorkspaceListActions", "MediaToolbar", "GalleryToolbar"];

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
                Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), code + " " + key);
                Assert.NotEqual(key, text);
            }
            // The one hint that names a key shows it; the others carry no placeholder.
            Assert.Contains("KEY", Texts.T("toolbar.customize.keys", "KEY"));
            Assert.DoesNotContain("{0}", Texts.T("toolbar.customize.hint"));
        }
    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void TheOldArchiveDeleteIsRetiredWithoutRemappingAnySavedGesture(ShortcutPlatform platform)
    {
        const string retired = "archive.delete-permanently";
        ShortcutGesture[] oldGestures = [ShortcutGesture.Parse("Shift+Delete"), ShortcutGesture.Parse("Primary+Shift+Back"),
            ShortcutGesture.Parse("Primary+Shift+F12")];
        ShortcutBindingsSection profile = new ShortcutBindingsSection().Set(retired, oldGestures);
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(profile, platform);
        Assert.Empty(bindings.Issues);
        Assert.Empty(bindings.For(retired));
        Assert.False(bindings.RequestedGestures.ContainsKey(retired));
        Assert.DoesNotContain(CommandCatalog.All, command => command.Id == retired);
        Assert.DoesNotContain(retired, MacMenuModel.CommandIds());
        Assert.True(profile.HasRetiredOverrides);
        Assert.False(profile.WithoutRetired().HasOverride(retired));
        foreach (ShortcutGesture old in oldGestures)
        {
            var key = old.Resolve(platform);
            KeyEventArgs press = new() { Key = key.Key, KeyModifiers = key.KeyModifiers };
            Assert.False(bindings.Matches(press, retired, "archive"));
            Assert.False(bindings.Matches(press, CommandCatalog.MoveMediaToTrash, "media"));
            Assert.False(bindings.Matches(press, CommandCatalog.PurgeTrashSelection, CommandCatalog.TrashContext));
        }

    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows, Key.Delete, KeyModifiers.None)]
    [InlineData(ShortcutPlatform.Linux, Key.Delete, KeyModifiers.None)]
    [InlineData(ShortcutPlatform.MacOS, Key.Back, KeyModifiers.Meta)]
    public void RemovalKeysFollowFocusedObjectsAndLeaveTextEditingAlone(ShortcutPlatform platform, Key key, KeyModifiers modifiers)
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(null, platform);
        Assert.Empty(bindings.Issues);
        KeyEventArgs press = new() { Key = key, KeyModifiers = modifiers };
        Assert.True(bindings.Matches(press, CommandCatalog.MoveMediaToTrash, "media"));
        Assert.True(bindings.Matches(press, CommandCatalog.MoveMediaToTrash, "gallery"));
        Assert.True(bindings.Matches(press, CommandCatalog.MoveMediaToTrash, "gallery-tagging"));
        Assert.False(bindings.Matches(press, CommandCatalog.MoveMediaToTrash, "booru"));
        Assert.False(bindings.Matches(press, CommandCatalog.MoveMediaToTrash));
        Assert.False(bindings.Matches(press, "tagging.remove", "media"));
        Assert.True(bindings.Matches(press, "tagging.remove", "tagging"));
        Assert.Null(CommandCatalog.ShortcutTooltipDisplay("tagging.remove", platform == ShortcutPlatform.MacOS, "media", bindings));
        Assert.True(bindings.Matches(press, "watch.remove", "downloads"));
        Assert.True(bindings.Matches(press, "watch.remove", "archive"));
        Assert.False(bindings.Matches(press, "watch.remove", "media"));
        Assert.False(ShortcutMeaning.Same("tagging.remove", "watch.remove"));
        if (platform == ShortcutPlatform.MacOS)
        {
            KeyEventArgs back = new() { Key = Key.Back };
            Assert.True(bindings.Matches(back, "tags.queue.back", "gallery-tagging"));
            Assert.False(bindings.Matches(back, CommandCatalog.MoveMediaToTrash, "gallery-tagging"));
        }

        press.Source = new TextBox();
        Assert.False(bindings.Matches(press, CommandCatalog.MoveMediaToTrash, "media"));
        Assert.False(bindings.Matches(press, "tagging.remove", "tagging"));
        Assert.False(bindings.Matches(press, "watch.remove", "downloads"));
    }

    [Fact]
    public void ACustomQueueShortcutCanYieldTheMediaDefaultWithoutAffectingTheGallery()
    {
        ShortcutGesture gesture = ShortcutGesture.Parse("Primary+Back");
        ShortcutBindingsSection profile = new ShortcutBindingsSection().Set("tagging.remove", [gesture]);
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(profile, ShortcutPlatform.MacOS);
        KeyEventArgs press = new() { Key = Key.Back, KeyModifiers = KeyModifiers.Meta };
        Assert.DoesNotContain(bindings.Issues, issue => issue.BlocksSave);
        Assert.True(bindings.Matches(press, "tagging.remove", "media"));
        Assert.False(bindings.Matches(press, CommandCatalog.MoveMediaToTrash, "media"));
        Assert.True(bindings.Matches(press, CommandCatalog.MoveMediaToTrash, "gallery"));
        Assert.False(MacMenuModel.IsMenuGesture(gesture));
    }

    [Theory]
    [InlineData(CommandCatalog.PurgeTrashSelection)]
    [InlineData(CommandCatalog.EmptyTrash)]
    public void ManualPurgeHasNoDefaultAndAnyBindingIsScopedToTheTrashDialog(string id)
    {
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(null, ShortcutPlatform.MacOS);
        Assert.Empty(defaults.For(id));
        ShortcutBindingsSection profile = new ShortcutBindingsSection().Set(id, [ShortcutGesture.Parse("Primary+Shift+Back")]);
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(profile, ShortcutPlatform.MacOS);
        KeyEventArgs press = new() { Key = Key.Back, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift };
        Assert.True(bindings.Matches(press, id, CommandCatalog.TrashContext));
        Assert.False(bindings.Matches(press, id, "media"));
        Assert.False(bindings.Matches(press, id, "archive"));
        Assert.DoesNotContain(id, MacMenuModel.CommandIds());
    }

    [Fact]
    public void TrashCommandsShareTheExistingLocalizedActionNames()
    {
        string[] ids = [CommandCatalog.MoveMediaToTrash, CommandCatalog.OpenTrash, CommandCatalog.RestoreFromTrash,
            CommandCatalog.PurgeTrashSelection, CommandCatalog.EmptyTrash];
        foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(language);
            foreach (string id in ids)
            {
                CommandDefinition command = CommandCatalog.Get(id);
                string text = CommandCatalog.Label(id);
                Assert.False(string.IsNullOrWhiteSpace(text));
                Assert.NotEqual(command.LabelKey, text);
                Assert.Equal(Texts.T(command.LabelKey), text);
            }
        }
        Texts.SetLanguage("de");
        Assert.Equal("In den Papierkorb", CommandCatalog.Label(CommandCatalog.MoveMediaToTrash));
        Assert.Equal("trash-2", CommandCatalog.Get(CommandCatalog.MoveMediaToTrash).Icon);
    }

    // ---- Wiring (source contracts: the pages are driven in the desktop smoke) ----

    [Fact]
    public void TheSavedMediaLayoutMovesCommandsIntoTheTitleAndKeepsTheMenuOrder() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        const string collections = "media.toolbar.collections", refresh = "media.toolbar.refresh";
        const string retiredRatings = "media.toolbar.manage-ratings", sizes = "media.toolbar.size-overview";
        string previous = ToolbarCustomization.Current.Format();
        var saved = ToolbarLayoutSet.Empty.With(ToolbarCustomizer.MediaBarKey, Layout(order: [sizes, refresh, retiredRatings],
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
            StackPanel end = page.ToolbarRow.Children.OfType<StackPanel>().Single(panel => panel.Name == "MediaToolbarEnd");
            IEnumerable<Button> InlineActions() => titleActions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible);
            Button inlineCollections = Assert.Single(InlineActions());
            Assert.Equal("MediaCollections", inlineCollections.Name);
            Assert.DoesNotContain(collections, page.HeaderMoreIds);
            Assert.Equal(new[] { sizes, refresh }, page.HeaderMoreIds.Where(id => id == refresh || id == sizes));
            Assert.DoesNotContain(retiredRatings, page.HeaderMoreIds);
            Assert.IsType<ContextMenu>(page.ToolbarRow.ContextMenu);

            Button more = page.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MediaMore");
            AssertHeader();
            Assert.True(inlineCollections.TranslatePoint(default, window)!.Value.X < end.TranslatePoint(default, window)!.Value.X);
            var menu = Assert.IsAssignableFrom<MenuFlyout>(more.Flyout);
            menu.ShowAt(more);
            Assert.True(menu.IsOpen);
            Assert.Equal(new[] { "MediaFormatsAndSizes", "MediaRefresh" }, menu.Items.OfType<MenuItem>()
                .Where(item => item.Name is "MediaFormatsAndSizes" or "MediaRefresh").Select(item => item.Name));
            menu.Hide();

            ToolbarCustomization.Load(null);
            page.ApplyToolbarLayouts();
            window.UpdateLayout();
            Assert.False(inlineCollections.IsEffectivelyVisible);
            Assert.Empty(InlineActions());
            AssertHeader();
            Assert.Contains(collections, page.HeaderMoreIds);
            Assert.Equal(new[] { refresh, sizes }, page.HeaderMoreIds.Where(id => id == refresh || id == sizes));
            menu.ShowAt(more);
            Assert.True(menu.IsOpen);
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Name == "MediaCollectionsOverflow");
            Assert.Equal(new[] { "MediaRefresh", "MediaFormatsAndSizes" }, menu.Items.OfType<MenuItem>()
                .Where(item => item.Name is "MediaFormatsAndSizes" or "MediaRefresh").Select(item => item.Name));
            menu.Hide();

            void AssertHeader()
            {
                Assert.True(end.IsEffectivelyVisible && more.IsEffectivelyVisible);
                Assert.True(more.TranslatePoint(default, window)!.Value.X + more.Bounds.Width <= end.TranslatePoint(default, window)!.Value.X);
            }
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
        foreach (string bar in new[] { "ReaderToolbar", "ReaderMediaTools", "ReaderMediaActions", "ArchiveResultActions" })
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
    public void IconsOnlyHidesTheTextBesideTheIconOnTheBarAndNeverUnderMore() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string barKey = "WorkspaceListActions";
        const string copyId = "downloads.toolbar.copy-urls", findId = "reader.toolbar.find";
        const string copyText = "Copy result URLs", findText = "Find in thread";
        string previous = ToolbarCustomization.Current.Format();
        Button copy = new() { Content = new IconLabel(CommandBindings.ButtonIcon("copy", 16, byKey: true), new TextBlock { Text = copyText }) };
        Button find = new() { Content = findText };
        CommandBindings.EnsureIconBeforeText(find, "search");
        Button plain = new() { Content = "Text action" };
        WorkViewElement.SetId(copy, copyId);
        WorkViewElement.SetId(find, findId);
        ActionToolBar bar = new() { Name = barKey, Items = { copy, find, plain } };
        Window window = new() { Content = bar, Width = 1000, Height = 240 };
        try
        {
            window.Show();
            Apply(Layout(ToolbarLabels.Icons, items: [new(copyId, ToolbarPlacement.Bar, false), new(findId, ToolbarPlacement.Bar, false)]));
            Assert.Contains(copy, bar.DirectHost!.Children);
            Assert.Contains(find, bar.DirectHost.Children);
            Assert.False(bar.More!.IsVisible);
            AssertFace(copy, copyText, labelVisible: false);
            AssertFace(find, findText, labelVisible: false);
            Assert.Contains(plain.GetVisualDescendants().OfType<TextBlock>(), label => label.IsEffectivelyVisible && label.Text == "Text action");

            Apply(Layout(ToolbarLabels.Icons, items: [new(copyId, ToolbarPlacement.Menu, false), new(findId, ToolbarPlacement.Menu, false)]));
            Assert.True(bar.IsInOverflow(copy));
            Assert.True(bar.IsInOverflow(find));
            ContextGestures.Click(bar.More!);
            Assert.True(bar.More!.IsChecked);
            AssertFace(copy, copyText, labelVisible: true);
            AssertFace(find, findText, labelVisible: true);
            ContextGestures.Click(bar.More);

            AutomationProperties.SetName(copy, copyText);
            ToolTip.SetTip(copy, copyText);
            Apply(Layout(ToolbarLabels.Text, items: [new(copyId, ToolbarPlacement.Bar, false), new(findId, ToolbarPlacement.Bar, false)]));
            Assert.Contains(copy, bar.DirectHost.Children);
            AssertFace(copy, copyText, labelVisible: true);
            Assert.True(Face(find).Label.IsEffectivelyVisible);
            Assert.False(bar.More.IsVisible);

            void Apply(ToolbarLayout layout)
            {
                ToolbarCustomization.Load(ToolbarLayoutSet.Empty.With(barKey, layout).Format());
                WorkViewPresenter.ApplyToolBar(bar, WorkView.Advanced);
                ContextGestures.Settle(window);
            }
        }
        finally
        {
            window.Close();
            ToolbarCustomization.Load(previous);
        }

        static IconLabel Face(Button button) => Assert.Single(button.GetVisualDescendants().OfType<IconLabel>());

        static void AssertFace(Button button, string text, bool labelVisible)
        {
            IconLabel face = Face(button);
            Assert.True(face.Icon.IsEffectivelyVisible);
            Assert.Equal(labelVisible, face.Label.IsEffectivelyVisible);
            Assert.Equal(text, face.Label.Text);
            Assert.Equal(text, AutomationProperties.GetName(button));
            Assert.Equal(text, ToolTip.GetTip(button));
        }
    });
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
    public void MovingAnActionInTheScrollAreaKeepsTheGroupDividerInPlace() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.SetLanguage("ru");
            ToolbarCustomizeRow[] rows = Enumerable.Range(0, 30)
                .Select(i => new ToolbarCustomizeRow("action" + i, "Длинное название действия панели инструментов",
                    defaultOnBar: true, onBar: true, pinned: false, group: i < 2 ? 0 : 1))
                .ToArray();
            ToolbarCustomizeDialog dialog = new(ToolbarCustomizer.BarName("ReaderToolbar"), rows, rows.Select(row => row.Id).ToArray(),
                ToolbarLabels.Text, labelsOffered: true, pinsOffered: true);
            try
            {
                dialog.Show();
                dialog.UpdateLayout();

                Grid firstInGroup = dialog.GetVisualDescendants().OfType<Grid>().Single(row => row.Name == "ToolbarCustomizeRow_action2");
                StackPanel list = Assert.IsType<StackPanel>(firstInGroup.Parent);
                ScrollViewer scroll = firstInGroup.GetVisualAncestors().OfType<ScrollViewer>().First();
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                Assert.Single(dialog.GetVisualDescendants().OfType<Border>(), border => border.Name == DialogFrame.HeaderName);
                Assert.DoesNotContain(scroll.GetVisualDescendants().OfType<Border>(), border => border.Name == DialogFrame.HeaderName);

                Border divider = Assert.IsType<Border>(list.Children[2]);
                Control next = list.Children[4];
                Button up = firstInGroup.Children.OfType<Button>().Single(button => WorkspaceIcons.KeyOf(button.Content) == WorkspaceIcons.ChevronUp);
                Button down = firstInGroup.Children.OfType<Button>().Single(button => WorkspaceIcons.KeyOf(button.Content) == WorkspaceIcons.ChevronDown);
                Assert.False(up.IsEnabled);
                Assert.True(down.IsEnabled);

                down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.Same(divider, list.Children[2]);
                Assert.Same(next, list.Children[3]);
                Assert.Same(firstInGroup, list.Children[4]);
                Assert.True(up.IsEnabled);
            }
            finally { dialog.Close(); }
        });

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
