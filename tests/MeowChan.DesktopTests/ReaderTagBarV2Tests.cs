using System.Runtime.CompilerServices;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

/// <summary>The reader tag bar v2: quick suggestions and their limit, tag kinds (artist first), the inline undo and the surface markup.</summary>
public sealed class ReaderTagBarV2Tests
{
    private static PrivateTagName Name(string text)
    {
        Assert.True(PrivateTagName.TryCreate(text, out PrivateTagName? name, out _));
        return name!;
    }

    private static ResourceId Thread(int number) => new("source", "board", number.ToString());

    // a: three threads, b: two, c: one, d: unused. Returned with the ids in that order.
    private static (PrivateTagStoreSnapshot Snapshot, TagId[] Ids) Store()
    {
        PrivateTagDefinition[] tags = new[] { "a", "b", "c", "d" }.Select(text => new PrivateTagDefinition(new TagId(Guid.NewGuid()), Name(text))).ToArray();
        List<PrivateThreadTagAssignment> assignments = new();
        for (int index = 0; index < 3; index++) assignments.Add(new PrivateThreadTagAssignment(tags[0].Id, Thread(index)));
        for (int index = 0; index < 2; index++) assignments.Add(new PrivateThreadTagAssignment(tags[1].Id, Thread(index)));
        assignments.Add(new PrivateThreadTagAssignment(tags[2].Id, Thread(0)));
        return (new PrivateTagStoreSnapshot(1, "fingerprint", tags, assignments, []), tags.Select(tag => tag.Id).ToArray());
    }

