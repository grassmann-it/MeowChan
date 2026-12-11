using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

public sealed class TaggingShortcutRegistryTests
{
    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void TaggingKeysHaveOneOwnerInTheGalleryTagScope(ShortcutPlatform platform)
    {
        var bindings = EffectiveShortcutBindings.Build(platform: platform);
        Assert.Empty(bindings.Issues);

        string[] changed = Enumerable.Range(1, QuickTagCommands.SuggestionCount).Select(QuickTagCommands.Suggestion)
            .Append(QuickTagCommands.FocusField).Append(TagKeyScope.Skip).ToArray();
        foreach (string id in changed)
        {
            foreach (ShortcutGesture gesture in bindings.For(id))
            {
                if (id == TagKeyScope.Skip && gesture.Resolve(platform).Key == Key.S) continue;
                Assert.Null(EffectiveShortcutBindings.InvalidReason(gesture, platform));
                Assert.True(ShortcutHelp.ActsHere(id, gesture, TagKeyScope.WalkContext, bindings), id);
                Assert.DoesNotContain(CommandCatalog.All, other => other.Id != id
                    && bindings.For(other.Id).Any(key => ShortcutHelp.ActsHere(other.Id, key, TagKeyScope.WalkContext, bindings)
                        && EffectiveShortcutBindings.Equivalent(gesture, key, platform)));
            }
        }
        var altEnter = ShortcutGesture.Parse("Alt+Enter");
        Assert.Contains(bindings.For("thread.details"), gesture => EffectiveShortcutBindings.Equivalent(altEnter, gesture, platform));
        Assert.False(ShortcutHelp.ActsHere("thread.details", altEnter, TagKeyScope.WalkContext, bindings));
        Assert.False(EffectiveShortcutBindings.ContextsOverlap(TagKeyScope.Skip, "thread.details"));
    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void ExistingGalleryAssignmentsWinAndTheSavedSectionSurvives(ShortcutPlatform platform)
    {
        // Revision 47 still saved the post overlay shortcut under the sidebar command's ID.
        const string formerSidebarId = "media.sidebar.autohide";
        const string galleryPostId = "gallery.post-overlay-toggle";
        using JsonDocument document = JsonDocument.Parse("""
            {
              "SchemaVersion": 1,
              "Overrides": {
                "gallery.rotate": { "Mode": "Replace", "Gestures": [{"Key": "Enter", "Modifiers": ["Alt"]}] },
                "gallery.fit": { "Mode": "Replace", "Gestures": [{"Key": "Enter", "Modifiers": []}] },
                "media.sidebar.autohide": { "Mode": "Replace", "Gestures": [{"Key": "F8", "Modifiers": ["Primary", "Shift"]}] },
                "tags.quick.suggestion-1": { "Mode": "Replace", "Gestures": [{"Key": "F3", "Modifiers": ["Shift"]}] },
                "tags.quick.suggestion-2": { "Mode": "Unbound", "Gestures": [] }
              }
            }
            """);
        var section = new ShortcutBindingsSection(document.RootElement);
        string previous = section.Raw.GetRawText();
        var bindings = EffectiveShortcutBindings.Build(section, platform);

        Assert.Equal(48, EffectiveShortcutBindings.DefaultsRevision);
        Assert.Equal(previous, section.Raw.GetRawText());
        Assert.DoesNotContain(bindings.Issues, issue => issue.BlocksSave);
        var enter = new KeyEventArgs { Key = Key.Enter };
        var altEnter = new KeyEventArgs { Key = Key.Enter, KeyModifiers = KeyModifiers.Alt };
        Assert.True(bindings.Matches(altEnter, "gallery.rotate", "gallery"));
        Assert.True(bindings.Matches(enter, "gallery.fit", "gallery"));
        Assert.False(bindings.Matches(altEnter, TagKeyScope.Skip, TagKeyScope.WalkContext));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.S }, TagKeyScope.Skip, TagKeyScope.WalkContext));
        Assert.False(bindings.Matches(enter, QuickTagCommands.FocusField, TagKeyScope.WalkContext));
        Assert.Equal(Key.F3, Assert.Single(bindings.For(QuickTagCommands.Suggestion(1))).Resolve(platform).Key);
        Assert.Empty(bindings.For(QuickTagCommands.Suggestion(2)));
        Assert.Contains(bindings.Issues, issue => issue.CommandId == TagKeyScope.Skip && issue.OtherCommandId == "gallery.rotate");
        Assert.Contains(bindings.Issues, issue => issue.CommandId == QuickTagCommands.FocusField && issue.OtherCommandId == "gallery.fit");

        Assert.Equal(Key.F8, Assert.Single(bindings.For(galleryPostId)).Resolve(platform).Key);
        var migrated = section.Clone();
        Assert.False(migrated.HasOverride(formerSidebarId));
        Assert.True(migrated.HasOverride(galleryPostId));

        var withGalleryOverride = JsonNode.Parse(previous)!.AsObject();
        withGalleryOverride["Overrides"]![galleryPostId] = JsonNode.Parse("""{"Mode":"Unbound","Gestures":[]}""");
        using JsonDocument explicitGallery = JsonDocument.Parse(withGalleryOverride.ToJsonString());
        var explicitBindings = EffectiveShortcutBindings.Build(new ShortcutBindingsSection(explicitGallery.RootElement), platform);
        Assert.DoesNotContain(explicitBindings.Issues, issue => issue.BlocksSave);
        Assert.Empty(explicitBindings.For(galleryPostId));
    }

    [Fact]
    public void TwoExplicitAssignmentsInThePictureScopeAreAConflict()
    {
        ShortcutGesture enter = ShortcutGesture.Parse("Alt+Enter");
        var section = new ShortcutBindingsSection().Set(TagKeyScope.Skip, [enter]).Set("gallery.rotate", [enter]);
        var bindings = EffectiveShortcutBindings.Build(section, ShortcutPlatform.Linux);
        Assert.Contains(bindings.Issues, issue => issue.BlocksSave
            && new[] { issue.CommandId, issue.OtherCommandId }.ToHashSet().SetEquals([TagKeyScope.Skip, "gallery.rotate"]));
        Assert.Empty(bindings.For(TagKeyScope.Skip));
        Assert.Empty(bindings.For("gallery.rotate"));
    }

    [Fact]
    public void MacOptionIsAnAdditionalPictureBindingAndYieldsToSavedAssignments()
    {
        const ShortcutPlatform platform = ShortcutPlatform.MacOS;
        var defaults = EffectiveShortcutBindings.Build(platform: platform);
        for (int number = 1; number <= QuickTagCommands.SuggestionCount; number++)
        {
            string id = QuickTagCommands.Suggestion(number);
            var (control, option) = (defaults.For(id)[0].Resolve(platform), defaults.For(id)[1].Resolve(platform));
            Assert.Equal(Key.D0 + number, control.Key);
            Assert.Equal(control.Key, option.Key);
            Assert.Equal(KeyModifiers.Control, control.KeyModifiers);
            Assert.Equal(KeyModifiers.Alt, option.KeyModifiers);
            Assert.False(EffectiveShortcutBindings.IsMacSystemKey(control.Key, control.KeyModifiers));
            Assert.False(EffectiveShortcutBindings.IsMacSystemKey(option.Key, option.KeyModifiers));
            KeyEventArgs press = new() { Key = option.Key, KeyModifiers = option.KeyModifiers };
            var route = TagKeyScope.Classify(true, TagKeyLayer.Picture, true, false, false, press, defaults);
            Assert.Equal(new QuickTagKeyRoute(QuickTagKeyAction.ToggleSuggestion, number - 1), route.Route);
            Assert.Equal(TagKeyAction.Text, TagKeyScope.Classify(true, TagKeyLayer.Field, true, false, false, press, defaults).Action);
            Assert.Equal(TagKeyAction.Surface, TagKeyScope.Classify(true, TagKeyLayer.Strip, true, false, false, press, defaults).Action);
        }
        var saved = new ShortcutBindingsSection().Set("gallery.rotate", [ShortcutGesture.Parse("Alt+4")]);
        var upgraded = EffectiveShortcutBindings.Build(saved, platform);
        var opt4 = new KeyEventArgs { Key = Key.D4, KeyModifiers = KeyModifiers.Alt };
        Assert.True(upgraded.Matches(opt4, "gallery.rotate", "gallery"));
        Assert.False(upgraded.Matches(opt4, QuickTagCommands.Suggestion(4), "gallery"));
        Assert.True(upgraded.Matches(new KeyEventArgs { Key = Key.D4, KeyModifiers = KeyModifiers.Control },
            QuickTagCommands.Suggestion(4), "gallery"));
        Assert.DoesNotContain(upgraded.Issues, issue => issue.BlocksSave);
    }

    [Fact]
    public void TheHelpUsesEffectiveChordsAndOmitsPictureOnlyMacGesturesFromWriting()
    {
        var bindings = EffectiveShortcutBindings.Build(new ShortcutBindingsSection()
            .Set(QuickTagCommands.FocusField, [ShortcutGesture.Parse("F3")]), ShortcutPlatform.MacOS);
        var (writing, picture, platformNote) = ShortcutHelp.TaggingLayers(bindings, walk: true);

        Assert.Contains(writing, line => line.Contains("⌃1–9", StringComparison.Ordinal));
        Assert.DoesNotContain(writing, line => line.Contains("⌥1–9", StringComparison.Ordinal));
        Assert.Contains(picture, line => line.Contains("⌥1–9", StringComparison.Ordinal));
        Assert.Contains(picture, line => line.Contains("F3", StringComparison.Ordinal));
        Assert.Contains(writing, line => line.Contains("⌥↩", StringComparison.Ordinal));
        Assert.False(string.IsNullOrEmpty(platformNote));
    }
}
