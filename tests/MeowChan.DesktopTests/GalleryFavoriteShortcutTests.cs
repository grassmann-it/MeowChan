using Avalonia.Input;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GalleryFavoriteShortcutTests : IDisposable
{
    private readonly string _previousLanguage = Texts.Language;

    public void Dispose() => Texts.SetLanguage(_previousLanguage);

    [Theory]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void FavoriteDefaultsAreImplementedEverywhereAMediumIsShownAndConflictFree(ShortcutPlatform platform)
    {
        var add = CommandCatalog.Get("favorites.add");
        var remove = CommandCatalog.Get("favorites.remove");
        Assert.True(add.IsImplemented);
        Assert.True(remove.IsImplemented);
        // Revision 20 (Tom's decision of 15.11.2026): the same keys in the reader, the archive's media, the Media page and the gallery.
        CommandScope everywhere = CommandScope.Reader | CommandScope.Media | CommandScope.Archive | CommandScope.Gallery;
        Assert.Equal(everywhere, add.Scope);
        Assert.Equal(everywhere, remove.Scope);
        Assert.Equal(everywhere, CommandCatalog.Get("favorites.toggle").Scope);
        string[] contexts = { "archive", "gallery", "media", "reader", "tagging" };
        Assert.Equal(contexts, add.ExecutionContexts.Order(StringComparer.Ordinal));
        Assert.Equal(contexts, remove.ExecutionContexts.Order(StringComparer.Ordinal));

        var bindings = EffectiveShortcutBindings.Build(new(), platform);
        Assert.Empty(bindings.Issues);
        // M adds, U removes, F switches fullscreen; B (revision 13's "add") went in revision 21 (Tom's decision #132); mute moved to Shift+M.
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.M }, "favorites.add"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.B }, "favorites.add"));
        Assert.Equal(new[] { "M" }, bindings.For("favorites.add").Select(gesture => gesture.Key).ToArray());
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.M }, "video.mute"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.M, KeyModifiers = KeyModifiers.Shift }, "video.mute"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.M, KeyModifiers = KeyModifiers.Shift }, "favorites.add"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.U }, "favorites.remove"));
        var f = new KeyEventArgs { Key = Key.F };
        Assert.False(bindings.Matches(f, "favorites.toggle", "gallery"));
        Assert.True(bindings.Matches(f, "window.fullscreen", "gallery"));
        foreach (string context in new[] { "reader", "media", "archive", "tagging" })
        {
            Assert.False(bindings.Matches(f, "favorites.toggle", context), context);
            Assert.True(bindings.Matches(f, "window.fullscreen", context), context);
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.M }, "favorites.add", context), context);
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.U }, "favorites.remove", context), context);
        }
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.M }, "favorites.toggle"));
    }

    [Theory]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void Revision50To51MigratesOnlyDefaultsAndRespectsSavedGalleryKeys(ShortcutPlatform platform)
    {
        // Revision 50 stored overrides only. An unrelated edit leaves both defaults eligible.
        var profile = new ShortcutBindingsSection().Set("gallery.fit-width", [ShortcutGesture.Parse("Shift+F8")]);
        var f = new KeyEventArgs { Key = Key.F };
        var g = new KeyEventArgs { Key = Key.G };
        EffectiveShortcutBindings Load(ShortcutBindingsSection section)
        {
            string before = section.Raw.GetRawText();
            var result = EffectiveShortcutBindings.Build(section, platform);
            Assert.Equal(before, section.Raw.GetRawText());
            Assert.DoesNotContain(result.Issues, issue => issue.BlocksSave);
            Assert.True(result.Matches(new KeyEventArgs { Key = Key.F8, KeyModifiers = KeyModifiers.Shift }, "gallery.fit-width", "gallery"));
            return result;
        }

        Assert.True(EffectiveShortcutBindings.YieldsOn("window.fullscreen", platform));
        var migrated = Load(profile);
        Assert.True(migrated.Matches(f, "window.fullscreen", "gallery"));
        Assert.False(migrated.Matches(f, "favorites.toggle", "gallery"));
        Assert.True(migrated.Matches(f, "window.fullscreen", "reader"));

        var frozen = Load(profile.Set("favorites.toggle", [ShortcutGesture.Parse("F"), ShortcutGesture.Parse("G")]));
        foreach (string context in new[] { "gallery", "media", "reader", "archive", "tagging" })
        {
            Assert.True(frozen.Matches(f, "favorites.toggle", context));
            Assert.False(frozen.Matches(f, "window.fullscreen", context));
        }
        Assert.True(frozen.Matches(g, "favorites.toggle", "gallery"));
        Assert.False(frozen.Matches(f, "window.fullscreen", "gallery"));
        Assert.Contains(frozen.Issues, issue => issue.CommandId == "window.fullscreen"
            && issue.OtherCommandId == "favorites.toggle" && issue.Reason?.Code == "defaultYields");

        var custom = Load(profile.Set("favorites.toggle", [ShortcutGesture.Parse("G")]));
        Assert.True(custom.Matches(g, "favorites.toggle", "gallery"));
        Assert.True(custom.Matches(f, "window.fullscreen", "gallery"));
        var taken = Load(profile.Set("gallery.close", [ShortcutGesture.Parse("F")]));
        Assert.True(taken.Matches(f, "gallery.close", "gallery"));
        Assert.False(taken.Matches(f, "window.fullscreen", "gallery"));
        Assert.True(taken.Matches(f, "window.fullscreen", "reader"));

        var walk = Load(profile.Set(TagKeyScope.Skip, [ShortcutGesture.Parse("F")]));
        Assert.True(walk.Matches(f, TagKeyScope.Skip, TagKeyScope.WalkContext));
        Assert.False(walk.Matches(f, "window.fullscreen", "gallery"));
        var remapped = Load(profile.Set("window.fullscreen", [ShortcutGesture.Parse("G")]));
        Assert.True(remapped.Matches(g, "window.fullscreen", "gallery"));
        Assert.False(remapped.Matches(f, "window.fullscreen", "gallery"));
        Assert.Empty(Load(profile.Set("window.fullscreen", [])).For("window.fullscreen", "gallery"));
        Assert.Empty(Load(profile.Set("favorites.toggle", [])).For("favorites.toggle"));
    }

    [Theory]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void NewFavoriteDefaultsYieldToSavedExplicitGalleryBindings(ShortcutPlatform platform)
    {
        var section = new ShortcutBindingsSection()
            .Set("gallery.context-toggle", [ShortcutGesture.Parse("M")])
            .Set("gallery.slideshow-toggle", [ShortcutGesture.Parse("B")])
            .Set("gallery.close", [ShortcutGesture.Parse("U")]);
        string before = section.Raw.GetRawText();
        var bindings = EffectiveShortcutBindings.Build(section, platform);

        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.M }, "gallery.context-toggle"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.B }, "gallery.slideshow-toggle"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.U }, "gallery.close"));
        // The saved bindings are gallery commands: the favourite keys give way in the gallery only (Opus review 15.11.) and stay in the other three.
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.M }, "favorites.add", "gallery"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.U }, "favorites.remove", "gallery"));
        foreach (string context in new[] { "archive", "media", "reader" })
        {
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.M }, "favorites.add", context), context);
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.U }, "favorites.remove", context), context);
        }
        // B is no favourite key since revision 21: the saved slideshow key has nothing to give way for, anywhere.
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.B }, "favorites.add", "gallery"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.B }, "favorites.add", "reader"));
        Assert.DoesNotContain(bindings.Issues, issue => issue.BlocksSave);
        Assert.Contains(bindings.Issues, issue => issue.CommandId == "favorites.add"
            && issue.OtherCommandId == "gallery.context-toggle" && !issue.BlocksSave);
        Assert.Contains(bindings.Issues, issue => issue.CommandId == "favorites.remove"
            && issue.OtherCommandId == "gallery.close" && !issue.BlocksSave);
        Assert.Equal(before, section.Raw.GetRawText());
    }

    [Fact]
    public void NewAddDefaultAlsoYieldsToASavedFavoriteToggleOverride()
    {
        // The key of "Add favorite" (M; B went in revision 21) steps aside for a toggle the person saved on it.
        var section = new ShortcutBindingsSection()
            .Set("favorites.toggle", [ShortcutGesture.Parse("B"), ShortcutGesture.Parse("M")]);
        var bindings = EffectiveShortcutBindings.Build(section, ShortcutPlatform.Linux);

        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.B }, "favorites.toggle"));
        Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.M }, "favorites.toggle"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.F }, "favorites.toggle"));
        Assert.Empty(bindings.For("favorites.add"));
        Assert.Contains(bindings.Issues, issue => issue.CommandId == "favorites.add"
            && issue.OtherCommandId == "favorites.toggle" && !issue.BlocksSave);
        Assert.DoesNotContain(bindings.Issues, issue => issue.BlocksSave);
    }

    [Theory]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void ExplicitFavoriteConflictsStillRejectBothActionsSymmetrically(ShortcutPlatform platform)
    {
        var addSection = new ShortcutBindingsSection()
            .Set("favorites.add", [ShortcutGesture.Parse("M")])
            .Set("gallery.context-toggle", [ShortcutGesture.Parse("M")]);
        var addBindings = EffectiveShortcutBindings.Build(addSection, platform);
        Assert.Empty(addBindings.For("favorites.add"));
        Assert.Empty(addBindings.For("gallery.context-toggle"));
        // (The mute default on M also steps aside for the saved bindings; that informational issue does not block anything.)
        Assert.True(IsSymmetricConflict(Assert.Single(addBindings.Issues, issue => issue.BlocksSave),
            "favorites.add", "gallery.context-toggle"));

        var removeSection = new ShortcutBindingsSection()
            .Set("favorites.remove", [ShortcutGesture.Parse("U")])
            .Set("gallery.close", [ShortcutGesture.Parse("U")]);
        var removeBindings = EffectiveShortcutBindings.Build(removeSection, platform);
        Assert.Empty(removeBindings.For("favorites.remove"));
        Assert.Empty(removeBindings.For("gallery.close"));
        Assert.True(IsSymmetricConflict(Assert.Single(removeBindings.Issues),
            "favorites.remove", "gallery.close"));
    }

    [Fact]
    public void FavoriteCommandsSupportRemapUnbindAndSavedToggleOverrides()
    {
        var section = new ShortcutBindingsSection()
            .Set("favorites.add", [ShortcutGesture.Parse("Control+Shift+F9")])
            .Set("favorites.remove", [])
            .Set("favorites.toggle", [ShortcutGesture.Parse("Primary+Shift+F8")]);
        var bindings = EffectiveShortcutBindings.Build(section, ShortcutPlatform.Linux);

        Assert.Empty(bindings.Issues);
        Assert.True(bindings.Matches(new KeyEventArgs
        {
            Key = Key.F9,
            KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift
        }, "favorites.add"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.M }, "favorites.add"));
        Assert.Empty(bindings.For("favorites.remove"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.U }, "favorites.remove"));
        Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.F }, "favorites.toggle"));
        Assert.True(bindings.Matches(new KeyEventArgs
        {
            Key = Key.F8,
            KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift
        }, "favorites.toggle"));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void FavoriteCommandsStatusAndStaticHelpAreLocalized(string language)
    {
        Texts.SetLanguage(language);
        bool german = language == "de";

        Assert.Equal(german ? "Favorit hinzufügen" : "Add favorite", CommandCatalog.Label("favorites.add"));
        Assert.Equal(german ? "Favorit entfernen" : "Remove favorite", CommandCatalog.Label("favorites.remove"));
        Assert.Equal(german ? "Favorisiert" : "Favorite", Texts.T("viewer.favorite.saved"));
        Assert.Equal(german ? "Kein Favorit" : "Not a favorite", Texts.T("viewer.favorite.unsaved"));
        // The former static line "viewer.help.favorite" (fixed keys M, U, F) is gone: the shortcuts window lists the keys from the bindings.
        Assert.Equal("viewer.help.favorite", Texts.T("viewer.help.favorite"));
    }

    private static bool IsSymmetricConflict(ShortcutIssue issue, string first, string second) =>
        issue.BlocksSave && issue.OtherCommandId is not null
        && (issue.CommandId == first && issue.OtherCommandId == second
            || issue.CommandId == second && issue.OtherCommandId == first);
}
