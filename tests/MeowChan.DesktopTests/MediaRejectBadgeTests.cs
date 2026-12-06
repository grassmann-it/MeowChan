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
        Assert.Equal("Marked for deletion", english);
        Assert.Equal("Marked for deletion · Favorite · Video 0:09",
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
            Assert.NotEqual("gallery.deleteMark.badge", rejected);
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
        Assert.Equal("Zum Löschen vorgemerkt", MediaBadgeSentences.Get(new MediaBadgeState(Rejected: true), MediaBadgeOptions.Filmstrip));
        Texts.SetLanguage("en");
        Assert.Equal("Marked for deletion", MediaBadgeSentences.Get(new MediaBadgeState(Rejected: true), MediaBadgeOptions.Filmstrip));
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
            Assert.Contains("Marked for deletion", AutomationProperties.GetName(view) ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("Marked for deletion", AutomationProperties.GetHelpText(view) ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("Marked for deletion", ToolTip.GetTip(view) as string ?? string.Empty, StringComparison.Ordinal);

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
            rejected.Remove(markedEntry);
            view.RefreshRejectBadge();
            Assert.False(view.Badges.State.Rejected);
            Assert.DoesNotContain(view.Badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);
            Assert.DoesNotContain("Marked for deletion", AutomationProperties.GetName(view) ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("Marked for deletion", AutomationProperties.GetHelpText(view) ?? string.Empty, StringComparison.Ordinal);

            // Re-mark, then recycle the container onto an unmarked entry: zero stale mark inherited.
            rejected.Add(markedEntry);
            view.RefreshRejectBadge();
            Assert.True(view.Badges.State.Rejected);
            view.DataContext = Row(cleanEntry);
            window.UpdateLayout();
            Assert.False(view.Badges.State.Rejected);
            Assert.DoesNotContain(view.Badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);
            Assert.DoesNotContain("Marked for deletion", AutomationProperties.GetName(view) ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("Marked for deletion", ToolTip.GetTip(view) as string ?? string.Empty, StringComparison.Ordinal);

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
            Assert.Contains("Marked for deletion", AutomationProperties.GetName(tile0) ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("Marked for deletion", ToolTip.GetTip(tile0) as string ?? string.Empty, StringComparison.Ordinal);
            Assert.False(badges1.State.Rejected);
            Assert.DoesNotContain("Marked for deletion", AutomationProperties.GetName(tile1) ?? string.Empty, StringComparison.Ordinal);

            // Live refresh touches only the realized visible window, never offscreen tiles.
            queried.Clear();
            marked.Add(1);
            strip.RefreshRejects();
            Assert.All(queried, idx => Assert.Contains(idx, strip.LiveTileIndices));
            Assert.DoesNotContain(20, queried);
            Assert.True(badges1.State.Rejected);
            Assert.Contains("Marked for deletion", AutomationProperties.GetName(tile1) ?? string.Empty, StringComparison.Ordinal);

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
            Assert.Contains("Marked for deletion", AutomationProperties.GetName(tile20) ?? string.Empty, StringComparison.Ordinal);

            // Every other visible unmarked tile (reused from the recycled pool) carries zero stale mark.
            foreach (int liveIndex in strip.LiveTileIndices.Where(i => i != 20))
            {
                Control otherTile = Assert.IsAssignableFrom<Control>(strip.TileControl(liveIndex));
                MediaBadgeView otherBadges = Assert.Single(otherTile.GetVisualDescendants().OfType<MediaBadgeView>());
                Assert.False(otherBadges.State.Rejected, $"recycled tile {liveIndex} inherited stale reject badge");
                Assert.DoesNotContain("Marked for deletion", AutomationProperties.GetName(otherTile) ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain("Marked for deletion", ToolTip.GetTip(otherTile) as string ?? string.Empty, StringComparison.Ordinal);
            }

            // Live language switch updates the realized filmstrip tile's accessible name.
            Texts.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Zum Löschen vorgemerkt", AutomationProperties.GetName(tile20) ?? string.Empty, StringComparison.Ordinal);
            Texts.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();

            // Content boundary revocation immediately clears the reject badge on tile 20.
            blocked.Add(20);
            strip.RefreshRejects();
            Assert.False(strip.BadgeStateAt(20).Rejected);
            Assert.False(badges20.State.Rejected);
            Assert.DoesNotContain("Marked for deletion", AutomationProperties.GetName(tile20) ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("Marked for deletion", ToolTip.GetTip(tile20) as string ?? string.Empty, StringComparison.Ordinal);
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
            "Desktop/GalleryViewer.Reject.cs",
            "Desktop/Shell/MainWindow.GalleryFilmstrip.cs",
            "Desktop/MediaLibraryBadges.cs",
            "Desktop/MediaLibraryTileView.cs",
            "Desktop/MediaLibraryTileView.Affordances.cs",
            "Desktop/Views/Media/MediaPage.Rejects.cs",
            "Desktop/Views/Media/MediaPage.ContentBoundary.cs"
        ];
        foreach (string relative in files)
        {
            string content = File.ReadAllText(Path.Combine(root, relative));
            Assert.Empty(DesignLintScanner.ScanFile(relative, content, scale));
        }

        Assert.Contains("_appearance.Gap / 2", File.ReadAllText(Path.Combine(root, "Desktop/MediaLibraryTileView.cs")), StringComparison.Ordinal);
        Assert.Contains("Config.MediaTileGapDefault", File.ReadAllText(Path.Combine(root, "Desktop/Config.cs")), StringComparison.Ordinal);
        Assert.Contains("WorkspaceMetrics.InputHeight", File.ReadAllText(Path.Combine(root, "Desktop/Views/Media/MediaPage.Rejects.cs")), StringComparison.Ordinal);

        Assert.DoesNotContain(CommandCatalog.All, command => command.Id.StartsWith("gallery.delete-mark.", StringComparison.Ordinal));
        foreach (ShortcutPlatform platform in new[] { ShortcutPlatform.MacOS, ShortcutPlatform.Windows, ShortcutPlatform.Linux })
        {
            EffectiveShortcutBindings bindings = EffectiveShortcutBindings.Build(platform: platform);
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Delete }, "tagging.remove"));
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.X }, "video.speed-down"));
            Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Back }, "tags.queue.back"));
            if (platform == ShortcutPlatform.MacOS)
            {
                Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Back, KeyModifiers = KeyModifiers.Meta }, "tagging.remove"));
                Assert.True(bindings.Matches(new KeyEventArgs { Key = Key.Back, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift },
                    "archive.delete-permanently"));
                Assert.False(bindings.Matches(new KeyEventArgs { Key = Key.Back }, "tagging.remove"));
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

