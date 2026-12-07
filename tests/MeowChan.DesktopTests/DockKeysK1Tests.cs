using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>K1 (Dock-Konzept 1.2.0): macOS Ctrl+1..9 tag suggestions inside the tag field, yielding defaults for the
/// four previously unbound tagging commands, and the new "Copy tags from previous media" catalog command.</summary>
[Collection("Localization")]
public sealed class DockKeysK1Tests : IDisposable
{
    public DockKeysK1Tests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    public static IEnumerable<object[]> Platforms() =>
        Enum.GetValues<ShortcutPlatform>().Select(platform => new object[] { platform });

    private static readonly (string Id, string DefaultDisplay, string MacDisplay, string SameContextOwner)[] NewK1Defaults =
    {
        ("tagging.start", "Ctrl+P", "⌘P", "tagging.clear"),
        ("tagging.mark-open", "O", "O", "tagging.clear"),
        ("tagging.tag-together", "Ctrl+Shift+T", "⇧⌘T", "tagging.clear"),
        ("media.next-untagged", "Ctrl+N", "⌘N", "media.folders"),
        (QuickTagCommands.CopyPrevious, "Ctrl+Shift+V", "⇧⌘V", "gallery.layout-menu"),
    };

    private static KeyEventArgs Press(ShortcutGesture gesture, ShortcutPlatform platform)
    {
        KeyGesture key = gesture.Resolve(platform);
        return new KeyEventArgs { Key = key.Key, KeyModifiers = key.KeyModifiers };
    }

    [Theory, MemberData(nameof(Platforms))]
    public void DefaultsRevision38AndAllK1DefaultsAreValidConflictFreeAndYielding(ShortcutPlatform platform)
    {
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 38);
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(null, platform);
        Assert.Empty(bindings.Issues);

        foreach ((string id, string standard, string mac, _) in NewK1Defaults)
        {
            CommandDefinition command = CommandCatalog.Get(id);
            Assert.True(command.IsImplemented, id);
            Assert.Equal(platform == ShortcutPlatform.MacOS ? mac : standard, bindings.Display(id));
            Assert.Contains(id, EffectiveShortcutBindings.YieldingDefaultCommandIds);
            Assert.True(EffectiveShortcutBindings.YieldsOn(id, platform), id);
            foreach (ShortcutGesture gesture in bindings.For(id))
            {
                Assert.Null(EffectiveShortcutBindings.InvalidReason(gesture, platform));
                if (platform == ShortcutPlatform.MacOS)
                {
                    KeyGesture resolved = gesture.Resolve(platform);
                    Assert.False(EffectiveShortcutBindings.IsMacSystemKey(resolved.Key, resolved.KeyModifiers), id);
                }
            }
        }

