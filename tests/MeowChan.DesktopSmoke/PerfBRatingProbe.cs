using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tests.Shared;
using static MeowChan.DesktopSmoke.PerfBMeasurement;

namespace MeowChan.DesktopSmoke;

internal static class PerfBRatingProbe
{
    private const int Targets = 200;
    private const int Half = Targets / 2;
    private const int Stars = 4;

    internal static void Configure(Config config)
    {
        config.WorkspaceMode = "Advanced";
        config.Language = "en";
        config.DownloadsPaused = true;
        config.SaveUrlsOnExit = false;
        config.GalleryPreloadAhead = 0;
        config.GalleryPreloadBehind = 0;
    }

    internal static async Task SeedAsync(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        SaveCeiling(lease, BooruPostClaimRating.Questionable);
        BooruCatalogStore catalog = new(profile, lease);
        byte[] bytes = BooruUiFixtures.Png(0);
        for (int index = 0; index < Targets; index++)
        {
            string id = Id(index), directory = Path.Combine(profile, "Downloads", "perf-b", id);
            const string name = "fixture.png";
            await BooruMediaChecks.WriteOriginalAsync(directory, name, BooruMediaIdentity.MediaIdentifier(id), bytes);
            MediaAssetReference asset = (await MediaAssetReader.OpenAsync(directory)).GetPage().Single();
            catalog.UpsertPost(Claim(id, index < Half ? BooruPostClaimRating.General : BooruPostClaimRating.Questionable),
                DateTimeOffset.UnixEpoch);
            catalog.LinkLocalAsset("danbooru", id, asset.AssetId, Path.Combine(directory, name));
        }
    }

