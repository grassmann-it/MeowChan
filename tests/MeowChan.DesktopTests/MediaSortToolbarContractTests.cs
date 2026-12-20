using System.Text.Json;
using Avalonia;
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

// Behaviour of the media toolbar's pure parts (S06): what is saved of the order, how the row adapts to its width, and that the text
// of the new chip exists in every language. What needs the Avalonia platform (the controls themselves, the reversed order on the
// page, moving tools under More) is checked by the media-sort-toolbar smoke; the runtime sort semantics live in the core tests
// (MediaLibrarySortDeterminismTests, MediaLibraryUserOrderTests).
[Collection("Localization")]
public sealed class MediaSortToolbarContractTests
{
    [Theory]
    [InlineData("Name", "Name")]
    [InlineData("name", "Name")]
    [InlineData(" Rating ", "Rating")]
    [InlineData("TagCount", "TagCount")]
    [InlineData("Random", "ByThread")] // never kept: reads back as the default order
    [InlineData("random", "ByThread")]
    [InlineData("", "ByThread")]
    [InlineData(null, "ByThread")]
    [InlineData("Sideways", "ByThread")]
    [InlineData("3", "ByThread")] // a number is no name, although Enum.TryParse would take it
    [InlineData("99", "ByThread")]
    public void ASavedCriterionReadsBackOrFallsBackToTheDefaultOrder(string? saved, string expected) =>
        Assert.Equal(Enum.Parse<MediaLibrarySort>(expected), MediaSortPreference.ParseSort(saved));