        for (int number = 1; number <= QuickTagCommands.SuggestionCount; number++)
        {
            string id = QuickTagCommands.Suggestion(number);
            Assert.Equal(platform == ShortcutPlatform.MacOS ? $"⌃{number} / ⌥{number}" : "Alt+" + number, bindings.Display(id));
            Assert.Contains(id, EffectiveShortcutBindings.YieldingDefaultCommandIds);
            Assert.True(EffectiveShortcutBindings.YieldsOn(id, platform), id);
            foreach (ShortcutGesture gesture in bindings.For(id))
            {
                Assert.Null(EffectiveShortcutBindings.InvalidReason(gesture, platform));
                if (platform == ShortcutPlatform.MacOS)
                {
                    KeyGesture resolved = gesture.Resolve(platform);
                    Assert.False(EffectiveShortcutBindings.IsMacSystemKey(resolved.Key, resolved.KeyModifiers), id);
                }
            }
        }
    }

    [Fact]
    public void MacSuggestionsWorkInsideTheTagFieldWithControlDigitsWhileOptionDigitsStayTextInput()
    {
        Assert.Equal(KeyModifiers.Control, QuickTagKeys.ChooseModifier(ShortcutPlatform.MacOS));
        Assert.Equal(KeyModifiers.Alt, QuickTagKeys.ChooseModifier(ShortcutPlatform.Linux));
        Assert.Equal(KeyModifiers.Alt, QuickTagKeys.ChooseModifier(ShortcutPlatform.Windows));

        EffectiveShortcutBindings mac = EffectiveShortcutBindings.Build(null, ShortcutPlatform.MacOS);
        for (int number = 1; number <= QuickTagCommands.SuggestionCount; number++)
        {
            Key digit = Key.D0 + number;
            QuickTagKeyRoute expected = new(QuickTagKeyAction.ToggleSuggestion, number - 1);

            KeyEventArgs ctrlPress = new() { Key = digit, KeyModifiers = KeyModifiers.Control };
            Assert.False(QuickTagKeys.FieldOwnsCharacter(ctrlPress, ShortcutPlatform.MacOS));
            foreach (QuickTagFocus focus in Enum.GetValues<QuickTagFocus>())
            {
                Assert.Equal(expected, QuickTagKeys.Route(ctrlPress, focus, listOpen: false, fieldEmpty: true, navigation: true, mac));
                Assert.Equal(expected, QuickTagKeys.Route(ctrlPress, focus, listOpen: false, fieldEmpty: false, navigation: false, mac));
            }

            foreach (KeyModifiers optionMods in new[] { KeyModifiers.Alt, KeyModifiers.Alt | KeyModifiers.Shift })
            {
                KeyEventArgs optionPress = new() { Key = digit, KeyModifiers = optionMods };
                Assert.True(QuickTagKeys.FieldOwnsCharacter(optionPress, ShortcutPlatform.MacOS));
                Assert.Equal(QuickTagKeyRoute.None, QuickTagKeys.Route(optionPress, QuickTagFocus.Field, listOpen: false, fieldEmpty: true, navigation: true, mac));
            }
        }
    }

    [Theory, MemberData(nameof(Platforms))]
    public void EveryK1DefaultYieldsToASavedBindingWithoutBlockingAndPreservesExplicitBindings(ShortcutPlatform platform)
    {
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(null, platform);
        foreach ((string id, _, _, string owner) in NewK1Defaults.Append((QuickTagCommands.Suggestion(1), "Alt+1", "⌃1", "gallery.layout-menu")))
        {
            ShortcutGesture gesture = QuickTagCommands.IsSuggestion(id) ? defaults.For(id)[0] : Assert.Single(defaults.For(id));
            ShortcutBindingsSection section = new ShortcutBindingsSection().Set(owner, [gesture]);
            string before = section.Raw.GetRawText();

            EffectiveShortcutBindings upgraded = EffectiveShortcutBindings.Build(section, platform);
            Assert.DoesNotContain(upgraded.Issues, issue => issue.BlocksSave);
            Assert.Contains(upgraded.Issues, issue => issue.CommandId == id && issue.OtherCommandId == owner
                && issue.Reason?.Code == "defaultYields" && !issue.BlocksSave);
            Assert.True(upgraded.Matches(Press(gesture, platform), owner), owner);
            string ownerContext = EffectiveShortcutBindings.ExecutionContexts(owner)[0];
            Assert.False(upgraded.Matches(Press(gesture, platform), id, ownerContext), id);
            Assert.Equal(before, section.Raw.GetRawText());

            ShortcutGesture custom = ShortcutGesture.Parse("Alt+F9");
            EffectiveShortcutBindings own = EffectiveShortcutBindings.Build(new ShortcutBindingsSection().Set(id, [custom]), platform);
            Assert.Empty(own.Issues);
            Assert.True(own.Matches(Press(custom, platform), id), id);

            EffectiveShortcutBindings cleared = EffectiveShortcutBindings.Build(new ShortcutBindingsSection().Set(id, []), platform);
            Assert.Empty(cleared.Issues);
            Assert.Empty(cleared.For(id));
        }
    }

    [Theory, MemberData(nameof(Platforms))]
    public void SingleKeySwitchTurnsOffMarkOpenWhileAllK1ChordsStayActive(ShortcutPlatform platform)
    {
        EffectiveShortcutBindings off = EffectiveShortcutBindings.Build(new ShortcutBindingsSection().WithSingleKeyShortcuts(false), platform);
        Assert.Empty(off.Issues);
        Assert.Empty(off.For("tagging.mark-open"));
        foreach (string id in new[] { "tagging.start", "tagging.tag-together", "media.next-untagged", QuickTagCommands.CopyPrevious }
            .Concat(Enumerable.Range(1, QuickTagCommands.SuggestionCount).Select(QuickTagCommands.Suggestion)))
            Assert.NotEmpty(off.For(id));
    }

    [Theory, MemberData(nameof(Platforms))]
    public void TagTogetherSharesItsSemanticFamilyWithMediaTagsEditWithoutCompeting(ShortcutPlatform platform)
    {
        Assert.True(ShortcutMeaning.Same("media.tags.edit", "tagging.tag-together"));
        Assert.False(ShortcutMeaning.Compete("media.tags.edit", "tagging.tag-together"));
        Assert.False(EffectiveShortcutBindings.ContextsOverlap("media.tags.edit", "tagging.tag-together"));
        Assert.False(EffectiveShortcutBindings.ContextsOverlap("booru.tabs.reopen", "tagging.tag-together"));

        ShortcutDraftSession draft = new();
        ShortcutAddResult result = draft.TryAdd("tagging.tag-together", ShortcutGesture.Parse("Primary+Shift+T"),
            takeOver: true, replace: true, platform: platform);
        Assert.Equal(ShortcutAddResult.Applied, result);
        Assert.NotEmpty(draft.Snapshot(platform).For("media.tags.edit"));
        Assert.NotEmpty(draft.Snapshot(platform).For("tagging.tag-together"));
    }

    [Theory, MemberData(nameof(Platforms))]
    public void K1DefaultsDoNotCollideWithDeletionMarkOrPlannedDockShortcuts(ShortcutPlatform platform)
    {
        EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(null, platform);
        string[] reserved =
        {
            "X", "Shift+X",
            "F6", "Shift+F6", "F7", "F8", "Primary+B", "Primary+Shift+B",
            "Control+Primary+L", "Control+Primary+R", "Control+Primary+B", "Control+Primary+T",
        };
        ShortcutGesture[] reservedGestures = reserved
            .Select(ShortcutGesture.Parse)
            .Where(gesture => EffectiveShortcutBindings.InvalidReason(gesture, platform) == null)
            .ToArray();
        string[] k1Ids = NewK1Defaults.Select(entry => entry.Id)
            .Concat(Enumerable.Range(1, QuickTagCommands.SuggestionCount).Select(QuickTagCommands.Suggestion))
            .ToArray();

        foreach (string id in k1Ids)
            foreach (ShortcutGesture gesture in bindings.For(id))
                foreach (ShortcutGesture other in reservedGestures)
                    Assert.False(EffectiveShortcutBindings.Equivalent(gesture, other, platform),
                        $"{id} ({gesture.Display(platform)}) collides with reserved {other.Display(platform)} on {platform}");
    }

    [Fact]
    public void CopyPreviousIsWiredAcrossCatalogSurfacePanelMetricsAndAllTwelveLanguages()
    {
        CommandDefinition command = CommandCatalog.Get(QuickTagCommands.CopyPrevious);
        Assert.Equal("tags.quick.copy-previous", command.Id);
        Assert.Equal("command.tags.quick.copy-previous", command.LabelKey);
        Assert.Equal("copy", command.Icon);
        Assert.Equal("Primary+Shift+V", command.Shortcut);
        Assert.Equal(CommandScope.Gallery, command.Scope);
        Assert.Equal(new[] { "gallery" }, command.ExecutionContexts);
        Assert.Equal(ShortcutGroups.TagPanel, ShortcutGroups.Primary(command));
        Assert.Contains(QuickTagCommands.CopyPrevious, QuickTagCommands.All);
        Assert.Contains(QuickTagCommands.CopyPrevious, QuickTagCommands.WiredIds);
        Assert.DoesNotContain(QuickTagCommands.CopyPrevious, QuickTagCommands.AwaitingHandler);
        Assert.Contains(QuickTagCommands.CopyPrevious, GalleryTagPanelCommands.Handled);
        Assert.Equal(new QuickTagKeyRoute(QuickTagKeyAction.CopyPrevious), GalleryTagPanelCommands.RouteOf(QuickTagCommands.CopyPrevious));

        using QuickTagSession session = new(new GalleryTagUnavailableTarget(null));
        using QuickTagSurface surface = new(session, platform: ShortcutPlatform.Linux);
        Assert.False(surface.Execute(new QuickTagKeyRoute(QuickTagKeyAction.CopyPrevious)));
        int calls = 0;
        surface.CopyPreviousRequested += () => calls++;
        Assert.True(surface.Execute(new QuickTagKeyRoute(QuickTagKeyAction.CopyPrevious)));
        Assert.Equal(1, calls);
        surface.Dispose();
        Assert.False(surface.Execute(new QuickTagKeyRoute(QuickTagKeyAction.CopyPrevious)));

        string english = BuiltInCatalog.English[command.LabelKey];
        string german = BuiltInCatalog.German[command.LabelKey];
        Assert.Equal(command.LabelEn, english);
        Assert.Equal(command.LabelDe, german);
        Assert.NotEqual(english, german);
        Assert.DoesNotContain("{", english);
        Assert.DoesNotContain("{", german);

        string packs = Path.Combine(RepoRoot(), "Desktop", "Localization", "Packs");
        foreach (string code in new[] { "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(packs, code + ".json")));
            JsonElement strings = document.RootElement.GetProperty("strings");
            Assert.True(strings.TryGetProperty(command.LabelKey, out JsonElement value), code + " lacks " + command.LabelKey);
            string text = value.GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(text), code);
            Assert.NotEqual(english, text);
            Assert.DoesNotContain("{", text);
        }

        string transfer = File.ReadAllText(Path.Combine(RepoRoot(), "Desktop", "GalleryViewer.FocusTagTransfer.cs"));
        Assert.Contains("ColumnSpacing = WorkspaceMetrics.Space8", transfer, StringComparison.Ordinal);
        Assert.Contains("""Name = "GalleryFocusCopyPreviousTags", Classes = { "gallery-toolbar-action" }""", transfer, StringComparison.Ordinal);
        string styles = File.ReadAllText(Path.Combine(RepoRoot(), "Desktop", "WorkspaceStyles.axaml"));
        Assert.Matches("""(?s)<Style Selector="Button.gallery-toolbar-action, ToggleButton.gallery-toolbar-action">(?:(?!</Style>).)*<Setter Property="MinHeight" Value="\{DynamicResource Workspace.Size.Input\}" />""", styles);
        Assert.DoesNotContain("ColumnSpacing = 8", transfer, StringComparison.Ordinal);
        Assert.DoesNotContain("MinHeight = 32", transfer, StringComparison.Ordinal);
        Assert.Contains("CommandBindings.ApplyLabeled(_copyPreviousTags, QuickTagCommands.CopyPrevious", transfer, StringComparison.Ordinal);

        string panel = File.ReadAllText(Path.Combine(RepoRoot(), "Desktop", "GalleryViewer.TagPanel.cs"));
        Assert.Contains("surface.CopyPreviousRequested += OnTagCopyPreviousRequested;", panel, StringComparison.Ordinal);
        Assert.Contains("surface.CopyPreviousRequested -= OnTagCopyPreviousRequested;", panel, StringComparison.Ordinal);
    }

    private static string RepoRoot([CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", ".."));
}
