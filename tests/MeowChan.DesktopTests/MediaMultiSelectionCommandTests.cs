using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace MeowChan.DesktopTests;

// KB-06 / MD-01 (UX review 17.11.2026): the Media page's one-medium commands with several selected tiles are never silent, and a right-click
// outside the selection targets the clicked tile alone. Headless over the tile Enter fixture (no layout, no window).
[Collection("Booru exact navigation")]
public sealed class MediaMultiSelectionCommandTests
{
    private static List<(string Id, MediaLibraryEntry Entry)> RecordActions(MediaTileEnterTests.Fixture fixture)
    {
        List<(string, MediaLibraryEntry)> calls = new();
        fixture.Page.ExecuteMediaMenuActionAsync = (id, entry, _) => { calls.Add((id, entry)); return Task.CompletedTask; };
        return calls;
    }

    private static KeyModifiers WithPlatformPrimary(KeyModifiers modifiers) =>
        OperatingSystem.IsMacOS() && (modifiers & KeyModifiers.Control) != 0
            ? (modifiers & ~KeyModifiers.Control) | KeyModifiers.Meta
            : modifiers;

    [Theory]
    [InlineData("media.details")]
    [InlineData("media.show-in-folder")]
    [InlineData("media.copy-path")]
    public void AOneFileCommandWithSeveralSelectedSaysItNeedsASingleItem(string id) => MediaTileEnterTests.Run(fixture =>
    {
        var calls = RecordActions(fixture);
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2);
        fixture.Page.RunMediaCommandByShortcutAsync(id).GetAwaiter().GetResult();
        Assert.Empty(calls);
        Assert.Equal(MediaMenuReasons.SeveralSelected, fixture.SelectionNote);
    });

    // Astra 5: a menu entry labelled "Add to favorites" adds, also while a write for the opposite target is still pending; it never toggles that target back.
    [Theory]
    [InlineData("Off", true)]
    [InlineData("On", false)]
    [InlineData("Unknown", null)]
    public void TheSingleTileFavoriteEntryWritesWhatItsLabelSays(string shown, bool? target) =>
        Assert.Equal(target, MediaPage.FavoriteMenuTarget(Enum.Parse<MediaMenuFavorite>(shown)));

    [Fact]
    public void ARatingKeyWithSeveralSelectedRatesEverySelectedSavedTileWhoseRatingIsKnown() => MediaTileEnterTests.Run(fixture =>
    {
        var calls = RecordActions(fixture);
        MediaLibraryEntryState known = new(MediaLibraryFlag.No, true, null, false, [], [], null);
        MediaLibraryTileRow[] rows = fixture.Rows.Select(row => row with { StateOf = _ => known }).ToArray();
        fixture.Grid.ItemsSource = rows;
        foreach (int index in new[] { 0, 2, MediaTileEnterTests.Fixture.MissingIndex }) fixture.Grid.Selection.Select(index);
        fixture.Page.RunMediaCommandByShortcutAsync("media.rating.set-4").GetAwaiter().GetResult();
        // The missing file is left alone; the two saved ones get the rating, in page order.
        Assert.Equal(new[] { ("media.rating.set-4", fixture.Entries[0]), ("media.rating.set-4", fixture.Entries[2]) }, calls);
        Assert.Null(fixture.SelectionNote);
    });

    [Fact]
    public void RatingEveryFrozenTargetSurvivesThePassiveRowReplacementCausedByItsFirstWrite() => MediaTileEnterTests.Run(fixture =>
    {
        MediaLibraryEntryState known = new(MediaLibraryFlag.No, true, null, false, [], [], null);
        MediaLibraryTileRow[] rows = fixture.Rows.Select(row => row with { StateOf = _ => known }).ToArray();
        fixture.Grid.ItemsSource = rows;
        fixture.Grid.Selection.Select(2);
        fixture.Grid.Selection.Select(0);
        List<MediaLibraryEntry> rated = new();
        fixture.Page.ExecuteMediaMenuActionAsync = (_, entry, current) =>
        {
            Assert.True(current());
            rated.Add(entry);
            fixture.Grid.ItemsSource = rows.Select(row => row with { }).ToArray();
            Assert.True(current());
            return Task.CompletedTask;
        };
        fixture.Page.RunMediaCommandByShortcutAsync("media.rating.set-4").GetAwaiter().GetResult();
        Assert.Equal(new[] { fixture.Entries[0], fixture.Entries[2] }, rated);
    });

    [Fact]
    public void ARatingKeyWithSeveralSelectedThatNoneCanTakeSaysSo() => MediaTileEnterTests.Run(fixture =>
    {
        var calls = RecordActions(fixture);
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2); // the fixture rows carry no state: the ratings are not known
        fixture.Page.RunMediaCommandByShortcutAsync("media.rating.clear").GetAwaiter().GetResult();
        Assert.Empty(calls);
        Assert.Equal(MediaMenuReasons.Unavailable, fixture.SelectionNote);
    });

    [Fact]
    public void ARightClickOutsideTheSelectionSelectsTheClickedTileAloneAndInsideKeepsIt() => MediaTileEnterTests.Run(fixture =>
    {
        System.Reflection.MethodInfo target = typeof(MediaPage).GetMethod("TargetForMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2);
        // Inside: the selection stays (the menu then acts on all of it).
        Assert.Same(fixture.Rows[2], target.Invoke(fixture.Page, [fixture.Rows[2]]));
        Assert.Equal(new[] { 0, 2 }, fixture.Grid.Selection.SelectedIndexes.Order().ToArray());
        // Outside: the clicked tile becomes the selection (as Archive and Downloads do), so every entry acts on it.
        Assert.Same(fixture.Rows[1], target.Invoke(fixture.Page, [fixture.Rows[1]]));
        Assert.Equal(new[] { 1 }, fixture.Grid.Selection.SelectedIndexes.ToArray());
        // Empty grid space keeps whatever is selected.
        Assert.Null(target.Invoke(fixture.Page, [null]));
        Assert.Equal(new[] { 1 }, fixture.Grid.Selection.SelectedIndexes.ToArray());
    });

    [Theory]
    [InlineData(Key.T, KeyModifiers.None)]
    [InlineData(Key.R, KeyModifiers.Control)]
    [InlineData(Key.I, KeyModifiers.None)]
    [InlineData(Key.O, KeyModifiers.Control)]
    [InlineData(Key.C, KeyModifiers.Control | KeyModifiers.Shift)]
    public void RoutedSingleTargetShortcutsExplainTheMultiSelection(Key key, KeyModifiers modifiers) => MediaTileEnterTests.Run(fixture =>
    {
        var calls = RecordActions(fixture);
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2);
        fixture.Press(fixture.Container(0), key, WithPlatformPrimary(modifiers));
        Assert.True(fixture.LastHandled);
        Assert.Empty(calls);
        Assert.Equal(MediaMenuReasons.SeveralSelected, fixture.SelectionNote);
        Assert.Equal(2, fixture.Grid.Selection.Count);
    });

    [Theory]
    [InlineData(Key.Q, KeyModifiers.None)]
    [InlineData(Key.Delete, KeyModifiers.None)]
    [InlineData(Key.R, KeyModifiers.None)]
    [InlineData(Key.T, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.M, KeyModifiers.None)]
    [InlineData(Key.U, KeyModifiers.None)]
    [InlineData(Key.F, KeyModifiers.None)]
    public void UnavailableBatchShortcutsGiveAVisibleHint(Key key, KeyModifiers modifiers) => MediaTileEnterTests.Run(fixture =>
    {
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2);
        // Attach the grid to the page so its tunnel handler supplies the Media key context for F.
        fixture.Page.ApplyTemplate();
        fixture.Page.Presenter!.UpdateChild();
        Assert.Contains(fixture.Page, fixture.Grid.GetVisualAncestors());
        KeyModifiers resolvedModifiers = WithPlatformPrimary(modifiers);
        var previous = ShortcutService.CurrentSection;
        try
        {
            if (key == Key.F) ShortcutService.Publish(previous.Set("favorites.toggle", [ShortcutGesture.Parse("F")]));
            fixture.Press(fixture.Container(0), key, resolvedModifiers);
        }
        finally { if (key == Key.F) ShortcutService.Publish(previous); }
        Assert.True(fixture.LastHandled, $"The Media grid did not handle {resolvedModifiers} + {key} with two selected tiles.");
        Assert.Equal(MediaMenuReasons.Unavailable, fixture.SelectionNote);
        Assert.Equal(2, fixture.Grid.Selection.Count);
    });

    [Theory]
    [InlineData("media.details")]
    [InlineData("media.export-original")]
    [InlineData("media.rating.set-4")]
    public void MissingHostActionsStillExplainRatherThanSwallowTheShortcut(string id) => MediaTileEnterTests.Run(fixture =>
    {
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2);
        fixture.Page.RunMediaCommandByShortcutAsync(id).GetAwaiter().GetResult();
        Assert.Equal(id == "media.details" ? MediaMenuReasons.SeveralSelected : MediaMenuReasons.Unavailable, fixture.SelectionNote);
    });

    [Fact]
    public void RightClickTargetReplacementDoesNotPublishAnEmptySelection() => MediaTileEnterTests.Run(fixture =>
    {
        System.Reflection.MethodInfo target = typeof(MediaPage).GetMethod("TargetForMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2);
        List<int> observedCounts = new();
        fixture.Grid.SelectionChanged += (_, _) => observedCounts.Add(fixture.Grid.Selection.Count);

        target.Invoke(fixture.Page, [fixture.Rows[1]]);

        Assert.DoesNotContain(0, observedCounts);
        Assert.Equal(new[] { 1 }, fixture.Grid.Selection.SelectedIndexes.ToArray());
    });

    [Fact]
    public void TheMenuOfASeveralSelectionTalksAboutTheSelection()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        string note = Texts.T("media.menu.note.selection", 3);
        Assert.Contains("all selected items (3)", note);
        Assert.DoesNotContain("the item you clicked", note);
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(7, 8)]
    [InlineData(10, 88)]
    [InlineData(144, 888)]
    [InlineData(1000, 8888)]
    [InlineData(250_000, 888888)]
    public void TheCounterReservesTheDigitsOfTheShownTileCount(int shown, int sample) =>
        Assert.Equal(sample, MediaPage.CounterReserveSample(shown));

    private static (MediaLibraryEntry[] Saved, MediaLibraryTileRow[] Rows) BuildFiveSavedPlusUnavailableLabelRows(
        MediaTileEnterTests.Fixture fixture)
    {
        MediaLibraryEntryState labelKnown = new(MediaLibraryFlag.No, true, null, false, [], [], null) { LabelKnown = true };
        MediaLibraryEntryState labelUnknown = new(MediaLibraryFlag.No, true, null, false, [], [], null) { LabelKnown = false };
        MediaLibraryEntry[] saved = Enumerable.Range(0, 5)
            .Select(i => fixture.Entries[0] with { AssetId = $"asset-label-{i}", Name = $"label-{i}.jpg" })
            .ToArray();
        MediaLibraryEntry missing = fixture.Entries[MediaTileEnterTests.Fixture.MissingIndex];
        MediaLibraryEntry unlabelable = fixture.Entries[0] with { AssetId = "asset-unlabelable", Name = "unlabelable.jpg" };
        MediaLibraryEntry[] all = [saved[0], saved[1], missing, saved[2], unlabelable, saved[3], saved[4]];
        MediaLibraryTileRow[] rows = all.Select((entry, index) => new MediaLibraryTileRow(
            new MediaLibraryTile(entry, [entry]),
            index,
            e => ReferenceEquals(e, unlabelable) ? labelUnknown : labelKnown)).ToArray();
        return (saved, rows);
    }

    [Theory]
    [InlineData("media.label.red")]
    [InlineData("media.label.yellow")]
    [InlineData("media.label.green")]
    [InlineData("media.label.blue")]
    public void AColorLabelKeyWithSeveralSelectedLabelsAllFiveSavedTilesInPageOrderAndReportsCount(string id) => MediaTileEnterTests.Run(fixture =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            var calls = RecordActions(fixture);
            var (saved, rows) = BuildFiveSavedPlusUnavailableLabelRows(fixture);
            fixture.Grid.ItemsSource = rows;
            foreach (int index in new[] { 6, 4, 2, 0, 5, 3, 1 }) fixture.Grid.Selection.Select(index);

            fixture.Page.RunMediaCommandByShortcutAsync(id).GetAwaiter().GetResult();

            Assert.Equal(saved.Select(entry => (Id: id, Entry: entry)).ToArray(), calls);
            Assert.NotEqual(MediaMenuReasons.SeveralSelected, fixture.SelectionNote);
            Assert.Equal(MediaPage.FormatBatchLabelStatus(id, 5), fixture.SelectionNote);
            Assert.Contains("5", fixture.SelectionNote!);
            Assert.Contains(CommandCatalog.Label(id), fixture.SelectionNote!);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    [Theory]
    [InlineData(Key.D6, "media.label.red")]
    [InlineData(Key.D7, "media.label.yellow")]
    [InlineData(Key.D8, "media.label.green")]
    [InlineData(Key.D9, "media.label.blue")]
    public void ColorLabelShortcutKeysWithSeveralSelectedRouteToBatchLabeling(Key key, string id) => MediaTileEnterTests.Run(fixture =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            var calls = RecordActions(fixture);
            var (saved, rows) = BuildFiveSavedPlusUnavailableLabelRows(fixture);
            fixture.Grid.ItemsSource = rows;
            for (int index = 0; index < rows.Length; index++) fixture.Grid.Selection.Select(index);

            fixture.Press(fixture.Grid, key);

            Assert.True(fixture.LastHandled);
            Assert.Equal(saved.Select(entry => (Id: id, Entry: entry)).ToArray(), calls);
            Assert.Equal(MediaPage.FormatBatchLabelStatus(id, 5), fixture.SelectionNote);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void LabelingEveryFrozenTargetSurvivesThePassiveRowReplacementCausedByItsFirstWrite() => MediaTileEnterTests.Run(fixture =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            var (saved, rows) = BuildFiveSavedPlusUnavailableLabelRows(fixture);
            fixture.Grid.ItemsSource = rows;
            foreach (int index in new[] { 6, 5, 3, 1, 0 }) fixture.Grid.Selection.Select(index);
            List<MediaLibraryEntry> labeled = new();
            fixture.Page.ExecuteMediaMenuActionAsync = (id, entry, current) =>
            {
                Assert.Equal("media.label.red", id);
                Assert.True(current());
                labeled.Add(entry);
                fixture.Grid.ItemsSource = rows.Select(row => row with { }).ToArray();
                Assert.True(current());
                return Task.CompletedTask;
            };

            fixture.Page.RunMediaCommandByShortcutAsync("media.label.red").GetAwaiter().GetResult();

            Assert.Equal(saved, labeled);
            Assert.Equal(MediaPage.FormatBatchLabelStatus("media.label.red", 5), fixture.SelectionNote);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void ALabelBatchCountsOnlyTheTargetsWhoseWriteSucceededAndNamesTheFailures() => MediaTileEnterTests.Run(fixture =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            var (saved, rows) = BuildFiveSavedPlusUnavailableLabelRows(fixture);
            fixture.Grid.ItemsSource = rows;
            foreach (int index in new[] { 6, 5, 3, 1, 0 }) fixture.Grid.Selection.Select(index);
            List<MediaLibraryEntry> attempted = new();
            // Every second write fails (the store refused it; the window already showed that error).
            fixture.Page.ExecuteMediaMenuActionWithResultAsync = (id, entry, _) =>
            {
                attempted.Add(entry);
                return Task.FromResult(attempted.Count % 2 == 1);
            };

            fixture.Page.RunMediaCommandByShortcutAsync("media.label.red").GetAwaiter().GetResult();

            Assert.Equal(saved, attempted);
            Assert.Equal("Label applied: 3 of 5. Not saved: 2.", fixture.SelectionNote);
            Assert.NotEqual(MediaPage.FormatBatchLabelStatus("media.label.red", 5), fixture.SelectionNote);

            // Every write fails: no success text at all.
            attempted.Clear();
            fixture.Page.ExecuteMediaMenuActionWithResultAsync = (_, _, _) => Task.FromResult(false);
            fixture.Page.RunMediaCommandByShortcutAsync("media.label.red").GetAwaiter().GetResult();
            Assert.Equal("Label applied: 0 of 5. Not saved: 5.", fixture.SelectionNote);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    [Fact]
    public void ClearColorLabelWithSeveralSelectedClearsEligibleTilesAndReportsCount() => MediaTileEnterTests.Run(fixture =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            var calls = RecordActions(fixture);
            var (saved, rows) = BuildFiveSavedPlusUnavailableLabelRows(fixture);
            fixture.Grid.ItemsSource = rows;
            foreach (int index in new[] { 6, 4, 2, 0, 5, 3, 1 }) fixture.Grid.Selection.Select(index);

            fixture.Page.RunMediaCommandByShortcutAsync("media.label.clear").GetAwaiter().GetResult();

            Assert.Equal(saved.Select(entry => (Id: "media.label.clear", Entry: entry)).ToArray(), calls);
            Assert.Equal("5 items: label removed", fixture.SelectionNote);

            // When only one selected tile is eligible (the other is missing), the singular form is reported.
            calls.Clear();
            fixture.Grid.Selection.Clear();
            fixture.Grid.Selection.Select(0);
            fixture.Grid.Selection.Select(2);
            fixture.Page.RunMediaCommandByShortcutAsync("media.label.clear").GetAwaiter().GetResult();
            Assert.Equal(new[] { ("media.label.clear", saved[0]) }, calls);
            Assert.Equal("1 item: label removed", fixture.SelectionNote);

            calls.Clear();
            fixture.Page.RunMediaCommandByShortcutAsync("media.label.red").GetAwaiter().GetResult();
            Assert.Equal(new[] { ("media.label.red", saved[0]) }, calls);
            Assert.Equal("Label: red applied to 1 item.", fixture.SelectionNote);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    });

    [Theory]
    [InlineData("media.label.red")]
    [InlineData("media.label.clear")]
    public void AColorLabelKeyWithSeveralSelectedThatNoneCanTakeSaysUnavailable(string id) => MediaTileEnterTests.Run(fixture =>
    {
        var calls = RecordActions(fixture);
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2); // the fixture rows carry no state: LabelKnown is false
        fixture.Page.RunMediaCommandByShortcutAsync(id).GetAwaiter().GetResult();
        Assert.Empty(calls);
        Assert.Equal(MediaMenuReasons.Unavailable, fixture.SelectionNote);
    });

    [Theory]
    [InlineData("media.label.red")]
    [InlineData("media.label.clear")]
    public void AColorLabelKeyWithSeveralSelectedAndMissingHostHandlerSaysUnavailable(string id) => MediaTileEnterTests.Run(fixture =>
    {
        MediaLibraryEntryState labelKnown = new(MediaLibraryFlag.No, true, null, false, [], [], null) { LabelKnown = true };
        fixture.Grid.ItemsSource = fixture.Rows.Select(row => row with { StateOf = _ => labelKnown }).ToArray();
        fixture.Grid.Selection.Select(0);
        fixture.Grid.Selection.Select(2);

        fixture.Page.RunMediaCommandByShortcutAsync(id).GetAwaiter().GetResult();

        Assert.Equal(MediaMenuReasons.Unavailable, fixture.SelectionNote);
    });

    [Fact]
    public void BatchLabelStatusTextsFormatCleanlyInEnglishGermanAndAllBundledPacks()
    {
        Texts.Initialize();
        try
        {
            Assert.Empty(Texts.Warnings);
            string[] languages = ["en", "de", .. Texts.BundledPackCodes()];
            Assert.Equal(12, languages.Length);

            foreach (string code in languages)
            {
                Texts.SetLanguage(code);
                Assert.Equal(code, Texts.Language);
                Assert.Empty(Texts.Warnings);

                foreach (string key in new[] { "media.label.batch.applied", "media.label.batch.cleared" })
                {
                    string? own = Texts.Own(key);
                    Assert.False(string.IsNullOrWhiteSpace(own), $"{code}: missing {key}");
                    if (code != "en")
                        Assert.NotEqual(BuiltInCatalog.English[key], own);

                    string singularKey = key + ".one";
                    string? ownSingular = Texts.Own(singularKey);
                    if (PluralRules.Category(code, 1) == PluralRules.Other)
                        Assert.Null(ownSingular);
                    else
                    {
                        Assert.False(string.IsNullOrWhiteSpace(ownSingular), $"{code}: missing {singularKey}");
                        if (code != "en")
                            Assert.NotEqual(BuiltInCatalog.English[singularKey], ownSingular);
                    }
                }

                string? partial = Texts.Own("media.label.batch.partial");
                Assert.False(string.IsNullOrWhiteSpace(partial), $"{code}: missing media.label.batch.partial");
                if (code != "en") Assert.NotEqual(BuiltInCatalog.English["media.label.batch.partial"], partial);
                Assert.DoesNotContain("{", Texts.T("media.label.batch.partial", "1", "2", "1"));

                foreach (int count in new[] { 1, 2, 5 })
                {
                    string formattedCount = count.ToString("N0", Texts.Culture);
                    string applied = MediaPage.FormatBatchLabelStatus("media.label.red", count);
                    Assert.False(string.IsNullOrWhiteSpace(applied));
                    Assert.DoesNotContain("{", applied);
                    Assert.DoesNotContain("}", applied);
                    Assert.Contains(formattedCount, applied);
                    Assert.Contains(CommandCatalog.Label("media.label.red"), applied);

                    string cleared = MediaPage.FormatBatchLabelStatus("media.label.clear", count);
                    Assert.False(string.IsNullOrWhiteSpace(cleared));
                    Assert.DoesNotContain("{", cleared);
                    Assert.DoesNotContain("}", cleared);
                    Assert.Contains(formattedCount, cleared);
                }
            }

            Texts.SetLanguage("en");
            Assert.Equal("Label: red applied to 1 item.", MediaPage.FormatBatchLabelStatus("media.label.red", 1));
            Assert.Equal("Label: red applied to 5 items.", MediaPage.FormatBatchLabelStatus("media.label.red", 5));
            Assert.Equal("1 item: label removed", MediaPage.FormatBatchLabelStatus("media.label.clear", 1));
            Assert.Equal("5 items: label removed", MediaPage.FormatBatchLabelStatus("media.label.clear", 5));

            Texts.SetLanguage("de");
            Assert.Equal("Farblabel: Rot auf 1 Medium angewendet.", MediaPage.FormatBatchLabelStatus("media.label.red", 1));
            Assert.Equal("Farblabel: Rot auf 5 Medien angewendet.", MediaPage.FormatBatchLabelStatus("media.label.red", 5));
            Assert.Equal("1 Medium: Farblabel entfernt", MediaPage.FormatBatchLabelStatus("media.label.clear", 1));
            Assert.Equal("5 Medien: Farblabel entfernt", MediaPage.FormatBatchLabelStatus("media.label.clear", 5));
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
        }
    }
}