    // Wave-3 smoke regression (media-page): a restored Random/Reversed pair became "by thread, reversed"; the fallback takes both parts.
    [Theory]
    [InlineData(2)]  // Random (the enums are internal, so the cases are their values)
    [InlineData(99)] // unknown
    [InlineData(-1)]
    public void ARestoredOrderThatFallsBackTakesTheDefaultDirectionToo(int sort)
    {
        Assert.Equal(MediaLibrarySort.Random, (MediaLibrarySort)2);
        Assert.Equal((MediaLibrarySort.ByThread, MediaLibrarySortDirection.Default),
            MediaSortPreference.Applicable((MediaLibrarySort)sort, MediaLibrarySortDirection.Reversed));
        // A kept criterion keeps its direction; an unknown direction reads as the default one.
        Assert.Equal((MediaLibrarySort.Size, MediaLibrarySortDirection.Reversed), MediaSortPreference.Applicable(MediaLibrarySort.Size, MediaLibrarySortDirection.Reversed));
        Assert.Equal((MediaLibrarySort.Size, MediaLibrarySortDirection.Default), MediaSortPreference.Applicable(MediaLibrarySort.Size, (MediaLibrarySortDirection)7));
        Assert.Contains("(sort, direction) = MediaSortPreference.Applicable(sort, direction);", File.ReadAllText(Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(SourceFile())!, "../..", "Desktop/Views/Media/MediaPage.Sorting.cs"))));
    }

    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;

    [Fact]
    public void EveryCriterionExceptRandomSurvivesAFormatAndParseRoundTrip()
    {
        foreach (MediaLibrarySort sort in Enum.GetValues<MediaLibrarySort>())
        {
            MediaLibrarySort expected = sort == MediaLibrarySort.Random ? MediaLibrarySort.ByThread : sort;
            Assert.Equal(expected, MediaSortPreference.ParseSort(MediaSortPreference.Format(sort)));
            foreach (MediaLibrarySortDirection direction in Enum.GetValues<MediaLibrarySortDirection>())
            {
                (MediaLibrarySort restoredSort, MediaLibrarySortDirection restoredDirection) =
                    MediaSortPreference.Restore(MediaSortPreference.Format(sort), MediaSortPreference.Format(sort, direction));
                Assert.Equal(expected, restoredSort);
                // The shuffle has no direction; a criterion that has one keeps what the user chose.
                Assert.Equal(sort == MediaLibrarySort.Random ? MediaLibrarySortDirection.Default : direction, restoredDirection);
            }
        }
    }

    [Fact]
    public void ADirectionOnlyCountsForACriterionThatHasOne()
    {
        Assert.Equal("Reversed", MediaSortPreference.Format(MediaLibrarySort.Size, MediaLibrarySortDirection.Reversed));
        Assert.Equal("Default", MediaSortPreference.Format(MediaLibrarySort.Size, MediaLibrarySortDirection.Default));
        Assert.Equal("Default", MediaSortPreference.Format(MediaLibrarySort.Random, MediaLibrarySortDirection.Reversed));
        Assert.Equal(MediaLibrarySortDirection.Reversed, MediaSortPreference.ParseDirection("reversed"));
        Assert.Equal(MediaLibrarySortDirection.Default, MediaSortPreference.ParseDirection("Sideways"));
        Assert.Equal(MediaLibrarySortDirection.Default, MediaSortPreference.ParseDirection(null));
        // Hand-edited settings: a direction beside the default criterion and a direction for an unknown criterion.
        Assert.Equal((MediaLibrarySort.ByThread, MediaLibrarySortDirection.Reversed), MediaSortPreference.Restore(null, "Reversed"));
        Assert.Equal((MediaLibrarySort.ByThread, MediaLibrarySortDirection.Reversed), MediaSortPreference.Restore("Random", "Reversed")); // the default criterion has a direction
    }

    [Fact]
    public void ChoosingRandomKeepsTheLastOtherChoiceForTheNextStart()
    {
        Config config = new();
        Assert.True(MediaSortPreference.Remember(config, MediaLibrarySort.Size, MediaLibrarySortDirection.Reversed));
        Assert.Equal(("Size", "Reversed"), (config.MediaSort, config.MediaSortDirection));
        // Random (with whatever direction the page held) writes nothing: the settings still say Size, reversed.
        Assert.False(MediaSortPreference.Remember(config, MediaLibrarySort.Random, MediaLibrarySortDirection.Reversed));
        Assert.False(MediaSortPreference.Remember(config, MediaLibrarySort.Random, MediaLibrarySortDirection.Default));
        Assert.Equal(("Size", "Reversed"), (config.MediaSort, config.MediaSortDirection));
        Assert.Equal((MediaLibrarySort.Size, MediaLibrarySortDirection.Reversed), MediaSortPreference.Restore(config.MediaSort, config.MediaSortDirection));
        // The next real choice replaces it, also back to the default order.
        Assert.True(MediaSortPreference.Remember(config, MediaLibrarySort.ByThread, MediaLibrarySortDirection.Default));
        Assert.Equal(("ByThread", "Default"), (config.MediaSort, config.MediaSortDirection));
        // A fresh profile that only ever shuffled starts with the default order.
        Config fresh = new();
        Assert.False(MediaSortPreference.Remember(fresh, MediaLibrarySort.Random, MediaLibrarySortDirection.Default));
        Assert.Equal((MediaLibrarySort.ByThread, MediaLibrarySortDirection.Default), MediaSortPreference.Restore(fresh.MediaSort, fresh.MediaSortDirection));
        Assert.Throws<ArgumentNullException>(() => MediaSortPreference.Remember(null!, MediaLibrarySort.Name, MediaLibrarySortDirection.Default));
    }

    [Fact]
    public void TheSettingsFileKeepsTheOrderAndNormalisesWhatIsHandEdited()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "settings.json");
        File.WriteAllText(path, "{\"RecheckTimer\":120}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal("ByThread", loaded.MediaSort);
        Assert.Equal("Default", loaded.MediaSortDirection);

        Config changed = loaded.Clone();
        changed.MediaSort = "Rating";
        changed.MediaSortDirection = "Reversed";
        changed.SaveConfig();
        Config roundTrip = Config.LoadConfig(directory.Path);
        Assert.Equal("Rating", roundTrip.MediaSort);
        Assert.Equal("Reversed", roundTrip.MediaSortDirection);
        Assert.Equal("Rating", roundTrip.Clone().MediaSort);

        // The random order is never written; a hand-edited unknown value, a number or a wrong JSON type read as the defaults.
        changed.MediaSort = "Random";
        Assert.Equal("ByThread", changed.MediaSort);
        File.WriteAllText(path, "{\"RecheckTimer\":120,\"MediaSort\":\"Random\",\"MediaSortDirection\":\"Up\"}");
        loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(("ByThread", "Default"), (loaded.MediaSort, loaded.MediaSortDirection));
        File.WriteAllText(path, "{\"RecheckTimer\":120,\"MediaSort\":{},\"MediaSortDirection\":7}");
        loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);
        Assert.Equal(120, loaded.RecheckTimer);
        Assert.Equal(("ByThread", "Default"), (loaded.MediaSort, loaded.MediaSortDirection));
        File.WriteAllText(path, "{\"MediaSort\":\"Size\",\"MediaSortDirection\":\"Reversed\"}");
        loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(("Size", "Reversed"), (loaded.MediaSort, loaded.MediaSortDirection));
    }

    [Theory]
    [InlineData(2000, "Wide")]
    [InlineData(MediaToolbarLayout.ReducedWidth, "Wide")]
    [InlineData(MediaToolbarLayout.ReducedWidth - 1, "Reduced")]
    [InlineData(MediaToolbarLayout.CompactWidth, "Reduced")]
    [InlineData(MediaToolbarLayout.CompactWidth - 1, "Compact")]
    [InlineData(300, "Compact")]
    [InlineData(0, "Wide")] // not measured yet
    [InlineData(double.NaN, "Wide")]
    [InlineData(double.PositiveInfinity, "Wide")]
    public void TheToolbarLevelFollowsThePageWidth(double width, string expected) =>
        Assert.Equal(Enum.Parse<MediaToolbarLayout.Level>(expected), MediaToolbarLayout.For(width));

    [Theory]
    [InlineData(800, 82, 280, true)]
    [InlineData(1280, 100, 440, true)]
    [InlineData(1920, 100, 520, true)]
    [InlineData(616, 42, 244, true)]
    [InlineData(616, 74, 280, false)]
    [InlineData(316, 42, 244, false)]
    public void FitUsesTheMeasuredQueryAndViewGroups(double width, double query, double view, bool fits) =>
        Assert.Equal(fits, MediaToolbarLayout.Fits(width, query, view));

    [Fact]
    public void TheCompactToolbarShrinksOnlyTheSortCriterion()
    {
        Assert.Equal(240, MediaToolbarLayout.SearchMinWidth);
        Assert.Equal(690, MediaToolbarLayout.SearchMaxWidth);
        Assert.Equal(24, MediaToolbarLayout.GroupGap);
        Assert.Equal(160, MediaToolbarLayout.SortMin(MediaToolbarLayout.Level.Wide));
        Assert.Equal(160, MediaToolbarLayout.SortMin(MediaToolbarLayout.Level.Reduced));
        Assert.Equal(120, MediaToolbarLayout.SortMin(MediaToolbarLayout.Level.Compact));
        Assert.True(MediaToolbarLayout.ShowsSortLabel(MediaToolbarLayout.Level.Wide));
        Assert.True(MediaToolbarLayout.ShowsSortLabel(MediaToolbarLayout.Level.Reduced));
        Assert.False(MediaToolbarLayout.ShowsSortLabel(MediaToolbarLayout.Level.Compact));
    }

    [Fact]
    public void FindingAndOrderingStayOnTheToolbarWhileManagementDefaultsToTheMenu()
    {
        foreach (WorkView view in WorkViewSetting.All)
        {
            foreach (string id in new[] { "media.search", "media.filter.toggle", "media.sort", "media.toolbar.tag-list", "media.toolbar.panel" })
                Assert.Equal(Presence.Required, WorkViewPolicy.Get(id).For(view));
            foreach (string id in new[] { "media.toolbar.focus", "media.toolbar.refresh", "media.toolbar.collections", "media.toolbar.trash" })
                Assert.Equal(Presence.Overflow, WorkViewPolicy.Get(id).For(view));
            Assert.Equal(Presence.Direct, WorkViewPolicy.Get("media.toolbar.layout").For(view));
            Assert.Equal(Presence.Overflow, WorkViewPolicy.Get("media.toolbar.managed-images").For(view));
        }
    }

    [Fact]
    public void ThePinnedCollectionsActionAndRightAlignedSortSurviveResizingTo800() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        const string collections = "media.toolbar.collections", refresh = "media.toolbar.refresh";
        string previousLayout = ToolbarCustomization.Current.Format();
        string previousLanguage = Texts.Language;
        var savedLayout = new ToolbarLayout(ToolbarLabels.Text, [collections],
            [new(collections, ToolbarPlacement.Bar, Pinned: true), new(refresh, ToolbarPlacement.Menu, Pinned: false)]);
        MediaPage page = new(_ => throw new InvalidOperationException("The toolbar does not read media."));
        Window window = new() { Content = page, Width = 800, Height = 750 };
        try
        {
            Texts.SetLanguage("de");
            ToolbarCustomization.Load(ToolbarLayoutSet.Empty.With(ToolbarCustomizer.MediaBarKey, savedLayout).Format());
            Assert.True(ToolbarCustomization.Current.ChoiceOf(collections)!.Pinned);
            page.AttachCollections(new MediaCollectionStore(lease));
            page.IsAvailable = true;
            page.RestoreSort(MediaLibrarySort.ByThread, MediaLibrarySortDirection.Reversed);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            foreach (int width in new[] { 800, 960, 1280, 1920, 960, 800 })
            {
                BooruReviewTestPlatform.Resize(window, width);
                Button pin = Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == "MediaCollections");
                Assert.True(pin.IsEffectivelyVisible);
                Assert.DoesNotContain(collections, page.HeaderMoreIds);
                Assert.Contains(refresh, page.HeaderMoreIds);

                Grid toolbar = page.ToolbarRow;
                var sort = Assert.Single(toolbar.GetVisualDescendants().OfType<PrefixedComboBox>(), child => child.Name == "MediaSort");
                var filter = Assert.Single(toolbar.GetVisualDescendants().OfType<Button>(), child => child.Name == "MediaFilters");
                var direction = Assert.Single(toolbar.GetVisualDescendants().OfType<Button>(), child => child.Name == "MediaSortDirection");
                Assert.Equal("Erfasst", Assert.IsType<MediaPage.SortChoice>(sort.SelectedItem).Label);
                Assert.Equal(MediaLibrarySortDirection.Reversed, page.SortDirection);
                Assert.True(direction.IsEffectivelyVisible);
                if (width == 1920)
                {
                    Assert.True(sort.PrefixDrawn);
                    Assert.Contains(sort.GetVisualDescendants().OfType<Border>(), b => MenuIcons.KeyOf(b) == "list" && b.Bounds.Width > 0);
                    var search = Assert.Single(toolbar.GetVisualDescendants().OfType<SearchBox>(), child => child.Name == "MediaNameFilter");
                    Assert.True(search.Bounds.Width > MediaToolbarLayout.SearchMaxWidth);
                }
                double criterionRight = sort.TranslatePoint(new Point(sort.Bounds.Width, 0), toolbar)!.Value.X;
                double directionLeft = direction.TranslatePoint(default, toolbar)!.Value.X;
                double directionRight = directionLeft + direction.Bounds.Width;
                double filterRight = filter.TranslatePoint(new Point(filter.Bounds.Width, 0), toolbar)!.Value.X;
                Assert.Equal(8d, sort.TranslatePoint(default, toolbar)!.Value.X - filterRight, 0.5);
                Assert.True(criterionRight <= directionLeft + 0.5);
                // Order follows search and filter; the page menu and the panel switches end the row.
                var more = Assert.Single(toolbar.GetVisualDescendants().OfType<Button>(), child => child.Name == "MediaMore");
                Assert.True(more.IsEffectivelyVisible);
                Control header = Assert.IsAssignableFrom<Control>(more.Parent);
                double moreLeftInHeader = more.TranslatePoint(default, header)!.Value.X;
                Assert.Equal(more.Width, more.Bounds.Width);
                Assert.True(moreLeftInHeader >= 0);
                Assert.Equal(header.Bounds.Width, moreLeftInHeader + more.Bounds.Width, 0.5);
                Assert.True(directionRight <= pin.TranslatePoint(default, toolbar)!.Value.X + 0.5);
                Assert.True(pin.TranslatePoint(new Point(pin.Bounds.Width, 0), toolbar)!.Value.X
                    <= more.TranslatePoint(default, toolbar)!.Value.X + 0.5);
                Control switches = Assert.IsAssignableFrom<Control>(page.BooruModeButton.Parent);
                Assert.InRange(switches.TranslatePoint(new Point(switches.Bounds.Width, 0), toolbar)!.Value.X,
                    toolbar.Bounds.Width - 1, toolbar.Bounds.Width + 1);
            }
        }
        finally
        {
            window.Close();
            page.EndLifetime();
            ToolbarCustomization.Load(previousLayout);
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void BothCapturePreferencesUseOneVisibleCriterionAndKeepTheirDirection() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new InvalidOperationException("The sort options do not read the library."));
        Window window = new() { Content = page, Width = 1280, Height = 720 };
        int writes = 0;
        page.SaveSortAsync = (_, _) => { writes++; return Task.CompletedTask; };
        try
        {
            window.Show();
            window.UpdateLayout();
            PrefixedComboBox sort = Assert.Single(page.GetVisualDescendants().OfType<PrefixedComboBox>(),
                control => control.Name == "MediaSort");
            Assert.Equal(Enum.GetValues<MediaLibrarySort>().Length - 1, sort.Items.Count);
            Assert.DoesNotContain(sort.Items.OfType<MediaPage.SortChoice>(), choice => choice.Value == MediaLibrarySort.ByThread);
            var capture = Assert.Single(sort.Items.OfType<MediaPage.SortChoice>(), choice => choice.Value == MediaLibrarySort.Captured);
            Assert.Equal(Texts.T("media.sort.captured"), capture.Label);
            foreach (MediaLibrarySort legacy in new[] { MediaLibrarySort.ByThread, MediaLibrarySort.Captured })
                foreach (MediaLibrarySortDirection direction in Enum.GetValues<MediaLibrarySortDirection>())
                {
                    page.RestoreSort(legacy, direction);
                    Assert.Same(capture, sort.SelectedItem);
                    Assert.Equal(legacy, page.Sort);
                    Assert.Equal(direction, page.SortDirection);
                    Assert.Equal(Texts.T("media.sort.captured.tip"), Avalonia.Controls.ToolTip.GetTip(sort));
                }
            Assert.Equal(0, writes);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void EveryBundledLanguageTranslatesTheMissingFilesChip()
    {
        string english = BuiltInCatalog.English["media.filter.missingChip"];
        Assert.Equal("Including missing files", english);
        Assert.NotEqual(english, BuiltInCatalog.German["media.filter.missingChip"]);
        foreach (string code in new[] { "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" })
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument document = JsonDocument.Parse(stream);
            string? text = document.RootElement.GetProperty("strings").GetProperty("media.filter.missingChip").GetString();
            Assert.False(string.IsNullOrWhiteSpace(text), code);
            Assert.NotEqual(english, text);
        }
    }

    // The search tooltip was one 240 character run that wrapped to six or more lines at the 360 dip tooltip width (WorkspaceStyles: ToolTip MaxWidth,
    // wrapping TextBlock) and reached into the selection bar. Now the heading, the syntax in three short lines and one closing sentence: five lines.
    // The heading names what free words search (file name, thread, board, source; review 15.11.2026) and fits one tooltip line.
    [Fact]
    public void TheSearchTooltipListsTheFilterSyntaxInThreeShortLinesInEveryLanguage()
    {
        Dictionary<string, string> tips = new() { ["en"] = BuiltInCatalog.English["media.query.tip"], ["de"] = BuiltInCatalog.German["media.query.tip"] };
        foreach (string code in new[] { "es", "fr", "ru", "zh-Hans", "ja", "ko", "pt-BR", "cs", "it", "pl" })
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument document = JsonDocument.Parse(stream);
            tips[code] = document.RootElement.GetProperty("strings").GetProperty("media.query.tip").GetString()!;
        }
        foreach ((string code, string tip) in tips)
        {
            string[] lines = tip.Split('\n');
            Assert.True(lines.Length == 5, code + ": heading, three syntax lines, closing sentence: " + lines.Length);
            Assert.All(lines[1..4], line => Assert.True(line.Length <= 40, code + ": a syntax line must fit the 360 dip tooltip without wrapping: " + line));
            string syntax = string.Join(" ", lines[1..4]);
            foreach (string token in new[] { "type:video", "sound:none", "source:4chan", "board:g", "rating:>=3", "fav", "missing", "untagged", "thread:1234" })
                Assert.Contains(token, syntax);
            Assert.True(lines[0].Length <= 42, code + ": the heading must fit one tooltip line: " + lines[0]);
            Assert.True(tip.Length <= 230, code + ": the tooltip must stay short: " + tip.Length);
            Assert.DoesNotContain("  ", tip);
        }
        string styles = Source("Desktop/WorkspaceStyles.axaml");
        Assert.Contains("<Style Selector=\"ToolTip\"><Setter Property=\"MaxWidth\" Value=\"360\" /></Style>", styles); // the global tooltip width this one reuses
    }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

}