    internal static async Task RunAsync(MainWindow window)
    {
        DesktopSessionHost host = window.SessionHost;
        BooruCatalogStore catalog = host.LocalMediaCatalog ?? throw new InvalidOperationException("No profile catalog.");
        // Use a separate reader for fixture resolution, leaving the host's read counters and cache untouched.
        BooruCatalogSnapshot saved = new BooruCatalogStore(host.ProfileDirectory, host.ProfileLeaseForTests).Read();
        var (projected, unreadable) = await BooruMediaProjection.EntriesAsync(saved, MediaAssetReader.OpenAsync);
        Require(unreadable == 0 && projected.Count == Targets, "The fixture must expose 200 verified local Booru entries.");
        List<GalleryEntry> entries = new(Targets);
        foreach (MediaLibraryEntry entry in projected.OrderBy(item => item.BooruPostId, StringComparer.Ordinal))
            entries.Add(await BooruMediaGallery.ResolveAsync(entry, saved, MediaAssetReader.OpenAsync)
                ?? throw new InvalidOperationException("Fixture manifest could not be resolved."));
        FavoriteAssetKey[] keys = entries.Select(entry => FavoriteAssetKey.From(entry.Key.Thread, entry.Asset)).ToArray();
        Require(keys.Distinct().Count() == Targets, "Rating fixture lost distinct keys.");
        MediaRatingStore disk = new(host.ProfileDirectory, host.ProfileLeaseForTests);
        ContentControl galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
        GalleryTagPanelController controller = null!;

        await PerfBMeasurement.RunAsync("gallery-open", async () =>
        {
            controller = await OpenMarkedAsync(expectCollapsed: true);
            return new { targets = controller.Marks.Count };
        }, host);
        AssertRatings(0);
        // Opening the dock queues a debounced profile write. Keep that setup write out of rating-200.
        await Program.WaitUntilAsync(() => host.Config.GalleryThreadDockExpanded,
            () => "waiting for the dock preference to reach the profile");
        await SmokeDispatcher.SettleAsync();

        await RateAsync("rating-200", GalleryDecisionStatusKind.RatingSaved, Targets);
        AssertRatings(Targets);
        await UndoAsync("undo-200", GalleryDecisionStatusKind.UndoneRating, Targets);
        AssertRatings(0);

        using (CancellationTokenSource cancel = new())
            await RateAsync("rating-cancel-at-100", GalleryDecisionStatusKind.None, Half, cancel.Cancel, cancel.Token);
        AssertRatings(Half);
        await UndoAsync("undo-cancelled-prefix", GalleryDecisionStatusKind.UndoneRating, Half);
        AssertRatings(0);

        await RateAsync("rating-tighten-ceiling-at-100", GalleryDecisionStatusKind.None, Half,
            () => ChangeCeiling(BooruPostClaimRating.General));
        AssertRatings(Half);
        await AssertVisibleScopeAsync(entries.Take(Half).ToArray());
        ChangeCeiling(BooruPostClaimRating.Questionable);
        controller = await OpenMarkedAsync();
        await RateAsync("rating-readmitted-100", GalleryDecisionStatusKind.RatingSaved, Half);
        AssertRatings(Targets);
        await UndoAsync("undo-readmitted-100", GalleryDecisionStatusKind.UndoneRating, Half);
        AssertRatings(Half);

        // A distinct value changes all 200 keys, including the already rated prefix.
        await RateAsync("rating-all-to-5", GalleryDecisionStatusKind.RatingSaved, Targets, value: 5);
        AssertRatings(0, tailStars: 5);
        await UndoAsync("undo-correct-local-rating-at-100", GalleryDecisionStatusKind.None, Half,
            () => catalog.UpsertPost(Claim(Id(Half), BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch.AddDays(1)));
        AssertRatings(Half, tailStars: 5);
        await AssertVisibleScopeAsync(entries.Where((_, index) => index != Half).ToArray());

        async Task<GalleryTagPanelController> OpenMarkedAsync(bool expectCollapsed = false)
        {
            IReadOnlyList<GalleryEntry>? opened = await window.OpenMediaGalleryAsync(entries, entries[0].EntryKey,
                stillRequested: static () => true);
            Require(opened?.Count == Targets, "The open gallery did not admit all 200 fixture entries.");
            await Program.WaitUntilAsync(() => window.IsActive
                && galleryHost.Content is GalleryViewer { IsEffectivelyVisible: true, CurrentEntry: not null },
                () => "waiting for the active gallery window and first entry");
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
            Require(viewer.Focus(), "Gallery focus was unavailable.");
            KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            viewer.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.T,
                KeyModifiers = primary | KeyModifiers.Shift, Source = viewer });
            GalleryThreadDock? dock = null;
            await Program.WaitUntilAsync(() => viewer.IsTagPanelOpen && viewer.TagSurface is { IsEffectivelyVisible: true } surface
                && (dock = surface.GetVisualDescendants().OfType<GalleryThreadDock>().SingleOrDefault()) is { } visibleDock
                && CanClick(visibleDock.Header), () => "waiting for the visible Tags panel and thread dock header");
            GalleryTagPanelController panel = viewer.TagPanelController
                ?? throw new InvalidOperationException("Production gallery decisions were not available.");
            GalleryThreadDock threadDock = dock!;
            Require(!expectCollapsed || !threadDock.IsExpanded, "The thread dock must start collapsed in the fresh profile.");
            if (!threadDock.IsExpanded) SmokeActionClick.Execute(threadDock.Header);

            Button? markAll = null;
            await Program.WaitUntilAsync(() => threadDock.IsExpanded
                && (markAll = threadDock.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.Name == "GalleryMarkAll")) is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                && markAll.Bounds.Width > 0 && markAll.Bounds.Height > 0,
                () => "waiting for the enabled GalleryMarkAll in the expanded thread dock");
            Button markButton = markAll!;
            markButton.BringIntoView();
            await Program.WaitUntilAsync(() => CanClick(markButton), () => "waiting for GalleryMarkAll inside the dock viewport");
            SmokeActionClick.Execute(markButton);
            Require(panel.Marks.Count == Targets
                && panel.DecisionTargets().Select(entry => entry.EntryKey).SequenceEqual(entries.Select(entry => entry.EntryKey)),
                "The production selection did not preserve the 200 target order.");
            await SmokeDispatcher.SettleAsync();
            return panel;
        }

        bool CanClick(Button button) => button.IsEffectivelyVisible && button.IsEffectivelyEnabled
            && button.Bounds.Width > 0 && button.Bounds.Height > 0
            && button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is { } center
            && window.InputHitTest(center) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));

        async Task AssertVisibleScopeAsync(IReadOnlyList<GalleryEntry> expected)
        {
            await Program.WaitUntilAsync(() => galleryHost.Content is GalleryViewer viewer && viewer.Filmstrip.Count == expected.Count,
                () => $"waiting for the content refresh to leave {expected.Count} visible entries");
            var filmstrip = ((GalleryViewer)galleryHost.Content!).Filmstrip;
            Require(Enumerable.Range(0, filmstrip.Count).Select(index => filmstrip.EntryAt(index)?.EntryKey)
                .SequenceEqual(expected.Select(entry => entry.EntryKey)),
                "The content refresh left a different gallery scope than expected.");
        }

        Task RateAsync(string phase, GalleryDecisionStatusKind expected, int written, Action? atHalf = null,
            CancellationToken token = default, int value = Stars) =>
            ObserveAsync(phase, expected, written, atHalf, async decisions =>
            {
                using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(controller.WriteToken, token);
                return await decisions.SetRatingAsync(controller.DecisionTargets(), value, linked.Token);
            });

        Task UndoAsync(string phase, GalleryDecisionStatusKind expected, int written, Action? atHalf = null) =>
            ObserveAsync(phase, expected, written, atHalf, decisions => decisions.UndoAsync(controller.WriteToken));

        Task ObserveAsync(string phase, GalleryDecisionStatusKind expected, int written, Action? atHalf,
            Func<GalleryDecisionSession, Task<GalleryDecisionStatus>> command) =>
            PerfBMeasurement.RunAsync(phase, async () =>
            {
                GalleryDecisionSession decisions = controller.Decisions!;
                int confirmedWrites = 0;
                decisions.AfterWriteForTests = count =>
                {
                    confirmedWrites++;
                    if (count == Half) atHalf?.Invoke();
                };
                GalleryDecisionStatus status;
                try { status = await command(decisions); }
                finally { decisions.AfterWriteForTests = null; }
                Require(status.Kind == expected && confirmedWrites == written,
                    $"{phase}: observed {status.Kind} and {confirmedWrites} writes, expected {expected} and {written}.");
                return new { status = status.Kind.ToString(), confirmedWrites, undo = decisions.UndoSteps.Count };
            }, host, (events, _) => RequireEventCount(phase, events, "media.rating.store.set", "end", written));

        void ChangeCeiling(BooruPostClaimRating ceiling) =>
            host.LocalMediaContent.Publish(SaveCeiling(host.ProfileLeaseForTests, ceiling));

        void AssertRatings(int prefixLength, int? tailStars = null)
        {
            Dictionary<FavoriteAssetKey, int> persisted = disk.List().ToDictionary(entry => entry.Key, entry => entry.Value);
            int?[] expected = keys.Select((_, index) => index < prefixLength ? Stars : tailStars).ToArray();
            Require(persisted.Count == expected.Count(value => value.HasValue)
                && keys.Select(key => persisted.TryGetValue(key, out int value) ? value : (int?)null).SequenceEqual(expected)
                && keys.Select(host.GetMediaRating).SequenceEqual(expected), "Persisted or published ratings differ from the expected prefix.");
        }
    }

    private static BooruContentProfileSnapshot SaveCeiling(ProfileLease lease, BooruPostClaimRating ceiling)
    {
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        BooruContentProfileStore store = new(lease);
        return store.SaveAdmitted(new BooruContentSettings(ceiling, string.Empty, []), store.Load().Revision, writer);
    }

    private static string Id(int index) => (1000 + index).ToString(CultureInfo.InvariantCulture);

    private static BooruPostClaim Claim(string id, BooruPostClaimRating rating) =>
        new("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating,
            RawRating: rating == BooruPostClaimRating.General ? "g" : rating == BooruPostClaimRating.Questionable ? "q" : "e");
}