    [Fact]
    public void LimitDefaultMinimumAndMaximumAreTheSpecifiedBounds()
    {
        Assert.Equal(8, ReaderTagQuickSuggestions.DefaultLimit);
        Assert.Equal(0, ReaderTagQuickSuggestions.MinimumLimit);
        Assert.Equal(24, ReaderTagQuickSuggestions.MaximumLimit);
        Assert.Equal(8, new Config().ReaderTagQuickSuggestionLimit);
        Assert.Equal(8, Config.ReaderTagQuickSuggestionLimitDefault);
        Assert.Equal(0, Config.ReaderTagQuickSuggestionLimitMinimum);
        Assert.Equal(24, Config.ReaderTagQuickSuggestionLimitMaximum);
        Assert.Equal(0, ReaderTagQuickSuggestions.Clamp(-3));
        Assert.Equal(24, ReaderTagQuickSuggestions.Clamp(99));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(24)]
    public void CloneBothCopyPathsAndPersistenceKeepTheLimit(int limit)
    {
        using TempDirectory directory = new();
        Config source = new() { ReaderTagQuickSuggestionLimit = limit, DownloadPath = Path.Combine(directory.Path, "media") };
        Config cloned = source.Clone();
        Config copied = new(); copied.CopyFrom(cloned);
        Config settings = new(); settings.CopySettingsFieldsFrom(cloned);
        Assert.Equal(limit, cloned.ReaderTagQuickSuggestionLimit);
        Assert.Equal(limit, copied.ReaderTagQuickSuggestionLimit);
        Assert.Equal(limit, settings.ReaderTagQuickSuggestionLimit);
        copied.SaveConfig(directory.Path);
        Assert.Equal(limit, Config.LoadConfig(directory.Path).ReaderTagQuickSuggestionLimit);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(25)]
    public void EditedCandidatesAreRejectedInsteadOfSilentlyClamped(int limit)
    {
        Config candidate = new() { ReaderTagQuickSuggestionLimit = limit };
        var error = Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate);
        Assert.Equal(nameof(Config.ReaderTagQuickSuggestionLimit), error.ParamName);
    }

    [Theory]
    [InlineData(-4, 0)]
    [InlineData(24, 24)]
    [InlineData(500, 24)]
    public void LoadClampsOnlyTheStoredInteger(int stored, int expected)
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"), "{\"ReaderTagQuickSuggestionLimit\":" + stored + ",\"RecheckTimer\":120}");
        Assert.Equal(expected, Config.LoadConfig(directory.Path).ReaderTagQuickSuggestionLimit);
    }

    [Fact]
    public void QuickSuggestionsAreSlashTagsFirstThenTheMostUsedOwnTagsTheThreadLacks()
    {
        (PrivateTagStoreSnapshot snapshot, TagId[] ids) = Store();
        // "b" is on the thread already; "d" has no use; "a" is also a slash tag and is listed once, as the slash tag.
        IReadOnlyList<ReaderTagQuickSuggestion> result = ReaderTagQuickSuggestions.Combine(
            new[] { Name("/g/"), Name("a") }, snapshot, new HashSet<TagId> { ids[1] }, 8);
        Assert.Equal(new[] { "/g/", "a", "c" }, result.Select(item => item.Name.Display));
        Assert.Equal(new[] { true, true, false }, result.Select(item => item.FromSlash));
        Assert.Equal(ids[2], result[2].Id);
    }

    [Fact]
    public void TheLimitCapsOnlyTheFrequentTagsAndZeroTurnsThemOff()
    {
        (PrivateTagStoreSnapshot snapshot, TagId[] ids) = Store();
        Assert.Equal(new[] { "a" }, ReaderTagQuickSuggestions.Combine([], snapshot, new HashSet<TagId>(), 1).Select(item => item.Name.Display));
        Assert.Equal(new[] { "a", "b", "c" }, ReaderTagQuickSuggestions.Combine([], snapshot, new HashSet<TagId>(), 24).Select(item => item.Name.Display));
        IReadOnlyList<ReaderTagQuickSuggestion> off = ReaderTagQuickSuggestions.Combine(new[] { Name("/g/") }, snapshot, new HashSet<TagId>(), 0);
        Assert.Equal(new[] { "/g/" }, off.Select(item => item.Name.Display));
        Assert.Empty(ReaderTagQuickSuggestions.Combine([], null, new HashSet<TagId>(), 8));
    }

    [Fact]
    public void KindsComeFromAnExplicitPrefixTheKnownSourceOrNothing()
    {
        Assert.Equal(ReaderTagKind.Artist, ReaderTagKinds.Detect("artist:foo"));
        Assert.Equal(ReaderTagKind.Character, ReaderTagKinds.Detect("Character:bar"));
        Assert.Equal(ReaderTagKind.Copyright, ReaderTagKinds.Detect("copyright:x"));
        Assert.Equal(ReaderTagKind.Meta, ReaderTagKinds.Detect("meta:y"));
        Assert.Null(ReaderTagKinds.Detect("artist:"));
        Assert.Null(ReaderTagKinds.Detect("plain"));
        Assert.Equal(ReaderTagKind.Artist, ReaderTagKinds.Detect("plain", source: name => name == "plain" ? ReaderTagKind.Artist : null));
        Assert.Null(ReaderTagKinds.Detect("plain", source: _ => ReaderTagKind.General));
        // The profile's own kind (TA-04) wins over a prefix and a source.
        Assert.Equal(ReaderTagKind.Meta, ReaderTagKinds.Detect("artist:foo", primary: _ => ReaderTagKind.Meta, source: _ => ReaderTagKind.Character));
    }

    [Fact]
    public void ThePickedKindPrefixesATypedNameOnceAndGeneralAddsNothing()
    {
        Assert.Equal("artist:foo", ReaderTagKinds.WithPrefix("foo", ReaderTagKind.Artist));
        Assert.Equal("artist:foo", ReaderTagKinds.WithPrefix("artist:foo", ReaderTagKind.Artist));
        Assert.Equal("meta:foo", ReaderTagKinds.WithPrefix("meta:foo", ReaderTagKind.Artist));
        Assert.Equal("foo", ReaderTagKinds.WithPrefix("foo", ReaderTagKind.General));
        Assert.Equal("foo", ReaderTagKinds.StripPrefix("artist:foo"));
    }

    [Fact]
    public void EachKindHasItsIconAndColourToken()
    {
        Assert.Equal(("edit-2", "Workspace.TagCategory.Artist"), (ReaderTagKinds.StyleOf(ReaderTagKind.Artist).Icon, ReaderTagKinds.StyleOf(ReaderTagKind.Artist).BrushKey));
        Assert.Equal(("image", "Workspace.TagCategory.Character"), (ReaderTagKinds.StyleOf(ReaderTagKind.Character).Icon, ReaderTagKinds.StyleOf(ReaderTagKind.Character).BrushKey));
        Assert.Equal(("book-open", "Workspace.TagCategory.Copyright"), (ReaderTagKinds.StyleOf(ReaderTagKind.Copyright).Icon, ReaderTagKinds.StyleOf(ReaderTagKind.Copyright).BrushKey));
        Assert.Equal(("info", "Workspace.TagCategory.Meta"), (ReaderTagKinds.StyleOf(ReaderTagKind.Meta).Icon, ReaderTagKinds.StyleOf(ReaderTagKind.Meta).BrushKey));
        Assert.Equal(("tag", "Workspace.TagCategory.General"), (ReaderTagKinds.StyleOf(ReaderTagKind.General).Icon, ReaderTagKinds.StyleOf(ReaderTagKind.General).BrushKey));
        Assert.Equal(5, ReaderTagKinds.Styles.Count);
    }

    [Fact]
    public void ArtistChipsComeFirstAndTheRestKeepTheirOrder()
    {
        string[] names = ["zeta", "artist:mia", "alpha", "artist:bo", "meta:x"];
        Assert.Equal(new[] { "artist:mia", "artist:bo", "zeta", "alpha", "meta:x" },
            ReaderTagKinds.ArtistsFirst(names, name => ReaderTagKinds.Detect(name)));
    }

    [Fact]
    public void TheUndoEntryBelongsToItsThreadAndIsDroppedWithAThreadChange()
    {
        ReaderTagUndoState undo = new();
        Assert.False(undo.IsActive);
        TagId tag = new(Guid.NewGuid());
        undo.Set(Thread(1), tag, "red");
        Assert.True(undo.IsActive);
        Assert.Equal("red", undo.Name);
        undo.Follow(Thread(1));
        Assert.True(undo.IsActive);
        undo.Follow(Thread(2));
        Assert.False(undo.IsActive);
        undo.Set(Thread(1), tag, "red");
        undo.Clear();
        Assert.False(undo.IsActive);
        Assert.Null(undo.Tag);
    }

    [Fact]
    public void TheTagsSurfaceMarkupMatchesTheFindSurfaceAndKeepsEveryControlName()
    {
        string xaml = Source("Desktop/Views/Archive/ArchivePage.axaml");
        int start = xaml.IndexOf("x:Name=\"ReaderTagSurface\"", StringComparison.Ordinal);
        int end = xaml.IndexOf("x:Name=\"ArchiveReaderContent\"", start, StringComparison.Ordinal);
        string tags = xaml[start..end];
        Assert.Contains("IsVisible=\"{Binding #ReaderTagBar.IsVisible}\" Padding=\"12,8\" BorderThickness=\"1\"", tags);
        Assert.Contains("Background=\"{DynamicResource Workspace.Card}\" BorderBrush=\"{DynamicResource Workspace.Border}\"", tags);
        Assert.Contains("CornerRadius=\"{DynamicResource Workspace.Shape.Radius.Card}\"", tags);
        Assert.Contains("x:Name=\"ReaderTagInput\" MinWidth=\"180\"", tags);
        Assert.DoesNotContain("Width=\"240\"", tags);
        foreach (string name in new[] { "ReaderTagBar", "ReaderTagInput", "ReaderTagAdd", "ReaderTagManage", "ReaderTagClose", "ReaderTagDetails", "ReaderTagChips",
                     "ReaderTagSuggestions", "ReaderTagStatus", "ReaderTagUndoBar", "ReaderTagUndo", "ReaderTagKindBox" })
            Assert.Contains("x:Name=\"" + name + "\"", tags);
        Assert.Contains("Click=\"OnManageTags\"", tags);
        Assert.Contains("x:Name=\"ReaderTagStatus\" Classes=\"workspace-meta\"", tags);
        Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex("#[0-9A-Fa-f]{6}"), tags);
        Assert.DoesNotContain("Brushes.", tags);
    }

    [Fact]
    public void TheManageButtonUsesTheTagIconAndTheTagBarHasNoOwnManagerDialog()
    {
        Assert.Contains("(\"ReaderTagManage\", \"tag\")", Source("Desktop/Views/Archive/ArchivePage.ToolIcons.cs"));
        Assert.DoesNotContain("(\"ReaderTagManage\", \"sliders\")", Source("Desktop/Views/Archive/ArchivePage.ToolIcons.cs"));
        Assert.DoesNotContain("new TagManagerDialog(", Source("Desktop/Views/Archive/ArchivePage.Tags.cs"));
        Assert.DoesNotContain("new TagManagerDialog(", Source("Desktop/ReaderTagQuickSuggestions.cs"));
        Assert.Contains("Click=\"OnManageTags\"", Source("Desktop/Views/Archive/ArchivePage.axaml"));
    }

    [Fact]
    public void ChipsFilterOnTheTextAndOnlyTheCrossRemovesWithAnUndoLine()
    {
        string code = Source("Desktop/Views/Archive/ArchivePage.Tags.cs");
        Assert.Contains("chip.Click += (_, _) => PrivateTagTask = FilterArchiveByTagAsync(tagId);", code);
        Assert.Contains("remove.Click += (_, _) => PrivateTagTask = RemoveThreadTagAsync(tagId, display);", code);
        Assert.Contains("tag-pill-joined", code);
        Assert.Contains("tag-pill-remove", code);
        Assert.Contains("_tagUndo.Set(thread, tag, display);", code);
        Assert.Contains("Classes = { \"workspace-meta\" }", code);
        Assert.Contains("\"workspace-error\"", code);
        Assert.Contains("ReaderTagKinds.ArtistsFirst(", code);
        Assert.Contains("Workspace.TagCategory", Source("Desktop/ReaderTagQuickSuggestions.cs"));
    }

    [Fact]
    public void TheSettingsRowResetAndTransferCoverTheLimit()
    {
        string markup = Source("Desktop/Views/Settings/SettingsEditor.axaml");
        Assert.Contains("x:Name=\"ReaderTagQuickSuggestionLimitInput\"", markup);
        Assert.Contains("{Binding ReaderTagQuickSuggestionLimitMinimum}", markup);
        Assert.Contains("{Binding ReaderTagQuickSuggestionLimitMaximum}", markup);
        Assert.Contains("ReaderTagQuickSuggestionLimit = defaults.ReaderTagQuickSuggestionLimit;", Source("Desktop/Views/Settings/SettingsEditor.Reset.cs"));
        Assert.Contains("ReaderTagQuickSuggestionLimitInput", Source("Desktop/Views/Settings/SettingsEditor.RowMenu.cs"));
        Assert.Contains("candidate.ReaderTagQuickSuggestionLimit = GetInteger", Source("Desktop/Views/Settings/SettingsEditor.ReaderTags.cs"));
        Assert.Contains("ReaderTagQuickSuggestionLimit = source.ReaderTagQuickSuggestionLimit", Source("Desktop/Settings/SettingsTransfer.cs"));
        Assert.Contains("reader.ReaderTagQuickSuggestionLimitPreference = config.ReaderTagQuickSuggestionLimit;", Source("Desktop/ReaderSettingsPreferences.cs"));
        Assert.Contains("NumericFields", Source("Desktop/Views/Settings/SettingsEditor.Validation.cs"));
        Assert.Contains("ReaderTagNumericFields()", Source("Desktop/Views/Settings/SettingsEditor.Validation.cs"));
        Assert.Contains("[\"ReaderTagQuickSuggestionLimit\"]", Source("Desktop/Views/Settings/SettingsSearchAliases.cs"));
    }

    [Fact]
    public void EveryNewTextIsInTheCatalogAndInAllTenPacks()
    {
        string[] keys = ["tags.kind.label", "tags.kind.general", "tags.kind.artist", "tags.kind.character", "tags.kind.copyright", "tags.kind.meta",
            "tags.kind.artistNamed", "tags.kind.characterNamed", "tags.kind.copyrightNamed", "tags.kind.metaNamed", "tags.chipFilterHint", "tags.closeBar",
            "tags.removed", "tags.undo", "tags.undoHint", "tags.quickSuggestions", "tags.quickLimit", "tags.quickLimitHint"];
        string catalog = Source("Desktop/Localization/TagBarCatalog.cs");
        foreach (string key in keys) Assert.Contains("(\"" + key + "\"", catalog);
        foreach (string code in new[] { "cs", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "zh-Hans" })
        {
            string pack = Source("Desktop/Localization/Packs/" + code + ".json");
            foreach (string key in keys) Assert.Contains("\"" + key + "\":", pack);
            // CLDR plural rules: the bar's texts have no count, so no plural variants are added to any pack.
            Assert.DoesNotContain("\"tags.removed.one\"", pack);
        }
    }

    private static string Source(string relative, [CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", relative)));
}
