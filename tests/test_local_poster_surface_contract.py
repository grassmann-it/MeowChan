#!/usr/bin/env python3
"""Static regression guards for the three local poster surfaces.

Run: python3 -B tests/test_local_poster_surface_contract.py -v
Reads source only: no .NET, GUI, file fixtures, network or native decoder. These
wiring/order checks do not replace the existing C# integrity and lifetime tests.
"""
from pathlib import Path
import re
import unittest


ROOT = Path(__file__).resolve().parents[1]


def source(name):
    text = (ROOT / "Desktop" / name).read_text(encoding="utf-8")
    # Ignore standalone comments and formatting, not executable branches.
    return " ".join(re.sub(r"(?m)^\s*//.*$", "", text).split())


def section(text, start, end):
    return text[text.index(start):text.index(end, text.index(start) + len(start))]


class LocalPosterSurfaceContractTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.archive_list = source("ArchiveListThumbnails.cs")
        cls.archive_tile = source("ArchiveMediaTileView.cs")
        cls.media = source("MediaTileThumbnails.cs")
        cls.archive_page = source("Views/Archive/ArchivePage.axaml.cs")
        cls.poster_cache = source("VideoPosterCache.cs")

    def assert_ordered(self, text, *fragments):
        position = 0
        for fragment in fragments:
            with self.subTest(fragment=fragment):
                found = text.find(fragment, position)
                self.assertGreaterEqual(found, 0, f"Missing/out-of-order: {fragment}")
                position = found + len(fragment)

    def test_archive_list_routes_video_before_the_image_only_cache(self):
        load = section(self.archive_list, "internal static async Task<Bitmap?> LoadAsync(",
                       "internal static Task<byte[]?> PosterPngAsync(")
        self.assertIn("internal const int MaximumWidth = 160, MaximumHeight = 120;", self.archive_list)
        self.assert_ordered(load,
            "token.ThrowIfCancellationRequested();",
            "PixelSize size = target ?? DefaultTarget;",
            "string? key = CacheKey(row, size);",
            "if (Kind(row) == SavedMediaKind.Video)",
            "MediaTileThumbnails.LoadPosterAsync(row.Manifest, row.Asset, posterCacheDirectory, "
            "size.Width, size.Height, key, token, decodeGate, allowsMedia: allowsMedia, speculativeInput: lowPriority)",
            "gate.RunAsync(ThumbnailDecodePriority.Prefetch, () => Poster(null), token)",
            ": Poster(gate)",
            "if (Kind(row) != SavedMediaKind.Image) return null;",
            "allowsMedia?.Invoke() == false ? Task.FromResult<Bitmap?>(null)",
            "ArchivePage.DecodeThumbnailAsync(row, decodeToken, size.Width, size.Height, MediaTileThumbnails.Verified, "
            "persistTile: true, allowsMedia: allowsMedia, hardDecodeBudget: lowPriority)",
            "return await (lowPriority ? MediaTileThumbnails.KeepGatedAsync(MediaTileThumbnails.Cache, PrefetchInflight, gate, "
            "ThumbnailDecodePriority.Prefetch, key, Decode, token)",
            ": MediaTileThumbnails.KeepGatedAsync(gate, ThumbnailDecodePriority.Image, key, Decode, token)")

    def test_archive_tile_default_video_decoder_uses_the_shared_local_poster(self):
        self.assertIn('DecodeAsync(row, token, posterCacheDirectory: null)',
                      self.archive_tile)
        decode = section(self.archive_tile, "internal static Task<Bitmap?> DecodeAsync(",
                         "public ArchiveMediaTileView()")
        self.assertIn("UsesVideoPoster(row) ? MediaTileThumbnails.LoadPosterAsync(row.Manifest, row.Asset, "
                      "posterCacheDirectory, PosterWidth, PosterHeight, "
                      "MediaTileThumbnails.PosterKey(row.Asset, PosterWidth, PosterHeight), token) "
                       ": ArchivePage.DecodeThumbnailAsync(row, token, verifiedFiles: MediaTileThumbnails.Verified, "
                       "persistTile: true, distinguishVerificationFailure: true);", decode)
        # A poster already carries a lease. The immediate acquire/keep path is only for default image decodes.
        load = section(self.archive_tile, "private async Task LoadAsync()", "private void UpdateDescription()")
        self.assertIn("string? key = ReferenceEquals(decode, DefaultThumbnailDecoder) && !UsesVideoPoster(row) "
                      "? MediaTileThumbnails.ByteKey(row.Asset) : null;", load)
        self.assertIn("if (key != null && MediaTileThumbnails.Cache.TryAcquire(key)", load)
        self.assertIn("if (key != null && bitmap != null) bitmap = MediaTileThumbnails.Cache.Keep(key, bitmap);", load)

    def test_archive_tile_classifies_verification_failure_before_image_decode_failure(self):
        classify = section(self.archive_tile, "internal static string FailureKey(", "private static bool IsTooLargeMessage(")
        self.assert_ordered(classify,
            'if (ArchiveMediaBadges.IsMissingFile(exception)) return "media.badge.missing";',
            'if (current is ArchivePage.ThumbnailVerificationException) return "archive.previewLoadFailed";',
            "else if (current is InvalidDataException)",
            'return "archive.invalidImage";')
        decode = section(self.archive_page, "internal static async Task<Bitmap?> DecodeThumbnailAsync(",
                         "private void ClosePreview()")
        self.assert_ordered(decode,
            "bool distinguishVerificationFailure = false",
            "await row.Manifest.OpenSessionVerifiedReadAsync(row.Asset.AssetId, verifiedFiles, allowsMedia, cancellationToken)",
            "catch (InvalidDataException error) when (distinguishVerificationFailure) { throw new ThumbnailVerificationException(error); }",
            "using SKCodec? codec = SKCodec.Create(managed);")

    def test_library_video_and_manifest_video_both_use_verified_poster_loading(self):
        load = section(self.media, "internal static async Task<Bitmap?> LoadAsync(",
                       "private static async Task<Bitmap?> LoadLibraryPosterAsync(")
        poster_call = "return await LoadLibraryPosterAsync(tile, openManifest, posterCacheDirectory, token)"
        self.assert_ordered(load, "if (entry.Kind == SavedMediaKind.Video)", poster_call,
            "MediaAssetReference? asset = Matching(manifest, entry);", "if (asset == null) return null;",
            "if (SavedMediaTypes.Classify(asset.PreviewFileName) == SavedMediaKind.Video)",
            poster_call, "return await KeepGatedAsync(null, ThumbnailDecodePriority.Image, MediaLibraryGrouping.ByteKey(entry),")
        library = section(self.media, "private static async Task<Bitmap?> LoadLibraryPosterAsync(",
                          "internal static async Task<(byte[] Png, string AssetId)?> PosterPngAsync(")
        self.assert_ordered(library, "return await KeepVerifiedPosterAsync(Cache, key,",
            "await PosterPngAsync(tile, openManifest, posterCacheDirectory, cancellation)",
            "if (poster == null) return null;", "VideoPosterCache.DecodeBitmapAsync(")

    def test_shared_loader_keeps_the_verified_original_boundary(self):
        load = section(self.media, "internal static Task<Bitmap?> LoadPosterAsync(",
                       "internal static async Task<T?> KeepVerifiedPosterAsync<T>(")
        self.assert_ordered(load,
            "KeepVerifiedPosterAsync(Cache, key, cancellation => allowsMedia?.Invoke() == false ? Task.FromResult<byte[]?>(null)",
            "VideoPosterCache.GetPngAsync(manifest, asset, posterCacheDirectory, cancellation, Verified, "
            "useFailureBackoff: useFailureBackoff, joinWorker: joinWorker)",
            "(png, cancellation) => allowsMedia?.Invoke() == false ? Task.FromResult<Bitmap?>(null)",
            "VideoPosterCache.DecodeBitmapAsync(png, asset.AssetId, maximumWidth, maximumHeight, cancellation), token, gate,",
            "verifiedOriginal: cancellation => allowsMedia?.Invoke() == false ? Task.FromResult(false)",
            "VideoPosterCache.VerifyOriginalForWarmHitAsync(manifest, asset, Verified, cancellation),",
            "boundInput: true, prioritizeInput: prioritizeInput, speculativeInput: speculativeInput), token);")
        self.assertIn("VideoPosterCache.GetPngAsync(row.Manifest, row.Asset, posterCacheDirectory, token, "
                      "MediaTileThumbnails.Verified)", self.archive_list)
        hover = source("ReaderHoverEnlarge.cs")
        self.assertIn("await MediaTileThumbnails.LoadPosterAsync(entry.Manifest, entry.Asset, posterCacheDirectory: null, "
                      "side, side, key: null, token, useFailureBackoff: false, joinWorker: true);", hover)
        cache = section(self.poster_cache, "internal static async Task<byte[]?> GetPngAsync(",
                        "internal static async Task<bool> VerifyOriginalForWarmHitAsync(")
        self.assert_ordered(cache,
            "bool useFailureBackoff = true, Action<long>? durationObserved = null, bool joinWorker = false)",
            "token.ThrowIfCancellationRequested();",
            "if (useFailureBackoff)", "if (failure.RetryAt > DateTime.UtcNow)",
            "Task<byte[]?> operation = Task.Run(async () =>",
            "await VerifyOriginalAsync(manifest, asset, verificationMemo, bounded.Token, request);",
            "return cached;",
            "await VerifyOriginalAsync(manifest, asset, verificationMemo, bounded.Token, request);",
            "Task gateWait = Gate.WaitAsync(bounded.Token);",
            "if (useFailureBackoff && !token.IsCancellationRequested)",
            "finally { admission.Exit(); }",
            "if (joinWorker) return await operation.ConfigureAwait(false);",
            "await operation.WaitAsync(TimeSpan.FromSeconds(14), token)")

    def test_verification_and_cancellation_precede_every_warm_poster_lease(self):
        keep = section(self.media, "internal static async Task<T?> KeepVerifiedPosterAsync<T>(",
                       "internal static void Release(Bitmap bitmap)")
        self.assert_ordered(keep,
            "token.ThrowIfCancellationRequested();",
            "if (verifiedOriginal != null && key != null && cache.Contains(key))",
            "if (!await verifiedOriginal(token).ConfigureAwait(false)) return null;",
            "token.ThrowIfCancellationRequested();",
            "if (cache.TryAcquire(key) is { } warm) return warm;",
            "byte[]? png = await verifiedPoster(token)",
            "token.ThrowIfCancellationRequested();",
            "if (png == null) return null;",
            "if (key != null && cache.TryAcquire(key) is { } hit) return hit;",
            "T? preview = gate == null ? await decode(png, token)",
            ": await gate.RunAsync(ThumbnailDecodePriority.Poster, () => decode(png, token), token)",
            "if (token.IsCancellationRequested) { preview?.Dispose(); token.ThrowIfCancellationRequested(); }",
            "return preview != null && key != null ? cache.Keep(key, preview) : preview;")
        cached = section(self.media, "internal static Bitmap? TryGetCached(", "internal static string? ByteKey(")
        self.assert_ordered(cached,
            "tile.Entry.Presence == MediaLibraryPresence.Present ? TryGetCached(tile.Entry.Kind, tile.Entry.Sha256, tile.Entry.Length) : null;",
            "internal static Bitmap? TryGetCached(SavedMediaKind kind, string? sha256, long? length)",
            'kind == SavedMediaKind.Image && !string.IsNullOrEmpty(sha256) && length is long bytes '
            '? Cache.TryAcquire(sha256.ToLowerInvariant() + ":" + bytes) : null;')

    def test_byte_identity_and_preview_size_remain_part_of_keys(self):
        self.assertIn('asset.Sha256.ToLowerInvariant() + ":" + asset.Length + size', self.media)
        self.assertIn('ByteKey(asset, $"@poster{width}x{height}")', self.media)
        self.assertIn('SavedMediaKind.Image => MediaTileThumbnails.ByteKey(row.Asset, $"@{size.Width}x{size.Height}")', self.archive_list)
        self.assertIn('SavedMediaKind.Video => MediaTileThumbnails.PosterKey(row.Asset, size.Width, size.Height)', self.archive_list)
        self.assertIn('bytes + $"@poster{PosterWidth * 2}x{PosterHeight * 2}"', self.media)

    def test_grouped_occurrences_must_match_the_index_before_verification(self):
        self.assertIn("entry.Presence == MediaLibraryPresence.Present && entry.Directory != null && entry.AssetId != null",
                      self.media)
        self.assertIn(".Take(MaximumPosterCandidates)", self.media)
        poster = section(self.media, "internal static async Task<(byte[] Png, string AssetId)?> PosterPngAsync(",
                         "private static async IAsyncEnumerable<(")
        self.assert_ordered(poster, "await foreach (var (manifest, asset) in PosterSources(tile, openManifest, token).ConfigureAwait(false))",
            "await VideoPosterCache.GetPngAsync(manifest, asset, posterCacheDirectory, token, Verified)",
            "if (png != null) return (png, asset.AssetId);")
        candidates = section(self.media, "private static async IAsyncEnumerable<(", "internal static MediaAssetReference? Matching(")
        self.assert_ordered(candidates, "foreach (MediaLibraryEntry entry in Candidates(tile))",
            "token.ThrowIfCancellationRequested();",
            "await openManifest(entry.Directory!, token)",
            "catch (Exception exception) when (exception is not OperationCanceledException) { continue; }",
            "if (Matching(manifest, entry) is { } asset) yield return (manifest, asset);")
        self.assertIn("manifest.FindById(entry.AssetId!) is { } asset && asset.Length == entry.Length "
                      "&& (entry.FolderItemId != null && entry.Sha256 == null || string.Equals(asset.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)) ? asset : null;", self.media)

    def test_recycled_tile_discards_late_leases_before_publishing(self):
        load = section(self.archive_tile, "private async Task LoadAsync()", "private void UpdateDescription()")
        self.assert_ordered(load, "int request = _request;", "await ThumbnailGate.WaitAsync(loading.Token);",
            "await Task.Run(() => decode(row, loading.Token), loading.Token)", "finally { ThumbnailGate.Release(); }",
            "if (request != _request || !_visible || !IsEffectivelyVisible || !ReferenceEquals(DataContext, row) "
            "|| loading.IsCancellationRequested)",
            "{ if (bitmap != null) MediaTileThumbnails.Release(bitmap); return; }",
            "_bitmap = bitmap;", "_tile.ShowThumbnail(bitmap, arrivedAsync: true);")
        self.assertIn("finally { if (ReferenceEquals(_loading, loading)) { _loading = null; _tile.SetLoading(false); } }", load)

    def test_reset_cancels_generation_and_releases_the_displayed_lease(self):
        reset = self.archive_tile[self.archive_tile.index("private void Reset()") :]
        self.assert_ordered(reset, "++_request;", "_loading?.Cancel();", "_tile.Thumbnail = null;",
            "if (_bitmap is { } bitmap) { PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.ArchiveGrid); "
            "MediaTileThumbnails.Release(bitmap); }", "_bitmap = null;")
        changed = section(self.archive_tile, "DataContextChanged +=", "EffectiveViewportChanged +=")
        detached = section(self.archive_tile, "DetachedFromVisualTree +=", "private void OnAncestorVisibilityChanged(")
        self.assertIn("Reset();", changed)
        self.assertIn("_visible = false; Reset();", detached)
        self.assertIn("if (sender is Visual { IsVisible: false }) { _visible = false; Reset(); }", self.archive_tile)
        self.assertIn("if (visible) _ = LoadAsync(); else Reset();", self.archive_tile)


if __name__ == "__main__":
    unittest.main()
