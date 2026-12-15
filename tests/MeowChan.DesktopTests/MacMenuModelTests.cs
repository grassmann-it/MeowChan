using Avalonia.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>The macOS menu bar model: generated from the catalog and the main-page order, no single-key gestures, one entry per context-dependent gesture.</summary>
[Collection("Localization")]
public sealed class MacMenuModelTests
{
    // Shortcut display strings are localized; the language is process-global, so run serially with the other language tests, in English.
    public MacMenuModelTests() => Texts.SetLanguage("en");

    private static readonly string[] Direct = { "navigation.about", "about.whats-new", "app.quit", "navigation.continue-reading", "workspace.view-cycle",
        "updates.check", "profile.new", "profile.switch", "profile.open-folder", "help.user-guide" };
    private static readonly EffectiveShortcutBindings Mac = EffectiveShortcutBindings.Build(null, ShortcutPlatform.MacOS);

    private static IEnumerable<MacMenuNode> Entries(IEnumerable<MacMenuNode> nodes) => nodes.SelectMany(node =>
        node.Kind == MacMenuKind.Submenu ? Entries(node.Items!) : node.Kind == MacMenuKind.Command ? new[] { node } : Array.Empty<MacMenuNode>());

    private static IEnumerable<MacMenuNode> AllEntries() => Entries(MacMenuModel.Build().SelectMany(menu => menu.Items));