[Collection("Avalonia global state")]
public sealed class MediaRejectBadgeIntegrationTests
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");

    [Fact]
    public void MarkingInGalleryUpdatesFilmstripAndMediaTileBadgesWithoutRebuildingArchiveOrRePresenting() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        ConfigureWindow(profile.Path);

        byte[] firstBytes = [.. OnePixelPng, 1, 2, 3, 4];
        byte[] secondBytes = [.. OnePixelPng, 5, 6, 7, 8];
        ResourceId firstThread = new("fixture", "g", "52");
        ResourceId secondThread = firstThread with { Thread = "51" };
        using var firstFixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(
            mismatch: false, image: firstBytes, fileName: "first-badge.png", resource: firstThread);
        using var secondFixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(
            mismatch: false, image: secondBytes, fileName: "second-clean.png", resource: secondThread);
        await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(firstFixture));
        await RateAndTagWindowFixture.SeedAsync(profile.Path, RateAndTagWindowFixture.View(secondFixture));

        GalleryEntry firstEntry = new(
            new GalleryAssetKey(firstThread, firstFixture.Directory, firstFixture.Asset.AssetId),
            firstFixture.Snapshot, firstFixture.Asset, null, firstFixture.Attachment, Historical: false, Unassigned: false);
        GalleryEntry secondEntry = new(
            new GalleryAssetKey(secondThread, secondFixture.Directory, secondFixture.Asset.AssetId),
            secondFixture.Snapshot, secondFixture.Asset, null, secondFixture.Attachment, Historical: false, Unassigned: false);

        await using DesktopSessionHost session = CreateSession(profile.Path);
        await using MainWindow window = await ShowWindowAsync(session);

        // Open MediaPage first and verify both realized tiles start unmarked.
        MediaPage page = await OpenMediaPageAsync(window);
        await window.MediaRejectsLoadTaskForTests;
        Assert.Equal(2, page.Tiles.Count);
        MediaLibraryTileView firstTile = FindTile(page, firstThread);
        MediaLibraryTileView secondTile = FindTile(page, secondThread);
        Assert.False(firstTile.Badges.State.Rejected);
        Assert.False(secondTile.Badges.State.Rejected);

        MediaLibrarySnapshot snapshotBefore = Assert.IsType<MediaLibrarySnapshot>(page.Snapshot);
        int presentsBefore = page.PresentCount;

        // Open the gallery with a visible filmstrip and mark the first entry.
        await window.OpenMediaGalleryAsync([firstEntry, secondEntry], firstEntry.EntryKey, stillRequested: () => true);
        window.UpdateLayout();
        ContentControl host = Assert.IsType<ContentControl>(window.FindControl<ContentControl>("GalleryHost"));
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
        await BooruTestSupport.WaitAsync(() => viewer.CurrentEntry?.EntryKey == firstEntry.EntryKey && viewer.Filmstrip.TileControl(0) != null,
            "gallery and filmstrip tiles to realize");
        window.UpdateLayout();

        viewer.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        await BooruTestSupport.WaitAsync(() => viewer.MediaMenu is { IsOpen: true }, "gallery media menu to open");
        MenuItem markItem = Assert.Single(viewer.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaRejectMenu.ActionId));
        markItem.Command!.Execute(null);
        viewer.MediaMenu.Close();

        await BooruTestSupport.WaitAsync(() => viewer.Filmstrip.BadgeStateAt(0).Rejected && firstTile.Badges.State.Rejected,
            "filmstrip and library tile badges to reflect mark");
        window.UpdateLayout();

        // Filmstrip tile 0 shows the badge, accessible name and tooltip; tile 1 stays unmarked.
        Control stripTile0 = Assert.IsAssignableFrom<Control>(viewer.Filmstrip.TileControl(0));
        Control stripTile1 = Assert.IsAssignableFrom<Control>(viewer.Filmstrip.TileControl(1));
        MediaBadgeView stripBadges0 = Assert.Single(stripTile0.GetVisualDescendants().OfType<MediaBadgeView>());
        Assert.True(stripBadges0.State.Rejected);
        Assert.Contains(stripBadges0.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);
        Assert.Contains("Marked for deletion", AutomationProperties.GetName(stripTile0) ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("Marked for deletion", ToolTip.GetTip(stripTile0) as string ?? string.Empty, StringComparison.Ordinal);
        Assert.False(viewer.Filmstrip.BadgeStateAt(1).Rejected);
        Assert.DoesNotContain("Marked for deletion", AutomationProperties.GetName(stripTile1) ?? string.Empty, StringComparison.Ordinal);

        // MediaPage realized tile updated without rebuilding the archive index or re-presenting the grid.
        Assert.True(firstTile.Badges.State.Rejected);
        Assert.Contains(firstTile.Badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Rejected);
        Assert.Contains("Marked for deletion", AutomationProperties.GetName(firstTile) ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("Marked for deletion", AutomationProperties.GetHelpText(firstTile) ?? string.Empty, StringComparison.Ordinal);
        Assert.False(secondTile.Badges.State.Rejected);
        Assert.Same(snapshotBefore, page.Snapshot);
        Assert.Equal(presentsBefore, page.PresentCount);
        Assert.True(page.RejectBadgeRefreshes > 0);

        // Close gallery and unmark directly in MediaPage (unfiltered view): badge clears without rebuilding archive or re-presenting.
        viewer.GetGalleryVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryClose")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !host.IsVisible, "gallery to close");
        window.UpdateLayout();

        int firstIndex = Enumerable.Range(0, page.Tiles.Count).Single(i => page.Tiles[i].Entry.Thread == firstThread);
        page.Grid.SelectedIndex = firstIndex;
        window.UpdateLayout();
        Control tileContainer = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(firstIndex));
        ContextGestures.MenuKey(tileContainer);
        await BooruTestSupport.WaitAsync(() => page.MediaMenu is { IsOpen: true }, "media tile context menu");
        MenuItem unmarkItem = Assert.Single(page.MediaMenu!.Items.OfType<MenuItem>(), item => Equals(item.Tag, MediaRejectMenu.ActionId));
        Assert.Equal(Texts.T("gallery.deleteMark.action.unmark"), unmarkItem.Header);
        unmarkItem.Command!.Execute(null);
        page.MediaMenu.Close();

        await BooruTestSupport.WaitAsync(() => !firstTile.Badges.State.Rejected, "library tile badge to clear after unmark");
        Assert.DoesNotContain("Marked for deletion", AutomationProperties.GetName(firstTile) ?? string.Empty, StringComparison.Ordinal);
        Assert.Same(snapshotBefore, page.Snapshot);
        Assert.Equal(presentsBefore, page.PresentCount);
    });

    [Fact]
    public void BooruContentBoundaryRevocationUpdatesBadgesWithoutPerTileCatalogReads() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        ConfigureWindow(profile.Path);
        GalleryEntry[] seeded = await SeedBooruPostsAsync(profile.Path, BooruPostClaimRating.Explicit);

        await using DesktopSessionHost session = CreateSession(profile.Path);
        await using MainWindow window = await ShowWindowAsync(session);
        await session.LoadMediaRejectsAsync();
        await session.SetMediaRejectedAsync(seeded[1], true); // Explicit post 102 only

        MediaPage page = await OpenMediaPageAsync(window);
        await window.MediaRejectsLoadTaskForTests;
        MediaLibraryTileView tile101 = FindBooruTile(page, "101");
        MediaLibraryTileView tile102 = FindBooruTile(page, "102");
        Assert.False(tile101.Badges.State.Rejected);
        Assert.True(tile102.Badges.State.Rejected);
        Assert.Contains("Marked for deletion", AutomationProperties.GetName(tile102) ?? string.Empty, StringComparison.Ordinal);

        // Refreshing reject badges on realized Booru tiles must not read the Booru catalog from disk.
        int readsBefore = session.BooruCatalogReads;
        page.RefreshMediaRejects(forceReload: true);
        tile102.RefreshRejectBadge();
        Assert.Equal(readsBefore, session.BooruCatalogReads);

        // Open gallery with both Booru posts and confirm filmstrip tile 1 shows the badge.
        await window.OpenMediaGalleryAsync(seeded, seeded[0].EntryKey, stillRequested: () => true);
        window.UpdateLayout();
        ContentControl host = Assert.IsType<ContentControl>(window.FindControl<ContentControl>("GalleryHost"));
        GalleryViewer viewer = Assert.IsType<GalleryViewer>(host.Content);
        await BooruTestSupport.WaitAsync(() => viewer.Filmstrip.Count == 2 && viewer.Filmstrip.TileControl(1) != null,
            "booru filmstrip tiles to realize");
        Assert.False(viewer.Filmstrip.BadgeStateAt(0).Rejected);
        Assert.True(viewer.Filmstrip.BadgeStateAt(1).Rejected);
        Assert.Contains("Marked for deletion",
            AutomationProperties.GetName(Assert.IsAssignableFrom<Control>(viewer.Filmstrip.TileControl(1))) ?? string.Empty,
            StringComparison.Ordinal);

        // Tighten rating ceiling to General and publish live: post 102 and its reject badge vanish from both MediaPage and Gallery filmstrip.
        session.LocalMediaContent.Publish(SetCeiling(new BooruContentProfileStore(session.ProfileLeaseForTests), session.ProfileLeaseForTests, BooruPostClaimRating.General));
        await BooruTestSupport.WaitAsync(() => page.Tiles.Count == 1 && viewer.Filmstrip.Count == 1,
            "content boundary tightening to remove hidden booru post from page and filmstrip");
        await page.PresentTask;
        window.UpdateLayout();

        Assert.Equal("101", Assert.Single(page.Tiles).Entry.BooruPostId);
        Assert.False(FindBooruTile(page, "101").Badges.State.Rejected);
        Assert.False(viewer.Filmstrip.BadgeStateAt(0).Rejected);

        // Close gallery and widen ceiling back to Explicit: post 102 reappears on MediaPage with its persisted reject badge intact.
        viewer.GetGalleryVisualDescendants().OfType<Button>().Single(button => button.Name == "GalleryClose")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !host.IsVisible, "gallery to close before widening boundary");
        session.LocalMediaContent.Publish(SetCeiling(new BooruContentProfileStore(session.ProfileLeaseForTests), session.ProfileLeaseForTests, BooruPostClaimRating.Explicit));
        await BooruTestSupport.WaitAsync(() => page.Tiles.Count == 2, "content boundary widening to restore booru post");
        await page.PresentTask;
        window.UpdateLayout();

        MediaLibraryTileView restored102 = FindBooruTile(page, "102");
        Assert.True(restored102.Badges.State.Rejected);
        Assert.Contains("Marked for deletion", AutomationProperties.GetName(restored102) ?? string.Empty, StringComparison.Ordinal);
    });

    private static MediaLibraryTileView FindTile(MediaPage page, ResourceId thread) =>
        Assert.Single(page.GetVisualDescendants().OfType<MediaLibraryTileView>(),
            tile => tile.DataContext is MediaLibraryTileRow row && row.Entry.Thread == thread);

    private static MediaLibraryTileView FindBooruTile(MediaPage page, string postId) =>
        Assert.Single(page.GetVisualDescendants().OfType<MediaLibraryTileView>(),
            tile => tile.DataContext is MediaLibraryTileRow row && row.Entry.BooruPostId == postId);

    private static void ConfigureWindow(string path) => new Config
    {
        FirstRunSetupVersion = 1, DownloadsPaused = true, DownloadPath = Path.Combine(path, "downloads"),
        Language = "en", SaveUrlsOnExit = false, GalleryFilmstrip = true, GalleryFilmstripHeight = 96,
        GalleryOverlayControls = false, Animations = "Off", WorkspaceMode = WorkView.Advanced.ToSetting()
    }.SaveConfig(path);

    private static DesktopSessionHost CreateSession(string path) => new(path, Array.Empty<IImageBoard>(),
        updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));

    private static async Task<MainWindow> ShowWindowAsync(DesktopSessionHost session)
    {
        MainWindow window = new(session) { Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        return window;
    }

    private static async Task<MediaPage> OpenMediaPageAsync(MainWindow window)
    {
        window.FindControl<Button>("MediaNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MediaPage page = Assert.IsType<MediaPage>(window.MediaPageForTests);
        await page.BuildTask;
        await page.PresentTask;
        window.UpdateLayout();
        return page;
    }

    private static async Task<GalleryEntry[]> SeedBooruPostsAsync(string path, BooruPostClaimRating ceiling)
    {
        using ProfileLease lease = ProfileLease.Acquire(path);
        lease.Admission.CompleteStartup();
        SetCeiling(new BooruContentProfileStore(lease), lease, ceiling);
        BooruCatalogStore catalog = new(path, lease);
        GalleryEntry first = await SeedBooruPostAsync(path, catalog, "101", BooruPostClaimRating.General, "g");
        GalleryEntry second = await SeedBooruPostAsync(path, catalog, "102", BooruPostClaimRating.Explicit, "e");
        return [first, second];
    }

    private static async Task<GalleryEntry> SeedBooruPostAsync(string profile, BooruCatalogStore catalog,
        string id, BooruPostClaimRating rating, string raw)
    {
        string directory = Path.Combine(profile, "downloads", id);
        Directory.CreateDirectory(directory);
        const string name = "booru-badge.png";
        string path = Path.Combine(directory, name);
        byte[] bytes = [.. OnePixelPng, .. Guid.NewGuid().ToByteArray()];
        await File.WriteAllBytesAsync(path, bytes);
        var item = new
        {
            MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id), Variant = "original", SourceUrl = "https://offline.invalid/" + id,
            FileName = name, OriginalFileName = name, Length = bytes.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Md5 = Convert.ToBase64String(MD5.HashData(bytes))
        };
        string manifestPath = Path.Combine(directory, ".meowchan-manifest.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [name] = item } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        catalog.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating, RawRating: raw), DateTimeOffset.UnixEpoch);
        catalog.LinkLocalAsset("danbooru", id, asset.AssetId, path);
        ResourceId thread = BooruMediaIdentity.Thread(id);
        return new GalleryEntry(new GalleryAssetKey(thread, directory, asset.AssetId), manifest, asset, null, null, false, true);
    }

    private static BooruContentProfileSnapshot SetCeiling(BooruContentProfileStore store, ProfileLease lease, BooruPostClaimRating ceiling)
    {
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        return store.SaveAdmitted(new BooruContentSettings(ceiling, string.Empty, []), store.Load().Revision, writer);
    }
}
