using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.DesktopTests.DesignLint;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaRejectBadgeUnitTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
    private static readonly Size SmallestFilmstripTile = new(Config.GalleryFilmstripHeightMinimum, Config.GalleryFilmstripHeightMinimum);

    public MediaRejectBadgeUnitTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        MediaBadgeLimits defaults = MediaBadgeLimits.Default;
        MediaBadgeLimits.Configure(defaults.CollapseBelow, defaults.HideBelow, defaults.MaxPerCorner);
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        MediaBadgeLimits defaults = MediaBadgeLimits.Default;
        MediaBadgeLimits.Configure(defaults.CollapseBelow, defaults.HideBelow, defaults.MaxPerCorner);
    }

    [Fact]
    public void RejectedBadgeHasDistinctMaskTopRightCornerHighPriorityAndWhiteInk()
    {
        MediaBadge badge = Assert.Single(MediaBadgeModel.Resolve(new MediaBadgeState(Rejected: true), MediaBadgeOptions.Default));
        Assert.Equal(MediaBadgeId.Rejected, badge.Id);
        Assert.Equal(MediaBadgeCorner.TopRight, badge.Corner);
        Assert.Equal(2, badge.Priority);
        Assert.Equal(MediaBadgeIcons.Rejected, badge.Icon);
        Assert.Equal("x", badge.Icon);
        Assert.Null(badge.Label);

        Assert.Contains(MediaBadgeIcons.Rejected, MediaBadgeIcons.Masks);
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "Assets", "icons", "feather", "masks", MediaBadgeIcons.Rejected + ".png")));
        foreach (string other in new[]
            {
                MediaBadgeIcons.Missing, MediaBadgeIcons.Favorite, MediaBadgeIcons.Queued,
                MediaBadgeIcons.Done, MediaBadgeIcons.Skipped, MediaBadgeIcons.Rating, MediaBadgeIcons.Booru
            })
            Assert.NotEqual(other, MediaBadgeIcons.Rejected);

        Assert.Equal(VideoPlayMark.GlyphColor, MediaBadgeLayout.IconColor(MediaBadgeId.Rejected));
        Assert.Equal(VideoPlayMark.GlyphColor, MediaBadgeLayout.CurrentIconColor(MediaBadgeId.Rejected));

        // Top-right priority: Rejected outranks Queued (4) and Booru (8) in full, tight-capacity and dot modes.
        MediaBadgeState crowdedTopRight = new(Rejected: true, Queued: true, Booru: true);
        MediaBadgePlan full = MediaBadgeLayout.Plan(crowdedTopRight, new Size(160, 120), MediaBadgeOptions.MediaPage, MediaBadgeLimits.Default);
        Assert.Equal([MediaBadgeId.Rejected, MediaBadgeId.Queued], full.Badges.Select(placed => placed.Badge.Id).ToArray());
        Assert.True(full.Badges[0].Bounds.Right > full.Badges[1].Bounds.Right);

        MediaBadgePlan single = MediaBadgeLayout.Plan(crowdedTopRight, new Size(160, 120), MediaBadgeOptions.MediaPage, new MediaBadgeLimits(48, 32, 1));
        Assert.Equal(MediaBadgeId.Rejected, Assert.Single(single.Badges).Badge.Id);

        MediaBadgePlan dots = MediaBadgeLayout.Plan(crowdedTopRight, new Size(40, 40), MediaBadgeOptions.MediaPage, MediaBadgeLimits.Default);
        Assert.Equal(MediaBadgeMode.Dots, dots.Mode);
        PlacedBadge dot = Assert.Single(dots.Badges);
        Assert.True(dot.Dot);
        Assert.Equal(MediaBadgeId.Rejected, dot.Badge.Id);

        // Even on the smallest 48 dip filmstrip tile with other marks, Rejected stays inside bounds without overlap.
        MediaBadgeState filmstripCrowded = new(Favorite: true, Rating: 4, Kind: MediaBadgeKind.Video,
            Duration: TimeSpan.FromSeconds(2), TagCount: 0, Rejected: true);
        MediaBadgePlan small = MediaBadgeLayout.Plan(filmstripCrowded, SmallestFilmstripTile,
            MediaBadgeOptions.FilmstripWith(true), MediaBadgeLimits.Default);
        PlacedBadge[] chips = small.Badges.Where(placed => placed.Badge.Id != MediaBadgeId.PlayMark).ToArray();
        Assert.Contains(chips, placed => placed.Badge.Id == MediaBadgeId.Rejected);
        Rect bounds = new(default, SmallestFilmstripTile);
        foreach (PlacedBadge chip in chips)
            Assert.True(bounds.Contains(chip.Bounds.TopLeft) && bounds.Contains(chip.Bounds.BottomRight), chip.Badge.Id.ToString());
        for (int a = 0; a < chips.Length; a++)
            for (int b = a + 1; b < chips.Length; b++)
                Assert.False(chips[a].Bounds.Intersects(chips[b].Bounds), $"{chips[a].Badge.Id} overlaps {chips[b].Badge.Id}");
    }

    [Fact]
    public void RejectedBadgeAccessibleNameIsDistinctAndTranslatedInAllTwelveLanguages()
    {
        Texts.SetLanguage("en");
        string english = MediaBadgeText.Describe(new MediaBadgeState(Rejected: true));
        Assert.Equal("In trash", english);
        Assert.Equal("In trash · Favorite · Video 0:09",
            MediaBadgeText.Describe(new MediaBadgeState(Favorite: true, Kind: MediaBadgeKind.Video, Duration: TimeSpan.FromSeconds(9), Rejected: true)));

        string[] allLanguages = [.. new[] { "en", "de" }, .. Texts.BundledPackCodes()];
        Assert.Equal(12, allLanguages.Length);
        foreach (string code in allLanguages)
        {
            Texts.SetLanguage(code);
            string rejected = MediaBadgeText.Describe(new MediaBadgeState(Rejected: true));
            string selected = Texts.T("media.tile.selected");
            string skipped = Texts.T("media.badge.tagging.skipped");
            string missing = Texts.T("media.badge.missing");

            Assert.False(string.IsNullOrWhiteSpace(rejected), code);
            Assert.NotEqual("mediaTrash.inTrash", rejected);
            if (!string.Equals(code, "en", StringComparison.Ordinal))
                Assert.NotEqual(english, rejected);

            string[] distinct = [rejected, selected, skipped, missing];
            Assert.Equal(distinct.Length, distinct.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            string filmstripName = GalleryFilmstrip.TileName(2, 10, "sample.png",
                new MediaBadgeState(Rejected: true), MediaBadgeOptions.Filmstrip);
            Assert.Contains(rejected, filmstripName, StringComparison.Ordinal);

            string cached = MediaBadgeSentences.Get(new MediaBadgeState(Rejected: true), MediaBadgeOptions.MediaPage);
            Assert.Equal(rejected, cached);
            Assert.Same(cached, MediaBadgeSentences.Get(new MediaBadgeState(Rejected: true), MediaBadgeOptions.MediaPage));
        }

        // Live language switch updates cached sentence immediately.
        Texts.SetLanguage("de");
        Assert.Equal("Im Papierkorb", MediaBadgeSentences.Get(new MediaBadgeState(Rejected: true), MediaBadgeOptions.Filmstrip));
        Texts.SetLanguage("en");
        Assert.Equal("In trash", MediaBadgeSentences.Get(new MediaBadgeState(Rejected: true), MediaBadgeOptions.Filmstrip));
    }

    [Fact]
    public void FilmstripFlagModelPreservesDeletionMarkEvenWhenOptionalFlagsAreOff()
    {
        List<FilmstripFlagKinds> optionalReads = [];
        GalleryEntry marked = GalleryEntryOf("marked.png", 'a');
        GalleryEntry kept = GalleryEntryOf("kept.png", 'b');
        FilmstripFlagModel model = new()
        {
            Source = (_, kinds) => { optionalReads.Add(kinds); return new FilmstripFlagFacts(Favorite: true, Rating: 5, Untagged: true); },
            RejectSource = entry => ReferenceEquals(entry, marked)
        };

        Assert.True(model.Configure(new FilmstripFlagSettings(Favorite: false, Rating: false, Untagged: FilmstripUntaggedMode.Off)));
        Assert.Equal(FilmstripFlagKinds.None, model.Shown);

        MediaBadgeState markedState = model.StateFor(marked, default);
        MediaBadgeState keptState = model.StateFor(kept, default);
        Assert.Empty(optionalReads);
        Assert.Equal(new MediaBadgeState(Rejected: true), markedState);
        Assert.Equal(default, keptState);

        // Compose preserves facts.Rejected even when optional flags are None.
        Assert.Equal(new MediaBadgeState(Rejected: true),
            FilmstripFlagModel.Compose(default, new FilmstripFlagFacts(Favorite: true, Rating: 4, Untagged: true, Rejected: true), FilmstripFlagKinds.None));

        // FilmstripFlagSources tracks deletion-mark revision independently of optional flags.
        object tags = new(), favorites = new(), ratings = new();
        FilmstripFlagSources rev1 = new(tags, favorites, ratings, RejectRevision: 1);
        FilmstripFlagSources rev2 = new(tags, favorites, ratings, RejectRevision: 2);
        Assert.True(rev1.SameFlags(rev2));
        Assert.False(rev1.Same(rev2));
        Assert.True(rev1.Same(new FilmstripFlagSources(tags, favorites, ratings, RejectRevision: 1)));
    }

    [Fact]
    public void MediaLibraryTileViewBadgeIsDisplayOnlyShiftsSelectionCheckRecyclesCleanlyAndAllocatesNothing() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryEntry markedEntry = LibraryEntry("marked.png", 'a');
        MediaLibraryEntry cleanEntry = LibraryEntry("clean.png", 'b');
        MediaLibraryEntry missingEntry = markedEntry with { Presence = MediaLibraryPresence.Missing };
        MediaLibraryEntry previewEntry = markedEntry with { Variant = ArchivePreviewMedia.Variant };

        // Unstable identities (missing file, preview-only) never receive a deletion-mark badge.
        Assert.False(MediaLibraryBadges.ForRow(Row(missingEntry), queued: false, rejected: true).Rejected);
        Assert.False(MediaLibraryBadges.ForRow(Row(previewEntry), queued: false, rejected: true).Rejected);

        HashSet<MediaLibraryEntry> rejected = new(ReferenceEqualityComparer.Instance) { markedEntry };
        int tagEdits = 0, taggingOpens = 0;
        MediaLibraryTileView view = new()
        {
            IsRejected = rejected.Contains,
            EditTags = (_, _) => tagEdits++,
            OpenTagging = () => taggingOpens++,
            CanOpenTagging = () => true,
            DataContext = Row(markedEntry)
        };
        ListBoxItem container = new() { Content = view, IsSelected = true };
        Window window = new() { Width = 500, Height = 400, Content = container, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(view.Badges.State.Rejected);
            PlacedBadge badge = Assert.Single(view.Badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);
            Assert.Equal(MediaBadgeCorner.TopRight, badge.Badge.Corner);
            Assert.Contains("In trash", AutomationProperties.GetName(view) ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("In trash", AutomationProperties.GetHelpText(view) ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("In trash", ToolTip.GetTip(view) as string ?? string.Empty, StringComparison.Ordinal);

            // Selection check shifts left of the TopRight deletion-mark badge so Selected and Marked never overlap.
            Border check = Assert.Single(view.GetVisualDescendants().OfType<Border>(), control => control.Name == "MediaTileSelected");
            Assert.True(check.IsVisible);
            Assert.True(check.Bounds.Right < badge.Bounds.Left, $"selection check {check.Bounds} overlapped badge {badge.Bounds}");

            // Hiding caption parts in the Layout menu never hides the deletion-mark badge.
            view.Appearance = MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.None);
            window.UpdateLayout();
            Assert.True(view.Badges.State.Rejected);
            Assert.Contains(view.Badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);

            // The badge is display-only: no hit zone, no click action, no accidental tag/queue/cleanup activation.
            Assert.False(view.IsBadgeAction(MediaBadgeId.Rejected));
            Assert.Null(view.Badges.ZoneAt(badge.Bounds.Center));
            view.OnBadgeActivated(MediaBadgeId.Rejected);
            Assert.Equal(0, tagEdits);
            Assert.Equal(0, taggingOpens);

            // Live refresh without rebinding removes the mark when unmarked.
            Assert.True(view.Badges.IsMeasureValid);
            Assert.True(check.IsMeasureValid);
            rejected.Remove(markedEntry);
            view.RefreshRejectBadge();
            Assert.True(view.Badges.IsMeasureValid);
            Assert.True(check.IsMeasureValid);
            Assert.False(view.Badges.State.Rejected);
            Assert.DoesNotContain(view.Badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);
            Assert.DoesNotContain("In trash", AutomationProperties.GetName(view) ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("In trash", AutomationProperties.GetHelpText(view) ?? string.Empty, StringComparison.Ordinal);

            // Re-mark, then recycle the container onto an unmarked entry: zero stale mark inherited.
            rejected.Add(markedEntry);
            view.RefreshRejectBadge();
            Assert.True(view.Badges.State.Rejected);
            view.DataContext = Row(cleanEntry);
            window.UpdateLayout();
            Assert.False(view.Badges.State.Rejected);
            Assert.DoesNotContain(view.Badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);
            Assert.DoesNotContain("In trash", AutomationProperties.GetName(view) ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("In trash", ToolTip.GetTip(view) as string ?? string.Empty, StringComparison.Ordinal);

            // Unbinding clears badges and accessible text completely.
            view.DataContext = null;
            Assert.Equal(default, view.Badges.State);
            Assert.Equal(string.Empty, view.BadgeDescription);

            // Unchanged RefreshRejectBadge allocates nothing over repeated calls.
            view.DataContext = Row(markedEntry);
            for (int warm = 0; warm < 8; warm++) view.RefreshRejectBadge();
            string sentence = view.BadgeDescription;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++) view.RefreshRejectBadge();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Same(sentence, view.BadgeDescription);
            Assert.True(allocated < 16 * 1024, $"2000 unchanged reject badge refreshes allocated {allocated} bytes.");
        }
        finally { window.Close(); }
    });

    [Fact]
    public void FilmstripWindowRefreshesOnlyVisibleTilesRecyclesCleanlyAndHonorsContentBoundary() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        GalleryEntry[] entries = Enumerable.Range(0, 30)
            .Select(i => GalleryEntryOf($"item-{i:00}.png", (char)('a' + (i % 6))))
            .ToArray();
        HashSet<int> marked = [0, 20];
        HashSet<int> blocked = [];
        List<int> queried = [];
        Dictionary<GalleryEntry, int> indexOf = entries.Select((entry, index) => (entry, index))
            .ToDictionary(pair => pair.entry, pair => pair.index, (IEqualityComparer<GalleryEntry>)ReferenceEqualityComparer.Instance);

        GalleryFilmstrip strip = new()
        {
            ThumbnailLoader = (_, _, _) => Task.FromResult<Bitmap?>(null),
            AllowsMedia = entry => !blocked.Contains(indexOf[entry]),
            RejectSource = entry =>
            {
                int idx = indexOf[entry];
                queried.Add(idx);
                return marked.Contains(idx);
            }
        };
        strip.ConfigureFlags(new FilmstripFlagSettings(Favorite: false, Rating: false, Untagged: FilmstripUntaggedMode.Off));
        Window window = new() { Width = 400, Height = 120, Content = strip, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            strip.SetEntries(entries, entries.Length);
            strip.SetCurrent(0);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.True(strip.LiveTileIndices.Count > 0 && strip.LiveTileIndices.Count < 10);
            Assert.Contains(0, strip.LiveTileIndices);
            Assert.DoesNotContain(20, strip.LiveTileIndices);
            Assert.DoesNotContain(20, queried);

            // Tile 0 has the deletion-mark badge, accessible name and tooltip even with all optional flags off.
            Control tile0 = Assert.IsAssignableFrom<Control>(strip.TileControl(0));
            Control tile1 = Assert.IsAssignableFrom<Control>(strip.TileControl(1));
            MediaBadgeView badges0 = Assert.Single(tile0.GetVisualDescendants().OfType<MediaBadgeView>());
            MediaBadgeView badges1 = Assert.Single(tile1.GetVisualDescendants().OfType<MediaBadgeView>());
            Assert.True(badges0.State.Rejected);
            Assert.Contains(badges0.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);
            Assert.Contains("In trash", AutomationProperties.GetName(tile0) ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("In trash", ToolTip.GetTip(tile0) as string ?? string.Empty, StringComparison.Ordinal);
            Assert.False(badges1.State.Rejected);
            Assert.DoesNotContain("In trash", AutomationProperties.GetName(tile1) ?? string.Empty, StringComparison.Ordinal);

            // Live refresh touches only the realized visible window, never offscreen tiles.
            queried.Clear();
            marked.Add(1);
            strip.RefreshRejects();
            Assert.All(queried, idx => Assert.Contains(idx, strip.LiveTileIndices));
            Assert.DoesNotContain(20, queried);
            Assert.True(badges1.State.Rejected);
            Assert.Contains("In trash", AutomationProperties.GetName(tile1) ?? string.Empty, StringComparison.Ordinal);

            // Scroll far ahead so pooled tiles from 0 and 1 are recycled onto 18..25.
            double offset = GalleryFilmstripPlan.CentreOffset(20, entries.Length, strip.TileSize, strip.ViewportWidth, strip.TileGapSize);
            strip.ScrollTo(offset);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain(0, strip.LiveTileIndices);
            Assert.Contains(20, strip.LiveTileIndices);
            Control tile20 = Assert.IsAssignableFrom<Control>(strip.TileControl(20));
            MediaBadgeView badges20 = Assert.Single(tile20.GetVisualDescendants().OfType<MediaBadgeView>());
            Assert.True(badges20.State.Rejected);
            Assert.Contains("In trash", AutomationProperties.GetName(tile20) ?? string.Empty, StringComparison.Ordinal);

            // Every other visible unmarked tile (reused from the recycled pool) carries zero stale mark.
            foreach (int liveIndex in strip.LiveTileIndices.Where(i => i != 20))
            {
                Control otherTile = Assert.IsAssignableFrom<Control>(strip.TileControl(liveIndex));
                MediaBadgeView otherBadges = Assert.Single(otherTile.GetVisualDescendants().OfType<MediaBadgeView>());
                Assert.False(otherBadges.State.Rejected, $"recycled tile {liveIndex} inherited stale reject badge");
                Assert.DoesNotContain("In trash", AutomationProperties.GetName(otherTile) ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain("In trash", ToolTip.GetTip(otherTile) as string ?? string.Empty, StringComparison.Ordinal);
            }

            // Live language switch updates the realized filmstrip tile's accessible name.
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Im Papierkorb", AutomationProperties.GetName(tile20) ?? string.Empty, StringComparison.Ordinal);
            Texts.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();

            // Content boundary revocation immediately clears the reject badge on tile 20.
            blocked.Add(20);
            strip.RefreshRejects();
            Assert.False(strip.BadgeStateAt(20).Rejected);
            Assert.False(badges20.State.Rejected);
            Assert.DoesNotContain("In trash", AutomationProperties.GetName(tile20) ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("In trash", ToolTip.GetTip(tile20) as string ?? string.Empty, StringComparison.Ordinal);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Q3CFilesPassDesignLintUseWorkspaceMetricsAndKeepPlatformShortcutsIntact()
    {
        string root = RepoRoot();
        double[] scale = DesignLintScanner.ReadTypeScale(Path.Combine(root, DesignLintScanner.StylesFile));
        string[] files =
        [
            "Desktop/Controls/MediaBadges.cs",
            "Desktop/Controls/GalleryFilmstripFlags.cs",
            "Desktop/Controls/GalleryFilmstrip.cs",
            "Desktop/GalleryViewer.Filmstrip.cs",
            "Desktop/GalleryViewer.Trash.cs",
            "Desktop/Shell/MainWindow.GalleryFilmstrip.cs",
            "Desktop/MediaLibraryBadges.cs",
            "Desktop/MediaLibraryTileView.cs",
            "Desktop/MediaLibraryTileView.Affordances.cs",
            "Desktop/Views/Media/MediaPage.Trash.cs",
            "Desktop/Views/Media/MediaPage.ContentBoundary.cs"
        ];
        foreach (string relative in files)
        {
            string content = File.ReadAllText(Path.Combine(root, relative));
            Assert.Empty(DesignLintScanner.ScanFile(relative, content, scale));
        }

        Assert.Contains("_appearance.Gap / 2", File.ReadAllText(Path.Combine(root, "Desktop/MediaLibraryTileView.cs")), StringComparison.Ordinal);
        Assert.Contains("Config.MediaTileGapDefault", File.ReadAllText(Path.Combine(root, "Desktop/MediaPageLayout.cs")), StringComparison.Ordinal);
        Assert.Contains("WorkspaceMetrics.InputHeight", File.ReadAllText(Path.Combine(root, "Desktop/Views/Media/MediaPage.Toolbar.cs")), StringComparison.Ordinal);

        Assert.DoesNotContain(CommandCatalog.All, command => command.Id.StartsWith("gallery.delete-mark.", StringComparison.Ordinal));
        foreach (ShortcutPlatform platform in new[] { ShortcutPlatform.MacOS, ShortcutPlatform.Windows, ShortcutPlatform.Linux })
        {
            EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
            KeyGesture remove = ShortcutGesture.Parse(platform == ShortcutPlatform.MacOS ? "Primary+Back" : "Delete").Resolve(platform);
            Assert.True(bindings.Matches(new KeyEventArgs { Key = remove.Key, KeyModifiers = remove.KeyModifiers }, "tagging.remove", "tagging"));
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.X }, "video.speed-down"));
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Back }, "tags.queue.back"));
            if (platform == ShortcutPlatform.MacOS)
            {
                Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.Back, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift },
                    CommandCatalog.RetiredArchiveDelete, "archive"));
                Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.Back }, "tagging.remove", "tagging"));
            }
        }
    }

    private static string RepoRoot([CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../.."));

    private static GalleryEntry GalleryEntryOf(string file, char sha)
    {
        string directory = Path.Combine(Path.GetTempPath(), "q3c-filmstrip-fixture");
        string hash = new(sha, 64);
        MediaAssetReference asset = new(hash + file, file, "original", file, Path.Combine(directory, file), 3, hash, "https://offline.invalid/" + file, file, true);
        MediaAssetSnapshot snapshot = new(directory, MediaManifestStatus.Available, 3, "fixture", [asset]);
        return new GalleryEntry(new GalleryAssetKey(new ResourceId("test", "gallery", "1"), directory, asset.AssetId), snapshot, asset, null, null, false, false);
    }

    private static MediaLibraryEntry LibraryEntry(string name, char sha)
    {
        string directory = Path.Combine(Path.GetTempPath(), "q3c-library-fixture");
        string hash = new(sha, 64);
        return new(new ResourceId("s", "b", "1"), "T1", 1, Day, Day, "1", 1, null, 0, "att-v1:" + hash,
            directory, "asset-" + sha, hash, 10, "m-" + sha, "original", name, SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
    }

    private static MediaLibraryTileRow Row(MediaLibraryEntry entry) =>
        new(new MediaLibraryTile(entry, [entry]), 0, e =>
            new MediaLibraryEntryState(MediaLibraryFlag.No, true, null, true, Array.Empty<string>(), Array.Empty<string>(), MediaTagSubjects.Of(e)));
}