    [Fact]
    public void SourceMenuCannotSendTheExternalOpenGestureIntoTheGallery() =>
        RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
        {
            MacMenuNode source = AllEntries().Single(node => node.CommandId == "location.open-source");
            Assert.True(window.CanRunMacMenuNode(source));
            await page.OpenSelectedAsync();
            Assert.False(window.CanRunMacMenuNode(source));
            Assert.Equal("⇧⌘O", Mac.For("media.open-external").Single().Display(ShortcutPlatform.MacOS));
            RateAndTagWindowFixture.Escape(window);
            Assert.True(window.CanRunMacMenuNode(source));
        });

    [Fact]
    public void TheBarHasTheSevenMenusInTheMacOrder()
    {
        Assert.Equal(new[] { "app", "file", "edit", "view", "go", "window", "help" }, MacMenuModel.Build().Select(menu => menu.Id));
        Assert.Null(MacMenuModel.Build()[0].TitleKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullscreenMenuCommandWorksWithoutAMenuGesture(bool keepF11) =>
        RateAndTagWindowFixture.RunMediaPage((window, _) =>
        {
            ShortcutBindingsSection previous = ShortcutService.CurrentSection;
            try
            {
                const string id = "window.fullscreen";
                ShortcutBindingsSection bindings = new ShortcutBindingsSection().Set(id,
                    keepF11 ? [ShortcutGesture.Parse("F11")] : []);
                ShortcutService.Publish(bindings);
                MacMenuNode node = Assert.Single(AllEntries(), entry => entry.CommandId == id);
                Assert.Null(MacMenuModel.Gesture(ShortcutService.Current, node));

                Assert.Equal(WindowState.Normal, window.WindowState);
                window.RunMacMenuNode(node);
                Assert.Equal(WindowState.FullScreen, window.WindowState);
                window.RunMacMenuNode(node);
                Assert.Equal(WindowState.Normal, window.WindowState);
            }
            finally { ShortcutService.Publish(previous); }
            return Task.CompletedTask;
        });

    [Fact]
    public void ProfilesAndUpdateCheckAreReachableWithoutAddingMacKeyEquivalents()
    {
        var app = MacMenuModel.Build().Single(menu => menu.Id == "app").Items;
        var profile = Assert.Single(app, node => node.TitleKey == "profile.menu");
        Assert.Equal("folder", CommandCatalog.Get(profile.IconCommandId!).Icon);
        var edit = MacMenuModel.Build().Single(menu => menu.Id == "edit").Items;
        var find = Assert.Single(edit, node => node.TitleKey == "macmenu.find");
        Assert.Equal("search", CommandCatalog.Get(find.IconCommandId!).Icon);
        Assert.Equal(new[] { "profile.new", "profile.switch", "profile.open-folder" }, Entries(profile.Items!).Select(node => node.CommandId));
        Assert.All(Entries(profile.Items!).Append(Assert.Single(app, node => node.CommandId == "updates.check")),
            node => Assert.Null(MacMenuModel.Gesture(Mac, node)));
    }

    [Fact]
    public void EveryReferencedCommandExistsAndIsImplemented()
    {
        foreach (string id in MacMenuModel.CommandIds())
        {
            Assert.True(CommandCatalog.TryGet(id, out var command), id);
            Assert.True(command!.IsImplemented, id);
        }
    }

    [Fact]
    public void TheViewMenuListsTheMainPagesInFooterOrderWithTheirDigits()
    {
        var view = MacMenuModel.Build().Single(menu => menu.Id == "view").Items;
        // Every main page has a digit (F1: the visible footer buttons from the left, then the hidden ones), so all eight stand in the menu in base order.
        Assert.Equal(MainPageOrder.CommandIds, view.Take(MainPageOrder.CommandIds.Count).Select(node => node.CommandId!));
        Assert.Equal("window.fullscreen", view[^1].CommandId);
        var digits = view.Take(MainPageOrder.CommandIds.Count).Select(node => MacMenuModel.Shortcut(Mac, node)).ToArray();
        // The default digits follow the footer order.
        // Revision 15: each page also shows its fixed letter (⇧⌘ + letter) behind the digit.
        Assert.Equal(new[] { "⌘1 / ⇧⌘D", "⌘2 / ⇧⌘A", "⌘3 / ⇧⌘E", "⌘4 / ⇧⌘K", "⌘5 / ⇧⌘B", "⌘6 / ⇧⌘U", "⌘7 / ⇧⌘X", "⌘8 / ⇧⌘S" }, digits);
        Assert.DoesNotContain(AllEntries(), node => node.Commands.Contains("navigation.plugins"));
    }

    [Fact]
    public void NoEntryAdvertisesAKeyWithoutCommandControlOrOption()
    {
        foreach (var platform in new[] { ShortcutPlatform.MacOS, ShortcutPlatform.Linux, ShortcutPlatform.Windows })
        {
            var bindings = EffectiveShortcutBindings.Build(null, platform);
            foreach (var node in AllEntries())
                foreach (string id in node.Commands)
                    Assert.All(bindings.For(id).Where(MacMenuModel.IsMenuGesture),
                        gesture => Assert.NotEmpty(gesture.Modifiers.Where(modifier => modifier != "Shift")));
            Assert.All(AllEntries(), node => Assert.DoesNotMatch(@"(^| / )(F\d+|Delete|Space|[A-Z])( \(Fn\))?($| / )", MacMenuModel.Shortcut(bindings, node) ?? ""));
        }
    }

    [Fact]
    public void EveryEntryHasAGestureOnMacExceptTheDirectOnes()
    {
        foreach (var node in AllEntries())
        {
            if (Direct.Contains(node.CommandId)) continue;
            Assert.NotNull(MacMenuModel.Gesture(Mac, node));
            Assert.False(string.IsNullOrEmpty(MacMenuModel.Shortcut(Mac, node)), node.CommandId);
        }
    }

    [Theory]
    [InlineData("input.focus-search", "⌘F")]
    [InlineData("reader.find-next", "⌘G")]
    [InlineData("reader.find-previous", "⇧⌘G")]
    [InlineData("media.return", "⌘←")]
    [InlineData("archive.previous-page", "⌥⌘← / ⌥⇞")]
    [InlineData("archive.next-page", "⌥⌘→ / ⌥⇟")]
    [InlineData("window.minimize", "⌘M")]
    [InlineData("window.close", "⌘W")]
    [InlineData("viewer.shortcut-help", "⌘?")]
    [InlineData("window.fullscreen", "⌃⌘F")]
    [InlineData("navigation.settings", "⌘,")]
    public void MacShortcutTextOfKeyEntries(string id, string text) =>
        Assert.Equal(text, MacMenuModel.Shortcut(Mac, AllEntries().Single(node => node.CommandId == id)));

    [Fact]
    public void WindowCyclingStaysReservedAndContextMenuHasAnFnFreeShortcut()
    {
        Assert.Equal("⌃⌘K", Mac.For("menu.context-open")[0].Display(ShortcutPlatform.MacOS));
        Assert.Equal("reservedMacSystem", EffectiveShortcutBindings.InvalidIssueReason(
            ShortcutGesture.Parse("Primary+OemTilde"), ShortcutPlatform.MacOS)?.Code);
        Assert.DoesNotContain(Mac.Issues, issue => issue.BlocksSave
            && (issue.CommandId is "window.close" or "menu.context-open" || issue.OtherCommandId is "window.close" or "menu.context-open"));
    }

    [Fact]
    public void PopupMenuUsesLocalizedKeyNamesAndTheOriginalSymbol()
    {
        try
        {
            Texts.SetLanguage("de");
            Assert.Equal("Strg+Umschalt+T", MenuShortcutText.Format(
                new Avalonia.Input.KeyGesture(Avalonia.Input.Key.T, Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift),
                ShortcutPlatform.Linux));
            var item = new Avalonia.Controls.MenuItem();
            ShortcutGesture help = Mac.For("viewer.shortcut-help")[0];
            CommandBindings.SetMenuGesture(item, help, ShortcutPlatform.MacOS);
            Assert.Equal("⌘?", MenuShortcutText.GetText(item));
            Assert.Equal(help.Resolve(ShortcutPlatform.MacOS), item.InputGesture);
        }
        finally { Texts.SetLanguage("en"); }
    }

    [Fact]
    public void AContextDependentGestureIsOneEntryWhoseCommandsShareIt()
    {
        var resolving = AllEntries().Where(node => node.Resolves is { Count: > 1 }).ToArray();
        Assert.Equal(4, resolving.Length);
        foreach (var node in resolving)
        {
            var first = MacMenuModel.Gesture(Mac, node)!;
            foreach (string id in node.Resolves!)
                Assert.Contains(Mac.For(id), gesture => EffectiveShortcutBindings.Equivalent(gesture, first, ShortcutPlatform.MacOS));
        }
        // Each shared gesture appears once in the bar.
        var chords = AllEntries().Select(node => MacMenuModel.Gesture(Mac, node)).OfType<ShortcutGesture>()
            .Select(gesture => gesture.Display(ShortcutPlatform.MacOS)).ToArray();
        Assert.Equal(chords.Length, chords.Distinct().Count());
    }

    [Fact]
    public void TheMenuTitlesAreLocalizedInEveryBuiltInLanguage()
    {
        string[] keys = MacMenuModel.Build().Select(menu => menu.TitleKey).Concat(AllEntries().Select(node => node.TitleKey))
            .Concat(MacMenuModel.Build().SelectMany(menu => menu.Items).Where(node => node.Kind == MacMenuKind.Submenu).Select(node => node.TitleKey))
            .OfType<string>().Distinct().ToArray();
        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.ContainsKey(key), key);
            Assert.True(BuiltInCatalog.German.ContainsKey(key), key);
        }
    }
}
